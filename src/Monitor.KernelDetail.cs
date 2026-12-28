// 内核内存明细（"内核"走势图右上角"句柄"右边的"明细"，点开后是走势图下面单独的一块）：分页池、非分页池各列出占用最多的标签，并估算有多少是疑似泄漏。
// 疑似泄漏怎么算（只能估，Windows 不会告诉你哪块内存是漏掉的）：
//   1. 已知会漏的标签（Gpbm、VdPN）：减去健康时该有的量。开机 2 小时内记过基准就用基准，没有就用经验值（LeakNormal）。
//   2. 其他标签：比开机后的基准多了 50 MB 以上、并且超过基准的一半，最近 1 小时里一直没降回来。
//   3. 缓存类（文件系统、文件过滤、内存管理、注册表……）会随使用自己增减，不算。
// 基准：开机 10 分钟后的第一张快照，存在 data\pool-base.csv，窗口重开还在；重启电脑后作废重记。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace WatchDog
{
    // 一个标签在一个池里的情况。Leak = 疑似泄漏的 MB；Kind：0 普通，1 缓存，2 疑似泄漏
    class PoolRow { public int Tag; public string Name; public double MB, Grow, Leak; public int Kind; }

    partial class Monitor
    {
        static readonly string[] CacheTags = { "Mm", "Ntf", "NtF", "Ntx", "FM", "FI", "File", "CM", "MP", "Vad", "sm", "Cc" };
        // 已知会漏的标签 -> 健康时大约多少 MB（本机开机不久、没怎么漏时的观察值，取整）
        static readonly Dictionary<string, double> LeakNormal = new Dictionary<string, double> { { "Gpbm", 50 }, { "VdPN", 5 } };
        const double LeakMinMB = 20, GrowMinMB = 50;

        Dictionary<int, long[]> bootBase;      // 标签 -> { 合计, 非分页 }
        DateTime bootBaseAt; bool bootBaseEarly, bootBaseRead;
        List<PoolRow> detP = new List<PoolRow>(), detN = new List<PoolRow>();
        double leakMB; string leakTop = "", leakShown = "";   // leakShown：内核卡片上现在写的那句
        DateTime lastDetail = DateTime.MinValue;
        BufferedPanel poolBox; Panel poolGap; bool poolOpen;
        bool KernelDetailOn { get { return poolOpen && chartMode == "kernel"; } }

        // 走势图下面的明细区：只在看内核、并且点开了"明细"时出现
        void BuildPoolBox(Panel main)
        {
            poolBox = new BufferedPanel(); poolBox.Dock = DockStyle.Top; poolBox.Height = Dpi.D(200); poolBox.Visible = false; poolBox.Paint += PaintPoolBox;
            poolBox.MouseMove += (s, e) => { Cursor c = PoolCloseRect().Contains(e.Location) ? Cursors.Hand : Cursors.Default; if (poolBox.Cursor != c) poolBox.Cursor = c; };
            poolBox.MouseClick += (s, e) => { if (PoolCloseRect().Contains(e.Location)) SetPoolOpen(false); };
            poolGap = Spacer(8); poolGap.Visible = false;
            main.Controls.Add(poolBox); main.Controls.Add(poolGap);
        }
        Rectangle PoolCloseRect() { return new Rectangle(poolBox.LW - 24 - 58, 7, 58, 20); }
        void SetPoolOpen(bool on)
        {
            poolOpen = on;
            if (KernelDetailOn) { lastDetail = DateTime.MinValue; RefreshPoolDetail(DateTime.UtcNow); }
            FitPoolBox(); chart.Invalidate();
        }
        // 高度跟着窗口走：5 到 10 行，给下面的程序列表留够地方
        void FitPoolBox()
        {
            if (poolBox == null) return;
            bool on = KernelDetailOn;
            if (on)
            {
                int free = Dpi.L(ClientSize.Height) - 50 - 28 - 136 - 34 - Dpi.L(chart.Height) - 230;
                int h = Dpi.D(34 + 18 + 26 + 17 * Math.Max(5, Math.Min(10, (free - 78) / 17)));
                if (poolBox.Height != h) poolBox.Height = h;
            }
            if (poolOn == on) return;
            poolOn = on;
            Control p = poolBox.Parent; p.SuspendLayout();
            poolGap.Visible = on; poolBox.Visible = on;
            p.ResumeLayout();
        }
        bool poolOn;   // 现在显示着没有（Visible 在主窗口藏着时总是 false，不能拿来判断）
        void PaintPoolBox(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics; int w = poolBox.LW, h = poolBox.LH;
            g.FillRectangle(bBg, 0, 0, w, h);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PointF[] poly = CutPoly(0.5f, 0.5f, w - 1.5f, h - 2, 16);
            g.FillPolygon(bPanel, poly); Scanlines(g, w, h); g.DrawPolygon(pAcc, poly);
            g.FillRectangle(bAcc, 0, 0, 46, 4);
            Txt(g, "// DETAIL", fTagB, cAccent, 12, 8, 80, 20);
            Txt(g, "内核内存明细（谁占得多、有多少疑似漏掉）", fCNb, cText, 94, 8, w - 200, 20);
            Rectangle c = PoolCloseRect();
            g.DrawRectangle(pAccDim, c); Txt(g, "收起", fCN, cAccent, c.X, c.Y, c.Width, c.Height, tfC);
            PaintKernelDetail(g, w, h);
        }

        static DateTime BootUtc() { return DateTime.UtcNow - TimeSpan.FromMilliseconds(Native.GetTickCount64()); }
        string BootBaseFile { get { return Path.Combine(DataDir, "pool-base.csv"); } }

        // 第一行：开机时间,记录时间（UTC）；后面每行：标签,合计字节,非分页字节
        void LoadBootBase()
        {
            bootBaseRead = true;
            try
            {
                if (!File.Exists(BootBaseFile)) return;
                string[] ls = File.ReadAllLines(BootBaseFile);
                string[] h = ls[0].Split(',');
                DateTime boot = new DateTime(long.Parse(h[0]), DateTimeKind.Utc), at = new DateTime(long.Parse(h[1]), DateTimeKind.Utc);
                if (Math.Abs((boot - BootUtc()).TotalMinutes) > 10) return;   // 上次开机的，作废
                Dictionary<int, long[]> d = new Dictionary<int, long[]>();
                foreach (string l in ls.Skip(1)) { string[] f = l.Split(','); if (f.Length == 3) d[int.Parse(f[0])] = new[] { long.Parse(f[1]), long.Parse(f[2]) }; }
                if (d.Count == 0) return;
                bootBase = d; bootBaseAt = at; bootBaseEarly = (at - boot).TotalHours <= 2;
            }
            catch { }
        }
        void KeepBootBase(Dictionary<int, long[]> d, DateTime nowU)
        {
            if (!bootBaseRead) LoadBootBase();
            DateTime boot = BootUtc();
            if (bootBase != null || (nowU - boot).TotalMinutes < 10) return;
            bootBase = d; bootBaseAt = nowU; bootBaseEarly = (nowU - boot).TotalHours <= 2;
            if (selfTest) return;
            try
            {
                StringBuilder sb = new StringBuilder(boot.Ticks + "," + nowU.Ticks + "\r\n");
                foreach (KeyValuePair<int, long[]> kv in d) sb.Append(kv.Key).Append(',').Append(kv.Value[0]).Append(',').Append(kv.Value[1]).Append("\r\n");
                string tmp = BootBaseFile + ".tmp";
                File.WriteAllText(tmp, sb.ToString());
                if (File.Exists(BootBaseFile)) File.Delete(BootBaseFile);
                File.Move(tmp, BootBaseFile);
            }
            catch { }
        }

        // 每 10 分钟跟着快照算一次；明细开着时每 30 秒算一次
        void UpdatePoolDetail(Dictionary<int, long[]> d, DateTime nowU)
        {
            lastDetail = nowU;
            KeepBootBase(d, nowU);
            List<PoolRow> p = new List<PoolRow>(), n = new List<PoolRow>();
            double total = 0; List<PoolRow> leaks = new List<PoolRow>();
            foreach (KeyValuePair<int, long[]> kv in d)
            {
                double all = kv.Value[0] / 1048576.0, np = kv.Value[1] / 1048576.0, pg = all - np;
                if (all < 1) continue;
                long[] b = null; if (bootBase != null) bootBase.TryGetValue(kv.Key, out b);
                double bAll = b != null ? b[0] / 1048576.0 : 0, bNp = b != null ? b[1] / 1048576.0 : 0;
                double gP = bootBase != null ? pg - (bAll - bNp) : 0, gN = bootBase != null ? np - bNp : 0;
                string name = Native.TagText(kv.Key);
                bool cache = CacheTags.Any(c => name.StartsWith(c, StringComparison.Ordinal));
                double leak = 0, normal;
                if (LeakNormal.TryGetValue(name, out normal))
                {
                    leak = all - (bootBaseEarly && bootBase != null ? bAll : normal);
                    if (leak < LeakMinMB) leak = 0;
                }
                else if (!cache && bootBase != null && poolSnaps.Count >= 2)
                {
                    double low = Math.Min(all, poolSnaps.Min(s => SnapBytes(s, kv.Key)) / 1048576.0), g = low - bAll;
                    if (g >= GrowMinMB && g >= bAll * 0.5) leak = g;
                }
                // 一个标签的泄漏记在它主要用的那个池里
                bool inN = np > pg;
                if (pg >= 1) p.Add(new PoolRow { Tag = kv.Key, Name = name, MB = pg, Grow = gP, Leak = inN ? 0 : leak, Kind = !inN && leak > 0 ? 2 : cache ? 1 : 0 });
                if (np >= 1) n.Add(new PoolRow { Tag = kv.Key, Name = name, MB = np, Grow = gN, Leak = inN ? leak : 0, Kind = inN && leak > 0 ? 2 : cache ? 1 : 0 });
                if (leak > 0) { total += leak; leaks.Add(new PoolRow { Name = name, Leak = leak }); }
            }
            // 疑似泄漏的排最前，其余按大小
            detP = p.OrderByDescending(r => r.Leak).ThenByDescending(r => r.MB).Take(12).ToList();
            detN = n.OrderByDescending(r => r.Leak).ThenByDescending(r => r.MB).Take(12).ToList();
            leakMB = total;
            leakTop = string.Join(" · ", leaks.OrderByDescending(r => r.Leak).Take(3).Select(r => string.Format("{0} {1:N0}", r.Name, r.Leak)));
        }
        // 明细开着：30 秒更新一次；不认识的标签一次查一个（要翻一遍驱动文件，不同时开好几个）
        void RefreshPoolDetail(DateTime nowU)
        {
            if (!KernelDetailOn || !Visible || (nowU - lastDetail).TotalSeconds < 30) return;
            Dictionary<int, long[]> d = Native.PoolTags();
            if (d != null) UpdatePoolDetail(d, nowU);
            lock (tagLock) if (tagScanning.Count > 0) return;
            foreach (PoolRow r in detP.Concat(detN))
            {
                if (TagDesc(r.Name) != null) continue;
                lock (tagLock) if (tagDriver.ContainsKey(r.Tag)) continue;
                FindDriver(r.Tag); break;
            }
        }

        static string SizeText(double mb) { return mb >= 1024 ? string.Format("{0:N1} GB", mb / 1024) : string.Format("{0:N0} MB", mb); }
        static int LeakLevel(double mb) { return mb >= 1024 ? 2 : mb > 0 ? 1 : 0; }
        string LeakText() { return leakMB > 0 ? "疑似泄漏约 " + SizeText(leakMB) : "没有发现疑似泄漏"; }

        void PaintKernelDetail(Graphics g, int w, int h)
        {
            const int top = 34, rowH = 17;
            int half = (w - 14 * 2 - 24) / 2, n = Math.Max(1, (h - top - 18 - 26) / rowH);
            if (detP.Count == 0) { Txt(g, "正在读取……", fCN, cGray, 14, 44, w - 28, 20); return; }
            PaintPool(g, 14, top, half, rowH, n, "分页池", kPaged, detP);
            g.FillRectangle(bDimLine, 14 + half + 11, top + 2, 1, 18 + n * rowH);
            PaintPool(g, 14 + half + 24, top, half, rowH, n, "非分页池", kNonpaged, detN);
            double all = kPaged + kNonpaged;
            string s = LeakText() + (leakMB > 0 && all > 0 ? string.Format("（占 {0:N0}%）：{1} MB，重启电脑才能收回", 100 * leakMB / all, leakTop) : "");
            Txt(g, s, fCNb, LevelColor(LeakLevel(leakMB)), 14, h - 23, w / 2 + 40, 18);
            string b = bootBase == null ? "开机 10 分钟后开始对比" : "变化：和 " + bootBaseAt.ToLocalTime().ToString("MM-dd HH:mm") + " 比" + (bootBaseEarly ? "" : " · 泄漏按经验值估算");
            Txt(g, b, fCN, cGray, w / 2 + 60, h - 23, w / 2 - 78, 18, tfR);
        }
        void PaintPool(Graphics g, int x, int y, int w, int rowH, int n, string title, double total, List<PoolRow> list)
        {
            const int cS = 62, cG = 66, cM = 64;   // 判断 / 变化 / 大小 三列的宽度
            int xS = x + w - cS, xG = xS - cG, xM = xG - cM;
            Txt(g, title + " " + SizeText(total), fCNb, cAccent, x, y, xM - x, 17);
            Txt(g, "大小", fSmall, cGray, xM, y, cM, 17, tfR); Txt(g, "变化", fSmall, cGray, xG, y, cG, 17, tfR); Txt(g, "判断", fSmall, cGray, xS, y, cS, 17, tfR);
            g.FillRectangle(bDimLine, x, y + 17, w, 1);
            for (int i = 0; i < n && i < list.Count; i++)
            {
                PoolRow r = list[i]; int ry = y + 18 + i * rowH;
                Color c = r.Kind == 2 ? LevelColor(LeakLevel(r.Leak)) : cText;
                Txt(g, r.Name, fTagB, c, x, ry, 44, rowH);
                Txt(g, TagShort(r.Tag, r.Name), fCN, r.Kind == 2 ? c : cGray, x + 46, ry, xM - x - 48, rowH);
                Txt(g, string.Format("{0:N0} MB", r.MB), fTagB, c, xM, ry, cM, rowH, tfR);
                string gr = Math.Abs(r.Grow) < 0.5 ? "-" : string.Format("{0}{1:N0} MB", r.Grow > 0 ? "+" : "", r.Grow);
                Txt(g, gr, fSmall, r.Grow >= GrowMinMB ? cYellow : cGray, xG, ry, cG, rowH, tfR);
                Txt(g, r.Kind == 2 ? string.Format("漏约 {0:N0}", r.Leak) : r.Kind == 1 ? "缓存" : "正常", r.Kind == 2 ? fCNb : fCN, r.Kind == 2 ? c : cGray, xS, ry, cS, rowH, tfR);
            }
        }
        // 明细里的用途说明：认识的直接写，不认识的写查到的驱动，查不到就说不清楚
        static string TagShort(int tag, string name)
        {
            string d = TagDesc(name); if (d != null) return d;
            lock (tagLock) { if (tagDriver.TryGetValue(tag, out d)) return d.Length > 0 ? d : "用途不明"; }
            return "查找中……";
        }
    }
}
