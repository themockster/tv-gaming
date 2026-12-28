// TV Gaming: moves Steam Big Picture and the sound to the TV, then goes back to the monitor.
// Built with the csc.exe that ships with Windows (.NET Framework, C# 5): see build.ps1.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// ---------------------------------------------------------------- Displays
static class Displays
{
    [StructLayout(LayoutKind.Sequential)]
    public struct LUID { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PathInfo
    {
        public LUID SrcAdapter; public uint SrcId; public uint SrcMode; public uint SrcStatus;
        public LUID TgtAdapter; public uint TgtId; public uint TgtMode;
        public uint OutputTech; public uint Rotation; public uint Scaling;
        public uint RefreshNum; public uint RefreshDen; public uint Scanline;
        public int TgtAvailable; public uint TgtStatus;
        public uint Flags;
    }

    // 48-byte union: the ulongs make sure all of it is copied.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    public struct ModeInfo
    {
        [FieldOffset(0)] public uint InfoType;
        [FieldOffset(4)] public uint Id;
        [FieldOffset(8)] public LUID Adapter;
        [FieldOffset(16)] public ulong U0;
        [FieldOffset(24)] public ulong U1;
        [FieldOffset(32)] public ulong U2;
        [FieldOffset(40)] public ulong U3;
        [FieldOffset(48)] public ulong U4;
        [FieldOffset(56)] public ulong U5;
        [FieldOffset(16)] public uint Width;
        [FieldOffset(20)] public uint Height;
        [FieldOffset(28)] public int X;
        [FieldOffset(32)] public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct TargetName
    {
        public uint Type; public uint Size; public LUID Adapter; public uint Id;
        public uint Flags; public uint OutputTech; public ushort Mfr; public ushort Product; public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DevicePath;
    }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint nPaths, [In, Out] PathInfo[] paths, ref uint nModes, [In, Out] ModeInfo[] modes, IntPtr topology);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint nPaths, [In] PathInfo[] paths, uint nModes, [In] ModeInfo[] modes, uint flags);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref TargetName info);

    const uint ALL = 1, ACTIVE = 2;
    const uint SUPPLIED = 0x20, VALIDATE = 0x40, APPLY = 0x80, SAVE = 0x200, ALLOW = 0x400;
    const uint EXTEND = 0x4;

    public class Config { public PathInfo[] Paths; public ModeInfo[] Modes; }

    static Config Query(uint flags)
    {
        for (int i = 0; i < 5; i++)
        {
            uint np, nm;
            int r = GetDisplayConfigBufferSizes(flags, out np, out nm);
            if (r != 0) throw new Exception("GetDisplayConfigBufferSizes: error " + r);
            PathInfo[] p = new PathInfo[np]; ModeInfo[] m = new ModeInfo[nm];
            r = QueryDisplayConfig(flags, ref np, p, ref nm, m, IntPtr.Zero);
            if (r == 122) continue; // the setup changed between the two calls
            if (r != 0) throw new Exception("QueryDisplayConfig: error " + r);
            Array.Resize(ref p, (int)np); Array.Resize(ref m, (int)nm);
            return new Config { Paths = p, Modes = m };
        }
        throw new UserError("The display setup keeps changing.", "La configuration des écrans change sans arrêt.");
    }

    public static Config Current() { return Query(ACTIVE); }

    static string NameOf(PathInfo p)
    {
        TargetName t = new TargetName();
        t.Type = 2; t.Size = (uint)Marshal.SizeOf(typeof(TargetName));
        t.Adapter = p.TgtAdapter; t.Id = p.TgtId;
        if (DisplayConfigGetDeviceInfo(ref t) != 0) return "";
        if (!string.IsNullOrEmpty(t.Name)) return t.Name;
        // Laptop panels usually report no name.
        bool builtIn = t.OutputTech == 0x80000000 || t.OutputTech == 6 || t.OutputTech == 11 || t.OutputTech == 13;
        return builtIn ? "Built-in display" : "Display " + t.Mfr.ToString("X4") + "-" + t.Product.ToString("X4");
    }

    // Every connected screen, even those Windows is not using.
    public static List<string> Connected()
    {
        List<string> names = new List<string>();
        Dictionary<string, bool> seen = new Dictionary<string, bool>();
        foreach (PathInfo p in Query(ALL).Paths)
        {
            if (p.TgtAvailable == 0) continue;
            string key = p.TgtAdapter.Low + ":" + p.TgtAdapter.High + ":" + p.TgtId;
            if (seen.ContainsKey(key)) continue;
            seen[key] = true;
            string n = NameOf(p);
            if (n != "" && !names.Contains(n)) names.Add(n);
        }
        return names;
    }

    static int IndexOf(Config c, string name)
    {
        for (int i = 0; i < c.Paths.Length; i++) if (NameOf(c.Paths[i]) == name) return i;
        return -1;
    }

    public static bool IsActive(string name) { return IndexOf(Current(), name) >= 0; }

    public static Rectangle BoundsOf(string name)
    {
        Config c = Current();
        int i = IndexOf(c, name);
        if (i < 0) return Rectangle.Empty;
        ModeInfo m = c.Modes[c.Paths[i].SrcMode];
        return new Rectangle(m.X, m.Y, (int)m.Width, (int)m.Height);
    }

    static bool IsCloned(Config c, int tv)
    {
        for (int i = 0; i < c.Paths.Length; i++)
            if (i != tv && c.Paths[i].SrcMode == c.Paths[tv].SrcMode) return true;
        return false;
    }

    static Config BuildTv(Config c, int tv, bool tvOnly)
    {
        if (tvOnly)
        {
            PathInfo p = c.Paths[tv];
            ModeInfo src = c.Modes[p.SrcMode], tgt = c.Modes[p.TgtMode];
            src.X = 0; src.Y = 0;
            p.SrcMode = 0; p.TgtMode = 1;
            return new Config { Paths = new PathInfo[] { p }, Modes = new ModeInfo[] { src, tgt } };
        }
        // The main screen is the one at (0,0): shift the whole desktop.
        ModeInfo[] modes = (ModeInfo[])c.Modes.Clone();
        int dx = modes[c.Paths[tv].SrcMode].X, dy = modes[c.Paths[tv].SrcMode].Y;
        for (int i = 0; i < modes.Length; i++)
            if (modes[i].InfoType == 1) { modes[i].X -= dx; modes[i].Y -= dy; }
        return new Config { Paths = (PathInfo[])c.Paths.Clone(), Modes = modes };
    }

    // Is the TV still the main screen (and the only one, if asked)?
    public static bool IsTvLayout(string name, bool tvOnly)
    {
        Config c = Current();
        int i = IndexOf(c, name);
        if (i < 0 || (tvOnly && c.Paths.Length != 1)) return false;
        ModeInfo m = c.Modes[c.Paths[i].SrcMode];
        return m.X == 0 && m.Y == 0;
    }

    static byte[] ToBytes<T>(T[] a)
    {
        byte[] b = new byte[a.Length * Marshal.SizeOf(typeof(T))];
        GCHandle h = GCHandle.Alloc(a, GCHandleType.Pinned);
        try { Marshal.Copy(h.AddrOfPinnedObject(), b, 0, b.Length); } finally { h.Free(); }
        return b;
    }
    static T[] FromBytes<T>(byte[] b)
    {
        T[] a = new T[b.Length / Marshal.SizeOf(typeof(T))];
        GCHandle h = GCHandle.Alloc(a, GCHandleType.Pinned);
        try { Marshal.Copy(b, 0, h.AddrOfPinnedObject(), b.Length); } finally { h.Free(); }
        return a;
    }

    public static void SaveFile(Config c, string file)
    {
        List<string> l = new List<string>();
        l.Add(Convert.ToBase64String(ToBytes(c.Paths)));
        l.Add(Convert.ToBase64String(ToBytes(c.Modes)));
        foreach (PathInfo p in c.Paths) l.Add(NameOf(p));
        File.WriteAllLines(file, l.ToArray());
    }

    // Windows renumbers graphics adapters at every boot: find each screen by its name.
    public static Config LoadFile(string file)
    {
        if (!File.Exists(file)) return null;
        string[] l = File.ReadAllLines(file);
        Config c = new Config { Paths = FromBytes<PathInfo>(Convert.FromBase64String(l[0])), Modes = FromBytes<ModeInfo>(Convert.FromBase64String(l[1])) };
        PathInfo[] all = Query(ALL).Paths;
        bool[] here = new bool[c.Paths.Length];
        for (int i = 0; i < c.Paths.Length; i++)
        {
            LUID old = c.Paths[i].TgtAdapter, now = old;
            bool found = false;
            foreach (PathInfo p in all)
                if (p.TgtAvailable != 0 && p.TgtId == c.Paths[i].TgtId && NameOf(p) == l[2 + i]) { now = p.TgtAdapter; found = true; break; }
            here[i] = found;
            if (!found) continue; // unplugged or still waking up
            c.Paths[i].TgtAdapter = c.Paths[i].SrcAdapter = now;
            c.Modes[c.Paths[i].SrcMode].Adapter = c.Modes[c.Paths[i].TgtMode].Adapter = now;
        }
        return Keep(c, delegate(int i) { return here[i]; });
    }

    public static List<string> NamesInFile(string file)
    {
        List<string> names = new List<string>();
        if (File.Exists(file)) { string[] l = File.ReadAllLines(file); for (int i = 2; i < l.Length; i++) names.Add(l[i]); }
        return names;
    }
    public static int ValidateConfig(Config c) { return c == null ? -1 : Set(c, VALIDATE); }

    static int Set(Config c, uint flags)
    {
        return SetDisplayConfig((uint)c.Paths.Length, c.Paths, (uint)c.Modes.Length, c.Modes, SUPPLIED | ALLOW | flags);
    }

    // Asks the driver whether the change would be accepted, without changing anything.
    public static int Validate(string name, bool tvOnly)
    {
        Config c = Current();
        int i = IndexOf(c, name);
        return i < 0 ? -1 : Set(BuildTv(c, i, tvOnly), VALIDATE);
    }

    // Saved in Windows: otherwise a full-screen game losing focus brings the old setup back.
    // The original setup is kept in a file and restored even after a crash or a reboot.
    public static void SwitchToTv(string name, bool tvOnly)
    {
        Config c = Current();
        int tv = IndexOf(c, name);
        if (tv < 0 || IsCloned(c, tv))
        {
            int e = SetDisplayConfig(0, null, 0, null, APPLY | EXTEND);
            if (e != 0) e = SetDisplayConfig(0, null, 0, null, APPLY | 0xF); // only one screen connected: last known layout
            if (e != 0) throw new UserError("Could not enable the TV (error " + e + ").", "Impossible d'activer la télé (erreur " + e + ").");
            for (int i = 0; i < 20; i++)
            {
                Thread.Sleep(500);
                c = Current(); tv = IndexOf(c, name);
                if (tv >= 0) break;
            }
            if (tv < 0) throw new UserError("The TV is connected, but Windows will not enable it.", "La télé est branchée, mais Windows ne l'active pas.");
        }
        int r = Set(BuildTv(c, tv, tvOnly), APPLY | SAVE);
        if (r != 0) throw new UserError("The display change was rejected (error " + r + ").", "Le changement d'écran a été refusé (erreur " + r + ").");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SourceName
    {
        public uint Type; public uint Size; public LUID Adapter; public uint Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Gdi;
    }
    // Undocumented requests (-3 read, -4 write), the same ones the Windows Display page uses.
    [StructLayout(LayoutKind.Sequential)]
    struct ScaleGet { public int Type; public uint Size; public LUID Adapter; public uint Id; public int Min, Cur, Max; }
    [StructLayout(LayoutKind.Sequential)]
    struct ScaleSet { public int Type; public uint Size; public LUID Adapter; public uint Id; public int Value; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        public ushort Spec, Driver, Size, Extra; public uint Fields; public int X, Y; public uint Orient, FixedOut;
        public short Color, Duplex, YRes, TT, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public ushort LogPixels; public uint Bpp, Width, Height, Flags, Hz, A, B, C, D, E, F, G, H;
    }
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SourceName info);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref ScaleGet info);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref ScaleSet info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string dev, int i, ref DevMode m);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsExW(string dev, ref DevMode m, IntPtr h, uint flags, IntPtr l);

    static bool FindPath(string name, out PathInfo p)
    {
        Config c = Current();
        int i = IndexOf(c, name);
        p = i < 0 ? new PathInfo() : c.Paths[i];
        return i >= 0;
    }

    // 4K when the TV offers it, otherwise its largest resolution.
    public static Size PickSize(IEnumerable<Size> offered)
    {
        Size best = Size.Empty;
        foreach (Size z in offered)
        {
            if (z.Width == 3840 && z.Height == 2160) return z;
            if ((long)z.Width * z.Height > (long)best.Width * best.Height) best = z;
        }
        return best;
    }

    static Size BestSize(string gdi)
    {
        List<Size> l = new List<Size>();
        DevMode m = new DevMode(); m.Size = (ushort)Marshal.SizeOf(typeof(DevMode));
        for (int i = 0; EnumDisplaySettingsW(gdi, i, ref m); i++)
            if ((m.Flags & 2) == 0) l.Add(new Size((int)m.Width, (int)m.Height)); // 2 = interlaced
        return PickSize(l);
    }

    static string GdiName(string name)
    {
        PathInfo p;
        if (!FindPath(name, out p)) return null;
        SourceName n = new SourceName();
        n.Type = 1; n.Size = (uint)Marshal.SizeOf(typeof(SourceName)); n.Adapter = p.SrcAdapter; n.Id = p.SrcId;
        return DisplayConfigGetDeviceInfo(ref n) == 0 ? n.Gdi : null;
    }

    public static uint HzOf(string name)
    {
        string gdi = GdiName(name);
        DevMode m = new DevMode(); m.Size = (ushort)Marshal.SizeOf(typeof(DevMode));
        return gdi != null && EnumDisplaySettingsW(gdi, -1, ref m) ? m.Hz : 0;
    }

    public static bool IsWanted(string name, bool hz120)
    {
        string gdi = GdiName(name);
        return gdi != null && BoundsOf(name).Size == BestSize(gdi) && (!hz120 || HzOf(name) >= 119);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayDevice
    {
        public uint Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevicesW(string dev, uint i, ref DisplayDevice d, uint flags);

    // Identifier used by Unreal games: MONITOR\ABC1234\{...}\0003
    public static string MonitorId(string name)
    {
        string gdi = GdiName(name);
        DisplayDevice d = new DisplayDevice(); d.Size = (uint)Marshal.SizeOf(typeof(DisplayDevice));
        return gdi != null && EnumDisplayDevicesW(gdi, 0, ref d, 0) ? d.Id : null;
    }

    // Keeps the current refresh rate if that resolution has it, otherwise the highest up to 60 Hz.
    public static bool ForceBest(string name, bool hz120, bool testOnly)
    {
        PathInfo p;
        if (!FindPath(name, out p)) return false;
        SourceName n = new SourceName();
        n.Type = 1; n.Size = (uint)Marshal.SizeOf(typeof(SourceName)); n.Adapter = p.SrcAdapter; n.Id = p.SrcId;
        if (DisplayConfigGetDeviceInfo(ref n) != 0) return false;

        DevMode m = new DevMode(); m.Size = (ushort)Marshal.SizeOf(typeof(DevMode));
        if (!EnumDisplaySettingsW(n.Gdi, -1, ref m)) return false;
        uint current = m.Hz, best = 0;
        Size want = BestSize(n.Gdi);
        for (int i = 0; EnumDisplaySettingsW(n.Gdi, i, ref m); i++)
        {
            if (m.Width != want.Width || m.Height != want.Height || (m.Flags & 2) != 0) continue;
            if (hz120)
            {
                if (m.Hz == 120 || (m.Hz == 119 && best != 120)) best = m.Hz;
                continue;
            }
            if (m.Hz == current && current <= 60) { best = current; break; }
            if (m.Hz <= 60 && m.Hz > best) best = m.Hz;
        }
        if (best == 0) return false;
        m = new DevMode(); m.Size = (ushort)Marshal.SizeOf(typeof(DevMode));
        m.Fields = 0x80000 | 0x100000 | 0x400000; m.Width = (uint)want.Width; m.Height = (uint)want.Height; m.Hz = best;
        return ChangeDisplaySettingsExW(n.Gdi, ref m, IntPtr.Zero, testOnly ? 2u : 1u, IntPtr.Zero) == 0;
    }

    // Scale in steps relative to the one Windows recommends; min = 100%.
    public static bool GetScale(string name, out int min, out int current)
    {
        min = current = 0;
        PathInfo p;
        if (!FindPath(name, out p)) return false;
        ScaleGet g = new ScaleGet();
        g.Type = -3; g.Size = (uint)Marshal.SizeOf(typeof(ScaleGet)); g.Adapter = p.SrcAdapter; g.Id = p.SrcId;
        if (DisplayConfigGetDeviceInfo(ref g) != 0) return false;
        min = g.Min; current = g.Cur;
        return true;
    }

    public static bool SetScale(string name, int value)
    {
        PathInfo p;
        if (!FindPath(name, out p)) return false;
        ScaleSet v = new ScaleSet();
        v.Type = -4; v.Size = (uint)Marshal.SizeOf(typeof(ScaleSet)); v.Adapter = p.SrcAdapter; v.Id = p.SrcId; v.Value = value;
        return DisplayConfigSetDeviceInfo(ref v) == 0;
    }

    // Is a screen other than the TV connected? Is it the main one?
    static string Other(string tv)
    {
        foreach (string n in Connected()) if (n != tv) return n;
        return null;
    }
    public static bool OnMonitor(string tv)
    {
        Config c = Current();
        int t = IndexOf(c, tv);
        if (t >= 0 && IsCloned(c, t)) return false;
        for (int i = 0; i < c.Paths.Length; i++)
        {
            ModeInfo m = c.Modes[c.Paths[i].SrcMode];
            if (i != t && NameOf(c.Paths[i]) != "" && m.X == 0 && m.Y == 0) return true;
        }
        return false;
    }
    public static bool MonitorConnected(string tv) { return Other(tv) != null; }

    // At the desktop: monitors only, TV disabled. The desktop never extends to the TV.
    public static bool MonitorAlone(string tv) { return OnMonitor(tv) && !IsActive(tv); }

    // Same layout with only the screens accepted by keep. The main screen must sit at (0,0).
    public static Config Keep(Config c, Predicate<int> keep)
    {
        List<PathInfo> paths = new List<PathInfo>();
        List<ModeInfo> modes = new List<ModeInfo>();
        Dictionary<uint, uint> map = new Dictionary<uint, uint>();
        for (int i = 0; i < c.Paths.Length; i++)
        {
            if (!keep(i)) continue;
            PathInfo p = c.Paths[i];
            foreach (uint m in new uint[] { p.SrcMode, p.TgtMode })
                if (!map.ContainsKey(m)) { map[m] = (uint)modes.Count; modes.Add(c.Modes[m]); }
            p.SrcMode = map[p.SrcMode]; p.TgtMode = map[p.TgtMode];
            paths.Add(p);
        }
        if (paths.Count == 0) return null;
        int dx = modes[(int)paths[0].SrcMode].X, dy = modes[(int)paths[0].SrcMode].Y;
        foreach (PathInfo p in paths)
            if (modes[(int)p.SrcMode].X == 0 && modes[(int)p.SrcMode].Y == 0) dx = dy = 0;
        for (int i = 0; i < modes.Count; i++)
            if (modes[i].InfoType == 1) { ModeInfo m = modes[i]; m.X -= dx; m.Y -= dy; modes[i] = m; }
        return new Config { Paths = paths.ToArray(), Modes = modes.ToArray() };
    }

    // Every monitor of a layout, in place, without the TV.
    public static Config WithoutTv(Config c, string tv)
    {
        return c == null ? null : Keep(c, delegate(int i) { string n = NameOf(c.Paths[i]); return n != "" && n != tv; });
    }

    // Are all the monitors of the saved layout connected? And are the connected ones all in use?
    public static bool AllConnected(List<string> monitors)
    {
        List<string> now = Connected();
        foreach (string n in monitors) if (!now.Contains(n)) return false;
        return true;
    }
    public static bool ConnectedOnesActive(List<string> monitors)
    {
        List<string> now = Connected();
        foreach (string n in monitors) if (now.Contains(n) && !IsActive(n)) return false;
        return true;
    }

    // Puts the monitors back, turns the TV off in Windows and checks the result. False = try again later.
    public static bool GoHome(string tv, Config home)
    {
        if (!MonitorConnected(tv)) return false; // screens off or still waking up
        home = WithoutTv(home, tv);
        if (home != null && Set(home, APPLY | SAVE) == 0)
        {
            Thread.Sleep(1000);
            if (MonitorAlone(tv)) return true;
        }
        // No usable saved layout: enable everything, then drop the TV.
        Config c = Current();
        int t = IndexOf(c, tv);
        home = t >= 0 && IsCloned(c, t) ? null : WithoutTv(c, tv);
        if (home == null)
        {
            SetDisplayConfig(0, null, 0, null, APPLY | EXTEND);
            for (int i = 0; i < 20 && home == null; i++) { Thread.Sleep(500); home = WithoutTv(Current(), tv); }
        }
        if (home == null) return false;
        if (Set(home, APPLY | SAVE) != 0 && Set(Keep(home, delegate(int i) { return i == 0; }), APPLY | SAVE) != 0) return false; // at least one monitor
        Thread.Sleep(1000);
        return MonitorAlone(tv);
    }

    public static bool Restore(Config saved)
    {
        if (saved != null && Set(saved, APPLY | SAVE) == 0) return true;
        return SetDisplayConfig(0, null, 0, null, APPLY | EXTEND) == 0;
    }
}

// ---------------------------------------------------------------- Sound
static class Audio
{
    [StructLayout(LayoutKind.Sequential)] struct PropKey { public Guid Fmt; public int Pid; }
    [StructLayout(LayoutKind.Sequential)] struct PropVariant { public ushort Vt; public ushort R1, R2, R3; public IntPtr P; public IntPtr P2; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class EnumeratorClass { }
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] class PolicyClass { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out ICollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICollection
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int Item(int i, out IDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, out IntPtr o);
        [PreserveSig] int OpenPropertyStore(int access, out IStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IStore
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int GetAt(int i, out PropKey k);
        [PreserveSig] int GetValue(ref PropKey k, out PropVariant v);
    }
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        void N1(); void N2(); void N3(); void N4(); void N5(); void N6(); void N7(); void N8(); void N9(); void N10();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);

    static IEnumerator Enumerator() { return (IEnumerator)(object)new EnumeratorClass(); }

    public static Dictionary<string, string> Outputs() // id -> name
    {
        Dictionary<string, string> result = new Dictionary<string, string>();
        ICollection c; int n;
        if (Enumerator().EnumAudioEndpoints(0, 1, out c) != 0) return result;
        c.GetCount(out n);
        for (int i = 0; i < n; i++)
        {
            IDevice d; string id; IStore s;
            if (c.Item(i, out d) != 0 || d.GetId(out id) != 0 || d.OpenPropertyStore(0, out s) != 0) continue;
            PropKey k = new PropKey { Fmt = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Pid = 14 };
            PropVariant v;
            if (s.GetValue(ref k, out v) != 0) continue;
            result[id] = v.Vt == 31 ? Marshal.PtrToStringUni(v.P) : "";
            PropVariantClear(ref v);
        }
        return result;
    }

    public static string[] Defaults()
    {
        string[] ids = new string[3];
        for (int role = 0; role < 3; role++)
        {
            IDevice d; string id;
            ids[role] = Enumerator().GetDefaultAudioEndpoint(0, role, out d) == 0 && d.GetId(out id) == 0 ? id : "";
        }
        return ids;
    }

    public static bool SetDefault(string id, int role)
    {
        return ((IPolicyConfig)(object)new PolicyClass()).SetDefaultEndpoint(id, role) == 0;
    }

    public static string FindFor(string monitor)
    {
        foreach (KeyValuePair<string, string> o in Outputs())
            if (o.Value.IndexOf(monitor, StringComparison.OrdinalIgnoreCase) >= 0) return o.Key;
        return null;
    }

    // The HDMI output can take a few seconds to appear after a display change.
    public static bool SwitchTo(string monitor, int timeoutMs)
    {
        for (int t = 0; ; t += 500)
        {
            string id = FindFor(monitor);
            if (id != null)
            {
                bool ok = true;
                for (int role = 0; role < 3; role++) ok &= SetDefault(id, role);
                return ok;
            }
            if (t >= timeoutMs) return false;
            Thread.Sleep(500);
        }
    }

    public static bool Restore(string[] ids, int timeoutMs)
    {
        for (int t = 0; ; t += 500)
        {
            Dictionary<string, string> present = Outputs();
            bool all = true;
            for (int role = 0; role < 3 && role < ids.Length; role++)
                if (ids[role] != "" && !present.ContainsKey(ids[role])) all = false;
            if (all || t >= timeoutMs)
            {
                for (int role = 0; role < 3 && role < ids.Length; role++)
                    if (ids[role] != "" && present.ContainsKey(ids[role])) all &= SetDefault(ids[role], role);
                return all;
            }
            Thread.Sleep(500);
        }
    }
}

// ---------------------------------------------------------------- Steam
static class SteamApp
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);

    public static bool Installed()
    {
        using (RegistryKey k = Registry.ClassesRoot.OpenSubKey(@"steam\Shell\Open\Command")) return k != null;
    }

    public static void Open(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    public static IntPtr BigPictureWindow()
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (!IsWindowVisible(h)) return true;
            StringBuilder s = new StringBuilder(256);
            GetWindowText(h, s, 256);
            if (s.ToString().IndexOf("Big Picture", StringComparison.OrdinalIgnoreCase) < 0) return true;
            uint pid; GetWindowThreadProcessId(h, out pid);
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                    if (!p.ProcessName.StartsWith("steam", StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { return true; }
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    public static bool GameRunning()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
        {
            object v = k == null ? null : k.GetValue("RunningAppID");
            return v is int && (int)v != 0;
        }
    }

    public static void PlaceOn(IntPtr h, Rectangle b)
    {
        // Coordinates in real pixels, whatever the scale of each screen.
        IntPtr old = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            RECT r;
            if (IsIconic(h)) ShowWindow(h, 9);
            if (!GetWindowRect(h, out r)) return;
            if (r.L == b.X && r.T == b.Y && r.R == b.Right && r.B == b.Bottom) return;
            SetWindowPos(h, IntPtr.Zero, b.X, b.Y, b.Width, b.Height, 0x4 | 0x10 | 0x4000);
        }
        finally { SetThreadDpiAwarenessContext(old); }
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    static IntPtr lastWindow;

    // If the Game Bar still comes to the front, close it and give focus back to the game.
    public static void KickGameBar()
    {
        IntPtr h = GetForegroundWindow();
        if (h == IntPtr.Zero || h == lastWindow) return;
        uint pid; GetWindowThreadProcessId(h, out pid);
        try
        {
            using (Process p = Process.GetProcessById((int)pid))
            {
                if (p.ProcessName.IndexOf("GameBar", StringComparison.OrdinalIgnoreCase) < 0) { lastWindow = h; return; }
                Store.Log("Game Bar came to the front (" + p.ProcessName + "): closed.");
                p.Kill();
            }
            if (lastWindow != IntPtr.Zero) SetForegroundWindow(lastWindow);
        }
        catch (Exception e) { Store.Log("Game Bar: " + e.Message); }
    }

    public static void Focus(IntPtr h) { SetForegroundWindow(h); }
}

// ---------------------------------------------------------------- Language
static class L
{
    public static volatile bool French; // English by default
    public static string T(string english, string french) { return French ? french : english; }
}

// An error shown to the user; Message is the English text.
class UserError : Exception
{
    public readonly string French;
    public UserError(string english, string french) : base(english) { French = french; }
}

// ---------------------------------------------------------------- Settings and session
static class Store
{
    public static readonly string Dir = FindDir();
    static readonly string SettingsFile = Named("settings.ini", "reglages.ini");
    static readonly string SessionFile = Path.Combine(Dir, "session.tmp");
    static readonly string ScreensFile = Named("monitor-layout.txt", "moniteur-ecrans.txt");
    static readonly string AudioFile = Named("monitor-sound.txt", "moniteur-son.txt");
    const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    static readonly string LogFile = Named("log.txt", "journal.txt");
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // Portable when a settings file sits next to the program, otherwise in the user's own data folder.
    static string FindDir()
    {
        string here = AppDomain.CurrentDomain.BaseDirectory;
        if (File.Exists(Path.Combine(here, "settings.ini")) || File.Exists(Path.Combine(here, "reglages.ini"))) return here;
        string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TV Gaming");
        Directory.CreateDirectory(d);
        return d;
    }
    // The first versions used French file names: keep using those files where they exist.
    static string Named(string name, string old)
    {
        string o = Path.Combine(Dir, old);
        return File.Exists(o) ? o : Path.Combine(Dir, name);
    }

    public static string Tv = "";
    public static bool TvOnly = true, Games = true;
    public static bool Hz120, Hz120Ok, Pad = true, AutoTv;
    static long combo = (long)global::Pad.Default;
    public static ulong Combo { get { return (ulong)Interlocked.Read(ref combo); } set { Interlocked.Exchange(ref combo, (long)value); } }
    // True from the moment the TV becomes the main screen until the monitors are restored with the TV connected:
    // otherwise Windows brings the TV layout back at the next wake-up.
    public static bool Dirty;
    // Original values to restore after TV mode ("" = nothing to restore). They survive a crash.
    public static string OldScale = "", OldScaleTv = "", OldGameBar = "";

    public static void Load()
    {
        if (!File.Exists(SettingsFile)) return;
        foreach (string line in File.ReadAllLines(SettingsFile))
        {
            int i = line.IndexOf('=');
            if (i < 0) continue;
            string k = line.Substring(0, i), v = line.Substring(i + 1);
            if (k == "tv" || k == "tele") Tv = v;
            if (k == "language" || k == "langue") L.French = v == "fr";
            if (k == "tv_only" || k == "eteindre_moniteur") TvOnly = v == "1";
            ulong c;
            if (k == "combination" && ulong.TryParse(v, out c) && global::Pad.Count(c) >= 2) Combo = c;
            if (k == "games") Games = v == "1";
            if (k == "hz120") Hz120 = v == "1";
            if (k == "hz120_confirmed" || k == "hz120_confirme") Hz120Ok = v == "1";
            if (k == "controller" || k == "manette") Pad = v == "1";
            if (k == "start_with_tv" || k == "lancer_avec_tele") AutoTv = v == "1";
            if (k == "restore_pending" || k == "moniteur_a_remettre") Dirty = v == "1";
            if (k == "original_scale" || k == "echelle_origine") OldScale = v;
            if (k == "original_scale_tv" || k == "echelle_tele") OldScaleTv = v;
            if (k == "original_gamebar" || k == "gamebar_origine") OldGameBar = v;
        }
    }
    public static void Save()
    {
        lock (SettingsFile)
            File.WriteAllLines(SettingsFile, new string[] { "language=" + (L.French ? "fr" : "en"), "tv=" + Tv, "tv_only=" + (TvOnly ? "1" : "0"),
                "hz120=" + (Hz120 ? "1" : "0"), "hz120_confirmed=" + (Hz120Ok ? "1" : "0"),
                "controller=" + (Pad ? "1" : "0"), "start_with_tv=" + (AutoTv ? "1" : "0"),
                "combination=" + Combo, "games=" + (Games ? "1" : "0"), "restore_pending=" + (Dirty ? "1" : "0"),
                "original_scale=" + OldScale, "original_scale_tv=" + OldScaleTv, "original_gamebar=" + OldGameBar });
    }

    public static bool Auto
    {
        get { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("TV Gaming") != null; }
        set
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (value) k.SetValue("TV Gaming", "\"" + Application.ExecutablePath + "\" --background");
                else k.DeleteValue("TV Gaming", false);
        }
    }

    // Brings the right sound output back if the PC crashes during TV mode.
    // The monitor layout and sound are kept for good, and never replaced by those of the TV.
    public static void SaveHome(string tv)
    {
        if (Displays.OnMonitor(tv)) Displays.SaveFile(Displays.Current(), ScreensFile);
        else Log("Started with the TV already main: last monitor layout kept.");
        string[] now = Audio.Defaults();
        string tvSound = Audio.FindFor(tv);
        if (tvSound == null || Array.IndexOf(now, tvSound) < 0) File.WriteAllLines(AudioFile, now);
    }
    public static bool HasHome { get { return File.Exists(ScreensFile); } }
    public static string[] HomeAudio() { return File.Exists(AudioFile) ? File.ReadAllLines(AudioFile) : Audio.Defaults(); }

    public static void SaveSession(string[] audio)
    {
        File.WriteAllLines(SessionFile, audio);
        // If the PC restarts during TV mode, screens and sound are restored at sign-in.
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunOnceKey))
            k.SetValue("TV Gaming", "\"" + Application.ExecutablePath + "\" --restore");
    }
    public static string[] LoadSession() { return File.Exists(SessionFile) ? File.ReadAllLines(SessionFile) : null; }
    public static Displays.Config LoadScreens() { return Displays.LoadFile(ScreensFile); }
    public static List<string> HomeMonitors() { List<string> l = Displays.NamesInFile(ScreensFile); l.Remove(Tv); return l; }
    public static void ClearSession()
    {
        File.Delete(SessionFile);
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunOnceKey)) k.DeleteValue("TV Gaming", false);
    }

    public static void Log(string s)
    {
        try
        {
            if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 200000) File.Delete(LogFile);
            File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + s + Environment.NewLine);
        }
        catch { }
    }
}

