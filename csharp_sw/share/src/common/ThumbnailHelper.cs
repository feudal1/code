using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace tools
{
    /// <summary>
    /// 通过 Windows Shell 缩略图接口获取任意文件（包括 SolidWorks 模型）的 JPG 缩略图，
    /// 无需打开 SolidWorks 文档。
    /// </summary>
    public sealed class ThumbnailHelper
    {
        private static readonly object _lock = new object();
        private static ThumbnailHelper? _instance;

        private ThumbnailHelper() { }

        public static ThumbnailHelper GetInstance()
        {
            if (_instance == null)
            {
                lock (_lock)
                {
                    if (_instance == null)
                    {
                        _instance = new ThumbnailHelper();
                    }
                }
            }
            return _instance!;
        }

        /// <summary>返回临时 JPG 缩略图路径；失败返回空字符串。调用方负责删除临时文件。</summary>
        public string GetJPGThumbnail(string filename, int width = 80, int height = 80)
        {
            if (string.IsNullOrWhiteSpace(filename) || !File.Exists(filename))
            {
                return string.Empty;
            }

            string tempJpg = Path.Combine(Path.GetTempPath(), "sw_jpg_thumb_" + Guid.NewGuid().ToString("N") + ".jpg");
            try
            {
                using Bitmap bmp = GetBitmapThumbnail(filename, width, height);

                string? dir = Path.GetDirectoryName(tempJpg);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                ImageCodecInfo? jpgCodec = GetEncoder(ImageFormat.Jpeg);
                if (jpgCodec != null)
                {
                    EncoderParameters eps = new EncoderParameters(1);
                    eps.Param[0] = new EncoderParameter(Encoder.Quality, 90L);
                    bmp.Save(tempJpg, jpgCodec, eps);
                }
                else
                {
                    bmp.Save(tempJpg, ImageFormat.Jpeg);
                }

                return tempJpg;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ThumbnailHelper] GetJPGThumbnail failed for '{filename}': {ex.GetType().Name}: {ex.Message} (HR=0x{(ex is COMException cex ? cex.HResult : ex.HResult):X8})");
                try
                {
                    if (File.Exists(tempJpg))
                    {
                        File.Delete(tempJpg);
                    }
                }
                catch
                {
                    // ignore cleanup failure
                }
                return string.Empty;
            }
        }

        [ThreadStatic]
        private static bool _oleInitialized;

        /// <summary>
        /// IShellItemImageFactory 依赖 OLE 初始化（OleInitialize），仅 CoInitialize 不够；
        /// 否则 QueryInterface 会返回 E_NOINTERFACE。OLE 初始化状态是按线程记录的，这里在当前线程按需初始化一次。
        /// </summary>
        private static void EnsureOleInitialized()
        {
            if (_oleInitialized)
            {
                return;
            }
            int hr = OleInitialize(IntPtr.Zero);
            // S_OK=0, S_FALSE=1（当前线程已初始化过）均视为成功。
            _oleInitialized = hr == 0 || hr == 1;
            if (!_oleInitialized)
            {
                Console.WriteLine($"[ThumbnailHelper] OleInitialize failed on thread {Thread.CurrentThread.ManagedThreadId}: HR=0x{hr:X8}");
            }
        }

        private static Bitmap GetBitmapThumbnail(string fileName, int width, int height)
        {
            EnsureOleInitialized();

            Guid shellItemGuid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
            int hr = SHCreateItemFromParsingName(fileName, IntPtr.Zero, ref shellItemGuid, out object? ppv);
            if (hr != 0)
            {
                Exception? e = Marshal.GetExceptionForHR(hr);
                throw e ?? new COMException("SHCreateItemFromParsingName failed", hr);
            }
            if (ppv == null)
            {
                throw new InvalidOperationException("SHCreateItemFromParsingName returned null");
            }

            var factory = (IShellItemImageFactory)ppv;
            NativeSize size = new NativeSize { Width = width, Height = height };
            // 优先尝试只取文件本身保存的缩略图（SolidWorks 模型等），没有时再回退到普通缩放/图标。
            HResult hr2 = factory.GetImage(ref size, ThumbnailOptions.ThumbnailOnly, out IntPtr hBitmap);
            if (hr2 != HResult.Ok)
            {
                hr2 = factory.GetImage(ref size, ThumbnailOptions.BiggerSizeOk, out hBitmap);
            }
            Marshal.ReleaseComObject(factory);
            if (hr2 != HResult.Ok)
            {
                Exception? e = Marshal.GetExceptionForHR((int)hr2);
                throw e ?? new COMException("IShellItemImageFactory.GetImage failed", (int)hr2);
            }

            if (hBitmap == IntPtr.Zero)
            {
                throw new InvalidOperationException("GetImage returned null bitmap");
            }

            Bitmap? bmp = null;
            try
            {
                bmp = Bitmap.FromHbitmap(hBitmap);
            }
            finally
            {
                DeleteObject(hBitmap);
            }

            if (bmp == null)
            {
                throw new InvalidOperationException("Bitmap.FromHbitmap returned null");
            }

            if (Bitmap.GetPixelFormatSize(bmp.PixelFormat) < 32)
            {
                return bmp;
            }

            return CreateAlphaBitmap(bmp, PixelFormat.Format32bppArgb);
        }

        private static Bitmap CreateAlphaBitmap(Bitmap srcBitmap, PixelFormat targetPixelFormat)
        {
            Bitmap result = new Bitmap(srcBitmap.Width, srcBitmap.Height, targetPixelFormat);
            Rectangle rect = new Rectangle(0, 0, srcBitmap.Width, srcBitmap.Height);
            BitmapData srcData = srcBitmap.LockBits(rect, ImageLockMode.ReadOnly, srcBitmap.PixelFormat);
            try
            {
                for (int y = 0; y < srcData.Height; y++)
                {
                    for (int x = 0; x < srcData.Width; x++)
                    {
                        int argb = Marshal.ReadInt32(srcData.Scan0, srcData.Stride * y + 4 * x);
                        result.SetPixel(x, y, Color.FromArgb(argb));
                    }
                }
            }
            finally
            {
                srcBitmap.UnlockBits(srcData);
            }
            srcBitmap.Dispose();
            return result;
        }

        private static ImageCodecInfo? GetEncoder(ImageFormat format)
        {
            ImageCodecInfo[] codecs = ImageCodecInfo.GetImageDecoders();
            foreach (ImageCodecInfo codec in codecs)
            {
                if (codec.FormatID == format.Guid)
                {
                    return codec;
                }
            }
            return null;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("ole32.dll")]
        private static extern int OleInitialize(IntPtr pvReserved);

        [ComImport]
        [Guid("BCC18B79-BA16-442F-80C4-8A59C30C4632")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            HResult GetImage(ref NativeSize size, ThumbnailOptions flags, out IntPtr phbm);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize
        {
            public int Width;
            public int Height;
        }

        private enum HResult : int
        {
            Ok = 0,
        }

        [Flags]
        private enum ThumbnailOptions : int
        {
            None = 0,
            BiggerSizeOk = 0x1,
            InMemoryOnly = 0x2,
            IconOnly = 0x4,
            ThumbnailOnly = 0x8,
            InCacheOnly = 0x10,
        }
    }
}
