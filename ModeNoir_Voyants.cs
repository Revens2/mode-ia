// Mode noir - voyants.
// Clavier, micro coupe, camera : pilote ATKACPI, sans droits admin.
// Alimentation et charge : aucune commande dans la DSDT, il faut parler au controleur embarque
// en administrateur ; ce programme lance pour cela les taches creees par Install-VoyantsEC.ps1.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

static class Voyants
{
    const uint Clavier = 0x00050021, Micro = 0x00040017, Camera = 0x00060079;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string nom, uint acces, uint partage, IntPtr secu, uint mode, uint attributs, IntPtr modele);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] entree, uint tailleE, byte[] sortie, uint tailleS, out uint rendu, IntPtr recouvrement);

    static int Appeler(uint methode, uint appareil, uint valeur)
    {
        using (var h = CreateFile(@"\\.\ATKACPI", 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero))
        {
            if (h.IsInvalid) return -1;
            var e = new byte[16];
            BitConverter.GetBytes(methode).CopyTo(e, 0);
            BitConverter.GetBytes(8u).CopyTo(e, 4);
            BitConverter.GetBytes(appareil).CopyTo(e, 8);
            BitConverter.GetBytes(valeur).CopyTo(e, 12);
            var s = new byte[16];
            uint n;
            return DeviceIoControl(h, 0x0022240C, e, 16, s, 16, out n, IntPtr.Zero) ? BitConverter.ToInt32(s, 0) : -1;
        }
    }

    static int Lire(uint appareil) { return Appeler(0x53545344 /* DSTS */, appareil, 0); }
    static void Ecrire(uint appareil, uint v) { Appeler(0x53564544 /* DEVS */, appareil, v); }

    // ---------- alimentation et charge (VoyantsEC.exe) ----------
    static readonly string Aide = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ModeIA", "VoyantsEC.exe");

    // Rien a lancer si le service les garde deja eteints en permanence (fichier "toujours").
    public static bool CoqueDisponible
    {
        get { return File.Exists(Aide) && !File.Exists(Path.Combine(Path.GetDirectoryName(Aide), "toujours")); }
    }

    // Lance la tache elevee et lui laisse le temps de finir, pour garder l'ordre off puis on.
    public static void Coque(bool allumer)
    {
        var p = Process.Start(new ProcessStartInfo("schtasks.exe",
            "/run /tn ModeIA-Voyants" + (allumer ? "On" : "Off")) { UseShellExecute = false, CreateNoWindow = true });
        p.WaitForExit(10000);
        if (!p.HasExited || p.ExitCode != 0) Journal.Noter("ERREUR voyants alimentation/charge : tache non lancee");
        Thread.Sleep(1500);
    }

    // Etat lisible, pour le journal et les essais.
    public static string Etat()
    {
        return "clavier=" + (Lire(Clavier) & 0x7F) + " micro=" + (Lire(Micro) & 1) + " camera=" + (Lire(Camera) & 1);
    }

    // Eteint et note l'etat d'origine. Rappele regulierement : G-Helper peut rallumer le clavier.
    public static void Eteindre(Dictionary<string, string> etat)
    {
        int k = Lire(Clavier);
        if (k >= 0 && (k & 0x7F) > 0)
        {
            if (!etat.ContainsKey("kbd")) etat["kbd"] = (k & 0x7F).ToString(CultureInfo.InvariantCulture);
            Ecrire(Clavier, 0x80);
        }
        foreach (var v in new[] { new { Nom = "mic", Id = Micro }, new { Nom = "cam", Id = Camera } })
        {
            int s = Lire(v.Id);
            if (s < 0 || (s & 1) == 0) continue;
            etat[v.Nom] = "1";
            Ecrire(v.Id, 0);
        }
    }

    public static void Rallumer(Dictionary<string, string> etat)
    {
        string v;
        if (etat.TryGetValue("kbd", out v)) Ecrire(Clavier, 0x80 | uint.Parse(v, CultureInfo.InvariantCulture));
        if (etat.ContainsKey("mic")) Ecrire(Micro, 1);
        if (etat.ContainsKey("cam")) Ecrire(Camera, 1);
    }
}