// ---------------------------------------------------------------- Windows settings changed during TV mode
static class Tweaks
{
    const string BarKey = @"Software\Microsoft\GameBar", BarValue = "UseNexusForGameBarEnabled";

    // The Xbox button opens both the Game Bar and the Steam menu: keep it for Steam.
    public static void BlockGameBar()
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(BarKey))
        {
            if (Store.OldGameBar == "")
            {
                object v = k.GetValue(BarValue);
                Store.OldGameBar = v is int ? v.ToString() : "absent";
                Store.Save();
            }
            k.SetValue(BarValue, 0, RegistryValueKind.DWord);
        }
        // A running Game Bar keeps the old setting; Windows restarts it when needed.
        foreach (Process p in Process.GetProcessesByName("GameBar"))
            using (p) try { p.Kill(); } catch (Exception e) { Store.Log("Game Bar: " + e.Message); }
    }

    public static void RestoreGameBar()
    {
        if (Store.OldGameBar == "") return;
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(BarKey))
        {
            int v;
            if (int.TryParse(Store.OldGameBar, out v)) k.SetValue(BarValue, v, RegistryValueKind.DWord);
            else k.DeleteValue(BarValue, false);
        }
        Store.OldGameBar = ""; Store.Save();
    }

    // At 300%, many games believe a 4K TV is 1280x720: real 4K needs 100%.
    public static bool FullScale(string tv)
    {
        int min, cur;
        if (!Displays.GetScale(tv, out min, out cur)) return false;
        if (cur == min) return true;
        if (Store.OldScale == "") { Store.OldScale = cur.ToString(); Store.OldScaleTv = tv; Store.Save(); }
        return Displays.SetScale(tv, min);
    }

    // No effect while the TV is inactive; tried again the next time it appears.
    public static void RestoreScale()
    {
        int v;
        if (!int.TryParse(Store.OldScale, out v)) return;
        // Windows can accept then forget the scale while screens are still moving: read it back.
        for (int i = 0; i < 4; i++)
        {
            int min, cur;
            if (!Displays.SetScale(Store.OldScaleTv, v)) return;
            Thread.Sleep(500);
            if (!Displays.GetScale(Store.OldScaleTv, out min, out cur) || cur != v) continue;
            Store.OldScale = Store.OldScaleTv = ""; Store.Save();
            return;
        }
        Store.Log("The TV scale could not be restored.");
    }
}

