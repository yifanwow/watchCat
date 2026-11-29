// 修复记录窗口和规则窗口
// 修复记录：顶部四个数字（近 7 天处理几次、收回多少内存、核对失败几次、现场记录几份）+ 筛选，下面按天分组的卡片列表；
//           "开始处理"和"处理完成"合成一条：程序图标、规则名、做了什么、内存前 → 后（带条）、结果标签。现场记录 / 内存分析双击打开。
// 规则窗口：左边规则列表（图标、规则名、状态、现在 / 上限的条），右边选中规则的详情和设置；打开时默认选中第一条。
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace WatchDog
{
    partial class Monitor
    {
        // ================= 修复记录 =================
        class FixEntry
        {
            public DateTime T; public string Kind;   // fix / notice / capture / analyze / other
            public string Title, Who, Action, Result, Detail, File;
            public double Before = -1, After = -1; public int Level = -1, Secs = -1;
            public bool Manual;   // 用户手动点的重启（不是看门猫自动处理的）
        }

        // 提醒里的英文条件 "(nvcontainer 80465 handles >= 20000)" → 中文
        static string NoticeText(string s)
        {
            Match m = Regex.Match(s, @"\((.+?) ([\d.,]+) (handles|MB) >= ([\d.,]+)(?: MB)?\)");
            if (!m.Success) return s;
            double a, b; double.TryParse(m.Groups[2].Value.Replace(",", ""), out a); double.TryParse(m.Groups[4].Value.Replace(",", ""), out b);
            return m.Groups[3].Value == "handles"
                ? string.Format("{0} 有 {1:N0} 个句柄，超过上限 {2:N0}", m.Groups[1].Value, a, b)
                : string.Format("{0} 占 {1:N0} MB，超过上限 {2:N0} MB", m.Groups[1].Value, a, b);
        }

        List<FixEntry> ReadFixEntries()
        {
            Dictionary<string, Rule> byId = new Dictionary<string, Rule>();
            foreach (Rule r in allRules) if (r.Id.Length > 0) byId[r.Id] = r;
            List<FixEntry> list = new List<FixEntry>();
            Dictionary<string, FixEntry> pending = new Dictionary<string, FixEntry>();
            foreach (string[] e in ReadActionLog())
            {
                DateTime t; if (!DateTime.TryParse(e[0], out t)) continue;
                string rest = e[2]; int colon = rest.IndexOf(':');
                string id = colon > 0 ? rest.Substring(0, colon) : "";
                Rule ru; byId.TryGetValue(id, out ru);
                bool manual = id.StartsWith("restart-");
                string title = ru != null ? ru.Title : manual ? "手动重启 " + id.Substring(8) : id;
                string who = ru != null ? (ru.Target ?? ru.Process) : manual ? id.Substring(8) : null;
                switch (e[1])
                {
                    case "FIX":
                    {
                        Match m = Regex.Match(rest, @"-> (.*)$");
                        FixEntry x = new FixEntry { T = t, Kind = "fix", Title = title, Who = who, Action = m.Success ? m.Groups[1].Value : "", Result = "没有结果", Level = 1, Manual = manual };
                        pending[id] = x; list.Add(x);
                        break;
                    }
                    case "DONE":
                    {
                        FixEntry x;
                        if (!pending.TryGetValue(id, out x)) { x = new FixEntry { T = t, Kind = "fix", Title = title, Who = who, Action = "", Manual = manual }; list.Add(x); }
                        else { pending.Remove(id); x.Secs = (int)(t - x.T).TotalSeconds; }
                        Match m = Regex.Match(rest, @":\s*(\S+) MB -> (\S+) MB, (.*)$");
                        if (m.Success)
                        {
                            double.TryParse(m.Groups[1].Value.Replace(",", ""), out x.Before); double.TryParse(m.Groups[2].Value.Replace(",", ""), out x.After);
                            string c = CheckText(m.Groups[3].Value);
                            x.Level = c.StartsWith("核对通过") ? 0 : c.StartsWith("核对失败") ? 2 : 1;
                            x.Result = x.Level == 0 ? "核对通过" : x.Level == 2 ? "核对失败" : c.StartsWith("补救") ? "补救后恢复" : c.StartsWith("没有") ? "没设核对" : "在运行";
                            if (x.Level != 0) x.Detail = c;
                        }
                        else { x.Level = 0; x.Result = "已处理"; }
                        break;
                    }
                    case "NOTICE":
                        list.Add(new FixEntry { T = t, Kind = "notice", Title = title, Who = who, Action = NoticeText(rest.Substring(Math.Min(rest.Length, colon + 1)).Trim()), Result = "提醒", Level = 1 });
                        break;
                    case "CAPTURE":
                    case "ANALYZE":
                    {
                        Match m = Regex.Match(rest, @"^(.+?) #\d+(.*?)-> (data\\incidents\\\S+)$");
                        string n = m.Success ? m.Groups[1].Value : rest, why = m.Success ? m.Groups[2].Value.Trim() : "";
                        if (e[1] == "CAPTURE")
                        {
                            why = Regex.Replace(why, @"^handles \d+:?\s*", "").Replace("看门狗", "看门猫");
                            why = why.Length == 0 ? "手动记录句柄现场" : why;
                        }
                        else why = "内存分析" + (why.Length > 0 ? " · 当时 " + why : "");
                        list.Add(new FixEntry { T = t, Kind = e[1] == "CAPTURE" ? "capture" : "analyze", Title = n, Who = n, Action = why,
                            Result = e[1] == "CAPTURE" ? "现场记录" : "内存分析", Level = -1, File = m.Success ? Path.Combine(ToolDir, m.Groups[3].Value) : null });
                        break;
                    }
                    default:
                        list.Add(new FixEntry { T = t, Kind = "other", Title = rest, Action = e[1], Result = "记录", Level = -1 });
                        break;
                }
            }
            list.Reverse();   // 最新的在上面
            return list;
        }

        // 描边的小标签（状态、结果）
        void Pill(Graphics g, string text, Color c, Rectangle r, bool dim)
        {
            PointF[] poly = CutPoly(r.X, r.Y, r.Width, r.Height, 6);
            SmoothingMode sm = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(Color.FromArgb(dim ? 0 : 40, c))) g.FillPolygon(b, poly);
            using (Pen p = new Pen(dim ? cRedDim : c)) g.DrawPolygon(p, poly);
            g.SmoothingMode = sm;
            Txt(g, text, fCNb, c, r.X, r.Y, r.Width, r.Height, tfC);
        }
        // 图标放在深色小方块里
        void IconBox(Graphics g, Bitmap ic, int x, int y, int box, int size)
        {
            g.FillRectangle(bDeep, x, y, box, box);
            if (ic == null) return;
            InterpolationMode im = g.InterpolationMode; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(ic, x + (box - size) / 2, y + (box - size) / 2, size, size);
            g.InterpolationMode = im;
        }
        Color EntryColor(FixEntry x) { return x.Level >= 0 ? LevelColor(x.Level) : cGray; }

        void ShowFixLogWindow()
        {
            const int w = 1120, h = 720, listTop = 146, headH = 40, rowH = 60;
            List<FixEntry> all = ReadFixEntries();
            BufferedPanel body;
            using (Form f = NewWindow("FIX LOG", "修复记录", w, h, out body))
            {
                DateTime since = DateTime.Now.AddDays(-7);
                List<FixEntry> week = all.Where(x => x.T >= since).ToList();
                int nFix = week.Count(x => x.Kind == "fix" && !x.Manual), nFail = week.Count(x => x.Kind == "fix" && x.Level == 2), nRec = week.Count(x => x.Kind == "capture" || x.Kind == "analyze");
                FixStats tot = UpdateStats(true);   // 累计（永久）
                double freed = week.Where(x => x.Before >= 0 && x.After >= 0).Sum(x => Math.Max(0, x.Before - x.After));
                string filter = "all";

                body.Paint += (s, e) =>
                {
                    Graphics g = e.Graphics;
                    string[,] stats = { { nFix.ToString(), "次自动处理 · 近 7 天" }, { FmtMB(freed), "收回的内存 · 近 7 天" }, { nFail.ToString(), "次核对失败 · 近 7 天" }, { nRec.ToString(), "份现场 / 分析 · 近 7 天" } };
                    // 每格第二行：累计（从开始统计那天起，永久保存）
                    string[] totals = { string.Format("累计 {0} 次（修复共 {1} 次）", tot.Auto, tot.Fixes), "累计 " + FmtMB(tot.FreedMB), "累计 " + tot.Fails + " 次", "累计 " + tot.Records + " 份" };
                    int sw = (w - 28 - 30) / 4;
                    for (int i = 0; i < 4; i++)
                    {
                        int x = 14 + i * (sw + 10), y = 40;
                        Color c = i == 2 ? (nFail > 0 ? cRed : cGray) : i == 1 || i == 0 ? cCyan : cText;
                        g.FillRectangle(bDeep, x, y, sw, 54);
                        g.FillRectangle(i == 2 && nFail > 0 ? bLv[Lx(2)] : i <= 1 ? bLv[0] : bAcc, x, y, 3, 54);
                        string num = stats[i, 0], unit = "";
                        int sp = num.IndexOf(' '); if (sp > 0) { unit = num.Substring(sp + 1); num = num.Substring(0, sp); }   // "1.2 GB"：数字大、单位小
                        Txt(g, num, fNum, c, x + 14, y + 5, 120, 44);
                        int nx = x + 14 + TxtW(g, num, fNum);
                        if (unit.Length > 0) { Txt(g, unit, fCNb, c, nx, y + 20, 40, 20); nx += TxtW(g, unit, fCNb) + 2; }
                        Txt(g, stats[i, 1], fCN, cGray, nx + 6, y + 7, x + sw - nx - 10, 20);
                        Txt(g, totals[i], fCN, cText, nx + 6, y + 27, x + sw - nx - 10, 20, tfL | TextFormatFlags.EndEllipsis);
                    }
                    Txt(g, "双击现场记录 / 内存分析可以打开", fCN, cGray, w - 22 - 300, 108, 300, 28, tfR);
                };

                // ---- 筛选 ----
                string[,] filters = { { "all", "全部" }, { "fix", "自动处理" }, { "notice", "提醒" }, { "rec", "现场记录" } };
                List<Button> fbtn = new List<Button>();
                Panel scroll = new Panel(); scroll.SetBounds(Dpi.D(14), Dpi.D(listTop), Dpi.D(w - 28), Dpi.D(h - listTop - 62)); scroll.AutoScroll = true; scroll.BackColor = cBg;
                scroll.HandleCreated += delegate { Native.SetWindowTheme(scroll.Handle, "DarkMode_Explorer", null); };
                body.Controls.Add(scroll);
                BufferedPanel content = new BufferedPanel(); content.BackColor = cBg;
                scroll.Controls.Add(content);
                List<object> items = new List<object>();   // string = 某一天的标题，FixEntry = 一条记录
                List<int> tops = new List<int>();
                int hover = -1;
                Action layout = delegate
                {
                    items.Clear(); tops.Clear();
                    DateTime day = DateTime.MinValue; int y = 0;
                    foreach (FixEntry x in all)
                    {
                        bool show = filter == "all" || (filter == "rec" ? x.Kind == "capture" || x.Kind == "analyze" || x.Kind == "other" : x.Kind == filter);
                        if (!show) continue;
                        if (x.T.Date != day) { day = x.T.Date; items.Add(day.ToString("yyyy-MM-dd")); tops.Add(y); y += headH; }
                        items.Add(x); tops.Add(y); y += rowH;
                    }
                    scroll.AutoScrollPosition = new Point(0, 0);
                    int vh = scroll.Height - 2;   // 有竖滚动条时给它留出宽度，不出横滚动条
                    content.SetBounds(0, 0, scroll.Width - (Dpi.D(y) > vh ? SystemInformation.VerticalScrollBarWidth : 0) - 2, Math.Max(Dpi.D(y), vh));
                    hover = -1;
                    content.Invalidate();
                };
                Action<string> setFilter = delegate (string k)
                {
                    filter = k;
                    for (int i = 0; i < fbtn.Count; i++)
                    {
                        bool on = filters[i, 0] == k;
                        fbtn[i].BackColor = on ? Color.FromArgb(70, cCyan) : cPanel; fbtn[i].ForeColor = on ? cCyan : cGray; fbtn[i].FlatAppearance.BorderColor = on ? cCyan : cRedDim;
                    }
                    layout();
                };
                for (int i = 0; i < filters.GetLength(0); i++)
                {
                    string k = filters[i, 0];
                    fbtn.Add(NewBtn(body, filters[i, 1], 14 + i * 108, 108, 100, delegate { setFilter(k); }, false));
                }

                // 某一天的小结：处理几次、收回多少
                Func<DateTime, string> daySum = d =>
                {
                    List<FixEntry> xs = all.Where(x => x.T.Date == d).ToList();
                    int nf = xs.Count(x => x.Kind == "fix"), nn = xs.Count(x => x.Kind == "notice"), nr = xs.Count(x => x.Kind == "capture" || x.Kind == "analyze");
                    double fr = xs.Where(x => x.Before >= 0 && x.After >= 0).Sum(x => Math.Max(0, x.Before - x.After));
                    List<string> p = new List<string>();
                    if (nf > 0) p.Add("处理 " + nf + " 次" + (fr > 0 ? "，收回 " + FmtMB(fr) : ""));
                    if (nn > 0) p.Add("提醒 " + nn + " 次");
                    if (nr > 0) p.Add("现场记录 " + nr + " 份");
                    return string.Join("  ·  ", p);
                };
                content.Paint += (s, e) =>
                {
                    Graphics g = e.Graphics; int cw = content.LW;
                    if (items.Count == 0)
                    {
                        Txt(g, filter == "all" ? "还没有记录。看门猫只在程序超过上限、而且你空闲时才处理。" : "这一类还没有记录。", fCN, cGray, 0, 40, cw, 24, tfC);
                        return;
                    }
                    for (int i = 0; i < items.Count; i++)
                    {
                        int y = tops[i], ih = items[i] is string ? headH : rowH;
                        if (y > e.ClipRectangle.Bottom || y + ih < e.ClipRectangle.Top) continue;
                        string head = items[i] as string;
                        if (head != null)
                        {
                            DateTime d = DateTime.Parse(head);
                            string dn = d == DateTime.Today ? "今天" : d == DateTime.Today.AddDays(-1) ? "昨天" : "";
                            string lbl = d.ToString("M 月 d 日") + (dn.Length > 0 ? "  ·  " + dn : "");
                            Txt(g, lbl, fCNb, cAccent, 4, y + 14, 300, 22);
                            Txt(g, daySum(d), fCN, cGray, cw - 420, y + 14, 412, 22, tfR);
                            g.FillRectangle(bAcc, 4, y + headH - 3, 40, 2);
                            g.FillRectangle(bDimLine, 44, y + headH - 2, cw - 48, 1);
                            continue;
                        }
                        FixEntry x = (FixEntry)items[i];
                        Rectangle r = new Rectangle(0, y + 3, cw, rowH - 6);
                        g.FillRectangle(i == hover ? bSel : bPanel, r);
                        Color lc = EntryColor(x);
                        using (SolidBrush lb = new SolidBrush(lc)) g.FillRectangle(lb, r.X, r.Y, 3, r.Height);
                        Txt(g, x.T.ToString("HH:mm"), fTagB, cGray, r.X + 14, r.Y, 52, r.Height);
                        IconBox(g, x.Who != null ? IconOrFallback(x.Who) : null, r.X + 70, r.Y + 7, 40, 30);
                        if (x.Who == null) Txt(g, "", fIconBig, cGray, r.X + 70, r.Y + 7, 40, 40, tfC);
                        int tx = r.X + 124, memX = cw - 430, tw = memX - tx - 20;
                        Txt(g, x.Title, fCNb, cText, tx, r.Y + 8, tw, 20, tfL | TextFormatFlags.EndEllipsis);
                        string sub = x.Action ?? "";
                        if (x.Detail != null) sub += (sub.Length > 0 ? "  ·  " : "") + x.Detail;
                        if (x.Secs >= 0) sub += (sub.Length > 0 ? "  ·  " : "") + "用时 " + (x.Secs < 90 ? x.Secs + " 秒" : (x.Secs / 60) + " 分钟");
                        Txt(g, sub, fCN, cGray, tx, r.Y + 29, tw, 18, tfL | TextFormatFlags.EndEllipsis);

                        // 内存前 → 后，下面一条：整条是之前，亮的那段是之后
                        if (x.Before >= 0 && x.After >= 0)
                        {
                            // 之前的大小用红色强调（"本来有多严重"），之后的用灰色；右边突出收回了多少、降了百分之几
                            string a = FmtMB(x.Before), arrow = "  →  ", b2 = FmtMB(x.After);
                            bool down = x.After < x.Before;
                            Txt(g, a, fCNb, down ? cRed : cYellow, memX, r.Y + 8, 120, 20);
                            int ax = memX + TxtW(g, a, fCNb);
                            Txt(g, arrow, fCN, cGray, ax, r.Y + 8, 40, 20); ax += TxtW(g, arrow, fCN);
                            Txt(g, b2, fCN, down ? cGray : cYellow, ax, r.Y + 8, 120, 20);
                            int bw = 150, by = r.Y + 36;
                            // 条：整条（红）= 之前，灰色那段 = 之后剩下的
                            using (SolidBrush tb = new SolidBrush(Color.FromArgb(150, cRed))) g.FillRectangle(tb, memX, by, bw, 5);
                            int fw = x.Before > 0 ? (int)Math.Round(bw * Math.Min(1, x.After / x.Before)) : 0;
                            using (SolidBrush ab = new SolidBrush(down ? cGray : cYellow)) g.FillRectangle(ab, memX, by, Math.Max(2, fw), 5);
                            double fr = x.Before - x.After;
                            int rx = memX + bw + 16;
                            if (fr > 0)
                            {
                                Txt(g, "收回", fCN, cGray, rx, r.Y + 7, 40, 20);
                                Txt(g, FmtMB(fr), fTagB, cCyan, rx + 36, r.Y + 5, 110, 22);
                                Txt(g, "降低", fCN, cGray, rx, r.Y + 30, 40, 20);
                                Txt(g, string.Format("{0:N0}%", 100 * fr / Math.Max(1, x.Before)), fTagB, cCyan, rx + 36, r.Y + 28, 110, 22);
                            }
                            else Txt(g, "没有降下来", fCN, cYellow, rx, r.Y + 18, 150, 20);
                        }
                        else if (x.File != null) Txt(g, "双击打开", fCN, cGray, memX, r.Y, 200, r.Height);
                        Pill(g, x.Result, lc, new Rectangle(cw - 132, r.Y + (r.Height - 24) / 2, 116, 24), false);
                    }
                };
                Func<Point, int> hit = p => { for (int i = 0; i < items.Count; i++) if (items[i] is FixEntry && p.Y >= tops[i] && p.Y < tops[i] + rowH) return i; return -1; };
                Action<int> redraw = i => { if (i >= 0 && i < tops.Count) content.InvalidateL(new Rectangle(0, tops[i], content.LW, rowH)); };
                content.MouseMove += (s, e) =>
                {
                    int i = hit(e.Location);
                    if (i != hover) { redraw(hover); hover = i; redraw(hover); }
                    content.Cursor = i >= 0 && ((FixEntry)items[i]).File != null ? Cursors.Hand : Cursors.Default;
                };
                content.MouseLeave += delegate { redraw(hover); hover = -1; };
                content.MouseEnter += delegate { scroll.Focus(); };   // 滚轮
                content.DoubleClick += delegate
                {
                    int i = hit(content.PointToClient(Cursor.Position));
                    if (i < 0) return;
                    string fp = ((FixEntry)items[i]).File;
                    if (fp != null && File.Exists(fp)) StartShell("notepad.exe", "\"" + fp + "\"");
                };

                NewBtn(body, "打开日志文件", 22, h - 52, 150, delegate { if (File.Exists(LogFile)) StartShell("notepad.exe", "\"" + LogFile + "\""); }, false);
                NewBtn(body, "规则设置", 180, h - 52, 120, delegate { f.Close(); ShowRulesWindow(null); }, false);
                NewBtn(body, "关闭", w - 22 - 100, h - 52, 100, delegate { f.Close(); }, false);
                f.Shown += delegate { layout(); };
                setFilter("all");
                f.ShowDialog(this);
            }
        }

        // ================= 规则窗口 =================
        // 规则用的图标：规则可以借别的程序的图标；没在运行的程序画兜底图标
        Bitmap RuleIcon(Rule r)
        {
            Rule sh; string iconOf = Json.Str(r.Raw, "icon") ?? (sharedRules.TryGetValue(r.Id, out sh) ? Json.Str(sh.Raw, "icon") : null);
            Bitmap b = iconOf != null ? GetIcon(iconOf) : null;
            return b ?? IconOrFallback(r.Target ?? r.Process);
        }
        string RuleNowText(Rule r)
        {
            double cur, lim;
            if (!RuleValue(r, out cur, out lim)) return r.MinFileMB > 0 ? "文件不存在" : "没在运行";
            bool byH = r.MinMB <= 0 && r.MinFileMB <= 0 && r.MinHandles > 0;
            return byH ? string.Format("{0:N0} 个句柄", cur) : FmtMB(cur);
        }
        string RuleLimitText(Rule r)
        {
            if (r.MinMB > 0) return FmtMB(r.MinMB);
            if (r.MinFileMB > 0) return FmtMB(r.MinFileMB);
            if (r.MinHandles > 0) return string.Format("{0:N0} 个句柄", r.MinHandles);
            return "-";
        }

        void ShowRulesWindow(string pick)   // pick = 打开时选中的规则 id
        {
            rulesSig = ""; LoadRules(); UpdateSlowFiles();
            const int w = 1180, h = 760, top = 72, lw = 500, rowH = 68;
            int ph = h - top - 62, rx = 14 + lw + 14, rw = w - rx - 14, setY = top + ph - 178;
            BufferedPanel body;
            using (Form f = NewWindow("RULES", "看门猫的规则", w, h, out body))
            {
                List<string[]> log = ReadActionLog();
                Rule cur = null;
                bool editAuto = false, editOn = true;

                // ---- 左边：规则列表 ----
                BufferedListView lv2 = new BufferedListView();
                lv2.Bounds = Dpi.D(new Rectangle(14, top, lw, ph)); lv2.View = View.Details; lv2.FullRowSelect = true; lv2.HideSelection = false; lv2.MultiSelect = false;
                lv2.OwnerDraw = true; lv2.BackColor = cRowA; lv2.ForeColor = cText; lv2.BorderStyle = BorderStyle.None; lv2.Font = fCN; lv2.HeaderStyle = ColumnHeaderStyle.None;
                ImageList rh = new ImageList(); rh.ImageSize = new Size(1, Dpi.D(rowH)); lv2.SmallImageList = rh; lv2.Disposed += delegate { rh.Dispose(); };
                lv2.Columns.Add("", Dpi.D(lw - 4));
                lv2.DrawItem += delegate { };
                lv2.DrawSubItem += (s, e) =>
                {
                    Graphics g = e.Graphics; Rectangle r = e.Bounds; Rule ru = (Rule)e.Item.Tag;
                    double now, lim; bool has = RuleValue(ru, out now, out lim);
                    bool over = has && lim > 0 && now >= lim && !ru.Disabled;
                    g.FillRectangle(e.Item.Selected ? bSel : over ? bRow1 : e.Item.Index % 2 == 1 ? bRowB : bRowA, r);
                    if (e.Item.Index > 0) g.FillRectangle(bDimLine, r.X, r.Y, r.Width, 1);
                    if (e.Item.Selected) g.FillRectangle(bLv[0], r.X, r.Y + 4, 3, r.Height - 8);
                    IconBox(g, RuleIcon(ru), r.X + 12, r.Y + 13, 40, 30);
                    int tx = r.X + 64, pillW = 82, tw = r.Width - 64 - pillW - 22;
                    Txt(g, ru.Title, fCNb, ru.Disabled ? cGray : cText, tx, r.Y + 7, tw, 20, tfL | TextFormatFlags.EndEllipsis);
                    string st = RuleState(ru);
                    Pill(g, st, ru.Disabled ? cGray : st == "自动处理" ? cCyan : cYellow, new Rectangle(r.Right - 12 - pillW, r.Y + 7, pillW, 22), ru.Disabled);
                    string name = ru.Target ?? ru.Process;
                    Txt(g, (name ?? "-") + (DescOf(name) != null ? " · " + DescOf(name) : ""), fCN, cGray, tx, r.Y + 27, r.Width - 64 - 16, 18, tfL | TextFormatFlags.EndEllipsis);
                    // 现在 / 上限
                    int bw = r.Width - 64 - 190, by = r.Y + 53;
                    using (SolidBrush tr = new SolidBrush(Color.FromArgb(34, cText))) g.FillRectangle(tr, tx, by, bw, 4);
                    if (has && lim > 0) { int fw = (int)(bw * Math.Min(1, now / lim)); if (fw > 0) g.FillRectangle(over ? bLv[1] : bLv[0], tx, by, fw, 4); }
                    bool byH = ru.MinMB <= 0 && ru.MinFileMB <= 0 && ru.MinHandles > 0;
                    string pair = !has ? RuleNowText(ru) + " · 上限 " + RuleLimitText(ru) : byH ? string.Format("{0:N0} / {1:N0} 句柄", now, lim) : FmtMB(now) + " / " + FmtMB(lim);
                    Txt(g, pair, fCN, over ? cYellow : cGray, r.Right - 12 - 170, r.Y + 45, 170, 18, tfR);
                };
                lv2.ItemSelectionChanged += (s, e) => lv2.Invalidate(e.Item.Bounds);
                lv2.HandleCreated += delegate { Native.SetWindowTheme(lv2.Handle, "DarkMode_Explorer", null); };   // 深色滚动条
                EventHandler fit = delegate { int want = Math.Max(Dpi.D(80), lv2.ClientSize.Width - 1); if (lv2.Columns[0].Width != want) lv2.Columns[0].Width = want; };
                lv2.Resize += fit; lv2.HandleCreated += fit;
                body.Controls.Add(lv2);

                // ---- 右边：详情 ----
                body.Paint += (s, e) =>
                {
                    Graphics g = e.Graphics;
                    Txt(g, "看门猫每 10 分钟检查一次：超过上限时，「自动处理」在你不用电脑时只重启出问题的那一小块并核对是否恢复；「只提醒」只告诉你。新加监控：在主窗口右键程序。",
                        fCN, cGray, 22, 40, w - 44, 22, tfL | TextFormatFlags.EndEllipsis);
                    g.FillRectangle(bDeep, rx, top, rw, ph);
                    g.FillRectangle(bAcc, rx, top, 3, ph);
                    if (cur == null) { Txt(g, "在左边选一条规则，查看它为什么会涨、怎么处理，并修改设置。", fCN, cGray, rx + 20, top + 20, rw - 40, 20); return; }
                    int x = rx + 22, iw = rw - 44, y = top + 18;
                    // 标题
                    IconBox(g, RuleIcon(cur), x, y, 48, 36);
                    Txt(g, cur.Title, fCNbig, cur.Disabled ? cGray : cCyan, x + 60, y, iw - 60 - 160, 26, tfL | TextFormatFlags.EndEllipsis);
                    string src = cur.Source == "公共" ? "公共规则" : cur.Source == "改过" ? "公共规则 · 你改过" : "你自己的规则";
                    Txt(g, src, fCNb, cAccent, x + iw - 160, y + 4, 160, 20, tfR);
                    string who = cur.MinFileMB > 0 && cur.File != null ? cur.File : (cur.Target ?? cur.Process ?? "-") + (DescOf(cur.Target ?? cur.Process) != null ? " · " + DescOf(cur.Target ?? cur.Process) : "");
                    Txt(g, who, fCN, cGray, x + 60, y + 28, iw - 60, 18, tfL | TextFormatFlags.PathEllipsis);
                    y += 64;
                    // 三个数：现在、上限、最近一次
                    double now, lim; bool has = RuleValue(cur, out now, out lim);
                    bool over = has && lim > 0 && now >= lim;
                    string last = LastActionOf(cur.Id, log);
                    int cw3 = (iw - 20) / 3;
                    string[,] st3 = { { "现在", RuleNowText(cur) }, { "上限", RuleLimitText(cur) }, { "最近一次", last.Length > 0 ? last : "还没处理过" } };
                    for (int i = 0; i < 3; i++)
                    {
                        int sx = x + i * (cw3 + 10);
                        g.FillRectangle(bPanel, sx, y, cw3, 50);
                        Txt(g, st3[i, 0], fCN, cGray, sx + 10, y + 4, cw3 - 20, 18);
                        Color c = i == 0 ? (!has ? cGray : over ? cYellow : cCyan) : i == 2 ? (last.Contains("失败") ? cRed : last.Length > 0 ? cText : cGray) : cText;
                        Txt(g, st3[i, 1], i == 2 ? fCN : fCNb, c, sx + 10, y + 24, cw3 - 16, 20, tfL | TextFormatFlags.EndEllipsis);
                    }
                    y += 50 + 10;
                    // 现在占上限的多少
                    g.FillRectangle(bPanel, x, y, iw, 6);
                    if (has && lim > 0)
                    {
                        double max = Math.Max(lim * 1.25, now);
                        g.FillRectangle(over ? bLv[1] : bLv[0], x, y, (int)(iw * Math.Min(1, now / max)), 6);
                        g.FillRectangle(bAcc, x + (int)(iw * lim / max) - 1, y - 4, 2, 14);
                    }
                    y += 22;
                    // 为什么会涨 / 怎么处理 / 处理后核对
                    string[,] sec = { { "为什么会涨", cur.Cause ?? "-" }, { "怎么处理", (cur.FixLabel.Length > 0 ? cur.FixLabel : "只提醒，不处理") + "  ·  " + RuleIdle(cur) + "才动手" }, { "处理后核对", VerifyText(cur) } };
                    int[] maxLines = { 4, 2, 2 };
                    for (int i = 0; i < 3; i++)
                    {
                        Txt(g, sec[i, 0], fCNb, cAccent, x, y, 120, 20);
                        string t = FitLines(g, sec[i, 1], fCN, iw - 110, maxLines[i]);
                        int th = Meas(g, t, fCN, new Size(iw - 110, 400), tfW).Height;
                        Txt(g, t, fCN, i == 0 ? cCause : cText, x + 110, y, iw - 110, th + 2, tfW);
                        y += Math.Max(20, th) + 12;
                    }
                    // 设置
                    g.FillRectangle(bDimLine, x, setY, iw, 1);
                    Txt(g, "设置", fCNb, cAccent, x, setY + 10, 100, 20);
                    bool byH = cur.MinMB <= 0 && cur.MinFileMB <= 0 && cur.MinHandles > 0;
                    Txt(g, byH ? "上限（句柄数）" : "上限（MB）", fCN, cGray, x, setY + 40, 180, 18);
                    Txt(g, "空闲多少分钟才动手（0 = 随时）", fCN, cGray, x + 200, setY + 40, 260, 18);
                    Txt(g, "超过上限时", fCN, cGray, x, setY + 102, 200, 18);
                    Txt(g, "这条规则", fCN, cGray, x + 290, setY + 102, 200, 18);
                };
                int ex = rx + 22;
                TextBox tbMB = NewBox(body, ex, setY + 62, 170, ""), tbIdle = NewBox(body, ex + 200, setY + 62, 170, "");
                Button bAutoY = NewBtn(body, "自动处理", ex, setY + 124, 126, null, false), bAutoN = NewBtn(body, "只提醒", ex + 132, setY + 124, 126, null, false);
                Button bOnY = NewBtn(body, "启用", ex + 290, setY + 124, 110, null, false), bOnN = NewBtn(body, "关闭", ex + 406, setY + 124, 110, null, false);
                Action<Button, bool, Color> seg = (b, on, c) => { b.BackColor = on ? Color.FromArgb(70, c) : cPanel; b.ForeColor = on ? c : cGray; b.FlatAppearance.BorderColor = on ? c : cRedDim; };
                Action showToggles = delegate { seg(bAutoY, editAuto, cCyan); seg(bAutoN, !editAuto, cYellow); seg(bOnY, editOn, cCyan); seg(bOnN, !editOn, cGray); };
                bAutoY.Click += delegate { editAuto = true; showToggles(); };
                bAutoN.Click += delegate { editAuto = false; showToggles(); };
                bOnY.Click += delegate { editOn = true; showToggles(); };
                bOnN.Click += delegate { editOn = false; showToggles(); };
                Button bSave = NewBtn(body, "保存修改", rx, h - 52, 140, null, true);
                Button bReset = NewBtn(body, "恢复默认", rx + 148, h - 52, 130, null, false);
                NewBtn(body, "用记事本编辑（高级）", w - 22 - 180 - 108, h - 52, 180, delegate { EditRules(); }, false);
                NewBtn(body, "关闭", w - 22 - 100, h - 52, 100, delegate { f.Close(); }, false);
                NewBtn(body, "修复记录", 22, h - 52, 120, delegate { ShowFixLogWindow(); }, false);
                Control[] editors = { tbMB, tbIdle, bAutoY, bAutoN, bOnY, bOnN, bSave, bReset };

                Action fill = delegate
                {
                    string keep = cur != null ? cur.Id : null;
                    lv2.BeginUpdate(); lv2.Items.Clear();
                    foreach (Rule r in allRules)
                    {
                        ListViewItem it = new ListViewItem(r.Title); it.Tag = r;
                        lv2.Items.Add(it);
                        if (r.Id == keep) { it.Selected = true; cur = r; }
                    }
                    lv2.EndUpdate();
                };
                Action select = delegate
                {
                    foreach (Control c in editors) c.Visible = cur != null;
                    if (cur == null) { body.Invalidate(); return; }
                    tbMB.Text = (cur.MinMB > 0 ? cur.MinMB : cur.MinFileMB > 0 ? cur.MinFileMB : cur.MinHandles).ToString("0");
                    tbMB.Enabled = cur.MinMB > 0 || cur.MinFileMB > 0 || cur.MinHandles > 0;
                    tbIdle.Text = cur.IdleMin.ToString("0");
                    editAuto = cur.Auto && cur.FixType != "none"; editOn = !cur.Disabled;
                    bAutoY.Enabled = cur.FixType != "none";
                    showToggles();
                    bReset.Text = cur.Source == "我的" ? "删除这条规则" : "恢复默认";
                    bReset.Enabled = cur.Source != "公共";
                    body.Invalidate();
                };
                lv2.SelectedIndexChanged += delegate { if (lv2.SelectedItems.Count > 0) { cur = lv2.SelectedItems[0].Tag as Rule; select(); } };
                bSave.Click += delegate
                {
                    if (cur == null) return;
                    double mb, idle;
                    if (!double.TryParse(tbMB.Text.Trim(), out mb) || mb < 0) { Say("上限请填一个数字。"); return; }
                    if (!double.TryParse(tbIdle.Text.Trim(), out idle) || idle < 0) { Say("空闲时间请填一个数字（分钟），0 表示随时。"); return; }
                    try { SaveRuleEdit(cur, mb, idle, editAuto, !editOn); } catch (Exception ex2) { Say("保存失败：" + ex2.Message); return; }
                    log = ReadActionLog(); fill(); select();
                    Say("已保存。看门猫下次检查（最多 10 分钟）就会按新的设置来。");
                };
                bReset.Click += delegate
                {
                    if (cur == null || cur.Source == "公共") return;
                    string what = cur.Source == "我的" ? "删除你自己的规则「" + cur.Title + "」" : "把「" + cur.Title + "」恢复成默认设置（去掉你的修改）";
                    if (!Ask("将" + what + "。确定吗？")) return;
                    string id = cur.Id;
                    try { WriteLocalRules(ReadLocalRules().Where(d => Json.Str(d, "id") != id).ToList()); } catch (Exception ex2) { Say(ex2.Message); return; }
                    if (cur.Source == "我的") cur = null;
                    log = ReadActionLog(); fill(); if (cur == null && lv2.Items.Count > 0) { lv2.Items[0].Selected = true; cur = (Rule)lv2.Items[0].Tag; } select();
                };
                fill();
                pick = pick ?? snapPick;
                ListViewItem first = null;
                foreach (ListViewItem it in lv2.Items) if (pick != null && ((Rule)it.Tag).Id == pick) first = it;
                if (first == null && lv2.Items.Count > 0) first = lv2.Items[0];   // 默认选中第一条，右边不空着
                if (first != null) { first.Selected = true; first.Focused = true; first.EnsureVisible(); cur = (Rule)first.Tag; }
                select();
                f.ShowDialog(this);
            }
            if (!selfTest) RefreshAll();
        }
    }
}
