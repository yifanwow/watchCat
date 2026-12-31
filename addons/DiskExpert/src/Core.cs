// 磁盘专家的底层：读硬盘写入总量、硬盘健康（NVMe）、每个程序的写入计数。全部只读
//   硬盘写入总量、健康、程序计数：不需要管理员
//   程序真正写进硬盘的量（Truth.Save）：要管理员，由后台看门猫（MemWatchdog.ps1，每 10 分钟）顺路存一份 truth.csv
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

[assembly: System.Reflection.AssemblyTitle("WatchCat 磁盘专家")]
[assembly: System.Reflection.AssemblyProduct("WatchCat")]
[assembly: System.Reflection.AssemblyDescription("WatchCat 硬盘写入和健康监测")]
[assembly: System.Reflection.AssemblyCompany("yifanovo")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace DiskExpert
{
    class Disk { public int Num; public string Name, Model; public List<char> Letters = new List<char>(); public bool System; }
    class Health { public int Critical, Used, Spare, SpareMin, TempC; public double WrittenTB; public long MediaErrors, Hours; }
    class Proc { public int Pid; public long Created; public string Name; public long Written, DiskWritten; public string Key { get { return Pid + "|" + Created; } } }

    static class Sys
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFile(string n, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] i, int il, byte[] o, int ol, out int ret, IntPtr ov);
        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int ret);

        // access = 0：只问信息，不读写内容，所以不需要管理员，也不会唤醒数据访问
        static byte[] Ask(string dev, uint code, byte[] input, int outLen)
        {
            using (SafeFileHandle h = CreateFile(dev, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                byte[] o = new byte[outLen]; int r;
                return DeviceIoControl(h, code, input, input == null ? 0 : input.Length, o, outLen, out r, IntPtr.Zero) ? o : null;
            }
        }

        // 本机固定硬盘，一块物理硬盘一项（同一块上的几个盘符合在一起：C+D）
        public static List<Disk> Disks()
        {
            Dictionary<int, Disk> d = new Dictionary<int, Disk>();
            char sys = char.ToUpperInvariant(Environment.SystemDirectory[0]);
            foreach (DriveInfo di in DriveInfo.GetDrives())
            {
                try
                {
                    if (di.DriveType != DriveType.Fixed) continue;
                    char l = char.ToUpperInvariant(di.Name[0]);
                    byte[] o = Ask(@"\\.\" + l + ":", 0x2D1080, null, 12);   // IOCTL_STORAGE_GET_DEVICE_NUMBER
                    if (o == null) continue;
                    int num = BitConverter.ToInt32(o, 4); Disk k;
                    if (!d.TryGetValue(num, out k)) { k = new Disk { Num = num, Model = Model(num) }; d[num] = k; }
                    k.Letters.Add(l); if (l == sys) k.System = true;
                }
                catch { }
            }
            foreach (Disk k in d.Values) k.Name = string.Join("+", k.Letters.OrderBy(c => c).Select(c => c.ToString()));
            return d.Values.OrderBy(k => k.System ? 0 : 1).ThenBy(k => k.Name).ToList();
        }
        static string Model(int num)
        {
            byte[] o = Ask(@"\\.\PhysicalDrive" + num, 0x2D1400, new byte[12], 1024);   // StorageDeviceProperty
            if (o == null) return "";
            int off = BitConverter.ToInt32(o, 16); if (off <= 0 || off >= o.Length) return "";
            int e = Array.IndexOf(o, (byte)0, off); if (e < 0) e = o.Length;
            return Encoding.ASCII.GetString(o, off, e - off).Trim();
        }
        // 开机以来这块硬盘实际读 / 写了多少字节（反复改写同一个文件也算进去）
        public static bool Totals(int num, out long read, out long written)
        {
            byte[] o = Ask(@"\\.\PhysicalDrive" + num, 0x70020, null, 88);   // IOCTL_DISK_PERFORMANCE
            read = o == null ? 0 : BitConverter.ToInt64(o, 0); written = o == null ? 0 : BitConverter.ToInt64(o, 8);
            return o != null;
        }
        // NVMe 健康页。SATA 盘、移动硬盘读不到时返回 null
        public static Health ReadHealth(int num)
        {
            byte[] b = new byte[560]; int[] v = { 50, 0, 3, 2, 2, 0, 40, 512 };
            for (int i = 0; i < v.Length; i++) BitConverter.GetBytes(v[i]).CopyTo(b, i * 4);
            byte[] o = Ask(@"\\.\PhysicalDrive" + num, 0x2D1400, b, 560);
            if (o == null) return null;
            Health h = new Health
            {
                Critical = o[48], TempC = BitConverter.ToUInt16(o, 49) - 273, Spare = o[51], SpareMin = o[52], Used = o[53],
                WrittenTB = BitConverter.ToUInt64(o, 96) * 512000.0 / 1e12, Hours = (long)BitConverter.ToUInt64(o, 176), MediaErrors = (long)BitConverter.ToUInt64(o, 208)
            };
            return h.WrittenTB <= 0 && h.Hours == 0 ? null : h;
        }

        // 所有程序的累计写入。full = 连真正写进硬盘的量一起取（要管理员）。一次系统调用，不打开任何进程
        public static List<Proc> Procs(bool full)
        {
            int cls = full ? 148 : 5, len = 2 << 20, ret;   // SystemFullProcessInformation / SystemProcessInformation
            for (int tries = 0; tries < 5; tries++)
            {
                IntPtr p = Marshal.AllocHGlobal(len);
                try
                {
                    int st = NtQuerySystemInformation(cls, p, len, out ret);
                    if (st == unchecked((int)0xC0000004)) { len = Math.Max(len * 2, ret + (1 << 18)); continue; }
                    if (st != 0) throw new InvalidOperationException("NtQuerySystemInformation 0x" + st.ToString("X8"));
                    List<Proc> l = new List<Proc>(500); long at = p.ToInt64();
                    while (true)
                    {
                        IntPtr e = new IntPtr(at);
                        int next = Marshal.ReadInt32(e), threads = Marshal.ReadInt32(e, 4), nl = (ushort)Marshal.ReadInt16(e, 56);
                        IntPtr nb = Marshal.ReadIntPtr(e, 64);
                        Proc x = new Proc { Pid = (int)Marshal.ReadInt64(e, 80), Created = Marshal.ReadInt64(e, 32), Written = Marshal.ReadInt64(e, 240) };
                        string n = nb == IntPtr.Zero || nl == 0 ? "Idle" : Marshal.PtrToStringUni(nb, nl / 2);
                        if (full && n.IndexOf('\\') >= 0) n = n.Substring(n.LastIndexOf('\\') + 1);
                        x.Name = n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n;
                        if (full) x.DiskWritten = Marshal.ReadInt64(e, 256 + threads * 136 + 8);   // 线程表后面的 PROCESS_DISK_COUNTERS.BytesWritten
                        if (x.Pid != 0) l.Add(x);
                        if (next == 0) return l;
                        at += next;
                    }
                }
                finally { Marshal.FreeHGlobal(p); }
            }
            return new List<Proc>();
        }
        // 空闲内存占总内存的百分之几（可以马上拿来用的，包括缓存）
        [StructLayout(LayoutKind.Sequential)] struct MemStatus { public uint Len, Load; public ulong Total, Avail, TotalPage, AvailPage, TotalVirt, AvailVirt, AvailExt; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemStatus m);
        public static double FreeMemPct() { MemStatus m = new MemStatus { Len = 64 }; return GlobalMemoryStatusEx(ref m) && m.Total > 0 ? m.Avail * 100.0 / m.Total : 100; }
        // 开机以来写进虚拟内存文件的字节数（DirtyPagesWriteCount）
        public static long PageFileWritten()
        {
            IntPtr p = Marshal.AllocHGlobal(2048); int r;
            try { return NtQuerySystemInformation(2, p, 2048, out r) == 0 ? (long)(uint)Marshal.ReadInt32(p, 96) * 4096 : 0; }
            finally { Marshal.FreeHGlobal(p); }
        }
    }

    // 由后台看门猫（管理员）调用：存下此刻每个程序真正写进硬盘的累计字节数
    public static class Truth
    {
        // seconds > 0：先取样几秒，看每个程序往哪块硬盘写（sample 行）；check 行 = 取样看到的 / 硬盘自己计数的，用来核对有没有漏
        public static void Save(string file, int seconds)
        {
            StringBuilder sb = new StringBuilder();
            if (seconds > 0)
            {
                string err; List<Disk> ds = Sys.Disks(); Dictionary<int, long> w0 = new Dictionary<int, long>(); foreach (Disk d in ds) { long r, w; if (Sys.Totals(d.Num, out r, out w)) w0[d.Num] = w; }
                Dictionary<string, long> got = Sampler.Run(seconds, out err);
                if (got == null) sb.Append("error,").Append(err).Append('\n');
                else
                {
                    Dictionary<string, string> names = new Dictionary<string, string>(); foreach (Proc p in Sys.Procs(false)) names[p.Pid.ToString()] = p.Name;
                    foreach (var g in got.Select(x => { string[] k = x.Key.Split('|'); string n; return new { Disk = k[0], Name = names.TryGetValue(k[1], out n) ? n.Replace(',', ' ') : "?", x.Value }; }).GroupBy(x => x.Disk + "," + x.Name)) sb.Append("sample,").Append(g.Key).Append(',').Append(g.Sum(x => x.Value)).Append('\n');
                    foreach (Disk d in ds) { long r, w, o; if (w0.TryGetValue(d.Num, out o) && Sys.Totals(d.Num, out r, out w)) sb.Append("check,").Append(d.Num).Append(',').Append(got.Where(x => x.Key.StartsWith(d.Num + "|")).Sum(x => x.Value)).Append(',').Append(w - o).Append('\n'); }
                }
            }
            sb.Append("#,").Append(DateTime.Now.ToString("s")).Append('\n');
            foreach (Disk d in Sys.Disks()) { long r, w; if (Sys.Totals(d.Num, out r, out w)) sb.Append("disk,").Append(d.Num).Append(',').Append(w).Append('\n'); }
            foreach (Proc p in Sys.Procs(true)) if (p.DiskWritten > 0) sb.Append("proc,").Append(p.Pid).Append(',').Append(p.Created).Append(',').Append(p.DiskWritten).Append(',').Append(p.Name.Replace(',', ' ')).Append('\n');
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Copy(tmp, file, true); File.Delete(tmp);
        }
    }

    // 记录文件都在 data\disk 里，用记事本 / Excel 能直接打开：
    //   磁盘日志-2026-12.txt    给人看的：每小时一行、突发的原因、每天小结、提醒
    //   每小时写入.csv / 硬盘健康.csv / 提醒.csv    长期保留
    //   minute-日期.csv / program-日期.csv / burst-日期.csv    明细，按设置里的保留天数清理
    class Store
    {
        public readonly string Dir;
        public Store(string dataDir) { Dir = Path.Combine(dataDir, "disk"); Directory.CreateDirectory(Dir); }
        public string P(string n) { return Path.Combine(Dir, n); }
        public string Minute(DateTime d) { return P("minute-" + d.ToString("yyyyMMdd") + ".csv"); }
        public string Program(DateTime d) { return P("program-" + d.ToString("yyyyMMdd") + ".csv"); }
        public string Burst(DateTime d) { return P("burst-" + d.ToString("yyyyMMdd") + ".csv"); }
        public string Hours { get { return P("每小时写入.csv"); } }
        public string HealthFile { get { return P("硬盘健康.csv"); } }
        public string Alerts { get { return P("提醒.csv"); } }
        public string Log(DateTime d) { return P("磁盘日志-" + d.ToString("yyyy-MM") + ".txt"); }

        public const string HMinute = "时间,硬盘,写入MB,读取MB", HProgram = "时间,程序,程序自己报的写入MB,真实写盘MB,分到每块硬盘MB（推算）", HBurst = "时间,硬盘,写入MB,原因,写入多的程序,改动多的文件夹",
            HHours = "时间,硬盘,写入MB,读取MB,记录了几分钟", HHealth = "时间,硬盘,型号,寿命已用%,备用%,介质错误,温度,累计写入TB,严重警告", HAlerts = "时间,硬盘,级别,标题,说明";

        public static string Q(string s) { return "\"" + (s ?? "").Replace("\"", "\"\"") + "\""; }
        public static string N(double v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }
        public static string T(DateTime t) { return t.ToString("yyyy-MM-dd HH:mm"); }

        public void Append(string file, string head, string text)
        {
            if (text.Length == 0) return;
            bool fresh = !File.Exists(file);
            using (FileStream fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            using (StreamWriter w = new StreamWriter(fs, new UTF8Encoding(fresh)))   // 带 BOM，Excel 打开中文不乱码
            { if (fresh) w.Write(head + "\r\n"); w.Write(text); }
        }
        // 逐行读；第一行是列名，跳过
        public static IEnumerable<string[]> Read(string file)
        {
            if (!File.Exists(file)) yield break;
            using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader r = new StreamReader(fs, Encoding.UTF8))
            {
                string l = r.ReadLine();
                while ((l = r.ReadLine()) != null) if (l.Length > 0) yield return l.IndexOf('"') < 0 ? l.Split(',') : Split(l);
            }
        }
        static string[] Split(string l)
        {
            List<string> f = new List<string>(); StringBuilder c = new StringBuilder(); bool q = false;
            for (int i = 0; i < l.Length; i++)
            {
                if (q) { if (l[i] == '"') { if (i + 1 < l.Length && l[i + 1] == '"') { c.Append('"'); i++; } else q = false; } else c.Append(l[i]); }
                else if (l[i] == '"') q = true;
                else if (l[i] == ',') { f.Add(c.ToString()); c.Length = 0; }
                else c.Append(l[i]);
            }
            f.Add(c.ToString()); return f.ToArray();
        }
        public static double D(string s) { double v; return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0; }
        public static bool Time(string s, out DateTime t) { return DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t); }

        public static string Size(double mb)
        {
            if (mb >= 1048576) return (mb / 1048576).ToString("0.0") + " TB";
            if (mb >= 1024) return (mb / 1024).ToString(mb >= 102400 ? "0" : "0.0") + " GB";
            return mb.ToString(mb >= 10 ? "0" : "0.0") + " MB";
        }
        static readonly Dictionary<string, string> Nice = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "System", "Windows 内核（System）" }, { "svchost", "Windows 服务（svchost）" }, { "MsMpEng", "Defender 杀毒" }, { "MpSigStub", "Defender 更新" }, { "TiWorker", "Windows 更新安装" },
            { "steamwebhelper", "Steam 网页组件" }, { "vivaldi", "Vivaldi" }, { "msedge", "Edge" }, { "chrome", "Chrome" }, { "claude", "Claude" }, { "WatchDog", "WatchCat 看门猫" }, { "DiskExpert", "WatchCat 磁盘专家" },
            { "Weixin", "微信" }, { "WeChatAppEx", "微信小程序" }, { "nvcontainer", "NVIDIA 后台" }, { "lghub_agent", "罗技 G HUB" }, { "wallpaperui", "Wallpaper Engine 界面" }, { "SearchIndexer", "Windows 搜索索引" }, { "explorer", "资源管理器" },
        };
        public static string Label(string proc) { string s; return Nice.TryGetValue(proc, out s) ? s : proc; }
    }
}
