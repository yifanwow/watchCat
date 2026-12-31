// WatchCat 安装程序：程序包（zip）嵌在 exe 里，解压到用户目录（默认 %LOCALAPPDATA%\Programs\WatchCat，不需要管理员），
// 建开始菜单 / 桌面快捷方式，在"设置 → 应用"里登记卸载。卸载 = 安装目录里的 Uninstall.exe（就是这个程序的副本）加 --uninstall。
// 升级时直接装到同一个目录：只覆盖程序文件，data\ 记录、自己的规则、头像这些都不动。
// 由 Build-Release.ps1 编译（Windows 自带的 csc，C# 5）。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("WatchCat 安装程序")]
[assembly: AssemblyProduct("WatchCat")]
[assembly: AssemblyVersion("1.2.1.0")]
[assembly: AssemblyFileVersion("1.2.1.0")]

namespace WatchCatSetup
{
    static class App
    {
        public const string Version = "1.2.1";
        public const string Name = "WatchCat";
        public const string Exe = "WatchDog.exe";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WatchCat";
        // 用户自己的文件（不在程序包里），卸载时选"保留记录"就留着
        public static readonly string[] UserFiles = { "rules.local.json", "ignore.json", "notes.json", "profile.json", "avatar.png", "steam-avatar.png" };

        public static readonly Color Bg = Color.FromArgb(18, 8, 10), Panel = Color.FromArgb(30, 12, 15), Line = Color.FromArgb(120, 30, 40),
            Accent = Color.FromArgb(255, 70, 85), Cyan = Color.FromArgb(70, 220, 255), Text = Color.FromArgb(235, 225, 228), Gray = Color.FromArgb(150, 130, 135);

        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // 静默：Setup.exe --silent [--dir 路径] [--no-desktop] [--no-launch]；Uninstall.exe --uninstall --quiet [--wipe]
            List<string> a = args.ToList();
            if (a.Contains("--uninstall")) return Uninstaller.Run(a.Contains("--quiet"), a.Contains("--wipe"));
            if (a.Contains("--silent"))
            {
                int i = a.IndexOf("--dir");
                string dir = i >= 0 && i + 1 < a.Count ? a[i + 1] : InstalledDir() ?? DefaultDir;
                string err = InstallTo(Path.GetFullPath(dir), !a.Contains("--no-desktop"), !a.Contains("--no-launch"), null);
                return err == null ? 0 : 1;
            }
            Application.Run(new SetupForm());
            return 0;
        }

        public static string DefaultDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WatchCat"); } }

