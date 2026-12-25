// 屏幕开关：直接听系统的显示器状态通知（GUID_CONSOLE_DISPLAY_STATE），写到 data\display-state.txt，再叫计划任务 WatchCatDisplay 处理。
// 只靠系统日志的 Kernel-Power 566 不够：2026-12-24 凌晨屏幕被点亮后又关掉，Windows 没再记 566，NVIDIA 后台没被暂停，漏了 16 小时。
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace WatchDog
{
    // 只收消息的隐藏窗口，不画任何东西，没有计时器
    class DisplayWatch : NativeWindow, IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid g, int flags);
        [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr h);
        static Guid DisplayState = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");
        IntPtr reg; int last = -1;
        readonly Action<bool> changed;   // true = 屏幕关了

        public DisplayWatch(Action<bool> onChanged)
        {
            changed = onChanged;
            CreateParams p = new CreateParams(); p.Parent = (IntPtr)(-3);   // HWND_MESSAGE
            CreateHandle(p);
            reg = RegisterPowerSettingNotification(Handle, ref DisplayState, 0);   // 登记后系统马上会发一次当前状态
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x218 && (int)m.WParam == 0x8013 && m.LParam != IntPtr.Zero)   // WM_POWERBROADCAST / PBT_POWERSETTINGCHANGE
            {
                Guid g = (Guid)Marshal.PtrToStructure(m.LParam, typeof(Guid));
                int v = Marshal.ReadInt32(m.LParam, 20);   // 0 关，1 开，2 变暗（还算开着）
                if (g == DisplayState) { int s = v == 0 ? 0 : 1; if (s != last) { last = s; changed(s == 0); } }
            }
            base.WndProc(ref m);
        }
        public void Dispose()
        {
            if (reg != IntPtr.Zero) { UnregisterPowerSettingNotification(reg); reg = IntPtr.Zero; }
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }

    partial class Monitor
    {
        DisplayWatch displayWatch;
        void StartDisplayWatch()
        {
            if (selfTest) return;
            displayWatch = new DisplayWatch(delegate(bool off)
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { File.WriteAllText(Path.Combine(DataDir, "display-state.txt"), off ? "off" : "on"); } catch { return; }
                    if (TaskExists("WatchCatDisplay")) RunTask("WatchCatDisplay");
                });
            });
        }
    }
}
