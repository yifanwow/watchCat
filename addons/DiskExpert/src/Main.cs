// 入口。由 WatchCat 启动，自己单独运行也可以：
//   DiskExpert.exe --watch  [--data 文件夹]                    后台监测（没有窗口；WatchCat 退出 3 分钟后跟着退出）
//   DiskExpert.exe --panel  [--data 文件夹] [--colors a,b,…]    打开面板，关掉就结束
//   DiskExpert.exe --stop                                     让后台监测存好数据后退出
//   自测：--name x（和正式的分开）、--nofollow（不跟着 WatchCat 退出）、--snap x.png [--range 0-3] [--pick 第几格] [--disk F]（面板截图）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace DiskExpert
{
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        internal static string EventBase = "Local\\WatchCat.DiskExpert";

        [STAThread]
        static int Main(string[] argv)
        {
            Dictionary<string, string> a = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < argv.Length; i++) if (argv[i].StartsWith("--")) { bool v = i + 1 < argv.Length && !argv[i + 1].StartsWith("--"); a[argv[i].Substring(2)] = v ? argv[i + 1] : ""; if (v) i++; }
            string s, data = a.TryGetValue("data", out s) ? s : Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\data"));
            if (a.TryGetValue("name", out s)) EventBase += "." + s;
            if (a.ContainsKey("stop")) return Stop();
            if (a.ContainsKey("watch")) return Watch(data, !a.ContainsKey("nofollow"));
            SetProcessDPIAware(); Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            if (!a.ContainsKey("snap"))
                foreach (Process p in Process.GetProcessesByName("DiskExpert")) using (p) if (p.MainWindowHandle != IntPtr.Zero) { SetForegroundWindow(p.MainWindowHandle); return 0; }   // 已经开着：叫到最前
            using (Panel1 f = new Panel1(data, a.TryGetValue("colors", out s) ? s : ""))
            {
                if (a.TryGetValue("snap", out s)) { string r, k; f.Snap(s, a.TryGetValue("range", out r) ? int.Parse(r) : 0, a.TryGetValue("pick", out k) ? int.Parse(k) : -1, a.TryGetValue("disk", out s) ? s : null); return 0; }
                Application.Run(f);
            }
            return 0;
        }
        static int Watch(string data, bool follow)
        {
            bool own;
            using (Mutex m = new Mutex(true, EventBase, out own))
            {
                if (!own) return 0;
                try { using (Process me = Process.GetCurrentProcess()) me.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }   // 游戏和工作优先
                using (EventWaitHandle exit = new EventWaitHandle(false, EventResetMode.ManualReset, EventBase + ".Exit"))
                using (EventWaitHandle flush = new EventWaitHandle(false, EventResetMode.AutoReset, EventBase + ".Flush"))
                    new Watcher(data, follow).Run(exit, flush);
                m.ReleaseMutex();
            }
            return 0;
        }
        static int Stop()
        {
            try { using (EventWaitHandle e = EventWaitHandle.OpenExisting(EventBase + ".Exit")) e.Set(); } catch { return 0; }
            for (int i = 0; i < 50; i++) { Thread.Sleep(100); try { using (Mutex.OpenExisting(EventBase)) { } } catch { return 0; } }
            return 1;
        }
        internal static bool Watching() { try { using (Mutex.OpenExisting(EventBase)) return true; } catch { return false; } }
        internal static void AskFlush() { try { using (EventWaitHandle e = EventWaitHandle.OpenExisting(EventBase + ".Flush")) e.Set(); } catch { } }
    }
}
