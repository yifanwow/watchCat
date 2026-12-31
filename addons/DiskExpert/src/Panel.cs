// 磁盘专家面板：硬盘卡片（写入、寿命、健康）→ 写入波动图 → 哪些程序写的 / 为什么突然变多
// 只读 data\disk 里的记录；面板是单独一个进程，关掉后不占内存
// 点硬盘卡片换硬盘，点图上的一格只看那段时间，再点一次取消
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DiskExpert
{
    class Canvas : Panel { public Canvas() { DoubleBuffered = true; ResizeRedraw = true; } }
    class Bucket { public DateTime From; public double W, R; public int Min; public double Burst; public string Why; }
    class ProgRow { public string Name; public double Said, Real, Here; }
    class BurstRow { public DateTime T, End; public double MB; public string Why, Progs, Dirs; public int N = 1; }

    class Panel1 : Form
    {
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int n);
        const int W0 = 1180, H0 = 800, CardY = 56, CardH = 122, TabY = 194, ChartY = 232, ChartH = 214, ListY = 462, RowH = 26, BurstH = 44;
        static readonly string[] RangeName = { "24 小时", "3 天", "7 天", "30 天" };
        static readonly int[] RangeHours = { 24, 72, 168, 720 }, BucketMin = { 10, 30, 60, 360 };

        // 配色由 WatchCat 传进来（跟着它的主题）；单独打开时用「来生」
        Color cBg = Color.FromArgb(14, 9, 12), cPanel = Color.FromArgb(32, 13, 17), cDeep = Color.FromArgb(9, 6, 8), cOk = Color.FromArgb(94, 246, 255), cWarn = Color.FromArgb(245, 217, 10), cBad = Color.FromArgb(255, 40, 60),
            cAcc = Color.FromArgb(255, 95, 87), cDimAcc = Color.FromArgb(92, 30, 33), cText = Color.FromArgb(236, 220, 214), cGray = Color.FromArgb(160, 116, 112), cSel = Color.FromArgb(12, 46, 54);
        readonly float S = 1f; readonly Font f9, f9b, f11b, f16b, fNum;
        readonly Store st; readonly Canvas cv = new Canvas(); readonly Timer tick = new Timer(), late = new Timer();
        List<Disk> disks; readonly Dictionary<string, Health> health = new Dictionary<string, Health>(); readonly Dictionary<string, double[]> totals = new Dictionary<string, double[]>();
        string disk; int range, pick = -1, hover = -1, hot = -1, scrollP, scrollB; DateTime first = DateTime.MinValue, start; bool watching;
        List<Bucket> bars = new List<Bucket>(); List<ProgRow> progs = new List<ProgRow>(); List<BurstRow> bursts = new List<BurstRow>(); double realAll, hereAll; bool hasReal, hasHere; DateTime realFrom, hereFrom;
        readonly List<KeyValuePair<Rectangle, Action>> hits = new List<KeyValuePair<Rectangle, Action>>();

        public Panel1(string data, string colors)
        {
            st = new Store(data);
            string[] c = colors.Split(',');
            if (c.Length == 11) try { Color[] k = c.Select(x => ColorTranslator.FromHtml("#" + x)).ToArray(); cBg = k[0]; cPanel = k[1]; cDeep = k[2]; cOk = k[3]; cWarn = k[4]; cBad = k[5]; cAcc = k[6]; cDimAcc = k[7]; cText = k[8]; cGray = k[9]; cSel = k[10]; } catch { }
            float real = 1f; using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) real = g.DpiX / 96f;
            Size wa = Screen.PrimaryScreen.WorkingArea.Size;
            S = Math.Max(0.75f, Math.Min(real, Math.Min((wa.Width - 20f) / W0, (wa.Height - 50f) / H0)));
            float k9 = S / real; f9 = new Font("Microsoft YaHei UI", 9f * k9); f9b = new Font("Microsoft YaHei UI", 9f * k9, FontStyle.Bold); f11b = new Font("Microsoft YaHei UI", 11f * k9, FontStyle.Bold); f16b = new Font("Microsoft YaHei UI", 16f * k9, FontStyle.Bold); fNum = new Font("Consolas", 9.5f * k9);
            Text = "WatchCat · 磁盘专家"; BackColor = cBg; AutoScaleMode = AutoScaleMode.None; FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(D(W0), D(H0)); cv.Dock = DockStyle.Fill; cv.BackColor = cBg; Controls.Add(cv);
            try { string ico = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\WatchDog.ico"); if (File.Exists(ico)) Icon = new Icon(ico); } catch { }
            cv.Paint += (s, e) => Draw(e.Graphics); cv.MouseMove += (s, e) => Hover(L(e.Location)); cv.MouseLeave += delegate { if (hover >= 0 || hot >= 0) { hover = hot = -1; cv.Invalidate(); } };
            cv.MouseClick += (s, e) => { if (e.Button != MouseButtons.Left) return; Point p = L(e.Location); foreach (KeyValuePair<Rectangle, Action> h in hits) if (h.Key.Contains(p)) { h.Value(); return; } };
            MouseWheel += (s, e) => Wheel(L(cv.PointToClient(Cursor.Position)), e.Delta);
            KeyPreview = true; KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            tick.Interval = 60000; tick.Tick += delegate { Program.AskFlush(); late.Start(); };
            late.Interval = 700; late.Tick += delegate { late.Stop(); Reload(); };
            disks = Sys.Disks(); disk = disks.Count > 0 ? disks[0].Name : "C";
            Load += delegate { Program.AskFlush(); Reload(); late.Start(); tick.Start(); };
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Dwm(20, 1); Dwm(35, Ref(cBg)); Dwm(36, Ref(cAcc)); Dwm(34, Ref(cAcc));
        }
        void Dwm(int a, int v) { try { DwmSetWindowAttribute(Handle, a, ref v, 4); } catch { } }
        static int Ref(Color c) { return c.R | (c.G << 8) | (c.B << 16); }
        protected override void Dispose(bool d) { if (d) { tick.Dispose(); late.Dispose(); f9.Dispose(); f9b.Dispose(); f11b.Dispose(); f16b.Dispose(); fNum.Dispose(); } base.Dispose(d); }

        int D(float v) { return (int)Math.Round(v * S); }
        Rectangle D(Rectangle r) { return new Rectangle(D(r.X), D(r.Y), D(r.Width), D(r.Height)); }
        Point L(Point p) { return new Point((int)(p.X / S), (int)(p.Y / S)); }

        // ---------- 数据 ----------
        void Reload()
        {
            watching = Program.Watching(); int bm = BucketMin[range]; DateTime now = DateTime.Now;
            DateTime end = now.Date.AddMinutes((Math.Floor(now.TimeOfDay.TotalMinutes / bm) + 1) * bm); start = end.AddHours(-RangeHours[range]);
            totals.Clear(); foreach (Disk d in disks) { totals[d.Name] = new double[2]; Health h = Sys.ReadHealth(d.Num); if (h != null) health[d.Name] = h; }
            bars = Enumerable.Range(0, RangeHours[range] * 60 / bm).Select(i => new Bucket { From = start.AddMinutes(i * bm) }).ToList();
            Action<string[], int> add = (c, mins) =>
            {
                DateTime t; if (c.Length < 4 || !Store.Time(c[0], out t)) return;
                if (t < start || t >= end) return;
                double w = Store.D(c[2]), r = Store.D(c[3]); double[] v; if (totals.TryGetValue(c[1], out v)) { v[0] += w; v[1] += r; }
                if (c[1] == disk) { Bucket b = bars[(int)((t - start).TotalMinutes / bm)]; b.W += w; b.R += r; b.Min += mins; }
            };
            DateTime minFrom = start;
            if (range == 3)   // 30 天用每小时的汇总（长期保留），最后不满一小时的部分用每分钟的
            {
                DateTime last = DateTime.MinValue;
                foreach (string[] c in Store.Read(st.Hours)) { DateTime t; if (c.Length >= 5 && Store.Time(c[0], out t) && t > last) last = t; add(c, c.Length >= 5 ? (int)Store.D(c[4]) : 0); }
                if (last > DateTime.MinValue) minFrom = last.AddHours(1) > start ? last.AddHours(1) : start;
            }
            for (DateTime d = minFrom.Date; d <= now.Date; d = d.AddDays(1)) foreach (string[] c in Store.Read(st.Minute(d))) { DateTime t; if (c.Length >= 4 && Store.Time(c[0], out t) && t >= minFrom) add(c, 1); }
            first = DateTime.MinValue; foreach (string[] c in Store.Read(st.Hours)) { Store.Time(c[0], out first); break; }
            if (pick >= bars.Count) pick = -1;
            LoadLists(); cv.Invalidate();
        }
        void Span(out DateTime a, out DateTime b) { if (pick >= 0) { a = bars[pick].From; b = a.AddMinutes(BucketMin[range]); } else { a = start; b = start.AddHours(RangeHours[range]); } }
        void LoadLists()
        {
            DateTime a, b; Span(out a, out b); Dictionary<string, ProgRow> by = new Dictionary<string, ProgRow>(StringComparer.OrdinalIgnoreCase); realAll = hereAll = 0; hasReal = hasHere = false; bursts = new List<BurstRow>();
            foreach (Bucket k in bars) { k.Burst = 0; k.Why = null; }
            DateTime a10 = pick >= 0 && BucketMin[range] < 30 ? a.AddMinutes(1) : a, b10 = pick >= 0 && BucketMin[range] < 30 ? b.AddMinutes(10) : b;   // 程序数据每 10 分钟记一次，记在这段结束的时候
            Dictionary<DateTime, Dictionary<string, double>> win = new Dictionary<DateTime, Dictionary<string, double>>(); Dictionary<DateTime, double> winAll = new Dictionary<DateTime, double>(); HashSet<DateTime> done = new HashSet<DateTime>();   // 每次巡检一份；done = 已经分好盘的
            for (DateTime d = start.Date; d <= DateTime.Today; d = d.AddDays(1))
            {
                foreach (string[] c in Store.Read(st.Program(d)))
                {
                    DateTime t; if (c.Length < 4 || !Store.Time(c[0], out t) || t < a10 || t >= b10) continue;
                    double here; bool cut = Split.Get(c.Length >= 5 ? c[4] : "", disk, out here);
                    if (c[3].Length > 0)
                    {
                        if (c[1] == "*") { winAll[t] = Store.D(c[3]); if (cut) done.Add(t); }
                        else { Dictionary<string, double> o; if (!win.TryGetValue(t, out o)) win[t] = o = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase); double v; o.TryGetValue(c[1], out v); o[c[1]] = v + Store.D(c[3]); }
                    }
                    if (c[1] == "*") { if (cut) { hereAll += here; if (!hasHere) hereFrom = t.AddMinutes(-10); hasHere = true; } realAll += Store.D(c[3]); if (!hasReal) realFrom = t.AddMinutes(-10); hasReal = true; continue; }
                    ProgRow p; if (!by.TryGetValue(c[1], out p)) by[c[1]] = p = new ProgRow { Name = c[1] };
                    p.Said += Store.D(c[2]); p.Here += here;
                }
                foreach (string[] c in Store.Read(st.Burst(d)))
                {
                    DateTime t; if (c.Length < 6 || !Store.Time(c[0], out t) || c[1] != disk || t < start) continue;
                    if (c[3] == "内存不够用，写进了虚拟内存") c[3] = "写进了虚拟内存";   // v1.2.0 的旧记录：当时没有核对空闲内存，不能说"不够用"
                    int i = (int)((t - start).TotalMinutes / BucketMin[range]); double mb = Store.D(c[2]);
                    if (i >= 0 && i < bars.Count && mb > bars[i].Burst) { bars[i].Burst = mb; bars[i].Why = c[3]; }
                    if (t < a || t >= b) continue;
                    BurstRow last = bursts.Count > 0 ? bursts[bursts.Count - 1] : null;
                    if (last != null && last.Why == c[3] && (t - last.End).TotalMinutes <= 5) { last.MB += mb; last.End = t; last.N++; }   // 同一件事连着几分钟：合成一条
                    else bursts.Add(new BurstRow { T = t, End = t, MB = mb, Why = c[3], Progs = c[4], Dirs = c[5] });
                }
            }
            foreach (KeyValuePair<DateTime, Dictionary<string, double>> x in win)   // 程序合计超过硬盘总量时，以硬盘为准按比例缩小（见 Split.Do）
            {
                double sum = x.Value.Values.Sum(), all, f = winAll.TryGetValue(x.Key, out all) && sum > all ? all / sum : 1;
                foreach (KeyValuePair<string, double> v in x.Value) by[v.Key].Real += v.Value * f;
            }
            foreach (DateTime t in done) winAll.Remove(t);
            if (winAll.Count > 0) SplitOld(win, winAll, by);
            // 选中的硬盘有分盘数据：只列往这块盘写过的，按写进这块盘的量排；自己报了很多、其实没写盘的留在最后。没有分盘数据：按所有硬盘合计排
            Func<ProgRow, double> key = p => hasHere ? p.Here : p.Real;
            double rest = hasHere ? hereAll - by.Values.Sum(p => p.Here) : realAll - by.Values.Sum(p => p.Real); if (hasReal && rest > (hasHere ? hereAll : realAll) * 0.02 && rest >= 0.1) by["\n"] = new ProgRow { Name = "没归到程序（已退出的程序、系统元数据等）", Said = -1, Real = hasHere ? -1 : rest, Here = rest };
            progs = by.Values.Where(p => hasHere ? p.Here >= 0.1 || p.Real >= 0 && p.Real < 0.1 && p.Said >= 1 : p.Said >= 1 || p.Real >= 0.1).OrderByDescending(p => hasHere && p.Here < 0.1 ? 0 : key(p)).ThenByDescending(p => p.Said).ToList();
            bursts.Reverse(); scrollP = scrollB = 0;
        }

        // 旧记录只有所有硬盘的合计：用现在的取样比例 + 当时每块硬盘每分钟的写入量补算
        void SplitOld(Dictionary<DateTime, Dictionary<string, double>> old, Dictionary<DateTime, double> all, Dictionary<string, ProgRow> by)
        {
            Dictionary<string, Dictionary<string, double>> seen = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] c in Store.Read(st.P("分盘比例.csv"))) if (c.Length >= 3) { Dictionary<string, double> x; if (!seen.TryGetValue(c[0], out x)) seen[c[0]] = x = new Dictionary<string, double>(); x[c[1]] = Store.D(c[2]); }
            if (seen.Count == 0) return;
            Dictionary<DateTime, Dictionary<string, double>> mins = new Dictionary<DateTime, Dictionary<string, double>>();
            for (DateTime d = all.Keys.Min().AddMinutes(-10).Date; d <= all.Keys.Max().Date; d = d.AddDays(1))
                foreach (string[] c in Store.Read(st.Minute(d))) { DateTime t; if (c.Length < 4 || !Store.Time(c[0], out t)) continue; Dictionary<string, double> x; if (!mins.TryGetValue(t, out x)) mins[t] = x = new Dictionary<string, double>(); double v; x.TryGetValue(c[1], out v); x[c[1]] = v + Store.D(c[2]); }
            foreach (KeyValuePair<DateTime, double> w in all)
            {
                Dictionary<string, double> dd = disks.ToDictionary(x => x.Name, x => 0.0), x2, real; if (!old.TryGetValue(w.Key, out real)) real = new Dictionary<string, double>();
                for (int i = 0; i < 10; i++) if (mins.TryGetValue(w.Key.AddMinutes(-i), out x2)) foreach (KeyValuePair<string, double> k in x2) if (dd.ContainsKey(k.Key)) dd[k.Key] += k.Value;
                double sum = dd.Values.Sum(); if (sum <= 0) continue;
                foreach (string k in dd.Keys.ToList()) dd[k] *= w.Value / sum;   // 分钟记录和巡检差几秒，按巡检的总量对齐
                foreach (KeyValuePair<string, Dictionary<string, double>> p in Split.Do(real, dd, seen)) { double v; if (p.Value.TryGetValue(disk, out v)) by[p.Key].Here += v; }
                double h; if (dd.TryGetValue(disk, out h)) hereAll += h;
                DateTime f = w.Key.AddMinutes(-10); if (!hasHere || f < hereFrom) hereFrom = f; hasHere = true;
            }
        }

        // ---------- 操作 ----------
        void Hover(Point p)
        {
            int h = -1; if (p.Y >= ChartY && p.Y < ChartY + ChartH && p.X >= PlotX && p.X < PlotX + PlotW) h = (int)((p.X - PlotX) * (double)bars.Count / PlotW);
            int k = hits.FindIndex(x => x.Key.Contains(p));
            cv.Cursor = k >= 0 ? Cursors.Hand : Cursors.Default;
            if (h != hover || k != hot) { hover = h; hot = k; cv.Invalidate(); }
        }
        int ListRows { get { return (H0 - 60 - ListY - 78) / RowH; } }
        int BurstRows { get { return (H0 - 60 - ListY - 34) / BurstH; } }
        void Wheel(Point p, int delta)
        {
            if (p.Y < ListY) return; int k = delta > 0 ? -1 : 1;
            if (p.X < W0 / 2) scrollP = Math.Max(0, Math.Min(Math.Max(0, progs.Count - ListRows), scrollP + 2 * k)); else scrollB = Math.Max(0, Math.Min(Math.Max(0, bursts.Count - BurstRows), scrollB + k));
            cv.Invalidate();
        }
        static void Open(string f) { try { using (Process.Start(new ProcessStartInfo(f) { UseShellExecute = true })) { } } catch { } }
        void OpenLog()
        {
            string f = st.Log(DateTime.Now); if (!File.Exists(f)) f = Directory.GetFiles(st.Dir, "磁盘日志-*.txt").OrderBy(x => x).LastOrDefault();
            if (f != null) Open(f); else MessageBox.Show(this, "还没有日志：开启后，过完第一个整点就会有。", Text);
        }

        // ---------- 画 ----------
        const int PlotX = 84, PlotW = W0 - 84 - 32;
        const TextFormatFlags Lf = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        void Txt(Graphics g, string s, Font f, Color c, float x, float y, float w, float h, int align = 0) { TextRenderer.DrawText(g, s, f, new Rectangle(D(x), D(y), D(w), D(h)), c, Lf | (align == 1 ? TextFormatFlags.HorizontalCenter : align == 2 ? TextFormatFlags.Right : 0)); }
        int TW(Graphics g, string s, Font f) { return (int)Math.Ceiling(TextRenderer.MeasureText(g, s, f, new Size(5000, 100), Lf).Width / S); }
        void Fill(Graphics g, Color c, float x, float y, float w, float h) { using (SolidBrush b = new SolidBrush(c)) g.FillRectangle(b, D(x), D(y), Math.Max(1, D(x + w) - D(x)), Math.Max(1, D(y + h) - D(y))); }
        void Box(Graphics g, Color c, Rectangle r) { using (Pen p = new Pen(c)) { Rectangle d = D(r); g.DrawRectangle(p, d.X, d.Y, d.Width - 1, d.Height - 1); } }
        void Btn(Graphics g, Rectangle r, string s, bool on, Action act)
        {
            bool h = hot == hits.Count; hits.Add(new KeyValuePair<Rectangle, Action>(r, act));
            if (on) Fill(g, cAcc, r.X, r.Y, r.Width, r.Height); else { if (h) Fill(g, cSel, r.X, r.Y, r.Width, r.Height); Box(g, h ? cAcc : cDimAcc, r); }
            Txt(g, s, on ? f9b : f9, on ? cBg : cAcc, r.X, r.Y, r.Width, r.Height, 1);
        }
        static double Nice(double v) { double p = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(v, 0.001)))); foreach (double k in new[] { 1, 2, 4, 6, 8, 10 }) if (v <= k * p) return k * p; return 10 * p; }

        void Draw(Graphics g)
        {
            hits.Clear();
            Txt(g, "// 磁盘专家", f16b, cAcc, 24, 12, 300, 32);
            string stt = watching ? "● 正在记录" : "○ 没有在记录（在 WatchCat 设置里开启）"; if (first > DateTime.MinValue) stt += "  ·  数据从 " + first.ToString("yyyy-MM-dd HH:mm") + " 开始";
            Txt(g, stt, f9, watching ? cOk : cWarn, W0 - 624, 16, 600, 24, 2);
            DrawCards(g); DrawTabs(g); DrawChart(g); DrawPrograms(g); DrawBursts(g);
            int y = H0 - 46;
            Btn(g, new Rectangle(24, y, 120, 30), "打开文字日志", false, OpenLog);
            Btn(g, new Rectangle(154, y, 120, 30), "打开数据文件夹", false, () => Open(st.Dir));
            Txt(g, "只记录、只提醒，不会结束任何程序。记录只存在这台电脑上。", f9, cGray, 292, y, 600, 30);
            Btn(g, new Rectangle(W0 - 124, y, 100, 30), "关闭", false, Close);
            DrawTip(g);
        }
        void DrawCards(Graphics g)
        {
            int n = Math.Max(1, Math.Min(4, disks.Count)), gap = 12, w = (W0 - 48 - gap * (n - 1)) / n;
            for (int i = 0; i < n && i < disks.Count; i++)
            {
                Disk d = disks[i]; int x = 24 + i * (w + gap); bool sel = d.Name == disk; Health h; health.TryGetValue(d.Name, out h);
                int lv = h == null ? -1 : h.MediaErrors > 0 || h.Spare <= h.SpareMin ? 2 : h.Used >= 80 || h.Critical != 0 ? 1 : 0; Color lc = lv < 0 ? cGray : lv == 2 ? cBad : lv == 1 ? cWarn : cOk;
                Rectangle r = new Rectangle(x, CardY, w, CardH); bool hh = hot == hits.Count; string name = d.Name;
                hits.Add(new KeyValuePair<Rectangle, Action>(r, () => { disk = name; pick = -1; Reload(); }));
                Fill(g, sel ? cSel : hh ? cPanel : cDeep, x, CardY, w, CardH); Fill(g, lc, x, CardY, 4, CardH); if (sel) Box(g, cAcc, r);
                string nm = d.Name.Replace("+", " / ") + " 盘"; Txt(g, nm, f11b, cText, x + 16, CardY + 8, 150, 24); int tw = TW(g, nm, f11b);
                Txt(g, d.Model + (d.System ? " · 系统盘" : ""), f9, cGray, x + 26 + tw, CardY + 9, w - tw - 38, 24);
                double[] t; totals.TryGetValue(d.Name, out t); t = t ?? new double[2];
                bool any = t[0] + t[1] > 0; string big = any ? Store.Size(t[0]) : "—"; Txt(g, big, f16b, cOk, x + 16, CardY + 34, 200, 32); int bw = TW(g, big, f16b);
                Txt(g, any ? "写入（" + RangeName[range] + "）   读取 " + Store.Size(t[1]) : "这段时间没有记录", f9, cGray, x + 26 + bw, CardY + 41, w - bw - 38, 22);
                if (h == null) { Txt(g, "这块硬盘读不到寿命信息", f9, cGray, x + 16, CardY + 72, w - 28, 20); continue; }
                string life = h.MediaErrors > 0 ? "出现过介质错误，请尽快备份" : h.Used >= 100 ? "已超过设计寿命，请保持备份" : h.Used >= 80 ? "快到设计寿命" : "健康";
                Txt(g, "寿命已用 " + h.Used + "%  ·  " + life, f9b, lc, x + 16, CardY + 70, w - 28, 20);
                Txt(g, "备用块 " + h.Spare + "%  ·  介质错误 " + h.MediaErrors + "  ·  " + h.TempC + "°C  ·  累计写入 " + h.WrittenTB.ToString("0.0") + " TB", f9, cGray, x + 16, CardY + 92, w - 28, 20);
            }
        }
        void DrawTabs(Graphics g)
        {
            for (int i = 0; i < 4; i++) { int k = i; Btn(g, new Rectangle(24 + i * 82, TabY, 76, 28), RangeName[i], range == i, () => { range = k; pick = -1; Reload(); }); }
            List<Bucket> on = bars.Where(b => b.Min > 0).ToList(); double sum = on.Sum(b => b.W), hrs = on.Sum(b => b.Min) / 60.0;
            string s = on.Count == 0 ? "这段时间还没有记录" : disk + " 盘记录了 " + hrs.ToString("0.#") + " 小时，写入 " + Store.Size(sum) + (hrs >= 1 ? "，折算每天约 " + Store.Size(sum / hrs * 24) : "");
            Txt(g, s, f9, cText, 370, TabY, W0 - 370 - 24, 28, 2);
        }
        void DrawChart(Graphics g)
        {
            Fill(g, cDeep, 24, ChartY, W0 - 48, ChartH); int top = ChartY + 16, h = ChartH - 46, bot = top + h; double mx = Math.Max(10, bars.Count == 0 ? 0 : bars.Max(b => b.W)), max = mx > 800 ? Nice(mx / 1024) * 1024 : Nice(mx);
            for (int i = 0; i <= 4; i++) { int y = bot - h * i / 4; Fill(g, i == 0 ? cDimAcc : Color.FromArgb(90, cDimAcc), PlotX, y, PlotW, 1); Txt(g, Store.Size(max * i / 4).Replace("0.0 MB", "0"), fNum, cGray, 26, y - 9, PlotX - 34, 18, 2); }
            double bw = PlotW / (double)Math.Max(1, bars.Count);
            for (int i = 0; i < bars.Count; i++)
            {
                Bucket b = bars[i]; float x = (float)(PlotX + i * bw), w = (float)Math.Max(1, bw - 1);
                if (i == pick) Fill(g, cSel, x, top, w, h); else if (i == hover) Fill(g, cPanel, x, top, w, h);
                if (b.Min == 0) { Fill(g, Color.FromArgb(120, cDimAcc), x, bot - 2, w, 2); continue; }   // 没有记录：底下一条暗线
                double bh = b.W / max * h; if (b.W > 0) Fill(g, b.Burst > 0 ? cWarn : cOk, x, (float)(bot - Math.Max(1, bh)), w, (float)Math.Max(1, bh));
            }
            int step = new[] { 18, 24, 24, 20 }[range];   // 时间刻度：3 小时 / 12 小时 / 1 天 / 5 天
            for (int i = 0; i < bars.Count; i++)
            {
                DateTime t = bars[i].From; bool mark = range == 0 ? t.Hour % 3 == 0 && t.Minute == 0 : range == 1 ? t.Hour % 12 == 0 && t.Minute == 0 : range == 2 ? t.Hour == 0 : t.Hour < 6 && (t.Date - new DateTime(2020, 1, 1)).Days % 5 == 0;
                if (!mark) continue; float x = (float)(PlotX + i * bw); Fill(g, cDimAcc, x, bot, 1, 5);
                Txt(g, t.ToString(range == 0 ? "HH:mm" : range == 1 ? "M-d HH:mm" : "M-d"), fNum, cGray, x - 45, bot + 7, 90, 18, 1);
            }
            Fill(g, cOk, W0 - 270, ChartY + 4, 8, 8); Txt(g, "平稳", f9, cGray, W0 - 258, ChartY - 1, 40, 18); Fill(g, cWarn, W0 - 214, ChartY + 4, 8, 8); Txt(g, "有突发（1 分钟超过 100 MB）", f9, cGray, W0 - 202, ChartY - 1, 176, 18);
            hits.Add(new KeyValuePair<Rectangle, Action>(new Rectangle(PlotX, top, PlotW, h), () => { pick = hover == pick ? -1 : hover; LoadLists(); cv.Invalidate(); }));
        }
        string When() { if (pick < 0) return RangeName[range]; DateTime a, b; Span(out a, out b); return a.ToString("M-d HH:mm") + " – " + b.ToString("HH:mm"); }
        void DrawPrograms(Graphics g)
        {
            int x = 24, w = (W0 - 60) / 2, h = H0 - 60 - ListY; Fill(g, cDeep, x, ListY, w, h);
            Txt(g, "哪些程序写的", f11b, cAcc, x + 14, ListY + 4, 120, 26); Txt(g, (hasHere ? disk + " 盘 · " : "") + When() + (hasHere ? "" : " · 所有硬盘合计"), f9, cGray, x + 130, ListY + 5, w - 144, 26);
            int cS = x + w - 104, cR = cS - 88, cH = hasHere ? cR - 96 : cR, y = ListY + 30;
            Txt(g, "程序", f9b, cGray, x + 14, y, 200, 22); if (hasHere) Txt(g, "写进 " + disk + " 盘", f9b, cOk, cH, y, 90, 22, 2); Txt(g, hasHere ? "所有硬盘" : "真实写盘", f9b, cGray, cR, y, 82, 22, 2); Txt(g, "程序自己报的", f9b, cGray, cS, y, 90, 22, 2); y += 24;
            if (progs.Count == 0) Txt(g, "这段时间没有程序数据", f9, cGray, x + 14, y, w - 28, 24);
            Func<ProgRow, double> val = p => hasHere ? p.Here : hasReal ? p.Real : p.Said; double top = Math.Max(1, progs.Count == 0 ? 1 : progs.Max(val));
            foreach (ProgRow p in progs.Skip(scrollP).Take(ListRows))
            {
                Fill(g, cSel, x + 8, y + 1, (float)Math.Max(1, val(p) / top * (w - 16)), RowH - 3);
                Txt(g, Store.Label(p.Name), f9, cText, x + 14, y, cH - x - 20, RowH - 2);
                if (hasHere) Txt(g, p.Here >= 0.1 ? Store.Size(p.Here) : "几乎没有", fNum, p.Here >= 0.1 ? cOk : cGray, cH, y, 90, RowH - 2, 2);
                Txt(g, p.Real < 0 ? "" : hasReal ? (p.Real >= 0.1 ? Store.Size(p.Real) : "几乎没有") : "—", fNum, hasReal && !hasHere && p.Real >= 0.1 ? cOk : cGray, cR, y, 82, RowH - 2, 2);
                Txt(g, p.Said < 0 ? "" : p.Said < 0.1 ? "—" : Store.Size(p.Said), fNum, cGray, cS, y, 90, RowH - 2, 2); y += RowH;
            }
            DateTime sa, sb; Span(out sa, out sb); if (first > sa) sa = first; bool warn = true; string note;
            if (!hasReal) note = "真实写盘量由“后台看门猫”每 10 分钟取一次，这段时间还没有";
            else if (!hasHere) note = "这段时间还没有分到每块盘的数据，显示的是所有硬盘合计";
            else if ((hereFrom - sa).TotalMinutes > 60) note = "写进 " + disk + " 盘的量从 " + hereFrom.ToString("M-d HH:mm") + " 才开始记录，不能和右边两列直接比较";
            else { warn = false; note = "写进 " + disk + " 盘的量按每次巡检的取样推算；“自己报的”不一定写进硬盘"; }
            Txt(g, note, f9, warn ? cWarn : cGray, x + 14, H0 - 60 - 24, w - 28, 22);
        }
        void DrawBursts(Graphics g)
        {
            int w = (W0 - 60) / 2, x = 36 + w, h = H0 - 60 - ListY; Fill(g, cDeep, x, ListY, w, h);
            Txt(g, "为什么突然变多", f11b, cAcc, x + 14, ListY + 4, 130, 26); Txt(g, disk + " 盘 · " + When() + " · 原因是按文件夹和程序推断的", f9, cGray, x + 146, ListY + 5, w - 160, 26); int y = ListY + 34;
            if (bursts.Count == 0) { Txt(g, "这段时间没有突发写入，很平稳。", f9, cOk, x + 14, y, w - 28, 24); return; }
            foreach (BurstRow b in bursts.Skip(scrollB).Take(BurstRows))
            {
                Fill(g, cPanel, x + 8, y, w - 16, BurstH - 4); Fill(g, b.MB >= 1024 ? cWarn : cDimAcc, x + 8, y, 3, BurstH - 4);
                Txt(g, b.T.ToString(range == 0 ? "HH:mm" : "M-d HH:mm"), fNum, cGray, x + 18, y + 1, 84, 20); Txt(g, b.Why + (b.N > 1 ? "（持续 " + b.N + " 分钟）" : ""), f9b, cText, x + (range == 0 ? 64 : 106), y + 1, w - (range == 0 ? 160 : 202), 20); Txt(g, Store.Size(b.MB), fNum, cWarn, x + w - 100, y + 1, 84, 20, 2);
                Txt(g, b.Progs.Length > 0 ? "当时写得多的：" + b.Progs : b.Dirs, f9, cGray, x + 18, y + 20, w - 34, 18); y += BurstH;
            }
        }
        void DrawTip(Graphics g)
        {
            if (hover < 0 || hover >= bars.Count) return; Bucket b = bars[hover]; DateTime e = b.From.AddMinutes(BucketMin[range]);
            List<string> l = new List<string> { b.From.ToString("M-d HH:mm") + " – " + e.ToString("HH:mm") };
            if (b.Min == 0) l.Add("没有记录"); else { l.Add("写入 " + Store.Size(b.W) + "   读取 " + Store.Size(b.R)); if (b.Why != null) l.Add("最大一次突发 " + Store.Size(b.Burst) + "：" + b.Why); l.Add(hover == pick ? "再点一下取消选中" : "点一下只看这段时间"); }
            int w = l.Max(s => TW(g, s, f9)) + 24, h = l.Count * 20 + 12, x = (int)(PlotX + hover * (double)PlotW / bars.Count) + 14; if (x + w > W0 - 24) x -= w + 24; int y = ChartY + 22;
            Fill(g, cBg, x, y, w, h); Box(g, cAcc, new Rectangle(x, y, w, h));
            for (int i = 0; i < l.Count; i++) Txt(g, l[i], i == 0 ? f9b : f9, i == 0 ? cAcc : i == l.Count - 1 && b.Min > 0 ? cGray : cText, x + 12, y + 6 + i * 20, w - 16, 20);
        }

        public void Snap(string file, int r, int k, string dk)
        {
            if (dk != null) disk = dk;
            range = r; StartPosition = FormStartPosition.Manual; Location = new Point(-5000, -5000); ShowInTaskbar = false; Show(); Reload();
            if (k >= 0) { pick = hover = k; LoadLists(); }
            Application.DoEvents();
            using (Bitmap b = new Bitmap(cv.Width, cv.Height)) { Stopwatch sw = Stopwatch.StartNew(); cv.DrawToBitmap(b, new Rectangle(Point.Empty, cv.Size)); b.Save(file); }
        }
    }
}
