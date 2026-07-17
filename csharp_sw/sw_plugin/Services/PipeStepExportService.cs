using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SolidWorks.Interop.sldworks;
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

        /// <summary>按 BOM 类别「管件」各导出单个 STEP，并生成 #BatchImportNestPart 导入 BOM（数量写在 Excel C 列）。</summary>
        public static ExportOutcome ExportFromAssembly(SldWorks swApp, ModelDoc2 assemblyModel)
        {
            var outcome = new ExportOutcome();
            if (swApp == null || assemblyModel == null)
            {
                return outcome;
            }

            string assemblyPath = assemblyModel.GetPathName()?.Trim() ?? string.Empty;
            string? asmParentDir = Path.GetDirectoryName(assemblyPath);
            string assemblyBaseName = Path.GetFileNameWithoutExtension(assemblyPath);
            List<BomPartExportInfo> cachedBomParts = asm2bom.GetLastBomParts();
            bool bomNeedsRefresh = !asm2bom.HasBomPartListForAssembly(assemblyModel)
                || (cachedBomParts.Count > 0
                    && cachedBomParts.TrueForAll(p => p == null || string.IsNullOrWhiteSpace(p.Category)));
            if (bomNeedsRefresh)
            {
                int bomResult = asm2bom.run(swApp, assemblyModel, "零件", false).GetAwaiter().GetResult();
                if (bomResult != 0)
                {
                    outcome.ImportBomError = "无法从 BOM 表建立方管 STEP 零件清单。";
                    return outcome;
                }
            }

            Dictionary<string, int> pathToQuantity = BuildPipePartQuantityMapFromBom();
            Dictionary<string, string> pathToPartName = BuildPartPathDisplayNameMap();
            var importRows = new List<pipe_step_batch_import_bom_excel.Row>();

            string[]? processed = asm2do.run(
                swApp,
                assemblyModel,
                (model, app) =>
                {
                    CommandCancelManager.ThrowIfCancellationRequested();
                    string partPath = NormalizePartPathKey(model.GetPathName());
                    int quantity = 1;
                    if (!string.IsNullOrEmpty(partPath)
                        && pathToQuantity.TryGetValue(partPath, out int qty)
                        && qty > 0)
                    {
                        quantity = qty;
                    }

                    int exported = one2step.run(model, null, asmParentDir, app);
                    if (exported <= 0 || string.IsNullOrEmpty(partPath))
                    {
                        return exported;
                    }

                    string? stepPath = one2step.GetExpectedStepOutputPath(partPath, null, asmParentDir);
                    if (string.IsNullOrWhiteSpace(stepPath))
                    {
                        return exported;
                    }

                    string partName = pathToPartName.TryGetValue(partPath, out string? bomName) && !string.IsNullOrWhiteSpace(bomName)
                        ? bomName
                        : Path.GetFileNameWithoutExtension(partPath);

                    importRows.Add(new pipe_step_batch_import_bom_excel.Row
                    {
                        StepFileName = Path.GetFileName(stepPath),
                        PartName = partName,
                        Quantity = quantity,
                    });

                    return exported;
                },
                pipePartsOnly: true);

            if (processed == null)
            {
                Debug.WriteLine("PipeStepExportService: asm2do 返回 null");
                return outcome;
            }

            outcome.StepPartCount = processed.Length;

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

            return outcome;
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