        // 安装本体（界面和静默安装共用）：关掉这个目录里在运行的 WatchCat → 解压 → 复制卸载程序 → 快捷方式 → 登记 → 可选打开。返回错误说明，成功返回 null
        public static string InstallTo(string dir, bool makeDesk, bool launch, Action<string> say)
        {
            if (say == null) say = delegate { };
            try
            {
                say("正在关闭 WatchCat…"); Stop(RunningIn(dir)); StopDisk(dir);
                Directory.CreateDirectory(dir);
                say("正在解压…");
                long size = 0;
                using (Stream s = Payload())
                using (ZipArchive z = new ZipArchive(s, ZipArchiveMode.Read))
                {
                    string root = dir.TrimEnd('\\') + "\\";
                    foreach (ZipArchiveEntry e in z.Entries)
                    {
                        string target = Path.GetFullPath(Path.Combine(dir, e.FullName));
                        if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;   // 防止包里的路径跑出安装目录
                        if (e.FullName.EndsWith("/")) { Directory.CreateDirectory(target); continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        e.ExtractToFile(target, true);
                        size += e.Length;
                    }
                }
                say("正在登记…");
                File.Copy(Application.ExecutablePath, Path.Combine(dir, "Uninstall.exe"), true);
                string exe = Path.Combine(dir, Exe);
                Shortcut(StartMenuLnk, exe, dir, "WatchCat 内存泄漏体检 + 修复");
                if (makeDesk) Shortcut(DesktopLnk, exe, dir, "WatchCat 内存泄漏体检 + 修复");
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
                {
                    k.SetValue("DisplayName", "WatchCat");
                    k.SetValue("DisplayVersion", Version);
                    k.SetValue("Publisher", "yifanovo");
                    k.SetValue("URLInfoAbout", "https://watchcat.yifanovo.com");
                    k.SetValue("InstallLocation", dir);
                    k.SetValue("DisplayIcon", exe + ",0");
                    k.SetValue("UninstallString", "\"" + Path.Combine(dir, "Uninstall.exe") + "\" --uninstall");
                    k.SetValue("QuietUninstallString", "\"" + Path.Combine(dir, "Uninstall.exe") + "\" --uninstall --quiet");
                    k.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord); k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
                if (launch) Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = true });
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        public static Stream Payload() { return Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"); }

        // 只关掉装在这个目录里的 WatchCat（不碰别的程序）
        public static List<Process> RunningIn(string dir)
        {
            List<Process> list = new List<Process>();
            foreach (Process p in Process.GetProcessesByName("WatchDog"))
            {
                try { if (string.Equals(Path.GetDirectoryName(p.MainModule.FileName), dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) list.Add(p); }
                catch { }
            }
            return list;
        }
        public static void Stop(List<Process> ps)
        {
            foreach (Process p in ps) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
        }

        // 磁盘专家是单独的进程（WatchCat 关掉后还会留 3 分钟）：先让后台记录存好退出，再关掉这个目录里还开着的面板
        public static void StopDisk(string dir)
        {
            string exe = Path.Combine(dir, @"addons\DiskExpert\DiskExpert.exe"); if (!File.Exists(exe)) return;
            try { using (Process p = Process.Start(new ProcessStartInfo(exe, "--stop") { UseShellExecute = false })) p.WaitForExit(6000); } catch { }
            List<Process> l = new List<Process>();
            foreach (Process p in Process.GetProcessesByName("DiskExpert")) try { if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) l.Add(p); } catch { }
            Stop(l);
        }

        // 用 WScript.Shell 建快捷方式（反射调用，不需要额外引用）
        public static void Shortcut(string lnk, string target, string dir, string desc)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
            Type st = sc.GetType();
            st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { dir });
            st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { desc });
            st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc, new object[] { target + ",0" });
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }
        public static string StartMenuLnk { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "WatchCat.lnk"); } }
        public static string DesktopLnk { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "WatchCat.lnk"); } }

        // 已经装过的位置（升级时默认装回原处）
        public static string InstalledDir()
        {
            try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey)) { string d = k == null ? null : k.GetValue("InstallLocation") as string; if (d != null && File.Exists(Path.Combine(d, Exe))) return d; } }
            catch { }
            return null;
        }

        public static Button Btn(string text, bool primary)
        {
            Button b = new Button(); b.Text = text; b.FlatStyle = FlatStyle.Flat; b.Height = 32; b.Cursor = Cursors.Hand;
            b.FlatAppearance.BorderColor = primary ? Accent : Line; b.BackColor = primary ? Color.FromArgb(90, 20, 28) : Panel; b.ForeColor = primary ? Color.White : Text;
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(130, 28, 40) : Color.FromArgb(50, 18, 24);
            return b;
        }
    }

    class SetupForm : Form
    {
        TextBox path; CheckBox desk, open; Button go, cancel, browse; Label status; ProgressBar bar;
        bool done;

        public SetupForm()
        {
            Text = "安装 WatchCat " + App.Version;
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi; Font = new Font("Microsoft YaHei UI", 9.5f);
            BackColor = App.Bg; ForeColor = App.Text; ClientSize = new Size(560, 330);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Label title = new Label { Text = "WatchCat " + App.Version, Font = new Font("Bahnschrift SemiBold", 18), ForeColor = App.Accent, AutoSize = true, Location = new Point(24, 18) };
            Label sub = new Label { Text = "Windows 内存泄漏体检 + 修复。装在你的用户目录里，不需要管理员权限；记录只存在本机。", ForeColor = App.Gray, AutoSize = false, Size = new Size(512, 40), Location = new Point(26, 58) };
            Label pl = new Label { Text = "安装位置", ForeColor = App.Cyan, AutoSize = true, Location = new Point(24, 108) };
            string def = App.InstalledDir() ?? App.DefaultDir;
            path = new TextBox { Text = def, Location = new Point(26, 132), Width = 418, BackColor = App.Panel, ForeColor = App.Text, BorderStyle = BorderStyle.FixedSingle };
            browse = App.Btn("浏览…", false); browse.SetBounds(452, 129, 84, 30);
            browse.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog { Description = "选一个文件夹，WatchCat 会装在它下面的 WatchCat 文件夹里" })
                    if (d.ShowDialog(this) == DialogResult.OK) path.Text = Path.Combine(d.SelectedPath, "WatchCat");
            };
            desk = new CheckBox { Text = "在桌面放一个快捷方式", Checked = true, AutoSize = true, Location = new Point(26, 172), ForeColor = App.Text };
            open = new CheckBox { Text = "装好后打开 WatchCat", Checked = true, AutoSize = true, Location = new Point(26, 198), ForeColor = App.Text };
            bool upgrade = App.InstalledDir() != null;
            Label note = new Label { Text = upgrade ? "已经装过：这次会覆盖程序文件，记录、自己的规则和头像都会保留。" : "开始菜单会有 WatchCat；卸载在 Windows 设置 → 应用 里。", ForeColor = App.Gray, AutoSize = false, Size = new Size(512, 20), Location = new Point(26, 228) };
            bar = new ProgressBar { Location = new Point(26, 252), Size = new Size(510, 6), Visible = false };
            status = new Label { Text = "", ForeColor = App.Cyan, AutoSize = false, Size = new Size(320, 22), Location = new Point(26, 285) };
            go = App.Btn(upgrade ? "升级" : "安装", true); go.SetBounds(356, 280, 90, 32);
            cancel = App.Btn("取消", false); cancel.SetBounds(452, 280, 84, 32);
            go.Click += delegate { if (done) Close(); else Install(); };
            cancel.Click += delegate { Close(); };
            Controls.AddRange(new Control[] { title, sub, pl, path, browse, desk, open, note, bar, status, go, cancel });
            AcceptButton = go;
        }

        void Install()
        {
            string dir;
            try { dir = Path.GetFullPath(path.Text.Trim()); }
            catch { MessageBox.Show(this, "安装位置不对。", Text); return; }
            if (Path.GetPathRoot(dir).TrimEnd('\\').Length >= dir.TrimEnd('\\').Length) { MessageBox.Show(this, "不能直接装在磁盘根目录，请选一个文件夹。", Text); return; }
            List<Process> running = App.RunningIn(dir);
            if (running.Count > 0 && MessageBox.Show(this, "WatchCat 正在运行，要先把它关掉才能升级。\n关掉并继续？", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            go.Enabled = cancel.Enabled = browse.Enabled = path.Enabled = desk.Enabled = open.Enabled = false;
            bar.Visible = true; bar.Style = ProgressBarStyle.Marquee;
            bool makeDesk = desk.Checked, launch = open.Checked;
            Thread t = new Thread(delegate ()
            {
                App.Stop(running);
                string err = App.InstallTo(dir, makeDesk, launch, Say);
                BeginInvoke((Action)delegate
                {
                    bar.Visible = false;
                    if (err != null) { status.ForeColor = App.Accent; status.Text = "安装失败：" + err; go.Enabled = cancel.Enabled = browse.Enabled = path.Enabled = desk.Enabled = open.Enabled = true; return; }
                    status.Text = "装好了。后台每 10 分钟检查可以在 WatchCat 的设置里打开。";
                    status.Width = 330;
                    done = true; go.Text = "完成"; go.Enabled = true;
                });
            });
            t.IsBackground = true; t.Start();
        }
        void Say(string s) { try { BeginInvoke((Action)delegate { status.Text = s; }); } catch { } }
    }

    static class Uninstaller
    {
        public static int Run(bool quiet, bool wipeQuiet)
        {
            string dir = Path.GetDirectoryName(Application.ExecutablePath);
            string exe = Path.Combine(dir, App.Exe);
            const string title = "卸载 WatchCat";
            if (!File.Exists(exe)) { if (!quiet) MessageBox.Show("这个文件夹里没有 WatchCat：\n" + dir, title); return 1; }
            if (!quiet && MessageBox.Show("要卸载 WatchCat 吗？\n\n会关掉 WatchCat，删掉后台检查任务（可能要管理员确认）、快捷方式和程序文件。", title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
            bool wipe = quiet ? wipeQuiet : MessageBox.Show("同时删除 WatchCat 的记录吗？\n（内存走势、修复记录、你改过的规则、头像）\n\n选\"否\"会保留在：\n" + dir, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

            App.Stop(App.RunningIn(dir)); App.StopDisk(dir);
            // 后台任务：只有指向这个目录的才删（同一台电脑上可能还有别处的 WatchCat）
            string tasks = "";
            foreach (string tn in new[] { "MemWatchdog", "WatchCatFix", "WatchCatDisplay" }) tasks += TaskXml(tn);
            if (tasks.IndexOf(dir, StringComparison.OrdinalIgnoreCase) >= 0 && File.Exists(Path.Combine(dir, "Install-Watchdog.ps1")))
            {
                try
                {
                    Process p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -File \"" + Path.Combine(dir, "Install-Watchdog.ps1") + "\" -Uninstall -Quiet")
                    { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
                    p.WaitForExit(60000);
                }
                catch { if (!quiet) MessageBox.Show("没有删掉后台检查任务（管理员确认被取消了）。\n以后可以在\"任务计划程序\"里删除 MemWatchdog、WatchCatFix、WatchCatDisplay。", title); }
            }
            foreach (string l in new[] { App.StartMenuLnk, App.DesktopLnk }) { try { if (File.Exists(l)) File.Delete(l); } catch { } }
            try { Registry.CurrentUser.DeleteSubKeyTree(App.UninstallKey); } catch { }

            // 删程序文件：按程序包里的清单删，自己的文件按选择保留
            HashSet<string> dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (Stream s = App.Payload())
                using (ZipArchive z = new ZipArchive(s, ZipArchiveMode.Read))
                    foreach (ZipArchiveEntry e in z.Entries)
                    {
                        string f = Path.GetFullPath(Path.Combine(dir, e.FullName));
                        if (!f.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                        if (e.FullName.EndsWith("/")) { dirs.Add(f.TrimEnd('\\')); continue; }
                        try { if (File.Exists(f)) File.Delete(f); } catch { }
                        // 这个文件所在的每一级文件夹都记下（assets\mascot\idle → assets\mascot → assets），后面空了就删
                        for (string d = Path.GetDirectoryName(f); d != null && d.Length > dir.Length; d = Path.GetDirectoryName(d)) dirs.Add(d);
                    }
            }
            catch { }
            if (wipe)
            {
                // data 可能是指到别处的链接（设置里换过存放位置）：直接删只会删掉链接，所以先删里面的东西
                string data = Path.Combine(dir, "data");
                if (Directory.Exists(data))
                {
                    foreach (string f in Directory.GetFiles(data)) { try { File.Delete(f); } catch { } }
                    foreach (string d in Directory.GetDirectories(data)) { try { Directory.Delete(d, true); } catch { } }
                    try { Directory.Delete(data); } catch { }
                }
                foreach (string f in App.UserFiles) { try { File.Delete(Path.Combine(dir, f)); } catch { } }
                foreach (string f in Directory.GetFiles(dir, "*.log")) { try { File.Delete(f); } catch { } }
            }
            // 空了的子文件夹从深到浅删掉（不是空的就留着）
            foreach (string d in dirs.OrderByDescending(x => x.Length)) { try { if (d.Length > dir.Length && Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { } }
            // 自己（Uninstall.exe）正在运行删不掉：退出后由 cmd 删，目录空了就一起删
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping 127.0.0.1 -n 3 >nul & del /f /q \"" + Application.ExecutablePath + "\" & rmdir \"" + dir + "\"")
            { WindowStyle = ProcessWindowStyle.Hidden, CreateNoWindow = true, UseShellExecute = false });
            if (!quiet) MessageBox.Show(wipe ? "WatchCat 已卸载。" : "WatchCat 已卸载。记录保留在：\n" + dir, title);
            return 0;
        }

        static string TaskXml(string name)
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo("schtasks.exe", "/query /tn \"" + name + "\" /xml") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                using (Process p = Process.Start(si)) { string o = p.StandardOutput.ReadToEnd(); p.WaitForExit(10000); return o; }
            }
            catch { return ""; }
        }
    }
}
