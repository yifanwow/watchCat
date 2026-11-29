// 本机日志 / 记录的清理：默认保留最近 30 天，每天在后台查一次（自测模式不动真实文件）。
//   - 每行以日期开头的日志（MemWatchdog.log、data\queue.log、data\display-power.log）：只删 30 天前的行，其余原样保留
//   - data\reports\（问题报告）、data\incidents\（句柄现场 / 内存分析，另外最多 40 份）：删 30 天前的文件
//   - 只有时间没有日期的日志（Fix-NvTopps.log、data\pet.log）：30 天没写过就整个删掉
// 走势记录 CSV 由后台看门猫（MemWatchdog.ps1）按 7 天清理，这里不动。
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
        const int LogKeepDays = 30;
        bool cleaning;

        void MaybeCleanup()
        {
            if (selfTest || cleaning) return;
            DateTime last; DateTime.TryParse(Json.Str(ReadSettings(), "cleanupAt") ?? "", out last);
            if ((DateTime.Now - last).TotalHours < 24) return;
            cleaning = true;
            WriteSetting("cleanupAt", DateTime.Now.ToString("s"));
            string tool = RulesDir, data = DataDir;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Cleanup(tool, data, DateTime.Now.AddDays(-LogKeepDays)); }
                catch { }
                finally { cleaning = false; }
            });
        }

        static void Cleanup(string tool, string data, DateTime cutoff)
        {
            foreach (string f in new[] { Path.Combine(tool, "MemWatchdog.log"), Path.Combine(data, "queue.log"), Path.Combine(data, "display-power.log") })
                TrimDatedLog(f, cutoff);
            foreach (string f in new[] { Path.Combine(tool, "Fix-NvTopps.log"), Path.Combine(data, "pet.log") })
                try { if (File.Exists(f) && File.GetLastWriteTime(f) < cutoff) File.Delete(f); } catch { }
            foreach (string d in new[] { Path.Combine(data, "reports"), Path.Combine(data, "incidents") })
            {
                if (!Directory.Exists(d)) continue;
                foreach (string f in Directory.GetFiles(d))
                    try { if (File.GetLastWriteTime(f) < cutoff) File.Delete(f); } catch { }
            }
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
