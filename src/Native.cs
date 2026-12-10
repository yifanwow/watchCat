// 系统接口和基础部件：内存 / CPU / 进程读写 / 磁盘计数器 / 服务进程号 / 环形缓存 / 双缓冲控件 / 菜单配色
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace WatchDog
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct MEMSTAT
        {
            public uint dwLength; public uint dwMemoryLoad;
            public ulong ullTotalPhys; public ulong ullAvailPhys;
            public ulong ullTotalPageFile; public ulong ullAvailPageFile;
            public ulong ullTotalVirtual; public ulong ullAvailVirtual; public ulong ullAvailExtendedVirtual;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct IO_COUNTERS { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)]
        struct SERVICE_STATUS_PROCESS { public uint Type, State, Accepted, Exit, SvcExit, Check, Wait, ProcessId, Flags; }

        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMSTAT m);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr h, out IO_COUNTERS c);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr h, uint flags);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr h, string app, string id);
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[] ids, uint n, uint flags);
        // 按指定大小取 exe 的第一个图标（高 DPI 屏上取 48 / 64 像素的，放大后不糊）；取不到返回 null
        public static Bitmap ExeIcon(string file, int size)
        {
            IntPtr[] h = new IntPtr[1]; uint[] id = new uint[1];
            try
            {
                if (PrivateExtractIcons(file, 0, size, size, h, id, 1, 0) != 1 || h[0] == IntPtr.Zero) return null;
                using (Icon ico = Icon.FromHandle(h[0])) return ico.ToBitmap();
            }
            catch { return null; }
            finally { if (h[0] != IntPtr.Zero) DestroyIcon(h[0]); }
        }
        [DllImport("kernel32.dll")] public static extern ulong GetTickCount64();
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, int flags);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
        [DllImport("user32.dll")] public static extern bool InvalidateRect(IntPtr h, IntPtr rect, bool erase);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr OpenSCManager(string machine, string db, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr OpenService(IntPtr scm, string name, uint access);
        [DllImport("advapi32.dll")] static extern bool QueryServiceStatusEx(IntPtr svc, int level, out SERVICE_STATUS_PROCESS buf, int size, out int needed);
        [DllImport("advapi32.dll")] static extern bool CloseServiceHandle(IntPtr h);
        const uint QUERY_LIMITED = 0x1000;

        public static MEMSTAT Mem() { MEMSTAT m = new MEMSTAT(); m.dwLength = (uint)Marshal.SizeOf(m); GlobalMemoryStatusEx(ref m); return m; }

        static long pIdle, pTotal;
        public static double Cpu()
        {
            long i, k, u; GetSystemTimes(out i, out k, out u);
            long t = k + u; double r = 0;
            if (pTotal > 0 && t - pTotal > 0) r = 100.0 * (1.0 - (double)(i - pIdle) / (t - pTotal));
            pIdle = i; pTotal = t;
            return Math.Max(0, Math.Min(100, r));
        }

        // 同时拿读写字节数和 GDI / USER 对象数（只打开一次进程）。拿不到时 io = -1、gdi = user = 0
        public static void IoAndGui(int pid, out long io, out uint gdi, out uint user)
        {
            io = -1; gdi = 0; user = 0;
            IntPtr h = OpenProcess(QUERY_LIMITED, false, pid);
            if (h == IntPtr.Zero) return;
            try
            {
                IO_COUNTERS c; if (GetProcessIoCounters(h, out c)) io = (long)(c.ReadBytes + c.WriteBytes);
                gdi = GetGuiResources(h, 0); user = GetGuiResources(h, 1);
            }
            finally { CloseHandle(h); }
        }

        // 整机：内核分页池 / 非分页池（MB）、句柄总数
        [StructLayout(LayoutKind.Sequential)]
        struct PERF_INFO { public int cb; public IntPtr CommitTotal, CommitLimit, CommitPeak, PhysTotal, PhysAvail, SysCache, KTotal, KPaged, KNonpaged, PageSize; public int Handles, Procs, Threads; }
        [DllImport("psapi.dll")] static extern bool GetPerformanceInfo(out PERF_INFO p, int cb);
        public static double[] Kernel()
        {
            PERF_INFO p;
            if (!GetPerformanceInfo(out p, Marshal.SizeOf(typeof(PERF_INFO)))) return null;
            double pg = (long)p.PageSize / 1048576.0;
            return new double[] { (long)p.KPaged * pg, (long)p.KNonpaged * pg, p.Handles };
        }

        // 内核内存池按"标签"分开的用量（每个驱动分配内存时都会带一个 4 个字母的标签）。不需要管理员权限。
        // 返回 标签 -> 分页 + 非分页 字节数；同时给出每个标签的非分页部分
        [DllImport("ntdll.dll")] static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int ret);
        public static Dictionary<int, long[]> PoolTags()
        {
            int len = 256 * 1024;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                IntPtr b = Marshal.AllocHGlobal(len);
                try
                {
                    int ret, st = NtQuerySystemInformation(22, b, len, out ret);   // SystemPoolTagInformation
                    if (st == unchecked((int)0xC0000004)) { len = Math.Max(len * 2, ret + 65536); continue; }   // 缓冲区不够
                    if (st != 0) return null;
                    bool x64 = IntPtr.Size == 8;
                    int n = Marshal.ReadInt32(b), sz = x64 ? 40 : 28, off0 = x64 ? 8 : 4;
                    Dictionary<int, long[]> d = new Dictionary<int, long[]>(n);
                    for (int i = 0; i < n; i++)
                    {
                        IntPtr e = b + off0 + i * sz;
                        int tag = Marshal.ReadInt32(e);
                        long pu = x64 ? Marshal.ReadInt64(e + 16) : Marshal.ReadInt32(e + 12);
                        long nu = x64 ? Marshal.ReadInt64(e + 32) : Marshal.ReadInt32(e + 24);
                        d[tag] = new long[] { pu + nu, nu };
                    }
                    return d;
                }
                finally { Marshal.FreeHGlobal(b); }
            }
            return null;
        }
        // 指定进程的句柄按类型计数（注册表键 / 事件 / 线程……）。不需要管理员权限；全系统的句柄表约 40 字节一个，
        // 30 多万个句柄时要 13 MB，只在发现句柄问题时由后台线程偶尔调用，用完立即释放
        public static Dictionary<int, Dictionary<string, int>> HandleKinds(HashSet<int> pids)
        {
            if (IntPtr.Size != 8) return null;
            Dictionary<int, string> types = new Dictionary<int, string>();
            IntPtr tb = Marshal.AllocHGlobal(1 << 20);
            try
            {
                int ret;
                if (NtQueryObject(IntPtr.Zero, 3, tb, 1 << 20, out ret) != 0) return null;   // ObjectTypesInformation
                int n = Marshal.ReadInt32(tb); long p = tb.ToInt64() + 8;
                for (int i = 0; i < n; i++)
                {
                    ushort len = (ushort)Marshal.ReadInt16((IntPtr)p), max = (ushort)Marshal.ReadInt16((IntPtr)(p + 2));
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr((IntPtr)(p + 8)), len / 2);
                    types[Marshal.ReadByte((IntPtr)(p + 0x5A))] = name;   // TypeIndex
                    p += 0x68 + ((max + 7) & ~7);
                }
            }
            finally { Marshal.FreeHGlobal(tb); }
            int size = 16 << 20;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                IntPtr b = Marshal.AllocHGlobal(size);
                try
                {
                    int ret, st = NtQuerySystemInformation(64, b, size, out ret);   // SystemExtendedHandleInformation
                    if (st == unchecked((int)0xC0000004)) { size = ret + (4 << 20); continue; }
                    if (st != 0) return null;
                    long count = Marshal.ReadInt64(b);
                    Dictionary<int, Dictionary<string, int>> o = new Dictionary<int, Dictionary<string, int>>();
                    for (long i = 0; i < count; i++)
                    {
                        long e = b.ToInt64() + 16 + i * 40;
                        int pid = (int)Marshal.ReadInt64((IntPtr)(e + 8));
                        if (!pids.Contains(pid)) continue;
                        int ti = (ushort)Marshal.ReadInt16((IntPtr)(e + 30));
                        string tn; if (!types.TryGetValue(ti, out tn)) tn = "#" + ti;
                        Dictionary<string, int> d; if (!o.TryGetValue(pid, out d)) { d = new Dictionary<string, int>(); o[pid] = d; }
                        int c; d.TryGetValue(tn, out c); d[tn] = c + 1;
                    }
                    return o;
                }
                finally { Marshal.FreeHGlobal(b); }
            }
            return null;
        }
        [DllImport("ntdll.dll")] static extern int NtQueryObject(IntPtr h, int cls, IntPtr buf, int len, out int ret);

        public static string TagText(int tag)
        {
            byte[] bs = BitConverter.GetBytes(tag);
            StringBuilder sb = new StringBuilder(4);
            foreach (byte c in bs) sb.Append(c >= 32 && c < 127 ? (char)c : '?');
            return sb.ToString().TrimEnd(' ');
        }

        public static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(QUERY_LIMITED, false, pid);
            if (h == IntPtr.Zero) return null;
            try { StringBuilder sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; }
            finally { CloseHandle(h); }
        }

        // 进程的命令行（含启动参数）：NtQueryInformationProcess 的 ProcessCommandLineInformation（Windows 8.1 起），只要"有限查询"权限
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int ret);
        public static string CommandLine(int pid)
        {
            IntPtr h = OpenProcess(QUERY_LIMITED, false, pid);
            if (h == IntPtr.Zero) return null;
            IntPtr buf = IntPtr.Zero;
            try
            {
                int len = 8192, ret;
                buf = Marshal.AllocHGlobal(len);
                int st = NtQueryInformationProcess(h, 60, buf, len, out ret);
                if (st != 0 && ret > len && ret < (1 << 20)) { Marshal.FreeHGlobal(buf); len = ret; buf = Marshal.AllocHGlobal(len); st = NtQueryInformationProcess(h, 60, buf, len, out ret); }
                if (st != 0) return null;
                int n = Marshal.ReadInt16(buf) & 0xFFFF;   // UNICODE_STRING：长度（字节），后面是指向文字的指针
                IntPtr p = Marshal.ReadIntPtr(buf, IntPtr.Size);
                return n > 0 && p != IntPtr.Zero ? Marshal.PtrToStringUni(p, n / 2) : null;
            }
            catch { return null; }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); CloseHandle(h); }
        }

        // 进程号 -> 父进程号（Toolhelp 快照）
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PROCESSENTRY32 { public int dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public int th32ModuleID, cntThreads, th32ParentProcessID, pcPriClassBase, dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile; }
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(int flags, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32 e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32 e);
        public static Dictionary<int, int> ParentMap()
        {
            Dictionary<int, int> m = new Dictionary<int, int>();
            IntPtr snap = CreateToolhelp32Snapshot(2, 0);   // TH32CS_SNAPPROCESS
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return m;
            try
            {
                PROCESSENTRY32 e = new PROCESSENTRY32(); e.dwSize = Marshal.SizeOf(typeof(PROCESSENTRY32));
                for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e)) m[e.th32ProcessID] = e.th32ParentProcessID;
            }
            finally { CloseHandle(snap); }
            return m;
        }

        // 服务所在的进程号；服务没运行返回 0。
        // 名字以 * 结尾（如 WpnUserService_*）：按前缀找，用于"每用户服务"——它们的名字带一个每次登录都会变的后缀
        public static int ServicePid(string name)
        {
            if (name.EndsWith("*"))
            {
                string pre = name.TrimEnd('*');
                try
                {
                    using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Services"))
                        if (k != null)
                            foreach (string s in k.GetSubKeyNames())
                                if (s.Length > pre.Length && s.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) { int p = ServicePid(s); if (p > 0) return p; }
                }
                catch { }
                return 0;
            }
            IntPtr scm = OpenSCManager(null, null, 0x0001);   // SC_MANAGER_CONNECT
            if (scm == IntPtr.Zero) return 0;
            try
            {
                IntPtr svc = OpenService(scm, name, 0x0004);   // SERVICE_QUERY_STATUS
                if (svc == IntPtr.Zero) return 0;
                try
                {
                    SERVICE_STATUS_PROCESS s; int need;
                    if (!QueryServiceStatusEx(svc, 0, out s, Marshal.SizeOf(typeof(SERVICE_STATUS_PROCESS)), out need)) return 0;
                    return (int)s.ProcessId;
                }
                finally { CloseServiceHandle(svc); }
            }
            finally { CloseServiceHandle(scm); }
        }

        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);

        // 进程里跑的服务名（只在这个进程只跑一个服务时返回；svchost 这类合住的返回 null）
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ENUM_SERVICE_STATUS_PROCESS { public IntPtr ServiceName, DisplayName; public SERVICE_STATUS_PROCESS Status; }
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumServicesStatusEx(IntPtr scm, int level, uint type, uint state, IntPtr buf, int size, out int needed, out int count, ref int resume, string group);
        public static string ServiceOfPid(int pid)
        {
            IntPtr scm = OpenSCManager(null, null, 0x0004);   // SC_MANAGER_ENUMERATE_SERVICE
            if (scm == IntPtr.Zero) return null;
            IntPtr buf = IntPtr.Zero;
            try
            {
                int need, count, resume = 0;
                EnumServicesStatusEx(scm, 0, 0x30, 1, IntPtr.Zero, 0, out need, out count, ref resume, null);   // 只看正在运行的 Win32 服务
                if (need <= 0) return null;
                buf = Marshal.AllocHGlobal(need); resume = 0;
                if (!EnumServicesStatusEx(scm, 0, 0x30, 1, buf, need, out need, out count, ref resume, null)) return null;
                int size = Marshal.SizeOf(typeof(ENUM_SERVICE_STATUS_PROCESS));
                string found = null;
                for (int i = 0; i < count; i++)
                {
                    ENUM_SERVICE_STATUS_PROCESS e = (ENUM_SERVICE_STATUS_PROCESS)Marshal.PtrToStructure(buf + i * size, typeof(ENUM_SERVICE_STATUS_PROCESS));
                    if (e.Status.ProcessId != pid) continue;
                    if (found != null) return null;   // 一个进程里有好几个服务
                    found = Marshal.PtrToStringUni(e.ServiceName);
                }
                return found;
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); CloseServiceHandle(scm); }
        }

        // 正在运行的服务：服务名 -> 进程号（一次枚举）
        public static Dictionary<string, int> RunningServices()
        {
            Dictionary<string, int> o = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            IntPtr scm = OpenSCManager(null, null, 0x0004);
            if (scm == IntPtr.Zero) return o;
            IntPtr buf = IntPtr.Zero;
            try
            {
                int need, count, resume = 0;
                EnumServicesStatusEx(scm, 0, 0x30, 1, IntPtr.Zero, 0, out need, out count, ref resume, null);
                if (need <= 0) return o;
                buf = Marshal.AllocHGlobal(need); resume = 0;
                if (!EnumServicesStatusEx(scm, 0, 0x30, 1, buf, need, out need, out count, ref resume, null)) return o;
                int size = Marshal.SizeOf(typeof(ENUM_SERVICE_STATUS_PROCESS));
                for (int i = 0; i < count; i++)
                {
                    ENUM_SERVICE_STATUS_PROCESS e = (ENUM_SERVICE_STATUS_PROCESS)Marshal.PtrToStructure(buf + i * size, typeof(ENUM_SERVICE_STATUS_PROCESS));
                    if (e.Status.ProcessId > 0) o[Marshal.PtrToStringUni(e.ServiceName)] = (int)e.Status.ProcessId;
                }
            }
            finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); CloseServiceHandle(scm); }
            return o;
        }

        public static void Dwm(IntPtr h, int attr, int val) { try { DwmSetWindowAttribute(h, attr, ref val, 4); } catch { } }
    }

    // 整机磁盘读写（PDH，英文计数器名，不受系统语言影响）。只打开一次，关窗时关闭。
    static class DiskPerf
    {
        [StructLayout(LayoutKind.Explicit)] struct FMT { [FieldOffset(0)] public uint CStatus; [FieldOffset(8)] public double Value; }
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string src, IntPtr user, out IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr q, string path, IntPtr user, out IntPtr c);
        [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
        [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr c, uint fmt, IntPtr type, out FMT v);
        [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr q);
        static IntPtr q, cr, cw, ci;
        public static bool Open()
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out q) != 0) return false;
            PdhAddEnglishCounter(q, @"\PhysicalDisk(_Total)\Disk Read Bytes/sec", IntPtr.Zero, out cr);
            PdhAddEnglishCounter(q, @"\PhysicalDisk(_Total)\Disk Write Bytes/sec", IntPtr.Zero, out cw);
            PdhAddEnglishCounter(q, @"\PhysicalDisk(_Total)\% Idle Time", IntPtr.Zero, out ci);
            PdhCollectQueryData(q); return true;
        }
        static double Get(IntPtr c) { FMT v; return PdhGetFormattedCounterValue(c, 0x200, IntPtr.Zero, out v) == 0 ? v.Value : 0; }
        // [读 B/s, 写 B/s, 忙碌 %]
        public static double[] Read()
        {
            if (q == IntPtr.Zero) return new double[] { 0, 0, 0 };
            PdhCollectQueryData(q);
            return new double[] { Get(cr), Get(cw), Math.Max(0, Math.Min(100, 100 - Get(ci))) };
        }
        public static void Close() { if (q != IntPtr.Zero) { PdhCloseQuery(q); q = IntPtr.Zero; } }
    }

    // 固定大小的环形缓存：满了就覆盖最旧的点，所以内存占用有上限。时间存 UTC ticks。
    class Ring
    {
        long[] t; float[] v; int head, n, cap;
        public DateTime LastSeen;
        public Ring(int capacity) { cap = capacity; t = new long[cap]; v = new float[cap]; }
        public void Add(DateTime when, double val)
        {
            int i;
            if (n < cap) { i = (head + n) % cap; n++; } else { i = head; head = (head + 1) % cap; }
            t[i] = when.Ticks; v[i] = (float)val; LastSeen = when;
        }
        public int Count { get { return n; } }
        public long TimeAt(int k) { return t[(head + k) % cap]; }
        public float ValueAt(int k) { return v[(head + k) % cap]; }
        public float Last { get { return n > 0 ? ValueAt(n - 1) : 0; } }

        // 存盘 / 读回：关掉窗口再打开，之前的实时记录还在
        public void Save(BinaryWriter w) { w.Write(n); for (int k = 0; k < n; k++) { w.Write(TimeAt(k)); w.Write(ValueAt(k)); } }
        public void Load(BinaryReader r, long minTicks)
        {
            int c = r.ReadInt32();
            for (int k = 0; k < c; k++) { long tt = r.ReadInt64(); float vv = r.ReadSingle(); if (tt >= minTicks) Add(new DateTime(tt, DateTimeKind.Utc), vv); }
        }

        // 内存趋势（只看最近一次重启之后：值骤降 40% 以上或断档超过 gapSec 秒视为重启）
        // 返回 [每小时变化 MB, R², 累计变化, 时长(小时), 波动系数, 点数]；数据不够返回 null
        public double[] Stats(double gapSec)
        {
            if (n < 3) return null;
            int s = 0;
            for (int k = 1; k < n; k++)
                if (ValueAt(k) < 0.6 * ValueAt(k - 1) || (TimeAt(k) - TimeAt(k - 1)) / 1e7 > gapSec) s = k;
            int m = n - s;
            if (m < 3) return null;
            double t0 = TimeAt(s), sx = 0, sy = 0, sxx = 0, sxy = 0, syy = 0;
            for (int k = s; k < n; k++)
            {
                double x = (TimeAt(k) - t0) / 36e9, y = ValueAt(k);
                sx += x; sy += y; sxx += x * x; sxy += x * y; syy += y * y;
            }
            double span = (TimeAt(n - 1) - t0) / 36e9;
            double den = m * sxx - sx * sx;
            if (den <= 0) return null;
            double num = m * sxy - sx * sy, vy = m * syy - sy * sy;
            double r2 = vy > 0 ? (num * num) / (den * vy) : 0;
            double mean = sy / m;
            double cv = mean > 0 ? Math.Sqrt(Math.Max(0, syy / m - mean * mean)) / mean : 0;
            return new double[] { num / den, r2, ValueAt(n - 1) - ValueAt(s), span, cv, m };
        }
    }

    // 高 DPI（4K 屏 150% / 200% 缩放）：界面按 100% 缩放时的"逻辑像素"来写，显示时整体乘 S。
    // 字体按"点"建，系统已经按 DPI 放大；文字用 TextRenderer（GDI）在真实分辨率上画，所以放大后依然清晰。
    static class Dpi
    {
        public static float S = 1f;       // 缩放比例：1 = 100%，1.5 = 150%
        public static float FontK = 1f;   // 实际比例 ÷ 系统比例：系统按 DPI 放大字体，界面被压小（或自测模拟 --scale）时字体跟着同比例调
        // 主窗口最小（也是默认）尺寸，逻辑像素：在这个尺寸下所有信息都放得全（2K 屏 100% 的标准显示）
        public const int MinW = 1470, MinH = 1072;
        // forced：自测 --scale；screen：自测 --screen 模拟的屏幕可用区域（物理像素），空 = 真实主屏
        public static void Init(float forced, Size screen)
        {
            float real = 1f;
            try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) real = g.DpiX / 96f; } catch { }
            S = forced > 0 ? forced : real;
            // 屏幕按当前缩放放不下 1470 × 1072（1080p 屏只有约 1920 × 1032，2K 屏 150% 等）：整个界面等比缩小到刚好放得下，
            // 信息和 2K 屏上一样完整，不会因为窗口矮被挤掉几行；最多缩到 80%，再小字就看不清了，那时窗口按屏幕收窄、布局自己压缩
            Size wa = screen;
            if (wa.IsEmpty && forced <= 0) try { wa = Screen.PrimaryScreen.WorkingArea.Size; } catch { }
            if (!wa.IsEmpty)
            {
                float fit = Math.Min((float)wa.Width / MinW, (float)wa.Height / MinH);
                if (S > fit) S = Math.Max(0.8f, (float)Math.Floor(fit * 100) / 100f);
            }
            FontK = S / real;
        }
        public static int D(int v) { return (int)Math.Round(v * S); }
        public static int D(float v) { return (int)Math.Round(v * S); }
        public static int L(int v) { return (int)Math.Round(v / S); }
        public static Rectangle D(Rectangle r) { return new Rectangle(D(r.X), D(r.Y), D(r.Width), D(r.Height)); }
        public static Font F(string family, float size, FontStyle style = FontStyle.Regular) { return new Font(family, size * FontK, style); }
        public static MouseEventArgs L(MouseEventArgs e) { return S == 1f ? e : new MouseEventArgs(e.Button, e.Clicks, (int)Math.Floor(e.X / S), (int)Math.Floor(e.Y / S), e.Delta); }
    }

    // 自绘面板：Paint 里用逻辑像素画（已经乘好 S），鼠标事件的坐标也换成逻辑像素。LW / LH = 逻辑宽高
    class BufferedPanel : Panel
    {
        public BufferedPanel() { DoubleBuffered = true; ResizeRedraw = true; }
        public int LW { get { return Dpi.L(ClientSize.Width); } }
        public int LH { get { return Dpi.L(ClientSize.Height); } }
        public void InvalidateL(Rectangle r) { Invalidate(Dpi.D(r)); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Dpi.S != 1f) e.Graphics.ScaleTransform(Dpi.S, Dpi.S);
            Marquee.Painting = this;
            try { base.OnPaint(e); } finally { Marquee.Painting = null; }
        }
        protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(Dpi.L(e)); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(Dpi.L(e)); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(Dpi.L(e)); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(Dpi.L(e)); }
        protected override void OnMouseMove(MouseEventArgs e) { Marquee.Moved(this); base.OnMouseMove(Dpi.L(e)); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(Dpi.L(e)); }
    }

    // 显示不全的文字（单行、末尾省略号）：鼠标停在上面时，文字慢慢滚动把后半段露出来，滚完停一下再从头开始。
    // 不记录哪些文字被截断：鼠标停下 0.3 秒后重画鼠标附近一条，画的时候 Txt 发现"这段文字放不下、鼠标又正好在它上面"就滚动。
    // 只有一个计时器，只在鼠标停在被截断的文字上时才跑，每次只重画那一小块；鼠标移开就停
    static class Marquee
    {
        public static Control Painting;   // 正在画的控件（BufferedPanel / BufferedListView 画之前设好）
        static Control ctl, probeCtl; static Rectangle rect; static string text; static DateTime start, moved;
        static Timer timer;
        const int PauseHeadMs = 700, PauseTailMs = 1100; const float Speed = 40f;   // 逻辑像素 / 秒

        public static Point? Fake;   // 自测 --hover：假装的鼠标位置（屏幕坐标）
        static Point Mouse { get { return Fake ?? Control.MousePosition; } }
        public static void Probe(Control c) { probeCtl = c; moved = DateTime.MinValue; Run(); }
        public static void Moved(Control c)
        {
            probeCtl = c; moved = DateTime.Now;
            Run();
        }
        static void Run()
        {
            if (timer == null) { timer = new Timer(); timer.Interval = 33; timer.Tick += Tick; }
            if (!timer.Enabled) timer.Start();
        }
        static bool MouseIn(Control c, Rectangle r)
        {
            if (c == null || c.IsDisposed || !c.Visible) return false;
            Point p = c.PointToClient(Mouse);
            return c.ClientRectangle.Contains(p) && r.Contains(p);
        }
        static void Tick(object s, EventArgs e)
        {
            if (ctl != null)
            {
                if (MouseIn(ctl, rect)) ctl.Invalidate(rect);
                else { Control old = ctl; ctl = null; if (!old.IsDisposed) old.Invalidate(rect); }   // 移开了：画回省略号
            }
            if (probeCtl != null && (DateTime.Now - moved).TotalMilliseconds >= 300)
            {
                Control c = probeCtl; probeCtl = null;
                if (!c.IsDisposed && c.Visible)
                {
                    Point p = c.PointToClient(Mouse);
                    if (c.ClientRectangle.Contains(p) && !(ctl == c && rect.Contains(p))) c.Invalidate(new Rectangle(0, p.Y - Dpi.D(30), c.ClientSize.Width, Dpi.D(60)));
                }
            }
            if (ctl == null && probeCtl == null) timer.Stop();
        }
        // dev：设备像素的框；logical：同一个框的逻辑像素（Graphics 已经按 Dpi.S 缩放）。画了滚动的文字就返回 true
        public static bool TryDraw(Graphics g, string s, Font f, Color c, Rectangle dev, RectangleF logical, TextFormatFlags flags)
        {
            Control pc = Painting;
            if (pc == null || string.IsNullOrEmpty(s) || (flags & TextFormatFlags.EndEllipsis) == 0 || (flags & TextFormatFlags.SingleLine) == 0) return false;
            if (!MouseIn(pc, dev)) return false;
            TextFormatFlags plain = (flags & ~(TextFormatFlags.EndEllipsis | TextFormatFlags.HorizontalCenter | TextFormatFlags.Right)) | TextFormatFlags.Left | TextFormatFlags.PreserveGraphicsClipping;
            int tw = TextRenderer.MeasureText(g, s, f, new Size(int.MaxValue / 4, dev.Height), plain).Width;
            if (tw <= dev.Width) return false;
            if (ctl != pc || rect != dev || text != s) { ctl = pc; rect = dev; text = s; start = DateTime.Now; Run(); }
            float over = tw - dev.Width + Dpi.D(6), runMs = over / (Speed * Dpi.S) * 1000;
            double t = (DateTime.Now - start).TotalMilliseconds % (PauseHeadMs + runMs + PauseTailMs);
            int off = (int)Math.Round(t < PauseHeadMs ? 0 : t < PauseHeadMs + runMs ? (t - PauseHeadMs) / runMs * over : over);
            Region old = g.Clip;
            try { g.SetClip(logical, System.Drawing.Drawing2D.CombineMode.Intersect); TextRenderer.DrawText(g, s, f, new Rectangle(dev.X - off, dev.Y, tw + 4, dev.Height), c, plain); }
            finally { g.Clip = old; old.Dispose(); }
            return true;
        }
    }

    // 列表：跳过系统默认的"先擦背景"，背景在双缓冲里和各行一起画好，一次显示，不闪
    class BufferedListView : ListView
    {
        public BufferedListView() { DoubleBuffered = true; }
        // 自绘的格子 / 表头也用逻辑像素画（鼠标事件不换算：列表自己的点选按真实像素算）
        static Rectangle LR(Rectangle r) { float s = Dpi.S; return new Rectangle((int)Math.Round(r.X / s), (int)Math.Round(r.Y / s), (int)Math.Round(r.Right / s) - (int)Math.Round(r.X / s), (int)Math.Round(r.Bottom / s) - (int)Math.Round(r.Y / s)); }
        protected override void OnMouseMove(MouseEventArgs e) { Marquee.Moved(this); base.OnMouseMove(e); }
        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            Marquee.Painting = this;
            try { DrawSub(e); } finally { Marquee.Painting = null; }
        }
        void DrawSub(DrawListViewSubItemEventArgs e)
        {
            if (Dpi.S == 1f) { base.OnDrawSubItem(e); return; }
            System.Drawing.Drawing2D.GraphicsState st = e.Graphics.Save();
            e.Graphics.ScaleTransform(Dpi.S, Dpi.S);
            DrawListViewSubItemEventArgs l = new DrawListViewSubItemEventArgs(e.Graphics, LR(e.Bounds), e.Item, e.SubItem, e.ItemIndex, e.ColumnIndex, e.Header, e.ItemState);
            base.OnDrawSubItem(l);
            e.Graphics.Restore(st);
            e.DrawDefault = l.DrawDefault;
        }
        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            if (Dpi.S == 1f) { base.OnDrawColumnHeader(e); return; }
            System.Drawing.Drawing2D.GraphicsState st = e.Graphics.Save();
            e.Graphics.ScaleTransform(Dpi.S, Dpi.S);
            DrawListViewColumnHeaderEventArgs l = new DrawListViewColumnHeaderEventArgs(e.Graphics, LR(e.Bounds), e.ColumnIndex, e.Header, e.State, e.ForeColor, e.BackColor, e.Font);
            base.OnDrawColumnHeader(l);
            e.Graphics.Restore(st);
            e.DrawDefault = l.DrawDefault;
        }
        public event EventHandler Scrolled;      // 用户拖了滚动条
        public event Action<int, bool> Wheeled;  // 滚轮：方向（> 0 往上）、列表是否真的滚动了（没动 = 已经到顶 / 到底）
        int TopIndex() { try { ListViewItem t = TopItem; return t == null ? -1 : t.Index; } catch { return -1; } }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x14) { m.Result = (IntPtr)1; return; }   // WM_ERASEBKGND
            if (m.Msg == 0x20A && Wheeled != null)   // WM_MOUSEWHEEL
            {
                int before = TopIndex();
                base.WndProc(ref m);
                int delta = (short)(((long)m.WParam >> 16) & 0xFFFF);
                Wheeled(delta, TopIndex() != before);
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == 0x115 && Scrolled != null) Scrolled(this, EventArgs.Empty);   // WM_VSCROLL
        }
    }

    class CyberColors : ProfessionalColorTable
    {
        static Color bg { get { return Monitor.Theme.MenuBg; } } static Color sel { get { return Monitor.Theme.MenuSel; } } static Color acc { get { return Monitor.Theme.Accent; } }   // 跟着主题
        public override Color ToolStripDropDownBackground { get { return bg; } }
        public override Color ImageMarginGradientBegin { get { return bg; } }
        public override Color ImageMarginGradientMiddle { get { return bg; } }
        public override Color ImageMarginGradientEnd { get { return bg; } }
        public override Color MenuItemSelected { get { return sel; } }
        public override Color MenuItemSelectedGradientBegin { get { return sel; } }
        public override Color MenuItemSelectedGradientEnd { get { return sel; } }
        public override Color MenuItemBorder { get { return acc; } }
        public override Color MenuBorder { get { return acc; } }
        public override Color SeparatorDark { get { return Monitor.Theme.AccentDim; } }
        public override Color SeparatorLight { get { return bg; } }
    }
}
