// 左边两个列表（上面"重点监控"、下面普通程序列表）的自动折叠：
// 滚上面的列表 → 下面的收起来、上面的展开；滚下面的列表 → 上面的收起来；
// 一段时间（FoldIdleSec）没点也没滚就恢复成平时的样子（两个都至少 3 行）。标题条上的按钮可以锁定成"都展开"
using System;
using System.Drawing;
using System.Windows.Forms;

namespace WatchDog
{
    partial class Monitor
    {
        int watchFold;            // 0 平时 / 1 重点监控展开、下面的列表收起 / 2 重点监控收起
        bool watchLock;           // 锁定：两个列表都保持展开，不自动折叠（settings.json 的 watchLock）
        DateTime watchTouch;      // 最近一次在列表上点击或滚动
        Timer watchAnimT, watchIdleT; int watchAnimTo;
        const int FoldIdleSec = 8;

        void SetupWatchFold()
        {
            lvG.Scrolled += delegate { WatchActivity(1); };
            lv.Scrolled += delegate { WatchActivity(2); };
            lvG.Wheeled += (d, moved) => WatchWheel(true, d, moved);
            lv.Wheeled += (d, moved) => WatchWheel(false, d, moved);
            lvG.MouseDown += delegate { watchTouch = DateTime.Now; };
            // 上面展开着时点了下面的列表（含表头）= 注意力换到下面；平时点一下只算"还在用"
            lv.MouseDown += delegate { if (watchFold == 1) WatchActivity(2); else watchTouch = DateTime.Now; };
            lv.ColumnClick += delegate { if (watchFold == 1) WatchActivity(2); };
            watchHead.MouseClick += WatchHeadClick;
            watchHead.MouseMove += (s, e) => { Cursor c = LockRect().Contains(e.Location) || watchFold == 2 ? Cursors.Hand : Cursors.Default; if (watchHead.Cursor != c) watchHead.Cursor = c; };
            watchAnimT = new Timer(); watchAnimT.Interval = 15; watchAnimT.Tick += delegate { StepWatchAnim(); };
            watchIdleT = new Timer(); watchIdleT.Interval = 1000;
            watchIdleT.Tick += delegate { if (watchFold != 0 && (DateTime.Now - watchTouch).TotalSeconds >= FoldIdleSec) SetWatchFold(0); };
            // 自测截图用：WATCHCAT_FOLD=1/2 直接以折叠状态打开
            if (selfTest) { int f; if (int.TryParse(Environment.GetEnvironmentVariable("WATCHCAT_FOLD") ?? "", out f) && f >= 0 && f <= 2) watchFold = f; }
        }

        // 滚轮：重点监控已经到底还往下滚 → 换到下面的列表；下面的列表已经到顶还往上滚 → 换到重点监控
        // 防抖：只在折叠 / 展开动画进行中不响应滚轮（动画里上面的列表变矮、又能滚了，会被误判成"又在滚上面"而弹回去）；
        // 动画一结束就恢复正常，用户一直滚也能继续切到上一个 / 下一个列表
        // 阻尼：滚到尽头那一下不算，之后还要在尽头连续再推 PullNeed（约 3 格滚轮）才切换；
        // 中途停顿超过 PullGapMs、反方向滚、或列表又滚动了，就清零。推的进度画在两个列表之间的分隔线上
        int pullDir, pullAcc; DateTime pullAt; Timer pullT;
        const int PullNeed = 360, PullGapMs = 700;
        void WatchWheel(bool top, int delta, bool moved)
        {
            DateTime now = DateTime.Now;
            watchTouch = now;
            if (watchAnimT.Enabled) return;
            int want = !moved && top && delta < 0 ? 2 : !moved && !top && delta > 0 ? 1 : 0;   // 往哪个列表推
            if (want == 0 || watchLock || watchFold == want || (want == 1 && lvG.Items.Count == 0))
            {
                if (want != 0) (want == 2 ? (Control)lv : lvG).Focus();
                ResetPull();
                if (moved) WatchActivity(top ? 1 : 2);
                return;
            }
            if (want != pullDir || (now - pullAt).TotalMilliseconds > PullGapMs) { pullDir = want; pullAcc = 0; }
            pullAt = now; pullAcc += Math.Abs(delta);
            if (pullT == null) { pullT = new Timer(); pullT.Interval = PullGapMs; pullT.Tick += delegate { ResetPull(); }; }
            pullT.Stop(); pullT.Start();
            if (pullAcc >= PullNeed) { ResetPull(); SetWatchFold(want); (want == 2 ? (Control)lv : lvG).Focus(); return; }
            watchSplit.Invalidate();
        }
        void ResetPull()
        {
            if (pullT != null) pullT.Stop();
            if (pullAcc == 0) return;
            pullAcc = 0; pullDir = 0; watchSplit.Invalidate();
        }
        // 分隔线上的推进度：从中间向两边长，满了就切换
        void PaintPull(Graphics g, int w, int h)
        {
            if (pullAcc <= 0) return;
            int bw = (int)(w * Math.Min(1.0, pullAcc / (double)PullNeed));
            g.FillRectangle(bAcc, (w - bw) / 2, h / 2 - 1, bw, 3);
        }

