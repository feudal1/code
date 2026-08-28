using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using tools;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>
    /// 把短链条从双塔上层链轮改到底层：替换重合顶点（及高度相关实体）后重建配合。
    /// </summary>
    public static class StaggerChainToLowerSprocketService
    {
        public sealed class Result
        {
            public bool Success { get; set; }
            public string Message { get; set; } = "";
            public string ComponentName { get; set; } = "";
            public List<string> Details { get; set; } = new List<string>();
        }

        private sealed class MateSnap
        {
            public string Name { get; set; } = "";
            public int MateType { get; set; }
            public int Alignment { get; set; }
            public bool Flipped { get; set; }
            public List<(Component2 Comp, object Reference, int RefType, double[] Params)> Entities { get; set; } = new();
        }

        public static Result TryStagger(SldWorks swApp, ModelDoc2 assemblyModel, string keyword)
        {
            var result = new Result();
            if (swApp == null || assemblyModel == null
                || assemblyModel.GetType() != (int)swDocumentTypes_e.swDocASSEMBLY)
            {
                result.Message = "请先打开装配体";
                return result;
            }

            string kw = (keyword ?? "").Trim();
            if (kw.Length == 0)
            {
                kw = "11齿26节";
            }

            var asmDoc = (AssemblyDoc)assemblyModel;
            MathUtility? mathUtil = swApp.GetMathUtility() as MathUtility;
            Component2? chain = FindLatestMatching(asmDoc, kw);
            if (chain == null)
            {
                result.Message = $"未找到「{kw}」";
                return result;
            }

            result.ComponentName = chain.Name2?.Trim() ?? "";
            string chainKey = NameKey(chain);
            List<MateSnap> mates = CollectMates(assemblyModel, chainKey);
            MateSnap? coincident = mates.FirstOrDefault(m =>
                m.MateType == (int)swMateType_e.swMateCOINCIDENT);
            if (coincident == null)
            {
                result.Message = $"「{result.ComponentName}」没有重合配合，无法沿轴错开";
                return result;
            }

            Component2? roller = null;
            object? oldVertex = null;
            object? chainVertex = null;
            double[]? oldParams = null;
            foreach ((Component2 comp, object reference, int _, double[] pars) in coincident.Entities)
            {
                if (string.Equals(NameKey(comp), chainKey, StringComparison.OrdinalIgnoreCase))
                {
                    chainVertex = reference;
                    continue;
                }

                roller = comp;
                oldVertex = reference;
                oldParams = pars;
                if (reference is Vertex)
                {
                    break;
                }
            }

            if (roller == null)
            {
                MateSnap? concentric = mates.FirstOrDefault(m =>
                    m.MateType == (int)swMateType_e.swMateCONCENTRIC);
                if (concentric != null)
                {
                    foreach ((Component2 comp, object _, int _, double[] _) in concentric.Entities)
                    {
                        if (!string.Equals(NameKey(comp), chainKey, StringComparison.OrdinalIgnoreCase))
                        {
                            roller = comp;
                            break;
                        }
                    }
                }
            }

            if (roller == null)
            {
                result.Message = "重合/同心配合里找不到滚筒";
                return result;
            }

            try
            {
                roller.SetSuppression2((int)swComponentSuppressionState_e.swComponentFullyResolved);
            }
            catch { }

            try
            {
                asmDoc.ResolveAllLightWeightComponents(true);
            }
            catch { }

            if (!TryGetAxis(roller, out double[] origin, out double[] axisZ))
            {
                result.Message = "无法读取滚筒轴线";
                return result;
            }

            if (!TryGetAssemblyPoint(oldVertex, roller, mathUtil, out double[] oldPt)
                && !TryResolveMatePoint(oldParams, roller, mathUtil, out oldPt)
                && !TryGetAssemblyPoint(chainVertex, chain, mathUtil, out oldPt))
            {
                result.Message = "无法读取原重合顶点坐标（重合160 滚筒侧可能已是空实体）";
                return result;
            }

            double[][] axes =
            {
                axisZ,
                AxisFromTransform(roller, 0),
                AxisFromTransform(roller, 1)
            };

            Vertex? twin = null;
            double offsetMm = 0;
            double[] axis = axisZ;
            bool foundTwin = false;
            var failNotes = new List<string>();
            foreach (double[] ax in axes)
            {
                if (ax == null || ax.Length < 3)
                {
                    continue;
                }

                if (TryFindLowerTwinVertex(roller, oldPt, origin, ax, mathUtil, out twin, out offsetMm, out string why))
                {
                    axis = ax;
                    foundTwin = true;
                    break;
                }

                if (!string.IsNullOrWhiteSpace(why))
                {
                    failNotes.Add(why);
                }
            }

            if (!foundTwin)
            {
                result.Message = "未在双塔下层找到对应顶点（请确认滚筒是双链轮）"
                    + (failNotes.Count == 0 ? "" : "：" + string.Join("；", failNotes.Take(3)));
                return result;
            }

            result.Details.Add($"下层错开 {offsetMm:0.#} mm，滚筒 {ShortName(roller)}");
            double tTarget = Axial(oldPt, origin, axis) + offsetMm;
            Face2? lowerPlane = FindSprocketPlaneFace(roller, origin, axis, tTarget, mathUtil);
            object rollerCoincidentEnt = (object?)lowerPlane ?? twin!;
            result.Details.Add(lowerPlane != null ? "重合改用下层链轮平面（子装配顶点无法挂上）" : "未找到下层平面，仍用顶点");
            result.Details.Add("删除：" + string.Join("、", mates.Select(m => m.Name)));

            var remapRollerEntity = new Dictionary<object, object>();
            if (oldVertex != null)
            {
                remapRollerEntity[oldVertex] = twin!;
            }

            foreach (MateSnap mate in mates)
            {
                for (int i = 0; i < mate.Entities.Count; i++)
                {
                    (Component2 comp, object reference, _, _) = mate.Entities[i];
                    if (!string.Equals(NameKey(comp), NameKey(roller), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (ReferenceEquals(reference, oldVertex) || (reference is Vertex && remapRollerEntity.ContainsKey(reference)))
                    {
                        continue;
                    }

                    if (TryOffsetHeightEntity(
                            roller,
                            reference,
                            mate.Entities[i].Params,
                            axis,
                            offsetMm,
                            mathUtil,
                            out object? twinEnt)
                        && twinEnt != null)
                    {
                        remapRollerEntity[reference] = twinEnt;
                    }
                }
            }

            var previewEnts =
                new List<(string MateName, int MateType, Component2 Comp, object Reference, int RefType)>();
            foreach (MateSnap mate in mates)
            {
                foreach ((Component2 comp, object reference, int refType, _) in mate.Entities)
                {
                    object use = reference;
                    bool isRoller = string.Equals(NameKey(comp), NameKey(roller), StringComparison.OrdinalIgnoreCase);
                    if (isRoller && mate.MateType == (int)swMateType_e.swMateCOINCIDENT)
                    {
                        use = rollerCoincidentEnt;
                    }
                    else if (isRoller
                        && remapRollerEntity.TryGetValue(reference, out object? mappedPreview)
                        && mappedPreview != null)
                    {
                        use = mappedPreview;
                    }

                    previewEnts.Add((mate.Name, mate.MateType, comp, use, refType));
                }
            }

            try
            {
                VisualizeMateFacesService.TryVisualizeEntities(
                    swApp,
                    assemblyModel,
                    result.ComponentName,
                    "stagger_target",
                    previewEnts);
            }
            catch
            {
                // 预览失败不阻断配合
            }

            var namesToDelete = mates.Select(m => m.Name).Where(n => n.Length > 0).ToList();
            foreach (string name in namesToDelete)
            {
                if (!MateAnnotationRestorer.TryDeleteMateFeatureByName(assemblyModel, name))
                {
                    result.Details.Add($"删除配合失败：{name}");
                }
            }

            if (mathUtil != null && !TryTranslateComponent(chain, mathUtil, axis, offsetMm))
            {
                result.Details.Add("链条沿轴平移失败（仍尝试重建配合）");
            }
            else
            {
                result.Details.Add($"已将链条沿轴平移 {offsetMm:0.#} mm");
            }

            int ok = 0;
            foreach (MateSnap mate in mates.OrderBy(m =>
                         m.MateType == (int)swMateType_e.swMateCOINCIDENT ? 0
                         : m.MateType == (int)swMateType_e.swMateTANGENT ? 1
                         : 2))
            {
                var ents = new List<(Component2 Comp, object Reference)>();
                foreach ((Component2 comp, object reference, _, _) in mate.Entities)
                {
                    object use = reference;
                    bool isRoller = string.Equals(NameKey(comp), NameKey(roller), StringComparison.OrdinalIgnoreCase);
                    if (isRoller && mate.MateType == (int)swMateType_e.swMateCOINCIDENT)
                    {
                        use = rollerCoincidentEnt;
                    }
                    else if (isRoller
                        && remapRollerEntity.TryGetValue(reference, out object? mapped)
                        && mapped != null)
                    {
                        use = mapped;
                    }

                    ents.Add((comp, use));
                }

                if (TryAddMate(assemblyModel, asmDoc, mate, ents, mathUtil, chain, out string msg))
                {
                    ok++;
                    result.Details.Add($"OK {mate.Name}→{msg}");
                }
                else
                {
                    result.Details.Add($"FAIL {mate.Name}: {msg}");
                }
            }

            try { assemblyModel.EditRebuild3(); } catch { }

            try
            {
                int errors = 0;
                int warnings = 0;
                assemblyModel.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref warnings);
            }
            catch { }

            try
            {
                assemblyModel.ClearSelection2(true);
                chain.Select4(false, null, false);
            }
            catch { }

            result.Success = ok > 0;
            result.Message = $"已将 {result.ComponentName} 错开到底层链轮（{offsetMm:0.#} mm）。配合 {ok}/{mates.Count}。"
                + string.Join("；", result.Details);
            return result;
        }

        private static bool TryAddMate(
            ModelDoc2 asmModel,
            AssemblyDoc asmDoc,
            MateSnap mate,
            List<(Component2 Comp, object Reference)> ents,
            MathUtility? mathUtil,
            Component2? hideOther,
            out string message)
        {
            message = "";
            SelectionMgr? selMgr = asmModel.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                message = "无 SelectionMgr";
                return false;
            }

            asmModel.ClearSelection2(true);
            int mark = 1;
            var names = new List<string>();
            foreach ((Component2 comp, object reference) in ents)
            {
                bool hide = hideOther != null
                    && !string.Equals(NameKey(comp), NameKey(hideOther), StringComparison.OrdinalIgnoreCase);
                if (!TrySelectEntity(
                        asmModel,
                        selMgr,
                        comp,
                        reference,
                        mark,
                        mathUtil,
                        hide ? hideOther : null,
                        out string selErr,
                        out int selType))
                {
                    message = selErr;
                    return false;
                }

                if (selType == (int)swSelectType_e.swSelNOTHING)
                {
                    message = $"{ShortName(comp)} 选中类型为空（swSelNOTHING）";
                    return false;
                }

                names.Add($"{ShortName(comp)}:{((swSelectType_e)selType)}");
                mark++;
            }

            int mateErr = 0;
            Feature? feat = null;
            try
            {
                feat = asmDoc.AddMate5(
                    mate.MateType,
                    mate.Alignment,
                    mate.Flipped,
                    0, 0, 0, 0, 0, 0, 0, 0,
                    false, false, 0,
                    out mateErr) as Feature;
            }
            catch (Exception ex)
            {
                message = $"AddMate5 异常：{ex.Message}";
                asmModel.ClearSelection2(true);
                return false;
            }

            asmModel.ClearSelection2(true);
            if (feat == null)
            {
                message = $"AddMate5 失败 ErrorStatus={mateErr}";
                return false;
            }

            message = (feat.Name ?? mate.Name) + " " + string.Join(" <-> ", names);
            return true;
        }

        private static bool TrySelectEntity(
            ModelDoc2 asmModel,
            SelectionMgr selMgr,
            Component2 comp,
            object reference,
            int mark,
            MathUtility? mathUtil,
            Component2? hideOther,
            out string error,
            out int selectedType)
        {
            error = "";
            selectedType = 0;
            int hiddenVis = -1;
            if (hideOther != null)
            {
                try
                {
                    hiddenVis = hideOther.Visible;
                    hideOther.Visible = (int)swComponentVisibilityState_e.swComponentHidden;
                }
                catch
                {
                    hiddenVis = -1;
                }
            }

            try
            {
                if (hideOther != null
                    && TrySelectByPoint(asmModel, selMgr, comp, reference, mark, mathUtil, out selectedType)
                    && selectedType != (int)swSelectType_e.swSelNOTHING)
                {
                    return true;
                }

                var candidates = new List<object>();
                if (reference != null)
                {
                    candidates.Add(reference);
                }

                try
                {
                    object? mapped = comp.GetCorresponding(reference);
                    if (mapped != null)
                    {
                        candidates.Add(mapped);
                    }
                }
                catch
                {
                    // 已是装配体实体
                }

                foreach (object cand in candidates)
                {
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

                    try
                    {
                        if (cand is not Entity ent)
                        {
                            continue;
                        }

                        if (!ent.Select4(mark > 1, selData))
                        {
                            continue;
                        }

                        int count = selMgr.GetSelectedObjectCount2(-1);
                        if (count < 1)
                        {
                            continue;
                        }

                        selectedType = selMgr.GetSelectedObjectType3(count, -1);
                        if (selectedType != (int)swSelectType_e.swSelNOTHING)
                        {
                            return true;
                        }
                    }
                    catch
                    {
                        // try next
                    }
                }

                error = $"未选中 {ShortName(comp)} 实体";
                return false;
            }
            finally
            {
                if (hideOther != null && hiddenVis >= 0)
                {
                    try { hideOther.Visible = hiddenVis; } catch { }
                }
            }
        }

        private static bool TrySelectByPoint(
            ModelDoc2 asmModel,
            SelectionMgr selMgr,
            Component2 comp,
            object reference,
            int mark,
            MathUtility? mathUtil,
            out int selectedType)
        {
            selectedType = 0;
            if (!TryGetAssemblyPoint(reference, comp, mathUtil, out double[] pMm))
            {
                return false;
            }

            try
            {
                bool ok = asmModel.Extension.SelectByID2(
                    "",
                    "VERTEX",
                    pMm[0] / 1000.0,
                    pMm[1] / 1000.0,
                    pMm[2] / 1000.0,
                    mark > 1,
                    mark,
                    null,
                    0);
                if (!ok)
                {
                    return false;
                }

                int count = selMgr.GetSelectedObjectCount2(-1);
                if (count < 1)
                {
                    return false;
                }

                selectedType = selMgr.GetSelectedObjectType3(count, -1);
                return selectedType == (int)swSelectType_e.swSelVERTICES;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryTranslateComponent(
            Component2 comp,
            MathUtility mathUtil,
            double[] axis,
            double offsetMm)
        {
            try
            {
                MathTransform? xf = comp.Transform2 as MathTransform;
                if (xf == null)
                {
                    return false;
                }

                double[] d = (double[])xf.ArrayData;
                if (d == null || d.Length < 12)
                {
                    return false;
                }

                var nd = (double[])d.Clone();
                nd[9] += axis[0] * (offsetMm / 1000.0);
                nd[10] += axis[1] * (offsetMm / 1000.0);
                nd[11] += axis[2] * (offsetMm / 1000.0);
                if (mathUtil.CreateTransform(nd) is not MathTransform nxf)
                {
                    return false;
                }

                comp.Transform2 = nxf;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static Face2? FindSprocketPlaneFace(
            Component2 roller,
            double[] originM,
            double[] axis,
            double tTargetMm,
            MathUtility? mathUtil)
        {
            Face2? best = null;
            double bestDt = double.MaxValue;
            double bestArea = -1;
            foreach (Face2 f in CollectFaces(roller))
            {
                if (!TryFacePointNormal(f, roller, mathUtil, out double[] p, out double[] n))
                {
                    continue;
                }

                if (Math.Abs(Dot(n, axis)) < 0.9)
                {
                    continue;
                }

                double dt = Math.Abs(Axial(p, originM, axis) - tTargetMm);
                if (dt > 5.0)
                {
                    continue;
                }

                double area = 0;
                try { area = f.GetArea(); } catch { area = 0; }

                if (dt < bestDt - 0.4 || (Math.Abs(dt - bestDt) <= 0.4 && area > bestArea))
                {
                    bestDt = dt;
                    bestArea = area;
                    best = f;
                }
            }

            return best;
        }

        private static bool TryFindLowerTwinVertex(
            Component2 roller,
            double[] oldPtMm,
            double[] originM,
            double[] axis,
            MathUtility? mathUtil,
            out Vertex? twin,
            out double offsetMm,
            out string reason)
        {
            twin = null;
            offsetMm = 0;
            reason = "";
            List<(Vertex V, double[] P)> verts = CollectVertices(roller, mathUtil);
            if (verts.Count < 4)
            {
                reason = $"顶点过少({verts.Count})";
                return false;
            }

            double tOld = Axial(oldPtMm, originM, axis);
            double rMax = verts.Max(v => Radial(v.P, originM, axis));
            var sprocketVerts = verts.Where(v => Radial(v.P, originM, axis) > rMax * 0.55).ToList();
            if (sprocketVerts.Count < 8)
            {
                sprocketVerts = verts;
            }

            var ts = sprocketVerts.Select(v => Axial(v.P, originM, axis)).OrderBy(t => t).ToList();
            var clusters = Cluster(ts, 2.5);
            if (clusters.Count < 2)
            {
                reason = $"链轮轴向只有 {clusters.Count} 层";
                return false;
            }

            // 双塔两层都在滚筒顶端；同层链轮还有约 7mm 齿厚，要跳过，取下一层。
            double tBody = verts.Average(v => Axial(v.P, originM, axis));
            double tTop = clusters.OrderBy(c => Math.Abs(c - tOld)).First();
            double towardBody = Math.Sign(tBody - tTop);
            if (towardBody == 0)
            {
                towardBody = 1;
            }

            var toward = clusters
                .Select(c => new { C = c, Gap = Math.Abs(c - tTop), Dir = Math.Sign(c - tTop) })
                .Where(x => x.Dir == towardBody && x.Gap >= 6.0 && x.Gap <= 45.0)
                .OrderBy(x => x.Gap)
                .ToList();
            if (toward.Count == 0)
            {
                var gaps = clusters
                    .Where(c => Math.Abs(c - tTop) > 0.5)
                    .Select(c => Math.Abs(c - tTop).ToString("0.#"))
                    .Take(8);
                reason = $"朝向筒身无 6-45mm 层（候选 {string.Join("/", gaps)}）";
                return false;
            }

            var preferred = toward.Where(x => x.Gap >= 12.0).ToList();
            double tBottom = (preferred.Count > 0 ? preferred : toward)[0].C;

            offsetMm = tBottom - tTop;
            double[] target = AddScaled(oldPtMm, axis, offsetMm);
            double best = double.MaxValue;
            foreach ((Vertex v, double[] p) in sprocketVerts)
            {
                if (Math.Abs(Axial(p, originM, axis) - tBottom) > 3.0)
                {
                    continue;
                }

                double d = Dist(p, target);
                if (d < best)
                {
                    best = d;
                    twin = v;
                }
            }

            if (twin != null && best < 40.0)
            {
                return true;
            }

            reason = $"下层顶点偏移过大 ({best:0.#}mm)，层距 {offsetMm:0.#}mm";
            return false;
        }

        private static bool TryOffsetHeightEntity(
            Component2 roller,
            object reference,
            double[] pars,
            double[] axis,
            double offsetMm,
            MathUtility? mathUtil,
            out object? twin)
        {
            twin = null;
            if (Math.Abs(offsetMm) < 0.5)
            {
                return false;
            }

            if (reference is Vertex)
            {
                return false;
            }

            if (!TryEntityAsHeightPlane(
                    reference,
                    pars,
                    roller,
                    mathUtil,
                    out double[] pt,
                    out double[] nrm))
            {
                return false;
            }

            if (Math.Abs(Dot(nrm, axis)) < 0.85)
            {
                return false;
            }

            double[] target = AddScaled(pt, axis, offsetMm);
            Face2? bestFace = null;
            double best = double.MaxValue;
            foreach (Face2 f in CollectFaces(roller))
            {
                if (!TryFacePointNormal(f, roller, mathUtil, out double[] p2, out double[] n2))
                {
                    continue;
                }

                if (Math.Abs(Dot(n2, nrm)) < 0.95)
                {
                    continue;
                }

                double d = Dist(p2, target);
                if (d < best)
                {
                    best = d;
                    bestFace = f;
                }
            }

            if (bestFace != null && best < 25.0)
            {
                twin = bestFace;
                return true;
            }

            Feature? bestPlane = null;
            best = double.MaxValue;
            foreach ((Feature planeFeat, double[] center) in CollectRefPlanes(roller, mathUtil))
            {
                if (ReferenceEquals(planeFeat, reference))
                {
                    continue;
                }

                double d = Dist(center, target);
                if (d < best)
                {
                    best = d;
                    bestPlane = planeFeat;
                }
            }

            if (bestPlane != null && best < 25.0)
            {
                twin = bestPlane;
                return true;
            }

            return false;
        }

        private static bool TryEntityAsHeightPlane(
            object reference,
            double[] pars,
            Component2 roller,
            MathUtility? mathUtil,
            out double[] ptMm,
            out double[] normal)
        {
            ptMm = new double[3];
            normal = new double[3];
            if (reference is Face2 face)
            {
                return TryFacePointNormal(face, roller, mathUtil, out ptMm, out normal);
            }

            if (pars != null && pars.Length >= 6)
            {
                ptMm = new[] { pars[0] * 1000, pars[1] * 1000, pars[2] * 1000 };
                normal = Normalize(new[] { pars[3], pars[4], pars[5] });
                return normal[0] * normal[0] + normal[1] * normal[1] + normal[2] * normal[2] > 0.5;
            }

            if (reference is Feature feat && IsRefPlaneFeature(feat))
            {
                return TryFeatureBoxCenter(feat, roller, mathUtil, out ptMm);
            }

            return false;
        }

        private static List<(Feature Feat, double[] CenterMm)> CollectRefPlanes(Component2 roller, MathUtility? mathUtil)
        {
            var list = new List<(Feature, double[])>();
            try
            {
                ModelDoc2? doc = roller.GetModelDoc2() as ModelDoc2;
                Feature? feat = doc?.FirstFeature() as Feature;
                while (feat != null)
                {
                    if (IsRefPlaneFeature(feat) && TryFeatureBoxCenter(feat, roller, mathUtil, out double[] c))
                    {
                        list.Add((feat, c));
                    }

                    Feature? next = null;
                    try { next = feat.GetNextFeature() as Feature; } catch { next = null; }
                    feat = next;
                }
            }
            catch
            {
                // ignore
            }

            return list;
        }

        private static bool IsRefPlaneFeature(Feature feat)
        {
            try
            {
                string t = feat.GetTypeName2() ?? "";
                return string.Equals(t, "RefPlane", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool TryFeatureBoxCenter(Feature feat, Component2 roller, MathUtility? mathUtil, out double[] centerMm)
        {
            centerMm = new double[3];
            try
            {
                object boxObj = null!;
                feat.GetBox(ref boxObj);
                double[]? box = boxObj as double[];
                if (box == null || box.Length < 6)
                {
                    return false;
                }

                double x = (box[0] + box[3]) / 2.0;
                double y = (box[1] + box[4]) / 2.0;
                double z = (box[2] + box[5]) / 2.0;
                centerMm = TransformPointMm(x, y, z, roller, mathUtil);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static double[] Normalize(double[] v)
        {
            double len = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
            if (len < 1e-12)
            {
                return new[] { 0.0, 0.0, 0.0 };
            }

            return new[] { v[0] / len, v[1] / len, v[2] / len };
        }

        private static List<(Vertex V, double[] P)> CollectVertices(Component2 roller, MathUtility? mathUtil)
        {
            var list = new List<(Vertex, double[])>();
            foreach (Body2 body in CollectBodies(roller))
            {
                object[]? raw = null;
                try { raw = body.GetVertices() as object[]; } catch { raw = null; }
                if (raw == null)
                {
                    continue;
                }

                foreach (object obj in raw)
                {
                    if (obj is not Vertex v)
                    {
                        continue;
                    }

                    if (TryGetAssemblyPoint(v, roller, mathUtil, out double[] p))
                    {
                        list.Add((v, p));
                    }
                }
            }

            return list;
        }

        private static List<Face2> CollectFaces(Component2 roller)
        {
            var list = new List<Face2>();
            foreach (Body2 body in CollectBodies(roller))
            {
                object[]? raw = null;
                try { raw = body.GetFaces() as object[]; } catch { raw = null; }
                if (raw == null)
                {
                    continue;
                }

                foreach (object obj in raw)
                {
                    if (obj is Face2 f)
                    {
                        list.Add(f);
                    }
                }
            }

            return list;
        }

        private static List<Body2> CollectBodies(Component2 roller)
        {
            var list = new List<Body2>();
            try
            {
                object[]? bodies = roller.GetBodies3((int)swBodyType_e.swSolidBody, out _) as object[];
                if (bodies != null)
                {
                    foreach (object b in bodies)
                    {
                        if (b is Body2 body)
                        {
                            list.Add(body);
                        }
                    }
                }
            }
            catch
            {
                // ignore
            }

            if (list.Count == 0)
            {
                try
                {
                    object[]? children = roller.GetChildren() as object[];
                    if (children != null)
                    {
                        foreach (object c in children)
                        {
                            if (c is not Component2 child)
                            {
                                continue;
                            }

                            object[]? childBodies = null;
                            try
                            {
                                childBodies = child.GetBodies3((int)swBodyType_e.swSolidBody, out _) as object[];
                            }
                            catch
                            {
                                childBodies = null;
                            }

                            if (childBodies == null)
                            {
                                continue;
                            }

                            foreach (object b in childBodies)
                            {
                                if (b is Body2 body)
                                {
                                    list.Add(body);
                                }
                            }
                        }
                    }
                }
                catch
                {
                    // ignore
                }
            }

            if (list.Count > 0)
            {
                return list;
            }

            try
            {
                ModelDoc2? doc = roller.GetModelDoc2() as ModelDoc2;
                if (doc is PartDoc part)
                {
                    object[]? bodies = part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[];
                    if (bodies != null)
                    {
                        foreach (object b in bodies)
                        {
                            if (b is Body2 body)
                            {
                                list.Add(body);
                            }
                        }
                    }
                }
            }
            catch
            {
                // ignore
            }

            return list;
        }

        private static bool TryResolveMatePoint(
            double[]? pars,
            Component2 comp,
            MathUtility? mathUtil,
            out double[] ptMm)
        {
            ptMm = new double[3];
            if (pars == null || pars.Length < 3)
            {
                return false;
            }

            List<(Vertex V, double[] P)> verts = CollectVertices(comp, mathUtil);
            if (verts.Count == 0)
            {
                ptMm = TransformPointMm(pars[0], pars[1], pars[2], comp, mathUtil);
                return true;
            }

            double[][] candidates =
            {
                TransformPointMm(pars[0], pars[1], pars[2], comp, mathUtil),
                new[] { pars[0] * 1000, pars[1] * 1000, pars[2] * 1000 },
                new[] { pars[0], pars[1], pars[2] }
            };

            double best = double.MaxValue;
            double[]? bestPt = null;
            foreach (double[] cand in candidates)
            {
                foreach ((_, double[] p) in verts)
                {
                    double d = Dist(cand, p);
                    if (d < best)
                    {
                        best = d;
                        bestPt = cand;
                    }
                }
            }

            if (bestPt != null && best < 8.0)
            {
                ptMm = bestPt;
                return true;
            }

            ptMm = candidates[0];
            return true;
        }

        private static bool TryGetAssemblyPoint(object? entity, Component2 comp, MathUtility? mathUtil, out double[] ptMm)
        {
            ptMm = new double[3];
            try
            {
                if (entity is Vertex v)
                {
                    double[] raw = (double[])v.GetPoint();
                    if (raw == null || raw.Length < 3)
                    {
                        return false;
                    }

                    ptMm = TransformPointMm(raw[0], raw[1], raw[2], comp, mathUtil);
                    return true;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        private static bool TryFacePointNormal(
            Face2 face,
            Component2 comp,
            MathUtility? mathUtil,
            out double[] ptMm,
            out double[] normal)
        {
            ptMm = new double[3];
            normal = new double[3];
            try
            {
                double[] uv = (double[])face.GetUVBounds();
                double u = (uv[0] + uv[1]) / 2.0;
                double v = (uv[2] + uv[3]) / 2.0;
                Surface surf = (Surface)face.GetSurface();
                double[] eval = (double[])surf.Evaluate(u, v, 0, 0);
                if (eval == null || eval.Length < 6)
                {
                    return false;
                }

                ptMm = TransformPointMm(eval[0], eval[1], eval[2], comp, mathUtil);
                normal = TransformVector(eval[3], eval[4], eval[5], comp);
                double len = Math.Sqrt(normal[0] * normal[0] + normal[1] * normal[1] + normal[2] * normal[2]);
                if (len < 1e-12)
                {
                    return false;
                }

                normal[0] /= len;
                normal[1] /= len;
                normal[2] /= len;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetAxis(Component2 comp, out double[] originM, out double[] axis)
        {
            originM = new double[3];
            axis = new[] { 0.0, 0.0, 1.0 };
            try
            {
                MathTransform? xf = comp.GetTotalTransform(false) as MathTransform
                    ?? comp.Transform2 as MathTransform;
                if (xf == null)
                {
                    return false;
                }

                double[] d = (double[])xf.ArrayData;
                if (d == null || d.Length < 12)
                {
                    return false;
                }

                originM = new[] { d[9], d[10], d[11] };
                axis = AxisFromTransform(comp, 2);
                return axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2] > 1e-12;
            }
            catch
            {
                return false;
            }
        }

        private static double[] AxisFromTransform(Component2 comp, int axisIndex)
        {
            try
            {
                MathTransform? xf = comp.GetTotalTransform(false) as MathTransform
                    ?? comp.Transform2 as MathTransform;
                if (xf == null)
                {
                    return new[] { 0.0, 0.0, 1.0 };
                }

                double[] d = (double[])xf.ArrayData;
                double[] axis = axisIndex switch
                {
                    0 => new[] { d[0], d[3], d[6] },
                    1 => new[] { d[1], d[4], d[7] },
                    _ => new[] { d[2], d[5], d[8] }
                };
                double len = Math.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2]);
                if (len < 1e-12)
                {
                    return new[] { 0.0, 0.0, 1.0 };
                }

                axis[0] /= len;
                axis[1] /= len;
                axis[2] /= len;
                return axis;
            }
            catch
            {
                return new[] { 0.0, 0.0, 1.0 };
            }
        }

        private static double[] TransformPointMm(double x, double y, double z, Component2 comp, MathUtility? mathUtil)
        {
            if (mathUtil == null)
            {
                return new[] { x * 1000, y * 1000, z * 1000 };
            }

            try
            {
                MathPoint? mp = mathUtil.CreatePoint(new[] { x, y, z }) as MathPoint;
                MathTransform? xf = comp.GetTotalTransform(false) as MathTransform
                    ?? comp.Transform2 as MathTransform;
                if (mp != null && xf != null)
                {
                    mp = mp.MultiplyTransform(xf) as MathPoint;
                }

                double[] data = (double[])mp.ArrayData;
                return new[] { data[0] * 1000, data[1] * 1000, data[2] * 1000 };
            }
            catch
            {
                return new[] { x * 1000, y * 1000, z * 1000 };
            }
        }

        private static double[] TransformVector(double x, double y, double z, Component2 comp)
        {
            try
            {
                MathTransform? xf = comp.GetTotalTransform(false) as MathTransform
                    ?? comp.Transform2 as MathTransform;
                if (xf == null)
                {
                    return new[] { x, y, z };
                }

                double[] d = (double[])xf.ArrayData;
                return new[]
                {
                    d[0] * x + d[1] * y + d[2] * z,
                    d[3] * x + d[4] * y + d[5] * z,
                    d[6] * x + d[7] * y + d[8] * z
                };
            }
            catch
            {
                return new[] { x, y, z };
            }
        }

        private static List<MateSnap> CollectMates(ModelDoc2 assemblyDoc, string chainKey)
        {
            var result = new List<MateSnap>();
            Feature? feat = null;
            try { feat = assemblyDoc.FirstFeature() as Feature; } catch { feat = null; }
            while (feat != null)
            {
                CollectMateRecursive(feat, chainKey, result);
                Feature? next = null;
                try { next = feat.GetNextFeature() as Feature; } catch { next = null; }
                feat = next;
            }

            return result;
        }

        private static void CollectMateRecursive(Feature feat, string chainKey, List<MateSnap> result)
        {
            try
            {
                if (feat.GetSpecificFeature2() is Mate2 mate)
                {
                    MateSnap? snap = ReadMate(feat, mate);
                    if (snap != null && snap.Entities.Any(e =>
                            string.Equals(NameKey(e.Comp), chainKey, StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Add(snap);
                    }
                }
            }
            catch { }

            Feature? sub = null;
            try { sub = feat.GetFirstSubFeature() as Feature; } catch { sub = null; }
            while (sub != null)
            {
                CollectMateRecursive(sub, chainKey, result);
                Feature? next = null;
                try { next = sub.GetNextSubFeature() as Feature; } catch { next = null; }
                sub = next;
            }
        }

        private static MateSnap? ReadMate(Feature feat, Mate2 mate)
        {
            var item = new MateSnap { Name = feat.Name?.Trim() ?? "" };
            try { item.MateType = mate.Type; } catch { return null; }
            try { item.Alignment = mate.Alignment; } catch { }
            try { item.Flipped = mate.Flipped; } catch { }

            int count;
            try { count = mate.GetMateEntityCount(); } catch { return null; }
            for (int i = 0; i < count; i++)
            {
                MateEntity2? entity = null;
                try { entity = mate.MateEntity(i) as MateEntity2; } catch { continue; }
                if (entity == null) continue;
                Component2? comp = null;
                object? reference = null;
                int refType = 0;
                try { comp = entity.ReferenceComponent as Component2; } catch { }
                try { reference = entity.Reference; } catch { }
                try { refType = entity.ReferenceType; } catch { }
                double[] pars = Array.Empty<double>();
                try
                {
                    object? rawParams = entity.EntityParams;
                    if (rawParams is double[] arr)
                    {
                        pars = arr;
                    }
                    else if (rawParams is object[] objs && objs.Length >= 3)
                    {
                        pars = new double[objs.Length];
                        for (int k = 0; k < objs.Length; k++)
                        {
                            pars[k] = Convert.ToDouble(objs[k]);
                        }
                    }
                }
                catch { }
                if (comp == null || reference == null) continue;
                item.Entities.Add((comp, reference, refType, pars));
            }

            return item.Entities.Count >= 2 ? item : null;
        }

        private static Component2? FindLatestMatching(AssemblyDoc asmDoc, string keyword)
        {
            object[]? raw = null;
            try { raw = asmDoc.GetComponents(false) as object[]; } catch { }
            Component2? best = null;
            int bestId = int.MinValue;
            if (raw == null) return null;
            foreach (object obj in raw)
            {
                if (obj is not Component2 comp) continue;
                string name = comp.Name2?.Trim() ?? "";
                if (name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) < 0) continue;
                int id = 0;
                try { id = comp.GetID(); } catch { }
                if (best == null || id > bestId)
                {
                    best = comp;
                    bestId = id;
                }
            }

            return best;
        }

        private static List<double> Cluster(List<double> sorted, double gapMm)
        {
            var centers = new List<double>();
            if (sorted.Count == 0) return centers;
            double sum = sorted[0];
            int n = 1;
            double last = sorted[0];
            for (int i = 1; i < sorted.Count; i++)
            {
                if (sorted[i] - last > gapMm)
                {
                    centers.Add(sum / n);
                    sum = sorted[i];
                    n = 1;
                }
                else
                {
                    sum += sorted[i];
                    n++;
                }

                last = sorted[i];
            }

            centers.Add(sum / n);
            return centers;
        }

        private static double Radial(double[] pMm, double[] originM, double[] axis)
        {
            double dx = pMm[0] / 1000.0 - originM[0];
            double dy = pMm[1] / 1000.0 - originM[1];
            double dz = pMm[2] / 1000.0 - originM[2];
            double t = dx * axis[0] + dy * axis[1] + dz * axis[2];
            double rx = dx - t * axis[0];
            double ry = dy - t * axis[1];
            double rz = dz - t * axis[2];
            return Math.Sqrt(rx * rx + ry * ry + rz * rz) * 1000.0;
        }

        private static double Axial(double[] pMm, double[] originM, double[] axis)
        {
            double dx = pMm[0] / 1000.0 - originM[0];
            double dy = pMm[1] / 1000.0 - originM[1];
            double dz = pMm[2] / 1000.0 - originM[2];
            return (dx * axis[0] + dy * axis[1] + dz * axis[2]) * 1000.0;
        }

        private static double[] AddScaled(double[] pMm, double[] axis, double offsetMm)
        {
            return new[]
            {
                pMm[0] + axis[0] * offsetMm,
                pMm[1] + axis[1] * offsetMm,
                pMm[2] + axis[2] * offsetMm
            };
        }

        private static double Dist(double[] a, double[] b)
        {
            double dx = a[0] - b[0];
            double dy = a[1] - b[1];
            double dz = a[2] - b[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static double Dot(double[] a, double[] b)
        {
            return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        }

        private static string NameKey(Component2 comp)
        {
            try
            {
                string n = comp.Name2?.Trim() ?? "";
                if (n.Length > 0) return n;
            }
            catch { }

            try { return "id:" + comp.GetID(); } catch { return ""; }
        }

        private static string ShortName(Component2 comp)
        {
            string n = comp.Name2?.Trim() ?? "";
            int slash = n.LastIndexOf('/');
            return slash >= 0 && slash < n.Length - 1 ? n.Substring(slash + 1) : n;
        }
    }
}
