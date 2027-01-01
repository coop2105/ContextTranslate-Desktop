using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ContextTranslateDesktop
{
    /// <summary>
    /// Bắt phím tắt nhấn đúp Ctrl + C + C toàn hệ thống (giống DeepL) bằng Low-Level Keyboard Hook (WH_KEYBOARD_LL).
    /// - Không chặn phím: Ctrl + C vẫn copy bình thường.
    /// - Chống kích hoạt nhầm khi giữ lì phím C (key repeat).
    /// - Bỏ qua khi đang giữ kèm Alt, Shift hoặc phím Windows.
    /// </summary>
    public sealed class DoubleCopyHook : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_SYSKEYUP = 0x0105;

        private const int VK_C = 0x43;
        private const int VK_CONTROL = 0x11;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_MENU = 0x12;
        private const int VK_LMENU = 0xA4;
        private const int VK_RMENU = 0xA5;
        private const int VK_SHIFT = 0x10;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_LWIN = 0x5B;
        private const int VK_RWIN = 0x5C;

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private readonly LowLevelKeyboardProc _proc;
        private readonly int _intervalMs;
        private IntPtr _hookId = IntPtr.Zero;
        private long _lastCtrlCTick;
        private bool _cKeyDown;
        private bool _disposed;

        /// <summary>
        /// Sự kiện phát ra khi người dùng nhấn đúp Ctrl + C + C trong khoảng thời gian quy định.
        /// Lưu ý: sự kiện chạy trong callback hook, nên dùng Dispatcher.BeginInvoke khi cập nhật UI/đọc Clipboard.
        /// </summary>
        public event Action? OnDoubleCopy;

        public bool IsRunning => _hookId != IntPtr.Zero;

        public DoubleCopyHook(int intervalMs = 450)
        {
            _intervalMs = Math.Clamp(intervalMs, 200, 1000);
            _proc = HookCallback;
        }

        public void Start()
        {
            if (_disposed || _hookId != IntPtr.Zero) return;

            using var curProcess = Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule;
            IntPtr modHandle = GetModuleHandle(curModule?.ModuleName);
            _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, modHandle, 0);
        }

        public void Stop()
        {
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
            _lastCtrlCTick = 0;
            _cKeyDown = false;
        }

        private static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                int vkCode = Marshal.ReadInt32(lParam);

                if (vkCode == VK_C)
                {
                    if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                    {
                        _cKeyDown = false;
                    }
                    else if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                    {
                        // Bỏ qua key repeat khi người dùng giữ lì phím C
                        if (!_cKeyDown)
                        {
                            _cKeyDown = true;

                            bool ctrlDown = IsDown(VK_CONTROL) || IsDown(VK_LCONTROL) || IsDown(VK_RCONTROL);
                            bool altDown = IsDown(VK_MENU) || IsDown(VK_LMENU) || IsDown(VK_RMENU);
                            bool shiftDown = IsDown(VK_SHIFT) || IsDown(VK_LSHIFT) || IsDown(VK_RSHIFT);
                            bool winDown = IsDown(VK_LWIN) || IsDown(VK_RWIN);

                            if (ctrlDown && !altDown && !shiftDown && !winDown)
                            {
                                long now = Environment.TickCount64;
                                if (_lastCtrlCTick != 0 && (now - _lastCtrlCTick) <= _intervalMs)
                                {
                                    _lastCtrlCTick = 0;
                                    OnDoubleCopy?.Invoke();
                                }
                                else
                                {
                                    _lastCtrlCTick = now;
                                }
                            }
                            else
                            {
                                _lastCtrlCTick = 0;
                            }
                        }
                    }
                }
                else if ((msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN) &&
                         vkCode != VK_CONTROL && vkCode != VK_LCONTROL && vkCode != VK_RCONTROL)
                {
                    // Người dùng bấm phím khác giữa 2 lần Ctrl+C -> reset bộ đếm
                    _lastCtrlCTick = 0;
                }
            }

            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            GC.SuppressFinalize(this);
        }
    }
}
