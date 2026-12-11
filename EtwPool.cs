// 读 wpr 录下的 .etl（WatchCatPool.wprp：几个内核内存池标签的分配 / 释放 + 分配时的调用栈），
// 回答"内核分页池里这几个标签是谁在分配、哪些到结束还没释放"：按发起分配的进程、按调用栈（驱动+偏移）合并。
// 用 Windows 自带的 ETW 读取接口（advapi32 OpenTrace / ProcessTrace），不需要装任何工具。没有符号，所以调用位置写成"模块+偏移"。
// 只支持 64 位。给 Trace-Pool.ps1 用。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

public static class EtwPool
{
    static readonly Guid ImageGuid = new Guid("2cb15d1d-5fc1-11d2-abe1-00a0c911f518");
    static readonly Guid PoolGuid = new Guid("0268a8b6-74fd-4302-9dd0-6e8f1795c0cf");
    static readonly Guid StackGuid = new Guid("def2fe46-7bd6-4b80-bd94-f57fe20d0ce3");

    class Img { public ulong Base, Size; public string Name, Path; }
    class Al { public long Time; public uint Pid, Tid, Tag; public ulong Entry, Size; public ulong[] Stack; public ulong UserKey, KernelKey; public bool Freed; }

    static Dictionary<uint, List<Img>> images = new Dictionary<uint, List<Img>>();
    static List<Al> allocs = new List<Al>();
    static Dictionary<ulong, Al> live = new Dictionary<ulong, Al>();     // 地址 -> 还没释放的那次分配
    static Dictionary<string, Al> byTime = new Dictionary<string, Al>(); // 时间戳+线程 -> 分配（等调用栈事件来配）
    static Dictionary<ulong, ulong[]> stackDefs = new Dictionary<ulong, ulong[]>();
    static Dictionary<int, int> opCount = new Dictionary<int, int>();
    static HashSet<uint> wanted = new HashSet<uint>();
    static int frees, freesUnknown;
    static Dictionary<ulong, ulong[]> bigStart = new Dictionary<ulong, ulong[]>(), bigEnd = new Dictionary<ulong, ulong[]>();   // 地址 -> {大小, 标签}

    [StructLayout(LayoutKind.Sequential)]
    struct EVENT_RECORD
    {
        public ushort Size, HeaderType, Flags, EventProperty;
        public uint ThreadId, ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public ushort Id; public byte Version, Channel, Level, Opcode; public ushort Task; public ulong Keyword;
        public uint KernelTime, UserTime;
        public Guid ActivityId;
        public byte ProcessorNumber, Alignment; public ushort LoggerId;
        public ushort ExtendedDataCount, UserDataLength;
        public IntPtr ExtendedData, UserData, UserContext;
    }
    delegate void RecordCallback(IntPtr rec);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ulong OpenTraceW(IntPtr logfile);
    [DllImport("advapi32.dll")] static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")] static extern int CloseTrace(ulong handle);

    static string WStr(IntPtr p, int off, int len)
    {
        if (off >= len) return "";
        StringBuilder s = new StringBuilder();
        for (int i = off; i + 1 < len; i += 2) { char c = (char)Marshal.ReadInt16(p, i); if (c == 0) break; s.Append(c); }
        return s.ToString();
    }
    static uint TagOf(string t) { byte[] b = Encoding.ASCII.GetBytes(t.PadRight(4).Substring(0, 4)); return BitConverter.ToUInt32(b, 0); }
    static string TagName(uint t) { return Encoding.ASCII.GetString(BitConverter.GetBytes(t & 0x7FFFFFFF)); }