// ---------------------------------------------------------------- Keys left pressed by Steam
static class Keyboard
{
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    static readonly byte[] keys = { 0x09, 0x1B, 0xA4, 0xA5, 0xA2, 0xA3, 0xA0, 0xA1, 0x5B, 0x5C }; // Tab, Esc, Alt, Ctrl, Shift, Windows

    static uint Extended(byte vk) { return vk == 0xA5 || vk == 0xA3 || vk == 0x5B || vk == 0x5C ? 1u : 0u; }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowTextLengthW(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h, int i);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);

    static bool IsSwitcher(IntPtr h)
    {
        StringBuilder c = new StringBuilder(128);
        GetClassNameW(h, c, 128);
        string n = c.ToString();
        return n.StartsWith("DFAltTabWindow") /* DisplayFusion */ || n == "XamlExplorerHostIslandWindow" || n == "MultitaskingViewFrame" || n == "TaskSwitcherWnd";
    }

    static bool SwitcherOpen() { return IsSwitcher(GetForegroundWindow()); }

    // The first real window below the switcher, otherwise the desktop.
    static IntPtr WindowBelow()
    {
        IntPtr found = GetShellWindow();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            int cloaked;
            if (!IsWindowVisible(h) || IsIconic(h) || IsSwitcher(h) || GetWindowTextLengthW(h) == 0) return true;
            if ((GetWindowLongW(h, -20) & 0x080000A0) != 0) return true; // tool, click-through or non-activatable windows
            if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    // The DisplayFusion one ignores simulated keys: it closes when another window takes focus.
    static void CloseSwitcher()
    {
        for (int i = 0; i < 5 && SwitcherOpen(); i++)
        {
            uint pid, other = GetWindowThreadProcessId(GetForegroundWindow(), out pid), me = GetCurrentThreadId();
            AttachThreadInput(me, other, true);
            try { SetForegroundWindow(WindowBelow()); } finally { AttachThreadInput(me, other, false); }
            Thread.Sleep(200);
        }
    }

    // ---- During TV mode, the Alt+Tab simulated by Steam is stopped before it opens a switcher.
    // Only keys simulated by a program are concerned; the real keyboard keeps its Alt+Tab.
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookExW(int id, HookProc f, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint thread, int m, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string name);
    static readonly HookProc guard = Guard; // kept in memory while Windows can call it
    static Thread guardThread; static uint guardId; static volatile int blocked;
    static bool altDown, tabBlocked;

    static IntPtr Guard(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            int vk = Marshal.ReadInt32(l), flags = Marshal.ReadInt32(l, 8);
            bool up = (flags & 0x80) != 0, simulated = (flags & 0x10) != 0;
            if (vk == 0x12 || vk == 0xA4 || vk == 0xA5) altDown = !up;
            if (vk == 0x09 && simulated)
            {
                if (!up && (altDown || (flags & 0x20) != 0)) { tabBlocked = true; blocked++; return new IntPtr(1); }
                if (up && tabBlocked) { tabBlocked = false; return new IntPtr(1); }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    public static void StartGuard()
    {
        StopGuard();
        ManualResetEvent ready = new ManualResetEvent(false);
        blocked = 0; altDown = tabBlocked = false;
        guardThread = new Thread(delegate()
        {
            IntPtr h = SetWindowsHookExW(13, guard, GetModuleHandleW(null), 0);
            if (h == IntPtr.Zero) Store.Log("Could not block Alt+Tab (error " + Marshal.GetLastWin32Error() + ").");
            guardId = GetCurrentThreadId();
            Application.DoEvents(); // creates the message queue of the thread
            ready.Set();
            if (h != IntPtr.Zero) { Application.Run(); UnhookWindowsHookEx(h); }
        });
        guardThread.IsBackground = true; guardThread.Start();
        ready.WaitOne(2000);
    }

    public static void StopGuard()
    {
        if (guardThread == null) return;
        PostThreadMessageW(guardId, 0x12, IntPtr.Zero, IntPtr.Zero); // WM_QUIT
        guardThread.Join(2000); guardThread = null;
        if (blocked > 0) Store.Log("Alt+Tab sent by Steam and blocked: " + blocked + ".");
    }

    // Outside Big Picture, Steam turns controller buttons into keys (Tab, Esc, Alt+Tab). If it changes
    // layout during a press, the key stays down and the window switcher stays open.
    public static void Unstick()
    {
        bool open = SwitcherOpen();
        string held = "";
        foreach (byte k in keys)
        {
            if ((GetAsyncKeyState(k) & 0x8000) == 0) continue;
            keybd_event(k, 0, 2 | Extended(k), UIntPtr.Zero);
            held += " " + k.ToString("X2");
        }
        if (open) CloseSwitcher();
        if (open || held != "") Store.Log("Window switcher open=" + open + ", closed=" + !SwitcherOpen() + ", keys released:" + (held == "" ? " none" : held));
    }
}

// ---------------------------------------------------------------- Controllers
// Every controller is reduced to the same buttons, one bit each: A B X Y LB RB View Menu L3 R3,
// then "button 1", "button 2"... for the ones whose layout is unknown.
static class Pad
{
    [StructLayout(LayoutKind.Sequential)] struct State { public uint Packet; public ushort Buttons; public byte L, R; public short LX, LY, RX, RY; }
    [StructLayout(LayoutKind.Sequential)] struct Rumble { public ushort Low, High; }
    [DllImport("xinput1_4.dll")] static extern int XInputGetState(int i, out State s);
    [DllImport("xinput1_4.dll")] static extern int XInputSetState(int i, ref Rumble r);
    public const ulong A = 1, Default = 0xC0; // View + Menu
    const int Numbered = 10;                  // bit of "button 1"
    static readonly string[] english = { "A", "B", "X", "Y", "LB", "RB", "View", "Menu", "L3", "R3" };
    static readonly int[] xinputBits = { 0x1000, 0x2000, 0x4000, 0x8000, 0x100, 0x200, 0x20, 0x10, 0x40, 0x80 };
    // Bit of each HID button, from button 1. -1 = not used here (triggers, Home...).
    static readonly int[] xboxOrder = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };
    static readonly int[] sonyOrder = { 2, 0, 1, 3, 4, 5, -1, -1, 6, 7, 8, 9 };
    static readonly int[] switchOrder = { 1, 0, 3, 2, 4, 5, -1, -1, 6, 7, 8, 9 };
    public enum Kind { Other, Xbox, Sony, SwitchPro }

    public static int Count(ulong m) { int n = 0; for (; m != 0; m &= m - 1) n++; return n; }
    public static string Name(ulong m, bool french)
    {
        List<string> l = new List<string>();
        for (int i = 0; i < 64; i++)
            if ((m >> i & 1) != 0) l.Add(i >= Numbered ? (french ? "bouton " : "button ") + (i - Numbered + 1) : french && i == 6 ? "Affichage" : english[i]);
        return string.Join(" + ", l.ToArray());
    }

    static readonly object gate = new object();
    static readonly bool[] connected = new bool[4];
    static DateTime nextScan;

    // Looking for a missing controller is slow: only every 2 seconds.
    static ulong Buttons(ulong combo, out int index)
    {
        ulong most = 0; index = -1;
        lock (gate)
        {
            bool scan = DateTime.Now >= nextScan;
            if (scan) nextScan = DateTime.Now.AddSeconds(2);
            for (int i = 0; i < 4; i++)
            {
                if (!connected[i] && !scan) continue;
                State s;
                connected[i] = XInputGetState(i, out s) == 0;
                if (!connected[i]) continue;
                if (s.Packet != packets[i]) { packets[i] = s.Packet; XChanges++; }
                ulong m = 0;
                for (int b = 0; b < xinputBits.Length; b++) if ((s.Buttons & xinputBits[b]) != 0) m |= 1UL << b;
                if (Count(m) > Count(most)) most = m;
                if ((m & combo) == combo) index = i;
            }
        }
        return most;
    }

    static bool RawHas(ulong combo)
    {
        lock (gate) foreach (ulong m in down.Values) if ((m & combo) == combo) return true;
        return false;
    }

    // What is pressed right now, on the controller with the most buttons down.
    public static ulong Held()
    {
        int i; ulong most = Buttons(Default, out i);
        lock (gate) foreach (ulong m in down.Values) if (Count(m) > Count(most)) most = m;
        return most;
    }

    // ---- Direct reading from Windows (Raw Input): works even when Steam grabs the controller.
    [StructLayout(LayoutKind.Sequential)] struct RawDevice { public ushort Page, Usage; public uint Flags; public IntPtr Window; }
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterRawInputDevices([In] RawDevice[] d, uint n, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(IntPtr h, uint cmd, byte[] data, ref uint size, uint header);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfoW(IntPtr h, uint cmd, byte[] data, ref uint size);
    [DllImport("hid.dll")] static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] usages, ref uint n, byte[] prep, byte[] report, uint len);
    class Device { public byte[] Prep; public Kind Kind; }
    static readonly Dictionary<IntPtr, Device> known = new Dictionary<IntPtr, Device>();
    static readonly Dictionary<IntPtr, ulong> down = new Dictionary<IntPtr, ulong>();
    public static volatile bool Choosing; // the combination is being chosen: it must not start anything
    public static volatile int RawReports, XChanges; // for the log: what each reading receives
    static readonly uint[] packets = new uint[4];

    public static bool Listen(IntPtr window)
    {
        // Joysticks (4) and gamepads (5), even in the background, with a message when one leaves.
        RawDevice[] d = new RawDevice[2];
        for (int i = 0; i < 2; i++) d[i] = new RawDevice { Page = 1, Usage = (ushort)(4 + i), Flags = 0x100 | 0x2000, Window = window };
        return RegisterRawInputDevices(d, 2, (uint)Marshal.SizeOf(typeof(RawDevice)));
    }

    // A controller that disconnects with buttons down never reports their release.
    public static void OnDeviceChange(IntPtr what, IntPtr dev) { if ((int)what == 2) lock (gate) { known.Remove(dev); down.Remove(dev); } }

    public static Kind KindOf(int vendor, int product, bool xbox)
    {
        if (xbox) return Kind.Xbox;
        if (vendor == 0x054C && Array.IndexOf(new int[] { 0x05C4, 0x09CC, 0x0BA0, 0x0CE6, 0x0DF2 }, product) >= 0) return Kind.Sony;
        return vendor == 0x057E && product == 0x2009 ? Kind.SwitchPro : Kind.Other;
    }

    static ulong Pick(int bits, params int[] pairs) // pairs: bit in the report, button
    {
        ulong m = 0;
        for (int i = 0; i < pairs.Length; i += 2) if ((bits & pairs[i]) != 0) m |= 1UL << pairs[i + 1];
        return m;
    }

    // Reports that Steam or a console driver switches the controller to. Windows cannot name their buttons:
    // same offsets as the Linux drivers hid-playstation and hid-nintendo.
    public static bool Special(Kind kind, byte[] r, out ulong m)
    {
        m = 0;
        int at = kind != Kind.Sony ? -1 : r[0] == 0x31 ? 9 : r[0] == 0x11 ? 7 : -1; // DualSense, DualShock 4, over Bluetooth
        if (at > 0 && r.Length > at + 1)
        {
            m = Pick(r[at], 0x10, 2, 0x20, 0, 0x40, 1, 0x80, 3) | Pick(r[at + 1], 1, 4, 2, 5, 0x10, 6, 0x20, 7, 0x40, 8, 0x80, 9);
            return true;
        }
        if (kind == Kind.SwitchPro && r[0] == 0x30 && r.Length > 5)
        {
            m = Pick(r[3], 1, 3, 2, 2, 4, 1, 8, 0, 0x40, 5) | Pick(r[4], 1, 6, 2, 7, 4, 9, 8, 8) | Pick(r[5], 0x40, 4);
            return true;
        }
        return false;
    }

    public static ulong FromUsages(Kind kind, ushort[] usages, int n)
    {
        int[] order = kind == Kind.Xbox ? xboxOrder : kind == Kind.Sony ? sonyOrder : kind == Kind.SwitchPro ? switchOrder : null;
        ulong m = 0;
        for (int i = 0; i < n; i++)
        {
            int b = usages[i] - 1, bit = order == null ? Numbered + b : b >= 0 && b < order.Length ? order[b] : -1;
            if (b >= 0 && bit >= 0 && bit < 64) m |= 1UL << bit;
        }
        return m;
    }

    static byte[] DeviceInfo(IntPtr h, uint cmd, int unit)
    {
        uint n = 0;
        GetRawInputDeviceInfoW(h, cmd, null, ref n);
        byte[] b = new byte[n * unit];
        return n > 0 && (int)GetRawInputDeviceInfoW(h, cmd, b, ref n) > 0 ? b : null;
    }

    // Always called by the window, so by a single thread.
    public static void OnRaw(IntPtr l)
    {
        uint size = 0, header = 24;
        GetRawInputData(l, 0x10000003, null, ref size, header);
        if (size < 32) return;
        byte[] b = new byte[size];
        if (GetRawInputData(l, 0x10000003, b, ref size, header) != size || BitConverter.ToInt32(b, 0) != 2) return;
        IntPtr dev = new IntPtr(BitConverter.ToInt64(b, 8));
        Device d;
        if (!known.TryGetValue(dev, out d))
        {
            byte[] name = DeviceInfo(dev, 0x20000007, 2), id = new byte[32];
            // "IG_" = Xbox-type controller, whose button order is known.
            bool xbox = name != null && Encoding.Unicode.GetString(name).IndexOf("IG_", StringComparison.OrdinalIgnoreCase) >= 0;
            uint n = 32; id[0] = 32;
            GetRawInputDeviceInfoW(dev, 0x2000000B, id, ref n);
            int vendor = BitConverter.ToInt32(id, 8), product = BitConverter.ToInt32(id, 12);
            d = new Device { Prep = DeviceInfo(dev, 0x20000005, 1), Kind = KindOf(vendor, product, xbox) };
            lock (gate) known[dev] = d;
            Store.Log("Controller found: " + vendor.ToString("X4") + ":" + product.ToString("X4") + ", read as " + d.Kind + ".");
        }
        if (d.Prep == null) return;
        int len = BitConverter.ToInt32(b, 24), count = BitConverter.ToInt32(b, 28);
        for (int i = 0; i < count && len > 0; i++)
        {
            byte[] report = new byte[len]; Buffer.BlockCopy(b, 32 + i * len, report, 0, len);
            ulong m;
            if (!Special(d.Kind, report, out m))
            {
                ushort[] u = new ushort[64]; uint n = 64;
                if (HidP_GetUsages(0, 9, 0, u, ref n, d.Prep, report, (uint)len) != 0x110000) continue;
                m = FromUsages(d.Kind, u, (int)n);
            }
            RawReports++;
            lock (gate) down[dev] = m;
        }
    }

    public static bool Pressed(ulong mask) { return (Held() & mask) == mask; }

    static void Buzz(int i)
    {
        if (Array.IndexOf(connected, true) < 0) { System.Media.SystemSounds.Asterisk.Play(); return; } // only Xbox-type controllers vibrate here
        Rumble r = new Rumble { Low = 30000, High = 30000 };
        XInputSetState(i, ref r); Thread.Sleep(250);
        r.Low = r.High = 0; XInputSetState(i, ref r);
    }

    public static void Watch(Func<bool> ready, Func<bool> tvOn, Action<bool> cover, Action held)
    {
        Thread t = new Thread(delegate()
        {
            DateTime since = DateTime.MaxValue; bool fired = false, covered = false, release = false;
            while (true)
            {
                Thread.Sleep(100);
                try
                {
                    int i = -1;
                    ulong combo = Store.Combo;
                    if (Choosing) { release = true; since = DateTime.MaxValue; continue; }
                    if (Store.Pad) Buttons(combo, out i);
                    bool xinput = i >= 0, raw = Store.Pad && RawHas(combo);
                    if (raw && !xinput) i = Math.Max(0, Array.IndexOf(connected, true));
                    if (i < 0)
                    {
                        if (covered && !fired) cover(false); // released too early: nothing changes
                        since = DateTime.MaxValue; fired = covered = release = false;
                        continue;
                    }
                    if (!ready() || release) fired = true; // during a switch, the buttons must be released first
                    if (since == DateTime.MaxValue) since = DateTime.Now;
                    if (!fired && !covered && tvOn() && (DateTime.Now - since).TotalMilliseconds >= 200) { covered = true; cover(true); }
                    if (fired || (DateTime.Now - since).TotalSeconds < 2) continue;
                    fired = true;
                    if (!tvOn() && SteamApp.GameRunning()) continue; // do not interrupt a game running on the monitor
                    Store.Log(Name(combo, false) + " held (XInput=" + xinput + ", raw=" + raw + ").");
                    Buzz(i);
                    // The vibration says "let go": switching during the press would leave keys stuck in Steam.
                    for (int w = 0; w < 15; w++)
                    {
                        int still; Buttons(combo, out still);
                        if (still < 0 && (xinput || !RawHas(combo))) break; // the direct reading can miss the release
                        Thread.Sleep(100);
                    }
                    Thread.Sleep(300);
                    Keyboard.Unstick();
                    held();
                }
                catch (Exception e) { Store.Log("Controller: " + e.Message); Thread.Sleep(5000); }
            }
        });
        t.IsBackground = true; t.Start();
    }
}

