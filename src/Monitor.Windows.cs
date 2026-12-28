// 和主界面同风格的子窗口：提示 / 确认 / 输入框（代替系统弹窗）、规则窗口、自动修复记录、已忽略的问题
// 子窗口用完即释放；字体、画刷是主窗口共用的，不在这里释放
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace WatchDog
{
    partial class Monitor
    {
        // ---------- 通用：窗口外壳 ----------
        // 屏幕可用高度（逻辑像素，减掉标题栏）：窗口不要比这个高（1080p 屏 125% 缩放时只有约 786）
        int ScreenLH() { Rectangle wa = Screen.FromControl(this).WorkingArea; return Dpi.L(wa.Height) - 40; }
        Form NewWindow(string tag, string title, int w, int h, out BufferedPanel body)
        {
            Form f = new Form();
            f.Text = "WATCHCAT // " + title; f.ClientSize = new Size(Dpi.D(w), Dpi.D(h));   // w / h 是逻辑像素
            f.StartPosition = Visible && WindowState != FormWindowState.Minimized ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen;
            f.FormBorderStyle = FormBorderStyle.FixedSingle; f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false;
            f.BackColor = cBg; f.ForeColor = cText; f.Font = fCN; f.KeyPreview = true;
            if (formIcon != null) f.Icon = formIcon;
            f.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) f.Close(); };
            f.HandleCreated += delegate
            {
                ThemeTitleBar(f.Handle);
                if (capIconH != IntPtr.Zero) Native.SendMessage(f.Handle, 0x80, IntPtr.Zero, capIconH);   // 标题栏小图标和主窗口一样（字母 W）
            };
            if (snapFile != null)   // 自测：在屏幕外显示，截图后自动关掉
            {
                string file = snapFile; snapFile = null;
                f.StartPosition = FormStartPosition.Manual; f.Location = new Point(-6000, -6000);
                string click = snapClick; snapClick = null;
                f.Shown += delegate { if (click != null) ClickBody(f, click); Program.Snapshot(f, file, null); f.Close(); };
            }
            BufferedPanel p = new BufferedPanel(); p.Dock = DockStyle.Fill; p.BackColor = cBg;
            p.Paint += (s, e) => Frame(e.Graphics, p.LW, p.LH, tag, title, false);
            f.Controls.Add(p);
            body = p;
            return f;
        }

        // ---------- 自测：打开某个子窗口并截图 ----------
        string snapFile, snapPick, snapClick;
        static void ClickBody(Form f, string xy)   // 自测：在子窗口里这个位置（逻辑像素）点一下
        {
            string[] a = xy.Split(','); IntPtr at = (IntPtr)((Dpi.D(int.Parse(a[1])) << 16) | Dpi.D(int.Parse(a[0]))), h = f.Controls.OfType<BufferedPanel>().First().Handle;
            Native.SendMessage(h, 0x200, IntPtr.Zero, at); Native.SendMessage(h, 0x201, (IntPtr)1, at); Native.SendMessage(h, 0x202, IntPtr.Zero, at);
        }
        public void SnapWindow(string kind, string file, string pick)
        {
            snapFile = file; snapPick = pick;
            switch (kind)
            {
                case "rules": ShowRulesWindow(pick); break;
                case "fixes": ShowFixesWindow(); break;
                case "fixlog": ShowFixLogWindow(); break;
                case "ignored": ShowIgnoredWindow(); break;
                case "settings": snapClick = pick; ShowSettingsWindow(); break;   // --pick x,y：先点一下再截图
                case "wizard": ShowRuleWizard(pick ?? "lghub_agent"); break;
                case "trimlog": File.WriteAllText(file, "dropped " + TrimDatedLog(pick, DateTime.Now.AddDays(-LogKeepDays()))); break;   // 自测：按 30 天裁剪 pick 这个日志，删了几行写进 file
                case "movedata": { string[] mv = pick.Split('|'); File.WriteAllText(file, (MoveData(mv[0], mv[1]) ?? "ok") + "\r\n" + RealDir(mv[0])); break; }   // 自测：把 mv[0] 搬到 mv[1]
                case "cleandata": { string[] cl = pick.Split('|'); Cleanup(cl[0], cl[1], int.Parse(cl[2]), int.Parse(cl[3])); File.WriteAllText(file, "ok"); break; }   // 自测：工具文件夹|数据文件夹|天数|MB
                case "reportfile": File.WriteAllText(file, WriteReport(pick ?? "lghub_agent")); break;   // 自测：生成问题报告，把报告路径写进 file
                case "ask": Ask("将结束 lghub_agent（1 个进程）并重新打开：\nC:\\Program Files\\LGHUB\\lghub_agent.exe\n\n这个程序里没保存的内容可能会丢失。确定吗？"); break;
                case "eco":   // 自测：对 pick 开节能 → 读优先级 → 关节能 → 再读，结果写进 file
                    {
                        string n = pick ?? "notepad"; int ok, fail;
                        Func<string> pr = () => string.Join(",", ByName(n).Select(x => { try { using (x) return x.PriorityClass.ToString(); } catch { return "?"; } }));
                        string before = pr();
                        ApplyEco(n, true, out ok, out fail); string during = pr() + "（成功 " + ok + "，失败 " + fail + "）";
                        ApplyEco(n, false, out ok, out fail); string after = pr();
                        File.WriteAllText(file, "之前 " + before + " | 节能 " + during + " | 恢复 " + after + " | 允许 " + EcoAllowed(n) + "，explorer 允许 " + EcoAllowed("explorer") + "，svc:Audiosrv 允许 " + EcoAllowed("svc:Audiosrv"), System.Text.Encoding.UTF8);
                        break;
                    }
                case "menu":   // 右键菜单：选中 pick（默认 claude），在屏幕外弹出来截图
                    {
                        selected = pick ?? "claude";
                        menu.Show(this, new Point(10, 10));
                        Application.DoEvents();
                        using (Bitmap b = new Bitmap(menu.Width, menu.Height)) { menu.DrawToBitmap(b, new Rectangle(0, 0, menu.Width, menu.Height)); b.Save(file); }
                        menu.Close();
                        break;
                    }
                case "limith": snapForceH = true; goto case "limit";
                case "wizardh": snapForceH = true; goto case "wizard";
                case "limit": { bool bh; int lm; PromptLimit(pick ?? "vivaldi", false, out bh, out lm); } break;
                case "prompt": Prompt("监控这个程序", "让看门猫监控 CorsairCpuIdService（现在 52 MB）。\n\n内存超过多少 MB 时提醒你？", "500"); break;
            }
            snapFile = null; snapPick = null;
        }

        // ---------- 通用：深色表格（和程序列表一样的画法）----------
        // color(行, 列) 给每格的文字颜色；行的 Tag 是级别（2 红 / 1 黄 / 其他 普通）
        BufferedListView NewList(Control parent, Rectangle bounds, object[,] cols, Func<ListViewItem, int, Color> color)
        {
            BufferedListView l = new BufferedListView();
            l.Bounds = Dpi.D(bounds); l.View = View.Details; l.FullRowSelect = true; l.HideSelection = false; l.MultiSelect = false;
            l.OwnerDraw = true; l.BackColor = cRowA; l.ForeColor = cText; l.BorderStyle = BorderStyle.None; l.Font = fCN;
            ImageList rh = new ImageList(); rh.ImageSize = new Size(1, Dpi.D(28)); l.SmallImageList = rh;
            l.Disposed += delegate { rh.Dispose(); };
            for (int i = 0; i < cols.GetLength(0); i++) l.Columns.Add((string)cols[i, 0], Dpi.D((int)cols[i, 1]));
            l.DrawColumnHeader += (s, e) =>
            {
                e.Graphics.FillRectangle(bBg, e.Bounds);
                e.Graphics.FillRectangle(bAcc, e.Bounds.X, e.Bounds.Bottom - 2, e.Bounds.Width, 2);
                Txt(e.Graphics, e.Header.Text, fCNb, cAccent, e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 16, e.Bounds.Height);
            };
            l.DrawItem += delegate { };
            l.DrawSubItem += (s, e) =>
            {
                int lvl = e.Item.Tag is int ? (int)e.Item.Tag : 0;
                Brush bg = e.Item.Selected ? bSel : lvl == 2 ? bRow2 : lvl == 1 ? bRow1 : e.Item.Index % 2 == 1 ? bRowB : bRowA;
                e.Graphics.FillRectangle(bg, e.Bounds);
                if (e.ColumnIndex == 0 && e.Item.Selected) e.Graphics.FillRectangle(bLv[0], e.Bounds.X, e.Bounds.Y + 3, 3, e.Bounds.Height - 6);
                Txt(e.Graphics, e.SubItem.Text, e.ColumnIndex == 0 ? fCNb : fCN, color(e.Item, e.ColumnIndex), e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 14, e.Bounds.Height);
            };
            l.ItemSelectionChanged += (s, e) => l.Invalidate(e.Item.Bounds);
            l.HandleCreated += delegate
            {
                Native.SetWindowTheme(l.Handle, "DarkMode_ItemsView", null);   // 不用 Explorer 主题：它会在空白处画列分隔线
                IntPtr hdr = Native.SendMessage(l.Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);
                if (hdr != IntPtr.Zero) Native.SetWindowTheme(hdr, "DarkMode_ItemsView", null);
            };
            // 最后一列填满剩下的宽度
            EventHandler fit = delegate
            {
                int sum = 0; for (int i = 0; i < l.Columns.Count - 1; i++) sum += l.Columns[i].Width;
                int want = Math.Max(Dpi.D(80), l.ClientSize.Width - sum - 2);
                if (l.Columns.Count > 0 && l.Columns[l.Columns.Count - 1].Width != want) l.Columns[l.Columns.Count - 1].Width = want;
            };
            l.Resize += fit; l.HandleCreated += fit;
            parent.Controls.Add(l);
            return l;
        }
        TextBox NewBox(Control parent, int x, int y, int w, string text)
        {
            TextBox t = new TextBox();
            t.SetBounds(Dpi.D(x), Dpi.D(y), Dpi.D(w), Dpi.D(26)); t.Text = text ?? "";
            t.BackColor = cInput; t.ForeColor = cCyan; t.BorderStyle = BorderStyle.FixedSingle; t.Font = fCNb;
            parent.Controls.Add(t);
            return t;
        }

        // ---------- 提示 / 确认 / 输入（代替系统弹窗）----------
        // 返回 true = 点了确定；input 不为 null 时显示一个输入框，结果写回 input[0]
        bool CyberDialog(string title, string msg, bool twoButtons, string yes, string no, string[] input, bool warn)
        {
            const int w = 500;
            int th;
            using (Graphics g = CreateGraphics()) th = Meas(g, msg, fCN, new Size(w - 48, 4000), tfW).Height;
            th = Math.Min(th, 520);
            int ch = 46 + th + (input != null ? 42 : 0) + 62;
            BufferedPanel body;
            using (Form f = NewWindow(warn ? "CONFIRM" : "NOTICE", title, w, ch, out body))
            {
                body.Paint += (s, e) =>
                {
                    if (warn) e.Graphics.FillRectangle(bHaz, 14, 46, 6, th);
                    Txt(e.Graphics, msg, fCN, cText, warn ? 28 : 22, 44, w - (warn ? 52 : 44), th + 4, tfW);
                };
                TextBox tb = input != null ? NewBox(body, 22, 44 + th + 10, w - 44, input[0]) : null;
                bool ok = false;
                int by = ch - 46;
                Button bYes = NewBtn(body, yes, w - 22 - 118 - (twoButtons ? 126 : 0), by, 118, delegate { ok = true; f.Close(); }, true);
                if (twoButtons) { Button bNo = NewBtn(body, no, w - 22 - 118, by, 118, delegate { f.Close(); }, false); f.CancelButton = bNo; }
                f.AcceptButton = bYes;
                f.Shown += delegate { if (tb != null) { tb.Focus(); tb.SelectAll(); } else bYes.Focus(); };
                f.ShowDialog(this);
                if (ok && tb != null) input[0] = tb.Text;
                return ok;
            }
        }
        // ---------- 上限按什么算：内存（MB）或句柄（个） ----------
        // 被判成句柄泄漏的程序默认按句柄，其他默认按内存
        bool snapForceH;   // 自测：--window limith / wizardh 当成句柄泄漏的程序
        bool HandleLeaky(string name) { Issue i; return snapForceH || (name != null && resIssues.TryGetValue(name, out i) && i.Title.Contains("句柄")); }
        static int DefLimitMB(double mb) { return (int)(Math.Ceiling(Math.Max(mb * 1.5, mb + 300) / 100) * 100); }
        static int DefLimitHandles(int h) { return (int)(Math.Ceiling(Math.Max(h * 1.5, h + 2000) / 1000.0) * 1000); }
        // 两个小切换块"内存 | 句柄"（逻辑像素），选中的高亮
        void PaintModeChips(Graphics g, Rectangle mem, Rectangle hnd, bool byH, int hover)
        {
            Rectangle[] rs = { mem, hnd }; string[] t = { "按内存", "按句柄" };
            for (int i = 0; i < 2; i++)
            {
                bool on = (i == 1) == byH;
                if (on) g.FillRectangle(bAcc, rs[i]); else if (hover == i) g.FillRectangle(bDeep, rs[i]);
                g.DrawRectangle(on ? pAcc : pAccDim, rs[i]);
                Txt(g, t[i], fCNb, on ? cBg : cGray, rs[i].X, rs[i].Y, rs[i].Width, rs[i].Height, tfC);
            }
        }
        // 右键"超过上限时提醒 / 自动重启"：选按内存还是按句柄，填上限。取消返回 false
        bool PromptLimit(string name, bool auto, out bool byH, out int limit)
        {
            ProcRow r; rows.TryGetValue(name, out r);
            double mb = r != null ? r.PrivMB : 0; int hc = r != null ? r.Handles : 0;   // 句柄：同名进程合计
            bool mode = HandleLeaky(name);
            string what = auto ? "自动重启它" : "提醒你";
            const int w = 520, h = 268;
            bool ok = false; int hover = -1;
            BufferedPanel body;
            using (Form f = NewWindow("NOTICE", "监控这个程序", w, h, out body))
            {
                Rectangle cm = new Rectangle(22, 118, 84, 28), ch = new Rectangle(112, 118, 84, 28);
                TextBox tb = NewBox(body, 22, 158, 150, (mode ? DefLimitHandles(hc) : DefLimitMB(mb)).ToString());
                body.Paint += (s, e) =>
                {
                    Graphics g = e.Graphics;
                    Txt(g, string.Format("让看门猫监控 {0}（现在内存 {1:N0} MB · 句柄 {2:N0} 个）。\n看门猫每 10 分钟检查一次，也会专门记录它的走势。", name, mb, hc), fCN, cText, 22, 44, w - 44, 44, tfW);
                    Txt(g, mode ? "句柄超过多少个时" + what + "？（同名进程合计；句柄泄漏的程序内存不一定高）" : "内存超过多少 MB 时" + what + "？", fCN, cGray, 22, 90, w - 44, 22, tfL);
                    PaintModeChips(g, cm, ch, mode, hover);
                    Txt(g, mode ? "个句柄" : "MB", fCN, cText, 182, 158, 80, 28);
                };
                body.MouseMove += (s, e) => { int hv = cm.Contains(e.Location) ? 0 : ch.Contains(e.Location) ? 1 : -1; if (hv != hover) { hover = hv; body.Cursor = hv >= 0 ? Cursors.Hand : Cursors.Default; body.Invalidate(); } };
                body.MouseClick += (s, e) =>
                {
                    if (hover < 0 || (hover == 1) == mode) return;
                    string oldDef = (mode ? DefLimitHandles(hc) : DefLimitMB(mb)).ToString();
                    mode = hover == 1;
                    if (tb.Text.Trim() == oldDef || tb.Text.Trim() == "") tb.Text = (mode ? DefLimitHandles(hc) : DefLimitMB(mb)).ToString();
                    tb.Focus(); tb.SelectAll(); body.Invalidate();
                };
                Button bYes = NewBtn(body, "确定", w - 22 - 118 - 126, h - 46, 118, delegate { ok = true; f.Close(); }, true);
                Button bNo = NewBtn(body, "取消", w - 22 - 118, h - 46, 118, delegate { f.Close(); }, false);
                f.AcceptButton = bYes; f.CancelButton = bNo;
                f.Shown += delegate { tb.Focus(); tb.SelectAll(); };
                f.ShowDialog(this);
                byH = mode; limit = 0;
                if (!ok) return false;
                if (!int.TryParse(tb.Text.Trim(), out limit) || limit <= 0) { Say("请输入一个正整数（单位：" + (mode ? "个" : "MB") + "）。"); return false; }
                return true;
            }
        }

        // 输入框：取消返回 null
        string Prompt(string title, string msg, string def)
        {
            string[] box = { def ?? "" };
            return CyberDialog(title, msg, true, "确定", "取消", box, false) ? box[0] : null;
        }

        // ---------- 规则窗口：看全部规则，改上限 / 空闲时间 / 自动处理 / 开关 ----------
        static readonly Regex LogLine = new Regex(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d) (?:\[[^\]]*\] )?(FIX|DONE|NOTICE|CAPTURE|ANALYZE|HIGH|RESTART|REBUILD) (.*)$");
        List<string[]> ReadActionLog()   // [时间, 动作, 其余]，按时间顺序
        {
            List<string[]> o = new List<string[]>();
            try
            {
                if (File.Exists(LogFile))
                    foreach (string l in File.ReadAllLines(LogFile, System.Text.Encoding.UTF8))
                    {
                        Match m = LogLine.Match(l.Trim());
                        if (m.Success) o.Add(new[] { m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value });
                    }
            }
            catch { }
            return o;
        }
        // 看门猫日志里的英文核对结果，翻成一句中文
        static string CheckText(string s)
        {
            if (s == null) return "";
            if (s.StartsWith("checked: all back")) return "核对通过：都恢复了";
            if (s.StartsWith("checked: back to normal after one recovery")) return "补救一次后恢复";
            if (s.StartsWith("checked: running; log not updated")) return "在运行（日志没更新，静态灯效属正常）";
            if (s.StartsWith("no check")) return "没有设核对项";
            if (s.StartsWith("CHECK FAILED")) return "核对失败：" + s.Substring(Math.Min(s.Length, 15)).Replace("not running", "没在运行").Replace("service not running", "服务没在运行").Replace("log not updated", "日志没更新");
            return s;
        }
        // 某条规则最近一次的动作（来自看门猫日志）
        string LastActionOf(string id, List<string[]> log)
        {
            for (int i = log.Count - 1; i >= 0; i--)
            {
                string[] e = log[i];
                if (!e[2].StartsWith(id + ":")) continue;
                string t = e[0].Substring(5, 11);
                if (e[1] == "DONE")
                {
                    Match m = Regex.Match(e[2], @":\s*(\S+) MB -> (\S+) MB, (.*)$");
                    return m.Success ? string.Format("{0} 已处理 {1} → {2} MB · {3}", t, m.Groups[1].Value, m.Groups[2].Value, CheckText(m.Groups[3].Value)) : t + " 已处理";
                }
                if (e[1] == "NOTICE") return t + " 提醒过";
                if (e[1] == "FIX") return t + " 开始处理";
            }
            return "";
        }
        static string RuleState(Rule r) { return r.Disabled ? "已关闭" : r.Auto && r.FixType != "none" ? "自动处理" : "只提醒"; }
        static string RuleWhen(Rule r)
        {
            if (r.MinMB > 0) return string.Format("超过 {0:N0} MB", r.MinMB);
            if (r.MinFileMB > 0) return string.Format("{0} 超过 {1:N0} MB", Path.GetFileName(r.File ?? ""), r.MinFileMB);
            if (r.MinHandles > 0) return string.Format("句柄超过 {0:N0} 个", r.MinHandles);
            return "-";
        }
        static string RuleIdle(Rule r) { return (r.IdleMin > 0 ? r.IdleMin + " 分钟没操作" : "随时") + (r.SkipIfGame ? " · 不在游戏时" : ""); }
        static string VerifyText(Rule r)
        {
            Dictionary<string, object> v = Json.Obj(r.Raw, "verify");
            List<string> o = new List<string>();
            if (r.FixType == "restartService") o.Add("服务在运行");
            if (v != null)
            {
                object run; if (v.TryGetValue("running", out run) && run is System.Collections.IEnumerable && !(run is string))
                {
                    List<string> names = new List<string>(); foreach (object x in (System.Collections.IEnumerable)run) names.Add(Convert.ToString(x));
                    if (names.Count > 0) o.Add(string.Join("、", names) + " 都在");
                }
                string file = Json.Str(v, "file");
                if (file != null)
                {
                    List<string> texts = new List<string>(); object tx; if (v.TryGetValue("text", out tx) && tx is System.Collections.IEnumerable && !(tx is string)) foreach (object x in (System.Collections.IEnumerable)tx) texts.Add(Convert.ToString(x));
                    o.Add(Path.GetFileName(file.TrimEnd('\\')) + " 重新写入" + (texts.Count > 0 ? "了「" + string.Join("」或「", texts) + "」" : "") + (Json.Bool(v, "soft") ? "（没写也只提示）" : ""));
                }
            }
            return o.Count == 0 ? "（这条规则没有设核对项）" : string.Join("；", o) + "。不对会补救一次（再启动服务 / 按原来的方式再启动程序）";
        }

        void g_Line(Graphics g, int x, int y, int w) { g.FillRectangle(bDimLine, x, y, w, 1); }

        // 规则窗口的修改：存成 rules.local.json 里同 id 的一条（公共规则就整条复制过来再改），不动 rules.json
        void SaveRuleEdit(Rule r, double limit, double idle, bool auto, bool disabled)
        {
            List<Dictionary<string, object>> local = ReadLocalRules();
            Dictionary<string, object> d = local.FirstOrDefault(x => Json.Str(x, "id") == r.Id);
            if (d == null)
            {
                d = Json.Objects(Json.Parse(Json.Write(r.Raw))).FirstOrDefault() ?? new Dictionary<string, object>();
                local.Add(d);
            }
            Dictionary<string, object> when = Json.Obj(d, "when");
            if (when == null) { when = new Dictionary<string, object>(); d["when"] = when; }
            if (when.ContainsKey("minMB") || (!when.ContainsKey("minFileMB") && r.MinMB > 0)) when["minMB"] = limit;
            else if (when.ContainsKey("minFileMB")) when["minFileMB"] = limit;
            else if (when.ContainsKey("minHandles")) when["minHandles"] = limit;
            if (idle > 0) d["idleMin"] = idle; else d.Remove("idleMin");
            d["auto"] = auto;
            if (disabled) d["disabled"] = true; else d.Remove("disabled");
            WriteLocalRules(local);
        }

        // ---------- 已忽略的问题 ----------
        void ShowIgnoredWindow()
        {
            const int w = 820, h = 480;
            BufferedPanel body;
            using (Form f = NewWindow("IGNORED", "已忽略的问题", w, h, out body))
            {
                body.Paint += (s, e) => Txt(e.Graphics, "这些问题现在不会提醒；规则发现的问题，看门猫也不会自动处理。选中一条点\"恢复提醒\"。", fCN, cGray, 22, 40, w - 44, 20);
                BufferedListView l = NewList(body, new Rectangle(14, 66, w - 28, h - 66 - 62),
                    new object[,] { { "问题", 420 }, { "状态", 200 } },
                    (it, col) => it.Tag == null ? cGray : col == 1 ? (it.SubItems[1].Text.StartsWith("已确认") ? cCyan : cYellow) : cText);
                Action fill = delegate
                {
                    l.Items.Clear();
                    foreach (IgnoreEntry i in ActiveIgnores())
                    {
                        ListViewItem it = new ListViewItem(new[] { i.Label, i.Type == "normal" ? "已确认正常（不再提醒）" : "忽略到 " + UntilOf(i).ToString("MM-dd HH:mm") });
                        it.Tag = i.Key; l.Items.Add(it);
                    }
                    if (l.Items.Count == 0) l.Items.Add(new ListViewItem(new[] { "（现在没有被忽略或确认正常的问题）", "" }));
                };
                fill();
                NewBtn(body, "恢复提醒", 22, h - 52, 130, delegate
                {
                    if (l.SelectedItems.Count == 0 || !(l.SelectedItems[0].Tag is string)) return;
                    ignores.Remove((string)l.SelectedItems[0].Tag); SaveIgnores(); fill(); RefreshAll();
                }, true);
                NewBtn(body, "全部恢复", 160, h - 52, 130, delegate
                {
                    if (ActiveIgnores().Count == 0 || !Ask("全部恢复提醒？")) return;
                    ignores.Clear(); SaveIgnores(); fill(); RefreshAll();
                }, false);
                NewBtn(body, "关闭", w - 22 - 100, h - 52, 100, delegate { f.Close(); }, false);
                f.ShowDialog(this);
            }
        }
    }
}
