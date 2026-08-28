using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 把已配合的零件（如短链条）按当前视图向右，复制到相邻同型号零件上并重建同样的配合。
    /// </summary>
    public static class CopyMatedComponentAdjacentService
    {
        public sealed class Result
        {
            public bool Success { get; set; }
            public string Message { get; set; } = "";
            public string SourceComponentName { get; set; } = "";
            public string InsertedComponentName { get; set; } = "";
            public string AdjacentComponentName { get; set; } = "";
            public List<string> MateResults { get; set; } = new List<string>();
        }

        private sealed class SourceMate
        {
            public string Name { get; set; } = "";
            public int MateType { get; set; }
            public int Alignment { get; set; }
            public bool Flipped { get; set; }
            public List<(Component2 Comp, object Reference)> Entities { get; set; } = new();
        }

        public static Result TryCopy(
            SldWorks swApp,
            ModelDoc2 assemblyModel,
            string keyword)
        {
            var result = new Result();
            if (swApp == null)
            {
                result.Message = "SolidWorks 未连接";
                return result;
            }

            if (assemblyModel == null || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                result.Message = "请先打开装配体";
                return result;
            }

            string kw = (keyword ?? "").Trim();
            if (kw.Length == 0)
            {
                result.Message = "keyword 不能为空（如 11齿26节）";
                return result;
            }

            var asmDoc = (AssemblyDoc)assemblyModel;
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;
            List<Component2> all = CollectComponents(asmDoc);
            Component2? source = FindLatestMatchingComponent(all, kw);
            if (source == null)
            {
                result.Message = $"未找到名称包含「{kw}」的组件";
                return result;
            }

            result.SourceComponentName = source.Name2?.Trim() ?? "";
            string sourceKey = InstanceKey(source);
            List<SourceMate> mates = CollectMatesForComponent(assemblyModel, sourceKey);
            if (mates.Count == 0)
            {
                result.Message = $"「{result.SourceComponentName}」没有任何配合，无法复制";
                return result;
            }

            var counterparts = new List<Component2>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SourceMate mate in mates)
            {
                foreach ((Component2 comp, _) in mate.Entities)
                {
                    string key = InstanceKey(comp);
                    if (string.Equals(key, sourceKey, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (seen.Add(key))
                    {
                        counterparts.Add(comp);
                    }
                }
            }

            if (counterparts.Count < 2)
            {
                result.Message =
                    $"「{result.SourceComponentName}」只配合了 {counterparts.Count} 个其它零件，需要至少 2 个才能找相邻位置";
                return result;
            }

            if (!TryGetOrigin(counterparts[0], out double[] p0)
                || !TryGetOrigin(counterparts[1], out double[] p1))
            {
                result.Message = "无法读取已配合滚筒的装配坐标";
                return result;
            }

            double pitch = Dist(p0, p1);
            if (pitch < 1e-6)
            {
                result.Message = "两个已配合零件位置重合，无法推算间距";
                return result;
            }

            string rollerPath = PathOf(counterparts[0]);
            var candidates = new List<(Component2 Comp, bool NearFirst, double ViewX)>();
            ModelView? view = assemblyModel.ActiveView as ModelView;

            foreach (Component2 comp in all)
            {
                if (comp == null)
                {
                    continue;
                }

                string key = InstanceKey(comp);
                if (seen.Contains(key) || string.Equals(key, sourceKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!PathsEqual(PathOf(comp), rollerPath))
                {
                    continue;
                }

                if (!TryGetOrigin(comp, out double[] p))
                {
                    continue;
                }

                double d0 = Dist(p, p0);
                double d1 = Dist(p, p1);
                bool near0 = RelClose(d0, pitch) && d0 < d1;
                bool near1 = RelClose(d1, pitch) && d1 < d0;
                if (!near0 && !near1)
                {
                    continue;
                }

                double viewX = ViewX(p, view, mathUtil);
                candidates.Add((comp, near0, viewX));
            }

            if (candidates.Count == 0)
            {
                result.Message =
                    $"未在间距 {pitch * 1000:0.#} mm 处找到与「{ShortName(counterparts[0])}」同型号的相邻零件";
                return result;
            }

            (Component2 adjacent, bool nearFirst, _) = candidates
                .OrderByDescending(c => c.ViewX)
                .First();
            result.AdjacentComponentName = adjacent.Name2?.Trim() ?? "";

            Component2 oldNear = nearFirst ? counterparts[0] : counterparts[1];
            Component2 oldFar = nearFirst ? counterparts[1] : counterparts[0];
            var remap = new Dictionary<string, Component2>(StringComparer.OrdinalIgnoreCase)
            {
                [InstanceKey(oldFar)] = oldNear,
                [InstanceKey(oldNear)] = adjacent
            };

            if (!TryGetOrigin(oldNear, out double[] oldNearOrigin)
                || !TryGetOrigin(adjacent, out double[] adjacentOrigin)
                || !TryGetOrigin(source, out double[] sourceOrigin))
            {
                result.Message = "无法计算插入坐标";
                return result;
            }

            double x = sourceOrigin[0] + (adjacentOrigin[0] - oldNearOrigin[0]);
            double y = sourceOrigin[1] + (adjacentOrigin[1] - oldNearOrigin[1]);
            double z = sourceOrigin[2] + (adjacentOrigin[2] - oldNearOrigin[2]);

            string partPath = PathOf(source);
            if (string.IsNullOrWhiteSpace(partPath) || !File.Exists(partPath))
            {
                result.Message = $"源零件文件不存在: {partPath}";
                return result;
            }

            Component2? inserted = InsertCopy(asmDoc, partPath, x, y, z);
            if (inserted == null)
            {
                result.Message = "AddComponent5 插入链条失败";
                return result;
            }

            result.InsertedComponentName = inserted.Name2?.Trim() ?? "";
            remap[sourceKey] = inserted;

            int ok = 0;
            foreach (SourceMate mate in mates)
            {
                if (TryRecreateMate(assemblyModel, asmDoc, mate, remap, out string mateMsg))
                {
                    ok++;
                    result.MateResults.Add($"OK {mate.Name}: {mateMsg}");
                }
                else
                {
                    result.MateResults.Add($"FAIL {mate.Name}: {mateMsg}");
                }
            }

            try
            {
                assemblyModel.EditRebuild3();
            }
            catch
            {
                // ignore
            }

            try
            {
                int errors = 0;
                int warnings = 0;
                assemblyModel.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
            }
            catch
            {
                // ignore
            }

            try
            {
                assemblyModel.ClearSelection2(true);
                inserted.Select4(false, null, false);
            }
            catch
            {
                // ignore
            }

            result.Success = ok > 0;
            result.Message =
                $"已插入 {result.InsertedComponentName}，相邻零件 {result.AdjacentComponentName}；配合成功 {ok}/{mates.Count}。"
                + string.Join("；", result.MateResults);
            return result;
        }

        private static Component2? InsertCopy(AssemblyDoc asmDoc, string path, double x, double y, double z)
        {
            try
            {
                Component2? component = asmDoc.AddComponent5(
                    path,
                    1,
                    string.Empty,
                    false,
                    string.Empty,
                    x,
                    y,
                    z);
                if (component == null)
                {
                    component = asmDoc.AddComponent5(
                        path,
                        0,
                        string.Empty,
                        false,
                        string.Empty,
                        x,
                        y,
                        z);
                }

                return component;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CopyMatedComponentAdjacentService.InsertCopy: {ex.Message}");
                return null;
            }
        }

        private static bool TryRecreateMate(
            ModelDoc2 asmModel,
            AssemblyDoc asmDoc,
            SourceMate mate,
            Dictionary<string, Component2> remap,
            out string message)
        {
            message = "";
            SelectionMgr? selMgr = asmModel.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                message = "无 SelectionMgr";
                return false;
            }

            if (mate.Entities.Count < 2)
            {
                message = "实体不足 2 个";
                return false;
            }

            asmModel.ClearSelection2(true);
            int mark = 1;
            var names = new List<string>();
            foreach ((Component2 srcComp, object reference) in mate.Entities)
            {
                if (!remap.TryGetValue(InstanceKey(srcComp), out Component2? dstComp) || dstComp == null)
                {
                    message = $"未映射组件 {InstanceKey(srcComp)}";
                    return false;
                }

                object? mapped = null;
                try
                {
                    mapped = dstComp.GetCorresponding(reference);
                }
                catch (Exception ex)
                {
                    message = $"GetCorresponding 失败（{ShortName(dstComp)}）：{ex.Message}";
                    return false;
                }

                if (mapped == null)
                {
                    message = $"GetCorresponding 为空（{ShortName(dstComp)}）";
                    return false;
                }

                SelectData? selData = null;
                try
                {
                    selData = selMgr.CreateSelectData();
                    selData.Mark = mark;
                }
                catch
                {
                    selData = null;
                }

                bool selected;
                try
                {
                    selected = ((Entity)mapped).Select4(mark > 1, selData);
                }
                catch (Exception ex)
                {
                    message = $"Select4 失败：{ex.Message}";
                    return false;
                }

                if (!selected)
                {
                    message = $"未选中 {ShortName(dstComp)} 上的对应实体";
                    return false;
                }

                names.Add(ShortName(dstComp));
                mark++;
            }

            int mateErr = 0;
            Feature? mateFeat = null;
            try
            {
                mateFeat = asmDoc.AddMate5(
                    mate.MateType,
                    mate.Alignment,
                    mate.Flipped,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    false,
                    false,
                    0,
                    out mateErr) as Feature;
            }
            catch (Exception ex)
            {
                message = $"AddMate5 异常：{ex.Message}";
                asmModel.ClearSelection2(true);
                return false;
            }

            asmModel.ClearSelection2(true);
            if (mateFeat == null)
            {
                message = $"AddMate5 失败 ErrorStatus={mateErr}";
                return false;
            }

            message = string.Join(" <-> ", names);
            return true;
        }

        private static List<SourceMate> CollectMatesForComponent(ModelDoc2 assemblyDoc, string sourceKey)
        {
            var result = new List<SourceMate>();
            Feature? feat = null;
            try { feat = assemblyDoc.FirstFeature() as Feature; }
            catch { feat = null; }

            while (feat != null)
            {
                CollectMateRecursive(feat, sourceKey, result);
                Feature? next = null;
                try { next = feat.GetNextFeature() as Feature; }
                catch { next = null; }
                feat = next;
            }

            return result;
        }

        private static void CollectMateRecursive(Feature feat, string sourceKey, List<SourceMate> result)
        {
            try
            {
                if (feat.GetSpecificFeature2() is Mate2 mate)
                {
                    var item = ReadMate(feat, mate);
                    if (item != null
                        && item.Entities.Any(e =>
                            string.Equals(InstanceKey(e.Comp), sourceKey, StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Add(item);
                    }
                }
            }
            catch
            {
                // skip
            }

            Feature? sub = null;
            try { sub = feat.GetFirstSubFeature() as Feature; }
            catch { sub = null; }

            while (sub != null)
            {
                CollectMateRecursive(sub, sourceKey, result);
                Feature? next = null;
                try { next = sub.GetNextSubFeature() as Feature; }
                catch { next = null; }
                sub = next;
            }
        }

        private static SourceMate? ReadMate(Feature feat, Mate2 mate)
        {
            var item = new SourceMate
            {
                Name = feat.Name?.Trim() ?? ""
            };
            try { item.MateType = mate.Type; } catch { return null; }
            try { item.Alignment = mate.Alignment; } catch { item.Alignment = (int)swMateAlign_e.swMateAlignALIGNED; }
            try { item.Flipped = mate.Flipped; } catch { item.Flipped = false; }

            int count;
            try { count = mate.GetMateEntityCount(); }
            catch { return null; }

            for (int i = 0; i < count; i++)
            {
                MateEntity2? entity = null;
                try { entity = mate.MateEntity(i) as MateEntity2; }
                catch { continue; }

                if (entity == null)
                {
                    continue;
                }

                Component2? comp = null;
                object? reference = null;
                try { comp = entity.ReferenceComponent as Component2; } catch { comp = null; }
                try { reference = entity.Reference; } catch { reference = null; }
                if (comp == null || reference == null)
                {
                    continue;
                }

                item.Entities.Add((comp, reference));
            }

            return item.Entities.Count >= 2 ? item : null;
        }

        private static List<Component2> CollectComponents(AssemblyDoc asmDoc)
        {
            var list = new List<Component2>();
            object[]? raw = null;
            try { raw = asmDoc.GetComponents(false) as object[]; }
            catch { raw = null; }

            if (raw == null)
            {
                return list;
            }

            foreach (object obj in raw)
            {
                if (obj is Component2 comp)
                {
                    list.Add(comp);
                }
            }

            return list;
        }

        private static Component2? FindLatestMatchingComponent(List<Component2> all, string keyword)
        {
            Component2? best = null;
            int bestId = int.MinValue;
            foreach (Component2 comp in all)
            {
                string name = comp.Name2?.Trim() ?? "";
                if (name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                int id = 0;
                try { id = comp.GetID(); }
                catch { id = 0; }

                if (best == null || id > bestId)
                {
                    best = comp;
                    bestId = id;
                }
            }

            return best;
        }

        private static bool TryGetOrigin(Component2 comp, out double[] origin)
        {
            origin = new double[3];
            try
            {
                MathTransform? xf = comp.GetTotalTransform(false) as MathTransform
                    ?? comp.Transform2 as MathTransform;
                if (xf == null)
                {
                    return false;
                }

                double[] data = (double[])xf.ArrayData;
                if (data == null || data.Length < 12)
                {
                    return false;
                }

                origin = new[] { data[9], data[10], data[11] };
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static double ViewX(double[] worldMeters, ModelView? view, MathUtility? mathUtil)
        {
            if (view == null || mathUtil == null)
            {
                return worldMeters[0];
            }

            try
            {
                MathTransform? xf = view.Transform as MathTransform;
                if (xf == null)
                {
                    return worldMeters[0];
                }

                MathPoint? mp = mathUtil.CreatePoint(worldMeters) as MathPoint;
                if (mp == null)
                {
                    return worldMeters[0];
                }

                mp = mp.MultiplyTransform(xf) as MathPoint;
                double[] data = (double[])mp.ArrayData;
                return data != null && data.Length > 0 ? data[0] : worldMeters[0];
            }
            catch
            {
                return worldMeters[0];
            }
        }

        private static double Dist(double[] a, double[] b)
        {
            double dx = a[0] - b[0];
            double dy = a[1] - b[1];
            double dz = a[2] - b[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static bool RelClose(double value, double target)
        {
            if (target <= 1e-9)
            {
                return false;
            }

            return Math.Abs(value - target) <= target * 0.22;
        }

        private static string InstanceKey(Component2 comp)
        {
            try
            {
                string n = comp.Name2?.Trim() ?? "";
                if (n.Length > 0)
                {
                    return n;
                }
            }
            catch
            {
                // ignore
            }

            try { return "id:" + comp.GetID(); }
            catch { return "hash:" + comp.GetHashCode(); }
        }

        private static string PathOf(Component2 comp)
        {
            try { return (comp.GetPathName() ?? "").Trim(); }
            catch { return ""; }
        }

        private static bool PathsEqual(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static string ShortName(Component2 comp)
        {
            string n = comp.Name2?.Trim() ?? "";
            int slash = n.LastIndexOf('/');
            return slash >= 0 && slash < n.Length - 1 ? n.Substring(slash + 1) : n;
        }
    }
}
