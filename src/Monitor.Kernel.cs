// 内核 / 驱动泄漏 + 句柄 / 图形资源（GDI、USER）泄漏的检测
//   内核：驱动申请的内存在"内核内存池"里（分页池 / 非分页池），任务管理器的进程列表看不到。
//         每 5 秒记一次池的大小；每 10 分钟拍一次按"标签"分开的明细，涨了就能看出是哪个标签（哪个驱动）在涨。
//   句柄 / GDI / USER：每个程序都记。GDI、USER 单个进程上限 1 万个，用完了窗口、菜单就画不出来。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace WatchDog
{
    class TagStat { public int Tag; public string Name; public double MB, NpMB, GrowMB; }

    partial class Monitor
    {
        // 判断标准
        const double NpWarnMB = 2048, NpBadMB = 4096, PgWarnMB = 4096, PgBadMB = 8192;   // 内核池绝对值
        const int GuiWarn = 5000, GuiBad = 8000;                                          // 单个进程 GDI 或 USER（上限 10000）
        const int HndWarn = 50000, HndBad = 100000;                                       // 单个进程句柄

        double kPaged, kNonpaged, kHandles;
        int kLevel; string kBadge = "...", kWhy = "";
        Issue kernelIssue;
        Dictionary<string, Issue> resIssues = new Dictionary<string, Issue>();   // 程序名 -> 句柄 / 图形资源问题

        // 内存池快照：只存排好序的数组（每张约 40 KB），窗口打开时一张 + 最近 1 小时内每 10 分钟一张
        class PoolSnap { public DateTime T; public int[] Tags; public long[] Bytes; }
        PoolSnap poolBase; List<PoolSnap> poolSnaps = new List<PoolSnap>();
        DateTime lastPool = DateTime.MinValue;
        List<TagStat> poolBig = new List<TagStat>(), poolGrow = new List<TagStat>();

        // 标签 -> 驱动文件（后台线程在已加载的驱动里搜出来的；空字符串 = 没找到）
        static readonly object tagLock = new object();
        static readonly Dictionary<int, string> tagDriver = new Dictionary<int, string>();
        static readonly HashSet<int> tagScanning = new HashSet<int>();

        // ---------- 采样（每 5 秒） ----------
        void SampleKernel(DateTime nowU)
        {
            double[] k = Native.Kernel();
            if (k != null)
            {
                kPaged = k[0]; kNonpaged = k[1]; kHandles = k[2];
                Record("sys:kp", kPaged, nowU); Record("sys:kn", kNonpaged, nowU); Record("sys:hnd", kHandles, nowU);
            }
            if ((nowU - lastPool).TotalMinutes >= 10) { lastPool = nowU; TakePoolSnap(nowU); }
            RefreshPoolDetail(nowU);
        }

        void TakePoolSnap(DateTime nowU)
        {
            Dictionary<int, long[]> d = Native.PoolTags();
            if (d == null) return;
            PoolSnap s = new PoolSnap(); s.T = nowU;
            s.Tags = d.Keys.ToArray(); Array.Sort(s.Tags);
            s.Bytes = new long[s.Tags.Length];
            for (int i = 0; i < s.Tags.Length; i++) s.Bytes[i] = d[s.Tags[i]][0];
            if (poolBase == null) poolBase = s;
            poolSnaps.Add(s);
            while (poolSnaps.Count > 7) poolSnaps.RemoveAt(0);
            UpdatePoolDetail(d, nowU);
            // 占用最多的 3 个标签
            poolBig = d.OrderByDescending(kv => kv.Value[0]).Take(3)
                .Select(kv => new TagStat { Tag = kv.Key, Name = Native.TagText(kv.Key), MB = kv.Value[0] / 1048576.0, NpMB = kv.Value[1] / 1048576.0 }).ToList();
            // 涨得最多的 3 个：和窗口打开时比（慢泄漏要很久才看得出来），至少涨了 20 MB
            List<TagStat> grow = new List<TagStat>();
            if (poolBase != s)
                foreach (KeyValuePair<int, long[]> kv in d)
                {
                    double g = (kv.Value[0] - SnapBytes(poolBase, kv.Key)) / 1048576.0;
                    if (g >= 20) grow.Add(new TagStat { Tag = kv.Key, Name = Native.TagText(kv.Key), MB = kv.Value[0] / 1048576.0, NpMB = kv.Value[1] / 1048576.0, GrowMB = g });
                }
            poolGrow = grow.OrderByDescending(t => t.GrowMB).Take(3).ToList();
        }
        static long SnapBytes(PoolSnap s, int tag) { int i = Array.BinarySearch(s.Tags, tag); return i >= 0 ? s.Bytes[i] : 0; }

        // ---------- 内核判断 ----------
        void EvalKernel()
        {
            int lvl = 0; string badge = "正常", why = "", title = null;
            // 1. 长期（看门猫记录，本次开机以来）。最近 3 / 6 / 12 小时也单独算一遍：
            //    开机好几天后才开始漏的，放在整段里会被前面平稳的几天冲淡
            DateTime boot = DateTime.Now - TimeSpan.FromMilliseconds(Native.GetTickCount64());
            List<SysRow> rowsK = sysLong.Where(x => x.HasKernel && x.T >= boot.AddMinutes(10) && x.T < DateTime.Now.AddHours(-24)).Concat(sys.Where(x => x.HasKernel && x.T >= boot.AddMinutes(10))).ToList();
            Func<string, Trend, string> desc = (pool, t) => string.Format("{0} {1} +{2:N0} MB（约 {3:N0} MB/小时）", pool, SpanText(t.Span), t.Growth, t.Slope);
            DateTime last = rowsK.Count > 0 ? rowsK[rowsK.Count - 1].T : DateTime.Now;
            foreach (double w in new double[] { 1e6, 12, 6, 3 })   // 先看整段，再看最近的
            {
                List<SysRow> sub = rowsK.Where(x => x.T >= last.AddHours(-w)).ToList();
                Trend tn = Analyze(sub.Select(x => new HistPt { T = x.T, MB = x.PoolN }).ToList());
                Trend tp = Analyze(sub.Select(x => new HistPt { T = x.T, MB = x.PoolP }).ToList());
                double r2 = w < 1e5 ? 0.85 : 0.75, r2b = w < 1e5 ? 0.85 : 0.6, minSpan = Math.Min(3, w * 0.8);   // 只看最近几小时时要求更"直"
                int l = 0; string t2 = null, b2 = null, y2 = null;
                if (tn != null && tn.Span >= minSpan && tn.Slope >= 15 && tn.Growth >= 150 && tn.R2 >= r2) { l = 2; b2 = "疑似泄漏"; t2 = "内核内存疑似泄漏（驱动）"; y2 = desc("非分页池", tn); }
                else if (tp != null && tp.Span >= minSpan && tp.Slope >= 40 && tp.Growth >= 400 && tp.R2 >= r2) { l = 2; b2 = "疑似泄漏"; t2 = "内核内存疑似泄漏（驱动）"; y2 = desc("分页池", tp); }
                else if (tn != null && tn.Span >= minSpan && tn.Slope >= 6 && tn.Growth >= 80 && tn.R2 >= r2b) { l = 1; b2 = "缓慢上涨"; t2 = "内核内存在缓慢上涨"; y2 = desc("非分页池", tn); }
                else if (tp != null && tp.Span >= minSpan && tp.Slope >= 15 && tp.Growth >= 200 && tp.R2 >= r2b) { l = 1; b2 = "缓慢上涨"; t2 = "内核内存在缓慢上涨"; y2 = desc("分页池", tp); }
                if (l > lvl) { lvl = l; badge = b2; title = t2; why = y2; }
            }
            // 已经不涨了：最近 1 小时首尾比，分页 / 非分页池都没再涨，最后两个点之间也没在涨。泄漏停了（比如屏幕点亮后），
            // 只是涨上去的部分驱动不归还：不再按"疑似泄漏"报红，改成黄色的"已停涨"，告诉用户只有重启电脑才能收回
            if (lvl >= 1 && rowsK.Count > 0)
            {
                List<SysRow> rec = rowsK.Where(x => x.T >= last.AddHours(-1.05)).ToList();
                SysRow end = rec.Count > 0 ? rec[rec.Count - 1] : null, prev = rec.Count > 1 ? rec[rec.Count - 2] : null;
                if (rec.Count >= 4 && (end.T - rec[0].T).TotalHours >= 0.8 && end.PoolP - rec[0].PoolP < 60 && end.PoolN - rec[0].PoolN < 30
                    && end.PoolP - prev.PoolP < 20 && end.PoolN - prev.PoolN < 10)
                {
                    lvl = 1; badge = "已停涨"; title = "内核内存涨过，现在已停";
                    why += string.Format("；最近 {0}没再涨，涨上去的部分驱动不归还，重启电脑可以收回", SpanText(Math.Max(1, (end.T - rec[0].T).TotalHours)));
                }
            }
            // 2. 实时（窗口的数据，至少 30 分钟）：只说"在涨，观察中"
            if (lvl == 0)
            {
                double[] sn = Stats("sys:kn"), sp = Stats("sys:kp");
                if (sn != null && sn[3] >= 0.5 && sn[2] >= 150 && sn[0] >= 150 && sn[1] >= 0.85) { lvl = 1; badge = "上涨中"; title = "内核内存在上涨（观察中）"; why = string.Format("非分页池 {0:N0} 分钟 +{1:N0} MB", sn[3] * 60, sn[2]); }
                else if (sp != null && sp[3] >= 0.5 && sp[2] >= 300 && sp[0] >= 300 && sp[1] >= 0.85) { lvl = 1; badge = "上涨中"; title = "内核内存在上涨（观察中）"; why = string.Format("分页池 {0:N0} 分钟 +{1:N0} MB", sp[3] * 60, sp[2]); }
            }
            // 3. 绝对值
            int abs = kNonpaged >= NpBadMB || kPaged >= PgBadMB ? 2 : kNonpaged >= NpWarnMB || kPaged >= PgWarnMB ? 1 : 0;
            if (abs > lvl)
            {
                lvl = abs; badge = abs == 2 ? "过高" : "偏高"; title = "内核内存占用" + badge;
                why = string.Format("分页池 {0:N1} GB · 非分页池 {1:N1} GB", kPaged / 1024, kNonpaged / 1024);
            }
            kLevel = lvl; kBadge = badge; kWhy = why;
            kernelIssue = null;
            if (title != null && IsIgnored("kernel") == null)
            {
                TagStat top = poolGrow.FirstOrDefault();
                string with = KernelSuspects();
                string sub = why + (with.Length > 0 ? " · 同时在漏句柄：" + with : top != null ? " · 涨最多：" + top.Name : "");
                // 显卡内核（Gpbm / VdPN）在涨：本机已查明：关屏后有显示器反复断开重连，每次系统都重建显示配置，显卡内核内存不归还
                TagStat gp = poolGrow.Concat(poolBig).FirstOrDefault(t => t.Name == "Gpbm" || t.Name == "VdPN");
                if (gp != null && (poolGrow.Count == 0 || poolGrow[0].Name == "Gpbm" || poolGrow[0].Name == "VdPN") && (poolGrow.Count > 0 || gp.MB >= 1024))
                {
                    title = lvl >= 2 && badge != "过高" ? "显卡内核内存在涨（关屏时显示器掉线）" : badge == "已停涨" ? "显卡内核内存涨过，现在已停" : "显卡内核内存" + (badge == "过高" || badge == "偏高" ? "占用" + badge : "在涨");
                    sub = (leakMB > 0 ? LeakText() + " · " : "") + string.Format("{0} {1:N1} GB · {2}。{3}。解法：在那台显示器的菜单里关掉深度睡眠和自动切换输入源；已经涨上去的只能重启电脑收回",
                        gp.Name, gp.MB / 1024, why, GuardNote());
                }
                kernelIssue = NewIssue(title, sub, lvl, null, "kernel");
                // 找出涨得最多的标签属于哪个驱动（后台线程，只搜一次）
                foreach (TagStat t in poolGrow.Take(2)) if (TagDesc(t.Name) == null) FindDriver(t.Tag);
            }
        }
        // 息屏看守（Watch-ScreenOff.ps1）最近 7 天记到的显示器掉线：从 data\display-power.log 读，1 分钟读一次
        DateTime guardRead = DateTime.MinValue; string guardNote = "";
        string GuardNote()
        {
            if ((DateTime.UtcNow - guardRead).TotalSeconds < 60) return guardNote;
            guardRead = DateTime.UtcNow;
            string drop = null; const string mark = "显示器掉线：";
            try
            {
                string f = Path.Combine(DataDir, "display-power.log"); DateTime since = DateTime.Now.AddDays(-7);
                if (File.Exists(f))
                    foreach (string line in File.ReadAllLines(f, Encoding.UTF8))
                    {
                        DateTime t; int i = line.IndexOf(mark);
                        if (i < 0 || !DateTime.TryParse(line.Substring(0, 19), out t) || t < since) continue;
                        string d = line.Substring(i + mark.Length).Trim();
                        if (d != "没有") drop = t.ToString("MM-dd HH:mm") + " 前那次关屏：" + d;
                    }
            }
            catch { }
            guardNote = drop != null ? "原因：关屏时显示器反复断开重连（" + drop + "）" : "常见原因：关屏时有显示器反复断开重连";
            return guardNote;
        }
        // 同时在漏句柄的程序（句柄占内核内存，内核内存涨往往就是它们引起的）
        string KernelSuspects()
        {
            ProcRow r;   // 按单个进程的句柄数排，漏得最多的在前
            return string.Join("、", resIssues.Values.Where(i => i.Title.Contains("句柄")).OrderByDescending(i => i.Level)
                .ThenByDescending(i => rows.TryGetValue(i.Target, out r) ? r.HMax : 0).Select(i => i.Target).Take(3));
        }
        double[] Stats(string key) { Ring r; return series.TryGetValue(key, out r) ? r.Stats(GapSec) : null; }

        // ---------- 每个程序的句柄 / 图形资源 ----------
        void EvalResources(List<ProcRow> real)
        {
            Dictionary<string, Issue> res = new Dictionary<string, Issue>();
            foreach (ProcRow r in real)
            {
                if (IsIgnored("res:" + r.Name) != null) continue;
                int lvl = 0; string title = null, sub = null; string label = r.Name;   // 标题只用程序名，说明太长会被截断
                string gui = string.Format("GDI {0:N0} · USER {1:N0}", r.Gdi, r.User);
                string fix = r.Name == "svchost" ? "这是几十个系统服务的合计，重启电脑可以收回"
                    : Protected.Contains(r.Name) ? "系统关键进程，通常是驱动引起的，重启电脑可以收回" : "重启它可以释放";
                // GDI / USER：单个进程上限 1 万个
                if (r.GuiMax >= GuiWarn)
                {
                    lvl = r.GuiMax >= GuiBad ? 2 : 1; title = label + " 的图形资源快用完了";
                    sub = gui + "（单个进程上限 1 万，用完会画不出窗口和菜单）· " + fix;
                }
                double[] sg = Stats("gdi:" + r.Name), su = Stats("usr:" + r.Name);
                double[] sgu = sg != null && (su == null || sg[2] >= su[2]) ? sg : su;
                if (sgu != null && sgu[3] >= 1.0 / 3 && sgu[2] >= 500 && sgu[0] >= 500 && sgu[1] >= 0.85)
                {
                    int l = r.GuiMax >= 3000 ? 2 : 1;
                    if (l > lvl) { lvl = l; title = label + " 的图形资源在一直涨"; sub = string.Format("近 {0:N0} 分钟 +{1:N0} 个，现在 {2}（上限 1 万）· {3}", sgu[3] * 60, sgu[2], gui, fix); }
                }
                // 句柄：长期记录（看门猫）
                Trend a; List<HistPt> hl;
                if (analysisH.TryGetValue(r.Name, out a) && histH.TryGetValue(r.Name, out hl) && hl.Count > 0 && r.Handles >= 0.6 * hl[hl.Count - 1].MB && a.Span >= 2)
                {
                    int l = a.Slope >= 500 && a.Growth >= 3000 && a.R2 >= 0.7 ? 2 : a.Slope >= 200 && a.Growth >= 1500 && a.R2 >= 0.6 ? 1 : 0;
                    if (l > lvl) { lvl = l; title = label + (l == 2 ? " 疑似句柄泄漏" : " 的句柄在缓慢上涨"); sub = string.Format("近 {0:N1} 小时 +{1:N0} 个（约 {2:N0} 个/小时），现在 {3:N0} 个 · {4}", a.Span, a.Growth, a.Slope, r.Handles, fix); }
                }
                // 句柄：实时
                double[] sh = Stats("hnd:" + r.Name);
                if (lvl == 0 && sh != null && sh[3] >= 1.0 / 3 && sh[2] >= 3000 && sh[0] >= 3000 && sh[1] >= 0.85)
                { lvl = 1; title = label + " 的句柄在一直涨（观察中）"; sub = string.Format("近 {0:N0} 分钟 +{1:N0} 个，现在 {2:N0} 个", sh[3] * 60, sh[2], r.Handles); }
                // 句柄：绝对值
                int ah = r.HMax >= HndBad ? 2 : r.HMax >= HndWarn ? 1 : 0;
                if (ah > lvl) { lvl = ah; title = label + " 的句柄数异常多"; sub = string.Format("单个进程 {0:N0} 个，正常程序一般在几千以内 · {1}", r.HMax, fix); }
                // 漏的是哪类句柄（后台每 10 分钟查一次），放在说明最前面：比如"注册表键"多半是反复打开注册表不关
                string kinds;
                if (lvl > 0 && title.Contains("句柄") && handleKinds.TryGetValue(r.Name, out kinds)) sub = "主要是" + kinds + " · " + sub;
                if (lvl > 0 && title.Contains("句柄") && incidents.ContainsKey(r.Name)) sub = "已记录现场（右键查看）· " + sub;
                if (lvl > 0) res[r.Name] = NewIssue(title, sub, lvl, r.Name, "res:" + r.Name);
            }
            resIssues = res;
            List<string> leaky = res.Values.Where(i => i.Title.Contains("句柄")).Select(i => i.Target).ToList();
            if (leaky.Count > 0 && (DateTime.UtcNow - lastKinds).TotalMinutes >= 10) StartHandleKinds(leaky);
        }
        // ---------- 漏的是哪类句柄 ----------
        Dictionary<string, string> handleKinds = new Dictionary<string, string>();   // 程序名 -> "注册表键 66,890 个、事件 288 个"
        DateTime lastKinds = DateTime.MinValue;
        int kindsBusy;
        static readonly Dictionary<string, string> KindName = new Dictionary<string, string> {
            { "Key", "注册表键" }, { "Event", "事件" }, { "Thread", "线程" }, { "Process", "进程" }, { "File", "文件" }, { "Section", "共享内存" },
            { "Desktop", "桌面" }, { "Token", "令牌" }, { "Semaphore", "信号量" }, { "Mutant", "互斥锁" }, { "EtwRegistration", "事件跟踪注册" },
            { "WaitCompletionPacket", "等待包" }, { "ALPC Port", "通信端口" }, { "Timer", "计时器" }, { "IRTimer", "计时器" }, { "WindowStation", "窗口站" },
            { "IoCompletion", "完成端口" }, { "Directory", "对象目录" }, { "SymbolicLink", "符号链接" }, { "TpWorkerFactory", "线程池" } };
        void StartHandleKinds(List<string> names)
        {
            if (System.Threading.Interlocked.CompareExchange(ref kindsBusy, 1, 0) != 0) return;
            lastKinds = DateTime.UtcNow;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Dictionary<int, string> pidName = new Dictionary<int, string>();
                    foreach (string n in names)
                        foreach (Process p in ByName(n)) { pidName[p.Id] = n; p.Dispose(); }
                    Dictionary<int, Dictionary<string, int>> byPid = Native.HandleKinds(new HashSet<int>(pidName.Keys));
                    if (byPid == null) return;
                    Dictionary<string, string> o = new Dictionary<string, string>();
                    foreach (string n in names)
                    {
                        Dictionary<string, int> sum = new Dictionary<string, int>();
                        foreach (KeyValuePair<int, Dictionary<string, int>> kv in byPid)
                            if (pidName[kv.Key] == n) foreach (KeyValuePair<string, int> t in kv.Value) { int c; sum.TryGetValue(t.Key, out c); sum[t.Key] = c + t.Value; }
                        int total = sum.Values.Sum();
                        if (total == 0) continue;
                        // 占一成以上的类型才列出来，最多 2 种
                        o[n] = string.Join("、", sum.Where(t => t.Value >= total / 10).OrderByDescending(t => t.Value).Take(2)
                            .Select(t => string.Format("{0} {1:N0} 个", KindName.ContainsKey(t.Key) ? KindName[t.Key] : t.Key, t.Value)));
                    }
                    handleKinds = o;   // 整体替换，界面线程读到的总是完整的一份
                }
                catch { }
                finally { System.Threading.Interlocked.Exchange(ref kindsBusy, 0); }
            });
        }

        int ResLevel(string name) { Issue i; return resIssues.TryGetValue(name, out i) ? i.Level : 0; }
        // 稳定性一栏的句柄 / 图形资源标签：这类问题比内存的判断更严重（或同样严重、但内存那边不是泄漏 / 已知问题）时显示，否则返回 null
        string ResTag(string name, Rating rt)
        {
            Issue i; if (!resIssues.TryGetValue(name, out i) || i.Level < 1) return null;
            int ml = rt != null ? rt.Level : -1;
            bool memLeak = rt != null && (rt.Text == "疑似泄漏" || rt.Text == "持续泄漏" || rt.Text == "已知问题");
            if (i.Level < ml || (i.Level == ml && memLeak)) return null;
            if (i.Title.Contains("图形资源")) return i.Level >= 2 ? "图形资源告急" : "图形资源上涨";
            return i.Title.Contains("疑似句柄泄漏") ? "句柄泄漏" : i.Title.Contains("异常多") ? "句柄过多" : "句柄上涨";
        }

        // 每个程序的句柄 / GDI / USER 实时数据：句柄最多的 15 个、图形资源最多的 15 个、有问题的、选中的
        void RecordResources(List<ProcRow> real, DateTime nowU)
        {
            HashSet<string> h = new HashSet<string>(real.OrderByDescending(r => r.Handles).Take(15).Select(r => r.Name));
            HashSet<string> gu = new HashSet<string>(real.Where(r => r.Gdi + r.User > 0).OrderByDescending(r => r.Gdi + r.User).Take(15).Select(r => r.Name));
            foreach (string n in resIssues.Keys) { h.Add(n); gu.Add(n); }
            if (selected != null) { h.Add(selected); gu.Add(selected); }
            foreach (ProcRow r in real)
            {
                if (h.Contains(r.Name)) Record("hnd:" + r.Name, r.Handles, nowU);
                if (gu.Contains(r.Name)) { Record("gdi:" + r.Name, r.Gdi, nowU); Record("usr:" + r.Name, r.User, nowU); }
            }
        }

        // ---------- 标签说明 ----------
        // 常见的 Windows 自带标签（按前缀）。不认识的标签去已加载的驱动文件里搜
        static readonly string[][] KnownTags = {
            new[] { "Gpbm", "Windows 图形的位图，显示器掉线会漏" }, new[] { "VdPN", "显示器配置，显示器掉线会漏" },
            new[] { "MmSt", "文件映射，正常" }, new[] { "Mm", "内存管理" },
            new[] { "Ntf", "NTFS 文件系统" }, new[] { "NtF", "NTFS 文件系统" }, new[] { "FM", "文件过滤，杀毒 / 同步盘" },
            new[] { "Ntx", "NTFS 文件系统" }, new[] { "FI", "文件预读信息" }, new[] { "MPsc", "Windows 安全中心（杀毒）" }, new[] { "Gfda", "Windows 图形（字体等）" },
            new[] { "File", "文件对象" }, new[] { "Cont", "连续内存，显卡等驱动" }, new[] { "Etw", "事件跟踪" },
            new[] { "NV", "NVIDIA 显卡驱动" }, new[] { "Amd", "AMD 驱动" }, new[] { "AMD", "AMD 驱动" }, new[] { "Dx", "DirectX 图形内核" },
            new[] { "Vi", "显卡 / 显示相关" }, new[] { "CM", "注册表" }, new[] { "Afd", "网络连接" }, new[] { "Tcp", "TCP/IP 网络" },
            new[] { "Nd", "网卡驱动" }, new[] { "ND", "网卡驱动" }, new[] { "Wfp", "Windows 防火墙过滤" },
            new[] { "Proc", "进程对象" }, new[] { "Thre", "线程对象" }, new[] { "Toke", "安全令牌" }, new[] { "Even", "事件对象" },
            new[] { "Alpc", "进程通信" }, new[] { "Ob", "对象管理" }, new[] { "Se", "安全子系统" }, new[] { "Io", "I/O 管理" },
            new[] { "Irp", "I/O 请求" }, new[] { "Usb", "USB" }, new[] { "Hid", "输入设备" }, new[] { "Wdf", "驱动框架 WDF" },
            new[] { "sm", "内存压缩" }, new[] { "Ps", "进程管理" }, new[] { "Key", "注册表" }, new[] { "Vad", "内存管理" } };
        static string TagDesc(string tag)
        {
            foreach (string[] k in KnownTags) if (tag.StartsWith(k[0], StringComparison.Ordinal)) return k[1];
            return null;
        }
        string TagLabel(TagStat t)
        {
            string d = TagDesc(t.Name);
            if (d == null) lock (tagLock) { string drv; if (tagDriver.TryGetValue(t.Tag, out drv) && drv.Length > 0) d = drv; }
            return d != null ? t.Name + "（" + d + "）" : t.Name;
        }

        // 在已加载的驱动文件里找这个标签（和微软文档里 findstr 的办法一样）。后台线程，每个标签只搜一次
        static void FindDriver(int tag)
        {
            lock (tagLock) { if (tagDriver.ContainsKey(tag) || tagScanning.Contains(tag)) return; tagScanning.Add(tag); }
            ThreadPool.QueueUserWorkItem(delegate
            {
                string found = "";
                try { found = ScanDrivers(tag); } catch { }
                lock (tagLock) { tagDriver[tag] = found; tagScanning.Remove(tag); }
            });
        }
        // 驱动文件列表：注册表里的驱动服务（内核驱动 / 文件系统驱动，没被禁用的）。
        // 不用 EnumDeviceDrivers：没有管理员权限时 Windows 不给驱动地址，拿不到路径
        static List<string> DriverFiles()
        {
            List<string> list = new List<string>();
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            using (Microsoft.Win32.RegistryKey svc = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
            {
                if (svc == null) return list;
                foreach (string name in svc.GetSubKeyNames())
                    try
                    {
                        using (Microsoft.Win32.RegistryKey k = svc.OpenSubKey(name))
                        {
                            if (k == null) continue;
                            object type = k.GetValue("Type"), start = k.GetValue("Start"), img = k.GetValue("ImagePath");
                            if (!(type is int) || ((int)type != 1 && (int)type != 2) || !(start is int) || (int)start == 4) continue;
                            string p = img as string ?? @"System32\drivers\" + name + ".sys";
                            p = Environment.ExpandEnvironmentVariables(p.Trim('"'));
                            if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) p = Path.Combine(win, p.Substring(12));
                            else if (p.StartsWith(@"\??\")) p = p.Substring(4);
                            else if (p.StartsWith(@"\")) p = Path.Combine(Path.GetPathRoot(win), p.TrimStart('\\'));   // \Windows\... 没写盘符
                            else if (!Path.IsPathRooted(p)) p = Path.Combine(win, p);
                            if (File.Exists(p) && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p);
                        }
                    }
                    catch { }
            }
            return list;
        }
        static string ScanDrivers(int tag)
        {
            byte[] pat = BitConverter.GetBytes(tag);
            List<string> mine = new List<string>(), ms = new List<string>();
            byte[] buf = new byte[1 << 20];
            foreach (string f in DriverFiles())
            {
                bool hit = false;
                try
                {
                    using (FileStream fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        int keep = 0, n;
                        while (!hit && (n = fs.Read(buf, keep, buf.Length - keep)) > 0)
                        {
                            int len = keep + n;
                            for (int i = 0; i + 3 < len; i++)
                                if (buf[i] == pat[0] && buf[i + 1] == pat[1] && buf[i + 2] == pat[2] && buf[i + 3] == pat[3]) { hit = true; break; }
                            keep = Math.Min(3, len); Buffer.BlockCopy(buf, len - keep, buf, 0, keep);
                        }
                    }
                }
                catch { }
                if (!hit) continue;
                string company = "";
                try { company = FileVersionInfo.GetVersionInfo(f).CompanyName ?? ""; } catch { }
                string label = Path.GetFileName(f) + (company.Length > 0 ? " · " + company.Trim() : "");
                if (company.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0) ms.Add(label); else mine.Add(label);
            }
            // 第三方驱动更可能是元凶；太多文件都含这个标签就说明它太常见，不下结论
            List<string> pick = mine.Count > 0 ? mine : ms;
            if (pick.Count == 0 || pick.Count > 4) return "";
            return "可能是 " + string.Join(" / ", pick.Take(2));
        }
    }
}
