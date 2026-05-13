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
    [Guid("D9C5D3A4-3B9F-4ACF-BC19-6D77D39C47CD"), ComVisible(true)]
    [SwAddin(
    Description = "SolidWorksAddinStudy description",
    Title = "SolidWorksAddinStudy",
    LoadAtStartup = true
    )]
    public partial class AddinStudy : ISwAddin
    {
        
        private static SldWorks? swApp;
        private static int addinCookieID;
        private static bool consoleOpened = false;
        private static ConsoleOutputForm? consoleForm;
        private static System.Threading.SynchronizationContext? mainSynchronizationContext;
        private static EscCancelMessageFilter? escCancelMessageFilter;
        
        /// <summary>隐藏宿主窗体：承载原任务窗格控件，不在 SolidWorks 中显示任务窗格；由 TS 等通过本机 HTTP 命令桥调用。</summary>
        private static Form? pluginControlHostForm;
        private static PartStatusControl? partStatusTaskPaneControl;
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
            swApp = (SldWorks)ThisSW;
            // SW 在非 WinForms Application.Run 宿主下加载插件时 Current 常为 null，
            // 导致命令桥 BOM 刷新等无法 marshal 回 STA 线程；显式安装 UI 上下文。
            if (SynchronizationContext.Current == null)
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            }

            mainSynchronizationContext = SynchronizationContext.Current;
            addinCookieID = Cookie;
            swApp.SetAddinCallbackInfo(0, this, addinCookieID);
            swApp.DocumentLoadNotify2 += OnDocumentLoadNotify2;

            Debug.WriteLine("插件已加载...");
            
            // 初始化全局 SolidWorks 上下文
            var swModel = (ModelDoc2)swApp.ActiveDoc;
   
            
            // 初始化命令注册表
            InitializeCommandRegistry();

            // 不在 SW 内注册工具栏/命令标签/右键菜单；命令由 TS/Electron 经本机 HTTP 桥调用。
            ShowWelcomeImage();
            
            // 初始化任务窗格
            InitializeTaskPane();

            if (escCancelMessageFilter == null)
            {
                escCancelMessageFilter = new EscCancelMessageFilter(swApp);
                Application.AddMessageFilter(escCancelMessageFilter);
            }

            StartCommandBridgeServer();
            PluginRuntimeLog.EnsureConsoleMirroring();

            MotherAssemblyContext.SeedFromActiveDocument(swApp);

            return true;
        }

        private int OnDocumentLoadNotify2(string docTitle, string docPath)
        {
            MotherAssemblyContext.RecordFromDocumentLoadNotify(swApp, docTitle, docPath);
            return 0;
        }
