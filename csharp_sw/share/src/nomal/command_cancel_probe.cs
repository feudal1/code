using System;

namespace tools
{
    /// <summary>
    /// 由 sw_plugin 在 ConnectToSW 时挂接，供 share 内长任务协作式中断（Esc / HTTP cancel_current_command）。
    /// </summary>
    public static class CommandCancelProbe
    {
        public static Func<bool>? IsCancelRequested { get; set; }

        public static Action? ResetCancelRequested { get; set; }

        public static bool CancelRequested
        {
            get
            {
                PollEscapeIfListening?.Invoke();
                return IsCancelRequested?.Invoke() == true;
            }
        }

        /// <summary>由 sw_plugin 挂接，在长任务检查点轮询 Esc（不依赖消息泵）。</summary>
        public static Action? PollEscapeIfListening { get; set; }

        /// <summary>若已请求取消：写日志、清除标志并返回 true（软跳过，不抛异常）。</summary>
        public static bool ConsumeSoftSkip(string context)
        {
            if (!CancelRequested)
            {
                return false;
            }

            Console.WriteLine($"[{context}] 用户请求中断，跳过后续步骤");
            ResetCancelRequested?.Invoke();
            return true;
        }
    }
}
