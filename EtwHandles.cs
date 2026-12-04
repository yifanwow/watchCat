// 读 wpr 录下的 .etl（系统自带 Handle 配置：句柄创建 / 关闭 + 创建时的调用栈），只看一个进程：
// 跟踪期间它新开了哪些句柄、哪些到结束还没关，以及打开它们的代码在哪个模块里（按调用栈合并）。
// 用 Windows 自带的 ETW 读取接口（advapi32 OpenTrace / ProcessTrace），不需要装任何工具。没有符号，所以调用位置写成"模块+偏移"。
// 只支持 64 位（看门狗跑在 64 位 PowerShell 里）。给 Trace-Handles.ps1 用。
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

public static class EtwHandles
{
    static readonly Guid ImageGuid = new Guid("2cb15d1d-5fc1-11d2-abe1-00a0c911f518");
    static readonly Guid ObGuid = new Guid("89497f50-effe-4440-8cf2-ce6b1cdcaca7");
    static readonly Guid StackGuid = new Guid("def2fe46-7bd6-4b80-bd94-f57fe20d0ce3");

    class Img { public ulong Base, Size; public string Name, Path; }
    class Ev { public long Time; public uint Tid, Handle; public ushort Type; public string Name; public ulong[] Stack; public ulong UserKey, KernelKey; public bool Closed; }

