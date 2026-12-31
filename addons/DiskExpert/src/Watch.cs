// 后台监测（DiskExpert.exe --watch）：没有窗口，每分钟醒一次。
//   每分钟：每块硬盘实际写了多少（反复改写也算）、每个程序的写入计数、哪些文件被改动（只记在内存里）
//   一分钟写入超过 BurstMB 时，才把当时的程序和文件夹写进明细，并判断原因
//   记录先攒在内存里，每 10 分钟写一次文件，避免自己变成"频繁写硬盘"的程序
// 只记录和提醒，不结束、不限制任何程序
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DiskExpert
{
    class Touch { public int Events; public bool Created; }
    class Tracker : IDisposable
    {
        const int MaxFiles = 20000;   // 一分钟里最多记这么多个文件，防止大量解压时占内存
        ConcurrentDictionary<string, Touch> d = New(); FileSystemWatcher w; readonly string root, skip;
        static ConcurrentDictionary<string, Touch> New() { return new ConcurrentDictionary<string, Touch>(StringComparer.OrdinalIgnoreCase); }
        public Tracker(char letter, string skipDir) { root = letter + ":\\"; skip = skipDir + "\\"; Start(); }
        void Start()
        {
            w = new FileSystemWatcher(root); w.IncludeSubdirectories = true; w.InternalBufferSize = 65536;
            w.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName;
            w.Changed += (s, e) => Hit(e.FullPath, false); w.Created += (s, e) => Hit(e.FullPath, true); w.Renamed += (s, e) => Hit(e.FullPath, false);
            w.EnableRaisingEvents = true;
        }
        void Hit(string p, bool created)
        {
            if (p.StartsWith(skip, StringComparison.OrdinalIgnoreCase)) return;
            Touch t;
            if (!d.TryGetValue(p, out t)) { if (d.Count >= MaxFiles) return; t = d.GetOrAdd(p, new Touch()); }
            Interlocked.Increment(ref t.Events); if (created) t.Created = true;
        }
        public ConcurrentDictionary<string, Touch> Take() { return d.IsEmpty ? null : Interlocked.Exchange(ref d, New()); }
        public void Dispose() { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
    }

    class MinuteRow { public DateTime T; public string Disk; public double W, R; }

    class Watcher
    {
        internal const double BurstMB = 100;                                    // 一分钟超过这么多：记明细（平时约 10 MB，95% 的时间低于 47 MB）
        const double Hour1MB = 10 * 1024, Hour3MB = 5 * 1024, Day1MB = 100 * 1024;   // 提醒：1 小时 10 GB；连续 3 小时每小时 5 GB；24 小时 100 GB
        const int FlushMin = 10;

        readonly Store st; readonly bool follow; readonly string dataDir;
        List<Disk> disks = new List<Disk>(); readonly Dictionary<char, Tracker> track = new Dictionary<char, Tracker>();
        readonly Dictionary<int, long[]> lastDisk = new Dictionary<int, long[]>();
        Dictionary<string, Proc> lastProc; long lastPage;
        readonly Dictionary<string, double> usual = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);     // 每个程序平时一分钟的计数：区分"一直这么多"和"突然变多"
        readonly Dictionary<string, double> progMB = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);   // 还没写进文件的程序计数
        readonly List<MinuteRow> day = new List<MinuteRow>();                    // 最近 24 小时，判断提醒用
        readonly StringBuilder bufMin = new StringBuilder(), bufBurst = new StringBuilder();
        DateTime bufDay = DateTime.Today, lastFlush = DateTime.Now, lastHealth = DateTime.MinValue, lastHour, truthStamp;
        Dictionary<string, long> truth; long truthTotal; Dictionary<int, long> truthDisk; readonly Dictionary<string, Dictionary<string, double>> seenOn = new Dictionary<string, Dictionary<string, double>>(StringComparer.OrdinalIgnoreCase); readonly Dictionary<string, Health> health = new Dictionary<string, Health>();
        readonly Dictionary<string, DateTime> alerted = new Dictionary<string, DateTime>(); int alone, ticks;

        public Watcher(string dataDir, bool follow) { this.dataDir = dataDir; st = new Store(dataDir); this.follow = follow; }

        public void Run(WaitHandle exit, WaitHandle flush)
        {
            Start();
            WaitHandle[] ev = { exit, flush };
            DateTime next = DateTime.Now.AddMinutes(1);
            while (true)
            {
                int ms = (int)Math.Max(0, Math.Min(60000, (next - DateTime.Now).TotalMilliseconds));
                int k = WaitHandle.WaitAny(ev, ms);
                if (k == 0) break;
                if (k == 1) { Safe(Flush); continue; }
                if (DateTime.Now < next) continue;
                Safe(Tick); next = DateTime.Now.AddMinutes(1);
                if (follow && !WatchCatRunning()) { if (++alone >= 3) break; } else alone = 0;   // 看门猫退出 3 分钟后自己也退出（更新重启不受影响）
            }
            Safe(Flush);
            foreach (Tracker t in track.Values) t.Dispose();
        }
        void Safe(Action a) { try { a(); } catch (Exception ex) { try { File.WriteAllText(st.P("error.txt"), DateTime.Now.ToString("s") + "\r\n" + ex); } catch { } } }
        static bool WatchCatRunning() { try { using (Mutex.OpenExisting("Local\\yifanwow.WatchDog")) return true; } catch { return false; } }

        void Start()
        {
            DateTime now = DateTime.Now, from = now.AddHours(-24);
            foreach (string f in new[] { st.Minute(from), st.Minute(now) }.Distinct())
                foreach (string[] c in Store.Read(f)) { DateTime t; if (c.Length >= 4 && Store.Time(c[0], out t) && t >= from) day.Add(new MinuteRow { T = t, Disk = c[1], W = Store.D(c[2]), R = Store.D(c[3]) }); }
            foreach (string[] c in Store.Read(st.Hours)) { DateTime t; if (c.Length >= 4 && Store.Time(c[0], out t) && t > lastHour) lastHour = t; }
            foreach (string[] c in Store.Read(st.Alerts)) { DateTime t; if (c.Length >= 4 && Store.Time(c[0], out t)) alerted[c[1] + c[3]] = t; }
            DateTime lastSeen = DateTime.MinValue; Dictionary<string, DateTime> seen = new Dictionary<string, DateTime>();
            foreach (string[] c in Store.Read(st.HealthFile))
            {
                DateTime t; if (c.Length < 9 || !Store.Time(c[0], out t)) continue;
                health[c[1]] = new Health { Used = (int)Store.D(c[3]), Spare = (int)Store.D(c[4]), MediaErrors = (long)Store.D(c[5]), WrittenTB = Store.D(c[7]), Critical = (int)Store.D(c[8]) }; seen[c[1]] = t;
            }
            FindDisks(); lastProc = Snapshot(); lastPage = Sys.PageFileWritten();
            // 没开着的那段时间：硬盘自己的累计数还在涨，能算出总共写了多少
            foreach (Disk d in disks)
            {
                Health h = Sys.ReadHealth(d.Num), o; DateTime t;
                if (h == null || !health.TryGetValue(d.Name, out o) || !seen.TryGetValue(d.Name, out t) || (now - t).TotalHours < 2) continue;
                double gb = (h.WrittenTB - o.WrittenTB) * 1000;
                if (gb >= 1) Log(now, string.Format("{0} 盘：{1:MM-dd HH:mm} 到现在没有连续记录，这段时间硬盘自己的计数增加了约 {2:0} GB", d.Name, t, gb));
            }
            foreach (string[] c in Store.Read(st.P("分盘比例.csv"))) if (c.Length >= 3) AddSeen(c[0], c[1], Store.D(c[2]));
            Safe(CheckHealth); Safe(RollHours); Safe(ReadTruth);
        }
        void FindDisks()
        {
            disks = Sys.Disks();
            foreach (Disk d in disks)
            {
                if (!lastDisk.ContainsKey(d.Num)) { long r, w; if (Sys.Totals(d.Num, out r, out w)) lastDisk[d.Num] = new[] { r, w }; }
                foreach (char c in d.Letters) if (!track.ContainsKey(c)) try { track[c] = new Tracker(c, st.Dir); } catch { }
            }
        }
        static Dictionary<string, Proc> Snapshot() { Dictionary<string, Proc> d = new Dictionary<string, Proc>(); foreach (Proc p in Sys.Procs(false)) d[p.Key] = p; return d; }

        void Tick()
        {
            DateTime now = DateTime.Now;
            if (now.Date != bufDay) { Flush(); bufDay = now.Date; }
            // 程序计数：和上一分钟比
            Dictionary<string, Proc> cur = Snapshot(); Dictionary<string, double> min = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (Proc p in cur.Values)
            {
                Proc o; double mb = (p.Written - (lastProc.TryGetValue(p.Key, out o) ? o.Written : 0)) / 1048576.0;
                if (mb > 0) { double v; min.TryGetValue(p.Name, out v); min[p.Name] = v + mb; }
            }
            lastProc = cur;
            Dictionary<string, double> extra = new Dictionary<string, double>();
            foreach (KeyValuePair<string, double> kv in min)
            {
                double u, v; usual.TryGetValue(kv.Key, out u); extra[kv.Key] = ticks == 0 ? 0 : kv.Value - u;
                usual[kv.Key] = ticks < 3 ? kv.Value : u == 0 ? kv.Value * 0.3 : u + (Math.Min(kv.Value, u * 3 + 1) - u) * 0.1;   // 突发时不让平均值一下子跳上去
                progMB.TryGetValue(kv.Key, out v); progMB[kv.Key] = v + kv.Value;
            }
            foreach (string n in usual.Keys.Where(n => !min.ContainsKey(n)).ToList()) { usual[n] *= 0.9; if (usual[n] < 0.01) usual.Remove(n); }
            ticks++;
            long page = Sys.PageFileWritten(); double pageMB = Math.Max(0, page - lastPage) / 1048576.0; lastPage = page;

            foreach (Disk d in disks)
            {
                long r, w; long[] o;
                Dictionary<string, Touch> files = new Dictionary<string, Touch>(StringComparer.OrdinalIgnoreCase);
                foreach (char c in d.Letters) { Tracker tk; if (!track.TryGetValue(c, out tk)) continue; ConcurrentDictionary<string, Touch> got = tk.Take(); if (got != null) foreach (KeyValuePair<string, Touch> kv in got) files[kv.Key] = kv.Value; }
                if (!Sys.Totals(d.Num, out r, out w)) continue;
                if (!lastDisk.TryGetValue(d.Num, out o)) { lastDisk[d.Num] = new[] { r, w }; continue; }
                MinuteRow m = new MinuteRow { T = now, Disk = d.Name, W = Math.Max(0, w - o[1]) / 1048576.0, R = Math.Max(0, r - o[0]) / 1048576.0 };
                lastDisk[d.Num] = new[] { r, w }; day.Add(m);
                bufMin.Append(Store.T(now)).Append(',').Append(d.Name).Append(',').Append(Store.N(m.W)).Append(',').Append(Store.N(m.R)).Append("\r\n");
                if (m.W >= BurstMB)
                {
                    string progs, dirs, why = Cause.Explain(files, extra, d.System ? pageMB : 0, m.W, true, out progs, out dirs);
                    bufBurst.Append(Store.T(now)).Append(',').Append(d.Name).Append(',').Append(Store.N(m.W)).Append(',').Append(Store.Q(why)).Append(',').Append(Store.Q(progs)).Append(',').Append(Store.Q(dirs)).Append("\r\n");
                }
            }
            day.RemoveAll(x => x.T < now.AddHours(-24));
            Safe(ReadTruth);
            if ((now - lastHealth).TotalMinutes >= 60) { Safe(CheckHealth); FindDisks(); }
            if ((now - lastFlush).TotalMinutes >= FlushMin || now.Hour != lastFlush.Hour) Flush();
            if (now.Date.AddHours(now.Hour - 1) > lastHour) RollHours();
            CheckVolume(now);
        }

        void Flush()
        {
            lastFlush = DateTime.Now;
            st.Append(st.Minute(bufDay), Store.HMinute, bufMin.ToString()); bufMin.Length = 0;
            st.Append(st.Burst(bufDay), Store.HBurst, bufBurst.ToString()); bufBurst.Length = 0;
            // 不到 1 MB 的先留着，攒够了再记
            StringBuilder sb = new StringBuilder(); string t = Store.T(DateTime.Now < bufDay.AddDays(1) ? DateTime.Now : bufDay.AddDays(1).AddMinutes(-1));
            foreach (KeyValuePair<string, double> kv in progMB.Where(x => x.Value >= 1).OrderByDescending(x => x.Value).ToList())
            { sb.Append(t).Append(',').Append(kv.Key.Replace(',', ' ')).Append(',').Append(Store.N(kv.Value)).Append(",\r\n"); progMB.Remove(kv.Key); }
            st.Append(st.Program(bufDay), Store.HProgram, sb.ToString());
        }

        void AddSeen(string prog, string disk, double mb) { Dictionary<string, double> d; if (!seenOn.TryGetValue(prog, out d)) seenOn[prog] = d = new Dictionary<string, double>(); double v; d.TryGetValue(disk, out v); d[disk] = v + mb; }
        // 后台看门猫每 10 分钟存的真实写盘量：和上一份比，得出每个程序这段时间真正写了多少
        void ReadTruth()
        {
            string f = st.P("truth.csv"); if (!File.Exists(f)) return;
            DateTime m = File.GetLastWriteTimeUtc(f); if (m == truthStamp) return;
            Dictionary<string, long> now = new Dictionary<string, long>(); Dictionary<string, string> names = new Dictionary<string, string>(); long total = 0; DateTime at = DateTime.Now;
            Dictionary<int, long> dk = new Dictionary<int, long>(); List<string[]> got = new List<string[]>();
            foreach (string l in File.ReadAllLines(f, Encoding.UTF8))
            {
                string[] c = l.Split(',');
                if (c[0] == "#") DateTime.TryParse(c[1], out at);
                else if (c[0] == "disk") { total += long.Parse(c[2]); dk[int.Parse(c[1])] = long.Parse(c[2]); }
                else if (c[0] == "sample" && c.Length >= 4) got.Add(c);
                else if (c[0] == "proc" && c.Length >= 5) { string k = c[1] + "|" + c[2]; now[k] = long.Parse(c[3]); names[k] = c[4]; }
            }
            truthStamp = m;
            // 取样得到的"谁往哪块盘写"：慢慢淡忘旧的（约 8 小时减半），程序换了盘能跟上
            if (got.Count > 0)
            {
                foreach (string p in seenOn.Keys.ToList()) { foreach (string d in seenOn[p].Keys.ToList()) seenOn[p][d] *= 0.985; if (seenOn[p].Values.Sum() < 0.001) seenOn.Remove(p); }
                foreach (string[] c in got) { Disk d = disks.FirstOrDefault(x => x.Num == int.Parse(c[1])); if (d != null && c[2] != "?") AddSeen(c[2], d.Name, long.Parse(c[3]) / 1048576.0); }
                File.WriteAllText(st.P("分盘比例.csv"), "程序,硬盘,取样看到的MB\r\n" + string.Concat(seenOn.SelectMany(p => p.Value.Select(d => p.Key + "," + d.Key + "," + d.Value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "\r\n"))), new UTF8Encoding(true));
            }
            if (truth != null && total >= truthTotal)
            {
                Dictionary<string, double> by = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, long> kv in now) { long o, x; truth.TryGetValue(kv.Key, out o); x = kv.Value - o; if (x > 0) { double v; by.TryGetValue(names[kv.Key], out v); by[names[kv.Key]] = v + x / 1048576.0; } }
                Dictionary<string, double> dd = new Dictionary<string, double>(); foreach (Disk d in disks) { long a, b; if (dk.TryGetValue(d.Num, out a) && truthDisk.TryGetValue(d.Num, out b) && a >= b) dd[d.Name] = (a - b) / 1048576.0; }
                Dictionary<string, Dictionary<string, double>> part = seenOn.Count > 0 && dd.Count > 0 ? Split.Do(by, dd, seenOn) : null;   // 从来没取到样：不分
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, double> kv in by.Where(x => x.Value >= 0.1).OrderByDescending(x => x.Value)) sb.Append(Store.T(at)).Append(',').Append(kv.Key).Append(",,").Append(Store.N(kv.Value)).Append(',').Append(part == null ? "" : Split.Text(part[kv.Key])).Append("\r\n");
                sb.Append(Store.T(at)).Append(",*,,").Append(Store.N((total - truthTotal) / 1048576.0)).Append(',').Append(part == null ? "" : Split.Text(dd)).Append("\r\n");   // * = 这段时间所有硬盘一共写了多少
                st.Append(st.Program(at), Store.HProgram, sb.ToString());
            }
            truth = now; truthTotal = total; truthDisk = dk;
        }

        // ---------- 每小时、每天的汇总 + 给人看的日志 ----------
        internal void RollHours()
        {
            DateTime cur = DateTime.Today.AddHours(DateTime.Now.Hour), d0 = lastHour == DateTime.MinValue ? DateTime.Today.AddDays(-30) : lastHour.Date;
            SortedDictionary<DateTime, Dictionary<string, double[]>> h = new SortedDictionary<DateTime, Dictionary<string, double[]>>();
            for (DateTime d = d0; d <= DateTime.Today; d = d.AddDays(1))
                foreach (string[] c in Store.Read(st.Minute(d)))
                {
                    DateTime t; if (c.Length < 4 || !Store.Time(c[0], out t)) continue;
                    DateTime k = t.Date.AddHours(t.Hour); if (k <= lastHour || k >= cur) continue;
                    Dictionary<string, double[]> by; if (!h.TryGetValue(k, out by)) h[k] = by = new Dictionary<string, double[]>();
                    double[] v; if (!by.TryGetValue(c[1], out v)) by[c[1]] = v = new double[3];
                    v[0] += Store.D(c[2]); v[1] += Store.D(c[3]); v[2]++;
                }
            foreach (KeyValuePair<DateTime, Dictionary<string, double[]>> kv in h)
            {
                if (lastHour != DateTime.MinValue && kv.Key.Date > lastHour.Date) DaySummary(lastHour.Date);
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, double[]> x in kv.Value) sb.Append(Store.T(kv.Key)).Append(',').Append(x.Key).Append(',').Append(Store.N(x.Value[0])).Append(',').Append(Store.N(x.Value[1])).Append(',').Append((int)x.Value[2]).Append("\r\n");
                st.Append(st.Hours, Store.HHours, sb.ToString());
                StringBuilder line = new StringBuilder(kv.Key.ToString("MM-dd HH:mm") + " – " + kv.Key.AddHours(1).ToString("HH:mm") + "   " + string.Join("   ", kv.Value.Select(x => x.Key + " 盘写入 " + Store.Size(x.Value[0])))).Append("\r\n");
                foreach (string[] b in Store.Read(st.Burst(kv.Key)))
                {
                    DateTime t; if (b.Length < 6 || !Store.Time(b[0], out t) || t.Date.AddHours(t.Hour) != kv.Key) continue;
                    line.Append("      · ").Append(t.ToString("HH:mm")).Append("  ").Append(b[1]).Append(" 盘 1 分钟写入 ").Append(Store.Size(Store.D(b[2]))).Append("：").Append(b[3]);
                    if (b[4].Length > 0) line.Append("（").Append(b[4]).Append("）");
                    line.Append("\r\n");
                }
                st.Append(st.Log(kv.Key), LogHead(kv.Key), line.ToString());
                lastHour = kv.Key;
            }
        }
        static string LogHead(DateTime d)
        {
            return "WatchCat 磁盘专家 · " + d.ToString("yyyy 年 M 月") + "\r\n每小时一行：每块硬盘实际写入了多少（反复改写同一个文件也算）。\r\n下面带点的是突发：1 分钟超过 " + BurstMB + " MB，冒号后面是推断的原因，括号里是当时写得明显变多的程序（程序自己报的数字，可能比真正写进硬盘的多）。\r\n只存在这台电脑上，不记录文件内容，不会上传。\r\n";
        }
        void DaySummary(DateTime d)
        {
            Dictionary<string, double> sum = new Dictionary<string, double>(); int hours = 0; DateTime last = DateTime.MinValue;
            foreach (string[] c in Store.Read(st.Hours)) { DateTime t; if (c.Length < 5 || !Store.Time(c[0], out t) || t.Date != d) continue; double v; sum.TryGetValue(c[1], out v); sum[c[1]] = v + Store.D(c[2]); if (t != last) { hours++; last = t; } }
            Dictionary<string, double> why = new Dictionary<string, double>();
            foreach (string[] b in Store.Read(st.Burst(d))) if (b.Length >= 4) { string k = b[1] + " 盘 " + b[3]; double v; why.TryGetValue(k, out v); why[k] = v + Store.D(b[2]); }
            string s = "\r\n==== " + d.ToString("yyyy-MM-dd") + " 全天小结（记录了 " + hours + " 个小时）====\r\n  写入：" + string.Join("，", sum.Select(x => x.Key + " 盘 " + Store.Size(x.Value))) + "\r\n";
            if (why.Count > 0) s += "  突发最多的原因：" + string.Join("；", why.OrderByDescending(x => x.Value).Take(3).Select(x => x.Key + " " + Store.Size(x.Value))) + "\r\n";
            foreach (KeyValuePair<string, Health> h in health) s += string.Format("  {0} 盘健康：寿命已用 {1}%，备用块 {2}%，介质错误 {3}，累计写入 {4:0.0} TB\r\n", h.Key, h.Value.Used, h.Value.Spare, h.Value.MediaErrors, h.Value.WrittenTB);
            st.Append(st.Log(d), LogHead(d), s + "\r\n");
        }
        void Log(DateTime t, string s) { st.Append(st.Log(t), LogHead(t), t.ToString("MM-dd HH:mm") + "   " + s + "\r\n"); }

        // ---------- 健康和提醒 ----------
        void CheckHealth()
        {
            lastHealth = DateTime.Now; StringBuilder sb = new StringBuilder();
            foreach (Disk d in disks)
            {
                Health h = Sys.ReadHealth(d.Num), o; if (h == null) continue;
                sb.Append(Store.T(lastHealth)).Append(',').Append(d.Name).Append(',').Append(Store.Q(d.Model)).Append(',').Append(h.Used).Append(',').Append(h.Spare).Append(',').Append(h.MediaErrors).Append(',').Append(h.TempC).Append(',').Append(h.WrittenTB.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)).Append(',').Append(h.Critical).Append("\r\n");
                // 只在变差时提醒：已经 105% 的盘不会天天弹
                if (health.TryGetValue(d.Name, out o))
                {
                    if (h.MediaErrors > o.MediaErrors) Alert(d.Name, "严重", "硬盘出现新的介质错误", "从 " + o.MediaErrors + " 增加到 " + h.MediaErrors + "，请尽快备份这块盘上的重要文件。", 0);
                    if (h.Spare < o.Spare) Alert(d.Name, h.Spare <= h.SpareMin + 10 ? "严重" : "留意", "硬盘备用块减少", "从 " + o.Spare + "% 降到 " + h.Spare + "%，请确认重要文件有备份。", 0);
                    if (h.Used > o.Used && (h.Used >= 80 || h.Used % 10 == 0)) Alert(d.Name, "留意", "硬盘寿命又用掉了一些", "寿命已用从 " + o.Used + "% 升到 " + h.Used + "%。", 0);
                    if ((h.Critical & ~o.Critical) != 0) Alert(d.Name, "严重", "硬盘报告了新的严重警告", "警告代码 0x" + h.Critical.ToString("X2") + "，请先备份重要文件。", 0);
                }
                health[d.Name] = h;
            }
            st.Append(st.HealthFile, Store.HHealth, sb.ToString());
        }
        // 写入量提醒只看系统盘：其他盘装游戏、拷文件一次上百 GB 很正常
        void CheckVolume(DateTime now)
        {
            Disk d = disks.FirstOrDefault(x => x.System); if (d == null) return;
            Func<double, double, double> sum = (a, b) => day.Where(x => x.Disk == d.Name && x.T > now.AddHours(-a) && x.T <= now.AddHours(-b)).Sum(x => x.W);
            double h1 = sum(1, 0), h24 = sum(24, 0);
            if (h1 >= Hour1MB) Alert(d.Name, "留意", "写入突然变多", "过去 1 小时写了 " + Store.Size(h1) + "。打开磁盘专家可以看是什么在写。", 6);
            else if (h1 >= Hour3MB && sum(2, 1) >= Hour3MB && sum(3, 2) >= Hour3MB) Alert(d.Name, "留意", "一直在大量写入", "连续 3 小时，每小时都超过 5 GB。打开磁盘专家可以看是什么在写。", 12);
            if (h24 >= Day1MB) Alert(d.Name, "留意", "一天写入太多", "过去 24 小时写了 " + Store.Size(h24) + "，长期这样会明显缩短寿命。", 24);
        }
        void Alert(string disk, string level, string title, string text, double quietHours)
        {
            DateTime t; string k = disk + title;
            if (quietHours > 0 && alerted.TryGetValue(k, out t) && (DateTime.Now - t).TotalHours < quietHours) return;
            alerted[k] = DateTime.Now;
            st.Append(st.Alerts, Store.HAlerts, Store.T(DateTime.Now) + "," + disk + "," + level + "," + Store.Q(title) + "," + Store.Q(text) + "\r\n");   // 看门猫每分钟看一次这个文件，有新的就在托盘提醒
            Log(DateTime.Now, "【提醒】" + disk + " 盘：" + title + "。" + text);
        }
    }

    // 推断一次突发的原因：先看改动集中在哪些文件夹，再看哪个程序比平时多写了很多
    static class Cause
    {
        static readonly Regex Pkg = new Regex(@"\\WindowsApps\\(?:Deleted\\|MutableBackup\\)?([^\\_]+)", RegexOptions.IgnoreCase), SteamApp = new Regex(@"\\steamapps\\(?:common|downloading)\\([^\\]+)", RegexOptions.IgnoreCase);
        static string Known(string p)
        {
            Match m = Pkg.Match(p); if (m.Success) return "安装或更新 " + m.Groups[1].Value;
            m = SteamApp.Match(p); if (m.Success) return "Steam 下载或更新游戏" + (Regex.IsMatch(m.Groups[1].Value, @"^\d+$") ? "" : "（" + m.Groups[1].Value + "）");
            if (Has(p, @"\Windows Defender\") || Has(p, "mpasbase.vdm") || Has(p, "mpavbase.vdm")) return "Defender 更新病毒库";
            if (Has(p, @"\SoftwareDistribution\Download") || Has(p, @"\Windows\WinSxS\")) return "Windows 更新";
            if (Has(p, @"\$Recycle.Bin\")) return "清理或移动文件";
            if (Has(p, @"\AppData\Local\Temp\") || Has(p, @"\Windows\Temp\")) return "临时文件（解压、安装或导出）";
            return null;
        }
        static bool Has(string p, string s) { return p.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0; }
        static string Folder(string p)
        {
            string[] a = p.Split('\\'); int n = Math.Min(a.Length - 1, p.IndexOf("\\Users\\", StringComparison.OrdinalIgnoreCase) == 2 ? 7 : 4);
            return n < 1 ? p : string.Join("\\", a, 0, n);
        }
        public static string Explain(Dictionary<string, Touch> files, Dictionary<string, double> extra, double pageMB, double diskMB, bool stat, out string progs, out string dirs)
        {
            // 新建的文件按大小算分，其余按改动次数算分
            Dictionary<string, double> why = new Dictionary<string, double>(), dir = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase); int budget = stat ? 500 : 0;
            foreach (KeyValuePair<string, Touch> f in files.OrderByDescending(x => x.Value.Created ? 1 : 0).ThenByDescending(x => x.Value.Events))
            {
                double s = Math.Min(f.Value.Events, 50) * 0.05;
                if (f.Value.Created && budget-- > 0) try { FileInfo i = new FileInfo(f.Key); if (i.Exists) s += i.Length / 1048576.0; } catch { }
                string k = Known(f.Key), d = Folder(f.Key); double v;
                if (k != null) { why.TryGetValue(k, out v); why[k] = v + s; }
                dir.TryGetValue(d, out v); dir[d] = v + s;
            }
            List<KeyValuePair<string, double>> up = extra.Where(x => x.Value >= Math.Max(20, diskMB * 0.1)).OrderByDescending(x => x.Value).Take(3).ToList();
            progs = string.Join("、", up.Select(x => Store.Label(x.Key) + " " + Store.Size(x.Value)));
            dirs = string.Join(" | ", dir.OrderByDescending(x => x.Value).Take(3).Select(x => x.Key));
            // 写进虚拟内存不等于内存不够：内存很空时，Windows 也会提前把很久没用的数据存一份
            if (pageMB >= diskMB * 0.5) return Sys.FreeMemPct() < 10 ? "空闲内存很少，写进了虚拟内存" : "Windows 把不常用的内存数据存到硬盘（正常）";
            KeyValuePair<string, double> top = why.OrderByDescending(x => x.Value).FirstOrDefault();
            if (top.Key != null && top.Key.StartsWith("临时文件") && up.Count > 0) return Store.Label(up[0].Key) + " 写入变多（在写临时文件）";
            if (top.Key != null && top.Value >= 5 && top.Value >= dir.Values.Sum() * 0.25) return top.Key;
            if (up.Count > 0) return Store.Label(up[0].Key) + " 写入变多";
            KeyValuePair<string, double> td = dir.OrderByDescending(x => x.Value).FirstOrDefault();
            if (td.Key != null && td.Value >= diskMB * 0.3) return "集中写进 " + td.Key;   // 看不出是哪个程序，但新文件都在同一个文件夹
            return "来源不明显（多个程序同时写）";
        }
    }
}
