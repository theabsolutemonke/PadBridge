// PadBridge - DirectInput/HID gamepad -> virtual Xbox 360 (XInput) bridge
// Runs as a tray app. Needs ViGEmBus (required) and HidHide (recommended) installed.
// C# 5 compatible, no external libraries: builds with the stock .NET Framework csc.exe.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace PadBridge
{
    // ------------------------------------------------------------------ logging
    static class Log
    {
        static readonly object L = new object();
        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PadBridge");
        public static readonly string LogPath = Path.Combine(Dir, "padbridge.log");

        public static void Init()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                FileInfo fi = new FileInfo(LogPath);
                if (fi.Exists && fi.Length > 512 * 1024) File.Delete(LogPath);
            }
            catch { }
        }

        public static void W(string m)
        {
            lock (L)
            {
                try { File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + m + Environment.NewLine); }
                catch { }
            }
        }
    }

    // ------------------------------------------------------------------ native
    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
        public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    // 72 bytes, matches the native HIDP_VALUE_CAPS (range/not-range union flattened to the range layout)
    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_VALUE_CAPS
    {
        public ushort UsagePage;
        public byte ReportID, IsAlias;
        public ushort BitField, LinkCollection, LinkUsage, LinkUsagePage;
        public byte IsRange, IsStringRange, IsDesignatorRange, IsAbsolute, HasNull, Reserved;
        public ushort BitSize, ReportCount;
        public ushort R2a, R2b, R2c, R2d, R2e;
        public uint UnitsExp, Units;
        public int LogicalMin, LogicalMax, PhysicalMin, PhysicalMax;
        public ushort UsageMin, UsageMax, StringMin, StringMax, DesignatorMin, DesignatorMax, DataIndexMin, DataIndexMax;
    }

    static class N
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(IntPtr h, byte[] buf, uint len, out uint written, IntPtr overlapped);
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint SHARE_RW = 3;
        public const uint OPEN_EXISTING = 3;
        public const int HIDP_OK = 0x00110000;
        public static readonly IntPtr INVALID = new IntPtr(-1);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(IntPtr h, byte[] buf, uint n, out uint read, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CancelIoEx(IntPtr h, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, uint inSize, byte[] outBuf, uint outSize, out uint ret, IntPtr ov);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, uint index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, uint size, out uint required, ref SP_DEVINFO_DATA devInfo);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA devInfo, StringBuilder id, uint size, out uint required);
        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("hid.dll")]
        public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll", SetLastError = true)]
        public static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll", SetLastError = true)]
        public static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr pd);
        [DllImport("hid.dll", SetLastError = true)]
        public static extern bool HidD_FreePreparsedData(IntPtr pd);
        [DllImport("hid.dll")]
        public static extern int HidP_GetCaps(IntPtr pd, out HIDP_CAPS caps);
        [DllImport("hid.dll")]
        public static extern int HidP_GetValueCaps(int type, [Out] HIDP_VALUE_CAPS[] caps, ref ushort len, IntPtr pd);
        [DllImport("hid.dll")]
        public static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] usages, ref uint len, IntPtr pd, byte[] report, uint reportLen);
        [DllImport("hid.dll")]
        public static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, IntPtr pd, byte[] report, uint reportLen);
    }

    // ------------------------------------------------------------------ device enumeration
    class Iface { public string Path; public string InstanceId; }

    static class Setup
    {
        public static List<Iface> Enum(Guid g)
        {
            List<Iface> list = new List<Iface>();
            IntPtr set = N.SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT | DEVICEINTERFACE
            if (set == N.INVALID) return list;
            try
            {
                for (uint i = 0; ; i++)
                {
                    SP_DEVICE_INTERFACE_DATA d = new SP_DEVICE_INTERFACE_DATA();
                    d.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!N.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;

                    SP_DEVINFO_DATA di = new SP_DEVINFO_DATA();
                    di.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    uint req;
                    N.SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out req, ref di);
                    if (req == 0) continue;

                    IntPtr buf = Marshal.AllocHGlobal((int)req);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!N.SetupDiGetDeviceInterfaceDetail(set, ref d, buf, req, out req, ref di)) continue;
                        Iface f = new Iface();
                        f.Path = Marshal.PtrToStringAuto(IntPtr.Add(buf, 4));
                        StringBuilder sb = new StringBuilder(512);
                        uint r;
                        if (N.SetupDiGetDeviceInstanceId(set, ref di, sb, 512, out r)) f.InstanceId = sb.ToString();
                        list.Add(f);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { N.SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        public static Guid HidGuid() { Guid g; N.HidD_GetHidGuid(out g); return g; }

        // 1 = gamepad/joystick, 0 = something else, -1 = could not be queried (retry later)
        public static int Probe(string path, out ushort vid, out ushort pid)
        {
            vid = 0; pid = 0;
            IntPtr h = N.CreateFile(path, 0, N.SHARE_RW, IntPtr.Zero, N.OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == N.INVALID) return -1;
            try
            {
                HIDD_ATTRIBUTES a = new HIDD_ATTRIBUTES();
                a.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
                if (!N.HidD_GetAttributes(h, ref a)) return -1;
                vid = a.VendorID; pid = a.ProductID;
                IntPtr pd;
                if (!N.HidD_GetPreparsedData(h, out pd)) return -1;
                try
                {
                    HIDP_CAPS c;
                    if (N.HidP_GetCaps(pd, out c) != N.HIDP_OK) return -1;
                    return (c.UsagePage == 1 && (c.Usage == 4 || c.Usage == 5)) ? 1 : 0;
                }
                finally { N.HidD_FreePreparsedData(pd); }
            }
            finally { N.CloseHandle(h); }
        }
    }

    // ------------------------------------------------------------------ ViGEmBus (talks to the driver directly, no DLLs needed)
    class VirtualX360
    {
        static readonly Guid BusGuid = new Guid("96E42B22-F5E9-42F8-B043-ED0F932F014F");

        // CTL_CODE(FILE_DEVICE_BUS_EXTENDER 0x2A, 0x801 + n, METHOD_BUFFERED, FILE_WRITE_DATA)
        static uint Ctl(uint n) { return (0x2Au << 16) | (2u << 14) | ((0x801u + n) << 2); }
        static readonly uint PLUG = Ctl(0), UNPLUG = Ctl(1), CHECK = Ctl(2), WAIT = Ctl(3), SUBMIT = Ctl(0x201);

        // the rumble request needs read and write access, unlike the others
        static readonly uint NOTIFY = Ctl(0x200) | (1u << 14);

        IntPtr h; uint serial; bool disposed;
        byte[] rep = new byte[20];
        byte[] last = new byte[20];

        public static bool BusPresent() { return Setup.Enum(BusGuid).Count > 0; }

        VirtualX360(IntPtr handle, uint s)
        {
            h = handle; serial = s;
            BitConverter.GetBytes(20).CopyTo(rep, 0);
            BitConverter.GetBytes(s).CopyTo(rep, 4);
        }

        public static VirtualX360 Create(out string err)
        {
            err = null;
            List<Iface> ifs = Setup.Enum(BusGuid);
            if (ifs.Count == 0) { err = "ViGEmBus driver not found"; return null; }
            IntPtr h = N.CreateFile(ifs[0].Path, N.GENERIC_READ | N.GENERIC_WRITE, N.SHARE_RW, IntPtr.Zero, N.OPEN_EXISTING, 0x80, IntPtr.Zero);
            if (h == N.INVALID) { err = "cannot open ViGEmBus (error " + Marshal.GetLastWin32Error() + ")"; return null; }

            uint r;
            byte[] v = new byte[8];
            BitConverter.GetBytes(8).CopyTo(v, 0);
            BitConverter.GetBytes(1).CopyTo(v, 4);
            if (!N.DeviceIoControl(h, CHECK, v, 8, null, 0, out r, IntPtr.Zero))
            {
                err = "ViGEmBus version check failed (error " + Marshal.GetLastWin32Error() + ")";
                N.CloseHandle(h); return null;
            }

            int lastErr = 0;
            for (uint s = 1; s <= 16; s++)
            {
                byte[] p = new byte[16]; // Size, SerialNo, TargetType(0 = Xbox360), VendorId(0), ProductId(0)
                BitConverter.GetBytes(16).CopyTo(p, 0);
                BitConverter.GetBytes(s).CopyTo(p, 4);
                if (N.DeviceIoControl(h, PLUG, p, 16, null, 0, out r, IntPtr.Zero))
                {
                    VirtualX360 pad = new VirtualX360(h, s);
                    pad.BusPath = ifs[0].Path;
                    byte[] w = new byte[8];
                    BitConverter.GetBytes(8).CopyTo(w, 0);
                    BitConverter.GetBytes(s).CopyTo(w, 4);
                    N.DeviceIoControl(h, WAIT, w, 8, null, 0, out r, IntPtr.Zero);
                    Thread.Sleep(150);
                    return pad;
                }
                lastErr = Marshal.GetLastWin32Error();
            }
            err = "could not plug in a virtual pad (error " + lastErr + ")";
            N.CloseHandle(h);
            return null;
        }

        public string BusPath;
        IntPtr listen = new IntPtr(-1);

        // ViGEmBus completes this request each time a game changes the motors
        public void ListenRumble(Action<byte, byte> motors)
        {
            listen = N.CreateFile(BusPath, N.GENERIC_READ | N.GENERIC_WRITE, N.SHARE_RW, IntPtr.Zero, N.OPEN_EXISTING, 0x80, IntPtr.Zero);
            if (listen == N.INVALID) { Log.W("rumble: cannot open ViGEmBus"); return; }
            Thread t = new Thread(delegate()
            {
                IntPtr own = listen;
                byte[] q = new byte[12];
                uint got;
                while (!disposed)
                {
                    BitConverter.GetBytes(12).CopyTo(q, 0); BitConverter.GetBytes(serial).CopyTo(q, 4);
                    if (!N.DeviceIoControl(own, NOTIFY, q, 12, q, 12, out got, IntPtr.Zero)) { if (!disposed) Log.W("rumble listen error " + Marshal.GetLastWin32Error()); break; }
                    motors(q[8], q[9]);
                }
                N.CloseHandle(own);
            });
            t.IsBackground = true; t.Start();
        }

        public void Submit(ushort buttons, byte lt, byte rt, short lx, short ly, short rx, short ry)
        {
            if (disposed) return;
            BitConverter.GetBytes(buttons).CopyTo(rep, 8);
            rep[10] = lt; rep[11] = rt;
            BitConverter.GetBytes(lx).CopyTo(rep, 12);
            BitConverter.GetBytes(ly).CopyTo(rep, 14);
            BitConverter.GetBytes(rx).CopyTo(rep, 16);
            BitConverter.GetBytes(ry).CopyTo(rep, 18);
            bool same = true;
            for (int i = 8; i < 20; i++) if (rep[i] != last[i]) { same = false; break; }
            if (same) return;
            uint r;
            N.DeviceIoControl(h, SUBMIT, rep, 20, null, 0, out r, IntPtr.Zero);
            Buffer.BlockCopy(rep, 0, last, 0, 20);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (listen != N.INVALID) N.CancelIoEx(listen, IntPtr.Zero);
            try
            {
                uint r;
                byte[] u = new byte[8];
                BitConverter.GetBytes(8).CopyTo(u, 0);
                BitConverter.GetBytes(serial).CopyTo(u, 4);
                N.DeviceIoControl(h, UNPLUG, u, 8, null, 0, out r, IntPtr.Zero);
            }
            catch { }
            N.CloseHandle(h);
        }
    }

    // ------------------------------------------------------------------ HidHide (via its command-line tool)
    static class HidHide
    {
        static string cli;

        public static bool Init()
        {
            string[] roots = new string[] {
                Environment.GetEnvironmentVariable("ProgramW6432"),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) };
            foreach (string root in roots)
            {
                if (string.IsNullOrEmpty(root)) continue;
                string b = Path.Combine(root, @"Nefarius Software Solutions\HidHide");
                string[] c = new string[] { Path.Combine(b, @"x64\HidHideCLI.exe"), Path.Combine(b, "HidHideCLI.exe") };
                foreach (string p in c) if (File.Exists(p)) { cli = p; break; }
                if (cli != null) break;
            }
            if (cli == null) return false;
            Run("--inv-off"); // whitelist mode: listed apps can still see hidden devices
            Run("--app-reg \"" + Application.ExecutablePath + "\"");
            Run("--cloak-on");
            return true;
        }

        public static void Hide(string id) { if (cli != null && !string.IsNullOrEmpty(id)) Run("--dev-hide \"" + id + "\""); }
        public static void Unhide(string id) { if (cli != null && !string.IsNullOrEmpty(id)) Run("--dev-unhide \"" + id + "\""); }

        static string Run(string args)
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(cli, args);
                si.UseShellExecute = false; si.CreateNoWindow = true;
                si.RedirectStandardOutput = true; si.RedirectStandardError = true;
                using (Process p = Process.Start(si))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(5000);
                    Log.W("HidHideCLI " + args + " -> " + p.ExitCode);
                    return o;
                }
            }
            catch (Exception e) { Log.W("HidHideCLI failed: " + e.Message); return ""; }
        }
    }

    // ------------------------------------------------------------------ config / profiles
    class Profile
    {
        public Dictionary<string, int> Btn = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public int LX = 0x30, LY = 0x31, RX = -1, RY = -1, LT = -1, RT = -1;
        public bool StickRSet, TrigSet;
        public HashSet<string> Invert = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public double Deadzone = 0.06;
        public bool SwapSticks, SwapTriggers;
        public Dictionary<string, string> Act = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { {"P1","A"}, {"P2","B"} };   // what the back buttons press
        public HashSet<string> Turbo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public double FullTilt = 0.90;                // stick counts as fully pushed from here
        public Dictionary<int, double[]> Cal = new Dictionary<int, double[]>();   // axis -> min, center, max

        public Profile()
        {
            // Layout used by most DirectInput pads (Logitech F310 "D" mode, DualShock 4, DualSense...)
            string[] n = { "X", "A", "B", "Y", "LB", "RB", "LT", "RT", "Back", "Start", "LS", "RS", "Guide" };
            for (int i = 0; i < n.Length; i++) Btn[n[i]] = i + 1;
            Invert.Add("LY"); Invert.Add("RY");
            Btn["P1"] = 0; Btn["P2"] = 0; Btn["Up"] = Src.Up; Btn["Down"] = Src.Down; Btn["Left"] = Src.Left; Btn["Right"] = Src.Right;
        }
    }

    // a bind source is a DirectInput button number, a d-pad direction, or 0 (unbound)
    static class Src
    {
        public const int Up = 1001, Down = 1002, Left = 1003, Right = 1004;
        static readonly string[] D = { "DUp", "DDown", "DLeft", "DRight" };

        public static int Parse(string s)
        {
            if (s.Equals("none", StringComparison.OrdinalIgnoreCase)) return 0;
            for (int i = 0; i < 4; i++) if (s.Equals(D[i], StringComparison.OrdinalIgnoreCase)) return Up + i;
            return int.Parse(s, CultureInfo.InvariantCulture);
        }
        public static string Ini(int v) { return v == 0 ? "none" : v >= Up ? D[v - Up] : v.ToString(); }
        public static string Label(int v) { return v == 0 ? "(none)" : v >= Up ? "D-pad " + D[v - Up].Substring(1) : "Button " + v; }
    }

    static class Config
    {
        public static readonly string IniPath = Path.Combine(Log.Dir, "padbridge.ini");
        static readonly Dictionary<string, string> BtnNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            {"a","A"},{"b","B"},{"x","X"},{"y","Y"},{"lb","LB"},{"rb","RB"},{"lt","LT"},{"rt","RT"},
            {"up","Up"},{"down","Down"},{"left","Left"},{"right","Right"},{"back","Back"},{"start","Start"},{"ls","LS"},{"rs","RS"},{"guide","Guide"},{"p1","P1"},{"p2","P2"} };

        const string DefaultIni =
