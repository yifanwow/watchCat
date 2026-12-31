// 巡检时顺手取样：用 Windows 自带的硬盘跟踪（和"资源监视器"同一种）看几秒，每个程序往哪块硬盘写了多少，看完就关
// 要管理员，只由后台看门猫（MemWatchdog.ps1）调用。只读：不改动任何程序，也不记录文件名和内容
// Split：拿取样得到的比例，把"每个程序 10 分钟真正写了多少"分到每块硬盘
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace DiskExpert
{
    static class Sampler
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int StartTraceW(out ulong h, string name, IntPtr props);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)] static extern int ControlTraceW(ulong h, string name, IntPtr props, uint code);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ulong OpenTraceW(IntPtr logfile);
        [DllImport("advapi32.dll")] static extern int ProcessTrace(ulong[] h, uint n, IntPtr a, IntPtr b);
        [DllImport("advapi32.dll")] static extern int CloseTrace(ulong h);
        delegate void RecordCallback(IntPtr rec);
        const string Name = "WatchCat Disk Sample";
        static readonly Guid DiskIo = new Guid("3d6fa8d4-fe05-11d0-9dda-00c04fd7ba7c"), ThreadEv = new Guid("3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c");

        static IntPtr Props(uint mode, uint flags)
        {
            const int n = 1200; IntPtr p = Marshal.AllocHGlobal(n); Marshal.Copy(new byte[n], 0, p, n);
            Marshal.WriteInt32(p, 0, n); Marshal.WriteInt32(p, 40, 1); Marshal.WriteInt32(p, 44, 0x20000);   // WNODE_FLAG_TRACED_GUID
            Marshal.WriteInt32(p, 48, 64); Marshal.WriteInt32(p, 52, 16); Marshal.WriteInt32(p, 56, 64);      // 64 KB 一块，最多 4 MB
            Marshal.WriteInt32(p, 64, (int)mode); Marshal.WriteInt32(p, 68, 1); Marshal.WriteInt32(p, 72, (int)flags); Marshal.WriteInt32(p, 116, 120);
            return p;
        }
        static void Stop() { IntPtr p = Props(0, 0); try { ControlTraceW(0, Name, p, 1); } finally { Marshal.FreeHGlobal(p); } }

        // 返回 "盘号|进程号" -> 字节；失败返回 null，error 里是原因
        public static Dictionary<string, long> Run(int seconds, out string error)
        {
            error = null; Stop();   // 上次万一被中断，先关掉留下的
            ulong s; IntPtr pr = Props(0x02000100, 0x102); int rc;   // 实时 + 系统记录器；硬盘读写 + 线程（用来对应到进程）
            try { rc = StartTraceW(out s, Name, pr); } finally { Marshal.FreeHGlobal(pr); }
            if (rc != 0) { error = "StartTrace " + rc; return null; }
            Dictionary<string, long> by = new Dictionary<string, long>(); Dictionary<uint, uint> pidOf = new Dictionary<uint, uint>();
            RecordCallback cb = r =>
            {
                try
                {
                    byte[] g = new byte[16]; Marshal.Copy(new IntPtr(r.ToInt64() + 24), g, 0, 16); Guid id = new Guid(g);
                    int op = Marshal.ReadByte(r, 45), len = (ushort)Marshal.ReadInt16(r, 86); IntPtr d = Marshal.ReadIntPtr(r, 96);
                    if (id == ThreadEv) { if ((op == 1 || op == 3) && len >= 8) pidOf[(uint)Marshal.ReadInt32(d, 4)] = (uint)Marshal.ReadInt32(d, 0); return; }
                    if (id != DiskIo || op != 11 || len < 52) return;   // 11 = 写
                    uint pid; if (!pidOf.TryGetValue((uint)Marshal.ReadInt32(d, 48), out pid)) pid = uint.MaxValue;
                    string k = Marshal.ReadInt32(d, 0) + "|" + pid; long v; by.TryGetValue(k, out v); by[k] = v + (uint)Marshal.ReadInt32(d, 8);
                }
                catch { }
            };
            IntPtr lf = Marshal.AllocHGlobal(448), nm = Marshal.StringToHGlobalUni(Name); ulong h = ulong.MaxValue; Thread t = null;
            try
            {
                Marshal.Copy(new byte[448], 0, lf, 448); Marshal.WriteIntPtr(lf, 8, nm); Marshal.WriteInt32(lf, 28, 0x10000100); Marshal.WriteIntPtr(lf, 424, Marshal.GetFunctionPointerForDelegate(cb));
                h = OpenTraceW(lf); if (h == ulong.MaxValue) { error = "OpenTrace " + Marshal.GetLastWin32Error(); return null; }
                ulong[] hs = { h }; t = new Thread(() => ProcessTrace(hs, 1, IntPtr.Zero, IntPtr.Zero)); t.IsBackground = true; t.Start();
                Thread.Sleep(seconds * 1000);
            }
            finally
            {
                Stop(); bool done = t == null || t.Join(5000);
                if (h != ulong.MaxValue) CloseTrace(h);
                if (!done) done = t.Join(5000);
                if (done) { Marshal.FreeHGlobal(lf); Marshal.FreeHGlobal(nm); } else error = "ProcessTrace timeout";
                GC.KeepAlive(cb);
            }
            return error == null ? by : null;
        }
    }

    static class Split
    {
        // real：每个程序这段时间真正写了多少；disk：每块硬盘这段时间一共写了多少（准确的）；seen：取样看到的 程序 -> 硬盘 -> MB
        // 先按取样比例分，再反复调整，让每个程序的合计、每块硬盘的合计都和准确数字对上。没取到样的程序按硬盘总量的比例分
        public static Dictionary<string, Dictionary<string, double>> Do(Dictionary<string, double> real, Dictionary<string, double> disk, Dictionary<string, Dictionary<string, double>> seen)
        {
            string[] ds = disk.Keys.ToArray(), ps = real.Keys.ToArray(); double total = disk.Values.Sum(), rest = Math.Max(0, total - real.Values.Sum());
            double[,] m = new double[ps.Length + 1, ds.Length]; double[] row = ps.Select(p => real[p]).Concat(new[] { rest }).ToArray();
            // Windows 在数据进缓存时就给程序记账，还没落盘就删掉、合并掉的也算，加起来会超过硬盘总量：以硬盘为准，按比例缩小
            double said = real.Values.Sum(); if (said > total) for (int i = 0; i < ps.Length; i++) row[i] *= total / said;
            for (int i = 0; i <= ps.Length; i++)
            {
                Dictionary<string, double> s = null; if (i < ps.Length) seen.TryGetValue(ps[i], out s); double sum = s == null ? 0 : s.Values.Sum(), e = 0.01 + sum * 0.02;   // 留一点余地：取样时没看到不等于完全没写
                for (int j = 0; j < ds.Length; j++) { double v = 0; if (s != null) s.TryGetValue(ds[j], out v); m[i, j] = row[i] * (v + e * disk[ds[j]] / Math.Max(total, 1e-9)) / (sum + e); }
            }
            double off = double.MaxValue;
            for (int k = 0; k < 500 && off > total * 0.0005; k++)   // 直到每块硬盘的合计也对上（差不到 0.05%）；取样比例和这段时间的实际情况差得远时要多调几轮
            {
                off = 0;
                for (int j = 0; j < ds.Length; j++) { double c = 0; for (int i = 0; i < row.Length; i++) c += m[i, j]; off += Math.Abs(c - disk[ds[j]]); if (c > 0) for (int i = 0; i < row.Length; i++) m[i, j] *= disk[ds[j]] / c; }
                for (int i = 0; i < row.Length; i++) { double c = 0; for (int j = 0; j < ds.Length; j++) c += m[i, j]; if (c > 0) for (int j = 0; j < ds.Length; j++) m[i, j] *= row[i] / c; }
            }
            Dictionary<string, Dictionary<string, double>> o = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < ps.Length; i++) { o[ps[i]] = new Dictionary<string, double>(); for (int j = 0; j < ds.Length; j++) o[ps[i]][ds[j]] = m[i, j]; }
            return o;
        }
        public static string Text(Dictionary<string, double> d) { return string.Join(";", d.Where(x => x.Value >= 0.01).Select(x => x.Key + "=" + Store.N(x.Value))); }
        public static bool Get(string s, string disk, out double mb)
        {
            mb = 0; if (string.IsNullOrEmpty(s)) return false;
            foreach (string p in s.Split(';')) if (p.StartsWith(disk + "=", StringComparison.Ordinal)) mb = Store.D(p.Substring(disk.Length + 1));
            return true;
        }
    }
}
