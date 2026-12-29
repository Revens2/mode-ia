// VoyantsEC.exe : voyants d'alimentation et de charge de l'ASUS X1505ZA.
//   VoyantsEC.exe off|on   coupe ou rend les voyants (taches "ModeIA-VoyantsOff/On" du mode noir)
//   sans argument          service Windows "ModeIAVoyants" : voyants coupes en permanence
// Tourne en administrateur, installe dans Program Files par Install-VoyantsEC.ps1. Passe par le
// pilote signe PawnIO (module LpcIO) et la boite aux lettres ASUS du controleur embarque
// (ports 0x25C / 0x25D).
//
// Commandes du firmware (retrouvees dans le BIOS 314, rien n'est ecrit en memoire a l'aveugle) :
//   DD 83 FF 01|00   mode manuel des voyants (le controleur cesse de les piloter) / retour
//   DD 83 10 valeur  eclairage du clavier en mode manuel (le controleur ne le suit plus seul)
//   E1 id valeur     broche : 4 = alimentation (1 = allume), 5 = charge orange, 6 = charge
//                    blanc (0 = allume)
//   E0 id            lecture d'une broche
// Tout est en memoire vive du controleur : "on" rend la main a son programme.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using TimeoutException = System.TimeoutException; // ServiceProcess en a un du meme nom

static class VoyantsEC
{
    const int Donnee = 0x25C, Commande = 0x25D;
    const string Modele = "X1505ZA"; // les numeros de broche sont propres a ce modele

    const string Dll = @"C:\Program Files\PawnIO\PawnIOLib.dll";
    [DllImport(Dll)] static extern int pawnio_open(out IntPtr h);
    [DllImport(Dll)] static extern int pawnio_load(IntPtr h, byte[] blob, IntPtr taille);
    [DllImport(Dll)] static extern int pawnio_execute(IntPtr h, [MarshalAs(UnmanagedType.LPStr)] string nom,
        ulong[] entree, IntPtr tailleE, ulong[] sortie, IntPtr tailleS, out IntPtr rendu);

    static IntPtr pilote;
    static readonly object porte = new object();
    public static readonly string Dossier = AppDomain.CurrentDomain.BaseDirectory;

    static int Main(string[] args)
    {
        if (args.Length == 0) { ServiceBase.Run(new ServiceVoyants()); return 0; }
        if (args.Length != 1 || (args[0] != "off" && args[0] != "on")) return 64;
        try
        {
            Preparer();
            Regler(args[0] == "off");
            Noter(args[0] + " : OK");
            return 0;
        }
        catch (Exception e)
        {
            Noter(args[0] + " : ERREUR " + e.Message);
            return 1;
        }
    }

    // Verifie le modele et charge le module du pilote (une fois par processus).
    public static void Preparer()
    {
        var carte = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct", "") as string;
        if (carte != Modele) throw new InvalidOperationException("modele non pris en charge : " + carte);
        if (pawnio_open(out pilote) < 0)
        {
            using (var s = new ServiceController("PawnIO"))
            {
                if (s.Status != ServiceControllerStatus.Running) s.Start();
                s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            }
            Marshal.ThrowExceptionForHR(pawnio_open(out pilote));
        }
        var module = File.ReadAllBytes(Path.Combine(Dossier, "LpcIO.bin"));
        Marshal.ThrowExceptionForHR(pawnio_load(pilote, module, (IntPtr)module.Length));
        Transaction(() => Appel("ioctl_select_slot", 0, 0));
    }

    // Une suite d'echanges sans interruption : verrou interne + verrou partage par les outils
    // qui parlent aux ports du materiel.
    static void Transaction(Action travail)
    {
        lock (porte)
        using (var verrou = new Mutex(false, "Global\\Access_ISABUS.HTP.Method"))
        {
            try { if (!verrou.WaitOne(5000)) throw new TimeoutException("ports occupes"); }
            catch (AbandonedMutexException) { }
            try { travail(); }
            finally { verrou.ReleaseMutex(); }
        }
    }

    // ASUS peut utiliser la boite aux lettres en meme temps : on recommence.
    static void Obstine(Action travail)
    {
        for (int essai = 1; ; essai++)
        {
            try { Transaction(travail); return; }
            catch (TimeoutException) { if (essai == 3) throw; }
            catch (InvalidOperationException) { if (essai == 3) throw; }
            Thread.Sleep(200);
        }
    }

