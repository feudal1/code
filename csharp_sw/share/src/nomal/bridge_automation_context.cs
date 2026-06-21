using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;

namespace tools
{
    /// <summary>
    /// HTTP 桥 / AI 自动调用插件时抑制模态弹窗，避免阻塞 8789 响应导致对话无回复。
    /// 违规与错误仍写入 Console；手动点工具栏命令不受影响。
    /// 抑制期间的用户提示会暂存，由桥接响应 <c>userMessages</c> 回传 TS 端展示。
    /// </summary>
    public static class BridgeAutomationContext
    {
        private static int _suppressDepth;

        [ThreadStatic]
        private static List<string>? _pendingUserMessages;

        public static bool SuppressUserDialogs => _suppressDepth > 0;

        public static IDisposable EnterSuppressUserDialogs()
        {
            if (_suppressDepth == 0)
            {
                _pendingUserMessages = new List<string>();
            }

            _suppressDepth++;
            return new SuppressScope();
        }

        /// <summary>取出并清空当前线程在抑制模式下收集的用户提示（供 HTTP 桥响应）。</summary>
        public static IReadOnlyList<string> TakePendingUserMessages()
        {
            if (_pendingUserMessages == null || _pendingUserMessages.Count == 0)
            {
                return Array.Empty<string>();
            }

            var copy = _pendingUserMessages.ToArray();
            _pendingUserMessages.Clear();
            return copy;
        }

        public static void NotifyUser(SldWorks? swApp, string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            Console.WriteLine(message);
            if (SuppressUserDialogs)
            {
                (_pendingUserMessages ??= new List<string>()).Add(message);
                return;
            }

            swApp?.SendMsgToUser(message);
        }

        public static void NotifyUser2(SldWorks? swApp, string message, int icon, int buttons)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return;
            }

            Console.WriteLine(message);
            if (SuppressUserDialogs)
            {
                (_pendingUserMessages ??= new List<string>()).Add(message);
                return;
            }

            swApp?.SendMsgToUser2(message, icon, buttons);
        }

        private sealed class SuppressScope : IDisposable
        {
            public void Dispose()
            {
                if (_suppressDepth > 0)
                {
                    _suppressDepth--;
                }
            }
        }
    }
}
