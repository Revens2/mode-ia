// Mode noir - son : haut-parleurs du portable par defaut, volume 100 %, Discord 100 %.
// Jamais 100 % dans un casque ou des ecouteurs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

sealed class Son
{
    // cle "s:<identifiant de session>" -> "volume;muet" avant le mode noir
    public List<string> Monter(Dictionary<string, string> etat)
    {
        var lignes = new List<string>();
        var e = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        IMMDevice defaut;
        e.GetDefaultAudioEndpoint(0, 1, out defaut);
        string idDefaut = null;
        if (defaut != null) defaut.GetId(out idDefaut);

        var cible = HautParleurs(e);
        if (cible == null)
        {
            int forme = defaut == null ? -1 : Forme(defaut);
            if (defaut == null || forme == 3 || forme == 5)
            {
                lignes.Add("⚠ Pas de haut-parleurs : casque branché, volume non touché");
                return lignes;
            }
            cible = defaut;
        }
        string id;
        cible.GetId(out id);

        if (idDefaut != null && idDefaut != id)
        {
            if (!etat.ContainsKey("sortie")) etat["sortie"] = idDefaut;
            Defaut(id);
        }

        var v = Volume(cible);
        float niveau; bool muet; var g = Guid.Empty;
        v.GetMasterVolumeLevelScalar(out niveau);
        v.GetMute(out muet);
        if (!etat.ContainsKey("volume")) etat["volume"] = id + ";" + Texte(niveau, muet);
        v.SetMute(false, ref g);
        v.SetMasterVolumeLevelScalar(1f, ref g);
        lignes.Add("Son à fond sur les haut-parleurs");

        foreach (var s in Sessions(cible))
        {
            float n; bool m;
            s.Value.GetMasterVolume(out n);
            s.Value.GetMute(out m);
            if (!etat.ContainsKey("s:" + s.Key)) etat["s:" + s.Key] = Texte(n, m);
            s.Value.SetMute(false, ref g);
            s.Value.SetMasterVolume(1f, ref g);
        }
        return lignes;
    }

    public void Rendre(Dictionary<string, string> etat)
    {
        var e = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        var g = Guid.Empty;
        string v;
        if (etat.TryGetValue("volume", out v))
        {
            var p = v.Split(';');
            IMMDevice d;
            if (e.GetDevice(p[0], out d) == 0 && d != null)
            {
                foreach (var s in Sessions(d))
                {
                    string av;
                    if (!etat.TryGetValue("s:" + s.Key, out av)) continue;
                    var q = av.Split(';');
                    s.Value.SetMasterVolume(float.Parse(q[0], CultureInfo.InvariantCulture), ref g);
                    s.Value.SetMute(q[1] == "1", ref g);
                }
                var vol = Volume(d);
                vol.SetMasterVolumeLevelScalar(float.Parse(p[1], CultureInfo.InvariantCulture), ref g);
                vol.SetMute(p[2] == "1", ref g);
            }
        }
        if (etat.TryGetValue("sortie", out v))
        {
            IMMDevice d; int statut;
            if (e.GetDevice(v, out d) == 0 && d != null && d.GetState(out statut) == 0 && statut == 1) Defaut(v);
        }
    }

    static string Texte(float n, bool muet) { return n.ToString("0.000", CultureInfo.InvariantCulture) + ";" + (muet ? "1" : "0"); }

    static IMMDevice HautParleurs(IMMDeviceEnumerator e)
    {
        IMMDeviceCollection c; int n;
        e.EnumAudioEndpoints(0, 1 /* actifs */, out c);
        c.GetCount(out n);
        for (int i = 0; i < n; i++)
        {
            IMMDevice d;
            c.Item(i, out d);
            // Haut-parleurs internes = sortie "Speakers" de la carte Realtek
            if (Forme(d) == 1 && Nom(d).IndexOf("Realtek", StringComparison.OrdinalIgnoreCase) >= 0) return d;
        }
        return null;
    }

    static object Propriete(IMMDevice d, Guid groupe, int pid)
    {
        IPropertyStore s;
        d.OpenPropertyStore(0, out s);
        var cle = new PROPERTYKEY { fmtid = groupe, pid = pid };
        PROPVARIANT v;
        s.GetValue(ref cle, out v);
        object r = v.vt == 31 ? (object)Marshal.PtrToStringUni(v.p) : v.vt == 19 ? (object)(int)v.p.ToInt64() : null;
        PropVariantClear(ref v);
        return r;
    }

    static int Forme(IMMDevice d) { var v = Propriete(d, new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 0); return v == null ? -1 : (int)v; }
    static string Nom(IMMDevice d) { return Propriete(d, new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14) as string ?? ""; }