// ---------------------------------------------------------------- Resolution per screen, game by game
static class GameProfiles
{
    class Game { public string Name, Process, File; }
    public static string Root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string Dir = Path.Combine(Store.Dir, Directory.Exists(Path.Combine(Store.Dir, "jeux")) ? "jeux" : "games");
    public static string ListFile = Path.Combine(Store.Dir, "games.ini");
    const string DefaultList =
        "# Games whose resolution is changed for the TV, then put back for the monitor.\r\n" +
        "# Unreal Engine games only: the ones with a GameUserSettings.ini file containing ResolutionSizeX.\r\n" +
        "# One game per line:  name | start of the process name | settings file, from %LOCALAPPDATA%\r\n" +
        "\r\n" +
        "EXODUS Demo | Exodus | Exodus (Demo)\\Saved\\Config\\Windows\\GameUserSettings.ini\r\n" +
        "Satisfactory | FactoryGame | FactoryGame\\Saved\\Config\\Windows\\GameUserSettings.ini\r\n";

    public static void CreateList() { if (!File.Exists(ListFile)) File.WriteAllText(ListFile, DefaultList, Encoding.UTF8); }

    static List<Game> Games()
    {
        CreateList();
        List<Game> l = new List<Game>();
        foreach (string line in File.ReadAllLines(ListFile))
        {
            string[] p = line.Split('|');
            if (line.TrimStart().StartsWith("#") || p.Length != 3) continue;
            Game g = new Game { Name = p[0].Trim(), Process = p[1].Trim(), File = Environment.ExpandEnvironmentVariables(p[2].Trim()) };
            foreach (char c in Path.GetInvalidFileNameChars()) g.Name = g.Name.Replace(c, '_');
            if (g.Name != "" && g.Process != "" && g.File != "") l.Add(g);
        }
        return l;
    }

