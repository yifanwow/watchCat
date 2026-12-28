// 本机日志 / 记录的清理：每天在后台查一次（自测模式不动真实文件）。保留天数和空间上限在设置里改（见 Monitor.Storage.cs），默认 30 天、100 MB。
//   - 每行以日期开头的日志（MemWatchdog.log、data\queue.log、data\display-power.log）：只删过期的行，其余原样保留
//   - 按天分开的走势记录 CSV、data\reports\（问题报告）、data\incidents\（句柄现场 / 内存分析，另外最多 40 份）：删过期的；总量超过上限时从最旧的开始删
//   - 只有时间没有日期的日志（Fix-NvTopps.log、data\pet.log）：这么多天没写过就整个删掉
// 窗口没开着时，过期的走势记录由后台看门猫（MemWatchdog.ps1）按同样的天数清理。
// 正被别的程序写着的文件跳过，第二天再试；不会因为清理丢掉正在写入的行。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace WatchDog
{
    partial class Monitor
    {
        bool cleaning;

        void MaybeCleanup()
        {
            if (selfTest || cleaning) return;
            DateTime last; DateTime.TryParse(Json.Str(ReadSettings(), "cleanupAt") ?? "", out last);
            if ((DateTime.Now - last).TotalHours < 24) return;
            cleaning = true;
            WriteSetting("cleanupAt", DateTime.Now.ToString("s"));
            string tool = RulesDir, data = DataDir; int days = LogKeepDays(), maxMB = LogMaxMB();
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Cleanup(tool, data, days, maxMB); }
                catch { }
                finally { cleaning = false; }
            });
        }

        internal static void Cleanup(string tool, string data, int days, int maxMB)
        {
            DateTime cutoff = DateTime.Now.AddDays(-days);
            foreach (string f in new[] { Path.Combine(tool, "MemWatchdog.log"), Path.Combine(data, "queue.log"), Path.Combine(data, "display-power.log") })
                TrimDatedLog(f, cutoff);
            foreach (string f in new[] { Path.Combine(tool, "Fix-NvTopps.log"), Path.Combine(data, "pet.log") })
                try { if (File.Exists(f) && File.GetLastWriteTime(f) < cutoff) File.Delete(f); } catch { }
            foreach (StoreFile f in StorePlan(StoreFiles(tool, data), days, maxMB)) try { File.Delete(f.Path); } catch { }
        }

        // 删掉日期早于 cutoff 的行（行首 yyyy-MM-dd）。没有日期的行（多行内容的续行）跟着上一行走。
        // 独占打开再读写，写日志的程序同时追加时会等下一次；保留原来有没有 BOM
        internal static int TrimDatedLog(string file, DateTime cutoff)
        {
            if (!File.Exists(file)) return 0;
            try
            {
                using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    byte[] raw = new byte[fs.Length]; int n = 0;
                    while (n < raw.Length) { int k = fs.Read(raw, n, raw.Length - n); if (k <= 0) break; n += k; }
                    bool bom = n >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                    string text = Encoding.UTF8.GetString(raw, bom ? 3 : 0, n - (bom ? 3 : 0));
                    string[] lines = text.Split('\n');
                    StringBuilder keep = new StringBuilder(text.Length); int dropped = 0; bool keepCur = true;
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string l = lines[i];
                        if (i == lines.Length - 1 && l.Length == 0) break;   // 结尾的换行
                        DateTime t;
                        if (l.Length >= 10 && DateTime.TryParseExact(l.Substring(0, 10), "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out t)) keepCur = t >= cutoff.Date;
                        if (keepCur) keep.Append(l).Append('\n'); else dropped++;
                    }
                    if (dropped == 0) return 0;
                    byte[] outB = Encoding.UTF8.GetBytes(keep.ToString());
                    fs.SetLength(0); fs.Position = 0;
                    if (bom) fs.Write(new byte[] { 0xEF, 0xBB, 0xBF }, 0, 3);
                    fs.Write(outB, 0, outB.Length);
                    return dropped;
                }
            }
            catch { return 0; }   // 正被写着（锁住）或读不了：明天再试
        }
    }
}
