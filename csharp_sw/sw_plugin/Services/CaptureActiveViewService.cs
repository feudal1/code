using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using SolidWorks.Interop.sldworks;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 截取当前图形窗口（不改视角、不 Zoomtofit），供 Agent 查看装配现状。
    /// </summary>
    public static class CaptureActiveViewService
    {
        public sealed class Result
        {
            public bool Success { get; set; }
            public string Message { get; set; } = "";
            public string ScreenshotPath { get; set; } = "";
            public string DocumentPath { get; set; } = "";
        }

        public static string DefaultScreenshotPath()
        {
            string dir = @"E:\my_data\sw_screenshots";
            try
            {
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "active_view.png");
            }
            catch
            {
                dir = Path.Combine(Path.GetTempPath(), "sw_bridge_screenshots");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "active_view.png");
            }
        }

        public static Result TryCapture(SldWorks swApp, string destinationPath)
        {
            var result = new Result();
            if (swApp == null)
            {
                result.Message = "SolidWorks 未连接";
                return result;
            }

            if (swApp.ActiveDoc is not ModelDoc2 model)
            {
                result.Message = "请先打开零件、装配体或工程图";
                return result;
            }

            result.DocumentPath = model.GetPathName()?.Trim() ?? "";
            string pngPath = ResolvePngPath(destinationPath);
            string tempBmp = Path.Combine(
                Path.GetTempPath(),
                "sw_bridge_view_" + Guid.NewGuid().ToString("N") + ".bmp");

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(pngPath) ?? ".");
                try { model.GraphicsRedraw2(); } catch { }

                bool ok = false;
                try { ok = model.SaveBMP(tempBmp, 0, 0); } catch { ok = false; }
                if (!ok || !File.Exists(tempBmp) || new FileInfo(tempBmp).Length < 64)
                {
                    try { ok = model.SaveBMP(tempBmp, 1600, 900); } catch { ok = false; }
                }

                if (!ok || !File.Exists(tempBmp) || new FileInfo(tempBmp).Length < 64)
                {
                    result.Message = "SaveBMP 未生成有效截图（请确认图形窗口可见）";
                    return result;
                }

                if (!TryBmpToPng(tempBmp, pngPath))
                {
                    result.Message = "BMP 转 PNG 失败";
                    return result;
                }

                result.Success = true;
                result.ScreenshotPath = pngPath;
                long bytes = 0;
                try { bytes = new FileInfo(pngPath).Length; } catch { }
                string title = "";
                try { title = model.GetTitle() ?? ""; } catch { }
                result.Message = $"已截取当前视图 → {pngPath}（{bytes} bytes{(string.IsNullOrEmpty(title) ? "" : "，" + title)}）";
                return result;
            }
            catch (Exception ex)
            {
                result.Message = "截图失败：" + ex.Message;
                return result;
            }
            finally
            {
                try
                {
                    if (File.Exists(tempBmp))
                    {
                        File.Delete(tempBmp);
                    }
                }
                catch
                {
                    // ignore
                }
            }
        }

        private static string ResolvePngPath(string destinationPath)
        {
            string hint = (destinationPath ?? "").Trim();
            if (hint.Length == 0)
            {
                return DefaultScreenshotPath();
            }

            if (Directory.Exists(hint)
                || hint.EndsWith("\\", StringComparison.Ordinal)
                || hint.EndsWith("/", StringComparison.Ordinal))
            {
                return Path.Combine(hint.TrimEnd('\\', '/'), "active_view.png");
            }

            string ext = Path.GetExtension(hint);
            if (string.IsNullOrEmpty(ext))
            {
                return Path.Combine(hint, "active_view.png");
            }

            if (!ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                && !ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
            {
                return Path.ChangeExtension(hint, ".png");
            }

            return Path.ChangeExtension(hint, ".png");
        }

        private static bool TryBmpToPng(string bmpPath, string pngPath)
        {
            try
            {
                using (var fs = new FileStream(bmpPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var bmp = new Bitmap(fs))
                {
                    string? dir = Path.GetDirectoryName(pngPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    if (File.Exists(pngPath))
                    {
                        File.Delete(pngPath);
                    }

                    bmp.Save(pngPath, ImageFormat.Png);
                }

                return File.Exists(pngPath) && new FileInfo(pngPath).Length > 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
