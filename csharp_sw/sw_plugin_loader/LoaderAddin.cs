using Microsoft.Win32;
using SolidWorks.Interop.swpublished;
using SolidWorksTools;
using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SolidWorksAddinStudy.Loader
{
    /// <summary>
    /// SolidWorks 注册的 COM 壳插件：固定 GUID，业务逻辑在 core/sw_plugin.dll 中 LoadFrom 加载。
    /// </summary>
    [Guid("D9C5D3A4-3B9F-4ACF-BC19-6D77D39C47CD"), ComVisible(true)]
    [SwAddin(
        Description = "SolidWorksAddinStudy loader (hot-reload host)",
        Title = "SolidWorksAddinStudy",
        LoadAtStartup = true)]
    public sealed class LoaderAddin : ISwAddin
    {
        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            try
            {
                PluginHostController.Instance.AttachSolidWorks(ThisSW, Cookie);
                // 在 SW 主线程创建 UI 同步控件，供 FSW 热重载切回主线程（任务窗格 HWND 安全）。
                PluginHostController.Instance.EnsureUiSyncControl();
                PluginHostController.Instance.StartReloadWatcher();

                if (!PluginHostController.Instance.ConnectCore(out string message))
                {
                    Debug.WriteLine($"[Loader] 首次加载业务插件失败: {message}");
                    System.Windows.Forms.MessageBox.Show(
                        message + Environment.NewLine + Environment.NewLine
                        + "请确认已编译 sw_plugin 且 core 目录存在 sw_plugin.dll。",
                        "SolidWorksAddinStudy Loader",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Warning);
                    return false;
                }

                Debug.WriteLine($"[Loader] {message}");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Loader] ConnectToSW 异常: {ex.Message}");
                return false;
            }
        }

        public bool DisconnectFromSW()
        {
            try
            {
                PluginHostController.Instance.DisconnectCore(out _);
                PluginHostController.Instance.Dispose();
                Debug.WriteLine("[Loader] 已卸载业务插件");
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Loader] DisconnectFromSW 异常: {ex.Message}");
                return false;
            }
        }

        public int EnableFunction(string data)
        {
            return 1;
        }

        #region SolidWorks Registration

        [ComRegisterFunction]
        public static void RegisterFunction(Type t)
        {
            SwAddinAttribute? swAttr = null;
            foreach (Attribute attr in typeof(LoaderAddin).GetCustomAttributes(false))
            {
                if (attr is SwAddinAttribute a)
                {
                    swAttr = a;
                    break;
                }
            }

            try
            {
                RegistryKey hklm = Registry.LocalMachine;
                RegistryKey hkcu = Registry.CurrentUser;

                string keyname = "SOFTWARE\\SolidWorks\\Addins\\{" + t.GUID.ToString() + "}";
                RegistryKey addinkey = hklm.CreateSubKey(keyname);
                addinkey.SetValue(null, 0);
                addinkey.SetValue("Description", swAttr?.Description ?? "SolidWorksAddinStudy loader");
                addinkey.SetValue("Title", swAttr?.Title ?? "SolidWorksAddinStudy");

                keyname = "Software\\SolidWorks\\AddInsStartup\\{" + t.GUID.ToString() + "}";
                addinkey = hkcu.CreateSubKey(keyname);
                addinkey.SetValue(null, Convert.ToInt32(swAttr?.LoadAtStartup ?? true), RegistryValueKind.DWord);
            }
            catch (Exception e)
            {
                Debug.WriteLine($"Loader RegAsm 注册失败: {e.Message}");
            }
        }

        [ComUnregisterFunction]
        public static void UnregisterFunction(Type t)
        {
            try
            {
                RegistryKey hklm = Registry.LocalMachine;
                RegistryKey hkcu = Registry.CurrentUser;

                string keyname = "SOFTWARE\\SolidWorks\\Addins\\{" + t.GUID.ToString() + "}";
                hklm.DeleteSubKey(keyname, throwOnMissingSubKey: false);

                keyname = "Software\\SolidWorks\\AddInsStartup\\{" + t.GUID.ToString() + "}";
                hkcu.DeleteSubKey(keyname, throwOnMissingSubKey: false);
            }
            catch (Exception e)
            {
                Debug.WriteLine($"Loader RegAsm 反注册失败: {e.Message}");
            }
        }

        #endregion
    }
}
