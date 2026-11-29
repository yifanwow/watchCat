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
        // 防抖：一次连续滚动（两下之间不超过 WheelGapMs）里，靠"滚到尽头"切换过一次焦点之后，这次滚动就不再改变折叠，
        // 等用户停一下再滚才重新算。否则切换动画里上面的列表变矮、又能滚了，会被当成"又在滚上面"而弹回去
        DateTime watchSwitched, lastWheel;
        bool wheelHeld;
        const int WheelGapMs = 450;
        void WatchWheel(bool top, int delta, bool moved)
        {
            DateTime now = DateTime.Now;
            bool sameGesture = (now - lastWheel).TotalMilliseconds < WheelGapMs;
            lastWheel = now; watchTouch = now;
            if (wheelHeld && sameGesture) return;
            wheelHeld = false;
            if (!moved && (now - watchSwitched).TotalMilliseconds > 400)
            {
                if (top && delta < 0) { if (!watchLock && watchFold != 2) { SetWatchFold(2); wheelHeld = true; } lv.Focus(); return; }
                if (!top && delta > 0) { if (!watchLock && watchFold != 1 && lvG.Items.Count > 0) { SetWatchFold(1); wheelHeld = true; } lvG.Focus(); return; }
            }
            if (moved) WatchActivity(top ? 1 : 2);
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
            watchFold = m; watchSwitched = DateTime.Now;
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