    static IAudioEndpointVolume Volume(IMMDevice d)
    {
        var iid = typeof(IAudioEndpointVolume).GUID; object o;
        d.Activate(ref iid, 23, IntPtr.Zero, out o);
        return (IAudioEndpointVolume)o;
    }

    static List<KeyValuePair<string, ISimpleAudioVolume>> Sessions(IMMDevice d)
    {
        var r = new List<KeyValuePair<string, ISimpleAudioVolume>>();
        var iid = typeof(IAudioSessionManager2).GUID; object o;
        d.Activate(ref iid, 23, IntPtr.Zero, out o);
        IAudioSessionEnumerator liste; int n;
        ((IAudioSessionManager2)o).GetSessionEnumerator(out liste);
        liste.GetCount(out n);
        for (int i = 0; i < n; i++)
        {
            IAudioSessionControl2 s;
            liste.GetSession(i, out s);
            uint pid; string id;
            s.GetProcessId(out pid);
            try { if (pid == 0 || Process.GetProcessById((int)pid).ProcessName != "Discord") continue; }
            catch (ArgumentException) { continue; }
            s.GetSessionInstanceIdentifier(out id);
            r.Add(new KeyValuePair<string, ISimpleAudioVolume>(id.Replace('=', '_'), (ISimpleAudioVolume)s));
        }
        return r;
    }

    static void Defaut(string id)
    {
        var p = (IPolicyConfig)new PolicyConfig();
        for (int role = 0; role < 3; role++) p.SetDefaultEndpoint(id, role);
    }

    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT v);
}

[StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public int pid; }
[StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt, r1, r2, r3; public IntPtr p; public IntPtr p2; }

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
[ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PolicyConfig { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int flux, int masque, out IMMDeviceCollection c);
    [PreserveSig] int GetDefaultAudioEndpoint(int flux, int role, out IMMDevice d);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice d);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out int n);
    [PreserveSig] int Item(int i, out IMMDevice d);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int contexte, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    [PreserveSig] int OpenPropertyStore(int acces, out IPropertyStore s);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetState(out int etat);
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPropertyStore
{
    [PreserveSig] int GetCount(out int n);
    [PreserveSig] int GetAt(int i, out PROPERTYKEY k);
    [PreserveSig] int GetValue(ref PROPERTYKEY k, out PROPVARIANT v);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IntPtr p);
    [PreserveSig] int UnregisterControlChangeNotify(IntPtr p);
    [PreserveSig] int GetChannelCount(out int n);
    [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid g);
    [PreserveSig] int SetMasterVolumeLevelScalar(float v, ref Guid g);
    [PreserveSig] int GetMasterVolumeLevel(out float db);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float v);
    [PreserveSig] int SetChannelVolumeLevel(int c, float db, ref Guid g);
    [PreserveSig] int SetChannelVolumeLevelScalar(int c, float v, ref Guid g);
    [PreserveSig] int GetChannelVolumeLevel(int c, out float db);
    [PreserveSig] int GetChannelVolumeLevelScalar(int c, out float v);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muet, ref Guid g);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muet);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionManager2
{
    [PreserveSig] int GetAudioSessionControl(IntPtr g, int f, out IntPtr c);
    [PreserveSig] int GetSimpleAudioVolume(IntPtr g, int f, out IntPtr v);
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int n);
    [PreserveSig] int GetSession(int i, out IAudioSessionControl2 s);
}

[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionControl2
{
    [PreserveSig] int GetState(out int s);
    [PreserveSig] int GetDisplayName(out IntPtr n);
    [PreserveSig] int SetDisplayName(IntPtr n, IntPtr g);
    [PreserveSig] int GetIconPath(out IntPtr n);
    [PreserveSig] int SetIconPath(IntPtr n, IntPtr g);
    [PreserveSig] int GetGroupingParam(out Guid g);
    [PreserveSig] int SetGroupingParam(ref Guid g, IntPtr c);
    [PreserveSig] int RegisterAudioSessionNotification(IntPtr p);
    [PreserveSig] int UnregisterAudioSessionNotification(IntPtr p);
    [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
    [PreserveSig] int GetProcessId(out uint pid);
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float v, ref Guid g);
    [PreserveSig] int GetMasterVolume(out float v);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muet, ref Guid g);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muet);
}

// Interface non documentee de Windows : seule facon de choisir la sortie par defaut.
[ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IPolicyConfig
{
    void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat();
    void GetProcessingPeriod(); void SetProcessingPeriod(); void GetShareMode(); void SetShareMode();
    void GetPropertyValue(); void SetPropertyValue();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
}
