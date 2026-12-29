// 本机日志和记录的存放：保留多少天、最多占多少空间、放在哪（设置窗口的"日志与存储"）
//   保留时间 logKeepDays（默认 30 天，最少 7 天：稳定性评级要看最近 7 天的走势）
//   空间上限 logMaxMB（默认 100 MB）：超过时从最旧的开始删；今天的走势记录和正在写的日志不删
//   位置：程序和所有脚本一直用工具文件夹里的 data。换地方时把里面的东西搬过去，data 变成一个指过去的链接（目录联接，不需要管理员）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace WatchDog
{
    // 一个日志 / 记录文件。Old = 可以整个删掉（按天分开的走势记录、报告、现场）；日志本身只裁旧行，不整个删
    class StoreFile { public string Path; public long Size; public DateTime Time; public bool Old; }

    partial class Monitor
    {
        static readonly int[] KeepDayOpts = { 7, 14, 30, 60, 90 }, MaxMBOpts = { 20, 50, 100, 200, 500 };
        int LogKeepDays() { double d = Json.Num(ReadSettings(), "logKeepDays"); return d > 0 ? (int)Math.Max(7, Math.Min(3650, d)) : 30; }
        int LogMaxMB() { double d = Json.Num(ReadSettings(), "logMaxMB"); return d > 0 ? (int)Math.Max(20, Math.Min(100000, d)) : 100; }

        internal static List<StoreFile> StoreFiles(string tool, string data)
        {
            List<StoreFile> l = new List<StoreFile>();
            Action<string, bool, DateTime?> add = (f, old, t) =>
            {
                try { FileInfo i = new FileInfo(f); if (i.Exists) l.Add(new StoreFile { Path = f, Size = i.Length, Time = t ?? i.LastWriteTime, Old = old }); } catch { }
            };
            foreach (string n in new[] { "MemWatchdog.log", "Fix-NvTopps.log" }) add(Path.Combine(tool, n), false, null);
            if (!Directory.Exists(data)) return l;
            foreach (string f in Directory.GetFiles(data, "*.log")) add(f, false, null);
            foreach (string f in Directory.GetFiles(data, "*.etl")) add(f, true, null);
            // 走势记录：procv2-20261228.csv、sysv4-20261228.csv。按文件名里的日期算，今天的还在写，不删
            foreach (string f in Directory.GetFiles(data, "*.csv"))
            {
                Match m = Regex.Match(Path.GetFileName(f), @"^(?:proc|sys)\w*-(\d{8})\.csv$"); DateTime d;
                if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) add(f, d < DateTime.Today, d);
            }
            // 磁盘专家：按天分开的明细到期就删；每小时汇总、健康、提醒、文字日志很小，长期保留（看月度趋势用）
            string dd = Path.Combine(data, "disk");
            if (Directory.Exists(dd)) foreach (string f in Directory.GetFiles(dd))
            {
                Match m = Regex.Match(Path.GetFileName(f), @"^(?:minute|program|burst)-(\d{8})\.csv$"); DateTime d;
                if (m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) add(f, d < DateTime.Today, d); else add(f, false, null);
            }
            foreach (string sub in new[] { "reports", "incidents" })
            {
                string dir = Path.Combine(data, sub); if (!Directory.Exists(dir)) continue;
                foreach (string f in Directory.GetFiles(dir)) if (!Path.GetFileName(f).StartsWith(".")) add(f, true, null);   // .trace-* 是"今天录过了"的记号
            }
            return l;
        }
        // 该删哪些：先是过期的，再从最旧的开始，直到不超过上限
        internal static List<StoreFile> StorePlan(List<StoreFile> all, int days, int maxMB)
        {
            DateTime cutoff = DateTime.Today.AddDays(-days);
            List<StoreFile> del = all.Where(f => f.Old && f.Time < cutoff).ToList();
            long left = all.Sum(f => f.Size) - del.Sum(f => f.Size), max = maxMB * 1048576L;
            foreach (StoreFile f in all.Where(f => f.Old && f.Time >= cutoff).OrderBy(f => f.Time)) { if (left <= max) break; del.Add(f); left -= f.Size; }
            return del;
        }

        // 改保留时间 / 上限：会马上删掉东西时先问一声
        void SetStorage(int days, int maxMB)
        {
            List<StoreFile> del = StorePlan(StoreFiles(RulesDir, DataDir), days, maxMB);
            if (del.Count > 0 && !Ask(string.Format("改成保留 {0} 天、最多 {1} MB 后，会马上删掉 {2} 个旧文件（{3}），删掉就找不回来了。\n\n确定吗？", days, maxMB, del.Count, SizeText(del.Sum(f => f.Size) / 1048576.0)))) return;
            WriteSetting("logKeepDays", days); WriteSetting("logMaxMB", maxMB);
            if (!selfTest) Cleanup(RulesDir, DataDir, days, maxMB);
        }
        string StorageText()
        {
            List<StoreFile> all = StoreFiles(RulesDir, DataDir);
            return string.Format("已用 {0:N1} MB（{1} 个文件）。超过上限时从最旧的开始删", all.Sum(f => f.Size) / 1048576.0, all.Count);
        }

        // ---------- 位置 ----------
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint mode, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder buf, int n, uint flags);

        internal static bool IsLink(string dir) { try { return (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0; } catch { return false; } }
        // 文件夹真正在哪（data 是链接时返回指向的地方）
        internal static string RealDir(string dir)
        {
            if (!IsLink(dir)) return Path.GetFullPath(dir).TrimEnd('\\');
            using (SafeFileHandle h = CreateFile(dir, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero))
            {
                StringBuilder sb = new StringBuilder(1024);
                if (h.IsInvalid || GetFinalPathNameByHandle(h, sb, sb.Capacity, 0) <= 0) return dir;
                string p = sb.ToString();
                return p.StartsWith(@"\\?\") ? p.Substring(4) : p;
            }
        }
        static bool MakeLink(string link, string target)
        {
            ProcessStartInfo si = new ProcessStartInfo("cmd.exe", "/s /c \"mklink /J \"" + link + "\" \"" + target + "\"\"");
            si.UseShellExecute = false; si.CreateNoWindow = true;
            using (Process p = Process.Start(si)) p.WaitForExit(10000);
            return IsLink(link) && Directory.Exists(link);
        }
        // 把 from 里比较新的（或者 to 里没有的）文件复制过去
        static void CopyNewer(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from))
            {
                string t = Path.Combine(to, Path.GetFileName(f));
                if (!File.Exists(t) || File.GetLastWriteTimeUtc(f) > File.GetLastWriteTimeUtc(t).AddSeconds(2)) File.Copy(f, t, true);   // FAT 盘的时间只精确到 2 秒
            }
            foreach (string d in Directory.GetDirectories(from)) CopyNewer(d, Path.Combine(to, Path.GetFileName(d)));
        }
        static bool SameFiles(string from, string to)
        {
            foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                FileInfo a = new FileInfo(f), b = new FileInfo(to + f.Substring(from.Length));
                if (!b.Exists || (a.Length != b.Length && b.LastWriteTimeUtc <= a.LastWriteTimeUtc)) return false;
            }
            return true;
        }
        static bool Within(string a, string b) { return (a + "\\").StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase); }

        // 搬家。link = 工具文件夹里的 data；dest = 新位置（等于 link 就是搬回来）。返回 null = 成功，否则是没搬成的原因（东西还在原处）
        // 顺序：复制 → 核对 → 换链接 → 补上这期间新写的 → 再核对 → 删旧的。任何一步不对就退回原样
        internal static string MoveData(string link, string dest)
        {
            string old = null, copy = null; bool switched = false;
            link = Path.GetFullPath(link).TrimEnd('\\'); dest = Path.GetFullPath(dest).TrimEnd('\\');
            string cur = RealDir(link); bool wasLink = IsLink(link), back = string.Equals(dest, link, StringComparison.OrdinalIgnoreCase);
            if (string.Equals(cur, dest, StringComparison.OrdinalIgnoreCase)) return "已经在这个位置了";
            if (!back && (Within(dest, cur) || Within(cur, dest))) return "新位置不能在现在的文件夹里面，也不能包含它";
            if (dest.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(dest)).DriveType != DriveType.Fixed) return "只能放在这台电脑自己的硬盘上（网络盘、U 盘断开时会记录不了）";
            if (dest.Contains("%") || link.Contains("%")) return "文件夹名字里不能有 % 号";
            if (!back && Directory.Exists(dest) && Directory.EnumerateFileSystemEntries(dest).Any()) return "新位置的文件夹不是空的：" + dest;
            string q = Path.Combine(cur, "queue");
            if (Directory.Exists(q) && Directory.GetFiles(q, "*.json").Length > 0) return "正在处理一个修复，等几秒再试";
            try
            {
                long size = Directory.GetFiles(cur, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                if (new DriveInfo(Path.GetPathRoot(dest)).AvailableFreeSpace < size + 50 * 1048576L) return "新位置的磁盘空间不够";
                copy = back ? link + ".new" : dest;
                if (back && Directory.Exists(copy)) return "有上次没搬完留下的文件夹，请先看一下：" + copy;
                CopyNewer(cur, copy);
                if (!SameFiles(cur, copy)) throw new IOException("复制后核对不一致");
                if (wasLink) { old = cur; Directory.Delete(link); }   // 只删链接本身，不动里面的东西
                else { string o = link + ".old"; if (Directory.Exists(o)) throw new IOException("有上次没删掉的文件夹：" + o); Directory.Move(link, o); old = o; }
                switched = true;
                if (back) Directory.Move(copy, link);
                else if (!MakeLink(link, dest)) throw new IOException("没能建立链接（程序所在的磁盘要是 NTFS 格式）");
                copy = null;
            }
            catch (Exception ex)
            {
                try
                {
                    if (switched)
                    {
                        if (IsLink(link)) Directory.Delete(link);
                        if (wasLink) MakeLink(link, old); else Directory.Move(old, link);
                    }
                    if (copy != null && Directory.Exists(copy)) Directory.Delete(copy, true);
                }
                catch (Exception e2) { return "没搬成：" + ex.Message + "\n退回时也出错了：" + e2.Message + "\n记录还在：" + (old ?? cur); }
                return "没搬成，还在原来的位置：" + ex.Message;
            }
            try
            {
                CopyNewer(old, link);
                if (SameFiles(old, link)) { Directory.Delete(old, true); return null; }
            }
            catch { }
            return "已经搬过去了，但旧文件夹没删干净，可以自己看一下再删：" + old;
        }

        void ChangeDataDir(IWin32Window owner)
        {
            string pick;
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "选一个放日志和记录的文件夹（选中的文件夹不是空的，就在里面新建一个 WatchCat-data）";
                d.SelectedPath = Path.GetDirectoryName(RealDir(DataDir));
                if (d.ShowDialog(owner) != DialogResult.OK) return;
                pick = d.SelectedPath;
            }
            bool empty; try { empty = !Directory.EnumerateFileSystemEntries(pick).Any(); } catch { Say("没能打开这个文件夹：" + pick); return; }
            MoveDataTo(empty ? pick : Path.Combine(pick, "WatchCat-data"));
        }
        void MoveDataTo(string dest)
        {
            if (cleaning) { Say("正在清理旧日志，等几秒再试"); return; }
            if (!Ask("把日志、走势记录和设置从\n" + RealDir(DataDir) + "\n搬到\n" + dest + "\n\n搬完核对没问题才会删掉原来的。确定吗？")) return;
            string err; Cursor c = Cursor.Current; Cursor.Current = Cursors.WaitCursor;
            try { err = MoveData(DataDir, dest); } catch (Exception ex) { err = "没搬成：" + ex.Message; } finally { Cursor.Current = c; }
            if (err != null) Say(err);
        }
    }
}