    static readonly string[] keys = { "ResolutionSizeX", "ResolutionSizeY", "LastUserConfirmedResolutionSizeX", "LastUserConfirmedResolutionSizeY",
        "FullscreenMode", "LastConfirmedFullscreenMode", "PreferredFullscreenMode", "WindowPosX", "WindowPosY", "DisplayID", "LastUserConfirmedDisplayID" };
    static readonly Encoding raw = Encoding.GetEncoding(28591); // keeps every byte of the file as it is

    // This file exists = the game is set for the TV and must be put back for the monitor.
    const string Suffix = ".moniteur.txt";
    static string SavedFile(Game g) { return Path.Combine(Dir, g.Name + Suffix); }

    static string Pack(string v) { return raw.GetString(Encoding.UTF8.GetBytes(v)); }
    static string Unpack(string v) { return Encoding.UTF8.GetString(raw.GetBytes(v)); }

    // Games still set for the TV, even if they were removed from the list since.
    static List<Game> Waiting()
    {
        List<Game> l = new List<Game>();
        if (!Directory.Exists(Dir)) return l;
        foreach (string f in Directory.GetFiles(Dir, "*" + Suffix))
        {
            string name = Path.GetFileName(f);
            Game g = new Game { Name = name.Substring(0, name.Length - Suffix.Length) };
            foreach (string line in File.ReadAllLines(f, raw))
            {
                if (line.StartsWith("#file=")) g.File = Unpack(line.Substring(6));
                if (line.StartsWith("#process=")) g.Process = Unpack(line.Substring(9));
            }
            if (g.File == null || g.Process == null) // saved by an older version
                foreach (Game k in Games()) if (k.Name == g.Name) { g.File = k.File; g.Process = k.Process; }
            if (g.File != null && g.Process != null) l.Add(g);
        }
        return l;
    }

    static bool Running(Game g)
    {
        bool found = false;
        foreach (Process p in Process.GetProcesses())
            using (p) if (p.ProcessName.StartsWith(g.Process, StringComparison.OrdinalIgnoreCase)) found = true;
        return found;
    }

    static string KeyOf(string line)
    {
        int i = line.IndexOf('=');
        string k = i < 0 ? "" : line.Substring(0, i);
        return Array.IndexOf(keys, k) >= 0 ? k : null;
    }

    static Dictionary<string, string> Read(string text)
    {
        Dictionary<string, string> v = new Dictionary<string, string>();
        foreach (string l in text.Split('\n'))
        {
            string line = l.TrimEnd('\r'), k = KeyOf(line);
            if (k != null && !v.ContainsKey(k)) v[k] = line.Substring(k.Length + 1);
        }
        return v;
    }

    // Only replaces the known values; the rest of the file is untouched.
    static string Apply(string text, Dictionary<string, string> v)
    {
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string k = KeyOf(lines[i]);
            if (k != null && v.ContainsKey(k)) lines[i] = k + "=" + v[k] + (lines[i].EndsWith("\r") ? "\r" : "");
        }
        return string.Join("\n", lines);
    }

    public static void ToTv(string monitorId, Size size)
    {
        if (!Store.Games || size.IsEmpty) return;
        foreach (Game g in Games())
        {
            try
            {
                string f = Path.Combine(Root, g.File);
                if (!File.Exists(f)) continue;
                if (Running(g)) { Store.Log(g.Name + " is already running: resolution left as it is."); continue; }
                string text = File.ReadAllText(f, raw);
                Dictionary<string, string> now = Read(text);
                if (!now.ContainsKey("ResolutionSizeX")) { Store.Log(g.Name + ": settings format not recognised."); continue; }
                Directory.CreateDirectory(Dir);
                string backup = Path.Combine(Dir, g.Name + ".sauvegarde.ini");
                if (!File.Exists(backup)) File.Copy(f, backup);
                if (!File.Exists(SavedFile(g)))
                {
                    List<string> l = new List<string>();
                    l.Add("#file=" + Pack(g.File)); l.Add("#process=" + Pack(g.Process));
                    foreach (KeyValuePair<string, string> e in now) l.Add(e.Key + "=" + e.Value);
                    File.WriteAllLines(SavedFile(g), l.ToArray(), raw);
                }
                Dictionary<string, string> tv = new Dictionary<string, string>();
                foreach (string k in keys)
                    if (k.EndsWith("SizeX")) tv[k] = size.Width.ToString();
                    else if (k.EndsWith("SizeY")) tv[k] = size.Height.ToString();
                    else if (k.EndsWith("FullscreenMode")) tv[k] = "1"; // borderless full screen
                    else if (k.StartsWith("WindowPos")) tv[k] = "-1";
                    else if (monitorId != null) tv[k] = "\"" + monitorId.Replace("\\", "\\\\") + "\"";
                File.WriteAllText(f, Apply(text, tv), raw);
                Store.Log(g.Name + " set to " + size.Width + "x" + size.Height + " for the TV.");
            }
            catch (Exception e) { Store.Log(g.Name + ": " + e.Message); }
        }
    }

    public static bool Pending()
    {
        return Waiting().Count > 0;
    }

    // A game rewrites its settings when it closes: wait until it is closed.
    public static void ToMonitor()
    {
        foreach (Game g in Waiting())
        {
            try
            {
                if (!File.Exists(SavedFile(g)) || Running(g)) continue;
                string f = Path.Combine(Root, g.File);
                if (File.Exists(f))
                    File.WriteAllText(f, Apply(File.ReadAllText(f, raw), Read(File.ReadAllText(SavedFile(g), raw))), raw);
                File.Delete(SavedFile(g));
                Store.Log(g.Name + " put back to its monitor settings.");
            }
            catch (Exception e) { Store.Log(g.Name + ": " + e.Message); }
        }
    }
}

// ---------------------------------------------------------------- TV mode
class TvMode
{
    public event Action<string> Status;
    public event Action Changed;
    public volatile bool On, Busy;
    readonly ManualResetEvent stop = new ManualResetEvent(false);
    public Func<bool> Confirm120;
    public Action Uncover;
    bool hz120;
    public volatile bool ScreenOff;
    int homeTries;
    string[] savedAudio;

    // The log stays in English; the window uses the chosen language.
    void Say(string english, string french) { Store.Log(english); if (Status != null) Status(L.T(english, french)); }
    void Say(string[] s) { Say(s[0], s[1]); }
    void Notify() { if (Changed != null) Changed(); }

    public void Start(string tv, bool tvOnly)
    {
        if (On || Busy) return;
        Busy = true; stop.Reset(); Notify();
        Thread t = new Thread(delegate() { Run(tv, tvOnly); });
        t.IsBackground = true;
        t.Start();
    }

    public void Stop() { stop.Set(); }

    public void ResetTries() { homeTries = 0; }

    // Outside TV mode: if the TV is still (or again) active, restore the monitors.
    public void KeepHome(string tv, bool guard)
    {
        if (On || Busy || ScreenOff || tv == "" || !(Store.Dirty || (guard && Store.HasHome)) || homeTries >= 5) return;
        if (!Displays.MonitorConnected(tv)) return;
        List<string> monitors = Store.HomeMonitors();
        if (Displays.MonitorAlone(tv) && (!Store.Dirty || Displays.ConnectedOnesActive(monitors)))
        {
            // The TV must be connected: Windows remembers one layout per set of connected screens.
            if (Store.Dirty && Displays.Connected().Contains(tv) && Displays.AllConnected(monitors)) { Store.Dirty = false; Store.Save(); }
            return;
        }
        homeTries++;
        Busy = true; Notify();
        Thread t = new Thread(delegate()
        {
            bool ok = false;
            try
            {
                ok = Displays.GoHome(tv, Store.LoadScreens());
                string tvSound = Audio.FindFor(tv);
                if (ok && tvSound != null && Array.IndexOf(Audio.Defaults(), tvSound) >= 0) Audio.Restore(Store.HomeAudio(), 5000);
            }
            catch (Exception e) { Store.Log("Going back to the monitor: " + e.Message); }
            Busy = false;
            if (ok) Say("Monitor layout restored, TV disabled.", "Disposition du moniteur remise, télé désactivée.");
            else Say("Could not switch back to the monitor (attempt " + homeTries + ").", "Le moniteur n'a pas pu être remis (essai " + homeTries + ").");
            Notify();
        });
        t.IsBackground = true; t.Start();
    }

