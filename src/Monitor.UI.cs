// 界面：赛博朋克风格（红黑底 + 荧光蓝 + 珊瑚红边框）。所有画笔 / 画刷 / 字体只创建一次，关闭时释放
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WatchDog
{
    class CardData
    {
        public string Code, Tag, Title, Mode, Value = "--", Badge = "...", Sub = "", Extra = "";
        public int Level = -1; public double Pct = -1;
        public List<KeyValuePair<string, double>> Top = new List<KeyValuePair<string, double>>();   // 内存卡片右侧：占用最多的程序
    }
    class Line { public long[] T; public double[] V; public int Level; public string Name; public PointF? LastPt; public bool Right; }   // Right = 用右侧 0–100% 刻度
    class ChartData { public string Title = "", Unit = "", Note = "", Msg; public double FixedMax; public bool Zero; public List<Line> Lines = new List<Line>(); }

    partial class Monitor : Form
    {
        // ---------- 主题（颜色在 Monitor.Theme.cs，变量名沿用"来生"主题时的叫法：cCyan = 正常色，cRedDim = 暗强调色）----------
        static Color LevelColor(int l) { return l == 0 ? cCyan : l == 1 ? cYellow : l == 2 ? cRed : cGray; }
        static int Lx(int l) { return l == -1 ? 3 : Math.Max(0, Math.Min(2, l)); }   // 等级 -> 数组下标

        Font fCN, fCNb, fCNbig, fTagB, fNum, fNumBig, fNumS, fHead, fSmall, fMono;
        SolidBrush bBigRow, bBg, bPanel, bRowA, bRowB, bDim, bSel, bRow2, bRow1, bDimLine, bAcc, bDeep, bCyanDim, bRed;
        Brush bHaz;
        Pen pAcc, pAccDim, pCyan, pScan, pGrid, pCyanThin, pCyanDash, pPulse, pPulseGlow;
        SolidBrush[] bLv = new SolidBrush[4], bFill = new SolidBrush[4];
        Pen[] pGlow = new Pen[4], pCore = new Pen[4];
        List<IDisposable> gdi = new List<IDisposable>();

        const TextFormatFlags tfL = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        const TextFormatFlags tfR = TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        const TextFormatFlags tfC = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        const TextFormatFlags tfW = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        T Keep<T>(T o) where T : IDisposable { gdi.Add(o); return o; }

        // 字体只建一次；画刷和画笔跟着主题，切换主题时重建
        void CreateTheme()
        {
            if (fCN == null)
            {
                fCN = Keep(Dpi.F("Microsoft YaHei UI", 9)); fCNb = Keep(Dpi.F("Microsoft YaHei UI", 9, FontStyle.Bold));
                fCNbig = Keep(Dpi.F("Microsoft YaHei UI", 12, FontStyle.Bold)); fTagB = Keep(Dpi.F("Bahnschrift SemiBold SemiConden", 10));
                fNum = Keep(Dpi.F("Bahnschrift SemiBold", 20)); fNumBig = Keep(Dpi.F("Bahnschrift SemiBold", 26)); fNumS = Keep(Dpi.F("Bahnschrift SemiBold", 17));
                fHead = Keep(Dpi.F("Bahnschrift SemiBold", 18)); fSmall = Keep(Dpi.F("Bahnschrift", 8.5f)); fMono = Keep(Dpi.F("Consolas", 8.5f));
            }
            bDeep = Keep(new SolidBrush(cDeep)); bCyanDim = Keep(new SolidBrush(Color.FromArgb(38, cCyan))); bRed = Keep(new SolidBrush(cRed));
            bHaz = Keep(new HatchBrush(HatchStyle.WideUpwardDiagonal, cHaz, cBg));   // 警示条
            pCyanThin = Keep(new Pen(cCyan, 1)); pCyanDash = Keep(new Pen(Color.FromArgb(110, cCyan), 1)); pCyanDash.DashStyle = DashStyle.Dash;
            pPulse = Keep(new Pen(cCyan, 1.5f)); pPulseGlow = Keep(new Pen(Color.FromArgb(60, cCyan), 5)); pPulseGlow.LineJoin = LineJoin.Round;
            bBg = Keep(new SolidBrush(cBg)); bPanel = Keep(new SolidBrush(cPanel)); bRowA = Keep(new SolidBrush(cRowA)); bRowB = Keep(new SolidBrush(cRowB));
            bDim = Keep(new SolidBrush(cDim)); bSel = Keep(new SolidBrush(cSel)); bRow2 = Keep(new SolidBrush(cRow2));
            bRow1 = Keep(new SolidBrush(cRow1)); bDimLine = Keep(new SolidBrush(cRedDim)); bAcc = Keep(new SolidBrush(cAccent));
            pAcc = Keep(new Pen(cAccent, 1)); pAccDim = Keep(new Pen(cRedDim, 1)); pCyan = Keep(new Pen(cCyan, 2));
            bBigRow = Keep(new SolidBrush(Mix(cRowA, cBig, 0.16)));   // "占用大"那一行的底色：淡淡的橙
            pScan = Keep(new Pen(Color.FromArgb(12, cAccent), 1)); pGrid = Keep(new Pen(Color.FromArgb(150, cRedDim), 1));
            int[] lv = { 0, 1, 2, -1 };
            foreach (int l in lv)
            {
                Color c = LevelColor(l); int i = Lx(l);
                bLv[i] = Keep(new SolidBrush(c));
                pGlow[i] = Keep(new Pen(Color.FromArgb(60, c), 7)); pGlow[i].LineJoin = LineJoin.Round;
                pCore[i] = Keep(new Pen(c, 2));
                bFill[i] = Keep(new SolidBrush(Color.FromArgb(28, c)));
            }
        }

        // 文字：坐标是逻辑像素。TextRenderer 不认 Graphics 的缩放，所以这里自己把框换算成真实像素
        static void Txt(Graphics g, string s, Font f, Color c, float x, float y, float w, float h, TextFormatFlags flags = tfL)
        {
            float k = Dpi.S;
            Rectangle dev = new Rectangle((int)(x * k), (int)(y * k), (int)(w * k), (int)(h * k));
            if (Marquee.TryDraw(g, s, f, c, dev, new RectangleF(x, y, w, h), flags)) return;   // 显示不全、鼠标停在上面：滚动
            TextRenderer.DrawText(g, s ?? "", f, dev, c, flags);
        }
        static int TxtW(Graphics g, string s, Font f) { return Meas(g, s, f, new Size(2000, 100), tfL).Width; }
        // 量文字大小：框和结果都是逻辑像素
        static Size Meas(Graphics g, string s, Font f, Size box, TextFormatFlags flags)
        {
            Size m = g != null ? TextRenderer.MeasureText(g, s, f, new Size(Dpi.D(box.Width), Dpi.D(box.Height)), flags) : TextRenderer.MeasureText(s, f, new Size(Dpi.D(box.Width), Dpi.D(box.Height)), flags);
            return new Size((int)Math.Ceiling(m.Width / Dpi.S), (int)Math.Ceiling(m.Height / Dpi.S));
        }
        static int MeasW(string s, Font f) { return Meas(null, s, f, new Size(2000, 100), tfL).Width; }

        // 切角多边形（右上大切角，左下小切角）
        static PointF[] CutPoly(float x, float y, float w, float h, float c)
        {
            return new[] { new PointF(x, y), new PointF(x + w - c, y), new PointF(x + w, y + c), new PointF(x + w, y + h), new PointF(x + c / 2, y + h), new PointF(x, y + h - c / 2) };
        }
        void Scanlines(Graphics g, int w, int h) { for (int y = 2; y < h; y += 3) g.DrawLine(pScan, 0, y, w, y); }
        // 面板外框：底色 + 扫描线 + 切角框 + 标题。active = 荧光蓝边框（表示下方走势图正在显示它）
        void Frame(Graphics g, int w, int h, string tag, string title, bool active)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillRectangle(bBg, 0, 0, w, h);
            PointF[] poly = CutPoly(1, 1, w - 2.5f, h - 2.5f, 16);
            g.FillPolygon(bPanel, poly);
            Scanlines(g, w, h);
            g.DrawPolygon(active ? pCyan : pAcc, poly);
            g.FillRectangle(active ? bLv[0] : bAcc, 0, 0, 46, 4);
            Deco(g, w, h);
            if (tag != null)
            {
                Txt(g, "// " + tag, fTagB, cAccent, 12, 8, 160, 22);
                Txt(g, title, fCNb, cGray, 18 + TxtW(g, "// " + tag, fTagB), 8, 160, 22);
            }
        }

        // 赛博朋克小装饰：左侧导轨、右下角荧光蓝角标、底边刻度
        void Deco(Graphics g, int w, int h)
        {
            g.FillRectangle(bAcc, 3, 34, 2, 22);
            g.FillRectangle(bDimLine, 3, 60, 2, 6); g.FillRectangle(bDimLine, 3, 70, 2, 3);
            g.DrawLine(pCyanThin, w - 7, h - 18, w - 7, h - 7); g.DrawLine(pCyanThin, w - 7, h - 7, w - 18, h - 7);
            for (int i = 0; i < 4; i++) g.FillRectangle(bDimLine, 18 + i * 7, h - 6, 4, 2);
        }
        // 平行四边形标签（徽章）
        void Badge(Graphics g, string text, int li, int x, int y, int w, int h)
        {
            g.FillPolygon(bLv[li], new[] { new PointF(x + 8, y), new PointF(x + w, y), new PointF(x + w - 8, y + h), new PointF(x, y + h) });
            Txt(g, text, fCNb, cBg, x, y, w, h, tfC);
        }

        // ---------- 控件 ----------
        BufferedPanel header, cards, diag, detail, actions, chart, status;
        Panel side;
        BufferedPanel cardMem, cardCpu, cardDisk, cardKernel;
        BufferedPanel[] cardList;
        CardData dog = new CardData { Tag = "WATCHCAT", Title = "看门猫", Mode = "dog" };   // 画在体检结论的上半部分
        const int DogY = 34, DogH = 88;
        BufferedListView lv, lvG;      // lvG：上面的"重点监控"小列表（看门猫专项修复在管的程序）
        Panel watchBox; BufferedPanel watchHead, watchSplit; int watchHdrH = 26, watchRowH = 28;
        int watchPref = -1, watchShown;   // 用户拖出来的行数（-1 = 还没读设置）；现在实际显示几行
        bool splitDrag, splitHot; int splitY, splitRows;
        int WatchRowsShown() { return watchShown; }
        Dictionary<int, Bitmap> shieldBmp = new Dictionary<int, Bitmap>();
        ImageList rowH;
        ContextMenuStrip menu, trayMenu;
        ToolStripMenuItem menuWizard, menuReport;
        ToolStripMenuItem menuFix, menuWatch, menuWatchA, menuUnwatch, menuSnooze, menuNormal, menuRestore, menuNote, menuCapture, menuIncident, menuAnalyze;
        Button btnPrimary, btnKill, btnOpen, btnAnalyze, btnCapture, btnReport;
        NotifyIcon tray;
        Timer timer, showTimer;
        Icon formIcon;

        string selected, chartMode, chartRange, sortMode = "issue";
        bool updating, reallyExit, trayTipShown;
        FormWindowState lastState = FormWindowState.Normal;
        List<object[]> issueRects = new List<object[]>();   // [y0, y1, target, key, title, bx1, bx2]
        List<object[]> rangeRects = new List<object[]>();   // [x0, x1, key]
        List<object[]> metricRects = new List<object[]>();  // [x0, x1, mem|cpu|io]
        string procMetric = "mem";
        bool memPct;                                         // 整机内存走势上是否显示黄色百分比线                           // 选中程序时走势图看哪一项
        static readonly string[][] ProcMetrics = { new[] { "mem", "内存" }, new[] { "cpu", "CPU" }, new[] { "io", "读写" }, new[] { "hnd", "句柄" }, new[] { "gui", "GDI" } };
        string kernelMetric = "pool";                        // 内核走势图看内存池还是句柄总数
        static readonly string[][] KernelMetrics = { new[] { "pool", "内存池" }, new[] { "total", "句柄" }, new[] { "detail", "明细" } };

        // 走势图可选的时间范围（小时）。默认近 30 分钟
        static readonly string[] RangeKeys = { "30m", "1h", "3h", "12h", "24h", "7d" };
        static readonly Dictionary<string, double> RangeHours = new Dictionary<string, double> { { "30m", 0.5 }, { "1h", 1 }, { "3h", 3 }, { "12h", 12 }, { "24h", 24 }, { "7d", 168 } };
        static readonly Dictionary<string, string> RangeLabel = new Dictionary<string, string> { { "30m", "30 分钟" }, { "1h", "1 小时" }, { "3h", "3 小时" }, { "12h", "12 小时" }, { "24h", "24 小时" }, { "7d", "7 天" } };
        const int ColCount = 8;   // 程序（两行 + 内存占用条）、标记（监控十字 / 节能叶子）、稳定性、内存、CPU、读写、24 小时走势、稳定性、判断（两行）
        static readonly int[] RightCols = { 3, 4, 5 };
        static readonly Dictionary<string, int> SortCol = new Dictionary<string, int> { { "mem", 3 }, { "cpu", 4 }, { "io", 5 }, { "hnd", -1 }, { "gui", -1 }, { "issue", 2 } };

        void BuildUI()
        {
            Text = "WATCHCAT // 内存 · CPU · 磁盘 监控";
            // 默认尺寸 = 最小尺寸 = 1470 × 1072（逻辑像素，2K 屏上的标准显示尺寸，所有信息都放得全），按缩放比例换算（4K 屏 150% 时 → 2205 × 1608）
            // 屏幕放不下（1080p 屏 100% 只有约 1920 × 1032，125% 约 1536 × 826）就以屏幕可用区域为准，布局自己压缩，信息仍然完整
            Size minS = MinWindowSize(Screen.PrimaryScreen.WorkingArea);
            Size = minS; MinimumSize = minS;
            StartPosition = FormStartPosition.CenterScreen;
            Font = fCN; BackColor = cBg; ForeColor = cText;
            try { formIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); Icon = formIcon; } catch { }
            // 标题栏左上角保留原来的字母 W 小图标；任务栏 / Alt+Tab / 托盘用像素猫 logo（exe 图标）
            EventHandler capIcon = delegate
            {
                if (capIconH == IntPtr.Zero) capIconH = LetterIcon(SystemInformation.SmallIconSize.Width);
                if (capIconH != IntPtr.Zero) Native.SendMessage(Handle, 0x80, IntPtr.Zero, capIconH);   // WM_SETICON, ICON_SMALL
            };
            HandleCreated += capIcon; Shown += capIcon;

            // 顶部标题条
            header = new BufferedPanel(); header.Dock = DockStyle.Top; header.Height = Dpi.D(50);
            header.Paint += PaintHeader;
            header.MouseMove += delegate(object s, MouseEventArgs e)
            {
                string hit = LinkAt(e.Location);
                if (hit != hoverLink) { hoverLink = hit; header.Cursor = hit != null ? Cursors.Hand : Cursors.Default; header.Invalidate(); }
            };
            header.MouseLeave += delegate { if (hoverLink != null) { hoverLink = null; header.Cursor = Cursors.Default; header.Invalidate(); } };
            header.MouseClick += delegate(object s, MouseEventArgs e) { string url = LinkAt(e.Location); if (url != null) StartShell(url, ""); };

            // 四张卡片（点击切换下方走势图）：内存最宽，CPU、磁盘、内核平分剩下的
            cards = new BufferedPanel(); cards.Dock = DockStyle.Top; cards.Height = Dpi.D(136); cards.BackColor = cBg;
            cardMem = NewCard("MEMORY", "内存", "MEM-01 // 0x4D45", "mem");
            cardCpu = NewCard("CPU", "处理器", "CPU-02 // 0x4350", "cpu");
            cardDisk = NewCard("DISK", "磁盘", "DSK-03 // 0x4453", "disk");
            cardKernel = NewCard("KERNEL", "内核", "KRN-06 // 0x4B52", "kernel");
            cardList = new[] { cardMem, cardCpu, cardDisk, cardKernel };
            cards.Resize += delegate
            {
                int gap = Dpi.D(12), ch = Dpi.D(136), all = cards.ClientSize.Width - 3 * gap, wm = (int)(all * 0.4), ws = (all - wm) / 3;
                cardMem.SetBounds(0, 0, wm, ch);
                cardCpu.SetBounds(wm + gap, 0, ws, ch);
                cardDisk.SetBounds(wm + 2 * gap + ws, 0, ws, ch);
                cardKernel.SetBounds(wm + 3 * gap + 2 * ws, 0, cards.ClientSize.Width - (wm + 3 * gap + 2 * ws), ch);
            };

            // 右侧栏（从标题条一直到底）：当前用户 / 体检结论（含看门猫，按内容定高度）/ 选中程序（占剩下的）/ 操作。不会出现滚动条
            side = new Panel(); side.Dock = DockStyle.Right; side.Width = Dpi.D(372); side.BackColor = cBg; side.Padding = new Padding(0, 0, Dpi.D(12), 0);
            BuildProfile();
            diag = new BufferedPanel(); diag.Dock = DockStyle.Top; diag.Height = Dpi.D(300); diag.Cursor = Cursors.Hand;
            diag.Paint += PaintDiag; diag.MouseClick += DiagClick;
            detail = new BufferedPanel(); detail.Dock = DockStyle.Fill;
            detail.Paint += PaintDetail;
            // 没选程序时下面列出占用最多的几个程序，点一下就选中它
            detail.MouseClick += (sd, me) => { foreach (KeyValuePair<Rectangle, string> kv in detailPicks) if (kv.Key.Contains(me.Location)) { SelectTarget(kv.Value); return; } };
            detail.MouseMove += (sd, me) => { Cursor c = detailPicks.Any(kv => kv.Key.Contains(me.Location)) ? Cursors.Hand : Cursors.Default; if (detail.Cursor != c) detail.Cursor = c; };
            detail.Resize += delegate { LayoutDetailButtons(); };
            actions = new BufferedPanel(); actions.Dock = DockStyle.Bottom; actions.Height = Dpi.D(236);   // 画法见 Monitor.ActionsPanel.cs
            side.Controls.Add(detail);
            side.Controls.Add(Spacer(10));
            side.Controls.Add(diag);
            side.Controls.Add(Spacer(10));
            side.Controls.Add(profile);
            side.Controls.Add(Spacer(10, DockStyle.Bottom));
            side.Controls.Add(actions);
            side.Resize += delegate { LayoutSide(); };
            // 窗口很宽时右侧栏跟着变宽一点（372 → 最多 440），系统名、动作说明这类长文字少被截断
            Resize += delegate
            {
                if (WindowState == FormWindowState.Minimized) return;
                int want = Math.Max(Dpi.D(372), Math.Min(Dpi.D(440), ClientSize.Width * 21 / 100)); if (side.Width != want) side.Width = want;
                // 窗口矮（1080p 屏、125% 缩放）时走势图从 210 降到最低 140，把高度留给下面两个列表
                FitChart();
            };

            // 主区域：卡片 + 走势图 + 程序列表
            Panel main = new Panel(); main.Dock = DockStyle.Fill; main.BackColor = cBg; main.Padding = new Padding(Dpi.D(12), 0, Dpi.D(12), 0);
            BuildList();
            SetupWatchFold();
            chart = new BufferedPanel(); chart.Dock = DockStyle.Top; chart.Height = Dpi.D(210);   // 走势图在列表上方
            chart.Paint += PaintChart; chart.MouseClick += ChartClick;
            main.Controls.Add(lv);
            main.Controls.Add(watchBox);
            main.Controls.Add(Spacer(8));
            BuildPoolBox(main);
            main.Controls.Add(chart);
            main.Controls.Add(Spacer(10));
            main.Controls.Add(cards);
            lv.BringToFront();

            // 底部状态栏
            status = new BufferedPanel(); status.Dock = DockStyle.Bottom; status.Height = Dpi.D(28);
            status.Paint += PaintStatus;

            Controls.Add(main);
            Controls.Add(side);
            Controls.Add(Spacer(8));
            Controls.Add(header);
            Controls.Add(status);
            main.BringToFront();

            BuildMenu();
            BuildButtons();

            // 深色标题栏（Windows 11）
            HandleCreated += delegate
            {
                ThemeTitleBar(Handle);   // 标题栏底色 = 主题底色，标题文字和窗口边框 = 强调色
            };
        }

        static readonly string[][] Links = { new[] { "YIFANOVO.COM", "https://yifanovo.com" }, new[] { "WATCHCAT.YIFANOVO.COM", "https://watchcat.yifanovo.com" } };
        List<object[]> linkRects = new List<object[]>();   // [x0, x1, url]
        string hoverLink;
        string LinkAt(Point p)
        {
            if (p.Y < 12 || p.Y > 36) return null;
            foreach (object[] r in linkRects) if (p.X >= (int)r[0] && p.X < (int)r[1]) return (string)r[2];
            return null;
        }
        Panel Spacer(int h, DockStyle dock = DockStyle.Top) { Panel p = new Panel(); p.Dock = dock; p.Height = Dpi.D(h); p.BackColor = cBg; return p; }

        // ---------- 标题条 ----------
        // 标题栏用的字母 W 小图标：红黑底、珊瑚红切角框、荧光蓝 W（和最早的程序图标一样）
        IntPtr capIconH;
        static IntPtr LetterIcon(int s)
        {
            using (Bitmap b = new Bitmap(s, s))
            {
                using (Graphics g = Graphics.FromImage(b))
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(32, 13, 17)))
                using (Pen pen = new Pen(Color.FromArgb(255, 95, 87), Math.Max(1f, s * 0.05f)))
                using (SolidBrush cyan = new SolidBrush(Color.FromArgb(94, 246, 255)))
                using (SolidBrush red = new SolidBrush(Color.FromArgb(255, 40, 60)))
                using (Font f = new Font("Bahnschrift SemiBold", s * 0.52f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    float c = s * 0.22f, m = Math.Max(1f, s * 0.04f);
                    PointF[] pts = { new PointF(m, m), new PointF(s - m - c, m), new PointF(s - m, m + c), new PointF(s - m, s - m), new PointF(m + c / 2, s - m), new PointF(m, s - m - c / 2) };
                    g.FillPolygon(bg, pts); g.DrawPolygon(pen, pts);
                    g.DrawString("W", f, cyan, new RectangleF(0, s * 0.02f, s, s), fmt);
                    if (s >= 32) { float d = s * 0.12f; g.FillRectangle(red, s * 0.14f, s * 0.14f, d, d); }
                }
                try { return b.GetHicon(); } catch { return IntPtr.Zero; }
            }
        }
        // WatchCat 像素 logo：48×48 的像素格，编译时从 assets\mascot\watchcat-logo-1536.png 取出来嵌在 exe 里
        Bitmap logo;
        static Bitmap LoadLogo()
        {
            try
            {
                using (Stream st = typeof(Monitor).Assembly.GetManifestResourceStream("WatchCat.logo48.png"))
                    if (st != null) using (Bitmap b = new Bitmap(st)) return new Bitmap(b);
            }
            catch { }
            return new Bitmap(48, 48);
        }
        void PaintHeader(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics; int w = header.LW, h = header.LH;
            g.FillRectangle(bBg, 0, 0, w, h);
            Scanlines(g, w, h);
            // 像素猫 logo：按整倍数放大（不糊），48 像素格里猫脸大约占中间 40 × 33
            if (logo == null) logo = LoadLogo();
            InterpolationMode im = g.InterpolationMode; PixelOffsetMode pm = g.PixelOffsetMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(logo, new Rectangle(4, 1, 48, 48));
            g.InterpolationMode = im; g.PixelOffsetMode = pm;
            // 标题：红色错位的"故障"重影 + 荧光蓝本体
            const int tx = 56, dx = tx - 16;   // logo 占的宽度，后面的东西整体右移
            if (tick % 6 == 3) Txt(g, "WATCHCAT", fHead, cRed, tx + 3, 8, 200, 34);
            else Txt(g, "WATCHCAT", fHead, cRedDim, tx + 2, 7, 200, 34);
            Txt(g, "WATCHCAT", fHead, cCyan, tx, 6, 200, 34);
            Txt(g, "// Which dream is your want", fTagB, cAccent, 152 + dx, 6, 260, 34);
            // 条形码 + 信号格（条形码每次刷新变一点，像在传数据）。窗口窄（< 1500，比如 1080p 屏 125% 缩放）时省掉，链接往左挪
            bool deco = w >= 1500;
            int bx = 420 + dx; uint seed = (uint)(tick * 2654435761u);
            if (deco) {
            for (int i = 0; i < 26; i++)
            {
                seed = seed * 1103515245u + 12345u; int bw = 1 + (int)((seed >> 16) % 3);
                if (bx + bw > 520 + dx) break;
                g.FillRectangle(i % 5 == 0 ? bAcc : bDimLine, bx, 12, bw, 24); bx += bw + 2;
            }
            Txt(g, string.Format("0x{0:X4}", (seed >> 8) & 0xFFFF), fMono, cRedDim, 420 + dx, 36, 100, 12);
            int[] sig = { 6, 10, 14, 18, 22 };
            int lit = 3 + tick % 3;
            for (int i = 0; i < sig.Length; i++) g.FillRectangle(i < lit ? bLv[0] : bDim, 534 + dx + i * 7, 36 - sig[i], 4, sig[i]);
            }
            string selfTxt = string.Format("本窗口 {0:N0} MB · CPU {1:N1}%", selfMB, selfCpu);
            // 两个跳转链接：个人主页 / 软件主页
            int lx = (deco ? 596 : 420) + dx; List<object[]> lr = new List<object[]>();
            foreach (string[] k in Links)
            {
                int lw = TxtW(g, k[0], fTagB) + 30;
                bool hot = hoverLink == k[1];
                g.FillPolygon(hot ? bLv[0] : bDeep, new[] { new PointF(lx + 6, 12), new PointF(lx + lw, 12), new PointF(lx + lw - 6, 36), new PointF(lx, 36) });
                g.DrawPolygon(hot ? pCyanThin : pAcc, new[] { new PointF(lx + 6, 12), new PointF(lx + lw, 12), new PointF(lx + lw - 6, 36), new PointF(lx, 36) });
                Txt(g, "↗", fCN, hot ? cBg : cAccent, lx + 9, 12, 14, 24);
                Txt(g, k[0], fTagB, hot ? cBg : cCyan, lx + 22, 12, lw - 24, 24);
                lr.Add(new object[] { lx, lx + lw, k[1] }); lx += lw + 8;
            }
            linkRects = lr;
            int rx = w - 262, rw = Math.Max(120, rx - lx - 10);
            Txt(g, "SELF // 自身占用", fSmall, cRedDim, rx - rw, 6, rw - 4, 16, tfR);
            Txt(g, selfTxt, fCN, cCyan, rx - rw, 22, rw - 4, 18, tfR);
            g.FillRectangle(bDimLine, rx + 4, 12, 1, 26);
            g.FillRectangle(tick % 2 == 0 ? bLv[2] : bPanel, w - 250, 17, 8, 8);
            Txt(g, "LIVE  " + DateTime.Now.ToString("HH:mm"), fTagB, cCyan, w - 234, 6, 90, 28);
            Txt(g, "SYS.MON v8 // 0x5744", fSmall, cRedDim, w - 200, 6, 186, 28, tfR);
            g.FillRectangle(bAcc, 0, h - 3, w, 1);
            g.FillPolygon(bAcc, new[] { new PointF(0, h - 6), new PointF(220, h - 6), new PointF(226, h - 2), new PointF(0, h - 2) });
            g.FillRectangle(bHaz, w - 140, h - 7, 128, 4);
        }

        // ---------- 卡片 ----------
        BufferedPanel NewCard(string tag, string title, string code, string mode)
        {
            BufferedPanel p = new BufferedPanel(); p.Cursor = Cursors.Hand;
            CardData d = new CardData(); d.Code = code; d.Tag = tag; d.Title = title; d.Mode = mode;
            p.Tag = d;
            p.Paint += PaintCard;
            p.Click += delegate { SetChartMode(d.Mode); };
            cards.Controls.Add(p);
            return p;
        }
        void PaintCard(object s, PaintEventArgs e)
        {
            BufferedPanel p = (BufferedPanel)s; CardData d = (CardData)p.Tag;
            Graphics g = e.Graphics; int w = p.LW, h = p.LH;
            bool active = chartMode == d.Mode;
            Frame(g, w, h, d.Tag, d.Title, active);
            int li = Lx(d.Level);
            bool big = d.Mode == "mem";
            Txt(g, active ? "▼ 走势显示中" : d.Code, fSmall, active ? cCyan : cRedDim, w - 160, h - 17, 148, 14, tfR);
            if (!string.IsNullOrEmpty(d.Badge)) { int bwid = big ? 104 : w < 230 ? 72 : 84; Badge(g, d.Badge, li, w - bwid - 14, 10, bwid, 22); }
            // 大卡片（内存）：左边数值 + 进度条，右边"占用最多"。窗口窄时数值换小一号字
            int lw = big ? (int)(w * 0.54) : w;
            bool bigNum = big && lw >= 215;
            Txt(g, d.Value, bigNum ? fNumBig : fNumS, cCyan, 10, bigNum ? 30 : 36, lw - 20, bigNum ? 44 : 32);
            if (d.Pct >= 0)
            {
                int n = big ? 30 : 16; float gap = 3, bw = (lw - 24 - gap * (n - 1)) / n;
                int on = (int)Math.Round(n * Math.Min(100, d.Pct) / 100);
                for (int i = 0; i < n; i++) g.FillRectangle(i < on ? bLv[li] : bDim, 12 + i * (bw + gap), 76, bw, 8);
            }
            else if (d.Mode == "kernel" && leakShown.Length > 0) Txt(g, leakShown, fCNb, LevelColor(LeakLevel(leakMB)), 12, 70, lw - 24, 18);
            Txt(g, d.Sub, fCN, cGray, 12, 90, lw - 24, 20);
            if (d.Extra.Length > 0) Txt(g, d.Extra, fCN, cGray, 12, 108, lw - 24, 18);
            if (big && d.Top.Count > 0)
            {
                int x0 = lw + 4, tw = w - x0 - 16;
                g.FillRectangle(bDimLine, lw - 6, 40, 1, 72);
                Txt(g, "TOP // 占用最多", fSmall, cAccent, x0, 38, tw, 14);
                double max = Math.Max(1, d.Top.Max(t => t.Value));
                for (int i = 0; i < d.Top.Count && i < 3; i++)
                {
                    int y = 56 + i * 20;
                    g.FillRectangle(bCyanDim, x0, y + 2, (float)(tw * d.Top[i].Value / max), 15);
                    g.FillRectangle(bLv[0], x0, y + 2, 2, 15);
                    Txt(g, d.Top[i].Key, fCNb, cText, x0 + 8, y, tw - 80, 19);
                    Txt(g, string.Format("{0:N0} MB", d.Top[i].Value), fTagB, cCyan, x0 + tw - 84, y, 80, 19, tfR);
                }
            }
        }
        // 只在内容真的变了时重绘
        static bool SetData(CardData d, string value, string badge, int level, string sub, double pct)
        {
            if (d.Value == value && d.Badge == badge && d.Level == level && d.Sub == sub && (int)d.Pct == (int)pct) return false;
            d.Value = value; d.Badge = badge; d.Level = level; d.Sub = sub; d.Pct = pct;
            return true;
        }
        void SetCard(BufferedPanel card, string value, string badge, int level, string sub, double pct)
        {
            if (SetData((CardData)card.Tag, value, badge, level, sub, pct)) card.Invalidate();
        }
        void SetMemExtra(string extra, List<KeyValuePair<string, double>> top)
        {
            CardData d = (CardData)cardMem.Tag;
            string a = string.Join("|", d.Top.Select(t => t.Key + ((int)t.Value))), b = string.Join("|", top.Select(t => t.Key + ((int)t.Value)));
            if (a == b && d.Extra == extra) return;
            d.Top = top; d.Extra = extra; cardMem.Invalidate();
        }
        void SetCardExtra(BufferedPanel card, string extra)
        {
            CardData d = (CardData)card.Tag;
            if (d.Extra != extra) { d.Extra = extra; card.Invalidate(); }
        }
        void SetDog(string value, string badge, int level, string sub, double pct)
        {
            if (SetData(dog, value, badge, level, sub, pct)) diag.InvalidateL(new Rectangle(0, DogY, diag.LW, DogH));
        }
        // 打开窗口（启动、从托盘叫出来）时回到默认视图：不选程序，走势图显示整机内存占用
        void ResetView()
        {
            if (selected == null && chartMode == "mem") return;
            selected = null;
            updating = true;
            try { foreach (BufferedListView l in new[] { lvG, lv }) foreach (ListViewItem x in l.SelectedItems.Cast<ListViewItem>().ToList()) { x.Selected = false; l.Invalidate(x.Bounds); } }
            finally { updating = false; }
            UpdateDetailButtons(); SetChartMode("mem"); detail.Invalidate();
        }
        void SetChartMode(string mode)
        {
            chartMode = mode;   // 时间范围保持用户上次选的
            foreach (BufferedPanel c in cardList) c.Invalidate();
            diag.InvalidateL(new Rectangle(0, DogY, diag.LW, DogH));
            FitChart(); chart.Invalidate();
        }

        // ---------- 体检结论 ----------
        void PaintDiag(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics; int w = diag.LW, h = diag.LH;
            Frame(g, w, h, "DIAGNOSIS", "体检结论 · 看门猫", false);
            PaintDog(g, 12, DogY, w - 26, DogH);
            int vy = DogY + DogH + 8;
            Txt(g, verdict[0], fCNbig, LevelColor(int.Parse(verdict[1])), 14, vy, w - 28, 24);
            Txt(g, verdict[2], fCN, cGray, 14, vy + 24, w - 28, 18);
            int y = vy + 48; List<object[]> rects = new List<object[]>();
            foreach (Issue it in issues)
            {
                if (y + 36 > h - 24) break;
                Color c = LevelColor(it.Level);
                Txt(g, "▲", fCN, c, 14, y, 14, 18);
                int tw = w - 44;
                if (it.Key != null)
                {
                    // 右侧两个小按钮：忽略 24 小时 / 确认正常
                    int bx1 = w - 112, bx2 = w - 62;
                    g.DrawRectangle(pAcc, bx1, y + 1, 44, 16); Txt(g, "忽略", fCN, cAccent, bx1, y + 1, 44, 16, tfC);
                    g.DrawRectangle(pAcc, bx2, y + 1, 44, 16); Txt(g, "正常", fCN, cAccent, bx2, y + 1, 44, 16, tfC);
                    tw = w - 150;
                }
                Txt(g, it.Title, fCNb, c, 30, y, tw, 18);
                Txt(g, it.Sub, fCN, cGray, 30, y + 17, w - 44, 17);
                rects.Add(new object[] { y, y + 36, it.Target, it.Key, it.Title, w - 112, w - 62 });
                y += 38;
            }
            issueRects = rects;
            // 剩下的空间：最近 17 次后台检查的趋势图（内存一条线、CPU 一条线）
            y += 6;
            if (sys.Count >= 2 && h - 12 - y >= 64) PaintLogChart(g, 14, y, w - 28, Math.Min(LogChartMax - 6, h - 12 - y));
        }
        // 最近 17 次后台检查（约 3 小时）：左轴内存（GB，蓝线），右轴 CPU（%，黄线），底下是时间
        void PaintLogChart(Graphics g, int x, int y, int w, int h)
        {
            int n = Math.Min(17, sys.Count);
            List<SysRow> pts = sys.Skip(sys.Count - n).ToList();
            g.FillRectangle(bDimLine, x, y, w, 1);
            Txt(g, "// 看门猫后台检查趋势", fSmall, cAccent, x, y + 4, w, 14);
            SysRow last = pts[n - 1];
            string lm = string.Format("内存 {0:N1} GB", last.UsedMB / 1024), lc = string.Format("CPU {0:N0}%", last.CpuPct);
            int wc = MeasW(lc, fCN), wm = MeasW(lm, fCN);
            int lx = x + w - wc;
            Txt(g, lc, fCN, cYellow, lx, y + 2, wc, 16);
            using (SolidBrush b = new SolidBrush(cYellow)) g.FillRectangle(b, lx - 12, y + 10, 9, 2);
            lx -= 20 + wm;
            Txt(g, lm, fCN, cCyan, lx, y + 2, wm, 16);
            using (SolidBrush b = new SolidBrush(cCyan)) g.FillRectangle(b, lx - 12, y + 10, 9, 2);
            int pl = x + 40, pr = x + w - 30, pt = y + 26, pb = y + h - 16;
            if (pb - pt < 24) return;
            double mlo = pts.Min(p => p.UsedMB) / 1024, mhi = pts.Max(p => p.UsedMB) / 1024;
            double pad = Math.Max(0.2, (mhi - mlo) * 0.15); mlo -= pad; mhi += pad;
            double chi = Math.Max(10, Math.Ceiling(pts.Max(p => p.CpuPct) / 10) * 10);
            g.FillRectangle(bDeep, pl, pt, pr - pl, pb - pt);
            for (int k = 1; k < 4; k++) g.FillRectangle(bDim, pl, pt + (pb - pt) * k / 4, pr - pl, 1);
            Txt(g, mhi.ToString("N1"), fSmall, cCyan, x, pt - 2, 38, 14, tfR);
            Txt(g, mlo.ToString("N1"), fSmall, cCyan, x, pb - 12, 38, 14, tfR);
            Txt(g, "GB", fSmall, cGray, x, (pt + pb) / 2 - 7, 38, 14, tfR);
            Txt(g, chi.ToString("N0") + "%", fSmall, cYellow, pr + 3, pt - 2, 30, 14);
            Txt(g, "0%", fSmall, cYellow, pr + 3, pb - 12, 30, 14);
            PointF[] pm = new PointF[n], pc = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                float px = pl + 4 + (pr - pl - 8) * i / (float)(n - 1);
                pm[i] = new PointF(px, (float)(pb - 3 - (pb - pt - 6) * (pts[i].UsedMB / 1024 - mlo) / (mhi - mlo)));
                pc[i] = new PointF(px, (float)(pb - 3 - (pb - pt - 6) * Math.Min(1, pts[i].CpuPct / chi)));
            }
            SmoothingMode sm = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pY = new Pen(Color.FromArgb(200, cYellow), 1.5f)) g.DrawLines(pY, pc);
            using (Pen pC = new Pen(cCyan, 2f)) g.DrawLines(pC, pm);
            using (SolidBrush bY = new SolidBrush(cYellow)) foreach (PointF p in pc) g.FillEllipse(bY, p.X - 2, p.Y - 2, 4, 4);
            using (SolidBrush bC = new SolidBrush(cCyan)) foreach (PointF p in pm) g.FillEllipse(bC, p.X - 2.5f, p.Y - 2.5f, 5, 5);
            g.SmoothingMode = sm;
            Txt(g, pts[0].T.ToString("HH:mm"), fSmall, cGray, pl, pb + 2, 60, 14);
            Txt(g, pts[n / 2].T.ToString("HH:mm"), fSmall, cGray, (int)pm[n / 2].X - 30, pb + 2, 60, 14, tfC);
            Txt(g, last.T.ToString("HH:mm"), fSmall, cGray, pr - 60, pb + 2, 60, 14, tfR);
        }
        // 看门猫：终端风格的小面板。左边黄黑警示条，中间是"心跳"——最近 90 分钟每次后台检查是一个脉冲（越高 = 那次跑得越久）
        void PaintDog(Graphics g, int x, int y, int w, int h)
        {
            bool active = chartMode == "dog";
            g.FillRectangle(bDeep, x, y, w, h);
            g.FillRectangle(bHaz, x, y, 7, h);
            g.DrawRectangle(active ? pCyanThin : pAccDim, x, y, w - 1, h - 1);
            int cx = x + 14, li = Lx(dog.Level);
            Txt(g, "> CAT-04", fMono, cYellow, cx, y + 5, 64, 16);
            Txt(g, "看门猫 · 后台巡检", fCN, cGray, cx + 62, y + 4, w - 170, 18);
            Badge(g, dog.Badge, li, x + w - 84, y + 4, 76, 18);
            Txt(g, dog.Value, fCNbig, LevelColor(dog.Level), cx, y + 24, 140, 26);
            // 心跳线
            int px = cx + 146, pw = x + w - 10 - px, base0 = y + 44, amp = 16;
            g.DrawLine(pGrid, px, base0, px + pw, base0);
            DateTime now = DateTime.Now, from = now.AddMinutes(-90);
            List<SysRow> runs = sys.Where(r => r.T >= from).ToList();
            if (runs.Count > 0)
            {
                double maxMs = Math.Max(1, runs.Max(r => r.RunMs));
                List<PointF> pts = new List<PointF>(); pts.Add(new PointF(px, base0));
                foreach (SysRow r in runs)
                {
                    float rx = px + (float)(pw * (r.T - from).TotalMinutes / 90.0), a = amp * (float)(0.35 + 0.65 * r.RunMs / maxMs);
                    if (rx - 4 < pts[pts.Count - 1].X) continue;
                    pts.Add(new PointF(rx - 4, base0)); pts.Add(new PointF(rx - 1.5f, base0 - a)); pts.Add(new PointF(rx + 1.5f, base0 + a * 0.4f)); pts.Add(new PointF(rx + 4, base0));
                }
                pts.Add(new PointF(px + pw, base0));
                PointF[] arr = pts.ToArray();
                g.DrawLines(pPulseGlow, arr); g.DrawLines(pPulse, arr);
                float lx = px + (float)(pw * (runs[runs.Count - 1].T - from).TotalMinutes / 90.0);
                g.FillEllipse(tick % 2 == 0 ? bLv[0] : bCyanDim, lx - 3, base0 - 3, 6, 6);
            }
            Txt(g, "-90m", fMono, cRedDim, px, y + 46, 34, 12);
            Txt(g, "now", fMono, cRedDim, px + pw - 30, y + 46, 30, 12, tfR);
            // 距离下次检查的进度
            if (dog.Pct >= 0)
            {
                int n = 30; float gap = 2, bw = (w - 24 - gap * (n - 1)) / n;
                int on = (int)Math.Round(n * Math.Min(100, dog.Pct) / 100);
                for (int i = 0; i < n; i++) g.FillRectangle(i < on ? bLv[li] : bDim, cx + i * (bw + gap), y + 60, bw, 4);
            }
            Txt(g, dog.Sub, fCN, cGray, cx, y + 67, w - 24 - (active ? 76 : 0), 18);
            if (active) Txt(g, "▼ 走势显示中", fSmall, cCyan, x + w - 84, y + 69, 76, 14, tfR);
        }
        void DiagClick(object s, MouseEventArgs e)
        {
            if (e.Y >= DogY && e.Y < DogY + DogH) { SetChartMode("dog"); return; }
            // 内核问题没有对应的程序：点它切到内核走势图
            foreach (object[] r in issueRects)
            {
                int y0 = (int)r[0], y1 = (int)r[1]; string key = (string)r[3], title = (string)r[4];
                if (e.Y < y0 || e.Y >= y1 || key == null || e.Y > y0 + 18) continue;
                if (e.X >= (int)r[5] && e.X < (int)r[5] + 44) { IgnoreIssue(key, title, false); return; }
                if (e.X >= (int)r[6] && e.X < (int)r[6] + 44)
                {
                    if (Ask(string.Format("确认「{0}」是正常的？\n\n以后不再提醒这个问题；如果是规则发现的，看门猫也不会再自动处理它。可以随时在右键菜单或\"已忽略的问题\"里恢复。", title))) IgnoreIssue(key, title, true);
                    return;
                }
            }
            foreach (object[] r in issueRects)
                if (e.Y >= (int)r[0] && e.Y < (int)r[1])
                {
                    if (r[2] != null) SelectTarget((string)r[2]);
                    else if ((string)r[3] == "kernel") { kernelMetric = "pool"; SetChartMode("kernel"); }
                    break;
                }
        }

        // ---------- 选中的程序 ----------
        void PaintDetail(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics; int w = detail.LW, h = detail.LH;
            Frame(g, w, h, "TARGET", "选中的程序", false);
            detailPicks.Clear();
            string name = selected;
            ProcRow r = null;
            if (name == null || !rows.TryGetValue(name, out r))
            {
                if (h >= 92) Txt(g, "在左边列表里点一个程序（或点上面的问题），这里显示它的稳定性、原因和修复方法。", fCN, cGray, 14, 40, w - 28, 44, tfW);
                else if (h >= 62) Txt(g, "在左边列表里点一个程序，查看它的详情", fCN, cGray, 14, 36, w - 28, 20, tfL | TextFormatFlags.EndEllipsis);
                PaintPicks(g, w, h);
                return;
            }
            Bitmap icon = GetIcon(name);
            if (icon != null) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(icon, 14, 38, 32, 32); }
            else { g.FillRectangle(bDim, 14, 38, 32, 32); g.DrawRectangle(pAcc, 14, 38, 32, 32); }
            Txt(g, name, fCNbig, cCyan, 56, 36, w - 70, 22);
            string sub = (HasNote(name) ? "✎ " : "") + (DescOf(name) ?? "-") + (r.Count > 1 ? " · " + r.Count + " 个进程" : "");
            Rule wr;
            if (guarded.TryGetValue(name, out wr) && wr.MinMB > 0) sub += string.Format("  ·  看门猫在管：超过 {0:N0} MB {1}", wr.MinMB, wr.Auto && wr.FixType != "none" ? "且空闲时自动处理" : "时提醒");
            else if (watched.TryGetValue(name, out wr)) sub += string.Format("  ·  ◉ 看门猫监控中（超过 {0} MB {1}）", wr.MinMB, wr.Auto ? "自动重启" : "提醒");
            if (ecoNames.Contains(name)) sub += "  ·  已降低性能消耗";
            if (FeedbackOf(name) == "bad") sub += "  ·  上次重启后不正常（右键可以建修复规则）";
            else if (IsBrowser(name)) sub += "  ·  浏览器：内存随网页涨落";
            Txt(g, sub, fCN, cGray, 56, 58, w - 70, 18);
            Issue ri; resIssues.TryGetValue(name, out ri);
            string[,] cols = { { "内存", string.Format("{0:N0} MB", r.PrivMB) }, { "CPU", string.Format("{0:N1}%", r.CpuPct) }, { "读写", string.Format("{0:N1} MB/s", r.IoMBs) },
                { "句柄", string.Format("{0:N0}", r.Handles) }, { "GDI/USER", r.Gdi + "/" + r.User } };
            float[] cw = { 0.22f, 0.15f, 0.22f, 0.17f, 0.24f };
            float cx = 14;
            for (int i = 0; i < 5; i++)
            {
                float ww = (w - 28) * cw[i];
                Txt(g, cols[i, 0], fCN, cGray, cx, 80, ww, 16);
                Txt(g, cols[i, 1], fTagB, i >= 3 && ri != null ? LevelColor(ri.Level) : cText, cx, 96, ww, 20);
                cx += ww;
            }
            Rating rt = GetRating(name, r.PrivMB);
            Txt(g, "稳定性：" + rt.Text, fCNb, LevelColor(rt.Level), 14, 122, 130, 18);
            Txt(g, rt.Text == "已知问题" ? rt.Trend : IsBrowser(name) && rt.Note == BrowserWhy ? rt.Trend : rt.Note, fCN, cGray, 140, 122, w - 154, 18);
            Hit hit;
            if (hitByTarget.TryGetValue(name, out hit))
            {
                Txt(g, "已知问题：" + hit.Rule.Title, fCNb, LevelColor(rt.Level), 14, 144, w - 28, 18);
                Txt(g, hit.Why + "。" + hit.Rule.Cause, fCN, cGray, 14, 164, w - 28, Math.Max(18, h - 82 - 164), tfW);
            }
            else if (ri != null)
            {
                // 句柄 / 图形资源问题
                Txt(g, ShortTitle(ri, name), fCNb, LevelColor(ri.Level), 14, 144, w - 28, 18);
                // 空间够才显示说明（够两行就折行），不然会压到下面的按钮；体检结论里有完整说明
                int room = h - 84 - 164;
                if (room >= 18) Txt(g, ri.Sub, fCN, cGray, 14, 164, w - 28, room >= 60 ? 36 : 18, room >= 60 ? tfW : tfL);
            }
            else if (rt.Forecast.Length > 0) Txt(g, rt.Forecast, fCNb, LevelColor(rt.Level), 14, 144, w - 28, 18);
            bool browserNote = hit == null && ri == null && rt.Forecast.Length == 0 && IsBrowser(name);
            int bRoom = h - 84 - 144;   // 下面是按钮：放得下两行才折行，否则只放一行短的
            if (browserNote && bRoom >= 40) Txt(g, BrowserWhy + "。真的泄漏是关掉标签页后也一直降不下来。", fCN, cGray, 14, 144, w - 28, 36, tfW);
            else if (browserNote && bRoom >= 18) Txt(g, "浏览器的内存跟着打开的网页涨落，大、忽高忽低是正常的", fCN, cGray, 14, 144, w - 28, 18, tfL | TextFormatFlags.EndEllipsis);
            // 剩下的空间：近 30 分钟的小走势 + 统计
            int top = hit != null ? 200 : ri != null ? (h - 84 - 164 >= 60 ? 204 : 186) : rt.Forecast.Length > 0 ? 170 : browserNote ? (bRoom >= 40 ? 186 : 168) : 148, bottom = h - 84;
            if (bottom - top >= 40) PaintMini(g, name, 14, top, w - 28, bottom - top);
        }
        // 没选程序、而且下面还有空：列出占用内存最多的程序（图标 + 名字 + 内存），放得下几个列几个，点一下选中
        List<KeyValuePair<Rectangle, string>> detailPicks = new List<KeyValuePair<Rectangle, string>>();
        void PaintPicks(Graphics g, int w, int h)
        {
            detailPicks.Clear();
            int y = 92, rh = 26, n = (h - 12 - y - 22) / rh;
            if (n < 1) return;
            g.FillRectangle(bDimLine, 14, y, w - 28, 1);
            Txt(g, "// 占用最多 · 点一下查看", fSmall, cAccent, 14, y + 4, w - 28, 14);
            y += 22;
            foreach (ProcRow r in rows.Values.Where(x => !x.Name.StartsWith("svc:")).OrderByDescending(x => x.PrivMB).Take(Math.Min(n, 8)))
            {
                Rectangle rr = new Rectangle(12, y, w - 24, rh - 2);
                Bitmap ic = GetIcon(r.Name);
                if (ic != null) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.DrawImage(ic, 16, y + 3, 18, 18); }
                Txt(g, r.Name, fCNb, cText, 40, y + 2, w - 150, 20);
                Txt(g, string.Format("{0:N0} MB", r.PrivMB), fTagB, r.PrivMB >= BigMB ? cBig : cCyan, w - 120, y + 2, 104, 20, tfR);
                detailPicks.Add(new KeyValuePair<Rectangle, string>(rr, r.Name));
                y += rh;
            }
        }
        void PaintMini(Graphics g, string name, int x, int y, int w, int h)
        {
            Ring mem, cpu, io;
            if (!series.TryGetValue(name, out mem) || mem.Count < 2) return;
            series.TryGetValue("cpu:" + name, out cpu); series.TryGetValue("io:" + name, out io);
            long from = DateTime.UtcNow.AddMinutes(-30).Ticks;
            double lo = double.MaxValue, hi = 0; int first = -1;
            for (int i = 0; i < mem.Count; i++) { if (mem.TimeAt(i) < from) continue; if (first < 0) first = i; double v = mem.ValueAt(i); lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
            if (first < 0 || mem.Count - first < 2) return;
            g.FillRectangle(bDimLine, x, y, w, 1);
            Txt(g, "// 近 30 分钟", fSmall, cAccent, x, y + 4, 90, 14);
            Txt(g, string.Format("内存 {0:N0} – {1:N0} MB", lo, hi), fCN, cText, x + 88, y + 2, w - 88, 18);
            Txt(g, string.Format("CPU 平均 {0:N1}% · 读写平均 {1:N1} MB/s", Avg(cpu, from), Avg(io, from)), fCN, cGray, x + 88, y + 20, w - 88, 18);
            int cy = y + 42, ch = h - 44;
            if (ch < 16) return;
            g.FillRectangle(bDeep, x, cy, w, ch);
            double span = Math.Max(hi - lo, Math.Max(hi * 0.02, 1));
            List<PointF> pts = new List<PointF>();
            long now = DateTime.UtcNow.Ticks, len = now - from;
            for (int i = first; i < mem.Count; i++)
                pts.Add(new PointF(x + (float)(w * (double)(mem.TimeAt(i) - from) / len), cy + ch - 3 - (float)((ch - 6) * (mem.ValueAt(i) - lo) / span)));
            PointF[] arr = pts.ToArray();
            g.DrawLines(pPulseGlow, arr); g.DrawLines(pPulse, arr);
            g.FillRectangle(bLv[0], arr[arr.Length - 1].X - 2, arr[arr.Length - 1].Y - 2, 4, 4);
        }
        // 走势图高度跟着窗口高度走
        void FitChart()
        {
            if (chart == null) return;
            int hh = Math.Max(140, Math.Min(210, 210 - (1030 - Dpi.L(ClientSize.Height)) * 2 / 5));
            int ch = Dpi.D(hh);
            if (chart.Height != ch) chart.Height = ch;
            FitPoolBox();
        }
        // 内核走势图下面的说明：有问题时给处理办法，平时列出占用最多 / 涨得最多的标签
        // 句柄 / 图形资源问题去掉程序名后的简短说明（列表和右侧栏里程序名已经显示了）
        static string ShortTitle(Issue i, string name) { return i.Title.Replace(name, "").Trim().TrimStart('的').Trim(); }
        string KernelNote()
        {
            TagStat grow = poolGrow.FirstOrDefault();
            string lk = leakMB > 0 ? LeakText() + (poolOpen ? " · " : "（点\"明细\"看） · ") : "";
            string g = grow != null ? string.Format("窗口打开后涨最多：{0} +{1:N0} MB", TagLabel(grow), grow.GrowMB) : "";
            if (kernelIssue != null)
                return lk + "处理：更新或回退最近装 / 更新过的驱动（显卡、网卡、杀毒、灯效、外设），重启电脑可以立即收回" + (g.Length > 0 ? " · " + g : "");
            string big = string.Join("，", poolBig.Select(t => string.Format("{0} {1:N0} MB", TagLabel(t), t.MB)));
            return lk + (big.Length > 0 ? "占用最多：" + big : "每个驱动申请内存时带一个 4 字母标签，10 分钟后显示明细") + (g.Length > 0 ? " · " + g : "");
        }
        static double Avg(Ring r, long from)
        {
            if (r == null) return 0;
            double sum = 0; int n = 0;
            for (int i = 0; i < r.Count; i++) if (r.TimeAt(i) >= from) { sum += r.ValueAt(i); n++; }
            return n == 0 ? 0 : sum / n;
        }

        // ---------- 程序列表 ----------
        void BuildList()
        {
            lv = NewProcList();
            lvG = NewProcList();
            watchHead = new BufferedPanel(); watchHead.Dock = DockStyle.Top; watchHead.Height = Dpi.D(32); watchHead.Paint += PaintWatchHead;
            watchBox = new Panel(); watchBox.Dock = DockStyle.Top; watchBox.Height = 0; watchBox.Visible = false; watchBox.BackColor = cBg;
            // 分割线：按住上下拖，改变重点监控显示几行（至少 3 行，下面的列表也至少留 3 行），记在 settings.json 的 watchRows
            watchSplit = new BufferedPanel(); watchSplit.Dock = DockStyle.Bottom; watchSplit.Height = Dpi.D(12); watchSplit.Cursor = Cursors.SizeNS;
            watchSplit.Paint += (sp, pe) =>
            {
                Graphics g = pe.Graphics; int w = watchSplit.LW, h = watchSplit.LH;
                g.FillRectangle(bBg, 0, 0, w, h);
                g.FillRectangle(splitHot ? bAcc : bDimLine, 0, h / 2, w, 1);
                for (int k = -2; k <= 2; k++) g.FillRectangle(splitHot ? bAcc : bDimLine, w / 2 + k * 6 - 1, h / 2 - 3, 2, 2);   // 中间一排小点 = 可以拖
                PaintPull(g, w, h);
            };
            watchSplit.MouseEnter += delegate { splitHot = true; watchSplit.Invalidate(); };
            watchSplit.MouseLeave += delegate { if (!splitDrag) { splitHot = false; watchSplit.Invalidate(); } };
            watchSplit.MouseDown += (sp, me) =>
            {
                if (me.Button != MouseButtons.Left) return;
                // 折叠着时从现在看到的行数开始拖，拖完回到平时的样子
                if (watchFold != 0) { watchFold = 0; watchIdleT.Enabled = false; watchAnimT.Stop(); watchHead.Invalidate(); }
                splitDrag = true; splitY = Cursor.Position.Y;
                splitRows = Math.Max(0, (watchBox.Height - watchHead.Height - watchHdrH - 2 - watchSplit.Height) / Math.Max(1, watchRowH));
            };
            watchSplit.MouseMove += delegate
            {
                if (!splitDrag) return;
                int rowsNow = splitRows + (int)Math.Round((Cursor.Position.Y - splitY) / (double)Math.Max(1, watchRowH));
                if (rowsNow != watchPref) { watchPref = rowsNow; LayoutWatchBox(lvG.Items.Count); }
            };
            watchSplit.MouseUp += delegate
            {
                if (!splitDrag) return;
                splitDrag = false; splitHot = false; watchSplit.Invalidate();
                watchPref = WatchRowsShown(); WriteSetting("watchRows", watchPref);
            };
            watchBox.Controls.Add(lvG); watchBox.Controls.Add(watchHead); watchBox.Controls.Add(watchSplit); lvG.BringToFront();
            // 两个列表的列宽保持一致（拖动其中一个的列宽，另一个跟着变）
            bool syncing = false;
            foreach (BufferedListView a in new[] { lv, lvG })
            {
                BufferedListView src = a, dst = a == lv ? lvG : lv;
                src.ColumnWidthChanged += delegate(object s, ColumnWidthChangedEventArgs e)
                {
                    if (syncing || e.ColumnIndex >= src.Columns.Count - 1) return;
                    syncing = true;
                    try { if (dst.Columns[e.ColumnIndex].Width != src.Columns[e.ColumnIndex].Width) dst.Columns[e.ColumnIndex].Width = src.Columns[e.ColumnIndex].Width; FillLastColumn(dst); FillLastColumn(src); }
                    finally { syncing = false; }
                };
            }
        }
        // 重点监控小列表：标题条 + 列表高度跟着程序个数走（最多显示 8 行，再多就滚动）
        void LayoutWatchBox(int n)
        {
            // 标题高度、行高按列表实际量出来的算（字体 / DPI 不同时不会多出空白或滚动条）
            try
            {
                if (lvG.Items.Count > 0 && lvG.TopItem == lvG.Items[0] && lvG.Items[0].Bounds.Top > 10)
                { watchHdrH = lvG.Items[0].Bounds.Top; watchRowH = lvG.Items[0].Bounds.Height; }
            }
            catch { }
            bool vis = n > 0;
            // 显示几行：用户拖出来的（默认 4）；至少 3 行，下面的列表也至少留 3 行；超过的在小列表里滚动
            if (watchPref < 0) { double wr = Json.Num(ReadSettings(), "watchRows"); watchPref = wr >= 3 ? (int)wr : 4; watchLock = Json.Bool(ReadSettings(), "watchLock"); }
            int room = (watchBox.Visible ? watchBox.Height : 0) + lv.Height;
            int fixedH = watchHead.Height + watchHdrH + 2 + watchSplit.Height;
            int maxRows = room > Dpi.D(200) ? Math.Max(3, (room - fixedH - watchHdrH - 3 * watchRowH) / Math.Max(1, watchRowH)) : 8;
            watchPref = Math.Max(3, Math.Min(watchPref, maxRows));
            watchShown = Math.Min(n, watchPref);
            if (watchFold == 1)
            {
                // 下面的列表只留表头，其余都给重点监控（程序不多时全显示出来就够了）
                int fit = room > Dpi.D(200) ? (room - fixedH - watchHdrH - 6) / Math.Max(1, watchRowH) : n;
                watchShown = Math.Max(watchShown, Math.Min(n, fit));
            }
            int want = !vis ? 0 : watchFold == 2 ? watchHead.Height + watchSplit.Height : fixedH + watchShown * watchRowH;
            bool appear = watchBox.Visible != vis;
            if (appear) watchBox.Visible = vis;
            AnimateWatchTo(want, appear || !vis || splitDrag);
            watchHead.Invalidate();
        }
        void PaintWatchHead(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics; int w = watchHead.LW, h = watchHead.LH;
            g.FillRectangle(bBg, 0, 0, w, h);
            int n = lvG.Items.Count, au = 0, worst = 0; int[] cnt = new int[3];
            foreach (ListViewItem it in lvG.Items)
            {
                Rule r; if (!guarded.TryGetValue(it.Text, out r)) continue;
                if (r.Auto) au++;
                int gl = GuardLevel(it.Text, r); cnt[gl]++; worst = Math.Max(worst, gl);
            }
            g.DrawImage(Shield(worst, 24), 0, 3);
            Txt(g, "重点监控", fCNbig, cText, 30, 0, 100, h - 4);
            int x = 30 + MeasW("重点监控", fCNbig) + 4;
            // 右上角：折叠开关；它左边是三种状态的个数（彩色小方块 + 个数，0 个的变暗）
            PaintLockButton(g);
            int rx = LockRect().X - 16;
            string[] names = { "正常", "留意", "出问题" }; Color[] cols = { cCyan, cYellow, cRed };
            for (int i = 2; i >= 0; i--)
            {
                string num = cnt[i].ToString();
                int nw = MeasW(num, fCNb), lw = MeasW(names[i], fCN);
                rx -= nw; Txt(g, num, fCNb, cnt[i] > 0 ? cols[i] : cGray, rx, 2, nw + 4, h - 4);
                rx -= lw - 4; Txt(g, names[i], fCN, cnt[i] > 0 ? cText : cGray, rx, 2, lw + 4, h - 4);
                rx -= 12;
                using (SolidBrush b = new SolidBrush(cnt[i] > 0 ? cols[i] : Mix(cBg, cols[i], 0.35f))) g.FillRectangle(b, rx, h / 2 - 5, 8, 8);
                rx -= 16;
            }
            string sub = watchFold == 2 ? "// 已收起 · 点这里展开（停下 " + FoldIdleSec + " 秒后自动展开）" : "// WATCHLIST · " + n + " 个程序";
            Txt(g, sub, fCN, watchFold == 2 ? cCyan : cGray, x, 2, Math.Max(10, rx - x - 8), h - 4);
            g.FillRectangle(bDimLine, 0, h - 2, w, 1);
            g.FillRectangle(bLv[Lx(worst)], 0, h - 3, 118, 3);
        }
        // 重点监控程序现在的状态：0 正常（蓝）/ 1 需要留意（黄）/ 2 出问题（红：规则命中、超过上限，或稳定性 / 句柄判成有问题）
        int GuardLevel(string name, Rule gr)
        {
            int lv = 0;
            foreach (Hit h in hits) if (h.Rule.Id == gr.Id) lv = 2;
            if (OverLimit(gr) >= 1) lv = 2;
            Rating rt; if (ratings.TryGetValue(name, out rt)) lv = Math.Max(lv, rt.Level);
            lv = Math.Max(lv, ResLevel(name));
            return Math.Min(2, Math.Max(0, lv));
        }
        // 重点监控的标记：黑色小方块里四个像素拼成的十字（中间空着）。颜色 = 等级：正常色 / 黄 = 需要留意 / 红 = 出问题。画一次缓存起来
        Bitmap Shield(int level, int s)
        {
            Bitmap b; int key = s * 4 + level;
            if (shieldBmp.TryGetValue(key, out b)) return b;
            b = Keep(new Bitmap(s, s));
            using (Graphics g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.None;   // 像素风：不要抗锯齿
                Color c = level >= 2 ? cRed : level == 1 ? cYellow : cCyan;
                int gap = s >= 24 ? 2 : 1, cell = (s - 4 - 2 * gap) / 3, inner = cell * 3 + gap * 2, o = (s - inner) / 2;
                using (SolidBrush tile = new SolidBrush(Color.FromArgb(4, 4, 4))) g.FillRectangle(tile, 0, 0, s, s);
                using (Pen edge = new Pen(Mix(Color.Black, c, 0.45f), 1)) g.DrawRectangle(edge, 0, 0, s - 1, s - 1);
                using (SolidBrush px = new SolidBrush(c))
                {
                    int step = cell + gap;
                    g.FillRectangle(px, o + step, o, cell, cell);              // 上
                    g.FillRectangle(px, o, o + step, cell, cell);              // 左
                    g.FillRectangle(px, o + 2 * step, o + step, cell, cell);   // 右
                    g.FillRectangle(px, o + step, o + 2 * step, cell, cell);   // 下
                }
            }
            shieldBmp[key] = b;
            return b;
        }
        BufferedListView NewProcList()
        {
            BufferedListView lv = new BufferedListView();
            lv.Dock = DockStyle.Fill; lv.View = View.Details; lv.FullRowSelect = true; lv.HideSelection = false; lv.MultiSelect = false;
            lv.OwnerDraw = true; lv.BackColor = cRowA; lv.ForeColor = cText; lv.BorderStyle = BorderStyle.None;
            rowH = new ImageList(); rowH.ImageSize = new Size(1, Dpi.D(RowH)); lv.SmallImageList = rowH;
            object[,] cols = { { "程序", 250 }, { "", 58 }, { "稳定性", 96 }, { "内存", 92 }, { "CPU", 70 }, { "读写", 96 }, { "24 小时 ▸", 128 }, { "判断", 200 } };
            for (int i = 0; i < cols.GetLength(0); i++) lv.Columns.Add((string)cols[i, 0], Dpi.D((int)cols[i, 1]));
            lv.DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e)
            {
                Graphics g = e.Graphics; Rectangle r = e.Bounds;
                g.FillRectangle(bBg, r);
                g.FillRectangle(bAcc, r.X, r.Bottom - 2, r.Width, 2);
                bool sorted = SortCol[sortMode] == e.ColumnIndex;
                if (sorted)
                {
                    // 当前排序的列：荧光蓝文字 + 底部荧光蓝条 + 左边小三角（不占文字位置，窄列也不会被截断）
                    g.FillRectangle(bLv[0], r.X, r.Bottom - 3, r.Width, 3);
                    float cy = r.Y + r.Height / 2f;
                    g.FillPolygon(bLv[0], new[] { new PointF(r.X + 3, cy - 3), new PointF(r.X + 11, cy - 3), new PointF(r.X + 7, cy + 2) });
                }
                Txt(g, e.Header.Text, fCNb, sorted ? cCyan : cAccent, r.X + (sorted ? 13 : 8), r.Y, r.Width - (sorted ? 19 : 16), r.Height, RightCols.Contains(e.ColumnIndex) ? tfR : tfL);
            };
            lv.ColumnClick += delegate(object s, ColumnClickEventArgs e)
            {
                if (e.Column == 6)
                {
                    // 走势列：3 → 12 → 24 小时轮流切换，两个列表一起
                    sparkHours = sparkHours == 24 ? 3 : sparkHours == 3 ? 12 : 24;
                    foreach (BufferedListView l in new[] { this.lv, lvG }) { l.Columns[6].Text = sparkHours + " 小时 ▸"; l.Invalidate(); }
                    return;
                }
                sortMode = e.Column == 3 ? "mem" : e.Column == 4 ? "cpu" : e.Column == 5 ? "io" : "issue";
                RefreshAll();
                // 列标题是单独的子窗口，Invalidate() 不会重画它，旧的排序标记会留着：两个列表的标题都手动整个重画
                foreach (BufferedListView l in new[] { this.lv, lvG })
                {
                    l.Invalidate();
                    IntPtr hdr = Native.SendMessage(l.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);   // LVM_GETHEADER
                    if (hdr != IntPtr.Zero) Native.InvalidateRect(hdr, IntPtr.Zero, true);
                }
            };
            lv.DrawItem += delegate { };
            lv.DrawSubItem += DrawSubItem;
            lv.Resize += delegate { FitColumns(); };
            // 自绘 + 整行选中时，Windows 只重画第一列；选中变化时手动重画整行，否则旧高亮会留到鼠标划过才消失
            lv.ItemSelectionChanged += delegate(object s, ListViewItemSelectionChangedEventArgs e) { lv.Invalidate(e.Item.Bounds); };
            lv.SelectedIndexChanged += delegate
            {
                if (updating) return;
                if (lv.SelectedItems.Count > 0)
                {
                    selected = lv.SelectedItems[0].Text;
                    // 两个列表只能有一个选中：取消另一个列表里的选中
                    BufferedListView o = lv == this.lv ? lvG : this.lv;
                    updating = true;
                    try { foreach (ListViewItem x in o.SelectedItems.Cast<ListViewItem>().ToList()) { x.Selected = false; o.Invalidate(x.Bounds); } }
                    finally { updating = false; }
                    UpdateDetailButtons(); SetChartMode("proc"); detail.Invalidate();
                }
            };
            lv.HandleCreated += delegate
            {
                Native.SetWindowTheme(lv.Handle, "DarkMode_Explorer", null);
                IntPtr hdr = Native.SendMessage(lv.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);   // LVM_GETHEADER
                if (hdr != IntPtr.Zero) Native.SetWindowTheme(hdr, "DarkMode_ItemsView", null);
            };
            return lv;
        }
        // ---------- 程序列表的每一格（两行卡片式）----------
        const double BigMB = 2048;
        static Color cBig { get { return Mix(cYellow, cRed, 0.42); } }   // 橙色："占用大"（不是问题，但值得注意）   // 没有问题、但占用超过 2 GB：稳定性标签显示"占用大"
        // 按量级取颜色：< a 灰（很小，不抢眼）、< b 正常白、< c 偏黄（较大）、< d 黄（大）、≥ d 偏红（很大，但不是"出问题"的红）
        Color MagColor(double v, double a, double b, double c, double d)
        {
            if (v < a) return cGray;
            if (v < b) return cText;
            if (v < c) return Mix(cText, cYellow, 0.45);
            if (v < d) return cYellow;
            return cBig;
        }
        const int RowH = 48;
        double listMaxMB = 1;   // 列表里最大的内存，内存小横条按它算比例
        void DrawSubItem(object s, DrawListViewSubItemEventArgs e)
        {
            Graphics g = e.Graphics; Rectangle r = e.Bounds; ListViewItem it = e.Item;
            int lvl = it.Tag is int ? (int)it.Tag : -1;
            string name = it.Text; ProcRow pr; rows.TryGetValue(name, out pr);
            Rating rt; if (!ratings.TryGetValue(name, out rt)) rt = null;
            bool bigRow = lvl <= 0 && pr != null && pr.PrivMB >= BigMB;   // 没问题但占用大：整行用橙色（标签、占用条、内存数字、底色）
            Brush bg = it.Selected ? bSel : lvl == 2 ? bRow2 : lvl == 1 ? bRow1 : bigRow ? bBigRow : it.Index % 2 == 1 ? bRowB : bRowA;
            g.FillRectangle(bg, r);
            if (it.Index > 0) g.FillRectangle(bDimLine, r.X, r.Y, r.Width, 1);   // 行与行之间一条细线
            int y1 = r.Y + 4, y2 = r.Y + 22, lh = 18;   // 第一行 / 第二行（再往下是内存占用条）
            switch (e.ColumnIndex)
            {
                case 0:
                {
                    if (it.Selected) g.FillRectangle(bLv[0], r.X, r.Y + 4, 3, r.Height - 8);
                    Rule gr0;
                    if (!it.Selected && guarded.TryGetValue(name, out gr0)) g.FillRectangle(bLv[Lx(GuardLevel(name, gr0))], r.X, r.Y + 6, 2, r.Height - 12);   // 重点监控：左边一道状态色细线
                    // 内存占得多的程序图标和名字大一点（最大 1.2 倍），几十 MB 的小程序小一点（最小 0.8 倍）
                    double scale = RowScale(pr != null ? pr.PrivMB : 0);
                    int isz = (int)Math.Round(24 * scale);
                    Bitmap icon = GetIcon(name);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    int iy = r.Y + (r.Height - 6 - isz) / 2;
                    if (icon != null) g.DrawImage(icon, r.X + 10 + (29 - isz) / 2, iy, isz, isz); else g.FillRectangle(bDim, r.X + 13, r.Y + 11, 18, 18);
                    int tx = r.X + 44, tw = r.Right - tx - 8;
                    Font nf = NameFont(scale);
                    Txt(g, name, nf, scale < 0.9 ? cGray : cText, tx, y1 - (scale > 1.05 ? 2 : 0), tw, lh + (scale > 1.05 ? 3 : 0));
                    // 第二行：说明 · 进程数 · 句柄 / 图形资源问题
                    string sub = DescOf(name) ?? "";
                    if (pr != null && pr.Count > 1) sub += (sub.Length > 0 ? " · " : "") + pr.Count + " 个进程";
                    int rl = ResLevel(name);
                    Txt(g, sub, fCN, HasNote(name) ? cText : cGray, tx, y2, tw - (rl >= 1 ? 90 : 0), lh);
                    if (rl >= 1 && pr != null) Txt(g, pr.Gdi + pr.User > 800 && pr.Handles < 20000 ? "GDI " + (pr.Gdi + pr.User) : "句柄 " + pr.Handles.ToString("N0"), fCN, LevelColor(rl), r.Right - 96, y2, 88, lh, tfR);
                    // 内存占用条：程序名这一栏的最下面，从左往右，长度 = 占列表里最大那个程序的比例
                    // 颜色：健康（稳定、没有预警）= 正常色（绿），需要留意 = 黄，出问题 = 红
                    double mb = pr != null ? pr.PrivMB : 0;
                    int bw = r.Right - tx - 10, by = r.Bottom - 6;
                    using (SolidBrush track = new SolidBrush(Color.FromArgb(34, cText))) g.FillRectangle(track, tx, by, bw, 3);   // 底槽用中性的浅灰，不和红色的"出问题"混
                    int fw = (int)Math.Round(bw * Math.Min(1, mb / listMaxMB));
                    if (fw > 0) { int bl = Math.Max(rt != null ? rt.Level : 0, rl); if (bl <= 0 && bigRow) using (SolidBrush ob = new SolidBrush(cBig)) g.FillRectangle(ob, tx, by, fw, 3); else g.FillRectangle(bLv[Lx(Math.Max(0, bl))], tx, by, fw, 3); }
                    return;
                }
                case 1:
                {
                    // 标记：重点监控的像素十字 / 用户加的监控 ◉ / 节能模式的小叶子，排成一排居中
                    List<Action<int>> marks = new List<Action<int>>(); List<int> widths = new List<int>();
                    Rule gr;
                    if (guarded.TryGetValue(name, out gr)) { int gl = GuardLevel(name, gr); marks.Add(x => g.DrawImage(Shield(gl, 18), x, r.Y + (r.Height - 18) / 2)); widths.Add(18); }
                    else if (watched.ContainsKey(name)) { marks.Add(x => Txt(g, "◉", fCN, cCyan, x, r.Y, 16, r.Height, tfC)); widths.Add(16); }
                    if (ecoNames.Contains(name)) { marks.Add(x => Txt(g, "\uE8BE", fMenuIcon, cCyan, x, r.Y, 18, r.Height, tfC)); widths.Add(18); }
                    int mx = r.X + 8;   // 从左边排起：只有一个时也在同一个位置，两个时不会挤到中间
                    for (int k = 0; k < marks.Count; k++) { marks[k](mx); mx += widths[k] + 6; }
                    return;
                }
                case 3:
                {
                    // 内存数字：有问题时用稳定性的颜色（黄 / 红）；没问题时按量级：很小灰、一般白、大偏黄、很大黄
                    double mb = pr != null ? pr.PrivMB : 0;
                    Color mc = rt != null && rt.Level >= 1 ? LevelColor(rt.Level) : bigRow ? cBig : MagColor(mb, 100, 1024, BigMB, 4096);
                    Txt(g, string.Format("{0:N0} MB", mb), mb >= BigMB || (rt != null && rt.Level >= 1) ? fCNb : fCN, mc, r.X + 6, r.Y, r.Width - 14, r.Height, tfR);
                    return;
                }
                case 4:
                case 5:
                {
                    double v = pr == null ? 0 : e.ColumnIndex == 4 ? pr.CpuPct : pr.IoMBs;
                    // 按量级着色：CPU 0.5% / 10% / 25% / 50%，读写 0.1 / 5 / 大量读写 / 3 倍大量读写
                    Color c = e.ColumnIndex == 4 ? MagColor(v, 0.5, 10, 25, 50) : MagColor(v, 0.1, 5, HeavyIoMBs, HeavyIoMBs * 3);
                    Txt(g, e.ColumnIndex == 4 ? v.ToString("N1") + "%" : v.ToString("N1") + " MB/s", fCN, c, r.X + 6, r.Y, r.Width - 14, r.Height, tfR);
                    return;
                }
                case 6:
                    DrawSpark(g, name, rt, new Rectangle(r.X + 12, r.Y + 10, r.Width - 24, r.Height - 20));
                    return;
                case 2:
                {
                    // 稳定性：彩色小标签（正常的用灰色描边，不抢眼）
                    if (rt == null) return;
                    int ml = rt.Level;
                    string tag = rt.Text;
                    // 句柄 / 图形资源有问题：单独的标签（句柄泄漏 / 句柄过多 / 句柄上涨 / 图形资源…），颜色按那个问题的级别
                    string rtag = ResTag(name, rt);
                    if (rtag != null) { tag = rtag; ml = ResLevel(name); }
                    bool big = rtag == null && ml <= 0 && pr != null && pr.PrivMB >= BigMB;   // 没问题但占用大：单独一种标签（不算问题，不改背景色）
                    if (big) tag = "占用大";
                    Size ts = Meas(g, tag, fCNb, new Size(200, 30), tfL);
                    Rectangle pill = new Rectangle(r.X + 8, r.Y + (r.Height - 22) / 2, Math.Min(r.Width - 16, ts.Width + 16), 22);
                    PointF[] poly = CutPoly(pill.X, pill.Y, pill.Width, pill.Height, 6);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Color bigC = cBig;
                    if (ml >= 1) { using (SolidBrush b = new SolidBrush(Color.FromArgb(46, LevelColor(ml)))) g.FillPolygon(b, poly); using (Pen pe = new Pen(LevelColor(ml))) g.DrawPolygon(pe, poly); }
                    else if (big) { using (SolidBrush b = new SolidBrush(Color.FromArgb(24, bigC))) g.FillPolygon(b, poly); using (Pen pe = new Pen(Color.FromArgb(170, bigC))) g.DrawPolygon(pe, poly); }
                    else g.DrawPolygon(pAccDim, poly);
                    g.SmoothingMode = SmoothingMode.None;
                    Txt(g, tag, fCNb, ml >= 1 ? LevelColor(ml) : big ? bigC : ml == 0 ? cCyan : cGray, pill.X, pill.Y, pill.Width, pill.Height, tfC);
                    return;
                }
                case 7:
                {
                    // 判断：第一行结论 / 预测，第二行变化
                    string[] parts = (e.SubItem.Text ?? "").Split('\n');
                    Txt(g, parts[0], lvl >= 1 ? fCNb : fCN, lvl >= 1 ? LevelColor(lvl) : cText, r.X + 8, y1, r.Width - 16, lh);
                    if (parts.Length > 1) Txt(g, parts[1], fCN, cGray, r.X + 8, y2, r.Width - 16, lh);
                    return;
                }
            }
        }
        // 每行内容的缩放：50 MB 以下 0.8 倍，4 GB 以上 1.2 倍，中间按对数平滑过渡
        static double RowScale(double mb)
        {
            double t = (Math.Log(Math.Max(mb, 1)) - Math.Log(50)) / (Math.Log(4096) - Math.Log(50));
            return 0.8 + 0.4 * Math.Max(0, Math.Min(1, t));
        }
        // 名字的字体：只分 5 档，建好缓存起来（每次画都新建字体会漏 GDI 对象）
        Font[] nameFonts = new Font[5];
        Font NameFont(double scale)
        {
            int k = (int)Math.Round((scale - 0.8) / 0.1);
            k = Math.Max(0, Math.Min(4, k));
            float[] pt = { 8f, 8.5f, 9f, 9.75f, 10.5f };   // 文字缩放比图标温和一些：太小的雅黑粗体看不清
            if (nameFonts[k] == null) nameFonts[k] = Keep(Dpi.F("Microsoft YaHei UI", pt[k], FontStyle.Bold));
            return nameFonts[k];
        }
        int sparkHours = 24;   // 走势小图看多久：点列标题在 3 / 12 / 24 小时之间切换
        // 24 小时走势小图：看门猫每 10 分钟记一个点；还没有长期记录的用窗口打开后的实时数据
        void DrawSpark(Graphics g, string name, Rating rt, Rectangle box)
        {
            List<double> v = new List<double>();
            List<HistPt> h;
            if (hist.TryGetValue(name, out h) && h.Count >= 3) { DateTime from = DateTime.Now.AddHours(-sparkHours); foreach (HistPt p in h) if (p.T >= from) v.Add(p.MB); }
            if (v.Count < 3) v.Clear();
            if (v.Count == 0) { Ring ring; if (series.TryGetValue(name, out ring)) for (int i = 0; i < ring.Count; i++) v.Add(ring.ValueAt(i)); }
            if (v.Count < 3) { Txt(g, "-", fCN, cGray, box.X, box.Y, box.Width, box.Height, tfC); return; }
            // 点太多时按格子宽度抽样
            int n = Math.Min(v.Count, Math.Max(8, box.Width / 2));
            double lo = v.Min(), hi = v.Max(), span = Math.Max(hi - lo, Math.Max(hi * 0.05, 1));
            PointF[] pts = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                double val = v[(int)((long)i * (v.Count - 1) / (n - 1))];
                pts[i] = new PointF(box.X + box.Width * i / (float)(n - 1), box.Bottom - 1 - (float)((box.Height - 2) * (val - lo) / span));
            }
            int li = rt != null && rt.Level >= 1 ? Lx(rt.Level) : 0;   // 正常的用健康色（绿），之前用的暗红 1 像素线在深色底上几乎看不见
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pe = new Pen(Color.FromArgb(li == 0 ? 190 : 255, LevelColor(li == 3 ? -1 : li)), 1.6f)) { pe.LineJoin = LineJoin.Round; g.DrawLines(pe, pts); }
            g.FillRectangle(bLv[li], pts[n - 1].X - 2, pts[n - 1].Y - 2, 4, 4);
            g.SmoothingMode = SmoothingMode.None;
        }
        // 列宽自适应（两个列表用同一套宽度，上下对得齐）
        //   标记列：按两个列表里一行最多有几个标记（十字 / ◉ / 叶子）来定，没有标记时很窄
        //   其他列：基准宽度按列表宽度等比缩放（不小于各自的最小宽度），剩下的给"程序"和"判断"
        static readonly int[] ColBase = { 230, 0, 96, 92, 70, 96, 128, 190 }, ColMin = { 180, 0, 84, 80, 58, 84, 96, 150 };
        string fitKey = "";
        // 用户手动拖了某一列：最后一列（判断）补满剩下的宽度
        static void FillLastColumn(ListView l)
        {
            int n = l.Columns.Count, sum = 0;
            for (int i = 0; i < n - 1; i++) sum += l.Columns[i].Width;
            int want = Math.Max(Dpi.D(100), l.ClientSize.Width - sum - 2);
            if (l.Columns[n - 1].Width != want) l.Columns[n - 1].Width = want;
        }
        void FitColumns()
        {
            if (lv == null || lv.Columns.Count < ColCount) return;
            int marks = 0;
            foreach (string n in rows.Keys)
            {
                int k = (guarded.ContainsKey(n) || watched.ContainsKey(n) ? 1 : 0) + (ecoNames.Contains(n) ? 1 : 0);
                if (k > marks) marks = k;
            }
            int markW = marks == 0 ? 12 : 16 + marks * 18 + (marks - 1) * 6;
            int avail = Dpi.L(lv.ClientSize.Width) - 2 - markW;
            // 只在列表宽度或标记数变了时重算：每 5 秒刷新都重算的话，用户手动拖过的列宽会被马上改回去
            string key = avail + "|" + markW;
            if (key == fitKey) return;
            fitKey = key;
            int baseSum = ColBase.Sum();
            double k0 = Math.Max(0.6, Math.Min(1.0, avail / (double)baseSum));   // 窄了就一起缩（不放大固定列，只放大程序和判断）
            int[] w = new int[ColCount];
            for (int c = 0; c < ColCount; c++) w[c] = c == 1 ? markW : Math.Max(ColMin[c], (int)(ColBase[c] * k0));
            int extra = avail + markW - w.Sum();
            if (extra > 0)
            {
                // 变宽时：先让"判断"放得下大部分文字（到 420），再给程序名一点，然后拉长 24 小时走势（最多再长 260），还多就按原来的比例分
                int g7 = Math.Min(extra, Math.Max(0, 420 - w[7])); w[7] += g7; extra -= g7;
                int g0 = Math.Min(extra / 4, Math.Max(0, 300 - w[0])); w[0] += g0; extra -= g0;
                int g6 = Math.Min(extra, 260); w[6] += g6; extra -= g6;
                w[0] += extra * 2 / 5; w[7] += extra - extra * 2 / 5;
            }
            else w[7] = Math.Max(ColMin[7], w[7] + extra);
            foreach (ListView l in new ListView[] { lv, lvG })
                if (l != null) for (int c = 0; c < ColCount; c++) if (l.Columns[c].Width != Dpi.D(w[c])) l.Columns[c].Width = Dpi.D(w[c]);
        }

        // ---------- 走势图：内存 / CPU / 磁盘 / 看门猫 / 选中的程序 ----------
        Line RingLine(string key, int level, string label)
        {
            Ring r;
            if (!series.TryGetValue(key, out r) || r.Count < 2) return null;
            Line ln = new Line(); int n = r.Count; ln.T = new long[n]; ln.V = new double[n]; ln.Level = level; ln.Name = label;
            for (int i = 0; i < n; i++) { ln.T[i] = r.TimeAt(i); ln.V[i] = r.ValueAt(i); }
            return ln;
        }
        Line HistLine<TItem>(IList<TItem> items, Func<TItem, DateTime> time, Func<TItem, double> val, int level, string label)
        {
            if (items == null || items.Count < 2) return null;
            Line ln = new Line(); int n = items.Count; ln.T = new long[n]; ln.V = new double[n]; ln.Level = level; ln.Name = label;
            for (int i = 0; i < n; i++) { ln.T[i] = time(items[i]).ToUniversalTime().Ticks; ln.V[i] = val(items[i]); }
            return ln;
        }
        // 长时间范围：看门猫的记录（10 分钟 / 1 小时一个点）后面接上窗口的实时数据（5 秒一个点），最右边一直是现在
        static Line Join(Line h, Line live)
        {
            if (live == null) return h;
            if (h == null) return live;
            long last = h.T[h.T.Length - 1];
            int k = Array.FindIndex(live.T, t => t > last);
            if (k < 0) return h;
            int n = h.T.Length, m = live.T.Length - k;
            Line o = new Line(); o.Level = h.Level; o.Name = h.Name; o.Right = h.Right;
            o.T = new long[n + m]; o.V = new double[n + m];
            Array.Copy(h.T, o.T, n); Array.Copy(h.V, o.V, n);
            Array.Copy(live.T, k, o.T, n, m); Array.Copy(live.V, k, o.V, n, m);
            return o;
        }
        static Line Scale(Line l, Func<double, double> f) { if (l != null) for (int i = 0; i < l.V.Length; i++) l.V[i] = f(l.V[i]); return l; }
        ChartData GetChartData(string range)
        {
            ChartData d = GetChartData0(range);
            if (RangeHours[range] > 1 && d.Lines.Count > 0 && d.Note.Length > 0 && !d.Note.StartsWith("窗口打开期间") && !d.Note.StartsWith("看门猫做什么"))
                d.Note += " · 最近一段接窗口的实时数据（5 秒一个点）";
            return d;
        }
        ChartData GetChartData0(string range)
        {
            bool lng = RangeHours[range] > 1;   // 1 小时以内用窗口的实时数据（5 秒一个点），更长用看门猫的记录（10 分钟一个点）
            bool week = range == "7d";          // 7 天：看门猫记录按小时汇总（每小时一个点）
            ChartData d = new ChartData();
            const string live = "窗口打开期间每 5 秒一个点";
            string rec = week ? "看门猫的记录，每小时一个点（程序取这一小时的最低值）" : "看门猫每 10 分钟记录一次", inst = week ? "看门猫的记录，每小时的平均值" : "看门猫检查时的瞬间值";
            List<SysRow> sys = week ? sysLong : this.sys;
            Dictionary<string, List<HistPt>> hist = week ? histLong : this.hist, histH = week ? histHLong : this.histH;
            switch (chartMode)
            {
                case "mem":
                    d.Title = "整机内存占用"; d.Unit = "GB"; d.Note = lng ? rec : live;
                    d.Lines.Add(lng ? Join(HistLine(sys, x => x.T, x => x.UsedMB / 1024, 0, "已用"), RingLine("sys:mem", 0, "已用")) : RingLine("sys:mem", 0, "已用"));
                    if (memPct)
                    {
                        // 黄色线：占总内存的百分比，用右侧固定的 0–100% 刻度，一眼看出离满还有多远
                        double totalGB = Native.Mem().ullTotalPhys / 1073741824.0;
                        Line livePct = Scale(RingLine("sys:mem", 1, "占比"), v => v / totalGB * 100);
                        Line pl = lng ? Join(HistLine(sys, x => x.T, x => x.UsedMB / 1024 / totalGB * 100, 1, "占比"), livePct) : livePct;
                        if (pl != null) { pl.Right = true; d.Lines.Add(pl); }
                    }
                    break;
                case "cpu":
                    d.Title = "CPU 占用"; d.Unit = "%"; d.FixedMax = 100; d.Note = lng ? inst : live;
                    d.Lines.Add(lng ? Join(HistLine(sys, x => x.T, x => x.CpuPct, 0, "CPU"), RingLine("sys:cpu", 0, "CPU")) : RingLine("sys:cpu", 0, "CPU"));
                    break;
                case "disk":
                    d.Title = "磁盘读写"; d.Unit = "MB/s"; d.Note = lng ? inst : live;
                    if (lng)
                    {
                        List<SysRow> v2 = sys.Where(x => x.HasDisk).ToList();
                        d.Lines.Add(Join(HistLine(v2, x => x.T, x => x.DiskR, 0, "读"), RingLine("sys:dr", 0, "读"))); d.Lines.Add(Join(HistLine(v2, x => x.T, x => x.DiskW, 1, "写"), RingLine("sys:dw", 1, "写")));
                    }
                    else { d.Lines.Add(RingLine("sys:dr", 0, "读")); d.Lines.Add(RingLine("sys:dw", 1, "写")); }
                    break;
                case "dog":
                    d.Note = "看门猫做什么：每 10 分钟在后台运行约 5 秒 → ① 按规则检查，超过上限的自动修复  ② 记录各程序内存，用来判断稳定性 → 然后退出，不常驻内存";
                    if (lng) { d.Title = "看门猫每次检查耗时"; d.Unit = "秒"; d.Lines.Add(HistLine(sys, x => x.T, x => x.RunMs / 1000, 0, "耗时")); }
                    else { d.Title = "本监控窗口自身内存"; d.Unit = "MB"; d.Lines.Add(RingLine("sys:self", 0, "本窗口")); }
                    break;
                case "kernel":
                    {
                        List<SysRow> k = sys.Where(x => x.HasKernel).ToList();
                        if (lng && k.Count < 2) d.Msg = "看门猫从这个版本才开始记录内核内存和句柄总数（每 10 分钟一次），过一段时间就有了；可以先看\"30 分钟 / 1 小时\"的实时数据。";
                        if (kernelMetric == "total")
                        {
                            d.Title = "全系统句柄总数"; d.Unit = "万"; d.Note = lng ? rec : live;
                            Line liveH = Scale(RingLine("sys:hnd", 0, "句柄"), v => v / 10000);
                            d.Lines.Add(lng ? Join(HistLine(k, x => x.T, x => x.Handles / 10000, 0, "句柄"), liveH) : liveH);
                            break;
                        }
                        d.Title = "内核内存池（驱动用的内存）"; d.Unit = "MB"; d.Note = KernelNote();
                        d.Lines.Add(lng ? Join(HistLine(k, x => x.T, x => x.PoolP, 0, "分页池"), RingLine("sys:kp", 0, "分页池")) : RingLine("sys:kp", 0, "分页池"));
                        d.Lines.Add(lng ? Join(HistLine(k, x => x.T, x => x.PoolN, 1, "非分页池"), RingLine("sys:kn", 1, "非分页池")) : RingLine("sys:kn", 1, "非分页池"));
                        break;
                    }
                default:
                    if (selected == null) { d.Note = "点选列表里的程序看它的内存走势；点上面的卡片看整机内存 / CPU / 磁盘 / 内核 / 看门猫"; break; }
                    string desc = DescOf(selected) ?? "-";
                    d.Title = selected + "  ·  " + desc; d.Note = lng ? rec : live;
                    if (procMetric == "hnd")
                    {
                        d.Unit = "个"; List<HistPt> hh; histH.TryGetValue(selected, out hh);
                        if (lng && (hh == null || hh.Count < 2)) d.Msg = "看门猫只记录内存前 30 和句柄最多的 10 个程序的句柄数（从这个版本开始），这个程序还没有长期记录；请选\"30 分钟\"或\"1 小时\"。";
                        d.Lines.Add(lng ? Join(HistLine(hh, x => x.T, x => x.MB, 0, "句柄"), RingLine("hnd:" + selected, 0, "句柄")) : RingLine("hnd:" + selected, 0, "句柄"));
                        break;
                    }
                    if (procMetric == "gui")
                    {
                        d.Unit = "个"; d.Note = live + " · GDI / USER 单个进程上限各 1 万个";
                        if (lng) d.Msg = "看门猫的记录里没有 GDI / USER（要额外开销），只有窗口的实时数据，请选\"30 分钟\"或\"1 小时\"。";
                        else { d.Lines.Add(RingLine("gdi:" + selected, 0, "GDI")); d.Lines.Add(RingLine("usr:" + selected, 1, "USER")); }
                        break;
                    }
                    if (procMetric == "cpu" || procMetric == "io")
                    {
                        // 看门猫的记录里每个程序只有内存，CPU / 读写只有窗口的实时数据
                        bool cpu = procMetric == "cpu";
                        d.Unit = cpu ? "%" : "MB/s"; d.Zero = true; d.Note = live;
                        if (lng) d.Msg = "看门猫的记录里每个程序只记了内存；程序的 CPU 和读写只有窗口的实时数据，请选\"30 分钟\"或\"1 小时\"。";
                        else d.Lines.Add(RingLine((cpu ? "cpu:" : "io:") + selected, 0, cpu ? "CPU" : "读写"));
                        break;
                    }
                    d.Unit = "MB";
                    List<HistPt> hl; hist.TryGetValue(selected, out hl);
                    d.Lines.Add(lng ? Join(HistLine(hl, x => x.T, x => x.MB, 0, "内存"), RingLine(selected, 0, "内存")) : RingLine(selected, 0, "内存"));
                    break;
            }
            d.Lines.RemoveAll(l => l == null);
            return d;
        }
        void PaintChart(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics; int w = chart.LW, h = chart.LH;
            g.FillRectangle(bBg, 0, 0, w, h);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PointF[] poly = CutPoly(0.5f, 0.5f, w - 1.5f, h - 2, 16);
            g.FillPolygon(bPanel, poly);
            Scanlines(g, w, h);
            g.DrawPolygon(pAcc, poly);
            g.FillRectangle(bAcc, 0, 0, 46, 4);
            string range = RangeHours.ContainsKey(chartRange) ? chartRange : "30m";
            ChartData data = GetChartData(range);
            Txt(g, "// TREND", fTagB, cAccent, 12, 8, 70, 20);
            // 右上角范围切换：近 30 分钟 / 1 / 3 / 12 / 24 小时
            int rw = 58, gap = 4;
            int x = w - 24 - RangeKeys.Length * (rw + gap) + gap;
            Txt(g, "近", fCN, cGray, x - 26, 7, 22, 20, tfR);
            int titleEnd = x - 34;
            // 选中程序时：内存 / CPU / 读写 切换；整机内存时：显示 / 隐藏百分比线
            List<object[]> mrects = new List<object[]>();
            if (chartMode == "mem")
            {
                int mw = 76, mx = x - 40 - mw;
                if (memPct) { g.FillRectangle(bLv[1], mx, 7, mw, 20); Txt(g, "% 占比 ON", fCNb, cBg, mx, 7, mw, 20, tfC); }
                else { g.DrawRectangle(pAccDim, mx, 7, mw, 20); Txt(g, "% 占比", fCN, cYellow, mx, 7, mw, 20, tfC); }
                mrects.Add(new object[] { mx, mx + mw, "pct" });
                titleEnd = mx - 10;
            }
            string[][] tabs = chartMode == "proc" && selected != null ? ProcMetrics : chartMode == "kernel" ? KernelMetrics : null;
            if (tabs != null)
            {
                string cur = chartMode == "kernel" ? kernelMetric : procMetric;
                int mw = chartMode == "kernel" ? 60 : 48, split = chartMode == "kernel" ? 17 : 0, mx = x - 40 - tabs.Length * (mw + 4) - split;
                titleEnd = mx - 10;
                foreach (string[] m in tabs)
                {
                    bool det = m[0] == "detail";
                    if (det) { g.FillRectangle(bDimLine, mx + split / 2 - 2, 9, 1, 16); mx += split; }   // "明细"不是另一种走势，是下面单独一块的开关，和前两个隔开
                    if (det ? poolOpen : cur == m[0]) { g.FillRectangle(bAcc, mx, 7, mw, 20); Txt(g, m[1], fCNb, cBg, mx, 7, mw, 20, tfC); }
                    else { g.DrawRectangle(pAccDim, mx, 7, mw, 20); Txt(g, m[1], fCN, cAccent, mx, 7, mw, 20, tfC); }
                    mrects.Add(new object[] { mx, mx + mw, m[0] }); mx += mw + 4;
                }
            }
            metricRects = mrects;
            Txt(g, data.Title, fCNb, cText, 84, 8, titleEnd - 84, 20);
            List<object[]> rects = new List<object[]>();
            foreach (string key in RangeKeys)
            {
                if (range == key) { g.FillRectangle(bLv[0], x, 7, rw, 20); Txt(g, RangeLabel[key], fCNb, cBg, x, 7, rw, 20, tfC); }
                else { g.DrawRectangle(pAcc, x, 7, rw, 20); Txt(g, RangeLabel[key], fCN, cAccent, x, 7, rw, 20, tfC); }
                rects.Add(new object[] { x, x + rw, key }); x += rw + gap;
            }
            rangeRects = rects;
            long end = DateTime.UtcNow.Ticks, spanT = TimeSpan.FromHours(RangeHours[range]).Ticks, begin = end - spanT;
            // 只留在这段时间里至少有 2 个点的线
            List<Line> lines = data.Lines.Where(l => l.T.Count(t => t >= begin) >= 2).ToList();
            bool right = lines.Any(l => l.Right);
            const int L = 70, T = 36, B = 42;
            int R = right ? 54 : 24;
            int pw = w - L - R, ph = h - T - B;
            Txt(g, data.Note, fCN, cGray, 14, h - 22, w - 200, 16);
            if (lines.Count == 0)
            {
                string msg = data.Msg != null ? data.Msg : chartMode == "proc" && selected == null ? data.Note
                    : RangeHours[range] <= 1 ? "实时数据还不够：窗口每 5 秒记录一个点，稍等片刻；或者选\"3 小时\"以上，看看门猫的记录。"
                    : "这段时间还没有看门猫的记录（每 10 分钟记录一次）。可以先看\"30 分钟 / 1 小时\"的实时数据，或者选更长的时间。";
                Txt(g, msg, fCN, cGray, 14, 44, w - 28, 40, tfW);
                return;
            }
            double max = 0, min = double.MaxValue;
            foreach (Line ln in lines) for (int i = 0; i < ln.V.Length; i++) { if (ln.T[i] < begin || ln.Right) continue; max = Math.Max(max, ln.V[i]); min = Math.Min(min, ln.V[i]); }
            if (min == double.MaxValue) min = 0;
            double lo, hi;
            if (data.FixedMax > 0) { lo = 0; hi = data.FixedMax; }
            else if (data.Zero) { lo = 0; hi = Math.Max(max * 1.15, 1); }
            else { double pad = Math.Max((max - min) * 0.15, Math.Max(max * 0.02, 0.5)); lo = Math.Max(0, min - pad); hi = max + pad; }
            string fmt = hi - lo < 10 ? "{0:N1}" : "{0:N0}";   // 范围小时多显示一位小数，免得刻度重复
            for (int i = 0; i <= 3; i++)
            {
                float y = T + ph * i / 3f;
                g.DrawLine(pGrid, L, y, L + pw, y);
                Txt(g, string.Format(fmt, hi - (hi - lo) * i / 3) + " " + data.Unit, fSmall, cGray, 4, y - 9, L - 10, 18, tfR);
                if (right) Txt(g, string.Format("{0:N0}%", 100 - 100 * i / 3.0), fSmall, cYellow, L + pw + 6, y - 9, R - 8, 18);
            }
            int ticks = range == "3h" || range == "12h" ? 6 : range == "7d" ? 7 : 4;
            for (int k = 0; k <= ticks; k++)
            {
                float tx = L + pw * k / (float)ticks;
                g.DrawLine(pGrid, tx, T, tx, T + ph);
                DateTime lt = new DateTime(begin + spanT * k / ticks, DateTimeKind.Utc).ToLocalTime();
                Txt(g, lt.ToString(range == "7d" ? "MM-dd HH:mm" : "HH:mm"), fSmall, cGray, tx - 34, T + ph + 4, 68, 16, tfC);
            }
            g.SetClip(new RectangleF(L, T, pw, ph));
            foreach (Line ln in lines)
            {
                int li = Lx(ln.Level);
                List<PointF> pts = new List<PointF>();
                for (int i = 0; i < ln.V.Length; i++)
                {
                    if (ln.T[i] < begin) continue;
                    double fy = ln.Right ? ln.V[i] / 100 : (ln.V[i] - lo) / (hi - lo);
                    pts.Add(new PointF((float)(L + pw * (double)(ln.T[i] - begin) / spanT), (float)(T + ph * (1 - fy))));
                }
                if (pts.Count < 2) continue;
                PointF[] arr = pts.ToArray();
                if (lines.Count(l => !l.Right) == 1 && !ln.Right)
                {
                    List<PointF> area = new List<PointF>();
                    area.Add(new PointF(arr[0].X, T + ph)); area.AddRange(arr); area.Add(new PointF(arr[arr.Length - 1].X, T + ph));
                    g.FillPolygon(bFill[li], area.ToArray());
                }
                g.DrawLines(pGlow[li], arr);
                g.DrawLines(pCore[li], arr);
                ln.LastPt = arr[arr.Length - 1];
            }
            g.ResetClip();
            // 末端数值 + 多条线时的图例
            int ly = 50;
            foreach (Line ln in lines)
            {
                if (ln.LastPt == null) continue;
                int li = Lx(ln.Level); PointF lp = ln.LastPt.Value;
                g.FillRectangle(bLv[li], lp.X - 4, lp.Y - 4, 8, 8);
                string txt = ln.Right ? string.Format("{0:N1} %", ln.V[ln.V.Length - 1]) : string.Format(fmt, ln.V[ln.V.Length - 1]) + " " + data.Unit;
                if (lines.Count > 1) { Txt(g, ln.Name + " " + txt, fTagB, LevelColor(ln.Level), L + 8, ly, 160, 18); ly += 18; }
                else Txt(g, txt, fTagB, LevelColor(ln.Level), lp.X - 130, lp.Y - 26, 124, 20, tfR);
                g.DrawLine(pCyanDash, lp.X, lp.Y + 6, lp.X, T + ph);   // 末端准星线
            }
            Txt(g, "TRND-05 // 0x5452", fSmall, cRedDim, w - 180, h - 22, 166, 16, tfR);
        }
        void ChartClick(object s, MouseEventArgs e)
        {
            if (e.Y < 4 || e.Y > 30) return;
            foreach (object[] r in metricRects)
                if (e.X >= (int)r[0] && e.X < (int)r[1])
                {
                    if ((string)r[2] == "pct") memPct = !memPct; else if ((string)r[2] == "detail") { SetPoolOpen(!poolOpen); return; } else if (chartMode == "kernel") kernelMetric = (string)r[2]; else procMetric = (string)r[2];
                    chart.Invalidate(); return;
                }
            foreach (object[] r in rangeRects)
                if (e.X >= (int)r[0] && e.X < (int)r[1]) { chartRange = (string)r[2]; chart.Invalidate(); break; }
        }

        // ---------- 状态栏 ----------
        void PaintStatus(object s, PaintEventArgs e)
        {
            Graphics g = e.Graphics; int w = status.LW, h = status.LH;
            g.FillRectangle(bBg, 0, 0, w, h);
            g.DrawLine(pAccDim, 0, 0, w, 0);
            g.FillRectangle(bHaz, 12, 9, 22, 10);
            string txt = string.Format("每 5 秒刷新 · 实时数据 {3} 条 · 像素十字 = 重点监控 · 右键程序可写备注、降低性能消耗、让看门猫监控它",
                selfMB, selfCpu, selfGdi, series.Count, Theme.OkName);
            Txt(g, txt, fCN, cGray, 42, 0, w - 54, h);
        }

        // ---------- 按钮 ----------
        Button NewBtn(Control parent, string text, int x, int y, int w, EventHandler onClick, bool primary)
        {
            Button b = new Button();
            b.Text = text; b.SetBounds(Dpi.D(x), Dpi.D(y), Dpi.D(w), Dpi.D(28));
            b.FlatStyle = FlatStyle.Flat; b.Font = fCNb; b.Cursor = Cursors.Hand;
            b.BackColor = primary ? cPrimary : cPanel;
            b.ForeColor = primary ? cText : cAccent;
            b.FlatAppearance.BorderColor = cAccent; b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.MouseOverBackColor = cSel;
            b.FlatAppearance.MouseDownBackColor = cSelDown;
            b.Click += onClick;
            parent.Controls.Add(b);
            return b;
        }
        void BuildButtons()
        {
            // 选中程序的按钮：主按钮的文字随规则变化（命中规则时显示对应的修复方法）
            // 选中程序的三个按钮排一行，贴在面板底部（面板高度会变）
            btnPrimary = NewBtn(detail, "重启这个程序", 14, 0, 174, delegate { FixSelected(); }, true);
            btnKill = NewBtn(detail, "结束", 194, 0, 72, delegate { KillTarget(selected); }, false);
            btnOpen = NewBtn(detail, "打开位置", 272, 0, 76, delegate { OpenLocation(selected); }, false);
            // 第二排：找原因用的工具（需要管理员确认，结果用记事本打开）
            btnAnalyze = NewBtn(detail, "分析内存泄漏", 14, 0, 128, delegate { AnalyzeSelected(); }, false);
            btnCapture = NewBtn(detail, "记录句柄现场", 148, 0, 108, delegate { CaptureSelected(); }, false);
            btnReport = NewBtn(detail, "看报告", 262, 0, 86, delegate { OpenIncident(selected); }, false);
            LayoutDetailButtons();
            BuildActions();   // 操作区：自己画的图标卡片（Monitor.ActionsPanel.cs）
        }
        // ---- 找原因的工具（右键菜单和"选中的程序"里的按钮共用）----
        void AnalyzeSelected()
        {
            if (selected == null) { Say("先在列表里选一个程序。"); return; }
            if (RunAdmin("Analyze-Leak.ps1", TargetArgs(selected))) ReloadSoon(70);
        }
        void CaptureSelected()
        {
            if (selected == null) { Say("先在列表里选一个程序。"); return; }
            if (RunAdmin("Capture-Handles.ps1", TargetArgs(selected))) ReloadSoon(15);
        }
        // 服务按进程号找，普通程序按名字找；做完打开结果
        Dictionary<string, object> TargetArgs(string name)
        {
            ProcRow r;
            return name.StartsWith("svc:") && rows.TryGetValue(name, out r) ? A("Id", r.Pid.ToString(), "Open", true) : A("Name", name, "Open", true);
        }
        void OpenIncident(string name)
        {
            string f; if (name != null && incidents.TryGetValue(name, out f) && File.Exists(f)) StartShell("notepad.exe", "\"" + f + "\"");
            else Say("这个程序还没有分析报告或句柄现场记录。点\"分析内存泄漏\"或\"记录句柄现场\"生成一份。");
        }
        void LayoutDetailButtons()
        {
            if (btnPrimary == null) return;
            int y = Math.Max(184, detail.LH - 42), y1 = Dpi.D(y), y2 = Dpi.D(y - 34);
            foreach (Button b in new[] { btnPrimary, btnKill, btnOpen }) if (b.Top != y1) b.Top = y1;
            foreach (Button b in new[] { btnAnalyze, btnCapture, btnReport }) if (b.Top != y2) b.Top = y2;
        }
        // 右侧栏按窗口高度动态分配（操作区固定）：
        //   1. 先保证"选中的程序"的文字不被按钮压住、体检结论至少放得下第一个问题；
        //   2. 放不下时"当前用户"收起设备信息那几行（CPU / 显卡 / 内存）；
        //   3. 再给体检结论放下全部问题 + 后台检查趋势图（常规高度）；
        //   4. 还有多的（选了程序时先留 160 给它的小走势图）：依次给"当前用户"放大并拉开行距、趋势图长到上限、操作区拉开间距；
        //      每块都有上限，不会被拉得空荡荡，全部到上限后剩下的才归"选中的程序"
        const int LogChartPref = 124, LogChartMax = 172, ActionsBase = 236, ActionsMax = 276;
        void LayoutSide()
        {
            if (side == null || diag == null || profile == null) return;
            int avail = Dpi.L(side.ClientSize.Height) - 10 - 10 - 10 - ActionsBase;
            if (avail <= 0) return;
            int head = DogY + DogH + 8 + 48;
            int diagMin = head + (issues.Count > 0 ? 36 + 24 : 12);
            bool hasLog = sys.Count >= 2;
            int diagFixed = head + issues.Count * 38 + 12;
            int detNeed = DetailNeed();
            ProcRow sr; bool sel = selected != null && rows.TryGetValue(selected, out sr);
            int prof = avail - ProfileH >= diagMin + detNeed ? ProfileH : ProfileMini;
            int rest = avail - prof - detNeed;
            int diagWant = diagFixed + (hasLog ? LogChartPref : 0);
            int hgt = Math.Max(diagMin, Math.Min(diagWant, rest));
            if (hasLog && hgt > diagFixed && hgt - diagFixed - 6 < 64) hgt = Math.Max(diagMin, diagFixed);   // 图表放不下就不留那一截空白，让给下面
            int left = Math.Max(0, rest - hgt), act = ActionsBase;
            int spare = sel ? Math.Max(0, left - 160) : left;
            if (spare > 0 && prof == ProfileH) { int add = Math.Min(spare, ProfileMax - ProfileH); prof += add; spare -= add; }
            if (spare > 0 && hasLog && hgt >= diagWant) { int add = Math.Min(spare, LogChartMax - LogChartPref); hgt += add; spare -= add; }
            if (spare > 0) { int add = Math.Min(spare, ActionsMax - ActionsBase); act += add; spare -= add; }
            sideActT = act;
            sideProfT = prof; sideDiagT = hgt;
            // 自测截图时直接到位；平时用一个短动画过渡（约 150 毫秒，只在高度要变时才跑定时器）
            if (selfTest || !Visible) { SetSideHeights(prof, hgt, act); return; }
            if (sideAnim == null)
            {
                sideAnim = new Timer(); sideAnim.Interval = 15;
                sideAnim.Tick += delegate
                {
                    int p = Step(Dpi.L(profile.Height), sideProfT), d = Step(Dpi.L(diag.Height), sideDiagT), a = Step(Dpi.L(actions.Height), sideActT);
                    SetSideHeights(p, d, a);
                    if (p == sideProfT && d == sideDiagT && a == sideActT) sideAnim.Stop();
                };
            }
            if ((profile.Height != Dpi.D(prof) || diag.Height != Dpi.D(hgt) || actions.Height != Dpi.D(act)) && !sideAnim.Enabled) sideAnim.Start();
        }
        Timer sideAnim; int sideProfT, sideDiagT, sideActT = ActionsBase;
        // 每帧走剩下距离的 35%（先快后慢），差 2 像素以内直接到位
        static int Step(int cur, int target) { int d = target - cur; return Math.Abs(d) <= 2 ? target : cur + (int)Math.Round(d * 0.35); }
        void SetSideHeights(int prof, int hgt, int act)
        {
            prof = Dpi.D(prof); hgt = Dpi.D(hgt); act = Dpi.D(act);   // 传进来的是逻辑像素
            if (profile.Height == prof && diag.Height == hgt && actions.Height == act) return;
            side.SuspendLayout();
            if (actions.Height != act) actions.Height = act;
            if (profile.Height != prof) { profile.Height = prof; profile.Invalidate(); }
            if (diag.Height != hgt) diag.Height = hgt;
            side.ResumeLayout(true);
        }
        // "选中的程序"至少要多高：文字内容 + 下面两排按钮（84），和 PaintDetail 里的排法对应
        int DetailNeed()
        {
            ProcRow r;
            if (selected == null || !rows.TryGetValue(selected, out r)) return 96;
            int top;
            if (hitByTarget.ContainsKey(selected)) top = 200;
            else if (resIssues.ContainsKey(selected)) top = 204;
            else if (GetRating(selected, r.PrivMB).Forecast.Length > 0) top = 170;
            else if (IsBrowser(selected)) top = 186;
            else top = 148;
            return top + 84;
        }
        static void SetText(Control c, string text) { if (c.Text != text) c.Text = text; }   // 文字真的变了才改，避免无谓重绘
        void UpdateDetailButtons()
        {
            Hit hit = null; if (selected != null) hitByTarget.TryGetValue(selected, out hit);
            if (hit == null) hit = FixHitFor(selected);   // 没超上限但有专项修复：按钮也写专项修复的做法
            string t = hit != null ? (hit.Rule.FixType == "none" ? "查看建议：" : "修复：") + hit.Rule.FixLabel
                : selected != null && selected.StartsWith("svc:") ? "重启这个服务" : "重启这个程序";
            SetText(btnPrimary, t);
            // 没选程序（或选的程序已经退出）时这几个按钮没有对象可用，藏起来，也免得面板矮时被裁掉一半
            ProcRow sr; bool on = selected != null && rows.TryGetValue(selected, out sr);
            foreach (Button b in new[] { btnPrimary, btnKill, btnOpen, btnAnalyze, btnCapture, btnReport }) if (b.Visible != on) b.Visible = on;
            LayoutSide();   // 不同程序要显示的内容多少不一样
            SetText(btnReport, selected != null && incidents.ContainsKey(selected) ? "看报告 ●" : "看报告");   // ● = 已经有报告
        }

        // ---------- 右键菜单 ----------
        ToolStripMenuItem MenuItem(ContextMenuStrip m, string text, EventHandler onClick)
        {
            ToolStripMenuItem i = new ToolStripMenuItem(text); i.ForeColor = cText; i.Click += onClick; m.Items.Add(i); return i;
        }

        // ---------- 托盘：图标一直在托盘里；点关闭 / 最小化只是把窗口藏起来，在后台继续记录 ----------
        void BuildTray()
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplayChanged;   // 静态事件：Dispose 里一定要取消，否则窗口对象永远释放不掉
            tray = new NotifyIcon(); tray.Icon = formIcon ?? SystemIcons.Application; tray.Text = "WatchCat"; tray.Visible = true;
            trayMenu = new ContextMenuStrip(); trayMenu.Renderer = menu.Renderer; trayMenu.Font = fCN;
            ToolStripMenuItem open = MenuItem(trayMenu, "打开 WatchCat", delegate { ShowFromTray(); }); open.Font = fCNb;
            BuildDiskTray();
            MenuItem(trayMenu, "退出", delegate { reallyExit = true; Close(); });
            tray.ContextMenuStrip = trayMenu;
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowFromTray(); };
            Resize += delegate
            {
                if (WindowState == FormWindowState.Minimized) { if (Visible) HideToTray(); }
                else lastState = WindowState;
            };
            // 点右上角关闭 = 缩到托盘；只有托盘菜单的"退出"、关机 / 注销才真正退出
            FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (!reallyExit && (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None)) { e.Cancel = true; HideToTray(); }
            };
        }
        // 最小（也是默认）窗口尺寸 Dpi.MinW × MinH；小屏幕上 Dpi.Init 已经把界面等比缩小到放得下，这里再按屏幕兜底
        static Size MinWindowSize(Rectangle wa) { return new Size(Math.Min(Dpi.D(Dpi.MinW), wa.Width), Math.Min(Dpi.D(Dpi.MinH), wa.Height)); }
        void HideToTray()
        {
            Hide();
            if (!trayTipShown) { trayTipShown = true; tray.ShowBalloonTip(3000, "WatchCat 在托盘里继续记录", "点托盘图标重新打开。要退出：右键托盘图标 → 退出。", ToolTipIcon.Info); }
        }
        void ShowFromTray()
        {
            bool wasHidden = !Visible;
            // 窗口藏在托盘时，它所在的显示器被关掉 / 拔掉，Windows 不会帮藏起来的窗口挪位置：先挪到还开着的屏幕上再显示
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            Rectangle nb = OnScreen(Bounds, Screen.AllScreens.Select(x => x.WorkingArea).ToArray(), Screen.FromPoint(Cursor.Position).WorkingArea);
            if (nb != Bounds) Bounds = nb;
            Show(); WindowState = lastState; Activate();
            if (wasHidden) { ResetView(); RefreshAll(); }
        }
        // 显示器开关、插拔、改分辨率时：窗口开着而且整个跑到看不见的地方，也挪回来
        void DisplayChanged(object s, EventArgs e)
        {
            if (!Visible || WindowState == FormWindowState.Minimized) return;
            BeginInvoke((MethodInvoker)delegate
            {
                bool max = WindowState == FormWindowState.Maximized;
                Size minS = MinWindowSize(Screen.FromControl(this).WorkingArea); if (MinimumSize != minS) MinimumSize = minS;   // 换了分辨率 / 屏幕
                Rectangle cur = max ? RestoreBounds : Bounds;
                Rectangle nb = OnScreen(cur, Screen.AllScreens.Select(x => x.WorkingArea).ToArray(), Screen.FromPoint(Cursor.Position).WorkingArea);
                if (nb == cur) return;
                if (max) WindowState = FormWindowState.Normal;
                Bounds = nb;
                if (max) WindowState = FormWindowState.Maximized;
            });
        }
        // 标题栏有一块（至少 120 × 30）落在某个屏幕的可用区域里，就算看得见、拖得动，位置不变；
        // 否则放到 fallback（鼠标所在屏幕）的正中间，太大就缩到放得下
        static Rectangle OnScreen(Rectangle r, Rectangle[] areas, Rectangle fallback)
        {
            Rectangle caption = new Rectangle(r.X + 8, r.Y, Math.Max(1, r.Width - 16), 30);
            foreach (Rectangle a in areas)
            {
                Rectangle v = Rectangle.Intersect(a, caption);
                if (v.Width >= 120 && v.Height >= 20) return r;
            }
            int w = Math.Min(r.Width, fallback.Width), h = Math.Min(r.Height, fallback.Height);
            return new Rectangle(fallback.X + (fallback.Width - w) / 2, fallback.Y + (fallback.Height - h) / 2, w, h);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (timer != null) timer.Dispose();
                if (showTimer != null) showTimer.Dispose();
                if (tray != null) { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplayChanged; tray.Visible = false; tray.Dispose(); }   // 不留下"幽灵"托盘图标
                if (trayMenu != null) trayMenu.Dispose();
                if (menu != null) menu.Dispose();
                if (rowH != null) rowH.Dispose();
                DropFallbackIcons();   // 兜底图标（含没在运行的程序）
                foreach (Bitmap b in icons.Values) if (b != null) b.Dispose();
                icons.Clear();
                if (formIcon != null) formIcon.Dispose();
                if (avatar != null) avatar.Dispose();
                if (logo != null) logo.Dispose();
                DisposePet();
                EcoRestoreAll();   // 开了节能模式的程序恢复原来的优先级
                if (capIconH != IntPtr.Zero) { Native.DestroyIcon(capIconH); capIconH = IntPtr.Zero; }
            }
            base.Dispose(disposing);
            if (disposing) { foreach (IDisposable o in gdi) o.Dispose(); gdi.Clear(); }   // 控件都释放后再释放字体和画刷
        }
    }
}
