using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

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

        /// <summary>非模态提示窗，<paramref name="autoCloseMs"/> 毫秒后自动关闭（拉孔/K 因子等短提示）。</summary>
        public static void NotifyUserAutoClose(SldWorks? swApp, string message, int autoCloseMs = 1000)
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

            try
            {
                ShowAutoCloseMessageForm(message, autoCloseMs);
            }
            catch
            {
                swApp?.SendMsgToUser(message);
            }
        }

        static void ShowAutoCloseMessageForm(string message, int autoCloseMs)
        {
            using var form = new Form
            {
                Text = "提示",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterScreen,
                TopMost = true,
                ShowInTaskbar = false,
                ClientSize = new Size(460, 140),
            };

            var label = new Label
            {
                Text = message,
                AutoSize = false,
                Left = 12,
                Top = 12,
                Width = form.ClientSize.Width - 24,
                Height = form.ClientSize.Height - 24,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
            };
            form.Controls.Add(label);

            var timer = new System.Windows.Forms.Timer { Interval = Math.Max(200, autoCloseMs) };
            timer.Tick += (_, __) =>
            {
                timer.Stop();
                if (!form.IsDisposed)
                {
                    form.Close();
                }
            };
            form.Shown += (_, __) => timer.Start();
            form.ShowDialog();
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

        /// <summary>是/否确认；抑制弹窗时返回 <paramref name="defaultWhenSuppressed"/> 并将说明写入 pending。</summary>
        public static bool AskUserYesNo(
            SldWorks? swApp,
            string message,
            int icon,
            bool defaultWhenSuppressed = false)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return defaultWhenSuppressed;
            }

            Console.WriteLine(message);
            if (SuppressUserDialogs)
            {
                string suppressedNote = defaultWhenSuppressed
                    ? $"{message}\n（桥接抑制弹窗：已停止出图；如需在 SW 内选择请设置 allowSolidWorksDialogs: true）"
                    : $"{message}\n（桥接抑制弹窗：默认继续出图；如需在 SW 内选择请设置 allowSolidWorksDialogs: true）";
                (_pendingUserMessages ??= new List<string>()).Add(suppressedNote);
                return defaultWhenSuppressed;
            }

            try
            {
                int result = swApp!.SendMsgToUser2(message, icon, (int)swMessageBoxBtn_e.swMbYesNo);
                return result == (int)swMessageBoxResult_e.swMbHitYes;
            }
            catch
            {
                return defaultWhenSuppressed;
            }
        }

        /// <summary>
        /// 双按钮确认（自定义按钮文案）；返回 true 表示点击 <paramref name="trueButtonText"/>。
        /// 抑制弹窗时返回 <paramref name="defaultWhenSuppressed"/> 并将说明写入 pending。
        /// 关闭窗口视为点击 <paramref name="falseButtonText"/>。
        /// </summary>
        public static bool AskUserTwoButtonChoice(
            SldWorks? swApp,
            string message,
            string trueButtonText,
            string falseButtonText,
            bool defaultWhenSuppressed = false)
        {
            bool? result = AskUserTwoButtonChoiceOrCancel(
                swApp,
                message,
                trueButtonText,
                falseButtonText,
                defaultWhenSuppressed,
                treatCloseAsFalse: true);
            return result == true;
        }

        /// <summary>
        /// 双按钮确认；true/false 对应两按钮，null 表示关闭窗口或抑制弹窗且无默认值。
        /// </summary>
        public static bool? AskUserTwoButtonChoiceOrCancel(
            SldWorks? swApp,
            string message,
            string trueButtonText,
            string falseButtonText,
            bool? defaultWhenSuppressed = null,
            bool treatCloseAsFalse = false)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return defaultWhenSuppressed;
            }

            Console.WriteLine(message);
            if (SuppressUserDialogs)
            {
                string choiceNote = defaultWhenSuppressed == true
                    ? $"已选「{trueButtonText}」"
                    : defaultWhenSuppressed == false
                        ? $"已选「{falseButtonText}」"
                        : "已取消（停止）";
                (_pendingUserMessages ??= new List<string>()).Add(
                    $"{message}\n（桥接抑制弹窗：{choiceNote}；如需在 SW 内选择请设置 allowSolidWorksDialogs: true）");
                return defaultWhenSuppressed;
            }

            try
            {
                return ShowTwoButtonChoiceForm(message, trueButtonText, falseButtonText, treatCloseAsFalse);
            }
            catch
            {
                try
                {
                    string fallback = message + $"\n\n[{trueButtonText}] / [{falseButtonText}]";
                    int result = swApp!.SendMsgToUser2(
                        fallback,
                        (int)swMessageBoxIcon_e.swMbWarning,
                        (int)swMessageBoxBtn_e.swMbYesNo);
                    if (result == (int)swMessageBoxResult_e.swMbHitYes)
                    {
                        return true;
                    }

                    if (result == (int)swMessageBoxResult_e.swMbHitNo)
                    {
                        return false;
                    }

                    return treatCloseAsFalse ? false : null;
                }
                catch
                {
                    return defaultWhenSuppressed;
                }
            }
        }

        static bool? ShowTwoButtonChoiceForm(
            string message,
            string trueButtonText,
            string falseButtonText,
            bool treatCloseAsFalse)
        {
            bool? choseTrue = null;
            bool buttonClicked = false;

            using var form = new Form
            {
                Text = "SOLIDWORKS",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                StartPosition = FormStartPosition.CenterScreen,
                TopMost = true,
                ShowInTaskbar = false,
                ClientSize = new Size(560, 200),
            };

            var iconBox = new PictureBox
            {
                Image = SystemIcons.Warning.ToBitmap(),
                SizeMode = PictureBoxSizeMode.CenterImage,
                Left = 12,
                Top = 12,
                Width = 32,
                Height = 32,
            };

            var label = new Label
            {
                Text = message,
                AutoSize = false,
                Left = 52,
                Top = 12,
                Width = form.ClientSize.Width - 64,
                Height = form.ClientSize.Height - 56,
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
            };

            int buttonHeight = 28;
            int buttonTop = form.ClientSize.Height - buttonHeight - 12;
            int falseButtonWidth = Math.Max(90, TextRenderer.MeasureText(falseButtonText, form.Font).Width + 24);
            int trueButtonWidth = Math.Max(70, TextRenderer.MeasureText(trueButtonText, form.Font).Width + 24);
            int gap = 8;
            int falseButtonLeft = form.ClientSize.Width - 12 - falseButtonWidth;
            int trueButtonLeft = falseButtonLeft - gap - trueButtonWidth;

            var trueButton = new Button
            {
                Text = trueButtonText,
                Left = trueButtonLeft,
                Top = buttonTop,
                Width = trueButtonWidth,
                Height = buttonHeight,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
            };
            trueButton.Click += (_, __) =>
            {
                choseTrue = true;
                buttonClicked = true;
                form.Close();
            };

            var falseButton = new Button
            {
                Text = falseButtonText,
                Left = falseButtonLeft,
                Top = buttonTop,
                Width = falseButtonWidth,
                Height = buttonHeight,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right,
            };
            falseButton.Click += (_, __) =>
            {
                choseTrue = false;
                buttonClicked = true;
                form.Close();
            };

            form.Controls.Add(iconBox);
            form.Controls.Add(label);
            form.Controls.Add(trueButton);
            form.Controls.Add(falseButton);
            form.FormClosing += (_, e) =>
            {
                if (!buttonClicked && e.CloseReason == CloseReason.UserClosing)
                {
                    choseTrue = treatCloseAsFalse ? false : null;
                }
            };

            form.ShowDialog();
            return choseTrue;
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
