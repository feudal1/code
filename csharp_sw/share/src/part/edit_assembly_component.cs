using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools;

/// <summary>
/// 从装配体定位并编辑子零件（通过打开零件文件 + 进入编辑模式）。
/// </summary>
public static class EditAssemblyComponent
{
    public sealed class Result
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public string AssemblyPath { get; set; } = "";
        public string ComponentName { get; set; } = "";
        public string ComponentPath { get; set; } = "";
        public string ActiveDocPath { get; set; } = "";
    }

    /// <summary>
    /// 在装配体中按零件名称关键字定位子零件并进入其编辑模式。
    /// </summary>
    public static Result Run(
        SldWorks swApp,
        ModelDoc2 assemblyModel,
        string componentNameHint,
        bool enterEdit = true)
    {
        var result = new Result();

        if (swApp == null || assemblyModel == null)
        {
            result.Message = "SolidWorks 或装配体无效";
            return result;
        }

        if (assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
        {
            result.Message = "目标文档不是装配体";
            return result;
        }

        string asmPath = assemblyModel.GetPathName()?.Trim() ?? "";
        result.AssemblyPath = asmPath;

        // 保存当前活动文档
        string? prevActivePath = (swApp.ActiveDoc as ModelDoc2)?.GetPathName()?.Trim();

        try
        {
            var asmdoc = (AssemblyDoc)assemblyModel;
            object[] comps = (object[])asmdoc.GetComponents(false) ?? Array.Empty<object>();

            Component2? target = null;
            foreach (object obj in comps)
            {
                if (obj is not Component2 comp)
                    continue;

                string name = comp.Name?.Trim() ?? "";
                string path = comp.GetPathName()?.Trim() ?? "";
                string partName = Path.GetFileNameWithoutExtension(path).Trim();

                // 匹配：完整名、零件名（无后缀）、或包含关键字
                if (name.IndexOf(componentNameHint, StringComparison.OrdinalIgnoreCase) >= 0
                    || partName.IndexOf(componentNameHint, StringComparison.OrdinalIgnoreCase) >= 0
                    || path.IndexOf(componentNameHint, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    target = comp;
                    result.ComponentName = name;
                    result.ComponentPath = path;
                    break;
                }
            }

            if (target == null)
            {
                result.Message = $"装配体中未找到匹配「{componentNameHint}」的零件";
                return result;
            }

            if (enterEdit)
            {
                // 直接打开零件文件
                if (!File.Exists(result.ComponentPath))
                {
                    result.Message = $"零件文件不存在: {result.ComponentPath}";
                    return result;
                }

                int openErrors = 0, openWarnings = 0;
                var partDoc = swApp.OpenDoc6(
                    result.ComponentPath,
                    (int)swDocumentTypes_e.swDocPART,
                    (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                    string.Empty,
                    ref openErrors,
                    ref openWarnings) as ModelDoc2;

                if (partDoc == null)
                {
                    result.Message = $"打开零件失败: errors={openErrors}, warnings={openWarnings}";
                    return result;
                }

                result.ActiveDocPath = partDoc.GetPathName()?.Trim() ?? "";
                result.Success = true;
                result.Message = $"已打开「{result.ComponentName}」零件（{result.ActiveDocPath}）";
            }
            else
            {
                target.Select(true);
                result.ActiveDocPath = (swApp.ActiveDoc as ModelDoc2)?.GetPathName()?.Trim() ?? "";
                result.Success = true;
                result.Message = $"已选中「{result.ComponentName}」（{result.ComponentPath}）";
            }
        }
        catch (Exception ex)
        {
            result.Message = $"定位零件失败: {ex.Message}";
        }

        return result;
    }
}
