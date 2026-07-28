using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace SolidWorksAddinStudy.Services
{
    internal static class CommandCancelManager
    {
        private const int VkEscape = 0x1B;

        private static volatile bool _cancelRequested;
        private static volatile bool _cancelListenActive;
        /// <summary>HTTP force 取消可早于 Arm；Arm 时吸收一次，避免被清掉。</summary>
        private static volatile bool _stickyForceCancel;

        public static bool IsCancelRequested
        {
            get
            {
                PollEscapeIfListening();
                return _cancelRequested;
            }
        }

        public static bool IsCancelListeningActive => _cancelListenActive;

        public static void Reset()
        {
            _cancelRequested = false;
            _stickyForceCancel = false;
        }

        /// <summary>命令入口调用：允许 Esc / cancel_current_command 协作式中断。</summary>
        public static void ArmCancelListening()
        {
            _cancelListenActive = true;
            // 保留 force 取消：UI 可能在命令 Arm 之前已发 cancel_current_command
            if (_stickyForceCancel)
            {
                _cancelRequested = true;
                _stickyForceCancel = false;
            }
            else
            {
                _cancelRequested = false;
            }
            ResetEscapeKeyLatch();
        }

        /// <summary>命令出口 finally 调用，避免 Esc 监听泄漏到空闲态。</summary>
        public static void DisarmCancelListening()
        {
            _cancelListenActive = false;
            _cancelRequested = false;
            _stickyForceCancel = false;
            ResetEscapeKeyLatch();
        }

        public static void RequestCancel(SldWorks? swApp, bool force = false)
        {
            if (force)
            {
                _stickyForceCancel = true;
            }

            if (_cancelRequested)
            {
                return;
            }

            if (!force && !ShouldListenForEsc())
            {
                return;
            }

            _cancelRequested = true;
            try
            {
                swApp?.SendMsgToUser("已请求中止当前任务");
            }
            catch
            {
                // ignore
            }

            Debug.WriteLine("命令取消已请求（Esc）");
        }

        public static void ThrowIfCancellationRequested()
        {
            PollEscapeIfListening();
            if (_cancelRequested)
            {
                throw new OperationCanceledException("用户取消（Esc）");
            }
        }

        internal static bool ShouldListenForEsc()
        {
            if (_cancelListenActive)
            {
                return true;
            }

            SldWorks? app = EscCancelKeyboardHook.SwApp;
            if (app == null)
            {
                return false;
            }

            try
            {
                return app.CommandInProgress;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 不依赖消息泵：benddim 等长时间 COM 调用期间轮询 Esc。
        /// </summary>
        internal static void PollEscapeIfListening()
        {
            if (_cancelRequested || !ShouldListenForEsc())
            {
                return;
            }

            if (!IsEscapeKeyDown())
            {
                return;
            }

            RequestCancel(EscCancelKeyboardHook.SwApp);
        }

        private static bool IsEscapeKeyDown()
        {
            return (GetAsyncKeyState(VkEscape) & 0x8000) != 0;
        }

        private static void ResetEscapeKeyLatch()
        {
            GetAsyncKeyState(VkEscape);
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
    }

    /// <summary>
    /// SolidWorks 主窗口不走 WinForms 消息泵；WH_KEYBOARD_LL 在 Load(byte[]) 热重载下也常装不上。
    /// 保留钩子作补充，主路径为 <see cref="CommandCancelManager.PollEscapeIfListening"/>。
    /// </summary>
    internal static class EscCancelKeyboardHook
    {
        private const int WhKeyboardLl = 13;
        private const int WmKeydown = 0x0100;
        private const int VkEscape = 0x1B;

        private static IntPtr _hookId = IntPtr.Zero;
        private static HookProc? _hookProc;
        private static SldWorks? _swApp;

        internal static SldWorks? SwApp => _swApp;

        private delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        public static void Install(SldWorks swApp)
        {
            Uninstall();
            _swApp = swApp;
            _hookProc = HookCallback;
            _hookId = SetWindowsHookEx(WhKeyboardLl, _hookProc, IntPtr.Zero, 0);
            if (_hookId == IntPtr.Zero)
            {
                Debug.WriteLine($"Esc 键盘钩子安装失败: {Marshal.GetLastWin32Error()}（将依赖 GetAsyncKeyState 轮询）");
            }
        }

        public static void Uninstall()
        {
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }

            _hookProc = null;
            _swApp = null;
        }

        private static IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam == (IntPtr)WmKeydown)
            {
                int vkCode = Marshal.ReadInt32(lParam);
                if (vkCode == VkEscape)
                {
                    CommandCancelManager.PollEscapeIfListening();
                }
            }

            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }
    }

    internal sealed class EscCancelMessageFilter : IMessageFilter
    {
        private const int WmKeydown = 0x0100;
        private readonly SldWorks _swApp;

        public EscCancelMessageFilter(SldWorks swApp)
        {
            _swApp = swApp;
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg == WmKeydown && (Keys)m.WParam == Keys.Escape)
            {
                CommandCancelManager.PollEscapeIfListening();
            }

            return false;
        }
    }
}