    static void OnEvent(IntPtr pr)
    {
        EVENT_RECORD r = (EVENT_RECORD)Marshal.PtrToStructure(pr, typeof(EVENT_RECORD));
        IntPtr d = r.UserData; int len = r.UserDataLength;
        if (r.ProviderId == ImageGuid && (r.Opcode == 10 || r.Opcode == 3 || r.Opcode == 4) && len > 56)
        {
            uint pid = (uint)Marshal.ReadInt32(d, 16);
            string path = WStr(d, 56, len);
            Img im = new Img { Base = (ulong)Marshal.ReadInt64(d, 0), Size = (ulong)Marshal.ReadInt64(d, 8), Path = path, Name = System.IO.Path.GetFileName(path) };
            List<Img> l; if (!images.TryGetValue(pid, out l)) images[pid] = l = new List<Img>();
            if (!l.Any(x => x.Base == im.Base)) l.Add(im);
        }
        else if (r.ProviderId == PoolGuid)
        {
            int c; opCount.TryGetValue(r.Opcode, out c); opCount[r.Opcode] = c + 1;
            if (len < 24) return;
            // 大块分配的快照（0x2A 开始时，0x2B 结束时）：个数(4)，然后每块 地址(8) 大小(8) 标签(4) 空(4)
            if (r.Opcode == 0x2A || r.Opcode == 0x2B)
            {
                int n = Marshal.ReadInt32(d, 0);
                Dictionary<ulong, ulong[]> snap = r.Opcode == 0x2A ? bigStart : bigEnd;
                for (int i = 0; i < n && 4 + i * 24 + 24 <= len; i++)
                {
                    int o = 4 + i * 24; uint t = (uint)Marshal.ReadInt32(d, o + 16) & 0x7FFFFFFF;
                    if (wanted.Contains(t)) snap[(ulong)Marshal.ReadInt64(d, o)] = new ulong[] { (ulong)Marshal.ReadInt64(d, o + 8), t };
                }
                return;
            }
            // 分配 / 释放（0x20 分配，0x21 会话池分配，0x22 释放，0x23 会话池释放）：Type(4) Tag(4) Size(8) Entry(8)
            uint tag = (uint)Marshal.ReadInt32(d, 4) & 0x7FFFFFFF;   // 最高位是"受保护"标记
            ulong entry = (ulong)Marshal.ReadInt64(d, 16);
            if (r.Opcode == 0x20 || r.Opcode == 0x21)
            {
                if (!wanted.Contains(tag)) return;
                Al a = new Al { Time = r.TimeStamp, Pid = r.ProcessId, Tid = r.ThreadId, Tag = tag, Entry = entry, Size = (ulong)Marshal.ReadInt64(d, 8) };
                allocs.Add(a); live[entry] = a; byTime[a.Time + ":" + a.Tid] = a;
            }
            else if (r.Opcode == 0x22 || r.Opcode == 0x23)
            {
                Al a; if (live.TryGetValue(entry, out a)) { a.Freed = true; live.Remove(entry); frees++; }
                else if (wanted.Contains(tag)) freesUnknown++;   // 跟踪开始前分配的，这次释放了
            }
        }
        else if (r.ProviderId == StackGuid && (r.Opcode == 34 || r.Opcode == 36) && len >= 16)   // 压缩调用栈的定义：编号 + 地址
        {
            ulong key = (ulong)Marshal.ReadInt64(d, 0); int n = (len - 8) / 8; ulong[] st = new ulong[n];
            for (int i = 0; i < n; i++) st[i] = (ulong)Marshal.ReadInt64(d, 8 + i * 8);
            stackDefs[key] = st;
        }
        else if (r.ProviderId == StackGuid && (r.Opcode == 37 || r.Opcode == 38) && len >= 24)   // 事件引用的调用栈编号：37 内核部分，38 用户部分
        {
            long t = Marshal.ReadInt64(d, 0); uint tid = (uint)Marshal.ReadInt32(d, 12);
            Al a; if (!byTime.TryGetValue(t + ":" + tid, out a)) return;
            uint pid = (uint)Marshal.ReadInt32(d, 8); if (pid != 0 && pid != uint.MaxValue) a.Pid = pid;
            ulong key = (ulong)Marshal.ReadInt64(d, 16);
            if (r.Opcode == 38) a.UserKey = key; else a.KernelKey = key;
        }
        else if (r.ProviderId == StackGuid && r.Opcode == 32 && len >= 24)
        {
            long t = Marshal.ReadInt64(d, 0); uint tid = (uint)Marshal.ReadInt32(d, 12);
            Al a; if (!byTime.TryGetValue(t + ":" + tid, out a)) return;
            uint pid = (uint)Marshal.ReadInt32(d, 8); if (pid != 0 && pid != uint.MaxValue) a.Pid = pid;
            int n = (len - 16) / 8; ulong[] st = new ulong[n];
            for (int i = 0; i < n; i++) st[i] = (ulong)Marshal.ReadInt64(d, 16 + i * 8);
            a.Stack = st; byTime.Remove(t + ":" + tid);
        }
    }

