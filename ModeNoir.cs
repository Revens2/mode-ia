// Mode noir : appui long (3 s) sur le 9 du pave numerique.
// Ecran noir + mode IA + notifications Discord verifiees + son a fond sur les haut-parleurs.
// N'importe quelle autre touche, le pave tactile ou la souris : tout revient comme avant.
// Un appui court sur 9 tape toujours "9". Sans fenetre ni droits admin.
// Lance a l'ouverture de session par la tache "ModeIA-ModeNoir" (Install-ModeNoir.ps1).
// Option --test-injecte : accepte aussi les frappes simulees (essais automatiques).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

static class Programme
{
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

    [STAThread]
    static void Main(string[] args)
    {
        bool seul;
        using (var verrou = new Mutex(true, "Local\\ModeIAModeNoir", out seul))
        {
            if (!seul) return;
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Journal.Noter("ERREUR " + e.Exception);
            var noir = new ModeNoir(Array.IndexOf(args, "--test-injecte") >= 0);
            try { noir.Demarrer(); Application.Run(); }
            finally { noir.Quitter(); }
        }
    }
}

static class Journal
{
    public static readonly string Dossier = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModeIA");

    public static void Noter(string m)
    {
        try
        {
            Directory.CreateDirectory(Dossier);
            var f = Path.Combine(Dossier, "modenoir.log");
            if (File.Exists(f) && new FileInfo(f).Length > 500000) File.Delete(f);
            File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + m + Environment.NewLine);
        }
        catch (IOException) { }
    }
}

sealed class ModeNoir
{
    const int DureeAppui = 3000;    // ms
    const int DureeMessage = 6000;  // ms d'affichage avant le noir complet

