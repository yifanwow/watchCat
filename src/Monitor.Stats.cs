// 累计统计（永久保存，不受日志只留 30 天影响）：data\stats.json，只有几个数字。
//   auto 自动处理次数 · fixes 修复次数（自动 + 手动重启）· freedMB 收回的内存 · fails 核对失败 · records 现场记录 / 内存分析份数
//   since 从哪天开始统计 · upTo 已经统计到哪条记录（按日志里的时间）
// 每 10 分钟从修复日志里把还没统计过的记录加进去。只算 30 分钟以前的记录：那时"开始处理"和"处理完成"两行都已写好，
// 收回多少、核对结果都齐了，不会重复也不会漏。第一次运行时把现有日志全部补进去。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WatchDog
{
    partial class Monitor
    {
        class FixStats { public DateTime Since = DateTime.MinValue, UpTo = DateTime.MinValue; public int Auto, Fixes, Fails, Records; public double FreedMB; }
        FixStats stats;
        DateTime statsChecked = DateTime.MinValue;
        string StatsPath { get { return Path.Combine(DataDir, "stats.json"); } }

        FixStats LoadStats()
        {
            FixStats s = new FixStats();
            try
            {
                if (!File.Exists(StatsPath)) return s;
                Dictionary<string, object> d = Json.Parse(Json.ReadFile(StatsPath)) as Dictionary<string, object>;
                if (d == null) return s;
                DateTime t;
                if (DateTime.TryParse(Json.Str(d, "since") ?? "", out t)) s.Since = t;
                if (DateTime.TryParse(Json.Str(d, "upTo") ?? "", out t)) s.UpTo = t;
                s.Auto = (int)Json.Num(d, "auto"); s.Fixes = (int)Json.Num(d, "fixes"); s.Fails = (int)Json.Num(d, "fails"); s.Records = (int)Json.Num(d, "records");
                s.FreedMB = Json.Num(d, "freedMB");
            }
            catch { }
            return s;
        }

        // 把日志里新的记录加进累计数；force = 不管隔了多久都查一次（打开修复记录窗口时）
        FixStats UpdateStats(bool force)
        {
            if (stats == null) stats = LoadStats();
            if (!force && (DateTime.Now - statsChecked).TotalMinutes < 10) return stats;
            statsChecked = DateTime.Now;
            DateTime cut = DateTime.Now.AddMinutes(-30);
            List<FixEntry> fresh;
            try { fresh = ReadFixEntries().Where(x => x.T > stats.UpTo && x.T <= cut).ToList(); }
            catch { return stats; }
            if (fresh.Count == 0) return stats;
            foreach (FixEntry x in fresh)
            {
                if (x.Kind == "fix")
                {
                    stats.Fixes++;
                    if (!x.Manual) stats.Auto++;
                    if (x.Level == 2) stats.Fails++;
                    if (x.Before >= 0 && x.After >= 0) stats.FreedMB += Math.Max(0, x.Before - x.After);
                }
                else if (x.Kind == "capture" || x.Kind == "analyze") stats.Records++;
            }
            if (stats.Since == DateTime.MinValue) stats.Since = fresh.Min(x => x.T);
            stats.UpTo = fresh.Max(x => x.T);
            if (!selfTest)   // 自测不改真实数据
            {
                Dictionary<string, object> d = new Dictionary<string, object>();
                d["since"] = stats.Since.ToString("s"); d["upTo"] = stats.UpTo.ToString("s");
                d["auto"] = stats.Auto; d["fixes"] = stats.Fixes; d["freedMB"] = Math.Round(stats.FreedMB); d["fails"] = stats.Fails; d["records"] = stats.Records;
                try { if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir); Json.WriteFile(StatsPath, d); } catch { }
            }
            return stats;
        }
    }
}