    // 内核地址用 0 号进程（系统）登记的驱动；用户地址用发起分配的那个进程登记的模块
    static Img Find(uint pid, ulong a)
    {
        List<Img> l;
        if (images.TryGetValue(a >= 0x8000000000000000UL ? 0u : pid, out l)) foreach (Img im in l) if (a >= im.Base && a < im.Base + im.Size) return im;
        if (a >= 0x8000000000000000UL) foreach (var kv in images) foreach (Img im in kv.Value) if (a >= im.Base && a < im.Base + im.Size) return im;
        return null;
    }
    static string Frame(uint pid, ulong a) { Img im = Find(pid, a); return im == null ? string.Format("0x{0:X}", a) : string.Format("{0}+0x{1:X}", im.Name, a - im.Base); }
    // 内核里属于"分配 / 图形子系统框架"的模块：标源头时跳过它们，找第一个不是这些的（显卡驱动、别的驱动）
    static readonly string[] CoreK = { "ntoskrnl.exe", "win32k.sys", "win32kbase.sys", "win32kfull.sys", "dxgkrnl.sys", "dxgmms2.sys", "hal.dll", "ntkrnlmp.exe", "cdd.dll", "watchdog.sys" };
    static bool IsCore(Img im) { return im != null && CoreK.Contains(im.Name.ToLowerInvariant()); }
    static bool IsWindowsUser(Img im) { string p = (im.Path ?? "").ToLowerInvariant(); return p.Contains("\\windows\\system32\\") && !p.Contains("\\driverstore\\") || p.Contains("\\windows\\syswow64\\") || p.Contains("\\windows\\winsxs\\"); }