    // ---------- clavier ----------
    delegate IntPtr Crochet(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, Crochet proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string nom);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int taille);
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint e);

    [StructLayout(LayoutKind.Sequential)] struct KBD { public uint vk, scan, flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT ki; }

    static readonly IntPtr Marque = new IntPtr(0x4D4F4445); // nos propres frappes reinjectees

    readonly bool accepteInjecte;
    readonly Crochet crochet; // reference gardee : le GC ne doit pas la liberer
    IntPtr hook;
    bool attente;             // 9 enfonce, pas encore decide
    bool avaler9;             // 9 encore enfonce apres l'activation
    KBD neuf;
    bool actif;
    DateTime activeDepuis;
    int souris;

    readonly System.Windows.Forms.Timer appui = new System.Windows.Forms.Timer { Interval = DureeAppui };
    readonly System.Windows.Forms.Timer message = new System.Windows.Forms.Timer { Interval = DureeMessage };
    readonly System.Windows.Forms.Timer entretien = new System.Windows.Forms.Timer { Interval = 2000 };
    readonly System.Windows.Forms.Timer veille = new System.Windows.Forms.Timer { Interval = 60000 };
    readonly System.Windows.Forms.Timer fermeture = new System.Windows.Forms.Timer { Interval = 400 };
    readonly List<Voile> voiles = new List<Voile>();
    readonly Entrees entrees;
    readonly Son son = new Son();
    Task file = Task.FromResult(0); // travaux lents, dans l'ordre, hors du clavier

    static string Etat { get { return Path.Combine(Journal.Dossier, "modenoir.etat"); } }

    public ModeNoir(bool test)
    {
        accepteInjecte = test;
        crochet = Clavier;
        entrees = new Entrees(Pointeur, test);
        appui.Tick += (s, e) => { appui.Stop(); if (attente) { attente = false; avaler9 = true; Activer(); } };
        message.Tick += (s, e) => { message.Stop(); Noircir(); };
        entretien.Tick += (s, e) => Entretenir();
        veille.Tick += (s, e) => { if (!actif && !attente) Accrocher(); };
        fermeture.Tick += (s, e) => { fermeture.Stop(); FermerVoiles(); };
    }

    public void Demarrer()
    {
        Restaurer(); // si un arret brutal a laisse le volume ou la luminosite modifies
        Accrocher();
        veille.Start();
        SystemEvents.SessionSwitch += (s, e) => { if (e.Reason == SessionSwitchReason.SessionLock) Desactiver("session verrouillee"); };
        SystemEvents.SessionEnding += (s, e) => Desactiver("fin de session");
        Journal.Noter("demarrage" + (accepteInjecte ? " (test)" : ""));
    }

    public void Quitter()
    {
        Desactiver("arret");
        try { file.Wait(15000); } catch (AggregateException) { }
        if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
    }

    // Reinstalle regulierement : Windows retire sans prevenir un crochet juge trop lent.
    void Accrocher()
    {
        var ancien = hook;
        hook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, crochet, GetModuleHandle(null), 0);
        if (ancien != IntPtr.Zero) UnhookWindowsHookEx(ancien);
        if (hook == IntPtr.Zero) Journal.Noter("ERREUR crochet clavier");
    }

    IntPtr Clavier(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0 && Traiter((KBD)Marshal.PtrToStructure(l, typeof(KBD)))) return new IntPtr(1);
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    // Renvoie true pour avaler la frappe.
    bool Traiter(KBD k)
    {
        if (k.extra == Marque) return false;
        if ((k.flags & 0x10) != 0 && !accepteInjecte) return false; // frappe simulee par un agent : ignoree
        bool relache = (k.flags & 0x80) != 0;
        bool est9 = k.scan == 0x49 && (k.flags & 0x01) == 0; // pave numerique, verr num ou non

        if (est9 && avaler9) { if (relache) avaler9 = false; return true; }

        if (actif)
        {
            if (relache) return false;
            Desactiver("touche");
            return true;
        }

        if (attente)
        {
            if (est9)
            {
                if (!relache) return true; // repetition automatique
                attente = false; appui.Stop();
                Envoyer(Touche(neuf, false), Touche(neuf, true)); // appui court : un "9" normal
                return true;
            }
            if (relache) return false;
            attente = false; appui.Stop(); // frappe rapide : le 9 passe avant la touche suivante
            Envoyer(Touche(neuf, false), Touche(k, false));
            return true;
        }

        if (est9 && !relache && !Modificateur())
        {
            attente = true; neuf = k; appui.Start();
            return true;
        }
        return false;
    }

    static bool Modificateur()
    {
        foreach (int vk in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C })
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) return true;
        return false;
    }

    static INPUT Touche(KBD k, bool relache)
    {
        var i = new INPUT { type = 1 };
        i.ki.vk = (ushort)k.vk; i.ki.scan = (ushort)k.scan;
        i.ki.flags = ((k.flags & 0x01) != 0 ? 1u : 0u) | (relache ? 2u : 0u);
        i.ki.extra = Marque;
        return i;
    }

    static void Envoyer(params INPUT[] i) { SendInput((uint)i.Length, i, Marshal.SizeOf(typeof(INPUT))); }

    static void Frapper(uint vk)
    {
        var k = new KBD { vk = vk, scan = vk == 0x14 ? 0x3Au : 0x2Au };
        Envoyer(Touche(k, false), Touche(k, true));
    }

    // Pave tactile ou souris. La courte grace evite qu'un doigt qui traine annule l'activation.
    void Pointeur(int mouvement, bool franc)
    {
        if (!actif || (DateTime.Now - activeDepuis).TotalMilliseconds < 1500) return;
        souris += mouvement;
        if (franc || souris > 12) Desactiver(franc ? "pave tactile ou clic" : "souris");
    }

    void Activer()
    {
        actif = true; activeDepuis = DateTime.Now; souris = 0;
        fermeture.Stop(); FermerVoiles();
        Journal.Noter("activation");

        // Ni veille ni extinction d'ecran : sinon le PC s'endort et Discord se tait.
        SetThreadExecutionState(0x80000003); // ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED

        bool iaEtaitCoupe = !ModeIAActif();
        var etat = new Dictionary<string, string>();
        if (iaEtaitCoupe) etat["ia"] = "1";

        var lignes = new List<string>();
        Journal.Noter("  Mode dodo activé");
        try { lignes.AddRange(son.Monter(etat)); }
        catch (Exception e) { Journal.Noter("ERREUR son " + e.Message); lignes.Add("⚠ Son : impossible de le régler"); }
        lignes.AddRange(Discord.Verifier());
        Voyants.Eteindre(etat);
        if (Control.IsKeyLocked(Keys.CapsLock)) { etat["maj"] = "1"; Frapper(0x14); }
        if (Voyants.CoqueDisponible) etat["coque"] = "1";
        Ecrire(etat);
        // D'abord dans la file : Restaurer, mis en file plus tard, passera forcement apres.
        if (etat.ContainsKey("coque")) Ensuite(() => Voyants.Coque(false));
        foreach (var l in lignes) Journal.Noter("  " + l);

        foreach (var ecran in Screen.AllScreens)
        {
            var v = new Voile(ecran.Bounds, ecran.Primary ? "Mode dodo" : "",
                ecran.Primary ? string.Join("\n", lignes) : "");
            voiles.Add(v);
            v.Show();
        }
        if (voiles.Count > 0) voiles[0].PrendreLaMain();
        Cursor.Hide();
        entrees.Ecouter(true);
        message.Start();
        entretien.Start();

        Ensuite(() =>
        {
            if (iaEtaitCoupe) ModeIA("On");
            Discord.Lancer();
        });
    }

    void Noircir()
    {
        if (!actif) return;
        foreach (var v in voiles) v.Effacer();
        Ensuite(() =>
        {
            if (!actif) return;
            int l = Luminosite.Lire();
            if (l < 0) return;
            var etat = Lire();
            etat["lum"] = l.ToString(CultureInfo.InvariantCulture);
            Ecrire(etat);
            Luminosite.Regler(0);
        });
    }

    void Entretenir()
    {
        if (!actif) return;
        try
        {
            var etat = Lire();
            son.Monter(etat); // le son peut changer en route (casque qui se connecte, nouvelle session Discord)
            Voyants.Eteindre(etat);
            Ecrire(etat);
        }
        catch (Exception e) { Journal.Noter("ERREUR entretien " + e.Message); }
        // Clavier francais : Verr. maj peut ne se couper qu'avec Maj.
        if (Control.IsKeyLocked(Keys.CapsLock)) Frapper(0x10);
        foreach (var v in voiles) v.Devant();
    }

    void Desactiver(string raison)
    {
        if (!actif) return;
        actif = false;
        Journal.Noter("retour a la normale (" + raison + ")");
        message.Stop(); entretien.Stop();
        entrees.Ecouter(false);
        SetThreadExecutionState(0x80000000);
        Ensuite(Restaurer);
        // Le voile reste un instant : le clic d'un "tap" sur le pave tombe dessus, pas sur une appli.
        fermeture.Start();
    }

    void FermerVoiles()
    {
        if (voiles.Count == 0) return;
        foreach (var v in voiles) v.Close();
        voiles.Clear();
        Cursor.Show();
    }

    void Ensuite(Action travail)
    {
        file = file.ContinueWith(t =>
        {
            try { travail(); }
            catch (Exception e) { Journal.Noter("ERREUR " + e.Message); }
        });
    }

    // Remet tout comme avant, d'apres le fichier d'etat (survit a un arret brutal).
    void Restaurer()
    {
        var etat = Lire();
        if (etat.Count == 0) return;
        string v;
        if (etat.TryGetValue("lum", out v)) Luminosite.Regler(int.Parse(v, CultureInfo.InvariantCulture));
        Voyants.Rallumer(etat);
        if (etat.ContainsKey("coque")) Voyants.Coque(true);
        if (etat.ContainsKey("maj") && !Control.IsKeyLocked(Keys.CapsLock)) Frapper(0x14);
        try { son.Rendre(etat); }
        catch (Exception e) { Journal.Noter("ERREUR restauration son " + e.Message); }
        if (etat.ContainsKey("ia")) ModeIA("Off");
        File.Delete(Etat);
    }

    static Dictionary<string, string> Lire()
    {
        var d = new Dictionary<string, string>();
        lock (typeof(ModeNoir))
        {
            if (!File.Exists(Etat)) return d;
            foreach (var l in File.ReadAllLines(Etat))
            {
                int i = l.IndexOf('=');
                if (i > 0) d[l.Substring(0, i)] = l.Substring(i + 1);
            }
        }
        return d;
    }

    static void Ecrire(Dictionary<string, string> d)
    {
        var lignes = new List<string>();
        foreach (var p in d) lignes.Add(p.Key + "=" + p.Value);
        lock (typeof(ModeNoir))
        {
            Directory.CreateDirectory(Journal.Dossier);
            File.WriteAllLines(Etat, lignes.ToArray());
        }
    }

    // ---------- mode IA (meme bascule que Ctrl+Alt+O) ----------
    static Guid SUB_SLEEP = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    static Guid STANDBYIDLE = new Guid("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

    static bool ModeIAActif()
    {
        IntPtr p;
        if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return false;
        var plan = (Guid)Marshal.PtrToStructure(p, typeof(Guid));
        LocalFree(p);
        uint v;
        return PowerReadACValueIndex(IntPtr.Zero, ref plan, ref SUB_SLEEP, ref STANDBYIDLE, out v) == 0 && v == 0;
    }

    static void ModeIA(string etat)
    {
        var script = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ToggleLidAction.ps1");
        var p = Process.Start(new ProcessStartInfo("powershell.exe",
            "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -Etat " + etat) { UseShellExecute = false, CreateNoWindow = true });
        p.WaitForExit(20000);
    }
}

