using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorksAddinStudy;
using tools;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>装配体管件 STEP 批量导出（与命令 export_step_square_tube 一致）。</summary>
    public static class PipeStepExportService
    {
        public sealed class ExportOutcome
        {
            public int StepPartCount { get; set; }

            public string? ImportBomExcelPath { get; set; }

            public string? ImportBomError { get; set; }
        }

        /// <summary>按文件名含「方管」直接枚举装配体组件导出单个 STEP，并生成 #BatchImportNestPart 导入 BOM（不写零件自定义属性）。</summary>
        public static ExportOutcome ExportFromAssembly(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            bool materialPrepZeroOnly = false)
        {
            var outcome = new ExportOutcome();
            if (swApp == null || assemblyModel == null)
            {
                return outcome;
            }

            string assemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
            string? asmParentDir = Path.GetDirectoryName(assemblyPath);
            string assemblyBaseName = Path.GetFileNameWithoutExtension(assemblyPath);

            var asmDoc = (AssemblyDoc)assemblyModel;
            object[] compObjs = asmDoc.GetComponents(false) as object[] ?? Array.Empty<object>();
            IReadOnlyDictionary<string, int> prepQuantities = materialPrepZeroOnly
                ? asm2bom.LoadManualMaterialPrepQuantities()
                : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var pathToInfo = new Dictionary<string, (string PartName, int Qty)>(StringComparer.OrdinalIgnoreCase);
            foreach (object obj in compObjs)
            {
                if (!(obj is Component2 comp))
                {
                    continue;
                }

                string partPath = comp.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(partPath))
                {
                    continue;
                }

                string partName = Path.GetFileNameWithoutExtension(partPath);
                if (string.IsNullOrWhiteSpace(partName) || !partName.Contains("方管"))
                {
                    continue;
                }

                if (materialPrepZeroOnly
                    && prepQuantities.TryGetValue(asm2bom.NormalizeMaterialPrepPartName(partName), out int prepQuantity)
                    && prepQuantity != 0)
                {
                    continue;
                }

                string key = NormalizePartPathKey(partPath);
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                if (pathToInfo.TryGetValue(key, out var existing))
                {
                    pathToInfo[key] = (existing.PartName, existing.Qty + 1);
                }
                else
                {
                    pathToInfo[key] = (partName, 1);
                }
            }

            if (pathToInfo.Count == 0)
            {
                Debug.WriteLine("未找到名称含「方管」的零件，无需导出。");
                return outcome;
            }

            // 导出前清空方管文件夹中的旧 STEP 文件，以免有旧图残留
            if (!string.IsNullOrWhiteSpace(asmParentDir))
            {
                string squareTubeDir = Path.Combine(asmParentDir.Trim(), "方管");
                try
                {
                    if (Directory.Exists(squareTubeDir))
                    {
                        foreach (string oldFile in Directory.EnumerateFiles(squareTubeDir, "*.STEP", SearchOption.TopDirectoryOnly))
                        {
                            try { File.Delete(oldFile); }
                            catch (Exception delEx) { Debug.WriteLine($"清理旧 STEP 失败：{oldFile} — {delEx.Message}"); }
                        }
                        foreach (string oldFile in Directory.EnumerateFiles(squareTubeDir, "*.step", SearchOption.TopDirectoryOnly))
                        {
                            try { File.Delete(oldFile); }
                            catch (Exception delEx) { Debug.WriteLine($"清理旧 step 失败：{oldFile} — {delEx.Message}"); }
                        }
                        Debug.WriteLine($"已清空方管文件夹旧 STEP：{squareTubeDir}");
                    }
                }
                catch (Exception clearEx) { Debug.WriteLine($"清空方管文件夹失败：{clearEx.Message}"); }
            }

            asm2bom.ApplyWholeMachineProxySetScaleToPartPathNamedQuantities(swApp, assemblyModel, pathToInfo);

            var importRows = new List<pipe_step_batch_import_bom_excel.Row>();
            bool prevCommandInProgress = swApp.CommandInProgress;
            swApp.CommandInProgress = true;
            try
            {
                int processed = 0;
                int total = pathToInfo.Count;
                foreach (var kvp in pathToInfo)
                {
                    string partPath = kvp.Key;
                    string partName = kvp.Value.PartName;
                    processed++;
                    Console.WriteLine($"[{processed}/{total}] 导出方管 STEP: {partName}");

                    int openErrors = 0;
                    int openWarnings = 0;
                    ModelDoc2 partDoc = (ModelDoc2)swApp.OpenDoc6(
                        partPath,
                        (int)swDocumentTypes_e.swDocPART,
                        (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                        "",
                        ref openErrors,
                        ref openWarnings);
                    if (partDoc == null)
                    {
                        Console.WriteLine($"无法打开零件 {partName}，errors={openErrors}, warnings={openWarnings}");
                        continue;
                    }

                    try
                    {
                        int exported = one2step.run(partDoc, null, asmParentDir, swApp);
                        if (exported <= 0)
                        {
                            continue;
                        }

                        string? stepPath = one2step.GetExpectedStepOutputPath(partPath, null, asmParentDir);
                        if (string.IsNullOrWhiteSpace(stepPath))
                        {
                            continue;
                        }

                        importRows.Add(new pipe_step_batch_import_bom_excel.Row
                        {
                            StepFileName = Path.GetFileName(stepPath),
                            PartName = partName,
                            Quantity = kvp.Value.Qty,
                        });
                    }
                    finally
                    {
                        fast_document_close.CloseWithoutSave(swApp, partDoc, partPath);
                    }
                }

                outcome.StepPartCount = processed;
            }
            finally
            {
                swApp.CommandInProgress = prevCommandInProgress;
            }

            if (importRows.Count > 0 && !string.IsNullOrWhiteSpace(asmParentDir))
            {
                string squareTubeDir = Path.Combine(asmParentDir.Trim(), "方管");
                if (pipe_step_batch_import_bom_excel.TryWrite(
                        squareTubeDir,
                        assemblyBaseName,
                        importRows,
                        out string? excelPath,
                        out string? excelErr))
                {
                    outcome.ImportBomExcelPath = excelPath;
                }
                else
                {
                    outcome.ImportBomError = excelErr;
                }
            }

            Debug.WriteLine($"完成：已处理 {outcome.StepPartCount} 个方管。");
            return outcome;
        }

        /// <summary>对第一个可用零件跑一次（不限制名称），输出 Open/ClearThreadHole/SaveStep/Close 各阶段耗时，用于测试。</summary>
        public static string AnalyzeFirstPartTiming(SldWorks swApp, ModelDoc2 assemblyModel)
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== AnalyzeFirstPartTiming ===");
            if (swApp == null || assemblyModel == null)
            {
                sb.AppendLine("swApp 或 assemblyModel 为空");
                return sb.ToString();
            }

            string assemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
            string? asmParentDir = Path.GetDirectoryName(assemblyPath);
            var asmDoc = (AssemblyDoc)assemblyModel;
            object[] compObjs = asmDoc.GetComponents(false) as object[] ?? Array.Empty<object>();

            string? firstPath = null;
            string? firstName = null;
            foreach (object obj in compObjs)
            {
                if (!(obj is Component2 comp))
                {
                    continue;
                }

                string partPath = comp.GetPathName()?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(partPath))
                {
                    continue;
                }

                string partName = Path.GetFileNameWithoutExtension(partPath);
                string ext = Path.GetExtension(partPath);
                if (string.IsNullOrWhiteSpace(partName)
                    || !string.Equals(ext, ".sldprt", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                firstPath = NormalizePartPathKey(partPath);
                firstName = partName;
                break;
            }

            if (string.IsNullOrWhiteSpace(firstPath) || string.IsNullOrWhiteSpace(firstName))
            {
                sb.AppendLine("未找到可用的零件组件。");
                return sb.ToString();
            }

            sb.AppendLine($"目标零件: {firstName} ({firstPath})");

            int openErrors = 0;
            int openWarnings = 0;
            var openSw = Stopwatch.StartNew();
            ModelDoc2 partDoc = (ModelDoc2)swApp.OpenDoc6(
                firstPath,
                (int)swDocumentTypes_e.swDocPART,
                (int)swOpenDocOptions_e.swOpenDocOptions_Silent,
                "",
                ref openErrors,
                ref openWarnings);
            openSw.Stop();
            sb.AppendLine($"OpenDoc6: {openSw.ElapsedMilliseconds}ms, errors={openErrors}, warnings={openWarnings}");

            if (partDoc == null)
            {
                sb.AppendLine("打开零件失败。");
                return sb.ToString();
            }

            try
            {
                string? stepPath = one2step.GetExpectedStepOutputPath(firstPath, null, asmParentDir);
                if (string.IsNullOrWhiteSpace(stepPath))
                {
                    sb.AppendLine("无法解析 STEP 输出路径。");
                    return sb.ToString();
                }

                var clearSw = Stopwatch.StartNew();
                clear_thread_hole_near_countersink.Run(partDoc, firstName, "one2step");
                clearSw.Stop();
                sb.AppendLine($"clear_thread_hole: {clearSw.ElapsedMilliseconds}ms");

                var saveSw = Stopwatch.StartNew();
                int saveRc = one2step.SaveStepAsAp214(partDoc, stepPath, swApp);
                saveSw.Stop();
                sb.AppendLine($"SaveStepAsAp214: {saveSw.ElapsedMilliseconds}ms, rc={saveRc}");
            }
            finally
            {
                var closeSw = Stopwatch.StartNew();
                fast_document_close.CloseWithoutSave(swApp, partDoc, firstPath);
                closeSw.Stop();
                sb.AppendLine($"CloseWithoutSave: {closeSw.ElapsedMilliseconds}ms");
                Console.WriteLine(sb.ToString());
            }

            return sb.ToString();
        }

        private static Dictionary<string, string> BuildPartPathDisplayNameMap()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (BomPartExportInfo part in asm2bom.GetLastBomParts())
            {
                if (part == null || string.IsNullOrWhiteSpace(part.PartPath))
                {
                    continue;
                }

                if (!asm2bom.IsPipePartCategory(part.Category))
                {
                    continue;
                }

                string path = NormalizePartPathKey(part.PartPath);
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                string name = part.PartName?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(name))
                {
                    result[path] = name;
                }
            }

            return result;
        }

        private static Dictionary<string, int> BuildPipePartQuantityMapFromBom()
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (BomPartExportInfo part in asm2bom.GetLastBomParts())
            {
                if (part == null
                    || string.IsNullOrWhiteSpace(part.PartPath)
                    || !asm2bom.IsPipePartCategory(part.Category))
                {
                    continue;
                }

                string path = NormalizePartPathKey(part.PartPath);
                if (string.IsNullOrEmpty(path))
                {
                    continue;
                }

                result[path] = part.Quantity > 0 ? part.Quantity : 1;
            }

            return result;
        }

        private static string NormalizePartPathKey(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            try
            {
                return Path.GetFullPath(path.Trim());
            }
            catch
            {
                return path.Trim();
            }
        }
    }
}