    public static string Debug;   // 每种事件的个数（核对用）
    public static long OutstandingBytes; public static int OutstandingCount; public static long BigAddedBytes;   // 大块快照：结束时比开始多出来的字节（新增减去消失）
    // tags：要看的标签（逗号分隔）；names：进程号 -> 名字（录完时还在的进程，由脚本传进来）
    public static string Analyze(string etl, string tags, Dictionary<int, string> names, out string culprit)
    {
        culprit = null;
        if (IntPtr.Size != 8) throw new InvalidOperationException("需要 64 位 PowerShell");
        images.Clear(); allocs.Clear(); live.Clear(); byTime.Clear(); stackDefs.Clear(); opCount.Clear(); wanted.Clear(); bigStart.Clear(); bigEnd.Clear(); frees = freesUnknown = 0;
        foreach (string t in tags.Split(',')) if (t.Trim().Length > 0) wanted.Add(TagOf(t.Trim()));
        RecordCallback cb = OnEvent;
        IntPtr lf = Marshal.AllocHGlobal(448), name = Marshal.StringToHGlobalUni(etl);
        try
        {
            for (int i = 0; i < 448; i++) Marshal.WriteByte(lf, i, 0);
            Marshal.WriteIntPtr(lf, 0, name);
            Marshal.WriteInt32(lf, 28, 0x10000000 | 0x1000);   // EVENT_RECORD | RAW_TIMESTAMP（调用栈事件里的时间是原始计数）
            Marshal.WriteIntPtr(lf, 424, Marshal.GetFunctionPointerForDelegate(cb));
            ulong h = OpenTraceW(lf);
            if (h == ulong.MaxValue) throw new InvalidOperationException("打不开跟踪文件，错误 " + Marshal.GetLastWin32Error());
            try { int rc = ProcessTrace(new[] { h }, 1, IntPtr.Zero, IntPtr.Zero); if (rc != 0) throw new InvalidOperationException("读跟踪文件失败，错误 " + rc); }
            finally { CloseTrace(h); }
        }
        finally { Marshal.FreeHGlobal(lf); Marshal.FreeHGlobal(name); GC.KeepAlive(cb); }
        Debug = string.Join(" ", opCount.OrderBy(kv => kv.Key).Select(kv => string.Format("op{0:X}={1}", kv.Key, kv.Value)));

        foreach (Al a in allocs)
        {
            if (a.Stack != null) continue;
            ulong[] u, k; stackDefs.TryGetValue(a.UserKey, out u); stackDefs.TryGetValue(a.KernelKey, out k);
            if (u != null || k != null) a.Stack = (k ?? new ulong[0]).Concat(u ?? new ulong[0]).ToArray();
        }
        Func<uint, string> pname = p => { string n; return names != null && names.TryGetValue((int)p, out n) ? n + " #" + p : (p == 0 ? "系统 #0" : "已退出的进程 #" + p); };

        StringBuilder o = new StringBuilder();
        List<Al> left = allocs.Where(a => !a.Freed).ToList();
        OutstandingCount = left.Count; OutstandingBytes = left.Sum(a => (long)a.Size);
        o.AppendFormat("跟踪期间：这几个标签新分配 {0:N0} 次（{1:N1} MB），释放了其中 {2:N0} 次；到结束还没释放的 {3:N0} 次、{4:N1} MB（疑似漏掉的）。另外释放了 {5:N0} 次跟踪开始前分配的。读到调用栈 {6:N0} 条。\r\n\r\n",
            allocs.Count, allocs.Sum(a => (double)a.Size) / 1048576, frees, left.Count, OutstandingBytes / 1048576.0, freesUnknown, allocs.Count(a => a.Stack != null));

        // 大块分配（一页以上）：比较开始和结束时的两份快照
        BigAddedBytes = (long)(bigEnd.Where(kv => !bigStart.ContainsKey(kv.Key)).Sum(kv => (double)kv.Value[0]) - bigStart.Where(kv => !bigEnd.ContainsKey(kv.Key)).Sum(kv => (double)kv.Value[0]));
        if (bigStart.Count > 0 || bigEnd.Count > 0)
        {
            o.AppendLine("--- 大块分配（一页以上），开始和结束时的快照对比 ---");
            foreach (uint t in wanted)
            {
                var s0 = bigStart.Where(kv => kv.Value[1] == t).ToList(); var s1 = bigEnd.Where(kv => kv.Value[1] == t).ToList();
                var added = s1.Where(kv => !bigStart.ContainsKey(kv.Key)).ToList(); int gone = s0.Count(kv => !bigEnd.ContainsKey(kv.Key));
                o.AppendFormat("  {0}  开始 {1:N0} 块 {2:N1} MB → 结束 {3:N0} 块 {4:N1} MB；新增 {5:N0} 块 {6:N1} MB，消失 {7:N0} 块\r\n", TagName(t),
                    s0.Count, s0.Sum(kv => (double)kv.Value[0]) / 1048576, s1.Count, s1.Sum(kv => (double)kv.Value[0]) / 1048576,
                    added.Count, added.Sum(kv => (double)kv.Value[0]) / 1048576, gone);
            }
            o.AppendLine();
        }
        o.AppendLine("--- 没释放的，按标签 ---");
        foreach (var g in left.GroupBy(a => a.Tag).OrderByDescending(g => g.Sum(a => (double)a.Size)))
            o.AppendFormat("  {0}  {1,8:N0} 次  {2,8:N1} MB  （平均 {3:N0} 字节）\r\n", TagName(g.Key), g.Count(), g.Sum(a => (double)a.Size) / 1048576, g.Average(a => (double)a.Size));
        o.AppendLine();
        o.AppendLine("--- 没释放的，按发起分配的进程（是哪个程序的线程在调用；内核自己的线程算\"系统\"）---");
        foreach (var g in left.GroupBy(a => a.Pid).OrderByDescending(g => g.Sum(a => (double)a.Size)).Take(8))
            o.AppendFormat("  {0,-36} {1,8:N0} 次  {2,8:N1} MB  {3}\r\n", pname(g.Key), g.Count(), g.Sum(a => (double)a.Size) / 1048576,
                string.Join(" ", g.GroupBy(a => a.Tag).Select(t => TagName(t.Key) + "×" + t.Count())));
        o.AppendLine();
        o.AppendLine("--- 分配这些内存的代码（按调用栈合并，最多 6 组；← 标的是第一个不属于 Windows 内核 / 图形框架的驱动或模块，多半就是源头）---");
        Dictionary<string, double> blame = new Dictionary<string, double>();
        foreach (var g in left.Where(a => a.Stack != null).GroupBy(a => TagName(a.Tag) + "|" + string.Join(">", a.Stack.Take(12).Select(x => Frame(a.Pid, x)))).OrderByDescending(g => g.Sum(a => (double)a.Size)).Take(6))
        {
            Al first = g.First();
            o.AppendFormat("  {0:N0} 次 · {1:N1} MB · {2} · 主要来自 {3}\r\n", g.Count(), g.Sum(a => (double)a.Size) / 1048576, TagName(first.Tag),
                string.Join("、", g.GroupBy(a => a.Pid).OrderByDescending(x => x.Count()).Take(3).Select(x => pname(x.Key))));
            bool marked = false;
            foreach (ulong x in first.Stack.Take(48))
            {
                Img im = Find(first.Pid, x);
                bool mine = im != null && !marked && (x >= 0x8000000000000000UL ? !IsCore(im) : !IsWindowsUser(im));
                if (mine) { marked = true; double c; blame.TryGetValue(im.Name, out c); blame[im.Name] = c + g.Sum(a => (double)a.Size); }
                o.AppendFormat("      {0}{1}\r\n", Frame(first.Pid, x), mine ? "   ← " + im.Path : "");
            }
        }
        if (left.Count > 0 && !left.Any(a => a.Stack != null)) o.AppendLine("  （没读到调用栈）");
        o.AppendLine();
        o.AppendLine("--- 跟踪期间全部分配（含已释放的），按进程 ---");
        foreach (var g in allocs.GroupBy(a => a.Pid).OrderByDescending(g => g.Count()).Take(8))
            o.AppendFormat("  {0,-36} {1,8:N0} 次（没释放 {2:N0}）\r\n", pname(g.Key), g.Count(), g.Count(a => !a.Freed));
        if (blame.Count > 0) culprit = blame.OrderByDescending(kv => kv.Value).First().Key;
        return o.ToString();
    }
}
