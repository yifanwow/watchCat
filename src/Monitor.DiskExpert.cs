// 可选模块"磁盘专家"（addons\DiskExpert\DiskExpert.exe，源码也在那个文件夹）：默认不带、不启用，在设置里解锁
// 主程序这边只管：开关、每分钟看一眼它在不在、把它写的提醒用托盘气泡弹出来、打开面板。没解锁时什么都不做
// 监测和面板都在单独的进程里：不占主程序的内存，出错也不影响主程序
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WatchDog
{
    partial class Monitor
    {
        ActTile tDisk; bool diskTip; DateTime diskAlertStamp;
        string DiskExe { get { return Path.Combine(ToolDir, @"addons\DiskExpert\DiskExpert.exe"); } }
        string DiskDir { get { return Path.Combine(DataDir, "disk"); } }
        bool DiskOn() { return Json.Bool(ReadSettings(), "diskExpert") && File.Exists(DiskExe); }

        void RunDisk(string args)
        {
            if (selfTest) return;
            try { using (Process.Start(new ProcessStartInfo(DiskExe, args + " --data \"" + DataDir + "\"") { UseShellExecute = false })) { } } catch { }
        }
        static bool DiskWatching() { try { using (System.Threading.Mutex.OpenExisting("Local\\WatchCat.DiskExpert")) return true; } catch { return false; } }
        void SetDisk(bool on)
        {
            if (on && !File.Exists(DiskExe)) { if (Ask("还没有安装磁盘专家模块。\n\n它是可选的，不包含在 WatchCat 里。在下载页找到 WatchCat-DiskExpert 开头的 zip，解压到 WatchCat 的文件夹，再回来点一次“解锁”。\n\nWatchCat 的文件夹：" + ToolDir + "\n\n现在打开下载页吗？")) StartShell("https://github.com/yifanwow/watchCat/releases/latest", ""); return; }
            if (on) WriteSetting("diskAlertSeen", DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            WriteSetting("diskExpert", on); RunDisk(on ? "--watch" : "--stop"); SyncDiskTile();
        }
        void OpenDiskPanel()
        {
            Palette p = Theme;
            RunDisk("--panel --colors " + string.Join(",", new[] { p.Bg, p.Panel, p.Deep, p.Ok, p.Warn, p.Bad, p.Accent, p.AccentDim, p.Text, p.Gray, p.Sel }.Select(c => c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2"))));
        }
        void OpenDiskLog()
        {
            string f = Directory.Exists(DiskDir) ? Directory.GetFiles(DiskDir, "磁盘日志-*.txt").OrderBy(x => x).LastOrDefault() : null;
            if (f != null) StartShell(f, ""); else Say("还没有日志：开启后，过完第一个整点就会有。");
        }
        string DiskText()
        {
            if (!DiskOn()) return "可选模块：记录每块硬盘写了多少、是谁写的，写入异常或健康变差时提醒";
            return (DiskWatching() ? "正在记录" : "正在启动") + (taskInstalled ? "" : "；打开后台看门猫后才有每个程序的真实写盘量") + "。只提醒，不处理任何程序";
        }

        // 右下角操作区的格子：解锁后才有
        void SyncDiskTile()
        {
            bool on = DiskOn(); if (on == (tDisk != null)) return;
            if (on) { tDisk = Tile(0, "\uEDA2", "磁盘专家", OpenDiskPanel); tDisk.IconColor = cAccent; }
            else { actTiles.Remove(tDisk); tDisk = null; }
            LayoutActions(); actions.Invalidate();
        }

        // 每分钟（UpdateSlow）：没在运行就启动；有新的提醒就弹托盘气泡，点气泡打开面板
        void DiskTick()
        {
            SyncDiskTile();
            if (selfTest || tDisk == null) return;
            if (!DiskWatching()) RunDisk("--watch");
            string f = Path.Combine(DiskDir, "提醒.csv"); if (!File.Exists(f)) return;
            DateTime m = File.GetLastWriteTimeUtc(f); if (m == diskAlertStamp) return; diskAlertStamp = m;
            string seen = Json.Str(ReadSettings(), "diskAlertSeen") ?? "";
            List<Dictionary<string, string>> l = Csv.Read(f).Where(r => Csv.Has(r, "说明") && string.CompareOrdinal(r["时间"], seen) > 0).ToList();
            if (l.Count == 0 || tray == null) return;
            WriteSetting("diskAlertSeen", l.Max(r => r["时间"]));
            Dictionary<string, string> a = l.LastOrDefault(r => r["级别"] == "严重") ?? l[l.Count - 1];
            diskTip = true;
            tray.ShowBalloonTip(10000, a["硬盘"] + " 盘：" + a["标题"], a["说明"] + (l.Count > 1 ? "（还有 " + (l.Count - 1) + " 条）" : ""), a["级别"] == "严重" ? ToolTipIcon.Error : ToolTipIcon.Warning);
        }
        void BuildDiskTray()
        {
            ToolStripMenuItem i = MenuItem(trayMenu, "磁盘专家", delegate { OpenDiskPanel(); });
            trayMenu.Opening += delegate { i.Visible = DiskOn(); };
            tray.BalloonTipClicked += delegate { if (diskTip) OpenDiskPanel(); };
            tray.BalloonTipClosed += delegate { diskTip = false; };
        }
    }
}