// Voile noir plein ecran.
sealed class Voile : Form
{
    [DllImport("user32.dll")] static extern bool SetProp(IntPtr h, string nom, IntPtr v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr apres, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attacher);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    // Tailles en pixels : mesure et dessin identiques quel que soit le facteur d'echelle Windows.
    static readonly Font PoliceTexte = new Font("Segoe UI", 24f, GraphicsUnit.Pixel);
    static readonly Font PoliceAide = new Font("Segoe UI", 20f, GraphicsUnit.Pixel);
    static readonly Color CouleurTitre = Color.FromArgb(240, 240, 240);
    static readonly Color CouleurTexte = Color.FromArgb(170, 170, 170);
    static readonly Color CouleurAide = Color.FromArgb(125, 125, 125);

    readonly string titre;
    readonly string[] lignes;
    readonly string aide;
    bool affiche;

    public Voile(Rectangle zone, string titreTexte, string message)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = zone;
        BackColor = Color.Black;
        ShowInTaskbar = false;
        TopMost = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        titre = titreTexte ?? "";
        lignes = (message ?? "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        aide = titre.Length > 0 ? "Une touche ou le pavé tactile pour revenir" : "";
        affiche = titre.Length > 0;
    }

    protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Color.Black); }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (!affiche) return;
        var g = e.Graphics;
        int w = ClientSize.Width, h = ClientSize.Height;

        // Plus grande taille qui tient dans presque toute la largeur de l'ecran.
        float taille = 60f;
        for (float t = 480f; t >= 60f; t -= 8f)
        {
            using (var essai = new Font("Segoe UI", t, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                var s = TextRenderer.MeasureText(g, titre, essai, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
                if (s.Width <= w * 0.88f && s.Height <= h * 0.35f) { taille = t; break; }
            }
        }
        using (var policeTitre = new Font("Segoe UI", taille, FontStyle.Bold, GraphicsUnit.Pixel))
        {
            var mt = TextRenderer.MeasureText(g, titre, policeTitre, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            var tailles = new List<Size>();
            int hLignes = 0;
            foreach (var l in lignes)
            {
                var s = TextRenderer.MeasureText(g, l, PoliceTexte, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
                tailles.Add(s);
                hLignes += s.Height + 2;
            }
            var ma = TextRenderer.MeasureText(g, aide, PoliceAide, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
            int total = mt.Height + (lignes.Length > 0 ? 36 : 0) + hLignes + 34 + ma.Height;
            int y = Math.Max(0, (h - total) / 2);

            TextRenderer.DrawText(g, titre, policeTitre, new Point((w - mt.Width) / 2, y), CouleurTitre, TextFormatFlags.NoPadding);
            y += mt.Height + 36;
            for (int i = 0; i < lignes.Length; i++)
            {
                TextRenderer.DrawText(g, lignes[i], PoliceTexte, new Point((w - tailles[i].Width) / 2, y), CouleurTexte, TextFormatFlags.NoPadding);
                y += tailles[i].Height + 2;
            }
            y += 32;
            TextRenderer.DrawText(g, aide, PoliceAide, new Point((w - ma.Width) / 2, y), CouleurAide, TextFormatFlags.NoPadding);
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Sans ca, Windows croit a une appli plein ecran et active "Ne pas deranger".
        SetProp(Handle, "NonRudeHWND", new IntPtr(1));
    }

    public void Effacer() { affiche = false; Invalidate(); }
    public void Devant() { SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x13 /* NOSIZE|NOMOVE|NOACTIVATE */); }

    public void PrendreLaMain()
    {
        uint autre = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero), moi = GetCurrentThreadId();
        AttachThreadInput(moi, autre, true);
        SetForegroundWindow(Handle);
        AttachThreadInput(moi, autre, false);
        Devant();
    }
}

// Entrees materielles (Raw Input) : souris, pave tactile, ecran tactile.
sealed class Entrees : NativeWindow
{
    [StructLayout(LayoutKind.Sequential)] struct Peripherique { public ushort page, usage; public uint flags; public IntPtr cible; }
    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(Peripherique[] p, uint n, uint taille);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint commande, byte[] donnees, ref uint taille, uint entete);

    readonly Action<int, bool> pointeur; // (distance parcourue, geste franc)

    readonly bool accepteInjecte;

    public Entrees(Action<int, bool> p, bool test) { pointeur = p; accepteInjecte = test; CreateHandle(new CreateParams()); }

    public void Ecouter(bool oui)
    {
        ushort[][] usages = { new ushort[] { 1, 2 }, new ushort[] { 0x0D, 5 }, new ushort[] { 0x0D, 4 } };
        foreach (var u in usages)
        {
            var p = new Peripherique { page = u[0], usage = u[1], flags = oui ? 0x100u /* INPUTSINK */ : 1u /* REMOVE */, cible = oui ? Handle : IntPtr.Zero };
            RegisterRawInputDevices(new[] { p }, 1, (uint)Marshal.SizeOf(typeof(Peripherique)));
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00FF) // WM_INPUT
        {
            int entete = 8 + 2 * IntPtr.Size;
            uint taille = 0;
            GetRawInputData(m.LParam, 0x10000003, null, ref taille, (uint)entete);
            var d = new byte[taille];
            if (taille > 0 && GetRawInputData(m.LParam, 0x10000003, d, ref taille, (uint)entete) == taille)
            {
                int type = BitConverter.ToInt32(d, 0);
                bool materiel = BitConverter.ToInt64(d, 8) != 0;
                if (type == 2 && materiel) pointeur(0, true); // contact sur le pave ou l'ecran
                else if (type == 0 && (materiel || accepteInjecte)) // une souris simulee par un agent ne compte pas
                {
                    bool clic = BitConverter.ToUInt16(d, entete + 4) != 0;
                    bool relatif = (BitConverter.ToUInt16(d, entete) & 1) == 0;
                    int dist = relatif ? Math.Abs(BitConverter.ToInt32(d, entete + 12)) + Math.Abs(BitConverter.ToInt32(d, entete + 16)) : 0;
                    pointeur(dist, clic);
                }
            }
        }
        base.WndProc(ref m);
    }
}

static class Discord
{
    static bool Ouvert() { return Process.GetProcessesByName("Discord").Length > 0; }

    static string Script()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord", "Update.exe");
    }

    public static void Lancer()
    {
        if (!Ouvert() && File.Exists(Script()))
            Process.Start(new ProcessStartInfo(Script(), "--processStart Discord.exe --process-start-args --start-minimized") { UseShellExecute = false });
    }

    // Reactive les notifications Windows de Discord si elles sont coupees, et dit ce qui reste.
    public static List<string> Verifier()
    {
        var r = new List<string>();
        r.Add(Ouvert() ? "Discord ouvert" : File.Exists(Script()) ? "Discord lancé" : "⚠ Discord introuvable");
        const string racine = @"Software\Microsoft\Windows\CurrentVersion\";
        try
        {
            Activer(racine + "PushNotifications", "ToastEnabled");
            Activer(racine + @"Notifications\Settings\com.squirrel.Discord.Discord", "Enabled");
            r.Add("Notifications Discord activées");
        }
        catch (Exception e) { Journal.Noter("ERREUR notifications " + e.Message); r.Add("⚠ Notifications : non vérifiées"); }
        if (NePasDeranger() > 0) r.Add("⚠ « Ne pas déranger » de Windows est actif : coupe-le");
        return r;
    }

    static void Activer(string cle, string nom)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(cle))
        {
            var v = k.GetValue(nom);
            if (v is int && (int)v == 0) { k.SetValue(nom, 1, RegistryValueKind.DWord); Journal.Noter("notifications reactivees : " + nom); }
        }
    }

    [DllImport("ntdll.dll")] static extern int NtQueryWnfStateData(ref ulong nom, IntPtr type, IntPtr portee, out uint estampille, byte[] tampon, ref uint taille);

    // 0 = desactive, 1 = prioritaires seulement, 2 = alarmes seulement
    static int NePasDeranger()
    {
        ulong nom = 0x0D83063EA3BF1C75; // WNF_SHEL_QUIETHOURS_ACTIVE_PROFILE_CHANGED
        var t = new byte[4]; uint taille = 4, stamp;
        return NtQueryWnfStateData(ref nom, IntPtr.Zero, IntPtr.Zero, out stamp, t, ref taille) == 0 && taille == 4 ? BitConverter.ToInt32(t, 0) : 0;
    }
}

static class Luminosite
{
    public static int Lire()
    {
        try
        {
            using (var q = new ManagementObjectSearcher("root\\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness"))
            using (var r = q.Get())
                foreach (ManagementObject o in r) using (o) return Convert.ToInt32(o["CurrentBrightness"]);
        }
        catch (ManagementException) { }
        return -1;
    }

    public static void Regler(int valeur)
    {
        try
        {
            using (var q = new ManagementObjectSearcher("root\\wmi", "SELECT * FROM WmiMonitorBrightnessMethods"))
            using (var r = q.Get())
                foreach (ManagementObject o in r) using (o) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)valeur });
        }
        catch (ManagementException e) { Journal.Noter("ERREUR luminosite " + e.Message); }
    }
}