    void Run(string tv, bool tvOnly)
    {
        bool switched = false;
        string[] end = { "Back on the monitor.", "Retour au moniteur terminé." };
        try
        {
            if (!SteamApp.Installed()) throw new UserError("Steam was not found on this PC.", "Steam est introuvable sur ce PC.");
            if (stop.WaitOne(0)) throw new UserError("Start cancelled.", "Lancement annulé.");
            if (!Displays.Connected().Contains(tv)) throw new UserError("TV not detected. Turn it on and check the cable.", "La télé n'est pas détectée. Allume-la et vérifie le câble.");

            Store.SaveHome(tv);
            savedAudio = Store.HomeAudio();
            Store.SaveSession(savedAudio);
            Store.Dirty = true; Store.Save();
            homeTries = 0;
            switched = true;
            Keyboard.StartGuard();

            Say("Switching the picture to the TV…", "Bascule de l'image sur la télé…");
            Displays.SwitchToTv(tv, tvOnly);
            stop.WaitOne(1500);
            bool best = Displays.IsWanted(tv, false) || Displays.ForceBest(tv, false, false);
            bool scale = Tweaks.FullScale(tv);
            stop.WaitOne(1000);
            hz120 = Store.Hz120 && !stop.WaitOne(0) && Try120(tv);
            Store.Log("TV: " + Displays.HzOf(tv) + " Hz, " + Displays.BoundsOf(tv).Size + ", best resolution=" + best + ", scale 100%=" + scale);
            try { Tweaks.BlockGameBar(); } catch (Exception e) { Store.Log("Game Bar: " + e.Message); }

            Say("Switching the sound to the TV…", "Bascule du son sur la télé…");
            bool sound = Audio.SwitchTo(tv, 10000);
            if (!sound) Store.Log("TV sound output not found.");

            Say("Opening Steam Big Picture…", "Ouverture de Steam Big Picture…");
            if (!stop.WaitOne(0)) GameProfiles.ToTv(Displays.MonitorId(tv), Displays.BoundsOf(tv).Size);
            if (!stop.WaitOne(0)) SteamApp.Open("steam://open/bigpicture");
            On = true; Busy = false; Notify();
            int raw = Pad.RawReports, x = Pad.XChanges;

            Watch(tv, tvOnly, sound);
            Store.Log("Controller during TV mode: raw=" + (Pad.RawReports - raw) + ", XInput=" + (Pad.XChanges - x) + ".");
        }
        catch (Exception e)
        {
            Store.Log("ERROR " + e);
            UserError u = e as UserError;
            end = new string[] { e.Message, u == null ? e.Message : u.French };
        }
        Busy = true; Notify();
        if (switched) end = Leave(tv, end);
        GameProfiles.ToMonitor();
        Keyboard.StopGuard();
        On = false; Busy = false;
        Say(end);
        Notify();
    }

    // The first time, the user confirms the picture shows; without an answer, back to 60 Hz.
    bool Try120(string tv)
    {
        if (!Displays.ForceBest(tv, true, false))
        {
            Store.Log("120 Hz rejected.");
            Displays.ForceBest(tv, false, false);
            return false;
        }
        if (Store.Hz120Ok) return true;
        stop.WaitOne(2000);
        if (Confirm120 != null && Confirm120()) { Store.Hz120Ok = true; Store.Save(); return true; }
        Store.Log("120 Hz not confirmed: back to 60 Hz.");
        Displays.ForceBest(tv, false, false);
        Store.Hz120 = false; Store.Save();
        stop.WaitOne(1500);
        return false;
    }

    void Watch(string tv, bool tvOnly, bool sound)
    {
        string[] playing = sound ? new string[] { "TV mode is on.", "Mode télé actif." }
            : new string[] { "TV mode is on, but the TV sound output was not found.", "Mode télé actif, mais le son de la télé est introuvable." };
        bool seen = false;
        int waited = 0, gone = 0, tvLost = 0, adjust = 0, low = 0, fixes = 0, drift = 0, redo = 0, tick = 0;
        while (!stop.WaitOne(250))
        {
            SteamApp.KickGameBar();
            if (++tick % 4 != 0) continue; // the rest once per second

            tvLost = Displays.IsActive(tv) ? 0 : tvLost + 1;
            if (tvLost >= 5) { Say("TV unplugged or turned off: going back to the monitor.", "Télé débranchée ou éteinte : retour au moniteur."); return; }

            drift = tvLost > 0 || Displays.IsTvLayout(tv, tvOnly) ? 0 : drift + 1;
            if (drift >= 2 && redo < 10)
            {
                redo++; drift = 0; adjust = 0;
                Store.Log("Windows went back to the monitor (game running: " + SteamApp.GameRunning() + "): TV restored.");
                try { Displays.SwitchToTv(tv, tvOnly); Displays.ForceBest(tv, hz120, false); Tweaks.FullScale(tv); Audio.SwitchTo(tv, 3000); }
                catch (Exception e) { Store.Log("Restoring the TV: " + e.Message); }
                continue;
            }

            // A game may change the resolution while it runs; afterwards, back to the best one.
            low = tvLost > 0 || SteamApp.GameRunning() || Displays.IsWanted(tv, hz120) ? 0 : low + 1;
            if (low >= 3 && fixes < 20)
            {
                fixes++; low = 0; adjust = 0;
                Store.Log("Resolution " + Displays.BoundsOf(tv).Size + ": best one restored = " + Displays.ForceBest(tv, hz120, false));
            }

            IntPtr h = SteamApp.BigPictureWindow();
            if (h != IntPtr.Zero)
            {
                gone = 0;
                if (!seen) { seen = true; Say(playing); SteamApp.Focus(h); }
                // Steam may move its window while opening: insist for a few seconds.
                if (adjust++ < 10) SteamApp.PlaceOn(h, Displays.BoundsOf(tv));
            }
            else if (seen)
            {
                gone = SteamApp.GameRunning() ? 0 : gone + 1;
                if (gone >= 4) { Say("Big Picture closed: going back to the monitor.", "Big Picture fermé : retour au moniteur."); return; }
            }
            else if (++waited == 180)
                Say("Big Picture was not found. Press Ctrl+Alt+F10 to go back.", "Big Picture n'a pas été repéré. Reviens avec Ctrl+Alt+F10.");
        }
    }

    string[] Leave(string tv, string[] end)
    {
        Say("Going back to the monitor…", "Retour au moniteur…");
        try
        {
            if (SteamApp.BigPictureWindow() != IntPtr.Zero)
            {
                SteamApp.Open("steam://close/bigpicture");
                for (int i = 0; i < 12 && SteamApp.BigPictureWindow() != IntPtr.Zero; i++) Thread.Sleep(500);
            }
        }
        catch (Exception e) { Store.Log("Closing Big Picture: " + e.Message); }
        Keyboard.Unstick();
        if (Uncover != null) { Uncover(); Thread.Sleep(100); }
        try { Tweaks.RestoreGameBar(); } catch (Exception e) { Store.Log("Game Bar: " + e.Message); }
        try
        {
            // Screens off or missing: KeepHome finishes the job at wake-up.
            bool home = false;
            try { home = !ScreenOff && Displays.GoHome(tv, Store.LoadScreens()); }
            catch (Exception e) { Store.Log("Going back to the monitor: " + e.Message); }
            // Windows remembered the right layout while the TV is connected.
            if (home && Displays.Connected().Contains(tv) && Displays.AllConnected(Store.HomeMonitors())) { Store.Dirty = false; Store.Save(); }
            if (!home) end = new string[] { "The monitor will be restored as soon as it is back on.", "Le moniteur sera remis dès qu'il sera rallumé." };
            Thread.Sleep(1500);
            Keyboard.Unstick(); // Steam goes back to its desktop layout at this point
            try { Tweaks.RestoreScale(); } catch (Exception e) { Store.Log("Scale: " + e.Message); }
            if (Audio.Restore(savedAudio, 10000)) Store.ClearSession();
            else end = new string[] { "Monitor sound output not found: pick it from the taskbar.", "Son du moniteur introuvable : choisis ta sortie dans la barre des tâches." };
            Thread.Sleep(500);
            Keyboard.Unstick();
        }
        catch (Exception e) { Store.Log("ERROR " + e); end = new string[] { "Could not go back completely: " + e.Message, "Retour incomplet : " + e.Message }; }
        return end;
    }

    // Windows is shutting down during TV mode: be quick. The session file is kept,
    // so everything is checked again at the next start.
    public void Emergency()
    {
        if (!On && !Busy) return;
        try { Displays.Restore(Displays.WithoutTv(Store.LoadScreens(), Store.Tv)); } catch { }
        try { if (savedAudio != null) Audio.Restore(savedAudio, 0); } catch { }
    }

    public static bool RecoverCrash()
    {
        Tweaks.RestoreGameBar();
        string[] audio = Store.LoadSession();
        if (audio == null) return false;
        Store.Log("TV session interrupted: restoring.");
        bool restored = Displays.GoHome(Store.Tv, Store.LoadScreens());
        Store.Log("Screens restored: " + restored);
        Thread.Sleep(1000);
        Audio.Restore(audio, 5000);
        Store.ClearSession();
        return true;
    }
}

// ---------------------------------------------------------------- Countdown
// Asks before starting. A TV can drop and come back on its own, so no answer means no.
class CountdownForm : Form
{
    int left = 30;
    readonly Label text = new Label();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

    public CountdownForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "TV Gaming"; ClientSize = new Size(380, 140);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen; TopMost = true;
        BackColor = Theme.Back; ForeColor = Theme.Text; Font = new Font("Segoe UI", 10);
        text.SetBounds(20, 18, 340, 50);
        Button go = Theme.Button(L.T("Play now", "Jouer maintenant"), true); go.SetBounds(20, 84, 165, 38); go.DialogResult = DialogResult.OK;
        Button no = Theme.Button(L.T("Not now", "Pas maintenant"), false); no.SetBounds(195, 84, 165, 38); no.DialogResult = DialogResult.Cancel;
        Controls.AddRange(new Control[] { text, go, no });
        CancelButton = no; ActiveControl = no; // a key pressed by accident must not start anything
        ResumeLayout(false);
        Tick();
        timer.Interval = 1000;
        timer.Tick += delegate { left--; if (left <= 0) DialogResult = DialogResult.Cancel; else Tick(); };
        timer.Start();
        FormClosed += delegate { timer.Dispose(); };
    }
    void Tick() { text.Text = L.T("TV detected. Play on the TV?\nThis closes in ", "Télé détectée. Jouer sur la télé ?\nCette question se ferme dans ") + left + " s"; }
}

// Choosing the buttons to hold: hold them for a second, then save.
class ComboForm : Form
{
    public ulong Chosen = Store.Combo;
    ulong last;
    DateTime since, quiet;
    readonly Label current = new Label();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

    public ComboForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "TV Gaming"; ClientSize = new Size(460, 270);
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Back; ForeColor = Theme.Text; Font = new Font("Segoe UI", 10);
        Label how = new Label(), note = new Label();
        how.Text = L.T("Hold two buttons or more on the controller for one second.", "Tiens au moins deux boutons de la manette pendant une seconde."); how.SetBounds(20, 16, 420, 26);
        current.SetBounds(20, 48, 420, 70); current.TextAlign = ContentAlignment.MiddleCenter; current.Font = new Font("Segoe UI Semibold", 15); current.BackColor = Theme.Panel;
        note.Text = L.T("Triggers, the D-pad and the Xbox button cannot be used. Avoid buttons your games ask you to hold together.\nPlayStation: Create or Share = View, Options = Menu.",
            "Les gâchettes, la croix et le bouton Xbox ne peuvent pas servir. Évite des boutons que tes jeux demandent de tenir ensemble.\nPlayStation : Create ou Share = Affichage, Options = Menu."); note.ForeColor = Theme.Dim; note.SetBounds(20, 128, 420, 74);
        Button ok = Theme.Button(L.T("Save", "Enregistrer"), true), reset = Theme.Button(L.T("Default", "Par défaut"), false), no = Theme.Button(L.T("Cancel", "Annuler"), false);
        ok.SetBounds(20, 214, 133, 38); reset.SetBounds(163, 214, 133, 38); no.SetBounds(306, 214, 134, 38);
        ok.DialogResult = DialogResult.OK; no.DialogResult = DialogResult.Cancel;
        reset.Click += delegate { Chosen = Pad.Default; Display(0); };
        Controls.AddRange(new Control[] { how, current, note, ok, reset, no });
        ActiveControl = no;
        ResumeLayout(false);
        Display(0);
        timer.Interval = 50;
        timer.Tick += delegate { Observe(Pad.Held(), DateTime.Now); };
        timer.Start();
        FormClosed += delegate { timer.Dispose(); };
    }

    public void Observe(ulong held, DateTime now)
    {
        if (held != 0) quiet = now.AddMilliseconds(700);
        if (held != last) { last = held; since = now; }
        else if (Pad.Count(held) >= 2 && (now - since).TotalMilliseconds >= 1000) Chosen = held;
        Display(held);
    }

    void Display(ulong held)
    {
        string t = Pad.Name(held != 0 ? held : Chosen, L.French);
        if (current.Text != t) current.Text = t;
        current.ForeColor = held == 0 || held == Chosen ? Theme.Good : Theme.Text;
    }

    // At the desktop, Steam turns controller buttons into keys: they must not press the buttons of this window.
    protected override bool ProcessCmdKey(ref Message m, Keys k) { return DateTime.Now < quiet || base.ProcessCmdKey(ref m, k); }
}

