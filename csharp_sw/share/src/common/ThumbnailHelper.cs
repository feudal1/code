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
        public string GetJPGThumbnail(string filename, int width = 1024, int height = 1024)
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
                    eps.Param[0] = new EncoderParameter(Encoder.Quality, 100L);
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

            Guid shellItemGuid = typeof(IShellItem).GUID;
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

            IntPtr hBitmap = IntPtr.Zero;
            Exception? imageFactoryError = null;
            Exception? thumbnailProviderError = null;

            // 方式一：IShellItemImageFactory.GetImage（常规路径）。
            try
            {
                var factory = (IShellItemImageFactory)ppv;
                try
                {
                    NativeSize size = new NativeSize { Width = width, Height = height };
                    HResult hr2 = factory.GetImage(ref size, ThumbnailOptions.ThumbnailOnly, out hBitmap);
                    if (hr2 != HResult.Ok)
                    {
                        hr2 = factory.GetImage(ref size, ThumbnailOptions.BiggerSizeOk, out hBitmap);
                    }
                    if (hr2 != HResult.Ok || hBitmap == IntPtr.Zero)
                    {
                        imageFactoryError = Marshal.GetExceptionForHR((int)hr2)
                            ?? new COMException("IShellItemImageFactory.GetImage failed", (int)hr2);
                        hBitmap = IntPtr.Zero;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(factory);
                }
            }
            catch (Exception ex)
            {
                imageFactoryError = ex;
            }

            // 方式二：IShellItemImageFactory 失败时，直接通过 IShellItem.BindToHandler(BHID_ThumbnailHandler) 拿 IThumbnailProvider，
            // 绕开方式一在部分环境（无交互式桌面/受限会话）下 QueryInterface 返回 E_NOINTERFACE 的问题。
            if (hBitmap == IntPtr.Zero)
            {
                try
                {
                    var shellItem = (IShellItem)ppv;
                    Guid bhidThumbnailHandler = BHID_ThumbnailHandler;
                    Guid iidThumbnailProvider = typeof(IThumbnailProvider).GUID;
                    shellItem.BindToHandler(IntPtr.Zero, ref bhidThumbnailHandler, ref iidThumbnailProvider, out object providerObj);
                    var provider = (IThumbnailProvider)providerObj;
                    try
                    {
                        provider.GetThumbnail((uint)Math.Max(width, height), out hBitmap, out _);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(provider);
                    }
                }
                catch (Exception ex)
                {
                    thumbnailProviderError = ex;
                }
            }

            Marshal.ReleaseComObject(ppv);

            if (hBitmap == IntPtr.Zero)
            {
                string msg = "IShellItemImageFactory: "
                    + (imageFactoryError?.Message ?? "(未尝试)")
                    + " | IThumbnailProvider: "
                    + (thumbnailProviderError?.Message ?? "(未尝试)");
                throw new InvalidOperationException(msg);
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

        /// <summary>BHID_ThumbnailHandler：传给 IShellItem.BindToHandler 以获取 IThumbnailProvider。</summary>
        private static readonly Guid BHID_ThumbnailHandler = new Guid("7B2E650A-8E20-4F4A-B09E-6597AFC72FB0");

        [ComImport]
        [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(
                IntPtr pbc,
                ref Guid bhid,
                ref Guid riid,
                [MarshalAs(UnmanagedType.IUnknown)] out object ppv);

            void GetParent([MarshalAs(UnmanagedType.IUnknown)] out object ppsi);

            void GetDisplayName(uint sigdnName, out IntPtr ppszName);

            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);

            void Compare([MarshalAs(UnmanagedType.IUnknown)] object psi, uint hint, out int piOrder);
        }

        [ComImport]
        [Guid("E357FCCD-A995-4576-B01F-234630154E96")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IThumbnailProvider
        {
            void GetThumbnail(uint cx, out IntPtr hBitmap, out uint alphaType);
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