"; PadBridge config. Lines starting with ; are comments.\r\n" +
"; Changes apply when a controller is (re)connected or PadBridge is restarted.\r\n" +
";\r\n" +
"; Button values are the DirectInput button numbers (1 = first button) of YOUR pad.\r\n" +
"; Keys: A B X Y LB RB LT RT Back Start LS RS Guide   (LT/RT here = digital triggers)\r\n" +
"; Axis keys use the names X Y Z Rx Ry Rz:\r\n" +
";   stickL=X,Y   stickR=Z,Rz   triggers=Rx,Ry (or none)   invert=LY,RY   deadzone=0.06\r\n" +
";\r\n" +
"; Defaults (stick/trigger axes are auto-detected) fit most pads, so you may not need this.\r\n" +
"; Per-device sections use the VID:PID in hex, e.g.:\r\n" +
";\r\n" +
"; [054c:09cc]     ; DualShock 4 v2\r\n" +
"; deadzone=0.08\r\n" +
";\r\n" +
"; [057e:2009]     ; Nintendo Switch Pro (positional A/B/X/Y)\r\n" +
"; A=1\r\n" +
"; B=2\r\n" +
"; X=3\r\n" +
"; Y=4\r\n" +
"\r\n" +
"[default]\r\n" +
"deadzone=0.06\r\n";

        static Dictionary<string, Dictionary<string, string>> Load()
        {
            Dictionary<string, Dictionary<string, string>> sec =
                new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(IniPath)) File.WriteAllText(IniPath, DefaultIni);
                string cur = "default";
                foreach (string raw in File.ReadAllLines(IniPath))
                {
                    string line = raw;
                    int sc = line.IndexOf(';'); if (sc >= 0) line = line.Substring(0, sc);
                    line = line.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) { cur = line.Substring(1, line.Length - 2).Trim(); continue; }
                    int eq = line.IndexOf('='); if (eq < 0) continue;
                    if (!sec.ContainsKey(cur)) sec[cur] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    sec[cur][line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception e) { Log.W("config: " + e.Message); }
            return sec;
        }

        public static string AxisName(int id)
        {
            string[] n = { "X", "Y", "Z", "Rx", "Ry", "Rz" };
            return id >= 0x30 && id <= 0x35 ? n[id - 0x30] : "none";
        }

        static int AxisId(string s)
        {
            switch (s.Trim().ToLowerInvariant())
            {
                case "x": return 0x30; case "y": return 0x31; case "z": return 0x32;
                case "rx": return 0x33; case "ry": return 0x34; case "rz": return 0x35;
                default: return -1;
            }
        }

        static void Apply(Profile p, Dictionary<string, string> d)
        {
            if (d == null) return;
            foreach (KeyValuePair<string, string> kv in d)
            {
                try
                {
                    string k = kv.Key.ToLowerInvariant(), v = kv.Value;
                    string canon;
                    if (BtnNames.TryGetValue(k, out canon)) { p.Btn[canon] = Src.Parse(v); continue; }
                    string[] parts = v.Split(',');
                    switch (k)
                    {
                        case "deadzone": p.Deadzone = double.Parse(v, CultureInfo.InvariantCulture); break;
                        case "stickl": p.LX = AxisId(parts[0]); p.LY = AxisId(parts[1]); break;
                        case "stickr": p.RX = AxisId(parts[0]); p.RY = AxisId(parts[1]); p.StickRSet = true; break;
                        case "triggers":
                            p.TrigSet = true;
                            if (parts.Length >= 2) { p.LT = AxisId(parts[0]); p.RT = AxisId(parts[1]); } else { p.LT = -1; p.RT = -1; }
                            break;
                        case "p1action": p.Act["P1"] = v.Trim(); break;
                        case "p2action": p.Act["P2"] = v.Trim(); break;
                        case "turbo": p.Turbo.Clear(); foreach (string t in parts) if (t.Trim().Length > 0) p.Turbo.Add(t.Trim()); break;
                        case "fulltilt": p.FullTilt = Math.Max(0.6, Math.Min(1.0, double.Parse(v, CultureInfo.InvariantCulture))); break;
                        case "calibration":
                            p.Cal.Clear();
                            foreach (string s in v.Split('|'))
                            {
                                string[] c = s.Split(':');
                                if (c.Length == 4) p.Cal[AxisId(c[0])] = new double[] {
                                    double.Parse(c[1], CultureInfo.InvariantCulture), double.Parse(c[2], CultureInfo.InvariantCulture), double.Parse(c[3], CultureInfo.InvariantCulture) };
                            }
                            break;
                        case "swapsticks": p.SwapSticks = v == "1"; break;
                        case "swaptriggers": p.SwapTriggers = v == "1"; break;
                        case "invert":
                            p.Invert.Clear();
                            foreach (string s in parts) if (s.Trim().Length > 0) p.Invert.Add(s.Trim());
                            break;
                    }
                }
                catch (Exception e) { Log.W("config key '" + kv.Key + "': " + e.Message); }
            }
        }

        // writes the editor's settings into the [vid:pid] section, keeping everything else
        public static void Save(string key, Profile p)
        {
            Load(); // creates the file if missing
            List<string> managed = new List<string>(BtnNames.Keys);
            managed.AddRange(new string[] { "deadzone", "invert", "stickl", "stickr", "swapsticks", "swaptriggers", "fulltilt", "calibration", "p1action", "p2action", "turbo" });
            List<string> outp = new List<string>();
            bool inside = false; int at = -1;
            foreach (string raw in File.ReadAllLines(IniPath))
            {
                int sc = raw.IndexOf(';');
                string line = (sc >= 0 ? raw.Substring(0, sc) : raw).Trim();
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    inside = line.Substring(1, line.Length - 2).Trim().Equals(key, StringComparison.OrdinalIgnoreCase);
                    outp.Add(raw);
                    if (inside) at = outp.Count;
                    continue;
                }
                int eq = line.IndexOf('=');
                if (inside && eq > 0 && managed.Contains(line.Substring(0, eq).Trim().ToLowerInvariant())) continue;
                outp.Add(raw);
            }
            if (at < 0) { outp.Add(""); outp.Add("[" + key + "]"); at = outp.Count; }

            List<string> add = new List<string>();
            foreach (KeyValuePair<string, int> kv in p.Btn) add.Add(kv.Key + "=" + Src.Ini(kv.Value));
            add.Add("deadzone=" + p.Deadzone.ToString(CultureInfo.InvariantCulture));
            add.Add("invert=" + string.Join(",", new List<string>(p.Invert).ToArray()));
            if (p.StickRSet)
            {
                add.Add("stickl=" + AxisName(p.LX) + "," + AxisName(p.LY));
                add.Add("stickr=" + AxisName(p.RX) + "," + AxisName(p.RY));
            }
            add.Add("p1action=" + p.Act["P1"]); add.Add("p2action=" + p.Act["P2"]);
            add.Add("turbo=" + string.Join(",", new List<string>(p.Turbo).ToArray()));
            add.Add("fulltilt=" + p.FullTilt.ToString(CultureInfo.InvariantCulture));
            List<string> cal = new List<string>();
            foreach (KeyValuePair<int, double[]> c in p.Cal)
                cal.Add(AxisName(c.Key) + ":" + c.Value[0].ToString("0.####", CultureInfo.InvariantCulture) + ":" +
                    c.Value[1].ToString("0.####", CultureInfo.InvariantCulture) + ":" + c.Value[2].ToString("0.####", CultureInfo.InvariantCulture));
            int game = key.IndexOf('@');
            if (cal.Count > 0 && game < 0) add.Add("calibration=" + string.Join("|", cal.ToArray()));
            add.Add("swapsticks=" + (p.SwapSticks ? "1" : "0"));
            add.Add("swaptriggers=" + (p.SwapTriggers ? "1" : "0"));
            outp.InsertRange(at, add);
            File.WriteAllLines(IniPath, outp.ToArray());
            if (game >= 0 && cal.Count > 0) SetLine(key.Substring(0, game), "calibration", string.Join("|", cal.ToArray()));
            Changed = true;
        }

        // replaces one setting in one section
        static void SetLine(string section, string name, string value)
        {
            List<string> outp = new List<string>();
            bool inside = false; int at = -1;
            foreach (string raw in File.ReadAllLines(IniPath))
            {
                string line = raw.Trim();
                if (line.StartsWith("["))
                {
                    inside = line.StartsWith("[" + section + "]", StringComparison.OrdinalIgnoreCase);
                    outp.Add(raw);
                    if (inside) at = outp.Count;
                    continue;
                }
                if (inside && line.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)) continue;
                outp.Add(raw);
            }
            if (at < 0) { outp.Add(""); outp.Add("[" + section + "]"); at = outp.Count; }
            outp.Insert(at, name + "=" + value);
            File.WriteAllLines(IniPath, outp.ToArray());
        }

        public static volatile bool Changed;        // saved since the game watcher last looked

        public static volatile string Game = "";    // foreground game that has its own profile

        // removes a game's profile for every controller
        public static void Delete(string exe)
        {
            List<string> outp = new List<string>();
            bool skip = false;
            foreach (string raw in File.ReadAllLines(IniPath))
            {
                int sc = raw.IndexOf(';');
                string line = (sc >= 0 ? raw.Substring(0, sc) : raw).Trim();
                if (line.StartsWith("[") && line.EndsWith("]"))
                    skip = line.Substring(0, line.Length - 1).EndsWith("@" + exe, StringComparison.OrdinalIgnoreCase);
                if (!skip) outp.Add(raw);
            }
            File.WriteAllLines(IniPath, outp.ToArray());
            Changed = true;
        }

        // every game that already has a saved profile
        public static List<string> Games()
        {
            List<string> list = new List<string>();
            foreach (string k in Load().Keys)
            {
                int at = k.IndexOf('@');
                if (at >= 0 && !list.Contains(k.Substring(at + 1))) list.Add(k.Substring(at + 1));
            }
            return list;
        }

        public static bool HasGame(string exe)
        {
            foreach (string k in Load().Keys) if (k.EndsWith("@" + exe, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static Profile For(ushort vid, ushort pid) { return For(vid, pid, Game); }

        public static Profile For(ushort vid, ushort pid, string exe)
        {
            Dictionary<string, Dictionary<string, string>> sec = Load();
            Profile p = new Profile();
            Dictionary<string, string> d;
            if (sec.TryGetValue("default", out d)) Apply(p, d);
            string key = vid.ToString("x4") + ":" + pid.ToString("x4");
            if (sec.TryGetValue(key, out d)) Apply(p, d);
            if (exe.Length > 0 && sec.TryGetValue(key + "@" + exe, out d)) { d.Remove("calibration"); Apply(p, d); }
            return p;
        }
    }

    // ------------------------------------------------------------------ one physical pad -> one virtual pad
    class Axis { public ushort Usage, Link; public int Min, Max, Bits; public double Norm = 0.5; public long Raw; public bool Seen; }

    class Worker
    {
        public volatile bool Dead, Failed, Reload;
        public static volatile bool Editing;          // editor open: virtual pad stays neutral
        public volatile int[] Held = new int[0];      // physical inputs currently pressed
        public readonly string Path, Instance, Name;
        public readonly ushort vid, pid;
        readonly Action<string> info;
        Thread th; volatile bool stop;
        IntPtr h = new IntPtr(-1);
        VirtualX360 pad;

        static readonly Dictionary<string, ushort> Flags = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase) {
            {"Up",0x0001},{"Down",0x0002},{"Left",0x0004},{"Right",0x0008},{"A",0x1000},{"B",0x2000},{"X",0x4000},{"Y",0x8000},{"LB",0x0100},{"RB",0x0200},
            {"Back",0x0020},{"Start",0x0010},{"LS",0x0040},{"RS",0x0080},{"Guide",0x0400} };

        public Worker(string path, string instance, ushort vid, ushort pid, Action<string> info)
        {
            Path = path; Instance = instance; this.vid = vid; this.pid = pid; this.info = info;
            Name = vid.ToString("X4") + ":" + pid.ToString("X4");
        }

        // Switch 2 Pro rumble packet format follows SDL's open-source driver (zlib license)
        public bool CanRumble { get { return vid == 0x057E && pid == 0x2069; } }
        volatile int motorBits;
        int testStart; volatile bool testing, closing;

        public void TestRumble() { testStart = Environment.TickCount; testing = true; }

        void RumbleLoop(int length)
        {
            IntPtr o = N.CreateFile(Path, N.GENERIC_WRITE, N.SHARE_RW, IntPtr.Zero, N.OPEN_EXISTING, 0, IntPtr.Zero);
            if (o == N.INVALID) { Log.W(Name + ": rumble open error " + Marshal.GetLastWin32Error()); return; }
            byte[] r = new byte[Math.Max(64, length)];
            int seq = 0; bool on = false;
            while (!closing && !stop)
            {
                if (testing && Environment.TickCount - testStart > 700) testing = false;
                int m = testing ? 0xC0C0 : motorBits;
                if (m != 0 || on)
                {
                    on = m != 0;
                    if (!Send(o, r, seq++, (m >> 8) * 29000 / 255, (m & 255) * 29000 / 255)) break;
                }
                Thread.Sleep(12);
            }
            if (on) Send(o, r, seq, 0, 0);
            N.CloseHandle(o);
        }

        bool Send(IntPtr o, byte[] r, int seq, int low, int high)
        {
            const int hf = 0x187, lf = 0x112;
            r[0] = 0x02; r[1] = (byte)(0x50 | (seq & 15));
            r[2] = (byte)(hf & 255);
            r[3] = (byte)(((high >> 4) & 0xfc) | ((hf >> 8) & 3));
            r[4] = (byte)((high >> 12) | (lf << 4));
            r[5] = (byte)((low & 0xc0) | ((lf >> 4) & 0x3f));
            r[6] = (byte)(low >> 8);
            Array.Copy(r, 1, r, 0x11, 6);
            uint n;
            if (N.WriteFile(o, r, (uint)r.Length, out n, IntPtr.Zero)) return true;
            Log.W(Name + ": rumble write error " + Marshal.GetLastWin32Error());
            return false;
        }

        public void Start() { th = new Thread(Run); th.IsBackground = true; th.Name = "pad-" + Name; th.Start(); }

        public void Stop()
        {
            stop = true;
            try { if (h != N.INVALID) N.CancelIoEx(h, IntPtr.Zero); } catch { }
            if (th != null) th.Join(1500);
        }

        // raw 0..1 position -> -1..1, using the calibrated range if there is one
        static double Scaled(double n, int axis, Profile p)
        {
            double[] c;
            if (!p.Cal.TryGetValue(axis, out c)) return Math.Max(-1.0, Math.Min(1.0, n * 2.0 - 1.0));
            double d = n - c[1], span = d < 0 ? c[1] - c[0] : c[2] - c[1];
            return span > 0 ? Math.Max(-1.0, Math.Min(1.0, d / span)) : 0;
        }

        // deadzone and full tilt apply to the whole stick (distance from center), so every direction feels the same
        public static void Stick(Profile p, IDictionary<int, double> pos, int xa, int ya, bool invX, bool invY, out short ox, out short oy)
        {
            ox = 0; oy = 0;
            double n, x = 0, y = 0;
            if (pos.TryGetValue(xa, out n)) x = Scaled(n, xa, p);
            if (pos.TryGetValue(ya, out n)) y = Scaled(n, ya, p);
            double m = Math.Sqrt(x * x + y * y);
            if (m <= 0 || m < p.Deadzone) return;
            double outer = Math.Max(p.FullTilt, p.Deadzone + 0.05);
            double k = Math.Min(1.0, (m - p.Deadzone) / (outer - p.Deadzone)) / m;
            x *= k * (invX ? -1 : 1); y *= k * (invY ? -1 : 1);
            ox = (short)(x * 32767.0); oy = (short)(y * 32767.0);
        }

        static void Resolve(Profile prof, Dictionary<ushort, Axis> axes, out int lxa, out int lya, out int rxa, out int rya,
            out int lta, out int rta, out bool combinedZ)
        {
            lxa = prof.LX; lya = prof.LY; rxa = prof.RX; rya = prof.RY; lta = prof.LT; rta = prof.RT;
            combinedZ = false;
            if (!prof.StickRSet)
            {
                if (axes.ContainsKey(0x32) && axes.ContainsKey(0x35)) { rxa = 0x32; rya = 0x35; }
                else if (axes.ContainsKey(0x33) && axes.ContainsKey(0x34)) { rxa = 0x33; rya = 0x34; }
            }
            if (!prof.TrigSet)
            {
                if (rxa == 0x32 && axes.ContainsKey(0x33) && axes.ContainsKey(0x34)) { lta = 0x33; rta = 0x34; }
                else if (rxa == 0x33 && axes.ContainsKey(0x32)) combinedZ = true;
            }
            // an axis used by a stick can't also drive a trigger
            if (lta == lxa || lta == lya || lta == rxa || lta == rya) lta = -1;
            if (rta == lxa || rta == lya || rta == rxa || rta == rya) rta = -1;
            if (lxa == 0x32 || lya == 0x32 || rxa == 0x32 || rya == 0x32) combinedZ = false;
        }

        public volatile Dictionary<int, double> AxisPos = new Dictionary<int, double>();

        void Run()
        {
            IntPtr pd = IntPtr.Zero;
            try
            {
                for (int i = 0; i < 12 && !stop; i++)
                {
                    h = N.CreateFile(Path, N.GENERIC_READ, N.SHARE_RW, IntPtr.Zero, N.OPEN_EXISTING, 0, IntPtr.Zero);
                    if (h != N.INVALID) break;
                    Thread.Sleep(400);
                }
                if (h == N.INVALID) { Log.W(Name + ": could not open device"); return; }
                if (!N.HidD_GetPreparsedData(h, out pd)) { Log.W(Name + ": no preparsed data"); return; }
                HIDP_CAPS caps;
                if (N.HidP_GetCaps(pd, out caps) != N.HIDP_OK || caps.InputReportByteLength == 0) return;

                // axes
                Dictionary<ushort, Axis> axes = new Dictionary<ushort, Axis>();
                if (caps.NumberInputValueCaps > 0)
                {
                    HIDP_VALUE_CAPS[] vc = new HIDP_VALUE_CAPS[caps.NumberInputValueCaps];
                    ushort len = caps.NumberInputValueCaps;
                    if (N.HidP_GetValueCaps(0, vc, ref len, pd) == N.HIDP_OK)
                    {
                        for (int i = 0; i < len; i++)
                        {
                            if (vc[i].UsagePage != 1) continue;
                            ushort lo = vc[i].UsageMin, hi = vc[i].IsRange != 0 ? vc[i].UsageMax : vc[i].UsageMin;
                            for (ushort u = lo; u <= hi && u < 0x100; u++)
                            {
                                if ((u >= 0x30 && u <= 0x35) || u == 0x39)
                                {
                                    Axis a = new Axis();
                                    a.Usage = u; a.Link = vc[i].LinkCollection;
                                    a.Min = vc[i].LogicalMin; a.Max = vc[i].LogicalMax; a.Bits = vc[i].BitSize;
                                    axes[u] = a;
                                }
                            }
                        }
                    }
                }

                Profile prof = Config.For(vid, pid);
                int lxa, lya, rxa, rya, lta, rta; bool combinedZ;
                Resolve(prof, axes, out lxa, out lya, out rxa, out rya, out lta, out rta, out combinedZ);

                string err;
                pad = VirtualX360.Create(out err);
                if (pad == null) { Failed = true; Log.W(Name + ": " + err); info("Could not create virtual pad: " + err); return; }
                Log.W(Name + ": bridged (axes: " + axes.Count + ", path " + Path + ")");
                info("Controller " + Name + " connected as Xbox 360 pad");

                if (CanRumble)
                {
                    int length = caps.OutputReportByteLength;
                    Thread rt2 = new Thread(delegate() { RumbleLoop(length); }); rt2.IsBackground = true; rt2.Start();
                    pad.ListenRumble(delegate(byte large, byte small) { motorBits = (large << 8) | small; });
                }

                byte[] buf = new byte[caps.InputReportByteLength];
                HashSet<int> down = new HashSet<int>();
                int dpadBtn = 0;
                ushort[] ul = new ushort[128];

                while (!stop)
                {
                    uint got;
                    if (!N.ReadFile(h, buf, (uint)buf.Length, out got, IntPtr.Zero)) break;
                    uint rl = (uint)buf.Length;

                    // buttons (usage page 9)
                    uint cnt = (uint)ul.Length;
                    if (N.HidP_GetUsages(0, 9, 0, ul, ref cnt, pd, buf, rl) == N.HIDP_OK)
                    {
                        down.Clear();
                        for (int i = 0; i < cnt; i++) down.Add(ul[i]);
                    }
                    // d-pad exposed as buttons (generic desktop 0x90..0x93)
                    cnt = (uint)ul.Length;
                    if (N.HidP_GetUsages(0, 1, 0, ul, ref cnt, pd, buf, rl) == N.HIDP_OK)
                    {
                        dpadBtn = 0;
                        for (int i = 0; i < cnt; i++)
                        {
                            if (ul[i] == 0x90) dpadBtn |= 0x0001;
                            else if (ul[i] == 0x91) dpadBtn |= 0x0002;
                            else if (ul[i] == 0x92) dpadBtn |= 0x0008;
                            else if (ul[i] == 0x93) dpadBtn |= 0x0004;
                        }
                    }
                    // axes + hat
                    foreach (Axis a in axes.Values)
                    {
                        uint raw;
                        if (N.HidP_GetUsageValue(0, 1, a.Link, a.Usage, out raw, pd, buf, rl) != N.HIDP_OK) continue;
                        long v = raw;
                        if (a.Min < 0 && a.Bits > 0 && a.Bits < 32 && v >= (1L << (a.Bits - 1))) v -= (1L << a.Bits);
                        a.Raw = v; a.Seen = true;
                        double span = (double)(a.Max - a.Min);
                        a.Norm = span > 0 ? Math.Max(0.0, Math.Min(1.0, (v - a.Min) / span)) : 0.5;
                    }

                    // ---- collect every pressed physical input, d-pad included
                    if (Reload)
                    {
                        Reload = false; prof = Config.For(vid, pid);
                        Resolve(prof, axes, out lxa, out lya, out rxa, out rya, out lta, out rta, out combinedZ);
                    }
                    HashSet<int> held = new HashSet<int>(down);
                    if ((dpadBtn & 0x0001) != 0) held.Add(Src.Up);
                    if ((dpadBtn & 0x0002) != 0) held.Add(Src.Down);
                    if ((dpadBtn & 0x0004) != 0) held.Add(Src.Left);
                    if ((dpadBtn & 0x0008) != 0) held.Add(Src.Right);
                    Axis hat;
                    if (axes.TryGetValue(0x39, out hat) && hat.Seen && hat.Raw >= hat.Min && hat.Raw <= hat.Max)
                    {
                        int idx = (int)(hat.Raw - hat.Min);
                        if (hat.Max - hat.Min == 3) idx *= 2;
                        if (idx == 7 || idx == 0 || idx == 1) held.Add(Src.Up);
                        if (idx >= 1 && idx <= 3) held.Add(Src.Right);
                        if (idx >= 3 && idx <= 5) held.Add(Src.Down);
                        if (idx >= 5 && idx <= 7) held.Add(Src.Left);
                    }
                    if (Editing)
                    {
                        int[] snap = new int[held.Count]; held.CopyTo(snap); Held = snap;
                        Dictionary<int, double> pos = new Dictionary<int, double>();
                        foreach (Axis m in axes.Values) if (m.Usage != 0x39 && m.Seen) pos[m.Usage] = m.Norm;
                        AxisPos = pos;
                        pad.Submit(0, 0, 0, 0, 0, 0, 0);
                        continue;
                    }

                    // ---- build the Xbox 360 report
                    ushort btn = 0;
                    byte lt = 0, rt = 0;
                    foreach (KeyValuePair<string, int> kv in prof.Btn)
                    {
                        if (!held.Contains(kv.Value)) continue;
                        string o = kv.Key, act;
                        if (prof.Act.TryGetValue(o, out act)) o = act;
                        if (prof.Turbo.Contains(o) && ((Environment.TickCount / 60) & 1) != 0) continue;
                        if (o.Equals("LT", StringComparison.OrdinalIgnoreCase)) lt = 255;
                        else if (o.Equals("RT", StringComparison.OrdinalIgnoreCase)) rt = 255;
                        else { ushort f; if (Flags.TryGetValue(o, out f)) btn |= f; }
                    }
                    Axis ax;
                    if (lta > 0 && axes.TryGetValue((ushort)lta, out ax)) lt = (byte)Math.Max(lt, (int)(ax.Norm * 255.0));
                    if (rta > 0 && axes.TryGetValue((ushort)rta, out ax)) rt = (byte)Math.Max(rt, (int)(ax.Norm * 255.0));
                    if (combinedZ && axes.TryGetValue(0x32, out ax))
                    {
                        if (ax.Norm > 0.5) lt = (byte)Math.Max(lt, (int)((ax.Norm - 0.5) * 510.0));
                        else rt = (byte)Math.Max(rt, (int)((0.5 - ax.Norm) * 510.0));
                    }

                    short lx, ly, rx, ry;
                    Dictionary<int, double> cur = new Dictionary<int, double>();
                    foreach (Axis m in axes.Values) if (m.Seen) cur[m.Usage] = m.Norm;
                    Stick(prof, cur, lxa, lya, prof.Invert.Contains("LX"), prof.Invert.Contains("LY"), out lx, out ly);
                    Stick(prof, cur, rxa, rya, prof.Invert.Contains("RX"), prof.Invert.Contains("RY"), out rx, out ry);

                    if (prof.SwapTriggers) { byte tt = lt; lt = rt; rt = tt; }
                    if (prof.SwapSticks) { short tx = lx, ty = ly; lx = rx; ly = ry; rx = tx; ry = ty; }
                    pad.Submit(btn, lt, rt, lx, ly, rx, ry);
                }
            }
            catch (Exception e) { Log.W(Name + ": " + e); }
            finally
            {
                closing = true;
                if (pad != null) { pad.Dispose(); pad = null; }
                if (pd != IntPtr.Zero) N.HidD_FreePreparsedData(pd);
                if (h != N.INVALID) { N.CloseHandle(h); h = N.INVALID; }
                Dead = true;
            }
        }
    }

    // ------------------------------------------------------------------ scanner
    class Bridge
    {
        public event Action<string> Status;
        public event Action<string> Info;

        readonly Dictionary<string, Worker> workers = new Dictionary<string, Worker>();
        readonly Dictionary<string, DateTime> cooldown = new Dictionary<string, DateTime>();
        readonly HashSet<string> ignored = new HashSet<string>();
        readonly List<string> hidden = new List<string>();
        Thread t; volatile bool run; bool hidhide, warnedBus;
        string lastStatus = "";

        void Say(string m) { Action<string> e = Info; if (e != null) e(m); }

        public void Start() { run = true; t = new Thread(Loop); t.IsBackground = true; t.Name = "scan"; t.Start(); }

        public void Stop()
        {
            run = false;
            if (t != null) t.Join(4000);
            lock (workers) { foreach (Worker w in workers.Values) w.Stop(); workers.Clear(); }
            if (hidhide) foreach (string id in hidden) HidHide.Unhide(id);
            hidden.Clear();
            if (hidhide) Remember();
        }

        public List<Worker> Pads()
        {
            lock (workers) { return new List<Worker>(workers.Values); }
        }

        volatile bool resetWanted;
        public void Reset() { resetWanted = true; }

        // runs on the scan thread, so it can't collide with a scan in progress
        void DoReset()
        {
            resetWanted = false;
            lock (workers) { foreach (Worker w in workers.Values) w.Stop(); workers.Clear(); }
            ignored.Clear(); cooldown.Clear();
        }

        static readonly string HiddenFile = Path.Combine(Log.Dir, "hidden.txt");

        void Remember()
        {
            try { File.WriteAllLines(HiddenFile, hidden.ToArray()); } catch (Exception e) { Log.W("hidden list: " + e.Message); }
        }

        // unhide anything a force-closed run left behind
        void Restore()
        {
            try
            {
                if (!File.Exists(HiddenFile)) return;
                foreach (string id in File.ReadAllLines(HiddenFile)) HidHide.Unhide(id);
                File.Delete(HiddenFile);
            }
            catch (Exception e) { Log.W("restore: " + e.Message); }
        }

        void Loop()
        {
            hidhide = HidHide.Init();
            if (hidhide) Restore();
            if (!hidhide)
            {
                Log.W("HidHide not found");
                Say("HidHide isn't installed, so games may see both your real controller and the virtual one.");
            }
            while (run)
            {
                try { if (resetWanted) DoReset(); Scan(); } catch (Exception e) { Log.W("scan: " + e); }
                for (int i = 0; i < 20 && run; i++) Thread.Sleep(100);
            }
        }

        void Scan()
        {
            if (!VirtualX360.BusPresent())
            {
                if (!warnedBus) { warnedBus = true; Say("ViGEmBus driver not found. Install it, PadBridge will pick it up automatically."); }
                SetStatus("PadBridge: ViGEmBus missing");
                return;
            }
            warnedBus = false;

            List<Iface> ifs = Setup.Enum(Setup.HidGuid());
            HashSet<string> present = new HashSet<string>();
            foreach (Iface f in ifs) present.Add(f.Path.ToLowerInvariant());

            lock (workers)
            {
                List<string> keys = new List<string>(workers.Keys);
                foreach (string k in keys)
                {
                    Worker w = workers[k];
                    if (w.Dead || !present.Contains(k))
                    {
                        w.Stop(); workers.Remove(k);
                        if (w.Failed)
                        {
                            HidHide.Unhide(w.Instance); hidden.Remove(w.Instance); Remember();
                            cooldown[k] = DateTime.Now.AddSeconds(30);
                        }
                    }
                }
            }

            foreach (Iface f in ifs)
            {
                if (!run) break;
                string key = f.Path.ToLowerInvariant();
                lock (workers) { if (workers.ContainsKey(key)) continue; }
                if (ignored.Contains(key)) continue;
                DateTime until;
                if (cooldown.TryGetValue(key, out until) && until > DateTime.Now) continue;
                if (key.Contains("&ig_")) { ignored.Add(key); continue; } // already an XInput device (incl. our own virtual pads)

                ushort vid, pid;
                int kind = Setup.Probe(f.Path, out vid, out pid);
                if (kind == 0) { ignored.Add(key); continue; }
                if (kind < 0) continue;

                if (hidhide)
                {
                    HidHide.Hide(f.InstanceId);
                    if (!hidden.Contains(f.InstanceId)) hidden.Add(f.InstanceId);
                    Remember();
                    Thread.Sleep(400);
                }
                Worker nw = new Worker(f.Path, f.InstanceId, vid, pid, Say);
                lock (workers) { workers[key] = nw; }
                nw.Start();
            }

            int n;
            lock (workers) { n = workers.Count; }
            SetStatus(n == 0 ? "PadBridge: waiting for a controller" : "PadBridge: " + n + " controller" + (n == 1 ? "" : "s") + " active");
        }

        void SetStatus(string s)
        {
            if (s == lastStatus) return;
            lastStatus = s;
            Action<string> e = Status; if (e != null) e(s);
        }
    }

    // ------------------------------------------------------------------ light / dark look
    static class Theme
    {
        static readonly string FilePath = Path.Combine(Log.Dir, "theme.txt");
        public static bool Dark;
        public static Color Window { get { return Dark ? Color.FromArgb(18, 22, 29) : Color.FromArgb(244, 246, 249); } }
        public static Color Surface { get { return Dark ? Color.FromArgb(36, 43, 55) : Color.White; } }
        public static Color Ink { get { return Dark ? Color.FromArgb(232, 236, 242) : Color.FromArgb(28, 33, 41); } }
        public static Color Edge { get { return Dark ? Color.FromArgb(66, 77, 96) : Color.FromArgb(200, 207, 218); } }
        public static readonly Color Accent = Color.FromArgb(46, 160, 80);

        // saved choice, otherwise follow Windows
        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath)) { Dark = File.ReadAllText(FilePath).Trim() == "dark"; return; }
                object v = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
                Dark = v is int && (int)v == 0;
            }
            catch { }
        }

        public static void Set(bool dark)
        {
            Dark = dark;
            try { File.WriteAllText(FilePath, dark ? "dark" : "light"); } catch { }
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        public static void Apply(Form f)
        {
            f.BackColor = Window; f.ForeColor = Ink;
            Paint(f);
            try { int on = Dark ? 1 : 0; DwmSetWindowAttribute(f.Handle, 20, ref on, 4); } catch { }   // title bar
        }

        static void Paint(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                Button b = c as Button;
                if (b != null)
                {
                    b.FlatStyle = FlatStyle.Flat; b.BackColor = Surface; b.ForeColor = Ink;
                    b.FlatAppearance.BorderColor = Edge; b.Cursor = Cursors.Hand;
                }
                ComboBox box = c as ComboBox;
                if (box != null) { box.FlatStyle = FlatStyle.Flat; box.BackColor = Surface; box.ForeColor = Ink; }
                if (c is NumericUpDown) { c.BackColor = Surface; c.ForeColor = Ink; }
                if (c is Panel) Paint(c);
            }
        }
    }

    class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Surface; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Surface; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Surface; } }
        public override Color MenuItemSelected { get { return Theme.Edge; } }
        public override Color MenuItemBorder { get { return Theme.Edge; } }
        public override Color MenuBorder { get { return Theme.Edge; } }
        public override Color SeparatorDark { get { return Theme.Edge; } }
        public override Color SeparatorLight { get { return Theme.Surface; } }
        public override Color CheckBackground { get { return Theme.Accent; } }
        public override Color CheckSelectedBackground { get { return Theme.Accent; } }
    }

    class MenuLook : ToolStripProfessionalRenderer
    {
        public MenuLook() : base(new MenuColors()) { }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? Theme.Ink : Color.Gray; base.OnRenderItemText(e); }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Theme.Ink; base.OnRenderArrow(e); }
    }

    // ------------------------------------------------------------------ tray UI
    class TrayApp : ApplicationContext
    {
        const string TaskName = "PadBridge";
        readonly NotifyIcon ni = new NotifyIcon();
        readonly Control marshal = new Control();
        readonly ToolStripMenuItem statusItem = new ToolStripMenuItem("PadBridge starting...");
        readonly ToolStripMenuItem autoItem = new ToolStripMenuItem("Start with Windows");
        readonly Bridge bridge = new Bridge();

        public TrayApp()
        {
            IntPtr dummy = marshal.Handle; // force handle creation so BeginInvoke works from worker threads
            statusItem.Enabled = false;
            ToolStripMenuItem reconnect = new ToolStripMenuItem("Reconnect controllers");
            ToolStripMenuItem cfg = new ToolStripMenuItem("Open config");
            ToolStripMenuItem log = new ToolStripMenuItem("Open log");
            ToolStripMenuItem exit = new ToolStripMenuItem("Exit");
            reconnect.Click += delegate { bridge.Reset(); };
            ToolStripMenuItem binds = new ToolStripMenuItem("Edit binds...");
            binds.Click += delegate { ShowBinds(); };
            ni.DoubleClick += delegate { ShowBinds(); };
            ToolStripMenuItem help = new ToolStripMenuItem("Help and drivers");
            help.DropDownItems.Add("Download ViGEmBus (required)", null, delegate { Open("https://github.com/nefarius/ViGEmBus/releases"); });
            help.DropDownItems.Add("Download HidHide (stops double input)", null, delegate { Open("https://github.com/nefarius/HidHide/releases"); });
            cfg.Click += delegate { Config.For(0, 0); try { Process.Start("notepad.exe", "\"" + Config.IniPath + "\""); } catch { } };
            log.Click += delegate { try { Process.Start("notepad.exe", "\"" + Log.LogPath + "\""); } catch { } };
            exit.Click += delegate { Quit(); };
            autoItem.Click += delegate { SetAutostart(!AutostartOn()); autoItem.Checked = AutostartOn(); };

            ContextMenuStrip m = new ContextMenuStrip();
            m.Items.Add(statusItem); m.Items.Add(new ToolStripSeparator());
            m.Items.Add(binds); m.Items.Add(reconnect); m.Items.Add(autoItem); m.Items.Add(cfg); m.Items.Add(log); m.Items.Add(help);
            m.Items.Add("Test rumble", null, delegate
            {
                List<Worker> pads = bridge.Pads();
                foreach (Worker w in pads)
                    if (w.CanRumble) w.TestRumble();
                    else ni.ShowBalloonTip(4000, "PadBridge", "Rumble isn't supported for controller " + w.Name + " yet.", ToolTipIcon.Info);
                if (pads.Count == 0) ni.ShowBalloonTip(3000, "PadBridge", "No controller connected.", ToolTipIcon.Info);
            });
            m.Items.Add("Setup check...", null, delegate { new SetupForm().ShowDialog(); });
            m.Items.Add(new ToolStripSeparator()); m.Items.Add(exit);

            ToolStripMenuItem advanced = new ToolStripMenuItem("Advanced");
            List<ToolStripItem> extra = new List<ToolStripItem>();
            foreach (ToolStripItem it in m.Items)
                if (it == reconnect || it == cfg || it == log || it.Text == "Test rumble" || it.Text == "Setup check...") extra.Add(it);
            advanced.DropDownItems.AddRange(extra.ToArray());
            ToolStripMenuItem darkItem = new ToolStripMenuItem("Dark mode");
            darkItem.Checked = Theme.Dark;
            darkItem.Click += delegate
            {
                Theme.Set(!Theme.Dark); darkItem.Checked = Theme.Dark;
                if (form != null && !form.IsDisposed) { form.Close(); ShowBinds(); }
            };
            int at = m.Items.IndexOf(help);
            m.Items.Insert(at, darkItem); m.Items.Insert(at + 1, advanced);
            MenuLook look = new MenuLook();
            m.Renderer = look; advanced.DropDown.Renderer = look; help.DropDown.Renderer = look;

            ni.Icon = MakeIcon(); ni.Text = "PadBridge"; ni.ContextMenuStrip = m; ni.Visible = true;

            // first run: register a logon task (elevated, no UAC prompt at login)
            string marker = Path.Combine(Log.Dir, "first.run");
            if (!File.Exists(marker))
            {
                new SetupForm().ShowDialog();
                if (MessageBox.Show("Start PadBridge automatically when Windows starts?\n\nIt runs in the tray near the clock. Double-click its icon to edit binds.",
                    "Welcome to PadBridge", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    SetAutostart(true);
                try { File.WriteAllText(marker, "1"); } catch { }
            }
            autoItem.Checked = AutostartOn();

            bridge.Status += delegate(string s) { Post(delegate { statusItem.Text = s; ni.Text = s.Length > 63 ? s.Substring(0, 63) : s; }); };
            bridge.Info += delegate(string s) { Post(delegate { ni.ShowBalloonTip(4000, "PadBridge", s, ToolTipIcon.Info); }); };
            bridge.Start();

            System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer();
            watch.Interval = 1000; watch.Tick += delegate { WatchGame(); }; watch.Start();
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { CheckUpdate(m); });
            Application.ApplicationExit += delegate { bridge.Stop(); };
        }

        const string Version = "3.0";
        string lastExe = "";

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid);

        void WatchGame()
        {
            try
            {
                uint id; GetWindowThreadProcessId(GetForegroundWindow(), out id);
                if (Config.Changed) { Config.Changed = false; lastExe = ""; }
                if (id == 0 || id == Process.GetCurrentProcess().Id) return;
                string exe = Process.GetProcessById((int)id).ProcessName.ToLower();
                if (exe == lastExe) return;
                lastExe = exe;
                string game = Config.HasGame(exe) ? exe : "";
                if (game == Config.Game) return;
                Config.Game = game;
                foreach (Worker w in bridge.Pads()) w.Reload = true;
            }
            catch { }
        }

        void CheckUpdate(ContextMenuStrip menu)
        {
            try
            {
                System.Net.ServicePointManager.SecurityProtocol = (System.Net.SecurityProtocolType)3072;   // TLS 1.2
                using (System.Net.WebClient web = new System.Net.WebClient())
                {
                    web.Headers.Add("User-Agent", "PadBridge");
                    string json = web.DownloadString("https://api.github.com/repos/theabsolutemonke/PadBridge/releases/latest");
                    System.Text.RegularExpressions.Match hit = System.Text.RegularExpressions.Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v?([0-9]+\\.[0-9.]+)\"");
                    if (!hit.Success || new System.Version(hit.Groups[1].Value) <= new System.Version(Version)) return;
                    string v = hit.Groups[1].Value;
                    Post(delegate
                    {
                        menu.Items.Insert(2, new ToolStripMenuItem("Download update " + v, null, delegate { Open("https://github.com/theabsolutemonke/PadBridge/releases/latest"); }));
                        ni.ShowBalloonTip(5000, "PadBridge", "Version " + v + " is available. Right-click the tray icon to get it.", ToolTipIcon.Info);
                    });
                }
            }
            catch (Exception e) { Log.W("update check: " + e.Message); }
        }

        BindForm form;
        void ShowBinds()
        {
            if (form == null || form.IsDisposed) form = new BindForm(bridge);
            form.Show(); form.Activate();
        }

        void Post(Action a) { try { if (marshal.IsHandleCreated) marshal.BeginInvoke(a); } catch { } }

        void Quit() { ni.Visible = false; bridge.Stop(); ni.Dispose(); Application.Exit(); }

        public static Icon MakeIcon()
        {
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch { return SystemIcons.Application; }
        }

        static void Open(string url) { try { Process.Start(url); } catch { } }

        // ---- autostart via an elevated Task Scheduler logon task (no 72h kill, no UAC prompt)
        static int Schtasks(string args)
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo("schtasks.exe", args);
                si.UseShellExecute = false; si.CreateNoWindow = true;
                si.RedirectStandardOutput = true; si.RedirectStandardError = true;
                using (Process p = Process.Start(si)) { p.StandardOutput.ReadToEnd(); p.WaitForExit(10000); return p.ExitCode; }
            }
            catch { return -1; }
        }

        static bool AutostartOn() { return Schtasks("/Query /TN " + TaskName) == 0; }

        static void SetAutostart(bool on)
        {
            if (!on) { Schtasks("/Delete /TN " + TaskName + " /F"); return; }
            string user = Environment.UserDomainName + "\\" + Environment.UserName;
            string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + Esc(user) + "</UserId></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + Esc(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
"  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
"<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><StartWhenAvailable>true</StartWhenAvailable></Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + Esc(Application.ExecutablePath) + "</Command></Exec></Actions>\r\n" +
"</Task>\r\n";
            string tmp = Path.Combine(Path.GetTempPath(), "padbridge_task.xml");
            try
            {
                File.WriteAllText(tmp, xml, Encoding.Unicode);
                int rc = Schtasks("/Create /TN " + TaskName + " /XML \"" + tmp + "\" /F");
                Log.W("autostart task create -> " + rc);
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        static string Esc(string s) { return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;"); }
    }

    // ------------------------------------------------------------------ bind editor
    // controller picture: every Xbox control with the input bound to it, lit while pressed
    class PadView : Control
    {
        public Profile Prof;
        public int[] Held = new int[0];
        public string Waiting;
        public PointF LStick, RStick;               // -1..1, up is positive
        public Action<string> Picked;
        public static readonly Color Back = Color.FromArgb(26, 33, 41);

        // name, control x, y, label x, y   (drawn on a 720 x 460 canvas)
        static readonly object[][] Spots = {
            new object[]{"LT",255,86,8,40},    new object[]{"LB",255,108,8,92},   new object[]{"LS",255,175,8,150},
            new object[]{"Up",300,228,8,208},  new object[]{"Left",278,250,8,260}, new object[]{"Down",300,272,8,312},
            new object[]{"Right",322,250,8,364},
            new object[]{"RT",465,86,592,40},  new object[]{"RB",465,108,592,92}, new object[]{"Y",465,148,592,144},
            new object[]{"B",492,175,592,196}, new object[]{"A",465,202,592,248}, new object[]{"RS",420,250,592,330},
            new object[]{"Back",330,175,145,8}, new object[]{"Guide",360,145,256,8}, new object[]{"Start",390,175,367,8},
            new object[]{"X",438,175,486,8} };

        public PadView() { DoubleBuffered = true; ResizeRedraw = true; Cursor = Cursors.Hand; }

        float Zoom { get { return Math.Min(Width / 720f, Height / 460f); } }

        static RectangleF LabelBox(object[] s) { return new RectangleF((int)s[3], (int)s[4], (int)s[4] < 20 ? 105 : 120, 40); }

        static System.Drawing.Drawing2D.GraphicsPath Round(float x, float y, float w, float h, float r)
        {
            System.Drawing.Drawing2D.GraphicsPath p = new System.Drawing.Drawing2D.GraphicsPath();
            p.AddArc(x, y, r * 2, r * 2, 180, 90); p.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
            p.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90); p.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
            p.CloseFigure();
            return p;
        }

        static void DrawBody(Graphics g, Pen edge, Brush fill)
        {
            using (System.Drawing.Drawing2D.GraphicsPath p = new System.Drawing.Drawing2D.GraphicsPath())
            {
                p.AddBezier(250, 120, 300, 112, 420, 112, 470, 120);
                p.AddBezier(470, 120, 530, 122, 545, 165, 556, 215);
                p.AddBezier(556, 215, 575, 300, 585, 370, 538, 378);
                p.AddBezier(538, 378, 500, 384, 480, 315, 438, 306);
                p.AddBezier(438, 306, 390, 298, 330, 298, 282, 306);
                p.AddBezier(282, 306, 240, 315, 220, 384, 182, 378);
                p.AddBezier(182, 378, 135, 370, 145, 300, 164, 215);
                p.AddBezier(164, 215, 175, 165, 190, 122, 250, 120);
                p.CloseFigure();
                g.FillPath(fill, p); g.DrawPath(edge, p);
            }
        }

        bool Down(string n) { return Prof != null && Prof.Btn[n] != 0 && Array.IndexOf(Held, Prof.Btn[n]) >= 0; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.ScaleTransform(Zoom, Zoom);

            using (Font f = new Font("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel))
            using (Font bold = new Font("Segoe UI", 12, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Pen line = new Pen(Color.FromArgb(110, 120, 140, 170)))
            using (Pen edge = new Pen(Color.FromArgb(128, 145, 172), 2))
            using (Brush body = new SolidBrush(Color.FromArgb(38, 46, 60)))
            using (Brush part = new SolidBrush(Color.FromArgb(58, 69, 88)))
            using (Brush idle = new SolidBrush(Color.FromArgb(40, 48, 62)))
            using (Brush lit = new SolidBrush(Color.FromArgb(46, 160, 80)))
            using (Brush wait = new SolidBrush(Color.FromArgb(214, 126, 20)))
            using (StringFormat mid = new StringFormat())
            {
                mid.Alignment = mid.LineAlignment = StringAlignment.Center;

                // triggers and bumpers sit behind the body
                foreach (string n in new string[] { "LT", "RT", "LB", "RB" })
                {
                    bool left = n[0] == 'L', trig = n[1] == 'T';
                    RectangleF r = trig ? new RectangleF(left ? 228 : 438, 76, 54, 22) : new RectangleF(left ? 210 : 420, 100, 90, 22);
                    using (System.Drawing.Drawing2D.GraphicsPath p = Round(r.X, r.Y, r.Width, r.Height, 8))
                    {
                        g.FillPath(n == Waiting ? wait : Down(n) ? lit : part, p); g.DrawPath(edge, p);
                    }
                }
                DrawBody(g, edge, body);

                // one cross-shaped d-pad
                using (System.Drawing.Drawing2D.GraphicsPath p = Round(289, 217, 22, 66, 5)) g.FillPath(part, p);
                using (System.Drawing.Drawing2D.GraphicsPath p = Round(267, 239, 66, 22, 5)) g.FillPath(part, p);

                foreach (object[] s in Spots)
                {
                    string n = (string)s[0];
                    float cx = (int)s[1], cy = (int)s[2];
                    Brush mark = n == Waiting ? wait : Down(n) ? lit : null;
                    if (n == "LS" || n == "RS")
                    {
                        PointF p = n == "LS" ? LStick : RStick;
                        float tx = cx + p.X * 11, ty = cy - p.Y * 11;
                        g.FillEllipse(idle, cx - 31, cy - 31, 62, 62); g.DrawEllipse(edge, cx - 31, cy - 31, 62, 62);
                        g.FillEllipse(mark ?? part, tx - 21, ty - 21, 42, 42); g.DrawEllipse(edge, tx - 21, ty - 21, 42, 42);
                    }
                    else if (n == "Up" || n == "Down" || n == "Left" || n == "Right")
                    {
                        if (mark != null) g.FillRectangle(mark, cx - 10, cy - 10, 20, 20);
                    }
                    else if (n != "LT" && n != "RT" && n != "LB" && n != "RB")
                    {
                        float r = n == "Back" || n == "Start" ? 9 : n == "Guide" ? 15 : 13;
                        g.FillEllipse(mark ?? part, cx - r, cy - r, r * 2, r * 2);
                        g.DrawEllipse(edge, cx - r, cy - r, r * 2, r * 2);
                        if (n == "Back" || n == "Start")        // minus and plus
                        {
                            g.FillRectangle(Brushes.White, cx - 5, cy - 1, 10, 2);
                            if (n == "Start") g.FillRectangle(Brushes.White, cx - 1, cy - 5, 2, 10);
                        }
                        else if (n == "Guide")                  // home
                        {
                            g.FillPolygon(Brushes.White, new PointF[] { new PointF(cx - 9, cy - 1), new PointF(cx, cy - 9), new PointF(cx + 9, cy - 1) });
                            g.FillRectangle(Brushes.White, cx - 6, cy - 2, 12, 9);
                            g.FillRectangle(mark ?? part, cx - 2, cy + 2, 4, 5);
                        }
                        else g.DrawString(n, bold, Brushes.White, new RectangleF(cx - 16, cy - 16, 32, 32), mid);
                    }
                }

                foreach (object[] s in Spots)
                {
                    string n = (string)s[0];
                    float cx = (int)s[1], cy = (int)s[2];
                    RectangleF box = LabelBox(s);
                    PointF from = box.Y < 20 ? new PointF(box.X + box.Width / 2, box.Bottom)
                        : new PointF(box.X < cx ? box.Right : box.X, box.Y + box.Height / 2);
                    // stop the leader short of the control so it never covers a letter
                    float dx = cx - from.X, dy = cy - from.Y, len = (float)Math.Sqrt(dx * dx + dy * dy);
                    float gap = n == "LS" || n == "RS" ? 31 : n == "LT" || n == "RT" ? 28 : n == "LB" || n == "RB" ? 45 : 13;
                    // bent leaders where a straight one would cross another control
                    if (n == "Down" || n == "Right") g.DrawLines(line, new PointF[] { from, new PointF(cx, from.Y), new PointF(cx, cy + 12) });
                    else if (n == "X") g.DrawLines(line, new PointF[] { from, new PointF(cx, 130), new PointF(cx, cy - 13) });
                    else if (len > gap) g.DrawLine(line, from.X, from.Y, cx - dx * gap / len, cy - dy * gap / len);

                    Brush mark = n == Waiting ? wait : Down(n) ? lit : null;
                    using (System.Drawing.Drawing2D.GraphicsPath p = Round(box.X, box.Y, box.Width, box.Height, 6))
                    {
                        g.FillPath(mark ?? idle, p); g.DrawPath(line, p);
                    }
                    string title = n == "Back" ? "- (Back)" : n == "Start" ? "+ (Start)" : n == "Guide" ? "Home" : n == "LS" ? "Left stick click" : n == "RS" ? "Right stick click" :
                        n == "Up" || n == "Down" || n == "Left" || n == "Right" ? "D-pad " + n : n;
                    string bound = n == Waiting ? "Press..." : Prof == null ? "" : Src.Label(Prof.Btn[n]) + (Prof.Turbo.Contains(n) ? " turbo" : "");
                    g.DrawString(title, bold, Brushes.White, new RectangleF(box.X, box.Y + 2, box.Width, 18), mid);
                    g.DrawString(bound, f, Brushes.Gainsboro, new RectangleF(box.X, box.Y + 20, box.Width, 18), mid);
                }
                g.DrawString("Click a label to rebind. Green = pressed.", f, Brushes.Gainsboro, new RectangleF(0, 432, 720, 20), mid);
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            PointF p = new PointF(e.X / Zoom, e.Y / Zoom);
            foreach (object[] s in Spots)
                if (LabelBox(s).Contains(p) && Picked != null) { Picked((string)s[0]); return; }
        }
    }

    class SetupForm : Form
    {
        public SetupForm()
        {
            Text = "PadBridge - Setup check"; Font = new Font("Segoe UI", 9); ClientSize = new Size(420, 150);
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            Fill();
        }

        void Fill()
        {
            Controls.Clear();
            Row(14, "ViGEmBus (required)", VirtualX360.BusPresent(), "https://github.com/nefarius/ViGEmBus/releases");
            bool hide = false;
            foreach (string root in new string[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
                if (!string.IsNullOrEmpty(root) && Directory.Exists(Path.Combine(root, @"Nefarius Software Solutions\HidHide"))) hide = true;
            Row(54, "HidHide (recommended)", hide, "https://github.com/nefarius/HidHide/releases");
            Button again = new Button(); again.Text = "Check again"; again.SetBounds(206, 106, 100, 28); again.Click += delegate { Fill(); };
            Button ok = new Button(); ok.Text = "Continue"; ok.SetBounds(312, 106, 94, 28); ok.Click += delegate { Close(); };
            Controls.Add(again); Controls.Add(ok);
            Theme.Apply(this);
        }

        void Row(int y, string name, bool found, string url)
        {
            Label l = new Label(); l.Text = name + ":  " + (found ? "installed" : "not found"); l.SetBounds(14, y + 5, 280, 20);
            l.ForeColor = found ? Color.Green : Color.Firebrick; Controls.Add(l);
            if (found) return;
            Button b = new Button(); b.Text = "Download"; b.SetBounds(312, y, 94, 28);
            b.Click += delegate { try { Process.Start(url); } catch { } }; Controls.Add(b);
        }
    }

    class BindForm : Form
    {
        static readonly string[] Names = { "A", "B", "X", "Y", "LB", "RB", "LT", "RT",
            "Back", "Start", "LS", "RS", "Guide", "Up", "Down", "Left", "Right" };

        readonly Bridge bridge;
        readonly ComboBox pads = new ComboBox();
        readonly Dictionary<string, Button> buttons = new Dictionary<string, Button>();
        readonly CheckBox swapS = new CheckBox(), swapT = new CheckBox(), invL = new CheckBox(), invR = new CheckBox();
        readonly NumericUpDown dead = new NumericUpDown(), full = new NumericUpDown();
        readonly Button calib = new Button();
        readonly Label live = new Label();
        readonly PadView view = new PadView();
        readonly ComboBox games = new ComboBox();
        readonly Dictionary<string, ComboBox> acts = new Dictionary<string, ComboBox>();
        string Exe { get { return games.SelectedIndex > 0 ? (string)games.SelectedItem : ""; } }
        Dictionary<int, double[]> calNow;          // non-null while calibrating
        readonly Label hint = new Label();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        List<Worker> list = new List<Worker>();
        Profile prof;
        ushort vid, pid;
        string waiting;                 // output currently being rebound
        List<int> baseline;

        public BindForm(Bridge b)
        {
            bridge = b;
            Text = "PadBridge - Edit binds";
            Icon = TrayApp.MakeIcon();
            Font = new Font("Segoe UI", 9);
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1172, 645);
            games.DropDownStyle = ComboBoxStyle.DropDownList; games.SetBounds(530, 12, 260, 24);
            Label gl = new Label(); gl.Text = "Settings for:"; gl.SetBounds(444, 15, 84, 20); Controls.Add(gl); Controls.Add(games);
            games.Items.Add("All games");
            foreach (string g in Config.Games()) if (!games.Items.Contains(g)) games.Items.Add(g);
            games.SelectedIndex = 0;
            Button browse = new Button(); browse.Text = "Browse..."; browse.SetBounds(798, 11, 90, 26);
            browse.Click += delegate { BrowseGame(); };
            Controls.Add(browse);
            Button remove = new Button(); remove.Text = "Delete profile"; remove.SetBounds(896, 11, 110, 26); remove.Enabled = false;
            games.SelectedIndexChanged += delegate { remove.Enabled = games.SelectedIndex > 0; };
            remove.Click += delegate { DeleteGame(); };
            Controls.Add(remove);
            games.SelectedIndexChanged += delegate { LoadPad(); };
            foreach (string id in new string[] { "P1", "P2" })
            {
                string n = id; int y = n == "P1" ? 532 : 566;
                Label l = new Label(); l.Text = n == "P1" ? "Back button L" : "Back button R"; l.SetBounds(12, y + 5, 90, 20); Controls.Add(l);
                Button pb = new Button(); pb.SetBounds(106, y, 116, 27); pb.Click += delegate { StartBind(n); }; buttons[n] = pb; Controls.Add(pb);
                Label t = new Label(); t.Text = "presses"; t.SetBounds(232, y + 5, 55, 20); Controls.Add(t);
                ComboBox c = new ComboBox(); c.DropDownStyle = ComboBoxStyle.DropDownList; c.SetBounds(290, y + 2, 138, 24);
                c.Items.AddRange(Names); acts[n] = c; Controls.Add(c);
                c.SelectionChangeCommitted += delegate { if (prof != null) prof.Act[n] = (string)c.SelectedItem; };
            }
            Label tl = new Label(); tl.Text = "Right-click a bind to toggle turbo (rapid press)."; tl.SetBounds(444, 520, 400, 20); Controls.Add(tl);

            view.SetBounds(444, 48, 720, 460); view.BackColor = PadView.Back;
            view.Picked = delegate(string n) { StartBind(n); };
            Controls.Add(view);
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen; KeyPreview = true;

            pads.DropDownStyle = ComboBoxStyle.DropDownList;
            pads.SetBounds(12, 12, 416, 24);
            pads.SelectedIndexChanged += delegate { LoadPad(); };
            Controls.Add(pads);

            for (int i = 0; i < Names.Length; i++)
            {
                string name = Names[i];
                int x = i < 9 ? 12 : 228, y = 48 + (i < 9 ? i : i - 9) * 30;
                Label l = new Label(); l.Text = i >= 13 ? "D-pad " + name : name;
                l.SetBounds(x, y + 5, 80, 20); Controls.Add(l);
                Button btn = new Button(); btn.SetBounds(x + 84, y, 116, 27);
                btn.AccessibleName = "Bind for " + name; btn.Click += delegate { StartBind(name); };
                buttons[name] = btn; Controls.Add(btn);
            }

            foreach (string id in Names)
            {
                string n = id;
                buttons[n].MouseUp += delegate(object o, MouseEventArgs e)
                {
                    if (e.Button != MouseButtons.Right || prof == null) return;
                    ReadOptions(); if (!prof.Turbo.Remove(n)) prof.Turbo.Add(n);
                    Show_(); hint.Text = "Press Save to apply.";
                };
            }
            Check(swapS, "Swap left and right sticks", 12, 326);
            Check(swapT, "Swap analog triggers", 228, 326);
            Check(invL, "Flip left stick up/down", 12, 352);
            Check(invR, "Flip right stick up/down", 228, 352);
            Label dl = new Label(); dl.Text = "Stick deadzone %"; dl.SetBounds(12, 385, 110, 20); Controls.Add(dl);
            dead.SetBounds(126, 382, 60, 24); dead.Maximum = 50; Controls.Add(dead);

            Button sl = new Button(); sl.Text = "Set left stick"; sl.SetBounds(228, 380, 98, 28);
            sl.Click += delegate { StartStick(false); };
            Button sr = new Button(); sr.Text = "Set right stick"; sr.SetBounds(330, 380, 98, 28);
            sr.Click += delegate { StartStick(true); };
            Controls.Add(sl); Controls.Add(sr);

            Label fl = new Label(); fl.Text = "Full tilt at %"; fl.SetBounds(12, 418, 110, 20); Controls.Add(fl);
            full.Minimum = 60; full.Maximum = 100; full.Value = 90; full.SetBounds(126, 415, 60, 24); Controls.Add(full);
            calib.Text = "Calibrate sticks"; calib.SetBounds(228, 413, 200, 28);
            calib.Click += delegate { Calibrate(); };
            Controls.Add(calib);
            live.SetBounds(12, 450, 416, 20); Controls.Add(live);
            hint.SetBounds(12, 473, 416, 52); Controls.Add(hint);

            Button save = new Button(); save.Text = "&Save"; save.SetBounds(248, 605, 85, 28);
            save.Click += delegate { SaveProfile(); };
            Button def = new Button(); def.Text = "&Defaults"; def.SetBounds(12, 605, 85, 28);
            def.Click += delegate { if (prof != null) { prof = new Profile(); waiting = null; Show_(); hint.Text = "Defaults loaded. Press Save to keep them."; } };
            Button close = new Button(); close.Text = "&Close"; close.SetBounds(343, 605, 85, 28);
            close.Click += delegate { Close(); };
            Controls.Add(save); Controls.Add(def); Controls.Add(close);

            KeyDown += delegate(object o, KeyEventArgs e)
            {
                if ((stickStep != 0 || calNow != null) && e.KeyCode == Keys.Escape) { stickStep = 0; EndCalibrate(); hint.Text = "Cancelled."; e.Handled = e.SuppressKeyPress = true; return; }
                if (waiting == null) return;
                if (e.KeyCode == Keys.Escape) { waiting = null; Show_(); }
                else if (e.KeyCode == Keys.Delete) Assign(0);
                e.Handled = e.SuppressKeyPress = true;
            };
            timer.Interval = 30; timer.Tick += delegate { Tick(); }; timer.Start();
            FormClosed += delegate { timer.Dispose(); Worker.Editing = false; };
            Arrange(save, def, close);
            Worker.Editing = true;
            RefreshPads();
            Theme.Apply(this);
            ShowTab(0);
        }

        readonly Panel[] pages = { new Panel(), new Panel() };
        readonly Button[] tabs = { new Button(), new Button() };

        // sort the left column into two tabs and tighten the window
        void Arrange(Button save, Button def, Button close)
        {
            List<Control> all = new List<Control>();
            foreach (Control c in Controls) all.Add(c);
            foreach (Control c in all)
            {
                if (c.Text.StartsWith("Right-click")) { c.Location = new Point(0, 352); pages[0].Controls.Add(c); }
                else if (c == hint) c.Location = new Point(12, 468);
                else if (c == save || c == def || c == close) c.Top = 524;
                else if (c.Left >= 440 || c.Top < 40) continue;
                else if (c.Top >= 525) { c.Location = new Point(c.Left - 12, c.Top - 246); pages[0].Controls.Add(c); }
                else if (c.Top < 320) { c.Location = new Point(c.Left - 12, c.Top - 48); pages[0].Controls.Add(c); }
                else { c.Location = new Point(c.Left - 12, c.Top - 326); pages[1].Controls.Add(c); }
            }
            for (int i = 0; i < 2; i++)
            {
                int n = i;
                pages[i].SetBounds(12, 86, 420, 376); Controls.Add(pages[i]);
                tabs[i].Text = i == 0 ? "Buttons" : "Sticks"; tabs[i].SetBounds(12 + i * 210, 46, 206, 32);
                tabs[i].Click += delegate { ShowTab(n); }; Controls.Add(tabs[i]);
            }
            ClientSize = new Size(1176, 564);
        }

        void ShowTab(int n)
        {
            for (int i = 0; i < 2; i++)
            {
                pages[i].Visible = i == n;
                tabs[i].BackColor = i == n ? Theme.Accent : Theme.Surface;
                tabs[i].ForeColor = i == n ? Color.White : Theme.Ink;
            }
        }

        void DeleteGame()
        {
            string exe = Exe;
            if (exe.Length == 0) return;
            if (MessageBox.Show(this, "Delete the profile for " + exe + "?", "PadBridge", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try
            {
                Config.Delete(exe);
                games.Items.Remove(exe);
                games.SelectedIndex = 0;
                foreach (Worker w in bridge.Pads()) w.Reload = true;
                hint.Text = "Deleted the profile for " + exe + ".";
            }
            catch (Exception e) { hint.Text = "Could not delete: " + e.Message; }
        }

        void BrowseGame()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Choose the game's .exe";
                d.Filter = "Programs (*.exe)|*.exe";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string exe = Path.GetFileNameWithoutExtension(d.FileName).ToLower();
                if (exe.IndexOf(';') >= 0) { hint.Text = "PadBridge can't use a file name with ; in it."; return; }
                if (!games.Items.Contains(exe)) games.Items.Add(exe);
                games.SelectedItem = exe;
                if (prof != null) hint.Text = "Settings for " + exe + ". Change what you like, then press Save.";
            }
        }

        void Check(CheckBox c, string text, int x, int y)
        {
            c.Text = text; c.SetBounds(x, y, 200, 22); Controls.Add(c);
        }

        void RefreshPads()
        {
            list = bridge.Pads();
            pads.Items.Clear();
            foreach (Worker w in list) pads.Items.Add("Controller " + w.Name);
            if (list.Count > 0) pads.SelectedIndex = 0;
            else { prof = null; waiting = null; hint.Text = "No controller connected. Plug one in."; Show_(); }
        }

        void LoadPad()
        {
            if (pads.SelectedIndex < 0) return;
            Worker w = list[pads.SelectedIndex];
            vid = w.vid; pid = w.pid; waiting = null; stickStep = 0; EndCalibrate();
            prof = Config.For(vid, pid, Exe);
            hint.Text = "Click a bind, then press the input on your controller. Games get no input while this window is open.";
            Show_();
        }

        void Show_()
        {
            foreach (string n in buttons.Keys)
            {
                buttons[n].Enabled = prof != null;
                buttons[n].Text = waiting == n ? "Press..." : prof == null ? "" : Src.Label(prof.Btn[n]) + (prof.Turbo.Contains(n) ? " (turbo)" : "");
            }
            if (prof != null) foreach (string n in acts.Keys) acts[n].SelectedItem = prof.Act[n];
            view.Prof = prof; view.Waiting = waiting; view.Invalidate();
            if (prof == null) return;
            swapS.Checked = prof.SwapSticks; swapT.Checked = prof.SwapTriggers;
            invL.Checked = !prof.Invert.Contains("LY"); invR.Checked = !prof.Invert.Contains("RY");
            full.Value = (decimal)Math.Max(60, Math.Min(100, Math.Round(prof.FullTilt * 100)));
            dead.Value = (decimal)Math.Max(0, Math.Min(50, Math.Round(prof.Deadzone * 100)));
        }

        // checkbox/number values back into the profile, so redraws don't lose them
        void ReadOptions()
        {
            prof.SwapSticks = swapS.Checked; prof.SwapTriggers = swapT.Checked;
            if (invL.Checked) prof.Invert.Remove("LY"); else prof.Invert.Add("LY");
            if (invR.Checked) prof.Invert.Remove("RY"); else prof.Invert.Add("RY");
            prof.Deadzone = (double)dead.Value / 100.0;
            prof.FullTilt = (double)full.Value / 100.0;
        }

        Worker Current()
        {
            return pads.SelectedIndex >= 0 ? list[pads.SelectedIndex] : null;
        }

        void StartBind(string name)
        {
            Worker w = Current();
            if (prof == null || w == null) return;
            ReadOptions();
            stickStep = 0; EndCalibrate();
            waiting = name; baseline = new List<int>(w.Held);
            hint.Text = "Press a button or d-pad direction for " + name + ". Esc = cancel, Delete = unbind.";
            Show_();
        }

        void Assign(int src)
        {
            ReadOptions();
            int old = prof.Btn[waiting];
            // if another output already uses this input, the two trade places
            if (src != 0) foreach (string n in new List<string>(prof.Btn.Keys)) if (n != waiting && prof.Btn[n] == src) prof.Btn[n] = old;
            prof.Btn[waiting] = src; waiting = null;
            hint.Text = "Press Save to apply.";
            Show_();
        }

        int stickStep, xAxis;           // 0 = idle, 1 = waiting for right, 2 = waiting for up
        bool rightStick, xInv;
        Dictionary<int, double> rest;

        void StartStick(bool right)
        {
            Worker w = Current();
            if (prof == null || w == null) return;
            ReadOptions(); EndCalibrate(); waiting = null; Show_();
            rightStick = right; stickStep = 1; rest = w.AxisPos;
        }

        void TickStick(Worker w)
        {
            Dictionary<int, double> now = w.AxisPos;
            string live = "";
            int best = -1; double move = 0;
            foreach (KeyValuePair<int, double> kv in now)
            {
                live += Config.AxisName(kv.Key) + " " + (int)(kv.Value * 100) + "   ";
                double from; if (!rest.TryGetValue(kv.Key, out from)) from = 0.5;
                if (stickStep == 2 && kv.Key == xAxis) continue;
                if (Math.Abs(kv.Value - from) > Math.Abs(move)) { best = kv.Key; move = kv.Value - from; }
            }
            hint.Text = "Push the " + (rightStick ? "right" : "left") + " stick fully " + (stickStep == 1 ? "RIGHT" : "UP") +
                " (Esc cancels)\n" + live;
            if (Math.Abs(move) < 0.3) return;
            if (stickStep == 1) { xAxis = best; xInv = move < 0; stickStep = 2; return; }

            // pin down both sticks so auto-detection can't override the one not being set
            if (!prof.StickRSet)
            {
                bool z = now.ContainsKey(0x32) && now.ContainsKey(0x35);
                prof.RX = z ? 0x32 : 0x33; prof.RY = z ? 0x35 : 0x34; prof.StickRSet = true;
            }
            if (rightStick) { prof.RX = xAxis; prof.RY = best; } else { prof.LX = xAxis; prof.LY = best; }
            string side = rightStick ? "R" : "L";
            if (xInv) prof.Invert.Add(side + "X"); else prof.Invert.Remove(side + "X");
            if (move < 0) prof.Invert.Add(side + "Y"); else prof.Invert.Remove(side + "Y");
            prof.SwapSticks = false; stickStep = 0;
            Show_();
            hint.Text = "Stick set. Press Save to apply.";
        }

        // which axes the sticks use (same auto-detection as the worker)
        int[] StickAxes(IDictionary<int, double> pos)
        {
            int rx = prof.RX, ry = prof.RY;
            if (!prof.StickRSet)
            {
                bool z = pos.ContainsKey(0x32) && pos.ContainsKey(0x35);
                rx = z ? 0x32 : 0x33; ry = z ? 0x35 : 0x34;
            }
            return new int[] { prof.LX, prof.LY, rx, ry };
        }

        void EndCalibrate() { calNow = null; calib.Text = "Calibrate sticks"; }

        void Calibrate()
        {
            Worker w = Current();
            if (prof == null || w == null) return;
            ReadOptions(); waiting = null; stickStep = 0; Show_();
            IDictionary<int, double> pos = w.AxisPos;
            if (calNow == null)
            {
                calNow = new Dictionary<int, double[]>();
                double n;
                foreach (int a in StickAxes(pos)) if (pos.TryGetValue(a, out n)) calNow[a] = new double[] { n, n, n };
                if (calNow.Count == 0) { calNow = null; hint.Text = "No stick input yet. Move a stick, let go, then try again."; return; }
                calib.Text = "Done calibrating";
                hint.Text = "Roll BOTH sticks around their outer edge 3 times, let go, then click Done.";
                return;
            }
            int good = 0;
            foreach (KeyValuePair<int, double[]> c in calNow)
                if (c.Value[1] - c.Value[0] > 0.2 && c.Value[2] - c.Value[1] > 0.2) { prof.Cal[c.Key] = c.Value; good++; }
            int total = calNow.Count;
            EndCalibrate();
            hint.Text = good == total ? "Calibrated. Push the sticks to check, then press Save."
                : "Only " + good + " of " + total + " directions got enough movement. Try Calibrate again.";
        }

        void TickSticks(Worker w)
        {
            IDictionary<int, double> pos = w.AxisPos;
            if (calNow != null)
                foreach (KeyValuePair<int, double[]> c in calNow)
                {
                    double n;
                    if (!pos.TryGetValue(c.Key, out n)) continue;
                    c.Value[0] = Math.Min(c.Value[0], n); c.Value[2] = Math.Max(c.Value[2], n);
                }
            prof.Deadzone = (double)dead.Value / 100.0; prof.FullTilt = (double)full.Value / 100.0;
            int[] a = StickAxes(pos);
            short lx, ly, rx, ry;
            Worker.Stick(prof, pos, a[0], a[1], false, false, out lx, out ly);
            Worker.Stick(prof, pos, a[2], a[3], false, false, out rx, out ry);
            short ax, ay, bx, by;
            Worker.Stick(prof, pos, a[0], a[1], prof.Invert.Contains("LX"), !invL.Checked, out ax, out ay);
            Worker.Stick(prof, pos, a[2], a[3], prof.Invert.Contains("RX"), !invR.Checked, out bx, out by);
            PointF pl = new PointF(ax / 32767f, ay / 32767f), pr = new PointF(bx / 32767f, by / 32767f);
            view.LStick = swapS.Checked ? pr : pl; view.RStick = swapS.Checked ? pl : pr;
            view.Held = w.Held; view.Invalidate();
            live.Text = "Stick strength:   left " + Percent(lx, ly) + "%     right " + Percent(rx, ry) + "%";
        }

        static int Percent(short x, short y)
        {
            return (int)Math.Min(100.0, Math.Round(Math.Sqrt((double)x * x + (double)y * y) / 327.67));
        }

        void Tick()
        {
            List<Worker> now = bridge.Pads();
            bool changed = now.Count != list.Count;
            for (int i = 0; !changed && i < now.Count; i++) changed = !list.Contains(now[i]);
            if (changed) { RefreshPads(); return; }

            Worker w = Current();
            if (w == null) return;
            if (prof != null) TickSticks(w);
            if (stickStep != 0) { TickStick(w); return; }
            if (waiting == null) return;
            int[] held = w.Held;
            foreach (int v in held) if (!baseline.Contains(v)) { Assign(v); return; }
            baseline.RemoveAll(delegate(int v) { return Array.IndexOf(held, v) < 0; });
        }

        void SaveProfile()
        {
            if (prof == null) return;
            ReadOptions();
            try
            {
                Config.Save(vid.ToString("x4") + ":" + pid.ToString("x4") + (Exe.Length > 0 ? "@" + Exe : ""), prof);
                foreach (Worker w in bridge.Pads()) w.Reload = true;
                hint.Text = "Saved. Close this window to play.";
            }
            catch (Exception e) { hint.Text = "Could not save: " + e.Message; }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (Mutex m = new Mutex(true, "PadBridge_SingleInstance", out created))
            {
                if (!created) return;
                Log.Init();
                Log.W("PadBridge starting");
                Theme.Load();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp());
            }
        }
    }
}
