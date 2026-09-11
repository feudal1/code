using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;
using SolidWorksTools;
using System;
using System.IO;
using System.Runtime.InteropServices;
using tools;
using System.Diagnostics;
using SolidWorks.Interop.swconst;
using SolidWorksAddinStudy.Services;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SolidWorksAddinStudy
{
    /// <summary>业务插件入口（由 sw_plugin_loader Load(byte[]) 加载，不再单独 RegAsm 注册）。</summary>
    public partial class AddinStudy : ISwAddin
    {
        /// <summary>当前 core slot 目录；Load(byte[]) 后 Assembly.Location 为空，由 Loader 注入。</summary>
        public static string? PluginRootDirectory { get; set; }

        /// <summary>本实例 Connect 时的 slot 目录；热重载检测须用实例值，勿读 static PluginRootDirectory（新 core 会覆盖）。</summary>
        internal string InstanceSlotDirectory { get; private set; } = "";

        /// <summary>当前已连接 core 实例（热重载后由新 slot 的 ConnectToSW 更新）。</summary>
        public static AddinStudy? Current { get; private set; }

        private static SldWorks? swApp;
        private static int addinCookieID;
        private static bool consoleOpened = false;
        private static ConsoleOutputForm? consoleForm;
        private static System.Threading.SynchronizationContext? mainSynchronizationContext;
        private static EscCancelMessageFilter? escCancelMessageFilter;
        private static bool pluginAssemblyResolveRegistered;

        /// <summary>NPOI 等依赖须从插件目录加载；SW 宿主常忽略 dll.config，导致找不到 Unsafe 4.0.4.1。</summary>
        private static void EnsurePluginAssemblyResolve()
        {
            if (pluginAssemblyResolveRegistered)
            {
                return;
            }

            pluginAssemblyResolveRegistered = true;
            AppDomain.CurrentDomain.AssemblyResolve += OnPluginAssemblyResolve;
        }

        private static Assembly? OnPluginAssemblyResolve(object? sender, ResolveEventArgs args)
        {
            try
            {
                var requested = new AssemblyName(args.Name);
                string? simpleName = requested.Name;
                if (string.IsNullOrEmpty(simpleName))
                {
                    return null;
                }

                string? pluginDir = GetPluginDirectory();
                if (string.IsNullOrEmpty(pluginDir))
                {
                    return null;
                }

                string dllPath = Path.Combine(pluginDir, simpleName + ".dll");
                if (!File.Exists(dllPath))
                {
                    return null;
                }

                Debug.WriteLine($"AssemblyResolve: {simpleName} <- {dllPath}");
                return Assembly.LoadFrom(dllPath);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AssemblyResolve 失败 ({args.Name}): {ex.Message}");
                return null;
            }
        }

        /// <summary>隐藏宿主窗体：承载机型方程式等 WinForms 控件（界面在 Electron）；由本机 HTTP 命令桥调用。</summary>
        private static Form? pluginControlHostForm;
        private static EquationModelTaskPaneControl? equationModelTaskPaneControl;

        /// <summary>最近一次「导出选中子装配体为 SLDPRT」成功后的文件完整路径。</summary>
        public static string? LastExportedSubAsmSldprtPath { get; set; }

        /// <summary>
        /// 原「实时输出」WinForms 窗体会阻塞 SOLIDWORKS 主线程；现仅挂载 Console 到 AppData 日志，由 TS「插件日志」页查看。
        /// </summary>
        public static void ShowOutputWindow()
        {
            PluginRuntimeLog.EnsureConsoleMirroring();
        }

        /// <summary>
        /// 已无独立输出窗；保留方法以免旧调用编译失败。
        /// </summary>
        public static void CloseOutputWindow()
        {
            if (consoleForm != null && !consoleForm.IsDisposed)
            {
                try
                {
                    consoleForm.StopIntercept();
                    consoleForm.Close();
                }
                catch
                {
                    // ignore
                }

                consoleForm = null;
            }
        }

        [DllImport("kernel32.dll")]
        private static extern bool AllocConsole();

        [DllImport("kernel32.dll")]
        private static extern bool FreeConsole();
        
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();
        
        [DllImport("user32.dll")]
        private static extern IntPtr GetSystemMenu(IntPtr hWnd, bool bRevert);
        
        [DllImport("user32.dll")]
        private static extern bool RemoveMenu(IntPtr hMenu, uint uPosition, uint uFlags);
        
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        
        private const int SW_HIDE = 0;
        private const int SW_SHOW = 5;
        private const uint SC_CLOSE = 0xF060;
        private const uint MF_BYCOMMAND = 0x00000000;

        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            EnsurePluginAssemblyResolve();
            tools.asm2bom.EnsureNpoiRuntimeDependenciesForSolidWorksHost();
            swApp = (SldWorks)ThisSW;
            addinCookieID = Cookie;
            Current = this;
            string slotAtConnect = PluginRootDirectory ?? "";
            if (string.IsNullOrWhiteSpace(slotAtConnect))
            {
                string? loc = typeof(AddinStudy).Assembly.Location;
                if (!string.IsNullOrWhiteSpace(loc))
                {
                    slotAtConnect = Path.GetDirectoryName(loc) ?? "";
                }
            }

            InstanceSlotDirectory = slotAtConnect;
            PluginHotReload.RegisterCoreSlot(typeof(AddinStudy).Assembly, InstanceSlotDirectory);
            swApp.SetAddinCallbackInfo(0, this, addinCookieID);

            Debug.WriteLine("插件已加载...");
            
            // 初始化全局 SolidWorks 上下文
            var swModel = (ModelDoc2)swApp.ActiveDoc;
   
            
            // 初始化命令注册表
            InitializeCommandRegistry();

            // 实体右键菜单在 SW 图形区注册（AddMenuPopupItem3，@ 子菜单折叠）。
            PopupMenuInitialize();
            // 清掉旧版 AddMenuItem2「插件」残留。
            TopMenuCleanup();
            // Ribbon「插件工具」单按钮 → 打开命令筛选弹窗。
            AddCommandMgr();

            // 热重载时跳过欢迎框，避免 Connect/DeleteView 栈内 ShowDialog 再入。
            if (!PluginHotReload.ConsumeSkipWelcomeOnce())
            {
                ShowWelcomeImage();
            }

            // 热重载后 SW 主线程上的 Current 可能仍指向已 Dispose 的旧宿主窗体，Send 会报「目标线程不再存在」。
            // 先清掉旧上下文，CreateControl 后再捕获新窗体安装的上下文。
            SynchronizationContext.SetSynchronizationContext(null);
            InitializePluginControlHost();

            mainSynchronizationContext = SynchronizationContext.Current;
            if (mainSynchronizationContext == null)
            {
                mainSynchronizationContext = new WindowsFormsSynchronizationContext();
                SynchronizationContext.SetSynchronizationContext(mainSynchronizationContext);
            }

            EscCancelKeyboardHook.Install(swApp);
            if (escCancelMessageFilter == null)
            {
                escCancelMessageFilter = new EscCancelMessageFilter(swApp);
                Application.AddMessageFilter(escCancelMessageFilter);
            }

            CommandCancelProbe.IsCancelRequested = () => CommandCancelManager.IsCancelRequested;
            CommandCancelProbe.ResetCancelRequested = CommandCancelManager.Reset;
            CommandCancelProbe.PollEscapeIfListening = CommandCancelManager.PollEscapeIfListening;

            StartCommandBridgeServer();
            PluginRuntimeLog.EnsureConsoleMirroring();

            return true;
        }
        /// <summary>本实例实际运行的 slot 目录（依赖解析、stale 检测）。</summary>
        private static string? GetPluginDirectory()
        {
            if (Current != null && !string.IsNullOrWhiteSpace(Current.InstanceSlotDirectory))
            {
                return Current.InstanceSlotDirectory;
            }

            if (!string.IsNullOrWhiteSpace(PluginRootDirectory))
            {
                return PluginRootDirectory;
            }

            string? location = typeof(AddinStudy).Assembly.Location;
            if (!string.IsNullOrWhiteSpace(location))
            {
                return Path.GetDirectoryName(location);
            }

            return null;
        }

        /// <summary>展示用目录：优先 core/active.txt 指向的最新 slot。</summary>
        private static string? GetDisplayPluginDirectory()
        {
            if (PluginHotReload.TryGetActiveSlotDirectory(out string activeDir))
            {
                return activeDir;
            }

            return GetPluginDirectory();
        }

        /// <summary>获取 active slot 中 sw_plugin.dll 的磁盘写入时间（欢迎页标题）。</summary>
        private static DateTime GetBuildTime()
        {
            string? pluginDir = GetDisplayPluginDirectory();
            if (!string.IsNullOrEmpty(pluginDir))
            {
                string dllPath = Path.Combine(pluginDir, "sw_plugin.dll");
                if (File.Exists(dllPath))
                {
                    return File.GetLastWriteTime(dllPath);
                }
            }

            string filePath = typeof(AddinStudy).Assembly.Location;
            if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
            {
                return new FileInfo(filePath).LastWriteTime;
            }

            return DateTime.Now;
        }
        
        private void ShowWelcomeImage()
        {
            try
        {
              string? pluginDir = GetDisplayPluginDirectory();
            if (string.IsNullOrEmpty(pluginDir))
            {
                System.Windows.Forms.MessageBox.Show("无法解析插件目录（active slot / PluginRootDirectory / Assembly.Location 均为空）");
                return;
            }
            string imagePath = Path.Combine(pluginDir, "welcome.png");
                if (!File.Exists(imagePath))
            {
                    System.Windows.Forms.MessageBox.Show($"图片文件不存在：{imagePath}");
                return;
                }
              

                using (Image img = Image.FromFile(imagePath))
            {
                // 获取构建时间
                DateTime buildTime = GetBuildTime();
                string versionText = $" {buildTime:dd HH:mm:ss}";
                
                Form form = new Form
                {
                    Text = versionText,
                    Size = new Size(img.Width + 40, img.Height + 90),
                    StartPosition = FormStartPosition.CenterScreen,
                    TopMost = true,
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    MaximizeBox = false,
                    MinimizeBox = false,
               
                };
                
                PictureBox pictureBox = new PictureBox
                {
                    Image = img,
                    SizeMode = PictureBoxSizeMode.AutoSize,
                    Location = new Point(10, 0)
                };
                
             
          
                
                Button okButton = new Button
                {
                    Text = "清空所有工程文件？ (1)",
                    DialogResult = DialogResult.OK,
                    Location = new Point((form.Width - 200) / 2, form.Height - 80),
                    Size = new Size(200, 30)
                };
                
                form.Controls.Add(pictureBox);
             
                form.Controls.Add(okButton);
                form.AcceptButton = okButton;
                      System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer
                {
                    Interval = 500
                };
                int countdown = 1;
                timer.Tick += (s, e) =>
                {
                    countdown--;
                    if (countdown <= 0)
                    {
                        timer.Stop();
                        form.Close();
                    }
                    else
                    {
                        okButton.Text = $"清空所有工程文件？  ({countdown})";
                    }
                };
                timer.Start();
                form.ShowDialog();
            }
        }
        catch (Exception ex)
        {
                System.Windows.Forms.MessageBox.Show($"显示图片失败：{ex.Message}");
        }
    }
        public bool DisconnectFromSW()
        {
            Debug.WriteLine("插件已卸载");

            if (Current == this)
            {
                Current = null;
            }

            StopCommandBridgeServer();
            PopupMenuCleanup();
            TopMenuCleanup();
            CleanupPluginCommandsTaskPane();
            RemovePluginToolsCommandMgr();

            CleanupPluginControlHost();
            EscCancelKeyboardHook.Uninstall();
            if (escCancelMessageFilter != null)
            {
                Application.RemoveMessageFilter(escCancelMessageFilter);
                escCancelMessageFilter = null;
            }

            mainSynchronizationContext = null;

            return true;
        }


        public int EnableFunction(string data)
        {
            return 1;
        }

        /// <summary>
        /// 初始化隐藏宿主：创建命令桥所需的 WinForms 控件（不挂 SolidWorks 任务窗格）。
        /// </summary>
        private void InitializePluginControlHost()
        {
            try
            {
                if (swApp == null) return;

                CleanupPluginControlHost();

                MachineProjectContext.LoadFromDisk();
                WorkProjectContext.LoadFromDisk();

                pluginControlHostForm = new Form
                {
                    ShowInTaskbar = false,
                    FormBorderStyle = FormBorderStyle.None,
                    Size = new Size(800, 600),
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-12000, -12000),
                    Opacity = 0,
                    Enabled = false,
                };

                equationModelTaskPaneControl = new EquationModelTaskPaneControl
                {
                    Dock = DockStyle.Fill,
                };
                pluginControlHostForm.Controls.Add(equationModelTaskPaneControl);

                pluginControlHostForm.CreateControl();
                // Hidden Forms may not create an HWND in CreateControl(). Without one,
                // InvokeRequired can return false on HTTP workers, sending SW API calls
                // to the wrong thread. Force the handle here on the SW connection thread.
                _ = pluginControlHostForm.Handle;
                equationModelTaskPaneControl.CreateControl();

                Debug.WriteLine("插件控件宿主已创建（供 HTTP 命令桥调用）");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"初始化插件控件宿主失败: {ex.Message}");
            }
        }

        private void CleanupPluginControlHost()
        {
            try
            {
                if (equationModelTaskPaneControl != null)
                {
                    equationModelTaskPaneControl.Dispose();
                    equationModelTaskPaneControl = null;
                }

                if (pluginControlHostForm != null)
                {
                    pluginControlHostForm.Dispose();
                    pluginControlHostForm = null;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"清理插件控件宿主失败: {ex.Message}");
            }
        }

        public static EquationModelTaskPaneControl? GetEquationModelTaskPaneControl()
        {
            return equationModelTaskPaneControl;
        }

        public static SldWorks? GetSwApp()
        {
            return swApp;
        }

        public static System.Threading.SynchronizationContext? GetMainSynchronizationContext()
        {
            return mainSynchronizationContext;
        }
        
    }
}