    // Les voyants sont-ils dans l'etat voulu ?
    public static bool Conforme(bool eteints)
    {
        bool bon = false;
        Obstine(() =>
        {
            int manuel = Lire(0xDD, 0x03, 0xFF, 0x00), alim = Lire(0xE0, 4);
            bon = eteints
                ? manuel == 1 && alim == 0 && Lire(0xE0, 5) == 1 && Lire(0xE0, 6) == 1
                : manuel == 0 && alim == 1;
        });
        return bon;
    }

    public static void Regler(bool eteindre)
    {
        Obstine(() =>
        {
            Envoyer(0xDD, 0x83, 0xFF, (byte)(eteindre ? 1 : 0));
            if (eteindre)
            {
                Envoyer(0xE1, 4, 0);
                Envoyer(0xE1, 5, 1);
                Envoyer(0xE1, 6, 1);
            }
            else Envoyer(0xE1, 4, 1); // le voyant de charge, lui, revient tout seul
            Thread.Sleep(100);
        });
        if (!Conforme(eteindre)) throw new InvalidOperationException("relecture inattendue");
    }

    // Niveaux 0 a 3 d'ASUS, avec les valeurs que le controleur utilise lui-meme.
    public static void Clavier(int niveau)
    {
        Obstine(() => Envoyer(0xDD, 0x83, 0x10, (byte)(niveau * 0x55)));
    }

    static ulong[] Appel(string nom, int sorties, params ulong[] entrees)
    {
        var s = new ulong[Math.Max(sorties, 1)];
        IntPtr rendu;
        Marshal.ThrowExceptionForHR(pawnio_execute(pilote, nom, entrees, (IntPtr)entrees.Length, s, (IntPtr)sorties, out rendu));
        return s;
    }

    static byte Entree(int port) { return (byte)Appel("ioctl_pio_inb", 1, (ulong)port)[0]; }

    static void Attendre(int masque, int valeur)
    {
        for (int i = 0; i < 2000; i++)
        {
            if ((Entree(Commande) & masque) == valeur) return;
            if (i > 50) Thread.Sleep(1);
        }
        throw new TimeoutException("le controleur ne repond pas");
    }

    static void Ecrire(int port, byte v) { Attendre(2, 0); Appel("ioctl_pio_outb", 0, (ulong)port, v); }

    static void Envoyer(byte commande, params byte[] donnees)
    {
        for (int i = 0; i < 16 && (Entree(Commande) & 1) != 0; i++) Entree(Donnee);
        Ecrire(Commande, 0xFF);
        Ecrire(Commande, commande);
        foreach (var d in donnees) Ecrire(Donnee, d);
        Attendre(2, 0);
    }

    static int Lire(byte commande, params byte[] donnees)
    {
        Envoyer(commande, donnees);
        Attendre(1, 1);
        return Entree(Donnee);
    }

    // Dans un dossier que seul un administrateur peut modifier.
    public static void Noter(string m)
    {
        try
        {
            var f = Path.Combine(Dossier, "voyants.log");
            if (File.Exists(f) && new FileInfo(f).Length > 100000) File.Delete(f);
            File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + m + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

// Niveau d'eclairage demande a ASUS (Fn, G-Helper, mode noir), lu par le pilote ATKACPI.
static class ClavierDemande
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string nom, uint acces, uint partage, IntPtr secu, uint mode, uint attributs, IntPtr modele);
    [DllImport("kernel32.dll")]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] entree, uint tailleE, byte[] sortie, uint tailleS, out uint rendu, IntPtr recouvrement);

    // 0 a 3, ou -1 si illisible.
    public static int Lire()
    {
        using (var h = CreateFile(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero))
        {
            if (h.IsInvalid) return -1;
            var e = new byte[16];
            BitConverter.GetBytes(0x53545344u /* DSTS */).CopyTo(e, 0);
            BitConverter.GetBytes(8u).CopyTo(e, 4);
            BitConverter.GetBytes(0x00050021u).CopyTo(e, 8);
            var s = new byte[16];
            uint n;
            if (!DeviceIoControl(h, 0x0022240C, e, 16, s, 16, out n, IntPtr.Zero)) return -1;
            int v = BitConverter.ToInt32(s, 0);
            return v < 0 || (v & 0x7F) > 3 ? -1 : v & 0x7F;
        }
    }
}

