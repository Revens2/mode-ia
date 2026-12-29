// Mode IA - gardien thermique (sans fenetre, sans droits admin).
//
// Pourquoi : capot ferme, ce portable evacue mal la chaleur. Sous charge, le firmware ASUS
// leve l'alerte thermique (WMI event 109), AsusOptimization.exe demande l'hibernation
// (Kernel-Power 187) et le PC finit par se couper net (Kernel-Power 41).
//
// Tant que le mode IA est actif ET le capot ferme : boost CPU coupe, puis plafond de frequence
// abaisse si la temperature monte. Capot ouvert ou mode IA coupe : reglages normaux.
// Lance par la tache planifiee "ModeIA-Refroidissement" (ouverture de session + chaque bascule).
// Options : --simule-capot (test, capot considere ferme), --duree N (test, sort apres N s).
using System;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;

static class ModeIARefroidissement
{
    static Guid SUB_SLEEP = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    static Guid STANDBYIDLE = new Guid("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    static Guid SUB_BUTTONS = new Guid("4f971e89-eebd-4455-a8de-9e59040e7347");
    static Guid LIDACTION = new Guid("5ca83367-6e45-459f-a27b-476b1d01c936");
    static Guid SUB_PROCESSOR = new Guid("54533251-82be-4824-96c1-47b60b740d00");
    static Guid PERFBOOSTMODE = new Guid("be337238-0d82-4146-a960-4f3749d470c7");
    static Guid PROCTHROTTLEMAX = new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec");
    static Guid PROCTHROTTLEMAX1 = new Guid("bc5038f7-23e0-4960-96da-33abaf5935ed");
    static Guid LIDSWITCH = new Guid("ba3e0f4d-b817-4094-a2d1-d56379e6a0f3");

    // Niveau -> { mode boost, frequence max % }. Niveau 0 = reglages d'origine du PC.
    static readonly uint[][] Niveaux = {
        new uint[] { 2, 100 }, new uint[] { 0, 100 }, new uint[] { 0, 70 }, new uint[] { 0, 45 } };
    const double Chaud = 82, Urgence = 90, Frais = 70;

    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerSettingRegisterNotification(ref Guid setting, uint flags, ref Abonnement recipient, out IntPtr handle);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

    delegate uint Rappel(IntPtr context, uint type, IntPtr setting);
    [StructLayout(LayoutKind.Sequential)] struct Abonnement { public Rappel Callback; public IntPtr Context; }

    static readonly Rappel rappel = SurCapot; // reference gardee : le GC ne doit pas la liberer
    static readonly AutoResetEvent reveil = new AutoResetEvent(false);
    static volatile bool capotFerme;
    static string journal;

    // POWERBROADCAST_SETTING : GUID (16 octets), taille (4), donnee (0 = ferme, 1 = ouvert)
    static uint SurCapot(IntPtr context, uint type, IntPtr s)
    {
        if (s != IntPtr.Zero) { capotFerme = Marshal.ReadInt32(s, 20) == 0; reveil.Set(); }
        return 0;
    }

    static Guid Plan()
    {
        IntPtr p;
        if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) throw new Exception("PowerGetActiveScheme");
        try { return (Guid)Marshal.PtrToStructure(p, typeof(Guid)); } finally { LocalFree(p); }
    }

    static bool ModeIAActif()
    {
        Guid plan = Plan(); uint veille, capot;
        return PowerReadACValueIndex(IntPtr.Zero, ref plan, ref SUB_SLEEP, ref STANDBYIDLE, out veille) == 0
            && PowerReadACValueIndex(IntPtr.Zero, ref plan, ref SUB_BUTTONS, ref LIDACTION, out capot) == 0
            && veille == 0 && capot == 0;
    }

    static int NiveauEnPlace()
    {
        Guid plan = Plan(); uint boost, max;
        PowerReadACValueIndex(IntPtr.Zero, ref plan, ref SUB_PROCESSOR, ref PERFBOOSTMODE, out boost);
        PowerReadACValueIndex(IntPtr.Zero, ref plan, ref SUB_PROCESSOR, ref PROCTHROTTLEMAX, out max);
        for (int i = 0; i < Niveaux.Length; i++) if (Niveaux[i][0] == boost && Niveaux[i][1] == max) return i;
        return -1;
    }

    static void Appliquer(int niveau)
    {
        Guid plan = Plan(); uint rc = 0;
        rc |= Ecrire(plan, PERFBOOSTMODE, Niveaux[niveau][0]);
        rc |= Ecrire(plan, PROCTHROTTLEMAX, Niveaux[niveau][1]);
        rc |= Ecrire(plan, PROCTHROTTLEMAX1, Niveaux[niveau][1]);
        rc |= PowerSetActiveScheme(IntPtr.Zero, ref plan);
        if (rc != 0) Noter("ERREUR application niveau " + niveau + " rc=" + rc);
    }