/// <summary>
        /// 获取程序集构建时间
        /// </summary>
        private DateTime GetBuildTime()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            string filePath = assembly.Location;
            return new FileInfo(filePath).LastWriteTime;
        }
        
        private void ShowWelcomeImage()
        {
            try
        {
              string pluginDir = Path.GetDirectoryName(typeof(AddinStudy).Assembly.Location);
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
                string versionText = $"版本: {buildTime:yyyy-MM-dd HH:mm}";
                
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
                    Text = "清空所有工程文件？ (5)",
                    DialogResult = DialogResult.OK,
                    Location = new Point((form.Width - 200) / 2, form.Height - 80),
                    Size = new Size(200, 30)
                };
                
                form.Controls.Add(pictureBox);
             
                form.Controls.Add(okButton);
                form.AcceptButton = okButton;
                      System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer
                {
                    Interval = 1000
                };
                int countdown = 5;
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
            if (swApp != null)
            {
                try
                {
                    swApp.DocumentLoadNotify2 -= OnDocumentLoadNotify2;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"DisconnectFromSW 取消 DocumentLoadNotify2: {ex.Message}");
                }
            }

            StopCommandBridgeServer();

            // 清理任务窗格
            CleanupTaskPane();
            if (escCancelMessageFilter != null)
            {
                Application.RemoveMessageFilter(escCancelMessageFilter);
                escCancelMessageFilter = null;
            }
        
        
            return true;
        }


        /// <summary>
        /// 决定此命令在该环境下是否可用
        /// </summary>
        public int EnableFunction(string data)
        {
            return 1;
        }

       


  

 #region SolidWorks Registration
 
        [ComRegisterFunctionAttribute]
        public static void RegisterFunction(Type t)
        {
            #region Get Custom Attribute: SwAddinAttribute
 
            SwAddinAttribute SWattr = null;
            Type type = typeof(AddinStudy );
 
            foreach (System.Attribute attr in type.GetCustomAttributes(false))
            {
                if (attr is SwAddinAttribute)
                {
                    SWattr = attr as SwAddinAttribute;
                    break;
                }
            }
 
            #endregion Get Custom Attribute: SwAddinAttribute
 
            try
            {
                Microsoft.Win32.RegistryKey hklm = Microsoft.Win32.Registry.LocalMachine;
                Microsoft.Win32.RegistryKey hkcu = Microsoft.Win32.Registry.CurrentUser;
 
                string keyname = "SOFTWARE\\SolidWorks\\Addins\\{" + t.GUID.ToString() + "}";
                Microsoft.Win32.RegistryKey addinkey = hklm.CreateSubKey(keyname);
                addinkey.SetValue(null, 0);
 
                addinkey.SetValue("Description", SWattr.Description);
                addinkey.SetValue("Title", SWattr.Title);
 
                keyname = "Software\\SolidWorks\\AddInsStartup\\{" + t.GUID.ToString() + "}";
                addinkey = hkcu.CreateSubKey(keyname);
                addinkey.SetValue(null, Convert.ToInt32(SWattr.LoadAtStartup), Microsoft.Win32.RegistryValueKind.DWord);
            }
            catch (System.NullReferenceException nl)
            {
                Debug.WriteLine("There was a problem registering this dll: SWattr is null. \n\"" + nl.Message + "\"");
                
            }
            catch (System.Exception e)
            {
                Debug.WriteLine(e.Message);
 
            }
        }
 
        [ComUnregisterFunctionAttribute]
        public static void UnregisterFunction(Type t)
        {
            try
            {
                Microsoft.Win32.RegistryKey hklm = Microsoft.Win32.Registry.LocalMachine;
                Microsoft.Win32.RegistryKey hkcu = Microsoft.Win32.Registry.CurrentUser;
 
                string keyname = "SOFTWARE\\SolidWorks\\Addins\\{" + t.GUID.ToString() + "}";
                hklm.DeleteSubKey(keyname);
 
                keyname = "Software\\SolidWorks\\AddInsStartup\\{" + t.GUID.ToString() + "}";
                hkcu.DeleteSubKey(keyname);
            }
            catch (System.NullReferenceException nl)
            {
                Debug.WriteLine("There was a problem unregistering this dll: " + nl.Message);
                
            }
            catch (System.Exception e)
            {
                Debug.WriteLine("There was a problem unregistering this dll: " + e.Message);
                
            }
        }
 
        #endregion SolidWorks Registration

        /// <summary>
        /// 初始化远程 UI 宿主：创建原任务窗格控件但不挂到 SolidWorks 任务窗格（界面在 TS / Electron 侧）。
        /// </summary>
        private void InitializeTaskPane()
        {
            try
            {
                if (swApp == null) return;

                CleanupTaskPane();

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

                var stack = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
                partStatusTaskPaneControl = new PartStatusControl(swApp)
                {
                    Dock = DockStyle.Top,
                    Height = 420,
                };
                equationModelTaskPaneControl = new EquationModelTaskPaneControl
                {
                    Dock = DockStyle.Top,
                    Height = 420,
                };
                stack.Controls.Add(equationModelTaskPaneControl);
                stack.Controls.Add(partStatusTaskPaneControl);
                pluginControlHostForm.Controls.Add(stack);

                pluginControlHostForm.CreateControl();
                partStatusTaskPaneControl.CreateControl();
                equationModelTaskPaneControl.CreateControl();

                Debug.WriteLine("远程 UI 宿主已创建（无 SW 任务窗格，供命名管道调用）");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"初始化远程 UI 宿主失败: {ex.Message}");
            }
        }

        private void CleanupTaskPane()
        {
            try
            {
                if (partStatusTaskPaneControl != null)
                {
                    partStatusTaskPaneControl.Dispose();
                    partStatusTaskPaneControl = null;
                }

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
                Debug.WriteLine($"清理远程 UI 宿主失败: {ex.Message}");
            }
        }
        
        /// <summary>
        /// 零件状态控件（无 SW 任务窗格时仍可用于远程逻辑）。
        /// </summary>
        public static PartStatusControl? GetTaskPaneControl()
        {
            return partStatusTaskPaneControl;
        }

        /// <summary>任务窗格已迁移至 TS；不再提供 SW 侧聚焦。</summary>
        public static bool FocusPartStatusTaskPane()
        {
            return false;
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
        
}}