// Covers the TV while going back: hides the menu Steam opens with the Menu button.
class CurtainForm : Form
{
    public readonly Label Message = new Label();
    readonly System.Windows.Forms.Timer safety = new System.Windows.Forms.Timer();

    public CurtainForm()
    {
        Text = "TV Gaming - curtain"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
        StartPosition = FormStartPosition.Manual; BackColor = Theme.Back; ForeColor = Theme.Text; Font = new Font("Segoe UI", 34);
        Message.Dock = DockStyle.Fill; Message.TextAlign = ContentAlignment.MiddleCenter;
        
        Controls.Add(Message);
        safety.Interval = 20000; safety.Tick += delegate { Lift(); }; // never stuck on screen
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams { get { CreateParams p = base.CreateParams; p.ExStyle |= 0x08000088; return p; } } // no focus, always on top
    public void Cover(Rectangle b)
    {
        if (b.IsEmpty) return;
        Message.Text = L.T("Going back to the monitor…\nHold the buttons until it vibrates, then let go.", "Retour au moniteur…\nTiens les boutons jusqu'à la vibration, puis relâche.");
        Bounds = b; Show(); SteamApp.PlaceOn(Handle, b);
        safety.Stop(); safety.Start();
    }
    public void Lift() { safety.Stop(); Hide(); }
}

class Confirm120Form : Form
{
    int ticks = 150; // 15 seconds
    bool released;
    readonly Label text = new Label();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

    public Confirm120Form()
    {
        Text = "TV Gaming"; ClientSize = new Size(1200, 460);
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen; TopMost = true;
        BackColor = Theme.Back; ForeColor = Theme.Text; Font = new Font("Segoe UI", 30);
        text.SetBounds(60, 50, 1080, 230); text.TextAlign = ContentAlignment.MiddleCenter;
        Button yes = Theme.Button(L.T("Keep 120 Hz  (A)", "Garder 120 Hz  (A)"), true); yes.SetBounds(60, 310, 520, 100); yes.DialogResult = DialogResult.OK;
        Button no = Theme.Button(L.T("Back to 60 Hz", "Revenir à 60 Hz"), false); no.SetBounds(620, 310, 520, 100); no.DialogResult = DialogResult.Cancel;
        Controls.AddRange(new Control[] { text, yes, no });
        CancelButton = no;
        Tick();
        timer.Interval = 100;
        timer.Tick += delegate
        {
            bool a = Pad.Pressed(Pad.A);
            if (!a) released = true;
            if (a && released) DialogResult = DialogResult.OK;
            else if (--ticks <= 0) DialogResult = DialogResult.Cancel;
            else Tick();
        };
        timer.Start();
        Shown += delegate { Activate(); };
        FormClosed += delegate { timer.Dispose(); };
    }
    void Tick() { text.Text = L.T("Does the picture look right at 120 Hz?\nWithout an answer, back to 60 Hz in ", "L'image s'affiche bien à 120 Hz ?\nSans réponse, retour à 60 Hz dans ") + (ticks + 9) / 10 + " s"; }
}

static class Theme
{
    public static readonly Color Back = Color.FromArgb(23, 29, 37), Panel = Color.FromArgb(42, 52, 66),
        Text = Color.FromArgb(230, 236, 242), Dim = Color.FromArgb(160, 174, 190), Accent = Color.FromArgb(26, 115, 200),
        Good = Color.FromArgb(120, 210, 130), Bad = Color.FromArgb(240, 150, 110);

    public static Button Button(string text, bool main)
    {
        Button b = new Button();
        b.Text = text; b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
        b.BackColor = main ? Accent : Panel; b.ForeColor = Color.White; b.Cursor = Cursors.Hand;
        return b;
    }
}

// ---------------------------------------------------------------- Main window
class MainForm : Form
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

    readonly TvMode mode = new TvMode();
    readonly CurtainForm curtain = new CurtainForm();
    CountdownForm question;
    readonly NotifyIcon tray = new NotifyIcon();
    readonly Label tvState = new Label(), status = new Label(), tvLabel = new Label(), langLabel = new Label(), help = new Label();
    public readonly ComboBox language = new ComboBox();
    readonly ToolStripMenuItem trayOpen = new ToolStripMenuItem(), trayQuit = new ToolStripMenuItem();
    readonly ComboBox tvList = new ComboBox();
    readonly Button action, gameList, comboButton;
    readonly CheckBox tvOnly = new CheckBox(), hz = new CheckBox(), pad = new CheckBox(), auto = new CheckBox(), startup = new CheckBox(), games = new CheckBox();
    readonly ToolStripMenuItem trayAction = new ToolStripMenuItem();
    readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer();
    readonly System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer();
    bool tipShown, tvPresent, quitting, allowShow, loading, asking, choosing;
    DateTime quietUntil = DateTime.MinValue, guardUntil = DateTime.MinValue;

    [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid g, int flags);
    [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr h);
    IntPtr powerNote;

    public MainForm(bool background)
    {
        allowShow = !background;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "TV Gaming"; ClientSize = new Size(440, 572);
        FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Back; ForeColor = Theme.Text; Font = new Font("Segoe UI", 10);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        Label l = tvLabel; l.ForeColor = Theme.Dim; l.SetBounds(24, 23, 50, 24);
        tvList.DropDownStyle = ComboBoxStyle.DropDownList; tvList.FlatStyle = FlatStyle.Flat;
        tvList.BackColor = Theme.Panel; tvList.ForeColor = Theme.Text; tvList.SetBounds(80, 20, 336, 28);
        tvState.SetBounds(80, 52, 336, 24);

        action = Theme.Button("", true); action.Font = new Font("Segoe UI Semibold", 15); action.SetBounds(24, 88, 392, 80);
        status.ForeColor = Theme.Dim; status.TextAlign = ContentAlignment.MiddleCenter; status.SetBounds(24, 174, 392, 44);

        tvOnly.SetBounds(24, 226, 392, 28);
        hz.SetBounds(24, 254, 392, 28);
        pad.SetBounds(24, 282, 270, 28);
        comboButton = Theme.Button("", false); comboButton.Font = Font; comboButton.SetBounds(296, 282, 120, 28);
        auto.SetBounds(24, 310, 392, 28);
        startup.SetBounds(24, 338, 392, 28);
        games.SetBounds(24, 366, 270, 28);
        gameList = Theme.Button("", false); gameList.Font = Font; gameList.SetBounds(296, 366, 120, 28);
        langLabel.SetBounds(24, 405, 90, 24);
        language.DropDownStyle = ComboBoxStyle.DropDownList; language.FlatStyle = FlatStyle.Flat;
        language.BackColor = Theme.Panel; language.ForeColor = Theme.Text; language.SetBounds(116, 402, 140, 28);
        language.Items.AddRange(new object[] { "English", "Français" });

        help.ForeColor = Theme.Dim; help.SetBounds(24, 444, 392, 116);
        Controls.AddRange(new Control[] { l, tvList, tvState, action, status, tvOnly, hz, pad, comboButton, auto, startup, games, gameList, langLabel, language, help });
        ResumeLayout(false);

        loading = true;
        tvOnly.Checked = Store.TvOnly; hz.Checked = Store.Hz120; pad.Checked = Store.Pad; auto.Checked = Store.AutoTv; startup.Checked = Store.Auto; games.Checked = Store.Games; language.SelectedIndex = L.French ? 1 : 0;
        loading = false;

        action.Click += delegate { Toggle("window"); };
        language.SelectedIndexChanged += delegate
        {
            if (loading) return;
            L.French = language.SelectedIndex == 1; Store.Save();
            status.Text = ""; ApplyLanguage(); RefreshTv(false);
        };
        tvOnly.CheckedChanged += delegate { if (!loading) { Store.TvOnly = tvOnly.Checked; Store.Save(); } };
        hz.CheckedChanged += delegate { if (!loading) { Store.Hz120 = hz.Checked; Store.Hz120Ok = false; Store.Save(); } };
        pad.CheckedChanged += delegate { if (!loading) { Store.Pad = pad.Checked; Store.Save(); UpdateButtons(); } };
        comboButton.Click += delegate { ChooseCombo(); };
        auto.CheckedChanged += delegate { if (!loading) { Store.AutoTv = auto.Checked; Store.Save(); } };
        games.CheckedChanged += delegate { if (!loading) { Store.Games = games.Checked; Store.Save(); } };
        gameList.Click += delegate
        {
            try { GameProfiles.CreateList(); using (Process.Start("notepad.exe", "\"" + GameProfiles.ListFile + "\"")) { } }
            catch (Exception e) { status.Text = e.Message; }
        };
        startup.CheckedChanged += delegate { if (!loading) Store.Auto = startup.Checked; };
        tvList.SelectedIndexChanged += delegate
        {
            if (loading) return;
            Store.Tv = (string)tvList.SelectedItem; Store.Save(); RefreshTv(false);
        };

        trayAction.Click += delegate { Toggle("tray icon"); };
        ToolStripMenuItem open = trayOpen; open.Click += delegate { Reveal(); };
        ToolStripMenuItem quit = trayQuit; quit.Click += delegate { Quit(); };
        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.AddRange(new ToolStripItem[] { trayAction, open, new ToolStripSeparator(), quit });
        tray.ContextMenuStrip = menu; tray.Icon = Icon; tray.Text = "TV Gaming"; tray.Visible = true;
        tray.DoubleClick += delegate { Reveal(); };

        ApplyLanguage();
        IntPtr force = Handle; // the hidden window must still receive messages
        if (!RegisterHotKey(force, 1, 0x4003, (uint)Keys.F10)) status.Text = L.T("Ctrl+Alt+F10 is already used by another program.", "Ctrl+Alt+F10 est déjà pris par un autre programme.");

        mode.Status += delegate(string s) { Ui(delegate { status.Text = s; }); };
        mode.Changed += delegate { Ui(OnModeChanged); };
        mode.Uncover = delegate { Ui(curtain.Lift); };
        mode.Confirm120 = delegate
        {
            return (bool)Invoke(new Func<bool>(delegate { using (Confirm120Form f = new Confirm120Form()) return f.ShowDialog() == DialogResult.OK; }));
        };
        if (!Pad.Listen(force)) Store.Log("Direct controller reading refused.");
        Pad.Watch(delegate { return !mode.Busy; }, delegate { return mode.On; },
            delegate(bool show) { Ui(delegate { if (show && mode.On && !mode.Busy) curtain.Cover(Displays.BoundsOf(Store.Tv)); else if (!show) curtain.Lift(); }); },
            delegate { Ui(delegate { Toggle("controller"); }); });
        watch.Interval = 3000;
        watch.Tick += delegate { if (!mode.On && !mode.Busy && GameProfiles.Pending()) GameProfiles.ToMonitor(); };
        watch.Tick += delegate
        {
            try { mode.KeepHome(Store.Tv, DateTime.Now < guardUntil); }
            catch (Exception e) { Store.Log("Watching the screens: " + e.Message); }
        };
        watch.Start();
        debounce.Interval = 2500;
        debounce.Tick += delegate { debounce.Stop(); RefreshTv(true); };
        SystemEvents.PowerModeChanged += OnPower;
        SystemEvents.SessionSwitch += OnSession;
        Guid display = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47"); // display state
        powerNote = RegisterPowerSettingNotification(force, ref display, 0);
        guardUntil = DateTime.Now.AddSeconds(60); // at startup too: monitors only
        RefreshTv(false);
        UpdateButtons();
    }