// Voyants eteints tant que le service tourne, y compris avant l'ouverture de session.
sealed class ServiceVoyants : ServiceBase
{
    delegate uint Rappel(IntPtr contexte, uint type, IntPtr donnees);
    [StructLayout(LayoutKind.Sequential)] struct Abonnement { public Rappel rappel; public IntPtr contexte; }
    [DllImport("powrprof.dll")]
    static extern uint PowerSettingRegisterNotification(ref Guid reglage, uint drapeaux, ref Abonnement abonnement, out IntPtr poignee);

    static Guid ECRAN = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47"); // GUID_CONSOLE_DISPLAY_STATE

    readonly AutoResetEvent reveil = new AutoResetEvent(false);
    volatile bool fin, ecranEteint, enVeille, aRefaire = true;
    Thread boucle;
    Abonnement abonnement; // reference gardee : le GC ne doit pas liberer le rappel

    public ServiceVoyants()
    {
        ServiceName = "ModeIAVoyants";
        CanShutdown = true;
        CanHandlePowerEvent = true;
    }

    protected override void OnStart(string[] args)
    {
        VoyantsEC.Preparer();
        abonnement = new Abonnement { rappel = Ecran };
        IntPtr poignee;
        PowerSettingRegisterNotification(ref ECRAN, 2 /* DEVICE_NOTIFY_CALLBACK */, ref abonnement, out poignee);
        boucle = new Thread(Boucle) { IsBackground = true };
        boucle.Start();
        VoyantsEC.Noter("service demarre");
    }

    // Ecran eteint (veille moderne, capot) : le controleur n'eteint plus le clavier lui-meme.
    uint Ecran(IntPtr contexte, uint type, IntPtr donnees)
    {
        if (donnees != IntPtr.Zero)
        {
            ecranEteint = Marshal.ReadByte(donnees, 20) == 0;
            reveil.Set();
        }
        return 0;
    }

    void Boucle()
    {
        int applique = -1, tour = 0;
        bool enPanne = false;
        while (!fin)
        {
            try
            {
                // Toutes les 5 s : un demarrage, une reprise ou un outil ASUS a pu tout rallumer.
                if (aRefaire || tour++ % 20 == 0)
                {
                    if (aRefaire || !VoyantsEC.Conforme(true))
                    {
                        aRefaire = false;
                        VoyantsEC.Regler(true);
                        applique = -1;
                        VoyantsEC.Noter("voyants eteints");
                    }
                }
                int voulu = ecranEteint || enVeille ? 0 : ClavierDemande.Lire();
                if (voulu >= 0 && voulu != applique) { VoyantsEC.Clavier(voulu); applique = voulu; }
                enPanne = false;
            }
            catch (Exception e)
            {
                if (!enPanne) VoyantsEC.Noter("ERREUR " + e.Message);
                enPanne = true;
                aRefaire = true;
                reveil.WaitOne(5000);
            }
            reveil.WaitOne(250);
        }
    }

    void Arreter()
    {
        fin = true;
        reveil.Set();
        if (boucle != null) boucle.Join(10000);
    }

    // PC qui s'eteint : on garde le mode manuel (voyant de charge eteint PC eteint), clavier a zero.
    protected override void OnShutdown()
    {
        Arreter();
        try { VoyantsEC.Regler(true); VoyantsEC.Clavier(0); VoyantsEC.Noter("arret du PC"); }
        catch (Exception e) { VoyantsEC.Noter("ERREUR arret " + e.Message); }
    }

    // Arret du service (desinstallation, mise a jour) : tout est rendu au controleur.
    protected override void OnStop()
    {
        Arreter();
        try
        {
            int n = ClavierDemande.Lire();
            if (n >= 0) VoyantsEC.Clavier(n);
            VoyantsEC.Regler(false);
            VoyantsEC.Noter("service arrete, voyants rendus");
        }
        catch (Exception e) { VoyantsEC.Noter("ERREUR arret " + e.Message); }
    }

    protected override bool OnPowerEvent(PowerBroadcastStatus s)
    {
        if (s == PowerBroadcastStatus.Suspend) enVeille = true;
        else if (s == PowerBroadcastStatus.ResumeSuspend || s == PowerBroadcastStatus.ResumeAutomatic
            || s == PowerBroadcastStatus.ResumeCritical) { enVeille = false; aRefaire = true; }
        reveil.Set();
        return true;
    }
}