    static uint target;
    static Dictionary<uint, List<Img>> images = new Dictionary<uint, List<Img>>();
    static Dictionary<ushort, string> typeNames = new Dictionary<ushort, string>();
    static List<Ev> creates = new List<Ev>();
    static Dictionary<uint, Ev> open = new Dictionary<uint, Ev>();       // 句柄值 -> 还开着的那次创建
    static Dictionary<string, Ev> byTime = new Dictionary<string, Ev>(); // 时间戳+线程 -> 创建事件（等调用栈事件来配）
    static Dictionary<ulong, ulong[]> stackDefs = new Dictionary<ulong, ulong[]>();   // 压缩的调用栈：编号 -> 地址（WPR 默认开压缩）
    static int closes, dups, stacksSeen;
    [DllImport("ntdll.dll")] static extern int NtQueryObject(IntPtr h, int cls, IntPtr buf, int len, out int ret);
    // 句柄类型编号 -> 名字（编号全系统通用，和 HandleProbe.cs 一样向系统查）
    static void LoadTypeNames()
    {
        IntPtr tb = Marshal.AllocHGlobal(1 << 20);
        try
        {
            int ret;
            if (NtQueryObject(IntPtr.Zero, 3, tb, 1 << 20, out ret) != 0) return;
            int n = Marshal.ReadInt32(tb); long p = tb.ToInt64() + 8;
            for (int i = 0; i < n; i++)
            {
                ushort len = (ushort)Marshal.ReadInt16((IntPtr)p), max = (ushort)Marshal.ReadInt16((IntPtr)(p + 2));
                typeNames[Marshal.ReadByte((IntPtr)(p + 0x5A))] = Marshal.PtrToStringUni(Marshal.ReadIntPtr((IntPtr)(p + 8)), len / 2);
                p += 0x68 + ((max + 7) & ~7);
            }
        }
        finally { Marshal.FreeHGlobal(tb); }
    }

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
        else if (r.ProviderId == ObGuid)
        {
            // 结束时列出的全部句柄（HandleDCEnd）：Object, ProcessId, Handle, ObjectType, ObjectName。用来给没关的句柄补上名字
            if (r.Opcode == 39 && len > 18)
            {
                if ((uint)Marshal.ReadInt32(d, 8) != target) return;
                Ev e; if (open.TryGetValue((uint)Marshal.ReadInt32(d, 12), out e) && string.IsNullOrEmpty(e.Name)) e.Name = WStr(d, 18, len);
                return;
            }
            if (r.ProcessId != target) return;
            if (r.Opcode == 32 && len >= 14)   // 创建句柄：Object, Handle, ObjectType, ObjectName
            {
                Ev e = new Ev { Time = r.TimeStamp, Tid = r.ThreadId, Handle = (uint)Marshal.ReadInt32(d, 8), Type = (ushort)Marshal.ReadInt16(d, 12), Name = WStr(d, 14, len) };
                creates.Add(e); open[e.Handle] = e; byTime[e.Time + ":" + e.Tid] = e;
            }
            else if (r.Opcode == 33 && len >= 12) { uint h = (uint)Marshal.ReadInt32(d, 8); Ev e; if (open.TryGetValue(h, out e)) { e.Closed = true; open.Remove(h); } closes++; }
            else if (r.Opcode == 34) dups++;
        }
        else if (r.ProviderId == StackGuid && (r.Opcode == 34 || r.Opcode == 36) && len >= 16)   // 压缩调用栈的定义：编号 + 地址
        {
            ulong key = (ulong)Marshal.ReadInt64(d, 0); int n = (len - 8) / 8; ulong[] st = new ulong[n];
            for (int i = 0; i < n; i++) st[i] = (ulong)Marshal.ReadInt64(d, 8 + i * 8);
            stackDefs[key] = st;
        }
        else if (r.ProviderId == StackGuid && (r.Opcode == 37 || r.Opcode == 38) && len >= 24)   // 事件引用的调用栈编号：37 内核部分，38 用户部分
        {
            if ((uint)Marshal.ReadInt32(d, 8) != target) return;
            stacksSeen++;
            long t = Marshal.ReadInt64(d, 0); uint tid = (uint)Marshal.ReadInt32(d, 12);
            Ev e; if (!byTime.TryGetValue(t + ":" + tid, out e)) return;
            ulong key = (ulong)Marshal.ReadInt64(d, 16);
            if (r.Opcode == 38) e.UserKey = key; else e.KernelKey = key;
        }
        else if (r.ProviderId == StackGuid && r.Opcode == 32 && len >= 24)
        {
            uint pid = (uint)Marshal.ReadInt32(d, 8);
            if (pid != target) return;
            stacksSeen++;
            long t = Marshal.ReadInt64(d, 0); uint tid = (uint)Marshal.ReadInt32(d, 12);
            Ev e; if (!byTime.TryGetValue(t + ":" + tid, out e)) return;
            int n = (len - 16) / 8; ulong[] st = new ulong[n];
            for (int i = 0; i < n; i++) st[i] = (ulong)Marshal.ReadInt64(d, 16 + i * 8);
            e.Stack = st; byTime.Remove(t + ":" + tid);
        }
    }

    static bool IsWindows(Img im) { string p = (im.Path ?? "").ToLowerInvariant(); return p.Contains("\\windows\\system32\\") && !p.Contains("\\driverstore\\") || p.Contains("\\windows\\syswow64\\") || p.Contains("\\windows\\winsxs\\"); }
    static Img Find(ulong a)
    {
        List<Img> l; if (!images.TryGetValue(target, out l)) return null;
        foreach (Img im in l) if (a >= im.Base && a < im.Base + im.Size) return im;
        return null;
    }
    static string Frame(ulong a) { Img im = Find(a); return im == null ? string.Format("0x{0:X}", a) : string.Format("{0}+0x{1:X}", im.Name, a - im.Base); }
    // 调用栈里用户态那几层（从深到浅）；内核地址去掉
    static List<ulong> UserFrames(Ev e) { return e.Stack == null ? new List<ulong>() : e.Stack.Where(a => a < 0x8000000000000000UL).ToList(); }
    static string TypeName(ushort t) { string n; return typeNames.TryGetValue(t, out n) ? n : "类型#" + t; }

    // 返回整段报告正文；culprit = 最可能的源头模块（没找到为 null）
    public static int LeakedCount;   // 上一次 Analyze：新开、到结束还没关的句柄数
    public static string Analyze(string etl, int pid, out string culprit)
    {
        culprit = null;
        if (IntPtr.Size != 8) throw new InvalidOperationException("需要 64 位 PowerShell");
        target = (uint)pid; images.Clear(); typeNames.Clear(); creates.Clear(); open.Clear(); byTime.Clear(); stackDefs.Clear(); closes = dups = stacksSeen = 0;
        LoadTypeNames();
        RecordCallback cb = OnEvent;
        IntPtr lf = Marshal.AllocHGlobal(448), name = Marshal.StringToHGlobalUni(etl);
        try
        {
            for (int i = 0; i < 448; i++) Marshal.WriteByte(lf, i, 0);
            Marshal.WriteIntPtr(lf, 0, name);                                   // LogFileName
            Marshal.WriteInt32(lf, 28, 0x10000000 | 0x1000);                    // ProcessTraceMode = EVENT_RECORD | RAW_TIMESTAMP（调用栈事件里的时间是原始计数，要一样才配得上）
            Marshal.WriteIntPtr(lf, 424, Marshal.GetFunctionPointerForDelegate(cb));   // EventRecordCallback
            ulong h = OpenTraceW(lf);
            if (h == ulong.MaxValue) throw new InvalidOperationException("打不开跟踪文件，错误 " + Marshal.GetLastWin32Error());
            try { int rc = ProcessTrace(new[] { h }, 1, IntPtr.Zero, IntPtr.Zero); if (rc != 0) throw new InvalidOperationException("读跟踪文件失败，错误 " + rc); }
            finally { CloseTrace(h); }
        }
        finally { Marshal.FreeHGlobal(lf); Marshal.FreeHGlobal(name); GC.KeepAlive(cb); }

        // 压缩的调用栈：按编号换回地址（内核部分在前，用户部分在后）
        foreach (Ev e in creates)
        {
            if (e.Stack != null) continue;
            ulong[] u, k; stackDefs.TryGetValue(e.UserKey, out u); stackDefs.TryGetValue(e.KernelKey, out k);
            if (u != null || k != null) e.Stack = (k ?? new ulong[0]).Concat(u ?? new ulong[0]).ToArray();
        }
        StringBuilder o = new StringBuilder();
        List<Ev> leaked = creates.Where(e => !e.Closed).ToList(); LeakedCount = leaked.Count;
        o.AppendFormat("跟踪期间：新开 {0:N0} 个句柄，关掉 {1:N0} 个，复制进来 {2:N0} 个；新开的到结束还没关的 {3:N0} 个（疑似漏掉的）。读到调用栈 {4:N0} 条。\r\n\r\n",
            creates.Count, closes, dups, leaked.Count, creates.Count(e => e.Stack != null));
        o.AppendLine("--- 到结束还没关的句柄，按类型 ---");
        foreach (var g in leaked.GroupBy(e => e.Type).OrderByDescending(g => g.Count()).Take(10))
            o.AppendFormat("  {0,6:N0} × {1}{2}\r\n", g.Count(), TypeName(g.Key), Names(g));
        o.AppendLine();
        o.AppendLine("--- 打开这些句柄的代码（按调用栈合并，最多 6 组；← 标的是第一个不属于 Windows 的模块，多半就是源头）---");
        Dictionary<string, int> blame = new Dictionary<string, int>();
        foreach (var g in leaked.Where(e => e.Stack != null).GroupBy(e => string.Join(">", UserFrames(e).Take(8).Select(Frame))).OrderByDescending(g => g.Count()).Take(6))
        {
            Ev first = g.First();
            o.AppendFormat("  {0:N0} 次 · {1}{2}\r\n", g.Count(), TypeName(first.Type), string.IsNullOrEmpty(first.Name) ? "" : " · " + first.Name);
            bool marked = false;
            foreach (ulong a in UserFrames(first).Take(14))
            {
                Img im = Find(a); bool mine = im != null && !IsWindows(im) && !marked;
                if (mine) { marked = true; int c; blame.TryGetValue(im.Name, out c); blame[im.Name] = c + g.Count(); }
                o.AppendFormat("      {0}{1}\r\n", Frame(a), mine ? "   ← " + im.Path : "");
            }
        }
        if (leaked.Count > 0 && !leaked.Any(e => e.Stack != null)) o.AppendLine("  （没读到调用栈）");
        o.AppendLine();
        o.AppendLine("--- 跟踪期间新开的全部句柄（含已关的），按类型 ---");
        foreach (var g in creates.GroupBy(e => e.Type).OrderByDescending(g => g.Count()).Take(10))
            o.AppendFormat("  {0,6:N0} × {1}（没关 {2:N0}）\r\n", g.Count(), TypeName(g.Key), g.Count(e => !e.Closed));
        if (blame.Count > 0) culprit = blame.OrderByDescending(kv => kv.Value).First().Key;
        return o.ToString();
    }
    static string Names(IEnumerable<Ev> g)
    {
        var top = g.Where(e => !string.IsNullOrEmpty(e.Name)).GroupBy(e => e.Name).OrderByDescending(x => x.Count()).Take(2).Select(x => x.Key + (x.Count() > 1 ? " ×" + x.Count() : "")).ToList();
        return top.Count == 0 ? "" : "（" + string.Join("，", top) + "）";
    }
}
