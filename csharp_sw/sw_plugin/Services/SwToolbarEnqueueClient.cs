using System;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SolidWorksAddinStudy.Services;

namespace SolidWorksAddinStudy
{
    /// <summary>
    /// 工具栏点击成功后通知本机 chat-proxy 入队（与 TS 定时 flush 合并），不在此进程保存待处理列表。
    /// </summary>
    internal static class SwToolbarEnqueueClient
    {
        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(3)
        };

        /// <summary>
        /// 默认写入插件 HTTP 桥进程内队列（与 <c>/api/sw-command-drain</c> 一致），供本机 Electron 对话页轮询。
        /// 若需额外同步到独立 chat-proxy 文件队列，设置环境变量 <c>MY_C_SW_ENQUEUE_URL</c> 为完整 POST 地址。
        /// </summary>
        public static void TryEnqueue(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return;
            }

            // 同步入队，避免原先 HttpClient 回环异步导致对话区漏记 LLM call_tool。
            CommandBridgeHttpServer.EnqueueToolbarName(displayName);

            string url = (Environment.GetEnvironmentVariable("MY_C_SW_ENQUEUE_URL") ?? "").Trim();
            if (string.IsNullOrEmpty(url))
            {
                return;
            }

            string name = displayName.Trim();
            _ = Task.Run(async () =>
            {
                try
                {
                    string json = JsonConvert.SerializeObject(new { name });
                    using var content = new StringContent(json, Encoding.UTF8, "application/json");
                    await Http.PostAsync(url, content).ConfigureAwait(false);
                }
                catch
                {
                    // 外部 proxy 未启动时忽略
                }
            });
        }
    }
}
