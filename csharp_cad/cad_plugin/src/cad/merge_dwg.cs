using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Interop;
using System;
using System.IO;

namespace cad_tools
{
    public class merge_dwg
    {
        /// <summary>
        /// 将源 DWG 模型空间实体插入目标图（非外部参照），返回占用区域右上角 [maxX, maxY]。
        /// </summary>
        static public double[]? run(string sourcePath, double x, double y, bool isDim, AcadDocument? targetDoc = null)
        {
            if (sourcePath.Contains(".dwl2") || sourcePath.Contains(".dwl"))
            {
                return null;
            }

            if (!File.Exists(sourcePath))
            {
                Console.WriteLine($"错误：源文件不存在：{sourcePath}");
                return null;
            }

            AcadApplication? acadApp = CadConnect.GetOrCreateInstance();
            if (acadApp == null)
            {
                Console.WriteLine("错误：无法连接到 AutoCAD 应用程序。");
                return null;
            }

            AcadDocument? acadDoc = targetDoc ?? draw_divider.GetMergeCanvas(acadApp);
            if (acadDoc == null)
            {
                acadDoc = draw_divider.EnsureMergeCanvas(acadApp);
            }
            if (acadDoc == null)
            {
                Console.WriteLine("错误：没有活动的 AutoCAD 文档。");
                return null;
            }

            Document? destDoc = FindManagedDocument(acadDoc);
            if (destDoc == null)
            {
                Console.WriteLine("错误：无法获取合并目标 .NET 文档。");
                return null;
            }

            try
            {
                using DocumentLock docLock = destDoc.LockDocument();
                Database destDb = destDoc.Database;

                using Database sourceDb = new Database(false, true);
                sourceDb.ReadDwgFile(sourcePath, FileShare.Read, true, null);

                if (!TryGetModelSpaceExtents(sourceDb, out Extents3d sourceExtents))
                {
                    Console.WriteLine($"警告：无法获取源图边界，仍尝试插入：{sourcePath}");
                    destDb.Insert(Matrix3d.Displacement(new Vector3d(x, y, 0)), sourceDb, true);
                    Console.WriteLine($"已插入（无边界）：{Path.GetFileName(sourcePath)} @ ({x:F2}, {y:F2})");
                    return new double[] { x, y };
                }

                double offsetX = -sourceExtents.MinPoint.X;
                double offsetY = -sourceExtents.MinPoint.Y;
                Matrix3d xform = Matrix3d.Displacement(new Vector3d(offsetX + x, offsetY + y, 0));

                destDb.Insert(xform, sourceDb, true);

                double relativeMaxX = sourceExtents.MaxPoint.X - sourceExtents.MinPoint.X + x;
                double relativeMaxY = sourceExtents.MaxPoint.Y - sourceExtents.MinPoint.Y + y;

                Console.WriteLine($"已插入：{Path.GetFileName(sourcePath)} @ ({x:F2}, {y:F2})");
                Console.WriteLine($"  源边界：({sourceExtents.MinPoint.X:F2}, {sourceExtents.MinPoint.Y:F2}) → ({sourceExtents.MaxPoint.X:F2}, {sourceExtents.MaxPoint.Y:F2})");
                Console.WriteLine($"  占用右上角：({relativeMaxX:F2}, {relativeMaxY:F2})");

                return new double[] { relativeMaxX, relativeMaxY };
            }
            catch (Exception ex)
            {
                Console.WriteLine($"插入失败：{ex.Message}, {sourcePath}");
                if (ex.InnerException != null)
                {
                    Console.WriteLine($"内部异常：{ex.InnerException.Message}");
                }
            }

            return null;
        }

        private static Document? FindManagedDocument(AcadDocument? acadDoc)
        {
            DocumentCollection docs = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager;
            if (acadDoc == null)
            {
                return docs.MdiActiveDocument;
            }

            try
            {
                string comName = acadDoc.Name ?? string.Empty;
                foreach (Document doc in docs)
                {
                    if (string.Equals(doc.Name, comName, StringComparison.OrdinalIgnoreCase))
                    {
                        return doc;
                    }
                }

                string comFull = acadDoc.FullName ?? string.Empty;
                if (!string.IsNullOrEmpty(comFull))
                {
                    foreach (Document doc in docs)
                    {
                        if (string.Equals(doc.Name, comFull, StringComparison.OrdinalIgnoreCase))
                        {
                            return doc;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"匹配 .NET 文档失败：{ex.Message}");
            }

            return docs.MdiActiveDocument;
        }

        private static bool TryGetModelSpaceExtents(Database db, out Extents3d extents)
        {
            extents = new Extents3d();
            bool hasExtents = false;

            using Transaction tr = db.TransactionManager.StartTransaction();
            BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

            foreach (ObjectId id in ms)
            {
                if (!id.IsValid || id.IsErased)
                {
                    continue;
                }

                Entity ent = (Entity)tr.GetObject(id, OpenMode.ForRead);
                try
                {
                    Extents3d entExt = ent.GeometricExtents;
                    if (!hasExtents)
                    {
                        extents = entExt;
                        hasExtents = true;
                    }
                    else
                    {
                        extents.AddExtents(entExt);
                    }
                }
                catch
                {
                    // 部分实体无几何边界（如空块参照等）
                }
            }

            tr.Commit();
            return hasExtents;
        }
    }
}