    void OnPower(object s, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend) Ui(Asleep);
        if (e.Mode == PowerModes.Resume) Ui(Awake);
    }
    void OnSession(object s, SessionSwitchEventArgs e) { if (e.Reason == SessionSwitchReason.SessionUnlock) Ui(Awake); }

    // Sleep ends TV mode: the monitors are back at wake-up.
    void Asleep()
    {
        if (!mode.On && !mode.Busy) return;
        Store.Log("Going to sleep: end of TV mode.");
        mode.Stop();
    }

    // At wake-up every screen reconnects: do not mistake it for the TV being turned on.
    void Awake()
    {
        quietUntil = DateTime.Now.AddSeconds(30); guardUntil = DateTime.Now.AddSeconds(60);
        mode.ResetTries();
    }

    void OnDisplayPower(int state) // 0 = off, 1 = on, 2 = dimmed
    {
        bool off = state == 0, was = mode.ScreenOff;
        mode.ScreenOff = off;
        if (off && !was) Asleep();
        if (!off && was) { Store.Log("Screens back on."); Awake(); }
    }

    void Ui(Action a) { try { if (!IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }

    void OnModeChanged()
    {
        if (mode.On && !mode.Busy) Hide();
        loading = true; hz.Checked = Store.Hz120; loading = false;
        if (!mode.On && !mode.Busy) { quietUntil = DateTime.Now.AddSeconds(15); RefreshTv(false); }
        UpdateButtons();
        if (!mode.On && !mode.Busy) curtain.Lift();
        if (!mode.On && !mode.Busy && quitting) Close();
    }

    void ApplyLanguage()
    {
        tvLabel.Text = L.T("TV", "Télé");
        tvOnly.Text = L.T("Turn off the monitor while playing", "Éteindre le moniteur pendant le jeu");
        hz.Text = L.T("120 Hz (if the TV supports it)", "120 Hz (si la télé le permet)");
        pad.Text = L.T("Start with the controller", "Lancer à la manette");
        comboButton.Text = L.T("Buttons…", "Boutons…");
        auto.Text = L.T("Ask to start when the TV turns on", "Proposer de lancer quand la télé s'allume");
        startup.Text = L.T("Start with Windows", "Démarrer avec Windows");
        games.Text = L.T("Set the resolution of listed games", "Régler la résolution des jeux listés");
        gameList.Text = L.T("Edit list…", "Modifier…");
        langLabel.Text = L.T("Language", "Langue");
        help.Text = L.T("To go back to the monitor:\n•  hold " + Pad.Name(Store.Combo, false) + " 2 s on the controller\n•  or exit Big Picture from its menu\n•  or press Ctrl+Alt+F10\n•  or reopen this window",
            "Pour revenir au moniteur :\n•  tiens " + Pad.Name(Store.Combo, true) + " 2 s sur la manette\n•  ou quitte Big Picture depuis son menu\n•  ou appuie sur Ctrl+Alt+F10\n•  ou rouvre cette fenêtre");
        trayOpen.Text = L.T("Open TV Gaming", "Ouvrir TV Gaming"); trayQuit.Text = L.T("Quit", "Quitter");
        UpdateButtons();
    }

    void UpdateButtons()
    {
        string t = mode.On ? L.T("Back to the monitor", "Revenir au moniteur") : L.T("Play on the TV", "Jouer sur la télé");
        action.Text = mode.Busy ? L.T("One moment…", "Un instant…") : t;
        trayAction.Text = t;
        action.Enabled = trayAction.Enabled = !mode.Busy && (mode.On || tvPresent);
        action.BackColor = action.Enabled ? Theme.Accent : Theme.Panel;
        tvList.Enabled = tvOnly.Enabled = hz.Enabled = !mode.On && !mode.Busy;
        comboButton.Enabled = pad.Checked && !mode.On && !mode.Busy;
    }

    void RefreshTv(bool canLaunch)
    {
        List<string> names;
        try { names = Displays.Connected(); }
        catch (Exception e) { Store.Log("Detection: " + e.Message); return; }
        if (Store.Tv == "")
            foreach (string n in names)
                if ((" " + n + " ").IndexOf(" TV ", StringComparison.OrdinalIgnoreCase) >= 0) { Store.Tv = n; Store.Save(); break; }

        if (!mode.On && !mode.Busy) Tweaks.RestoreScale();
        bool before = tvPresent;
        tvPresent = Store.Tv != "" && names.Contains(Store.Tv);

        loading = true;
        tvList.Items.Clear();
        foreach (string n in names) tvList.Items.Add(n);
        if (Store.Tv != "" && !tvPresent) tvList.Items.Add(Store.Tv);
        tvList.SelectedItem = Store.Tv;
        loading = false;
        tvState.Text = Store.Tv == "" ? L.T("Choose your TV from the list", "Choisis ta télé dans la liste") : tvPresent ? L.T("● Detected", "● Détectée") : L.T("● Not detected", "● Non détectée");
        tvState.ForeColor = tvPresent ? Theme.Good : Theme.Bad;
        UpdateButtons();

        if (canLaunch && tvPresent && !before && auto.Checked && !asking && !choosing && !mode.On && !mode.Busy && DateTime.Now > quietUntil)
        {
            asking = true;
            try
            {
                Store.Log("TV detected: asking whether to start.");
                using (question = new CountdownForm())
                {
                    bool yes = question.ShowDialog() == DialogResult.OK && !mode.On && !mode.Busy;
                    Store.Log(yes ? "Started from the question." : "Question closed without starting.");
                    if (yes) StartTv();
                }
            }
            finally { asking = false; question = null; }
        }
    }

    void ChooseCombo()
    {
        if (mode.On || mode.Busy || asking || choosing) return;
        choosing = Pad.Choosing = true;
        Keyboard.StartGuard(); // Steam can send Alt+Tab for some buttons
        try
        {
            using (ComboForm f = new ComboForm())
                if (f.ShowDialog(this) == DialogResult.OK && f.Chosen != Store.Combo)
                {
                    Store.Combo = f.Chosen; Store.Save();
                    Store.Log("Controller combination: " + Pad.Name(f.Chosen, false) + ".");
                }
        }
        finally { Keyboard.StopGuard(); choosing = Pad.Choosing = false; }
        ApplyLanguage();
    }

    void StartTv() { mode.Start(Store.Tv, Store.TvOnly); }

    // The log says what triggered every switch.
    void Toggle(string from)
    {
        if (mode.Busy || choosing) return;
        Store.Log((mode.On ? "Back to the desktop from the " : "Start asked from the ") + from + ".");
        if (question != null) question.DialogResult = DialogResult.Cancel;
        if (mode.On) mode.Stop();
        else { RefreshTv(false); if (tvPresent) StartTv(); else Reveal(); }
    }

    void Reveal() { allowShow = true; Show(); WindowState = FormWindowState.Normal; Activate(); }

    void Quit()
    {
        quitting = true;
        if (mode.On || mode.Busy) mode.Stop(); else Close();
    }

    protected override void SetVisibleCore(bool v) { base.SetVisibleCore(v && allowShow); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.WindowsShutDown) mode.Emergency();
        else if (mode.On || mode.Busy || (!quitting && (pad.Checked || auto.Checked || startup.Checked)))
        {
            e.Cancel = true; Hide();
            if (!tipShown) tray.ShowBalloonTip(4000, "TV Gaming", L.T("Still running here. To stop it: right-click, Quit.", "Toujours actif ici. Pour l'arrêter : clic droit, Quitter."), ToolTipIcon.Info);
            tipShown = true;
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SystemEvents.PowerModeChanged -= OnPower; SystemEvents.SessionSwitch -= OnSession;
        if (powerNote != IntPtr.Zero) UnregisterPowerSettingNotification(powerNote);
        UnregisterHotKey(Handle, 1);
        tray.Visible = false; tray.Dispose();
        base.OnFormClosed(e);
        Application.Exit();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x312) Toggle("hotkey");                                        // WM_HOTKEY
        else if (m.Msg == 0xFE) Pad.OnDeviceChange(m.WParam, m.LParam); // WM_INPUT_DEVICE_CHANGE
        else if (m.Msg == 0xFF) { try { Pad.OnRaw(m.LParam); } catch (Exception e) { Store.Log("Controller: " + e.Message); } } // WM_INPUT
        else if (m.Msg == 0x7E || m.Msg == 0x219) { debounce.Stop(); debounce.Start(); } // screen / device changed
        else if (m.Msg == 0x218 && (int)m.WParam == 0x8013) OnDisplayPower(Marshal.ReadInt32(m.LParam, 20)); // WM_POWERBROADCAST
        else if (m.Msg == Program.ShowMessage) Reveal();
        base.WndProc(ref m);
    }
}

static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string s);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
    public static readonly int ShowMessage = RegisterWindowMessage("TVGaming.Show");

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Store.Load();
        if (args.Length == 2 && args[0] == "--check") { Check(args[1]); return; }

        if (args.Length == 4 && args[0] == "--test-games") // works on a copy: root, state folder, tv/monitor
        {
            GameProfiles.Root = args[1]; GameProfiles.Dir = args[2]; GameProfiles.ListFile = Path.Combine(args[2], "games.ini");
            if (args[3] == "tv") GameProfiles.ToTv(Displays.MonitorId(Store.Tv), new Size(1920, 1080)); else GameProfiles.ToMonitor();
            return;
        }

        bool first;
        using (Mutex mutex = new Mutex(true, "TVGaming.Instance", out first))
        {
            if (!first) { PostMessage(new IntPtr(0xFFFF), ShowMessage, IntPtr.Zero, IntPtr.Zero); return; }
            try { File.Delete(Path.Combine(Store.Dir, "TV Gaming.old")); } catch { }
            try { TvMode.RecoverCrash(); } catch (Exception e) { Store.Log("Restoring: " + e.Message); }
            if (args.Length > 0 && (args[0] == "--restore" || args[0] == "--retablir")) return;
            MainForm f = new MainForm(args.Length > 0 && (args[0] == "--background" || args[0] == "--fond"));
            if (args.Length > 0 && (args[0] == "--background" || args[0] == "--fond")) Application.Run(); else Application.Run(f);
            GC.KeepAlive(f);
        }
    }

    // Diagnostics: changes neither the screens nor the sound.
    static void Check(string dir)
    {
        StringBuilder r = new StringBuilder();
        try
        {
            foreach (string n in Displays.Connected()) r.AppendLine("Screen: " + n + "  active=" + Displays.IsActive(n) + "  " + Displays.BoundsOf(n));
            using (MainForm f = new MainForm(false))
            {
                f.Show(); Application.DoEvents();
                using (Bitmap b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(Point.Empty, f.Size)); b.Save(Path.Combine(dir, "window.png")); }
                f.language.SelectedIndex = 1 - f.language.SelectedIndex; Application.DoEvents();
                using (Bitmap b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(Point.Empty, f.Size)); b.Save(Path.Combine(dir, "window-2.png")); }
                f.language.SelectedIndex = 1 - f.language.SelectedIndex;
                f.Hide();
                using (Confirm120Form q = new Confirm120Form())
                using (Bitmap b = new Bitmap(q.Width, q.Height)) { IntPtr h = q.Handle; q.DrawToBitmap(b, new Rectangle(Point.Empty, q.Size)); b.Save(Path.Combine(dir, "confirm-120.png")); }
            }
            r.AppendLine("Monitor connected: " + Displays.MonitorConnected(Store.Tv) + "  monitor is main: " + Displays.OnMonitor(Store.Tv) + "  TV disabled: " + Displays.MonitorAlone(Store.Tv));
            Displays.Config alone = Displays.WithoutTv(Displays.Current(), Store.Tv);
            r.AppendLine("Monitors without the TV (0 = accepted): " + Displays.ValidateConfig(alone) + "  screens kept: " + (alone == null ? 0 : alone.Paths.Length));
            r.AppendLine("Chosen TV: " + Store.Tv);
            r.AppendLine("TV as main screen (0 = accepted): " + Displays.Validate(Store.Tv, false));
            r.AppendLine("TV as only screen (0 = accepted): " + Displays.Validate(Store.Tv, true));
            int min, cur;
            bool g = Displays.GetScale(Store.Tv, out min, out cur);
            r.AppendLine("Scale read: " + g + "  current=" + cur + "  100%=" + min);
            r.AppendLine("Writing the same scale accepted: " + (g && Displays.SetScale(Store.Tv, cur)));
            r.AppendLine("Best resolution accepted: " + Displays.ForceBest(Store.Tv, false, true) + "  at 120 Hz: " + Displays.ForceBest(Store.Tv, true, true) + "  current Hz: " + Displays.HzOf(Store.Tv) + "  id : " + Displays.MonitorId(Store.Tv) + "  already set: " + Displays.IsWanted(Store.Tv, false));
            string tmp = Path.Combine(dir, "layout-test.tmp");
            Displays.SaveFile(Displays.Current(), tmp);
            r.AppendLine("Restore from a file (0 = accepted): " + Displays.ValidateConfig(Displays.LoadFile(tmp)));
            File.Delete(tmp);
            r.AppendLine("TV is main: " + Displays.IsTvLayout(Store.Tv, false));
            Dictionary<string, string> o = Audio.Outputs();
            string[] d = Audio.Defaults();
            for (int i = 0; i < 3; i++) r.AppendLine("Default sound " + i + ": " + (o.ContainsKey(d[i]) ? o[d[i]] : d[i]));
            string id = Audio.FindFor(Store.Tv);
            r.AppendLine("TV sound: " + (id == null ? "NOT FOUND" : o[id]));
            bool same = true;
            for (int i = 0; i < 3; i++) same &= Audio.SetDefault(d[i], i); // sets the same output again
            r.AppendLine("Sound change command accepted: " + same);
            r.AppendLine("Steam installed: " + SteamApp.Installed() + "  game running: " + SteamApp.GameRunning() + "  Big Picture open: " + (SteamApp.BigPictureWindow() != IntPtr.Zero));
        }
        catch (Exception e) { r.AppendLine("ERROR " + e); }
        File.WriteAllText(Path.Combine(dir, "check.txt"), r.ToString(), Encoding.UTF8);
    }
}