    static uint Ecrire(Guid plan, Guid reglage, uint v)
    {
        return PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref SUB_PROCESSOR, ref reglage, v)
             | PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref SUB_PROCESSOR, ref reglage, v);
    }

    // Zone thermique ACPI la plus chaude, en degres C. NaN si illisible.
    static double Temperature()
    {
        double t = double.NaN;
        try
        {
            using (var q = new ManagementObjectSearcher("SELECT HighPrecisionTemperature FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"))
            using (var r = q.Get())
                foreach (ManagementObject o in r)
                    using (o)
                    {
                        double v = Convert.ToDouble(o["HighPrecisionTemperature"]) / 10 - 273.15;
                        if (v > 0 && (double.IsNaN(t) || v > t)) t = v;
                    }
        }
        catch (Exception) { }
        return t;
    }

    static void Noter(string m)
    {
        try
        {
            var f = new FileInfo(journal);
            if (f.Exists && f.Length > 1000000) { File.Delete(journal + ".1"); File.Move(journal, journal + ".1"); }
            File.AppendAllText(journal, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + m + Environment.NewLine);
        }
        catch (IOException) { }
    }

    static string Deg(double t) { return double.IsNaN(t) ? "?" : t.ToString("0", CultureInfo.InvariantCulture) + " C"; }

    static int Main(string[] args)
    {
        bool simule = Array.IndexOf(args, "--simule-capot") >= 0;
        int i = Array.IndexOf(args, "--duree");
        DateTime fin = i >= 0 ? DateTime.Now.AddSeconds(int.Parse(args[i + 1])) : DateTime.MaxValue;

        string dossier = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModeIA");
        Directory.CreateDirectory(dossier);
        journal = Path.Combine(dossier, "refroidissement.log");

        bool seul;
        using (var verrou = new Mutex(true, "Local\\ModeIARefroidissement", out seul))
        {
            if (!seul) return 0;
            try { return Boucle(simule, fin); }
            catch (Exception e) { Noter("ERREUR " + e.Message); return 1; }
            finally { if (NiveauEnPlace() != 0) { Appliquer(0); Noter("reglages normaux retablis"); } }
        }
    }

    static int Boucle(bool simule, DateTime fin)
    {
        var a = new Abonnement { Callback = rappel, Context = IntPtr.Zero };
        IntPtr h;
        uint rc = PowerSettingRegisterNotification(ref LIDSWITCH, 2 /* DEVICE_NOTIFY_CALLBACK */, ref a, out h);
        if (rc != 0) throw new Exception("abonnement capot rc=" + rc);
        reveil.WaitOne(2000); // Windows envoie l'etat actuel du capot des l'abonnement
        Noter("demarrage, capot " + (capotFerme ? "ferme" : "ouvert") + (simule ? " (capot ferme simule)" : ""));

        int niveau = 0, chauds = 0;
        DateTime fraisDepuis = DateTime.MaxValue, dernierReleve = DateTime.MinValue;
        while (DateTime.Now < fin && ModeIAActif())
        {
            int voulu = 0;
            double t = double.NaN;
            if (simule || capotFerme)
            {
                t = Temperature();
                voulu = Math.Max(1, niveau);
                chauds = t >= Chaud ? chauds + 1 : 0;
                if (t >= Urgence && niveau > 0) voulu = 3;
                else if (chauds >= 2) { voulu = Math.Min(3, voulu + 1); chauds = 0; }

                if (!(t < Frais)) fraisDepuis = DateTime.MaxValue;
                else if (fraisDepuis == DateTime.MaxValue) fraisDepuis = DateTime.Now;
                else if (voulu > 1 && DateTime.Now - fraisDepuis > TimeSpan.FromMinutes(5)) { voulu--; fraisDepuis = DateTime.Now; }

                // Trace reguliere : si le PC s'eteint quand meme, la derniere ligne dit a quelle temperature.
                if (DateTime.Now - dernierReleve > TimeSpan.FromMinutes(2)) { Noter("releve " + Deg(t) + ", niveau " + voulu); dernierReleve = DateTime.Now; }
            }
            else { chauds = 0; fraisDepuis = DateTime.MaxValue; }

            // Compare au reglage reel : un autre outil a pu le changer entre-temps.
            if (NiveauEnPlace() != voulu)
            {
                Appliquer(voulu);
                Noter("niveau " + niveau + " -> " + voulu + " (boost " + (Niveaux[voulu][0] == 0 ? "coupe" : "actif") + ", max " + Niveaux[voulu][1] + " %, " + Deg(t) + ")");
            }
            niveau = voulu;
            reveil.WaitOne(10000);
        }
        Noter("arret");
        return 0;
    }
}