        void WatchActivity(int mode)
        {
            watchTouch = DateTime.Now;
            if (watchLock || watchFold == mode || splitDrag) return;
            if (mode == 2 && watchFold == 0 && lv.Items.Count == 0) return;
            if (mode == 1 && lvG.Items.Count <= watchShown) return;   // 上面的列表本来就全显示了，不用让位置
            SetWatchFold(mode);
        }

        void SetWatchFold(int m)
        {
            watchFold = m;
            watchIdleT.Enabled = m != 0;
            LayoutWatchBox(lvG.Items.Count);
            watchHead.Invalidate();
        }

        // 高度变化：窗口还没显示时直接设，显示着就做一段先快后慢的动画（约 0.2 秒）
        void AnimateWatchTo(int h, bool now)
        {
            if (now || !IsHandleCreated || !Visible || watchAnimT == null) { if (watchAnimT != null) watchAnimT.Stop(); if (watchBox.Height != h) watchBox.Height = h; return; }
            watchAnimTo = h;
            if (watchBox.Height == h) { watchAnimT.Stop(); return; }
            if (!watchAnimT.Enabled) watchAnimT.Start();
        }
        void StepWatchAnim()
        {
            int cur = watchBox.Height, d = watchAnimTo - cur;
            if (Math.Abs(d) <= 2) { watchBox.Height = watchAnimTo; watchAnimT.Stop(); return; }
            int step = (int)Math.Round(d * 0.3);
            if (Math.Abs(step) < 2) step = Math.Sign(d) * 2;
            watchBox.Height = cur + step;
        }

        // 标题条最右边（列表右上角）的按钮
        Rectangle LockRect() { return new Rectangle(watchHead.Width - 106, 5, 104, 21); }

        void WatchHeadClick(object s, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            watchTouch = DateTime.Now;
            if (LockRect().Contains(e.Location))
            {
                watchLock = !watchLock; WriteSetting("watchLock", watchLock);
                if (watchLock && watchFold != 0) SetWatchFold(0); else watchHead.Invalidate();
                return;
            }
            if (watchFold == 2) SetWatchFold(0);   // 收着时点标题条 = 展开
        }

        void PaintLockButton(Graphics g)
        {
            Rectangle r = LockRect();
            PointF[] p = { new PointF(r.X + 6, r.Y), new PointF(r.Right, r.Y), new PointF(r.Right - 6, r.Bottom), new PointF(r.X, r.Bottom) };
            if (watchLock) { g.FillPolygon(bAcc, p); Txt(g, "锁定 · 都展开", fCN, cBg, r.X, r.Y, r.Width, r.Height, tfC); }
            else { g.DrawPolygon(pCyanThin, p); Txt(g, "自动折叠", fCN, cCyan, r.X, r.Y, r.Width, r.Height, tfC); }
        }
    }
}
