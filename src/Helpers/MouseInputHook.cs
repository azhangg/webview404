using System.Runtime.InteropServices;

namespace WebView2Test.Helpers
{
    /// <summary>
    /// 全局低级鼠标钩子。移动端触摸模拟（Emulation.setEmitTouchEventsForMouse）会把鼠标侧键
    /// 也转成触摸事件，导致浏览器原生的“后退/前进”失效；这里用 WH_MOUSE_LL 接管侧键。
    /// 只在前台窗口属于本进程时处理，不影响其它程序。
    /// </summary>
    public sealed class MouseInputHook : IDisposable
    {
        private const int WH_MOUSE_LL = 14;

        private const int WM_XBUTTONDOWN = 0x020B;
        private const int WM_XBUTTONUP = 0x020C;

        private const int XBUTTON1 = 0x0001;
        private const int XBUTTON2 = 0x0002;

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        private readonly LowLevelMouseProc _proc;
        private readonly uint _processId = (uint)Environment.ProcessId;
        private IntPtr _hook = IntPtr.Zero;
        private bool _disposed;

        public MouseInputHook()
        {
            _proc = HookCallback;
        }

        /// <summary>
        /// 鼠标侧键回调：XBUTTON1 后退、XBUTTON2 前进。
        /// isDown 为 true 表示按下，false 表示抬起。
        /// 返回 true 表示吞掉该消息，不再交给目标窗口。
        /// </summary>
        public Func<bool, bool, bool>? XButtonFilter { get; set; }

        /// <summary>
        /// 安装钩子。失败返回 false，调用方应降级到原生行为。
        /// </summary>
        public bool TryInstall()
        {
            if (_hook != IntPtr.Zero)
            {
                return true;
            }

            if (_disposed)
            {
                return false;
            }

            _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
            return _hook != IntPtr.Zero;
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0 && IsForegroundFromThisProcess())
                {
                    var message = wParam.ToInt32();

                    if (message is WM_XBUTTONDOWN or WM_XBUTTONUP)
                    {
                        var info = Marshal.PtrToStructure<MsllHookStruct>(lParam);
                        var button = (int)(info.MouseData >> 16);

                        if (button is XBUTTON1 or XBUTTON2)
                        {
                            var isForward = button == XBUTTON2;
                            var isDown = message == WM_XBUTTONDOWN;

                            if (XButtonFilter?.Invoke(isForward, isDown) == true)
                            {
                                return 1;
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 钩子回调内不能抛异常，忽略本次处理，继续交给后续钩子
            }

            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        private bool IsForegroundFromThisProcess()
        {
            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero)
            {
                return false;
            }

            GetWindowThreadProcessId(foreground, out var processId);
            return processId == _processId;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MsllHookStruct
        {
            public int X;
            public int Y;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);
    }
}
