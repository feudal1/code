using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    public static class square_tube_slot
    {
        readonly struct SlotLineSeg
        {
            public SlotLineSeg(double[] p0, double[] p1, int faceTag = -1)
            {
                P0 = p0;
                P1 = p1;
                FaceTag = faceTag;
            }

            public double[] P0 { get; }
            public double[] P1 { get; }
            public int FaceTag { get; }
        }

	private sealed class BodyPick
	{
		public ModelDoc2 PartDoc { get; }

		public Body2 Body { get; }

		public Component2? Component { get; }

		public BodyPick(ModelDoc2 partDoc, Body2 body, Component2? component)
		{
			PartDoc = partDoc;
			Body = body;
			Component = component;
		}
	}

	private sealed class MatingPair
	{
		public BodyPick Host { get; }

		public BodyPick Tool { get; }

		public Face2 HostFace { get; }

		public Face2 ToolFace { get; }

		public double OverlapAreaMm2 { get; }

		public MatingPair(BodyPick host, BodyPick tool, Face2 hostFace, Face2 toolFace, double overlapAreaMm2)
		{
			Host = host;
			Tool = tool;
			HostFace = hostFace;
			ToolFace = toolFace;
			OverlapAreaMm2 = overlapAreaMm2;
		}
	}

	private sealed class CoplanarFaceEntry
	{
		public BodyPick Pick { get; }

		public Face2 Face { get; }

		public double AreaMm2 { get; }

		public double[] PlanePointAsm { get; }

		public double[] NormalAsm { get; }

		public CoplanarFaceEntry(BodyPick pick, Face2 face, double areaMm2, double[] planePointAsm, double[] normalAsm)
		{
			Pick = pick;
			Face = face;
			AreaMm2 = areaMm2;
			PlanePointAsm = planePointAsm;
			NormalAsm = normalAsm;
		}
	}

	private const string LogPrefix = "[square_tube_slot]";

	private const double PlaneParallelDot = 0.985;

	private const double ExteriorPlaneDistanceTolM = 0.0005;

	private const double ExteriorNormalAlignMin = 0.2;

	private const double HostBoundsMarginMm = 3.0;

	private const double MinOverlapAreaMm2 = 20.0;

	private const double MinNoiseFaceAreaMm2 = 5.0;

	private const double MinSideFaceAreaMm2 = 500.0;

	private const double MaxEndFaceAreaMm2 = 600.0;

	private const double MinInsertEndFaceAreaMm2 = 100.0;

	private const double SlotPatchFaceAreaNominalMm2 = 75.0;

	private const double SlotPatchFaceAreaMinMm2 = 45.0;

	private const double SlotPatchFaceAreaMaxMm2 = 110.0;

	private const double MaxWallThicknessFromPartNameMm = 20.0;

	private const double TypicalSquareTubeWallMaxMm = 5.0;

	private const double SlotConnectorLengthMm = 10.0;

	private const double SlotThicknessInwardExtraMm = 1.0;

	private const double SlotConnectorOutwardExpandMm = 1.0;

	// 框形插槽：外框沿宿主长度方向 60mm × 截面方向 40mm；内框（保留小耳朵）10mm × 2mm
	private const double SlotFrameOuterLengthMm = 60.0;

	private const double SlotFrameOuterWidthMm = 40.0;

	private const double SlotPatchFaceLengthMm = 10.0;

	private const double SlotPatchFaceWidthMm = 2.0;

	private const double MacroDraftRad = 0.01745329251994;

	private const int SketchCreateLineMmDecimalPlaces = 4;

	private static bool? SlotSketchCreateLineUsesMeters;

	private static bool SlotSketchCreateLineAddToDb;

	// 方管插槽几何可视化弹窗开关：false=不弹窗(只写 JSON 文件), true=每次跑命令都弹窗
	// 调试时改成 true,调完改回 false。需要重启 SolidWorks 才会重新读到这个字段。
	private static bool _showSlotVisualizationPopup = false;

	private static string LogFileHint => PathHint(Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "SolidWorksAddinStudy", "plugin_runtime_log.txt"));

	private static double SlotCutThickMm(double thicknessMm)
	{
		return thicknessMm + 1.0;
	}

	private static double SlotCutSpanMm()
	{
		return 12.0;
	}

	private static double ResolveSlotPatchFaceNominalMm2(MatingPair mating)
	{
		if (mating.OverlapAreaMm2 >= MinOverlapAreaMm2)
		{
			return mating.OverlapAreaMm2;
		}
		return SlotPatchFaceAreaNominalMm2;
	}

	private static void GetSlotPatchFaceAreaRange(double nominalMm2, out double minMm2, out double maxMm2)
	{
		double scaleMin = SlotPatchFaceAreaMinMm2 / SlotPatchFaceAreaNominalMm2;
		double scaleMax = SlotPatchFaceAreaMaxMm2 / SlotPatchFaceAreaNominalMm2;
		minMm2 = Math.Max(MinNoiseFaceAreaMm2, nominalMm2 * scaleMin);
		maxMm2 = Math.Min(MaxEndFaceAreaMm2, nominalMm2 * scaleMax);
	}

	private static string PathHint(string path)
	{
		return path;
	}

	public static bool run(ISldWorks swApp, ModelDoc2 activeDoc)
	{
		Log("======== 方管插槽开始 ======== 日志文件: " + LogFileHint);
		if (swApp == null || activeDoc == null)
		{
			Log("中止：swApp 或 activeDoc 为空");
			return false;
		}
		int type = activeDoc.GetType();
		if (type != 1 && type != 2)
		{
			swApp.SendMsgToUser("请在零件或装配体中使用「方管插槽」。");
			return false;
		}
		Log("活动文档: " + activeDoc.GetTitle() + " (" + ((type == 1) ? "零件" : "装配体") + ")");
		if (!TryParseTwoBodySelections(swApp, activeDoc, out BodyPick pickA, out BodyPick pickB, out string error))
		{
			Log("选区解析失败: " + error);
			swApp.SendMsgToUser(error ?? "请选中两个实体。");
			return false;
		}
		Log("实体A: " + DescribePick(pickA));
		Log("实体B: " + DescribePick(pickB));
		MathUtility math = (MathUtility)swApp.GetMathUtility();
		if (!TryFindBestMatingPair(math, pickA, pickB, out MatingPair mating, out string error2))
		{
			Log("结合面失败: " + error2);
			swApp.SendMsgToUser(error2 + "\n\n诊断详情见:\n" + LogFileHint);
			return false;
		}
		Log($"结合面重叠≈{mating.OverlapAreaMm2:F1} mm²；宿主={mating.Host.PartDoc.GetTitle()} 工具={mating.Tool.PartDoc.GetTitle()}");
		if (!TryResolveHostPartFace(swApp, mating, out ModelDoc2 hostPartDoc, out Face2 hostPartFace, out string error3))
		{
			swApp.SendMsgToUser(error3 ?? "无法解析宿主零件面。");
			return false;
		}
		if (!TryGetWallThicknessMm(hostPartDoc, hostPartFace, mating.Host, mating.Tool, out double thicknessMm, out string error4))
		{
			swApp.SendMsgToUser(error4 ?? "无法取得壁厚。");
			return false;
		}
		if (!TryCreateSlotCut(swApp, math, hostPartDoc, hostPartFace, mating, thicknessMm, out string error5))
		{
			swApp.SendMsgToUser(error5 ?? "切除插槽失败。");
			return false;
		}
		Log($"方管插槽完成: {hostPartDoc.GetTitle()} 深 {thicknessMm:F2} mm");
		return true;
	}

	private static bool TryParseTwoBodySelections(ISldWorks swApp, ModelDoc2 activeDoc, out BodyPick? pickA, out BodyPick? pickB, out string? error)
	{
		pickA = null;
		pickB = null;
		error = null;
		SelectionMgr selectionMgr = (SelectionMgr)activeDoc.SelectionManager;
		int selectedObjectCount = selectionMgr.GetSelectedObjectCount2(-1);
		if (selectedObjectCount < 2)
		{
			error = "请先选中两个实体（Ctrl+点击第二个实体）。";
			return false;
		}
		List<BodyPick> list = new List<BodyPick>();
		HashSet<int> hashSet = new HashSet<int>();
		Log($"选区对象数={selectedObjectCount}");
		for (int i = 1; i <= selectedObjectCount; i++)
		{
			int selectedObjectType = selectionMgr.GetSelectedObjectType3(i, -1);
			Body2 body = null;
			switch (selectedObjectType)
			{
			case 76:
				body = selectionMgr.GetSelectedObject6(i, -1) as Body2;
				break;
			case 2:
				body = (selectionMgr.GetSelectedObject6(i, -1) as Face2)?.GetBody() as Body2;
				break;
			default:
				Log($"  忽略选区#{i} 类型={selectedObjectType}");
				break;
			}
			if (body == null)
			{
				continue;
			}
			int hashCode = body.GetHashCode();
			if (hashSet.Add(hashCode))
			{
				Component2 selectedObjectsComponent = selectionMgr.GetSelectedObjectsComponent3(i, -1);
				ModelDoc2 modelDoc = ResolvePartDoc(swApp, activeDoc, selectedObjectsComponent);
				if (modelDoc == null)
				{
					error = "无法解析所选实体所属的零件文档。";
					return false;
				}
				list.Add(new BodyPick(modelDoc, body, selectedObjectsComponent));
			}
		}
		if (list.Count < 2)
		{
			error = ((list.Count == 0) ? "未识别到实体；请直接选中两个实体（实体列表中的「实体」），不要只选组件。" : $"只识别到 {list.Count} 个实体，需要两个不同实体。");
			Log(error);
			return false;
		}
		pickA = list[0];
		pickB = list[1];
		return true;
	}

	private static ModelDoc2? ResolvePartDoc(ISldWorks swApp, ModelDoc2 activeDoc, Component2? comp)
	{
		if (activeDoc.GetType() == 1)
		{
			return activeDoc;
		}
		if (comp == null)
		{
			return null;
		}
		if (comp.GetModelDoc2() is ModelDoc2 result)
		{
			return result;
		}
		string text = comp.GetPathName() ?? "";
		if (string.IsNullOrEmpty(text))
		{
			return null;
		}
		try
		{
			int Errors = 0;
			int Warnings = 0;
			return swApp.OpenDoc6(text, 1, 1, "", ref Errors, ref Warnings);
		}
		catch (Exception ex)
		{
			Log("OpenDoc6 失败: " + ex.Message);
			return null;
		}
	}

	private static bool TryFindBestMatingPair(MathUtility math, BodyPick pickA, BodyPick pickB, out MatingPair? mating, out string? error)
	{
		mating = null;
		error = null;
		List<CoplanarFaceEntry> list = new List<CoplanarFaceEntry>();
		List<CoplanarFaceEntry> list2 = new List<CoplanarFaceEntry>();
		int num = CollectPlanarFaceEntries(math, pickA, list);
		int num2 = CollectPlanarFaceEntries(math, pickB, list2);
		Log($"扫描候选面：A={list.Count} B={list2.Count}（忽略 A={num} B={num2}）");
		LogFaceInventory(math, "A", list);
		LogFaceInventory(math, "B", list2);
		if (TryFindCoplanarMatingPair(math, list, list2, pickA, pickB, out MatingPair mating2, out string rejectReason))
		{
			Log($"共面配对：宿主侧≈{mating2.HostFace.GetArea() * 1000000.0:F0}mm² 插入端≈{mating2.ToolFace.GetArea() * 1000000.0:F0}mm² 重叠≈{mating2.OverlapAreaMm2:F1}mm²");
			mating = mating2;
			return true;
		}
		if (!string.IsNullOrEmpty(rejectReason))
		{
			Log("共面配对失败: " + rejectReason);
		}
		error = ((!string.IsNullOrEmpty(rejectReason)) ? "未识别到共面贴合的「宿主侧面 + 插入端面」；请确认两管已贴合并重新选择。" : "两实体未找到共面结合区域；请确认方管已贴合并重新选择。");
		return false;
	}

	private static int CollectPlanarFaceEntries(MathUtility math, BodyPick pick, List<CoplanarFaceEntry> entries)
	{
		int num = 0;
		List<Face2> list = new List<Face2>();
		foreach (Face2 face in EnumerateBodyFaces(pick.Body))
		{
			if (!list.Any((Face2 f) => ComObjectIdentityEquals(f, face)) && TryGetFacePlaneAnchor(face, out double[] normal, out double[] pointOnPlane))
			{
				double areaMm = face.GetArea() * 1000000.0;
				if (!IsCandidatePlanarFace(pick, face, normal, pointOnPlane, areaMm))
				{
					num++;
					continue;
				}
				list.Add(face);
				TransformVector(math, pick, normal, out normal);
				TransformPoint(math, pick, pointOnPlane, out pointOnPlane);
				entries.Add(new CoplanarFaceEntry(pick, face, areaMm, pointOnPlane, normal));
			}
		}
		return num;
	}

	private static bool IsCandidatePlanarFace(BodyPick pick, Face2 face, double[] normalPart, double[] planePointPart, double areaMm2)
	{
		if (areaMm2 < 5.0)
		{
			return false;
		}
		if (IsExteriorPlanarFace(pick, face, normalPart, planePointPart))
		{
			return true;
		}
		if (areaMm2 >= 500.0 && !IsLikelyTubeEndFace(pick, face))
		{
			return true;
		}
		return IsLikelyTubeEndFace(pick, face) && areaMm2 >= 20.0 && areaMm2 <= 600.0;
	}

	private static IEnumerable<CoplanarFaceEntry> DistinctFaceEntries(IEnumerable<CoplanarFaceEntry> source)
	{
		List<Face2> seen = new List<Face2>();
		foreach (CoplanarFaceEntry entry in source)
		{
			if (!seen.Any((Face2 f) => ComObjectIdentityEquals(f, entry.Face)))
			{
				seen.Add(entry.Face);
				yield return entry;
			}
		}
	}

	private static void LogFaceInventory(MathUtility math, string tag, List<CoplanarFaceEntry> entries)
	{
		if (entries.Count == 0)
		{
			Log("  候选面" + tag + ": （无）");
			return;
		}
		foreach (CoplanarFaceEntry item in from x in DistinctFaceEntries(entries)
			orderby x.AreaMm2 descending
			select x)
		{
			string text = ClassifyTubeFaceRole(item.Pick, item.Face, item.AreaMm2);
			string text2 = FormatFacePlaneDiagnostic(item);
			if (ShouldLogDiagnosticFaceBounds(item.AreaMm2) && TryGetFaceAsmBoundsMm(math, item.Pick, item.Face, out double minXm, out double minYm, out double minZm, out double maxXm, out double maxYm, out double maxZm))
			{
				text2 = text2 + " " + FormatAsmBoundsBoxMm(minXm, minYm, minZm, maxXm, maxYm, maxZm);
			}
			Log($"  候选面{tag} {text} 面积={item.AreaMm2:F1} mm² {text2}");
		}
	}

	private static bool ShouldLogDiagnosticFaceBounds(double areaMm2)
	{
		if (areaMm2 >= 28000.0 && areaMm2 <= 35000.0)
		{
			return true;
		}
		return areaMm2 >= 130.0 && areaMm2 <= 220.0;
	}

	private static string FormatAsmBoundsBoxMm(double minXm, double minYm, double minZm, double maxXm, double maxYm, double maxZm)
	{
		return $"包围盒[装配] x=[{minXm:F1},{maxXm:F1}] y=[{minYm:F1},{maxYm:F1}] z=[{minZm:F1},{maxZm:F1}]";
	}

	private static string FormatFacePlaneDiagnostic(CoplanarFaceEntry entry)
	{
		string dominantNormalAxisLabel = GetDominantNormalAxisLabel(entry.NormalAsm);
		double pointCoordOnAxisMm = GetPointCoordOnAxisMm(entry.PlanePointAsm, dominantNormalAxisLabel);
		return $"[装配] 方向={dominantNormalAxisLabel} 值={pointCoordOnAxisMm:F1}mm";
	}

	private static string GetDominantNormalAxisLabel(double[] normal)
	{
		double num = Math.Abs(normal[0]);
		double num2 = Math.Abs(normal[1]);
		double num3 = Math.Abs(normal[2]);
		if (num2 >= num && num2 >= num3)
		{
			return "y";
		}
		if (num3 >= num && num3 >= num2)
		{
			return "z";
		}
		return "x";
	}

	private static double GetPointCoordOnAxisMm(double[] pointM, string axis)
	{
		if (1 == 0)
		{
		}
		double result = ((axis == "y") ? (pointM[1] * 1000.0) : ((!(axis == "z")) ? (pointM[0] * 1000.0) : (pointM[2] * 1000.0)));
		if (1 == 0)
		{
		}
		return result;
	}

	private static string ClassifyTubeFaceRole(BodyPick pick, Face2 face, double areaMm2)
	{
		if (IsLikelyTubeInsertEndFace(pick, face, areaMm2))
		{
			return "端面";
		}
		if (IsLikelyTubeSideFace(pick, face, areaMm2))
		{
			return "侧面";
		}
		return "其它";
	}

	private static bool IsLikelyTubeSideFace(BodyPick pick, Face2 face, double areaMm2)
	{
		return areaMm2 >= 500.0 && !IsLikelyTubeEndFace(pick, face);
	}

	private static bool IsLikelyTubeInsertEndFace(BodyPick pick, Face2 face, double areaMm2)
	{
		if (!IsLikelyTubeEndFace(pick, face) || areaMm2 < 20.0 || areaMm2 > 600.0)
		{
			return false;
		}
		if (areaMm2 >= 100.0)
		{
			return true;
		}
		if (areaMm2 >= 45.0 && areaMm2 <= 110.0)
		{
			return true;
		}
		double[] normal;
		double[] pointOnPlane;
		return TryGetFacePlaneAnchor(face, out normal, out pointOnPlane) && IsExteriorPlanarFace(pick, face, normal, pointOnPlane);
	}

	private static bool TryFindCoplanarMatingPair(MathUtility math, List<CoplanarFaceEntry> entriesA, List<CoplanarFaceEntry> entriesB, BodyPick pickA, BodyPick pickB, out MatingPair? mating, out string? rejectReason)
	{
		mating = null;
		rejectReason = null;
		double maxGapMm = 0.5;
		MatingPair best = null;
		double bestScore = double.NegativeInfinity;
		List<string> nearMisses = new List<string>();
		TryOrientation(pickA, entriesA, pickB, entriesB, "A宿主");
		TryOrientation(pickB, entriesB, pickA, entriesA, "B宿主");
		if (best == null)
		{
			rejectReason = ((nearMisses.Count > 0) ? string.Join("; ", nearMisses.Take(6)) : "无可用候选面配对");
			return false;
		}
		if (best.OverlapAreaMm2 < 20.0)
		{
			rejectReason = $"有效重叠 {best.OverlapAreaMm2:F1}mm² 过小";
			return false;
		}
		mating = best;
		return true;
		void TryOrientation(BodyPick hostPick, List<CoplanarFaceEntry> hostEntries, BodyPick toolPick, List<CoplanarFaceEntry> toolEntries, string tag)
		{
			List<CoplanarFaceEntry> list = (from e in DistinctFaceEntries(hostEntries.Where((CoplanarFaceEntry e) => IsLikelyTubeSideFace(e.Pick, e.Face, e.AreaMm2)))
				orderby e.AreaMm2 descending
				select e).ToList();
			List<CoplanarFaceEntry> list2 = (from e in DistinctFaceEntries(toolEntries.Where((CoplanarFaceEntry e) => IsLikelyTubeInsertEndFace(e.Pick, e.Face, e.AreaMm2)))
				orderby e.AreaMm2 descending
				select e).ToList();
			if (list.Count == 0 || list2.Count == 0)
			{
				string text = ((list.Count > 0) ? string.Join(", ", from f in list.Take(4)
					select $"{f.AreaMm2:F0}") : "-");
				string text2 = ((list2.Count > 0) ? string.Join(", ", from f in list2.Take(4)
					select $"{f.AreaMm2:F0}") : "-");
				nearMisses.Add($"{tag} 侧面={list.Count}[{text}] 端面={list2.Count}[{text2}]");
			}
			else
			{
				double num = double.MaxValue;
				string text3 = null;
				foreach (CoplanarFaceEntry item in list2)
				{
					foreach (CoplanarFaceEntry item2 in list)
					{
						MeasureCoplanarByAsmAxis(item2, item, out string axis, out double gapMm);
						double overlapMm;
						bool centerInside;
						double mateGapMm2;
						if (!TryCoplanarSameAsmAxis(item2, item, maxGapMm, out double mateGapMm, out axis))
						{
							if (gapMm < num)
							{
								num = gapMm;
								text3 = $"{tag} {axis}差={gapMm:F4}mm(限{maxGapMm:F4}) 侧={item2.AreaMm2:F0} {FormatFacePlaneDiagnostic(item2)} 端={item.AreaMm2:F0} {FormatFacePlaneDiagnostic(item)}";
							}
						}
						else if (!TryFaceEntriesMateOnPlane(math, item2, item, out overlapMm, out centerInside, out mateGapMm2))
						{
							nearMisses.Add($"{tag} 共面但投影失败 侧={item2.AreaMm2:F0} 端={item.AreaMm2:F0} 面距={mateGapMm:F2}mm");
						}
						else if (!centerInside && overlapMm < 20.0)
						{
							nearMisses.Add($"{tag} 重叠={overlapMm:F1}mm² 侧={item2.AreaMm2:F0} 端={item.AreaMm2:F0} 面距={mateGapMm:F2}mm");
						}
						else
						{
							double num2 = item2.AreaMm2 + overlapMm * 10.0 + 500000.0 - mateGapMm * 100.0;
							if (num2 > bestScore)
							{
								bestScore = num2;
								best = new MatingPair(item2.Pick, item.Pick, item2.Face, item.Face, Math.Max(overlapMm, item.AreaMm2));
							}
						}
					}
				}
				if (text3 != null)
				{
					nearMisses.Add(text3);
				}
			}
		}
	}

	private static void MeasureCoplanarByAsmAxis(CoplanarFaceEntry side, CoplanarFaceEntry end, out string axis, out double gapMm)
	{
		axis = GetDominantNormalAxisLabel(side.NormalAsm);
		string dominantNormalAxisLabel = GetDominantNormalAxisLabel(end.NormalAsm);
		if (axis != dominantNormalAxisLabel)
		{
			gapMm = double.MaxValue;
			return;
		}
		double pointCoordOnAxisMm = GetPointCoordOnAxisMm(side.PlanePointAsm, axis);
		double pointCoordOnAxisMm2 = GetPointCoordOnAxisMm(end.PlanePointAsm, axis);
		gapMm = Math.Abs(pointCoordOnAxisMm - pointCoordOnAxisMm2);
	}

	private static bool TryCoplanarSameAsmAxis(CoplanarFaceEntry side, CoplanarFaceEntry end, double maxGapMm, out double mateGapMm, out string axis)
	{
		mateGapMm = double.MaxValue;
		axis = GetDominantNormalAxisLabel(side.NormalAsm);
		if (Math.Abs(Dot3(side.NormalAsm, end.NormalAsm)) < 0.985)
		{
			return false;
		}
		MeasureCoplanarByAsmAxis(side, end, out axis, out mateGapMm);
		if (mateGapMm >= 8.988465674311579E+307)
		{
			return false;
		}
		return mateGapMm <= maxGapMm + 1E-06;
	}

	private static bool IsExteriorPlanarFace(BodyPick pick, Face2 face, double[] normalPart, double[] pointOnPlanePart)
	{
		if (!(pick.Body.GetBodyBox() is double[] array) || array.Length < 6)
		{
			return true;
		}
		double num = (array[0] + array[3]) * 0.5;
		double num2 = (array[1] + array[4]) * 0.5;
		double num3 = (array[2] + array[5]) * 0.5;
		double num4 = pointOnPlanePart[0] - num;
		double num5 = pointOnPlanePart[1] - num2;
		double num6 = pointOnPlanePart[2] - num3;
		double num7 = Math.Sqrt(num4 * num4 + num5 * num5 + num6 * num6);
		if (num7 < 1E-09)
		{
			return true;
		}
		double num8 = (normalPart[0] * num4 + normalPart[1] * num5 + normalPart[2] * num6) / num7;
		return num8 > 0.2;
	}

	private static bool TryFaceEntriesMateOnPlane(MathUtility math, CoplanarFaceEntry hostSide, CoplanarFaceEntry toolInsert, out double overlapMm2, out bool centerInside, out double mateGapMm, double maxMateGapMm = -1.0)
	{
		if (maxMateGapMm < 0.0)
		{
			maxMateGapMm = 0.5;
		}
		overlapMm2 = 0.0;
		centerInside = false;
		mateGapMm = double.MaxValue;
		double[] planePointAsm = hostSide.PlanePointAsm;
		double[] normalAsm = hostSide.NormalAsm;
		string dominantNormalAxisLabel = GetDominantNormalAxisLabel(normalAsm);
		mateGapMm = Math.Abs(GetPointCoordOnAxisMm(toolInsert.PlanePointAsm, dominantNormalAxisLabel) - GetPointCoordOnAxisMm(planePointAsm, dominantNormalAxisLabel));
		if (mateGapMm > maxMateGapMm + 1E-06)
		{
			return false;
		}
		if (!TryProjectFaceBoundsMmOnPlane(math, hostSide, planePointAsm, normalAsm, out var minU, out var maxU, out var minV, out var maxV))
		{
			return false;
		}
		minU -= 3.0;
		maxU += 3.0;
		minV -= 3.0;
		maxV += 3.0;
		if (!TryProjectFaceBoundsMmOnPlane(math, toolInsert, planePointAsm, normalAsm, out var minU2, out var maxU2, out var minV2, out var maxV2))
		{
			return false;
		}
		double num = 0.5 * (minU2 + maxU2);
		double num2 = 0.5 * (minV2 + maxV2);
		centerInside = num >= minU && num <= maxU && num2 >= minV && num2 <= maxV;
		double num3 = Math.Max(minU, minU2);
		double num4 = Math.Min(maxU, maxU2);
		double num5 = Math.Max(minV, minV2);
		double num6 = Math.Min(maxV, maxV2);
		if (num4 > num3 && num6 > num5)
		{
			overlapMm2 = (num4 - num3) * (num6 - num5);
		}
		return centerInside || overlapMm2 > 0.0;
	}

	private static bool TryProjectFaceBoundsMmOnPlane(MathUtility math, CoplanarFaceEntry entry, double[] planeOrigin, double[] planeNormal, out double minU, out double maxU, out double minV, out double maxV)
	{
		return TryProjectFaceBoundsMm(math, entry.Pick, entry.Face, planeOrigin, planeNormal, out minU, out maxU, out minV, out maxV);
	}

	private static string DescribePick(BodyPick pick)
	{
		string text = pick.PartDoc.GetTitle() ?? "?";
		string text2 = pick.Component?.Name2 ?? "(同零件/无组件)";
		string text3 = "";
		try
		{
			text3 = pick.Body.Name ?? "";
		}
		catch
		{
		}
		return "零件=" + text + " 组件=" + text2 + " 实体=" + text3;
	}

	private static bool TryResolveHostPartFace(ISldWorks swApp, MatingPair mating, out ModelDoc2 hostPartDoc, out Face2 hostPartFace, out string? error)
	{
		hostPartFace = mating.HostFace;
		error = null;
		hostPartDoc = mating.Host.PartDoc;
		Component2 component = mating.Host.Component;
		if (component != null && component.GetModelDoc2() is ModelDoc2 modelDoc)
		{
			hostPartDoc = modelDoc;
		}
		try
		{
			hostPartDoc.Visible = true;
		}
		catch
		{
		}
		int Errors = 0;
		swApp.ActivateDoc3(hostPartDoc.GetTitle(), UseUserPreferences: true, 1, ref Errors);
		hostPartDoc = ResolveSketchTargetDoc(swApp, hostPartDoc);
		Face2 face = null;
		if (component != null)
		{
			try
			{
				object corresponding = component.GetCorresponding((Entity)mating.HostFace);
				if (corresponding is Face2 face2)
				{
					face = face2;
				}
			}
			catch (Exception ex)
			{
				Log("GetCorresponding 宿主面: " + ex.Message);
			}
		}
		else
		{
			face = mating.HostFace;
		}
		if (face == null)
		{
			error = "无法映射宿主结合面到零件文档。";
			return false;
		}
		if (!TryRefreshFaceInPartDoc(hostPartDoc, component, mating.Host.Body, face, out hostPartFace))
		{
			hostPartFace = face;
			Log("宿主面：零件体内未匹配到同拓扑面，沿用 GetCorresponding 返回的 Face2");
		}
		else
		{
			Log("宿主面：已在零件体内刷新 Face2（与 GetCorresponding 同一拓扑）");
		}
		return true;
	}

	private static IEnumerable<Body2> EnumeratePartSolidBodies(ModelDoc2 partDoc)
	{
		List<Body2> list = new List<Body2>();
		if (partDoc.GetType() != 1)
		{
			return list;
		}
		try
		{
			if (((PartDoc)partDoc).GetBodies2(0, BVisibleOnly: true) is object[] array)
			{
				object[] array2 = array;
				foreach (object obj in array2)
				{
					if (obj is Body2 item)
					{
						list.Add(item);
					}
				}
			}
		}
		catch (Exception ex)
		{
			Log("EnumeratePartSolidBodies: " + ex.Message);
		}
		return list;
	}

	private static Body2? TryGetCorrespondingPartBody(Component2? comp, Body2 asmBody)
	{
		if (comp == null)
		{
			return null;
		}
		try
		{
			return comp.GetCorresponding((Entity)asmBody) as Body2;
		}
		catch (Exception ex)
		{
			Log("GetCorresponding 宿主实体: " + ex.Message);
			return null;
		}
	}

	private static bool TryRefreshFaceInPartDoc(ModelDoc2 partDoc, Component2? comp, Body2 asmBody, Face2 hintFace, out Face2 refreshed)
	{
		refreshed = hintFace;
		List<Body2> list = new List<Body2>();
		Body2 body = TryGetCorrespondingPartBody(comp, asmBody);
		if (body != null)
		{
			list.Add(body);
		}
		else
		{
			list.AddRange(EnumeratePartSolidBodies(partDoc));
		}
		foreach (Body2 item in list)
		{
			foreach (Face2 item2 in EnumerateBodyFaces(item))
			{
				if (ComObjectIdentityEquals(item2, hintFace))
				{
					refreshed = item2;
					return true;
				}
			}
		}
		if (!TryGetPlanarUnitNormal(hintFace, out double[] n) || !TryGetFaceCenter(hintFace, out double[] c))
		{
			return false;
		}
		double area = hintFace.GetArea();
		Face2 face = null;
		double num = double.MaxValue;
		foreach (Body2 item3 in list)
		{
			foreach (Face2 item4 in EnumerateBodyFaces(item3))
			{
				if (!TryGetPlanarUnitNormal(item4, out double[] n2))
				{
					continue;
				}
				double num2 = Math.Abs(n2[0] * n[0] + n2[1] * n[1] + n2[2] * n[2]);
				if (!(num2 < 0.99) && TryGetFaceCenter(item4, out double[] c2) && !(Math.Abs(SignedPlaneDistance(c2, c, n)) > 0.0001))
				{
					double num3 = Math.Abs(item4.GetArea() - area);
					if (num3 < num)
					{
						num = num3;
						face = item4;
					}
				}
			}
		}
		if (face == null)
		{
			return false;
		}
		refreshed = face;
		return true;
	}

	private static bool TryGetWallThicknessMm(ModelDoc2 hostPartDoc, Face2 hostPartFace, BodyPick host, BodyPick tool, out double thicknessMm, out string? error)
	{
		thicknessMm = 0.0;
		error = null;
		if (TryParseThicknessFromPartName(hostPartDoc.GetTitle(), out thicknessMm))
		{
			Log($"壁厚={thicknessMm:F2} mm（来源=宿主零件名）");
			return true;
		}
		if (TryParseThicknessFromPartName(tool.PartDoc.GetTitle(), out thicknessMm))
		{
			Log($"壁厚={thicknessMm:F2} mm（来源=工具零件名）");
			return true;
		}
		thicknessMm = get_thickness.run(hostPartDoc);
		if (thicknessMm > 0.1)
		{
			Log($"壁厚={thicknessMm:F2} mm（来源=属性/钣金）");
			return true;
		}
		Body2 body = TryFindPartBodyForFace(hostPartDoc, host.Component, host.Body, hostPartFace);
		if (body != null && TryInferWallThicknessFromBodyLineEdges(body, out thicknessMm))
		{
			Log($"壁厚={thicknessMm:F2} mm（来源=宿主方管线边）");
			return true;
		}
		if (TryInferWallThicknessFromBodyLineEdges(tool.Body, out thicknessMm))
		{
			Log($"壁厚={thicknessMm:F2} mm（来源=工具方管线边）");
			return true;
		}
		if (body != null && TryGetWallThicknessFromParallelFaces(body, hostPartFace, out thicknessMm))
		{
			Log($"壁厚={thicknessMm:F2} mm（来源=平行内侧面）");
			return true;
		}
		error = "无法确定壁厚：请检查切割清单/自定义属性「厚度」，或零件名含「40x40x2」类规格。";
		return false;
	}

	private static Body2? TryFindPartBodyForFace(ModelDoc2 partDoc, Component2? comp, Body2 asmBody, Face2 partFace)
	{
		Body2 body = TryGetCorrespondingPartBody(comp, asmBody);
		if (body != null)
		{
			return body;
		}
		foreach (Body2 item in EnumeratePartSolidBodies(partDoc))
		{
			foreach (Face2 item2 in EnumerateBodyFaces(item))
			{
				if (ComObjectIdentityEquals(item2, partFace))
				{
					return item;
				}
			}
		}
		return EnumeratePartSolidBodies(partDoc).FirstOrDefault();
	}

	private static bool TryGetWallThicknessFromParallelFaces(Body2 body, Face2 outerFace, out double thicknessMm)
	{
		thicknessMm = 0.0;
		if (!TryGetPlanarUnitNormal(outerFace, out double[] n))
		{
			return false;
		}
		if (!TryGetFaceCenter(outerFace, out double[] c))
		{
			return false;
		}
		double num = double.MaxValue;
		foreach (Face2 item in EnumerateBodyFaces(body))
		{
			if (ComObjectIdentityEquals(item, outerFace) || !TryGetPlanarUnitNormal(item, out double[] n2))
			{
				continue;
			}
			double num2 = n[0] * n2[0] + n[1] * n2[1] + n[2] * n2[2];
			if (!(num2 > -0.95) && TryGetFaceCenter(item, out double[] c2))
			{
				double num3 = Math.Abs(SignedPlaneDistance(c2, c, n));
				if (num3 > 0.0005 && num3 <= TypicalSquareTubeWallMaxMm / 1000.0 && num3 < num)
				{
					num = num3;
				}
			}
		}
		if (num < double.MaxValue)
		{
			thicknessMm = Math.Round(num * 1000.0, 2);
			return thicknessMm > 0.1;
		}
		return false;
	}

	private static bool TryInferWallThicknessFromBodyLineEdges(Body2 body, out double thicknessMm)
	{
		thicknessMm = 0.0;
		List<double> lengths = new List<double>();
		foreach (Face2 face in EnumerateBodyFaces(body))
		{
			CollectTypicalSquareTubeWallLineLengths(face, lengths);
		}
		return TryPickSmallestRepeatedLineLength(lengths, out thicknessMm);
	}

	private static bool TryInferWallThicknessFromFaceLineEdges(Face2 face, out double thicknessMm)
	{
		thicknessMm = 0.0;
		List<double> lengths = new List<double>();
		CollectTypicalSquareTubeWallLineLengths(face, lengths);
		return TryPickSmallestRepeatedLineLength(lengths, out thicknessMm);
	}

	private static bool TryInferWallThicknessFromPatchFaces(Face2 faceA, Face2 faceB, out double thicknessMm)
	{
		thicknessMm = 0.0;
		bool okA = TryInferWallThicknessFromFaceLineEdges(faceA, out double thickA);
		bool okB = TryInferWallThicknessFromFaceLineEdges(faceB, out double thickB);
		if (okA && okB)
		{
			thicknessMm = (Math.Abs(thickA - thickB) <= 0.25) ? ((thickA + thickB) * 0.5) : Math.Min(thickA, thickB);
			return true;
		}
		if (okA)
		{
			thicknessMm = thickA;
			return true;
		}
		if (okB)
		{
			thicknessMm = thickB;
			return true;
		}
		return false;
	}

	private static void CollectTypicalSquareTubeWallLineLengths(Face2 face, List<double> lengths)
	{
		foreach (Edge edge in EnumerateFaceEdges(face))
		{
			if (edge.GetCurve() is Curve curve && curve.IsLine())
			{
				double lenMm = GetEdgeLengthMeters(edge) * 1000.0;
				if (lenMm >= 1.0 && lenMm <= TypicalSquareTubeWallMaxMm)
				{
					lengths.Add(Math.Round(lenMm, 2));
				}
			}
		}
	}

	private static bool TryPickSmallestRepeatedLineLength(List<double> lengths, out double thicknessMm)
	{
		thicknessMm = 0.0;
		if (lengths.Count == 0)
		{
			return false;
		}
		List<(double lenMm, int count)> grouped = (from g in lengths.GroupBy((double l) => l)
			where g.Count() >= 2
			orderby g.Key
			select (lenMm: g.Key, count: g.Count())).ToList();
		if (grouped.Count > 0)
		{
			thicknessMm = grouped[0].lenMm;
			return true;
		}
		thicknessMm = lengths.Min();
		return thicknessMm >= 1.0;
	}

	private static bool TryParseThicknessFromPartName(string? title, out double thicknessMm)
	{
		thicknessMm = 0.0;
		if (string.IsNullOrWhiteSpace(title))
		{
			return false;
		}
		string text = StripPartTitleExtension(title.Trim());
		int num = text.IndexOf('x');
		if (num < 0)
		{
			num = text.IndexOf('X');
		}
		if (num > 0)
		{
			string s = text.Substring(0, num).Trim();
			if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && result > 0.05 && result <= MaxWallThicknessFromPartNameMm)
			{
				thicknessMm = result;
				return true;
			}
		}
		int num2 = text.LastIndexOf('x');
		if (num2 < 0)
		{
			num2 = text.LastIndexOf('X');
		}
		if (num2 < 0 || num2 >= text.Length - 1)
		{
			return false;
		}
		string afterLastX = text.Substring(num2 + 1).Trim();
		if (!TryParseLeadingNumber(afterLastX, out thicknessMm))
		{
			return false;
		}
		if (thicknessMm > MaxWallThicknessFromPartNameMm)
		{
			return false;
		}
		int xCount = text.Count(c => c == 'x' || c == 'X');
		if (xCount >= 2 && thicknessMm > 50.0)
		{
			return false;
		}
		return thicknessMm > 0.1;
	}

	private static string StripPartTitleExtension(string title)
	{
		int dot = title.LastIndexOf('.');
		if (dot <= 0 || dot >= title.Length - 1)
		{
			return title;
		}
		string ext = title.Substring(dot + 1);
		if (ext.Length <= 5 && ext.ToLowerInvariant().IndexOf('x') < 0 && ext.All(char.IsLetter))
		{
			return title.Substring(0, dot);
		}
		return title;
	}

	private static bool TryParseLeadingNumber(string text, out double value)
	{
		value = 0.0;
		if (string.IsNullOrEmpty(text))
		{
			return false;
		}
		int end = 0;
		while (end < text.Length && (char.IsDigit(text[end]) || text[end] == '.'))
		{
			end++;
		}
		if (end == 0)
		{
			return false;
		}
		return double.TryParse(text.Substring(0, end), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
	}

	private static bool TryCreateSlotCut(ISldWorks swApp, MathUtility math, ModelDoc2 hostPartDoc, Face2 hostPartFace, MatingPair mating, double thicknessMm, out string? error)
	{
		error = null;
		hostPartDoc = ResolveSketchTargetDoc(swApp, hostPartDoc);
		SlotSketchCreateLineUsesMeters = null;
		if (!TryGetPlanarUnitNormal(hostPartFace, out double[] n))
		{
			error = "宿主结合面不是平面。";
			return false;
		}
		if (!TryGetFaceCenter(hostPartFace, out double[] c))
		{
			error = "无法取得宿主面中心。";
			return false;
		}
		bool foundPatchFaces = TryCollectCoplanarSlotPatchFaces(math, mating, c, n, out Face2 faceA, out Face2 faceB, out List<Face2> allPatchCandidates, out string error2);
		// 不管成功还是失败，先把所有识别到的共面候选面dump出来做可视化诊断
		// （报错时也能看到到底找到了几个、位置对不对）。
		TryDumpCandidatePatchFacesForDiagnostics(math, mating, allPatchCandidates);
		if (!foundPatchFaces)
		{
			error = error2 ?? "未找到两个共面贴片端面。";
			return false;
		}
		if (TryInferWallThicknessFromPatchFaces(faceA, faceB, out double inferredMm)
			&& Math.Abs(inferredMm - thicknessMm) > 0.05)
		{
			Log($"壁厚修正: {thicknessMm:F2} → {inferredMm:F2} mm（来源=贴片端面边长）");
			thicknessMm = inferredMm;
		}
		if (!TryGetTwoThicknessLinesOnFace(math, mating, faceA, c, n, thicknessMm, 0, out var line, out var line2)
			|| !TryGetTwoThicknessLinesOnFace(math, mating, faceB, c, n, thicknessMm, 1, out var line3, out var line4))
		{
			error = "无法从两个贴片端面各取得两根板厚长度的边。";
			return false;
		}
		PairCrossFaceThicknessLines(line, line2, line3, line4, out var pair0OnA, out var pair0OnB, out var pair1OnA, out var pair1OnB);
		if (!TryCollectPatchFacePlaneSegments(math, mating, faceA, c, n, thicknessMm, 0, out List<SlotLineSeg> segsA, out _)
			|| !TryCollectPatchFacePlaneSegments(math, mating, faceB, c, n, thicknessMm, 1, out List<SlotLineSeg> segsB, out _))
		{
			error = "无法取得贴片端面线段。";
			return false;
		}
		// 计算两个 face 的中心（在宿主零件坐标中），用于确定各自矩形在宿主面上的位置
		double[] faceCenterA3D = Array.Empty<double>();
		double[] faceCenterB3D = Array.Empty<double>();
		if (TryGetFaceCenter(faceA, out double[] cA_raw))
		{
			TransformToolPointToHostPart(math, mating, cA_raw, out faceCenterA3D);
		}
		if (TryGetFaceCenter(faceB, out double[] cB_raw))
		{
			TransformToolPointToHostPart(math, mating, cB_raw, out faceCenterB3D);
		}
		if (faceCenterA3D.Length < 3 || faceCenterB3D.Length < 3)
		{
			error = "无法取得贴片面中心坐标，跳过。";
			return false;
		}
		List<SlotLineSeg> allToolSegments = segsA.Concat(segsB).ToList();
		double num = SlotCutThickMm(thicknessMm);
		double num2 = SlotCutSpanMm();
		Log($"插槽配对#1 跨面间距≈{MidpointDistanceMm(pair0OnA, pair0OnB):F2}mm " + $"#2≈{MidpointDistanceMm(pair1OnA, pair1OnB):F2}mm（切口 {num:F2}×{num2:F0}mm）");
		if (!TryEnterSketchOnHostFace(hostPartDoc, hostPartFace, out string error3))
		{
			error = error3 ?? "无法在宿主面上创建草图。";
			return false;
		}
		// 用 hostNormal 投影面中心：得到沿 hostNormal 方向的值（正值=host 面外侧，负值=host 面内侧）
		double faceProjPerpA = Dot3(faceCenterA3D, n);
		double faceProjPerpB = Dot3(faceCenterB3D, n);
		Log($"面中心 hostNormal 投影: A={faceProjPerpA * 1000:F1}mm B={faceProjPerpB * 1000:F1}mm n={FormatModelPointMm(n)}");
		int num3 = 0;
		// 2 个 registration 矩形：直接用上面已经跨面配对好的板厚边（pair0OnA/pair0OnB、
		// pair1OnA/pair1OnB）桥接 A、B 两个 patch face 之间的缝隙，尺寸不写死。
		if (!TryBuildRegistrationRectCorners(n, pair0OnA, pair0OnB, pair1OnA, pair1OnB, out double[][] topCorners, out double[][] bottomCorners, out string frameErr))
		{
			try
			{
				hostPartDoc.SketchManager.InsertSketch(UpdateEditRebuild: false);
			}
			catch
			{
			}
			error = frameErr ?? "Registration 矩形角点计算失败。";
			return false;
		}
		Log("2 个 registration 矩形（顶/底各一，跨过 patch face 间隙）");
		double[][] topRev = new[] { topCorners[0], topCorners[3], topCorners[2], topCorners[1] };
		double[][] bottomRev = new[] { bottomCorners[0], bottomCorners[3], bottomCorners[2], bottomCorners[1] };
		if (TryDrawClosedRectangle(math, hostPartDoc, topRev, "topReg", 2.0, 12.0))
		{
			num3++;
		}
		if (TryDrawClosedRectangle(math, hostPartDoc, bottomRev, "botReg", 2.0, 12.0))
		{
			num3++;
		}
		if (num3 < 2)
		{
			try
			{
				hostPartDoc.SketchManager.InsertSketch(UpdateEditRebuild: false);
			}
			catch
			{
			}
			error = "框形插槽草图绘制失败。";
			return false;
		}
		if (!TryGetActiveSketchFeatureName(hostPartDoc, out string name))
		{
			try
			{
				hostPartDoc.SketchManager.InsertSketch(UpdateEditRebuild: false);
			}
			catch
			{
			}
			error = "无法取得草图特征名。";
			return false;
		}
		hostPartDoc.SketchManager.InsertSketch(UpdateEditRebuild: false);
		hostPartDoc.EditRebuild3();
		// 写可视化数据：patch face 角点（红=工具原切口）+ 我画的 slot 角点（蓝）到 JSON
		try
		{
			TryDumpSlotVisualization(math, mating, faceA, faceB, topCorners, bottomCorners);
		}
		catch (Exception ex)
		{
			Log($"DumpSlotVisualization 异常（不影响主流程）: {ex.Message}");
		}
		double depthM = thicknessMm / 1000.0;
		if (!TryFeatureCutBlind(hostPartDoc, name, hostPartFace, depthM))
		{
			error = "切除拉伸失败。";
			return false;
		}
		hostPartDoc.EditRebuild3();
		return true;
	}

	private static bool TryCollectCoplanarSlotPatchFaces(MathUtility math, MatingPair mating, double[] hostOrigin, double[] hostNormal, out Face2 faceA, out Face2 faceB, out List<Face2> allCandidates, out string? error)
	{
		faceA = null;
		faceB = null;
		allCandidates = new List<Face2>();
		error = null;
		double nominalMm2 = ResolveSlotPatchFaceNominalMm2(mating);
		GetSlotPatchFaceAreaRange(nominalMm2, out double minAreaMm2, out double maxAreaMm2);
		// 面积下限仍然用来过滤掉毛刺/噪声小面；上限不再按"跟 nominal 面积相近"卡死——
		// 折弯件上几个插耳的面积可能彼此差很多（不像直方管两壁那么接近），
		// 真正判断"是否算贴片端面"的应该是朝向（跟宿主法向平行/反平行）+ 是否落在宿主平面上。
		double areaFloorMm2 = Math.Max(MinNoiseFaceAreaMm2, minAreaMm2 * 0.15);
		List<(Face2 face, double areaMm2, double areaDev)> list = new List<(Face2, double, double)>();
		int diagIndex = 0;
		foreach (Face2 item2 in EnumerateBodyFaces(mating.Tool.Body))
		{
			diagIndex++;
			double num = item2.GetArea() * 1000000.0;
			if (num < areaFloorMm2)
			{
				continue; // 太小的噪声面不值得诊断打印，直接跳过
			}
			if (!TryGetPlanarUnitNormal(item2, out double[] vHostLocal) || !TryGetFaceCenter(item2, out double[] pHostLocal))
			{
				Log($"  贴片候选#{diagIndex} 面积={num:F1}mm² 非平面或取不到面中心，跳过");
				continue;
			}
			TransformToolPointToHostPart(math, mating, pHostLocal, out pHostLocal);
			TransformToolVectorToHostPart(math, mating, vHostLocal, out vHostLocal);
			double dot = Dot3(vHostLocal, hostNormal);
			double distMm = Math.Abs(SignedPlaneDistance(pHostLocal, hostOrigin, hostNormal)) * 1000.0;
			bool orientOk = Math.Abs(dot) >= 0.985;
			bool distOk = distMm <= 0.55;
			bool accept = orientOk && distOk;
			Log($"  贴片候选#{diagIndex} 面积={num:F1}mm² 法向点积={dot:F3}（需≥0.985） 距宿主面={distMm:F2}mm（需≤0.55） → " + (accept ? "接受" : "拒绝"));
			if (accept)
			{
				allCandidates.Add(item2);
				double item = Math.Abs(num - nominalMm2);
				list.Add((item2, num, item));
			}
		}
		List<(Face2 face, double areaMm2, double areaDev)> list2 = new List<(Face2, double, double)>();
		List<Face2> list3 = new List<Face2>();
		foreach (var h in list.OrderBy<(Face2 face, double areaMm2, double areaDev), double>(x => x.areaDev))
		{
			if (!list3.Any((Face2 f) => ComObjectIdentityEquals(f, h.face)))
			{
				list3.Add(h.face);
				list2.Add(h);
			}
		}
		Log($"贴片端面候选（朝向/共面判定，参考面积≈{nominalMm2:F0}mm²）: {list2.Count} 个" + ((list2.Count > 0) ? (" [" + string.Join(", ", from x in list2.Take(6)
			select $"{x.areaMm2:F1}mm²") + "]") : ""));
		if (list2.Count > 2)
		{
			Log($"注意: 找到 {list2.Count} 个共面贴片端面（>2），当前切槽逻辑仍只用面积最接近参考值的 2 个；其余仅用于可视化诊断。");
		}
		if (list2.Count < 2)
		{
			error = $"未找到两个共面贴片端面（需要面积约 {nominalMm2:F0} mm²，当前 {list2.Count} 个）。";
			return false;
		}
		faceA = list2[0].face;
		faceB = list2[1].face;
		Log($"选用贴片端面 A≈{list2[0].areaMm2:F1}mm² B≈{list2[1].areaMm2:F1}mm²");

		// 防止 faceA 和 faceB 是同一物理面（拓扑去重失败时的几何兜底）
		if (ComObjectIdentityEquals(faceA, faceB))
		{
			error = "两个贴片端面候选是同一物理面（拓扑去重未生效），无法构建两个不同矩形。";
			return false;
		}
		// 关键检查：将两个面的中心投影到宿主平面局部坐标（u,v），若 2D 距离过小则说明它们在宿主平面上重叠
		if (TryGetFaceCenter(faceA, out double[] cA) && TryGetFaceCenter(faceB, out double[] cB))
		{
			TransformToolPointToHostPart(math, mating, cA, out cA);
			TransformToolPointToHostPart(math, mating, cB, out cB);
			ProjectPointToPlaneInPlace(cA, hostOrigin, hostNormal);
			ProjectPointToPlaneInPlace(cB, hostOrigin, hostNormal);
			BuildPlaneBasis(hostNormal, out double[] u, out double[] v);
			double uA = Dot3(cA, u) - Dot3(hostOrigin, u);
			double vA = Dot3(cA, v) - Dot3(hostOrigin, v);
			double uB = Dot3(cB, u) - Dot3(hostOrigin, u);
			double vB = Dot3(cB, v) - Dot3(hostOrigin, v);
			double dist2dMm = Math.Sqrt((uA - uB) * (uA - uB) + (vA - vB) * (vA - vB)) * 1000.0;
			if (dist2dMm < 5.0) // 宿主平面上 2D 距离 < 5mm 认为重叠
			{
				error = $"两个贴片端面候选投影到宿主平面后中心距仅 {dist2dMm:F1}mm（<5mm），属于同一位置，无法构建两个不同矩形。";
				return false;
			}
			Log($"贴片端面投影宿主平面后中心距={dist2dMm:F1}mm");
		}

		return true;
	}

	private static void TransformToolVectorToHostPart(MathUtility math, MatingPair mating, double[] vToolLocal, out double[] vHostLocal)
	{
		vHostLocal = Normalize3(vToolLocal);
		if (!SamePartDocument(mating.Host.PartDoc, mating.Tool.PartDoc))
		{
			MathTransform mathTransform = mating.Tool.Component?.Transform2;
			if (mathTransform != null)
			{
				MathVector mathVector = (MathVector)math.CreateVector(vToolLocal);
				mathVector = (MathVector)mathVector.MultiplyTransform(mathTransform);
				vHostLocal = Normalize3((double[])mathVector.ArrayData);
			}
			MathTransform mathTransform2 = mating.Host.Component?.Transform2;
			if (mathTransform2 != null)
			{
				MathTransform transformObjIn = (MathTransform)mathTransform2.Inverse();
				MathVector mathVector2 = (MathVector)math.CreateVector(vHostLocal);
				mathVector2 = (MathVector)mathVector2.MultiplyTransform(transformObjIn);
				vHostLocal = Normalize3((double[])mathVector2.ArrayData);
			}
		}
	}

	private static bool TryGetTwoThicknessLinesOnFace(MathUtility math, MatingPair mating, Face2 face, double[] hostOrigin, double[] hostNormal, double thicknessMm, int faceTag, out SlotLineSeg line0, out SlotLineSeg line1)
	{
		line0 = default(SlotLineSeg);
		line1 = default(SlotLineSeg);
		double num = Math.Max(thicknessMm * 0.55, 0.45);
		List<(SlotLineSeg, double)> list = new List<(SlotLineSeg, double)>();
		foreach (Edge item in EnumerateFaceEdges(face))
		{
			if (item.GetCurve() is Curve curve && curve.IsLine())
			{
				double num2 = GetEdgeLengthMeters(item) * 1000.0;
				double num3 = Math.Abs(num2 - thicknessMm);
				if (!(num3 > num) && TryEdgeToHostPlaneSegment(math, mating, item, hostOrigin, hostNormal, faceTag, out var seg))
				{
					list.Add((seg, num3));
				}
			}
		}
		if (list.Count < 2)
		{
			List<double> list2 = new List<double>();
			foreach (Edge item2 in EnumerateFaceEdges(face))
			{
				if (item2.GetCurve() is Curve curve2 && curve2.IsLine())
				{
					list2.Add(GetEdgeLengthMeters(item2) * 1000.0);
				}
			}
			string arg = ((list2.Count > 0) ? ("，直线边长≈[" + string.Join(", ", from x in list2
				orderby x
				select $"{x:F2}") + "]mm") : "");
			Log($"贴片端面板厚边不足: {list.Count} 根（需 2 根≈{thicknessMm:F2}mm{arg}）");
			return false;
		}
		List<(SlotLineSeg, double)> list3 = list.OrderBy<(SlotLineSeg, double), double>(((SlotLineSeg seg, double devMm) x) => x.devMm).Take(2).ToList();
		line0 = list3[0].Item1;
		line1 = list3[1].Item1;
		return true;
	}

	private static bool TryCollectPatchFacePlaneSegments(
		MathUtility math,
		MatingPair mating,
		Face2 face,
		double[] hostOrigin,
		double[] hostNormal,
		double thicknessMm,
		int faceTag,
		out List<SlotLineSeg> segments,
		out List<SlotLineSeg> connectorSegments)
	{
		segments = new List<SlotLineSeg>();
		connectorSegments = new List<SlotLineSeg>();
		double thickTolMm = Math.Max(thicknessMm * 0.55, 0.45);
		double connTolMm = Math.Max(SlotConnectorLengthMm * 0.55, 4.5);
		foreach (Edge edge in EnumerateFaceEdges(face))
		{
			if (edge.GetCurve() is not Curve curve || !curve.IsLine())
			{
				continue;
			}
			if (!TryEdgeToHostPlaneSegment(math, mating, edge, hostOrigin, hostNormal, faceTag, out SlotLineSeg seg))
			{
				continue;
			}
			double lenMm = GetEdgeLengthMeters(edge) * 1000.0;
			segments.Add(seg);
			if (Math.Abs(lenMm - SlotConnectorLengthMm) <= connTolMm)
			{
				connectorSegments.Add(seg);
			}
		}
		return segments.Count >= 3;
	}

	private static void PairCrossFaceThicknessLines(SlotLineSeg a0, SlotLineSeg a1, SlotLineSeg b0, SlotLineSeg b1, out SlotLineSeg pair0OnA, out SlotLineSeg pair0OnB, out SlotLineSeg pair1OnA, out SlotLineSeg pair1OnB)
	{
		double num = MidpointDistanceMm(a0, b0) + MidpointDistanceMm(a1, b1);
		double num2 = MidpointDistanceMm(a0, b1) + MidpointDistanceMm(a1, b0);
		if (num <= num2)
		{
			pair0OnA = a0;
			pair0OnB = b0;
			pair1OnA = a1;
			pair1OnB = b1;
		}
		else
		{
			pair0OnA = a0;
			pair0OnB = b1;
			pair1OnA = a1;
			pair1OnB = b0;
		}
	}

	private static double MidpointDistanceMm(SlotLineSeg a, SlotLineSeg b)
	{
		double[] a2 = MidPoint(a.P0, a.P1);
		double[] b2 = MidPoint(b.P0, b.P1);
		return PointDistance(a2, b2) * 1000.0;
	}

	private static bool TryGetSlotThickBoundaries(
		SlotLineSeg lineOnFaceA,
		SlotLineSeg lineOnFaceB,
		IReadOnlyList<SlotLineSeg> allToolSegments,
		int faceTag,
		out double[] dir,
		out double[] inwardThick,
		out double uOuter,
		out double uInner)
	{
		dir = Array.Empty<double>();
		inwardThick = Array.Empty<double>();
		uOuter = 0;
		uInner = 0;
		dir = AverageAlignedSegmentDirection(new[] { lineOnFaceA, lineOnFaceB });
		double[] thickDir = dir;
		double[][] pairPts = { lineOnFaceA.P0, lineOnFaceA.P1, lineOnFaceB.P0, lineOnFaceB.P1 };
		// 关键修复：只用同一面的线段来算边界，避免投影后不同面的线重叠导致 inwardThick 计算错误
		List<double[]> allPts = allToolSegments.Where(s => s.FaceTag == faceTag).SelectMany(s => new[] { s.P0, s.P1 }).ToList();
		if (allPts.Count < 4)
		{
			return false;
		}
		double[] toolCentroid = Centroid3(allPts);
		double uCent = Dot3(toolCentroid, thickDir);
		List<double> uPair = pairPts.Select(p => Dot3(p, thickDir)).ToList();
		double uLo = uPair.Min();
		double uHi = uPair.Max();
		if (Math.Abs(uHi - uLo) < 1e-9)
		{
			return false;
		}
		double outerU;
		double innerU;
		if (Math.Abs(uHi - uCent) >= Math.Abs(uLo - uCent))
		{
			outerU = uHi;
			innerU = uLo;
		}
		else
		{
			outerU = uLo;
			innerU = uHi;
		}
		uOuter = outerU;
		uInner = innerU;
		List<double[]> outerPts = pairPts.Where(p => Math.Abs(Dot3(p, thickDir) - outerU) <= Math.Abs(Dot3(p, thickDir) - innerU) + 1e-9).ToList();
		List<double[]> innerPts = pairPts.Where(p => Math.Abs(Dot3(p, thickDir) - innerU) + 1e-9 < Math.Abs(Dot3(p, thickDir) - outerU)).ToList();
		if (outerPts.Count == 0 || innerPts.Count == 0)
		{
			outerPts = new List<double[]> { pairPts[0] };
			innerPts = new List<double[]> { pairPts[2] };
		}
		double[] outerCentroid = Centroid3(outerPts);
		double[] innerCentroid = Centroid3(innerPts);
		inwardThick = Normalize3(new double[3]
		{
			innerCentroid[0] - outerCentroid[0],
			innerCentroid[1] - outerCentroid[1],
			innerCentroid[2] - outerCentroid[2],
		});
		if (Dot3(inwardThick, thickDir) < 0)
		{
			inwardThick = Negate3(inwardThick);
		}
		return Math.Abs(uInner - uOuter) > 1e-9;
	}

	private static double[] AverageAlignedSegmentDirection(IReadOnlyList<SlotLineSeg> segments)
	{
		double[] sum = { 0, 0, 0 };
		foreach (SlotLineSeg seg in segments)
		{
			double[] d = SegmentDirection(seg);
			if (Dot3(sum, sum) > 1e-12 && Dot3(d, sum) < 0)
			{
				d = Negate3(d);
			}
			sum[0] += d[0];
			sum[1] += d[1];
			sum[2] += d[2];
		}
		return Normalize3(sum);
	}

	private static double[] Centroid3(IReadOnlyList<double[]> points)
	{
		double sx = 0, sy = 0, sz = 0;
		foreach (double[] p in points)
		{
			sx += p[0];
			sy += p[1];
			sz += p[2];
		}
		double n = points.Count;
		return new[] { sx / n, sy / n, sz / n };
	}

	private static bool TryBuildCrossFaceSlotRectangle(
		SlotLineSeg lineOnFaceA,
		SlotLineSeg lineOnFaceB,
		IReadOnlyList<SlotLineSeg> allToolSegments,
		double[] planeNormal,
		double[] hostOrigin,
		double[] hostNormal,
		double thicknessMm,
		int faceTag,
		double[] faceCenterHost,
		out double[][] corners)
	{
		corners = Array.Empty<double[]>();
		if (!TryGetSlotThickBoundaries(lineOnFaceA, lineOnFaceB, allToolSegments, faceTag, out double[] dir, out double[] inwardThick, out double uOuter, out double uInner))
		{
			return false;
		}
		double[] midA = MidPoint(lineOnFaceA.P0, lineOnFaceA.P1);
		double[] midB = MidPoint(lineOnFaceB.P0, lineOnFaceB.P1);

		// 用 Cross(dir, n) 计算垂直于 n 和 dir 的方向（统一逻辑，不区分是否平行）
		// 关键：Cross(n, dir) 在 n=(0,1,0), dir=(1,0,0) 时会退化为与 n 共线；而 Cross(dir, n) = -Cross(n, dir) 永不为零且与 n 垂直
		double[] perp = Normalize3(Cross3(dir, planeNormal));
		if (Dot3(new[] { midB[0] - midA[0], midB[1] - midA[1], midB[2] - midA[2] }, perp) < 0)
		{
			perp = Negate3(perp);
		}
		if (!TryPickOuterInnerOnThickEdge(lineOnFaceA, dir, inwardThick, uOuter, perp, out double[] po, out double[] pi))
		{
			return false;
		}
		double expandM = SlotConnectorOutwardExpandMm / 1000.0;
		double cutThickM = SlotCutThickMm(thicknessMm) / 1000.0;
		double wInMin = double.NaN;
		// 2.2mm 方向：po 贴工具外包围框（inwardThick 最小值侧），向内切 cutThickM
		if (TryGetToolAxisExtents(allToolSegments, inwardThick, out wInMin, out _))
		{
			double wPo = Dot3(po, inwardThick);
			po = OffsetAlong(po, inwardThick, wInMin - wPo);
		}
		double[] piInner = OffsetAlong(po, inwardThick, cutThickM);

		// vSlot 定位：取 faceCenterHost 在宿主面内（perp 方向）上的投影并居中。
		// 旧实现用 faceProjPerp（=Dot3(midOnFaceA, hostNormal)）— mid0/mid1 都来自同一张 faceA 的中点，
		// 投影到 hostNormal 上几乎一样（实测 20.0mm vs 20.0mm），导致两个矩形完全重合。
		// 改用面中心在宿主面内的投影：两个贴片面在宿主平面上 2D 距离 ~41.2mm，能正确区分两个矩形。
		double vToolCenter = (faceCenterHost != null && faceCenterHost.Length >= 3) ? Dot3(faceCenterHost, perp) : double.NaN;
		if (double.IsNaN(vToolCenter))
		{
			Log($"矩形 vSlot 定位失败: faceCenterHost 无效（faceTag={faceTag}）");
			return false;
		}
		double vToolMin = vToolCenter - SlotConnectorLengthMm / 2000.0;
		double vToolMax = vToolMin + SlotConnectorLengthMm / 1000.0;
		double vLo = vToolMin - expandM;
		double vHi = vToolMax + expandM;
		double[] poA = OffsetAlong(po, perp, vLo - Dot3(po, perp));
		double[] poB = OffsetAlong(po, perp, vHi - Dot3(po, perp));
		// 内角从外角沿壁厚方向偏移，避免 perp 对齐时消掉壁厚分量
		double[] piA = OffsetAlong(poA, inwardThick, cutThickM);
		double[] piB = OffsetAlong(poB, inwardThick, cutThickM);
		corners = new[] { piA, poA, poB, piB };
		Log($"矩形锚点 po={FormatModelPointMm(po)} pi={FormatModelPointMm(pi)} piInner={FormatModelPointMm(piInner)} faceCenter={FormatModelPointMm(faceCenterHost)} wPo≈{Dot3(po, inwardThick) * 1000:F2} wInMin≈{wInMin * 1000:F2}mm vSlot≈[{vLo * 1000:F1},{vHi * 1000:F1}]mm vToolCenter≈{vToolCenter * 1000:F2}mm");
		return true;
	}

	private static bool TryPickOuterInnerOnThickEdge(
		SlotLineSeg thickEdge,
		double[] dir,
		double[] inwardThick,
		double uOuter,
		double[] perp,
		out double[] po,
		out double[] pi)
	{
		po = Array.Empty<double>();
		pi = Array.Empty<double>();
		double du0 = Math.Abs(Dot3(thickEdge.P0, dir) - uOuter);
		double du1 = Math.Abs(Dot3(thickEdge.P1, dir) - uOuter);
		if (du0 < du1 - 1e-9)
		{
			po = (double[])thickEdge.P0.Clone();
			pi = (double[])thickEdge.P1.Clone();
		}
		else if (du1 < du0 - 1e-9)
		{
			po = (double[])thickEdge.P1.Clone();
			pi = (double[])thickEdge.P0.Clone();
		}
		else
		{
			po = Dot3(thickEdge.P0, perp) <= Dot3(thickEdge.P1, perp) ? (double[])thickEdge.P0.Clone() : (double[])thickEdge.P1.Clone();
			pi = PointsNear(po, thickEdge.P0) ? (double[])thickEdge.P1.Clone() : (double[])thickEdge.P0.Clone();
		}
		if (Dot3(new[] { pi[0] - po[0], pi[1] - po[1], pi[2] - po[2] }, inwardThick) < 0)
		{
			(po, pi) = (pi, po);
		}
		return PointDistance(po, pi) > 1e-9;
	}

	private static bool PointsNear(double[] a, double[] b, double tolM = 1e-9) => PointDistance(a, b) <= tolM;

	private static bool TryGetToolAxisExtents(
		IReadOnlyList<SlotLineSeg> segments,
		double[] axis,
		out double min,
		out double max)
	{
		min = double.MaxValue;
		max = double.MinValue;
		foreach (SlotLineSeg seg in segments)
		{
			foreach (double[] p in new[] { seg.P0, seg.P1 })
			{
				double t = Dot3(p, axis);
				min = Math.Min(min, t);
				max = Math.Max(max, t);
			}
		}
		return min <= max;
	}

	private static bool TryGetSlotPerpBounds(
		SlotLineSeg lineOnFaceA,
		SlotLineSeg lineOnFaceB,
		IReadOnlyList<SlotLineSeg> allToolSegments,
		double[] perp,
		out double vMin,
		out double vMax)
	{
		vMin = double.MaxValue;
		vMax = double.MinValue;
		double[][] seedPts = { lineOnFaceA.P0, lineOnFaceA.P1, lineOnFaceB.P0, lineOnFaceB.P1 };
		const double touchTolM = 0.00008;
		foreach (SlotLineSeg seg in allToolSegments)
		{
			if (!SegmentTouchesAnyPoint(seg, seedPts, touchTolM))
			{
				continue;
			}
			foreach (double[] p in new[] { seg.P0, seg.P1 })
			{
				double v = Dot3(p, perp);
				vMin = Math.Min(vMin, v);
				vMax = Math.Max(vMax, v);
			}
		}
		if (vMin > vMax)
		{
			foreach (double[] p in seedPts)
			{
				double v = Dot3(p, perp);
				vMin = Math.Min(vMin, v);
				vMax = Math.Max(vMax, v);
			}
		}
		return vMin <= vMax;
	}

	private static bool SegmentTouchesAnyPoint(SlotLineSeg seg, double[][] points, double tolM)
	{
		foreach (double[] p in points)
		{
			if (PointDistance(p, seg.P0) <= tolM || PointDistance(p, seg.P1) <= tolM)
			{
				return true;
			}
		}
		return false;
	}

	private static void ClampPerpToToolBounds(
		IReadOnlyList<SlotLineSeg> allToolSegments,
		double[] perp,
		double expandM,
		ref double vLo,
		ref double vHi)
	{
		double vMin = double.MaxValue;
		double vMax = double.MinValue;
		foreach (SlotLineSeg seg in allToolSegments)
		{
			foreach (double[] p in new[] { seg.P0, seg.P1 })
			{
				double v = Dot3(p, perp);
				vMin = Math.Min(vMin, v);
				vMax = Math.Max(vMax, v);
			}
		}
		if (vMin > vMax)
		{
			return;
		}
		double allowLo = vMin - expandM;
		double allowHi = vMax + expandM;
		vLo = Math.Max(vLo, allowLo);
		vHi = Math.Min(vHi, allowHi);
	}

	private static double[] OffsetAlong(double[] p, double[] dir, double distM)
	{
		return new double[3]
		{
			p[0] + dir[0] * distM,
			p[1] + dir[1] * distM,
			p[2] + dir[2] * distM
		};
	}

	private static double[] Negate3(double[] v)
	{
		return new double[3]
		{
			0.0 - v[0],
			0.0 - v[1],
			0.0 - v[2]
		};
	}

	private static SlotLineSeg NormalizeSegmentToLength(SlotLineSeg seg, double lengthMm)
	{
		double num = lengthMm * 0.0005;
		double[] array = MidPoint(seg.P0, seg.P1);
		double[] array2 = SegmentDirection(seg);
		return new SlotLineSeg(new double[3]
		{
			array[0] - array2[0] * num,
			array[1] - array2[1] * num,
			array[2] - array2[2] * num
		}, new double[3]
		{
			array[0] + array2[0] * num,
			array[1] + array2[1] * num,
			array[2] + array2[2] * num
		});
	}

	private static double[] SegmentDirection(SlotLineSeg seg)
	{
		return Normalize3(new double[3]
		{
			seg.P1[0] - seg.P0[0],
			seg.P1[1] - seg.P0[1],
			seg.P1[2] - seg.P0[2]
		});
	}

	private static bool TryEdgeToHostPlaneSegment(MathUtility math, MatingPair mating, Edge edge, double[] hostOrigin, double[] hostNormal, int faceTag, out SlotLineSeg seg)
	{
		seg = default(SlotLineSeg);
		if (!TryGetEdgeEndPoints(edge, out double[] p, out double[] p2))
		{
			return false;
		}
		TransformToolPointToHostPart(math, mating, p, out p);
		TransformToolPointToHostPart(math, mating, p2, out p2);
		ProjectPointToPlaneInPlace(p, hostOrigin, hostNormal);
		ProjectPointToPlaneInPlace(p2, hostOrigin, hostNormal);
		seg = new SlotLineSeg(p, p2, faceTag);
		return true;
	}

	private static double[] MidPoint(double[] p0, double[] p1)
	{
		return new double[3]
		{
			(p0[0] + p1[0]) * 0.5,
			(p0[1] + p1[1]) * 0.5,
			(p0[2] + p1[2]) * 0.5
		};
	}

	private static double[] Sub3(double[] a, double[] b)
	{
		return new double[3] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
	}

	private static double Length3(double[] v)
	{
		return Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
	}

	private static double PointDistance(double[] a, double[] b)
	{
		double num = a[0] - b[0];
		double num2 = a[1] - b[1];
		double num3 = a[2] - b[2];
		return Math.Sqrt(num * num + num2 * num2 + num3 * num3);
	}

	private static string FormatModelPointMm(double[] p)
	{
		return (p == null || p.Length < 3) ? "?" : $"({p[0] * 1000.0:F1},{p[1] * 1000.0:F1},{p[2] * 1000.0:F1})";
	}

	private static string FormatSketchPointMm(double[] s)
	{
		return (s == null || s.Length < 3) ? "?" : $"({s[0] * 1000.0:F1},{s[1] * 1000.0:F1},{s[2] * 1000.0:F1})";
	}

	private static double SignedOffsetAlongPerpMm(double[] from, double[] to, double[] perp)
	{
		return Dot3(new double[3]
		{
			to[0] - from[0],
			to[1] - from[1],
			to[2] - from[2]
		}, perp) * 1000.0;
	}

	private static double[] SketchPointForCreateLine(double[] sketchMeters, bool apiCoordsInMeters)
	{
		if (sketchMeters == null || sketchMeters.Length < 3)
		{
			return new double[3];
		}
		double num = MmQuantize(sketchMeters[0]);
		double num2 = MmQuantize(sketchMeters[1]);
		double num3 = MmQuantize(sketchMeters[2]);
		return (!apiCoordsInMeters) ? new double[3] { num, num2, num3 } : new double[3]
		{
			num / 1000.0,
			num2 / 1000.0,
			num3 / 1000.0
		};
		static double MmQuantize(double coordMeters)
		{
			return Math.Round(coordMeters * 1000.0, 4, MidpointRounding.AwayFromZero);
		}
	}

	private static string FormatCreateLineArgs(double[] p)
	{
		return (p == null || p.Length < 3) ? "?" : $"({p[0]:G9},{p[1]:G9},{p[2]:G9})";
	}

	private static bool TryBuildTwoPatchSlotCorners(
		double[] faceCenterA3D,
		double[] faceCenterB3D,
		out double[][] innerACorners,
		out double[][] innerBCorners,
		out string? error)
	{
		innerACorners = null!;
		innerBCorners = null!;
		error = null;
		// 2 个耳朵矩形（10×2mm），各自居中放在 patch face 中心上。
		// 长边沿宿主局部 Z（看上去"上下"），短边沿 X（看上去"左右"）。
		double[] lineDir = new double[3] { 0.0, 0.0, 1.0 };
		double[] perpDir = new double[3] { 1.0, 0.0, 0.0 };
		double halfInnerLen = SlotPatchFaceLengthMm / 2000.0;
		double halfInnerWid = SlotPatchFaceWidthMm / 2000.0;
		innerACorners = BuildInnerRectCorners(faceCenterA3D, lineDir, perpDir, halfInnerLen, halfInnerWid);
		innerBCorners = BuildInnerRectCorners(faceCenterB3D, lineDir, perpDir, halfInnerLen, halfInnerWid);
		return true;
	}

	// 直接复用已经跨面配对好的板厚边（pair0OnA↔pair0OnB、pair1OnA↔pair1OnB，
	// 即 TryGetTwoThicknessLinesOnFace + PairCrossFaceThicknessLines 的结果），
	// 把 A 上的板厚边和 B 上与它对应的板厚边直接连成矩形（桥接两个 patch face 之间的缝隙）。
	// 不再从面上重新猜测"2mm 短边"、不再用写死的宽/高——矩形的两条边长
	// = 两条真实板厚边本身的长度（≈实际壁厚），跨缝宽度 = 两条边之间的真实距离。
	private static bool TryBuildRegistrationRectCorners(
		double[] hostNormal,
		SlotLineSeg pair0OnA,
		SlotLineSeg pair0OnB,
		SlotLineSeg pair1OnA,
		SlotLineSeg pair1OnB,
		out double[][] topCorners,
		out double[][] bottomCorners,
		out string? error)
	{
		topCorners = null!;
		bottomCorners = null!;
		error = null;

		BuildPlaneBasis(hostNormal, out double[] u, out double[] v);

		// 用 v 坐标判断 pair0 和 pair1 谁在"上"谁在"下"（跟之前 topReg/botReg 的含义一致）
		double PairV(SlotLineSeg a, SlotLineSeg b)
		{
			double[] midA = MidPoint(a.P0, a.P1);
			double[] midB = MidPoint(b.P0, b.P1);
			return Dot3(MidPoint(midA, midB), v);
		}
		bool pair0IsTop = PairV(pair0OnA, pair0OnB) >= PairV(pair1OnA, pair1OnB);
		SlotLineSeg topA = pair0IsTop ? pair0OnA : pair1OnA;
		SlotLineSeg topB = pair0IsTop ? pair0OnB : pair1OnB;
		SlotLineSeg botA = pair0IsTop ? pair1OnA : pair0OnA;
		SlotLineSeg botB = pair0IsTop ? pair1OnB : pair0OnB;

		// 顶/底两条配对线沿管长方向（v）各有一个"外侧"端点（贴着 patch 最外缘的尖角，
		// 需要贴边、不能动）和一个"内侧"端点（朝管长中间那侧）。外侧端点保持不动，
		// 只把内侧端点再往中间拉伸 1mm——是"拉长线段"，不是整条线平移。
		double insetV = SlotThicknessInwardExtraMm / 1000.0;
		// 顶：v 值大的端点是外侧（贴边不动），v 值小的端点是内侧（往 -v 方向拉伸延长）
		topA = StretchSegInward(topA, v, outerIsMaxV: true, insetV);
		topB = StretchSegInward(topB, v, outerIsMaxV: true, insetV);
		// 底：v 值小的端点是外侧（贴边不动），v 值大的端点是内侧（往 +v 方向拉伸延长）
		botA = StretchSegInward(botA, v, outerIsMaxV: false, insetV);
		botB = StretchSegInward(botB, v, outerIsMaxV: false, insetV);

		if (!TryBuildBridgeQuad(topA, topB, out topCorners))
		{
			error = "无法从顶部板厚配对线构建 registration 矩形（端点异常）。";
			return false;
		}
		if (!TryBuildBridgeQuad(botA, botB, out bottomCorners))
		{
			error = "无法从底部板厚配对线构建 registration 矩形（端点异常）。";
			return false;
		}

		double topEdgeLenMm = PointDistance(topCorners[0], topCorners[1]) * 1000.0;
		double topGapMm = PointDistance(topCorners[1], topCorners[2]) * 1000.0;
		double botEdgeLenMm = PointDistance(bottomCorners[0], bottomCorners[1]) * 1000.0;
		double botGapMm = PointDistance(bottomCorners[1], bottomCorners[2]) * 1000.0;
		Log($"Registration 矩形（复用跨面板厚配对线 pair0/pair1，无写死尺寸）: " +
			$"上 边长≈{topEdgeLenMm:F2}mm 跨缝≈{topGapMm:F2}mm  下 边长≈{botEdgeLenMm:F2}mm 跨缝≈{botGapMm:F2}mm " +
			$"n=({hostNormal[0]:F2},{hostNormal[1]:F2},{hostNormal[2]:F2})");
		return true;
	}

	// 把 A 上的一条板厚边（lineA: P0-P1）和它在 B 上的配对边（lineB: P0-P1）直接连成一个四边形。
	// 按端点最近邻匹配 P0↔P0/P1↔P1 还是 P0↔P1/P1↔P0，避免连出自相交的"蝴蝶结"四边形。
	// 两条边各自再往自己所在 patch 内部延伸 SlotThicknessInwardExtraMm（默认 1mm），
	// 不再刚好卡在两个 patch face 的边界线上——保证跟两侧实体都有实际重叠。
	private static bool TryBuildBridgeQuad(SlotLineSeg lineA, SlotLineSeg lineB, out double[][] corners)
	{
		corners = null!;
		if (lineA.P0 == null || lineA.P1 == null || lineB.P0 == null || lineB.P1 == null)
		{
			return false;
		}
		double dStraight = PointDistance(lineA.P0, lineB.P0) + PointDistance(lineA.P1, lineB.P1);
		double dCrossed = PointDistance(lineA.P0, lineB.P1) + PointDistance(lineA.P1, lineB.P0);
		double[] bNearP0 = (dStraight <= dCrossed) ? lineB.P0 : lineB.P1;
		double[] bNearP1 = (dStraight <= dCrossed) ? lineB.P1 : lineB.P0;

		// A→B 桥接方向：A 边中点指向 B 边中点。A 端往反方向（远离 B，深入 A 自身）
		// 延伸 1mm；B 端往正方向（远离 A，深入 B 自身）延伸 1mm。
		double[] aMid = MidPoint(lineA.P0, lineA.P1);
		double[] bMid = MidPoint(bNearP0, bNearP1);
		double[] aToB = Normalize3(new double[]
		{
			bMid[0] - aMid[0],
			bMid[1] - aMid[1],
			bMid[2] - aMid[2]
		});
		double insetM = SlotThicknessInwardExtraMm / 1000.0;
		double[] aP0 = OffsetPoint(lineA.P0, aToB, -insetM);
		double[] aP1 = OffsetPoint(lineA.P1, aToB, -insetM);
		double[] bP1 = OffsetPoint(bNearP1, aToB, insetM);
		double[] bP0 = OffsetPoint(bNearP0, aToB, insetM);

		// 顺序：A.P0 → A.P1 → B(对应 A.P1 的点) → B(对应 A.P0 的点) → 回到 A.P0，四边形不自交
		corners = new[] { aP0, aP1, bP1, bP0 };
		return true;
	}

	private static double[] OffsetPoint(double[] p, double[] dir, double distM)
	{
		return new double[]
		{
			p[0] + dir[0] * distM,
			p[1] + dir[1] * distM,
			p[2] + dir[2] * distM
		};
	}

	// 把线段的"内侧"端点沿 v 轴再拉伸 distM，"外侧"端点保持不动（贴边）。
	// outerIsMaxV=true：v 值大的端点是外侧（不动），v 值小的端点是内侧，往 -v 方向拉伸。
	// outerIsMaxV=false：v 值小的端点是外侧（不动），v 值大的端点是内侧，往 +v 方向拉伸。
	private static SlotLineSeg StretchSegInward(SlotLineSeg seg, double[] v, bool outerIsMaxV, double distM)
	{
		double v0 = Dot3(seg.P0, v);
		double v1 = Dot3(seg.P1, v);
		bool p0IsOuter = outerIsMaxV ? (v0 >= v1) : (v0 <= v1);
		double[] inwardDir = outerIsMaxV
			? new double[] { -v[0], -v[1], -v[2] }
			: v;
		if (p0IsOuter)
		{
			double[] newP1 = OffsetPoint(seg.P1, inwardDir, distM);
			return new SlotLineSeg(seg.P0, newP1, seg.FaceTag);
		}
		double[] newP0 = OffsetPoint(seg.P0, inwardDir, distM);
		return new SlotLineSeg(newP0, seg.P1, seg.FaceTag);
	}

	// 诊断用：不管后面切槽逻辑成不成功，先把 TryCollectCoplanarSlotPatchFaces 找到的
	// 所有共面候选面（可能 0/1/2/3...个）dump 成 JSON，方便 render_slot_viz.py 可视化确认
	// "共面识别"这一步本身对不对（尤其是 >2 个插面的折弯件场景）。
	// 写到跟 TryDumpSlotVisualization 相同的 slot_visualization.json 里，key 为
	// "candidatePatchFaces"：[{"index":1,"areaMm2":..,"segs":[...]}, ...]。
	// 注意：这是整份覆盖写入。如果后面流程走通并调用了 TryDumpSlotVisualization，
	// 那次写入会覆盖掉这里的诊断数据（换成更完整的 patchFaceA/B+registration 矩形）；
	// 只有中途失败、没走到 TryDumpSlotVisualization 时，这份诊断 JSON 才会保留在磁盘上。
	private static void TryDumpCandidatePatchFacesForDiagnostics(MathUtility math, MatingPair mating, List<Face2> candidates)
	{
		var candidateGroups = new List<(string Label, string Color, List<(double[] P0, double[] P1)> Segs)>();
		try
		{
			string jsonPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "slot_visualization.json");
			var sb = new System.Text.StringBuilder();
			sb.Append("{\n");
			sb.Append("  \"candidatePatchFaces\": [\n");
			string[] palette = { "#d62728", "#1f77b4", "#2ca02c", "#9467bd", "#ff7f0e", "#8c564b" };
			for (int i = 0; i < candidates.Count; i++)
			{
				Face2 face = candidates[i];
				double areaMm2 = 0.0;
				try { areaMm2 = face.GetArea() * 1000000.0; } catch { }
				List<(double[] p0, double[] p1)> segs = new List<(double[], double[])>();
				try
				{
					object[] edges = (object[])face.GetEdges();
					foreach (object obj in edges)
					{
						if (obj is Edge e && TryGetEdgeEndPoints(e, out double[] p0, out double[] p1))
						{
							TransformToolPointToHostPart(math, mating, p0, out double[] hp0);
							TransformToolPointToHostPart(math, mating, p1, out double[] hp1);
							segs.Add((hp0, hp1));
						}
					}
				}
				catch (Exception ex)
				{
					Log($"DumpCandidatePatchFaces #{i + 1} 取边异常: {ex.Message}");
				}
				sb.Append("    {\"index\": " + (i + 1) + ", \"areaMm2\": " + areaMm2.ToString("F2", CultureInfo.InvariantCulture) + ", \"segs\": " + JsonSegments(segs) + "}");
				sb.Append((i < candidates.Count - 1) ? ",\n" : "\n");
				candidateGroups.Add(($"面{i + 1}·", palette[i % palette.Length], segs));
			}
			sb.Append("  ]\n");
			sb.Append("}\n");
			System.IO.File.WriteAllText(jsonPath, sb.ToString(), System.Text.Encoding.UTF8);
			Log($"DumpCandidatePatchFaces → {jsonPath}（{candidates.Count} 个共面候选面，仅诊断用，不含 registration 矩形）");
		}
		catch (Exception ex)
		{
			Log($"DumpCandidatePatchFaces 异常（不影响主流程）: {ex.Message}");
		}

		try
		{
			UploadSlotVisualizationSvg(mating, candidateGroups, "slot_diagnostic_candidates");
		}
		catch (Exception ex)
		{
			Log($"DumpCandidatePatchFaces 入库异常（不影响主流程）: {ex.Message}");
		}
	}

	// 调试用：把 patch face 边（红=工具原切口，每条边的头尾点）+ slot 矩形边（蓝=我画的槽，每条边的头尾点）
	// 写到 JSON，给 HTML 可视化页用。每条边独立输出，不排序不猜测。
	private static void TryDumpSlotVisualization(
		MathUtility math,
		MatingPair mating,
		Face2 faceA,
		Face2 faceB,
		double[][] topCorners,
		double[][] bottomCorners)
	{
		// patch face A 边列表（每条边 {p0, p1}，宿主局部坐标）
		List<(double[] p0, double[] p1)> patchASegs = new List<(double[], double[])>();
		try
		{
			object[] edgesA = (object[])faceA.GetEdges();
			foreach (object obj in edgesA)
			{
				if (obj is Edge e && TryGetEdgeEndPoints(e, out double[] p0, out double[] p1))
				{
					TransformToolPointToHostPart(math, mating, p0, out double[] hp0);
					TransformToolPointToHostPart(math, mating, p1, out double[] hp1);
					patchASegs.Add((hp0, hp1));
				}
			}
		}
		catch (Exception ex)
		{
			Log($"DumpSlot patchA 取边异常: {ex.Message}");
		}
		List<(double[] p0, double[] p1)> patchBSegs = new List<(double[], double[])>();
		try
		{
			object[] edgesB = (object[])faceB.GetEdges();
			foreach (object obj in edgesB)
			{
				if (obj is Edge e && TryGetEdgeEndPoints(e, out double[] p0, out double[] p1))
				{
					TransformToolPointToHostPart(math, mating, p0, out double[] hp0);
					TransformToolPointToHostPart(math, mating, p1, out double[] hp1);
					patchBSegs.Add((hp0, hp1));
				}
			}
		}
		catch (Exception ex)
		{
			Log($"DumpSlot patchB 取边异常: {ex.Message}");
		}
		// 2 个 registration 矩形边：按角点顺序连成 4 条边
		List<(double[] p0, double[] p1)> topSegs = BuildSlotSegments(topCorners);
		List<(double[] p0, double[] p1)> bottomSegs = BuildSlotSegments(bottomCorners);
		// 写 JSON
		var sb = new System.Text.StringBuilder();
		sb.Append("{\n");
		sb.Append("  \"patchFaceA\": " + JsonSegments(patchASegs) + ",\n");
		sb.Append("  \"patchFaceB\": " + JsonSegments(patchBSegs) + ",\n");
		sb.Append("  \"topRegRect\": " + JsonSegments(topSegs) + ",\n");
		sb.Append("  \"botRegRect\": " + JsonSegments(bottomSegs) + "\n");
		sb.Append("}\n");
		string jsonPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "slot_visualization.json");
		System.IO.File.WriteAllText(jsonPath, sb.ToString(), System.Text.Encoding.UTF8);
		Log($"DumpSlotVisualization → {jsonPath}（patchA {patchASegs.Count} 边, patchB {patchBSegs.Count} 边, topReg {topSegs.Count} 边, botReg {bottomSegs.Count} 边）");
		try
		{
			UploadSlotVisualizationSvg(
				mating,
				new List<(string Label, string Color, List<(double[] P0, double[] P1)> Segs)>
				{
					("A", "#d62728", patchASegs),
					("B", "#d62728", patchBSegs),
					("top", "#1f77b4", topSegs),
					("bot", "#1f77b4", bottomSegs),
				},
				"slot_result");
		}
		catch (Exception ex)
		{
			Log($"DumpSlotVisualization 入库异常（不影响主流程）: {ex.Message}");
		}
		if (!_showSlotVisualizationPopup)
		{
			Log($"DumpSlotVisualization → 弹窗已禁用（_showSlotVisualizationPopup=false），如需打开请改源码后重编插件");
			return;
		}
		// 弹窗：内联 HTML，写到临时文件，用默认浏览器打开
		try
		{
			string html = BuildSlotVizHtml(sb.ToString());
			string htmlPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "slot_visualization.html");
			System.IO.File.WriteAllText(htmlPath, html, System.Text.Encoding.UTF8);
			System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
			{
				FileName = htmlPath,
				UseShellExecute = true
			});
			Log($"DumpSlotVisualization → 弹窗: {htmlPath}");
		}
		catch (Exception ex)
		{
			Log($"DumpSlotVisualization 弹窗失败: {ex.Message}");
		}
	}

	/// <summary>
	/// 把方管插槽几何（每组一个颜色+若干线段）渲染成 SVG 并写入本机可视化库（与折弯标注共用同一个库，
	/// source="square_tube_slot"），这样网页「可视化」页里也能看到方管插槽的历史记录。失败只打日志。
	/// </summary>
	private static void UploadSlotVisualizationSvg(
		MatingPair mating,
		List<(string Label, string Color, List<(double[] P0, double[] P1)> Segs)> groups,
		string kind)
	{
		string svg = BuildSlotVizSvg(groups);
		if (string.IsNullOrWhiteSpace(svg))
		{
			Log($"UploadSlotVisualizationSvg({kind})：无可绘制线段，跳过入库");
			return;
		}

		string partPath = "";
		try { partPath = mating?.Host?.PartDoc?.GetPathName()?.Trim() ?? ""; } catch { }
		bool uploaded = BendDimVisualizationStore.UploadSvg(
			BendDimVisualizationStore.SourceSquareTubeSlot,
			kind,
			svg,
			partPath: partPath);
		Log($"UploadSlotVisualizationSvg({kind}) → {(uploaded ? "已入库" : "入库失败")}");
	}

	/// <summary>
	/// 参考 BuildSlotVizHtml 里的 JS 画图逻辑，用纯 C# 直接生成一份等价的 SVG 字符串（可直接入库/网页展示），
	/// 不再依赖浏览器执行 JS。取每个点的 X/Z（宿主局部坐标，米→mm），红=工具原切口，蓝=我画的 slot。
	/// </summary>
	private static string BuildSlotVizSvg(List<(string Label, string Color, List<(double[] P0, double[] P1)> Segs)> groups)
	{
		const double PxPerMm = 14.0;
		const double PaddingMm = 6.0;
		string Inv(double v) => v.ToString("F3", CultureInfo.InvariantCulture);
		double Px(double mmValue) => mmValue * PxPerMm;

		var allPoints = new List<(double X, double Z)>();
		foreach (var g in groups)
		{
			foreach (var (p0, p1) in g.Segs)
			{
				allPoints.Add((p0[0] * 1000.0, p0[2] * 1000.0));
				allPoints.Add((p1[0] * 1000.0, p1[2] * 1000.0));
			}
		}

		if (allPoints.Count == 0)
		{
			return "";
		}

		double minX = allPoints.Min(p => p.X) - PaddingMm;
		double maxX = allPoints.Max(p => p.X) + PaddingMm;
		double minZ = allPoints.Min(p => p.Z) - PaddingMm;
		double maxZ = allPoints.Max(p => p.Z) + PaddingMm;
		double w = (maxX - minX) * PxPerMm;
		double h = (maxZ - minZ) * PxPerMm;

		var sb = new System.Text.StringBuilder();
		sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"" + Inv(w) + "\" height=\"" + Inv(h)
			+ "\" viewBox=\"" + Inv(Px(minX)) + " " + Inv(Px(minZ)) + " " + Inv(w) + " " + Inv(h)
			+ "\" style=\"background:#fff;font-family:'Microsoft YaHei',sans-serif\">\n");
		sb.Append("<rect x=\"" + Inv(Px(minX)) + "\" y=\"" + Inv(Px(minZ)) + "\" width=\"" + Inv(w) + "\" height=\"" + Inv(h) + "\" fill=\"#fff\"/>\n");

		for (double gx = Math.Floor(minX / 5.0) * 5.0; gx <= maxX; gx += 5.0)
			sb.Append("<line x1=\"" + Inv(Px(gx)) + "\" y1=\"" + Inv(Px(minZ)) + "\" x2=\"" + Inv(Px(gx)) + "\" y2=\"" + Inv(Px(maxZ)) + "\" stroke=\"#eee\" stroke-width=\"0.3\"/>\n");
		for (double gz = Math.Floor(minZ / 5.0) * 5.0; gz <= maxZ; gz += 5.0)
			sb.Append("<line x1=\"" + Inv(Px(minX)) + "\" y1=\"" + Inv(Px(gz)) + "\" x2=\"" + Inv(Px(maxX)) + "\" y2=\"" + Inv(Px(gz)) + "\" stroke=\"#eee\" stroke-width=\"0.3\"/>\n");

		foreach (var g in groups)
		{
			for (int i = 0; i < g.Segs.Count; i++)
			{
				double[] p0 = g.Segs[i].P0;
				double[] p1 = g.Segs[i].P1;
				double ax = p0[0] * 1000.0, az = p0[2] * 1000.0;
				double bx = p1[0] * 1000.0, bz = p1[2] * 1000.0;
				double len = Math.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az));
				sb.Append("<line x1=\"" + Inv(Px(ax)) + "\" y1=\"" + Inv(Px(az)) + "\" x2=\"" + Inv(Px(bx)) + "\" y2=\"" + Inv(Px(bz)) + "\" stroke=\"" + g.Color + "\" stroke-width=\"1.4\"/>\n");
				sb.Append("<circle cx=\"" + Inv(Px(ax)) + "\" cy=\"" + Inv(Px(az)) + "\" r=\"3.5\" fill=\"#fff\" stroke=\"" + g.Color + "\" stroke-width=\"1.2\"/>\n");
				sb.Append("<circle cx=\"" + Inv(Px(bx)) + "\" cy=\"" + Inv(Px(bz)) + "\" r=\"3.5\" fill=\"#fff\" stroke=\"" + g.Color + "\" stroke-width=\"1.2\"/>\n");
				double mx = (ax + bx) / 2.0, mz = (az + bz) / 2.0;
				double dx = bx - ax, dz = bz - az;
				double nx = -dz, nd = dx;
				double nl = Math.Sqrt(nx * nx + nd * nd);
				if (nl < 1e-9) nl = 1;
				nx /= nl; nd /= nl;
				double ox = mx + nx * 1.2, oz = mz + nd * 1.2;
				string label = System.Security.SecurityElement.Escape(g.Label + (i + 1) + " L=" + len.ToString("F2", CultureInfo.InvariantCulture) + "mm");
				sb.Append("<text x=\"" + Inv(Px(ox)) + "\" y=\"" + Inv(Px(oz)) + "\" text-anchor=\"middle\" dominant-baseline=\"central\" font-size=\"9\" font-weight=\"600\" fill=\"" + g.Color + "\">" + label + "</text>\n");
			}
		}

		sb.Append("<text x=\"" + Inv(Px(minX + 1)) + "\" y=\"" + Inv(Px(maxZ - 1.5)) + "\" text-anchor=\"start\" font-size=\"10\" fill=\"#888\">+X (方管长向) &#8594;</text>\n");
		sb.Append("<text x=\"" + Inv(Px(maxX - 1)) + "\" y=\"" + Inv(Px(minZ + 1.5)) + "\" text-anchor=\"end\" font-size=\"10\" fill=\"#888\">&#8593; +Z (截面短边)</text>\n");
		sb.Append("</svg>\n");
		return sb.ToString();
	}

	private static List<(double[] p0, double[] p1)> BuildSlotSegments(double[][] slotCorners)
	{
		// 4 个角按 [c0→c1→c2→c3→c0] 顺序连成 4 条边
		var segs = new List<(double[], double[])>();
		if (slotCorners == null) return segs;
		for (int i = 0; i < slotCorners.Length; i++)
		{
			double[] a = slotCorners[i];
			double[] b = slotCorners[(i + 1) % slotCorners.Length];
			if (a == null || b == null) continue;
			segs.Add((a, b));
		}
		return segs;
	}

	private static string JsonSegments(List<(double[] p0, double[] p1)> segs)
	{
		var sb = new System.Text.StringBuilder();
		sb.Append("[");
		for (int i = 0; i < segs.Count; i++)
		{
			if (i > 0) sb.Append(", ");
			double[] a = segs[i].p0;
			double[] b = segs[i].p1;
			sb.Append($"{{\"p0\":[{a[0] * 1000.0:F3}, {a[1] * 1000.0:F3}, {a[2] * 1000.0:F3}], \"p1\":[{b[0] * 1000.0:F3}, {b[1] * 1000.0:F3}, {b[2] * 1000.0:F3}]}}");
		}
		sb.Append("]");
		return sb.ToString();
	}

	private static string BuildSlotVizHtml(string json)
	{
		var sb = new System.Text.StringBuilder();
		sb.AppendLine("<!doctype html><html lang=\"zh\"><head><meta charset=\"utf-8\"/>");
		sb.AppendLine("<title>方管插槽几何可视化</title>");
		sb.AppendLine("<style>");
		sb.AppendLine("body{font-family:Microsoft YaHei,sans-serif;margin:12px;background:#fafafa;color:#222}");
		sb.AppendLine("h1{font-size:18px;margin:0 0 8px 0}");
		sb.AppendLine(".legend{display:flex;gap:18px;margin-bottom:8px;font-size:14px}");
		sb.AppendLine(".swatch{display:inline-block;width:24px;height:4px;vertical-align:middle;margin-right:6px}");
		sb.AppendLine(".swatch.red{background:#d62728}.swatch.blue{background:#1f77b4}");
		sb.AppendLine("#svgwrap{background:#fff;border:1px solid #ccc;display:inline-block}");
		sb.AppendLine("svg{display:block}.label{font-size:11px;font-weight:600;pointer-events:none}");
		sb.AppendLine(".label.red{fill:#d62728}.label.blue{fill:#1f77b4}");
		sb.AppendLine(".grid{stroke:#eee;stroke-width:0.3}");
		sb.AppendLine(".small{font-size:10px;fill:#888}");
		sb.AppendLine("</style></head><body>");
		sb.AppendLine("<h1>方管插槽几何可视化（红=工具原切口 patch face 实际边，蓝=我画的 slot 实际边）</h1>");
		sb.AppendLine("<div class=\"legend\">");
		sb.AppendLine("<span><span class=\"swatch red\"></span>patch face (工具原切口, 实际边)</span>");
		sb.AppendLine("<span><span class=\"swatch blue\"></span>slot 矩形 (宿主上画的, 实际边)</span>");
		sb.AppendLine("</div><div id=\"svgwrap\"></div>");
		sb.AppendLine("<script>");
		sb.AppendLine("const DATA = " + json + ";");
		sb.AppendLine("const PADDING=6,PX_PER_MM=14;");
		sb.AppendLine("function mm(v){return v*PX_PER_MM}");
		sb.AppendLine("function p2(s){return{x:s[0],z:s[2]}}");
		sb.AppendLine("function el(tag,attrs,parent){var e=document.createElementNS('http://www.w3.org/2000/svg',tag);for(var k in attrs)e.setAttribute(k,attrs[k]);if(parent)parent.appendChild(e);return e}");
		sb.AppendLine("function dist(a,b){return Math.hypot(b.x-a.x,b.z-a.z)}");
		// 收集所有点确定画布
		sb.AppendLine("var pts=[];function collect(segs){segs.forEach(s=>{pts.push(p2(s.p0));pts.push(p2(s.p1))})}");
		sb.AppendLine("[DATA.patchFaceA,DATA.patchFaceB,DATA.topRegRect,DATA.botRegRect].forEach(collect);");
		sb.AppendLine("var xs=pts.map(p=>p.x),zs=pts.map(p=>p.z);");
		sb.AppendLine("var minX=Math.min.apply(null,xs)-PADDING,maxX=Math.max.apply(null,xs)+PADDING;");
		sb.AppendLine("var minZ=Math.min.apply(null,zs)-PADDING,maxZ=Math.max.apply(null,zs)+PADDING;");
		sb.AppendLine("var W=(maxX-minX)*PX_PER_MM,H=(maxZ-minZ)*PX_PER_MM;");
		sb.AppendLine("var svg=el('svg',{width:W,height:H,viewBox:mm(minX)+' '+mm(minZ)+' '+W+' '+H});");
		// 网格
		sb.AppendLine("for(var gx=Math.floor(minX/5)*5;gx<=maxX;gx+=5){el('line',{x1:mm(gx),y1:mm(minZ),x2:mm(gx),y2:mm(maxZ),class:'grid'},svg)}");
		sb.AppendLine("for(var gz=Math.floor(minZ/5)*5;gz<=maxZ;gz+=5){el('line',{x1:mm(minX),y1:mm(gz),x2:mm(maxX),y2:mm(gz),class:'grid'},svg)}");
		// 画边集合
		sb.AppendLine("function drawSegs(segs,color,prefix){");
		sb.AppendLine("  segs.forEach((s,i)=>{");
		sb.AppendLine("    var a=p2(s.p0),b=p2(s.p1);");
		sb.AppendLine("    var len=dist(a,b);");
		// 画线
		sb.AppendLine("    el('line',{x1:mm(a.x),y1:mm(a.z),x2:mm(b.x),y2:mm(b.z),stroke:color,'stroke-width':1.4},svg);");
		// 头尾圆点 + 坐标
		sb.AppendLine("    el('circle',{cx:mm(a.x),cy:mm(a.z),r:3.5,fill:'#fff',stroke:color,'stroke-width':1.2},svg);");
		sb.AppendLine("    el('circle',{cx:mm(b.x),cy:mm(b.z),r:3.5,fill:'#fff',stroke:color,'stroke-width':1.2},svg);");
		// 边编号 + 长度，标在中点附近
		sb.AppendLine("    var mx=(a.x+b.x)/2,mz=(a.z+b.z)/2;");
		sb.AppendLine("    var dx=b.x-a.x,dz=b.z-a.z;");
		sb.AppendLine("    var nx=-dz,nd=dx;var nl=Math.hypot(nx,nd)||1;nx/=nl;nd/=nl;");
		// 取中点向外偏移 1.5mm（按线段方向自动选择）
		sb.AppendLine("    var ox=mx+nx*1.2,oz=mz+nd*1.2;");
		sb.AppendLine("    var lt=el('text',{x:mm(ox),y:mm(oz),'text-anchor':'middle','dominant-baseline':'central','font-size':9,'font-weight':600,fill:color});");
		sb.AppendLine("    lt.textContent=prefix+(i+1)+' L='+len.toFixed(2)+'mm';");
		sb.AppendLine("    svg.appendChild(lt);");
		sb.AppendLine("  });");
		sb.AppendLine("}");
		sb.AppendLine("function safeDraw(name,color,prefix){if(!DATA[name]){console.warn('skip:',name);return}drawSegs(DATA[name],color,prefix)}");
		sb.AppendLine("safeDraw('patchFaceA','#d62728','A');");
		sb.AppendLine("safeDraw('patchFaceB','#d62728','B');");
		sb.AppendLine("safeDraw('topRegRect','#1f77b4','top');");
		sb.AppendLine("safeDraw('botRegRect','#1f77b4','bot');");
		// 轴标签
		sb.AppendLine("var xl=el('text',{x:mm(minX+1),y:mm(maxZ-1.5),'text-anchor':'start','font-size':10,fill:'#888'});xl.textContent='+X (方管长向) →';svg.appendChild(xl);");
		sb.AppendLine("var zl=el('text',{x:mm(maxX-1),y:mm(minZ+1.5),'text-anchor':'end','font-size':10,fill:'#888'});zl.textContent='↑ +Z (截面短边)';svg.appendChild(zl);");
		sb.AppendLine("document.getElementById('svgwrap').appendChild(svg);");
		sb.AppendLine("</script></body></html>");
		return sb.ToString();
	}

	private static double[][] BuildInnerRectCorners(double[] center, double[] lineDir, double[] perpDir, double halfLen, double halfWid)
	{
		return new[]
		{
			OffsetAlong(OffsetAlong(center, lineDir, -halfLen), perpDir, -halfWid),
			OffsetAlong(OffsetAlong(center, lineDir, +halfLen), perpDir, -halfWid),
			OffsetAlong(OffsetAlong(center, lineDir, +halfLen), perpDir, +halfWid),
			OffsetAlong(OffsetAlong(center, lineDir, -halfLen), perpDir, +halfWid),
		};
	}

	private static bool TryDrawClosedRectangle(MathUtility math, ModelDoc2 hostPartDoc, double[][] corners, string tag, double thicknessMm, double connectorMm)
	{
		if (corners.Length < 4)
		{
			return false;
		}
		Log("矩形" + tag + " 模型角点(mm): c0=" + FormatModelPointMm(corners[0]) + " c1=" + FormatModelPointMm(corners[1]) + " c2=" + FormatModelPointMm(corners[2]) + " c3=" + FormatModelPointMm(corners[3]));
		double[][] array = new double[4][];
		for (int i = 0; i < 4; i++)
		{
			if (!TryModelPointToSketch(hostPartDoc, math, corners[i], out array[i]))
			{
				return false;
			}
		}
		bool? slotSketchCreateLineUsesMeters = SlotSketchCreateLineUsesMeters;
		double[] lens;
		double[] sketchLens;
		if (slotSketchCreateLineUsesMeters.HasValue)
		{
			bool valueOrDefault = slotSketchCreateLineUsesMeters == true;
			if (TryDrawClosedRectangleOnce(hostPartDoc, corners, array, tag, thicknessMm, connectorMm, valueOrDefault, SlotSketchCreateLineAddToDb, out lens, out sketchLens, out string modeLabel))
			{
				Log("矩形" + tag + " CreateLine 模式=" + modeLabel + "（缓存）");
				return true;
			}
			SlotSketchCreateLineUsesMeters = null;
		}
		(bool, bool)[] array2 = new(bool, bool)[4]
		{
			(true, true),
			(true, false),
			(false, false),
			(false, true)
		};
		(bool, bool)[] array3 = array2;
		for (int j = 0; j < array3.Length; j++)
		{
			(bool, bool) tuple = array3[j];
			slotSketchCreateLineUsesMeters = SlotSketchCreateLineUsesMeters;
			if (slotSketchCreateLineUsesMeters.HasValue)
			{
				bool valueOrDefault2 = slotSketchCreateLineUsesMeters == true;
				if (valueOrDefault2 == tuple.Item1 && SlotSketchCreateLineAddToDb == tuple.Item2)
				{
					continue;
				}
			}
			if (TryDrawClosedRectangleOnce(hostPartDoc, corners, array, tag, thicknessMm, connectorMm, tuple.Item1, tuple.Item2, out lens, out sketchLens, out string modeLabel2))
			{
				SlotSketchCreateLineUsesMeters = tuple.Item1;
				SlotSketchCreateLineAddToDb = tuple.Item2;
				Log("矩形" + tag + " CreateLine 模式=" + modeLabel2);
				return true;
			}
		}
		Log("矩形" + tag + " CreateLine 全部模式失败");
		return false;
	}

	private static void RollbackSketchSegments(ModelDoc2 doc, IReadOnlyList<object> segments)
	{
		for (int num = segments.Count - 1; num >= 0; num--)
		{
			TryDeleteSketchSegment(doc, segments[num]);
		}
	}

	private static void TryDeleteSketchSegment(ModelDoc2 doc, object? segObj)
	{
		if (!(segObj is SketchSegment sketchSegment))
		{
			return;
		}
		try
		{
			doc.ClearSelection2(All: true);
			if (sketchSegment.Select4(Append: false, null))
			{
				doc.EditDelete();
			}
		}
		catch
		{
		}
	}

	private static double TryGetCreatedSegmentLengthMm(object? segObj)
	{
		if (segObj is SketchSegment sketchSegment)
		{
			try
			{
				return sketchSegment.GetLength() * 1000.0;
			}
			catch
			{
			}
		}
		return double.NaN;
	}

	private static bool SegmentLengthMatches(double actualMm, double expectedMm, double tolMm)
	{
		return !double.IsNaN(actualMm) && Math.Abs(actualMm - expectedMm) <= tolMm;
	}

	private static bool TryDrawClosedRectangleOnce(ModelDoc2 hostPartDoc, double[][] corners, double[][] sketchCorners, string tag, double thicknessMm, double connectorMm, bool apiCoordsInMeters, bool addToDb, out double[] lens, out double[] sketchLens, out string modeLabel)
	{
		lens = new double[4];
		sketchLens = new double[4];
		modeLabel = string.Format("{0} AddToDB={1}", apiCoordsInMeters ? "米" : "毫米", addToDb);
		bool addToDB = false;
		try
		{
			addToDB = hostPartDoc.SketchManager.AddToDB;
		}
		catch
		{
		}
		List<object> list = new List<object>();
		try
		{
			hostPartDoc.SketchManager.AddToDB = addToDb;
			double[][] array = new double[4][];
			for (int i = 0; i < 4; i++)
			{
				array[i] = SketchPointForCreateLine(sketchCorners[i], apiCoordsInMeters);
			}
			for (int j = 0; j < 4; j++)
			{
				lens[j] = PointDistance(corners[j], corners[(j + 1) % 4]) * 1000.0;
				sketchLens[j] = PointDistance(sketchCorners[j], sketchCorners[(j + 1) % 4]) * 1000.0;
			}
			double thickTol = Math.Max(thicknessMm * 0.2, 0.15);
			double connTol = 0.3;
			// 框形插槽场景：modelToSketchTransform 对斜线/大尺寸有 2-3mm 系统误差，宽容单边校验。
			// 主体校验放在后面的"对边相等"上（model 边长），单边只用于"完全没画出来"这种致命失败。
			double perEdgeTolMm = Math.Max(3.0, lens.Max() * 0.2);
			for (int k = 0; k < 4; k++)
			{
				double[] array2 = array[k];
				double[] array3 = array[(k + 1) % 4];
				object obj2 = hostPartDoc.SketchManager.CreateLine(array2[0], array2[1], array2[2], array3[0], array3[1], array3[2]);
				if (obj2 == null)
				{
					RollbackSketchSegments(hostPartDoc, list);
					return false;
				}
				list.Add(obj2);
				double num = TryGetCreatedSegmentLengthMm(obj2);
				if (!SegmentLengthMatches(num, lens[k], perEdgeTolMm))
				{
					Log($"矩形{tag} 边#{k + 1} 模式={modeLabel} 实际≈{num:F1}mm 期望≈{lens[k]:F1}mm → 回滚 (容差={perEdgeTolMm:F2}mm)");
					RollbackSketchSegments(hostPartDoc, list);
					return false;
				}
				Log($"矩形{tag} 边#{k + 1} 模型{FormatModelPointMm(corners[k])}→{FormatModelPointMm(corners[(k + 1) % 4])} " + "草图" + FormatSketchPointMm(sketchCorners[k]) + "→" + FormatSketchPointMm(sketchCorners[(k + 1) % 4]) + " CreateLine" + FormatCreateLineArgs(array2) + "→" + FormatCreateLineArgs(array3) + " " + $"边长 模型≈{lens[k]:F1}mm 草图≈{sketchLens[k]:F1}mm 实际≈{num:F1}mm");
			}
			// 通用矩形校验：对边相等（lens[0]==lens[2], lens[1]==lens[3]）+ 所有边为正
			double opTolMm = 0.5;
			bool opp02 = Math.Abs(lens[0] - lens[2]) <= opTolMm;
			bool opp13 = Math.Abs(lens[1] - lens[3]) <= opTolMm;
			if (!(opp02 && opp13))
			{
				Log($"矩形{tag} 边长校验失败: 不是矩形 (边长≈{lens[0]:F1}/{lens[1]:F1}/{lens[2]:F1}/{lens[3]:F1}mm) → 回滚");
				RollbackSketchSegments(hostPartDoc, list);
				return false;
			}
			Log($"矩形{tag} 边长≈{lens[0]:F1}/{lens[1]:F1}/{lens[2]:F1}/{lens[3]:F1}mm " + $"草图≈{sketchLens[0]:F1}/{sketchLens[1]:F1}/{sketchLens[2]:F1}/{sketchLens[3]:F1}mm （对边相等，矩形）");
			return true;
		}
		finally
		{
			try
			{
				hostPartDoc.SketchManager.AddToDB = addToDB;
			}
			catch
			{
			}
		}
	}

	private static bool TryFeatureCutBlind(ModelDoc2 doc, string sketchName, Face2 hostFace, double depthM)
	{
		if (!TryGetFaceCenter(hostFace, out double[] c))
		{
			c = new double[3];
		}
		FeatureManager featureManager = doc.FeatureManager;
		bool[] array = new bool[2] { true, false };
		foreach (bool flag in array)
		{
			doc.ClearSelection2(All: true);
			bool flag2 = doc.Extension.SelectByID2(sketchName, "SKETCH", c[0], c[1], c[2], Append: false, 0, null, 0);
			if (!flag2)
			{
				flag2 = doc.Extension.SelectByID2(sketchName, "SKETCH", 0.0, 0.0, 0.0, Append: false, 0, null, 0);
			}
			if (flag2)
			{
				Feature feature = featureManager.FeatureCut4(Sd: true, Flip: false, flag, 0, 0, depthM, 0.0, Dchk1: false, Dchk2: false, Ddir1: false, Ddir2: false, 0.01745329251994, 0.01745329251994, OffsetReverse1: false, OffsetReverse2: false, TranslateSurface1: false, TranslateSurface2: false, NormalCut: false, UseFeatScope: true, UseAutoSelect: true, AssemblyFeatureScope: true, AutoSelectComponents: true, PropagateFeatureToParts: false, 0, 0.0, FlipStartOffset: false, OptimizeGeometry: false);
				if (feature != null)
				{
					Log($"切除成功 Dir={flag} 深度={depthM * 1000.0:F2}mm");
					return true;
				}
			}
		}
		return false;
	}

	private static bool TryGetOuterLoopEdges(Face2 face, out Edge[] edges)
	{
		edges = Array.Empty<Edge>();
		try
		{
			object loops = face.GetLoops();
			if (!(loops is object[] array) || array.Length == 0)
			{
				return false;
			}
			Loop2 loop = null;
			double num = 0.0;
			object[] array2 = array;
			foreach (object obj in array2)
			{
				if (!(obj is Loop2 loop2))
				{
					continue;
				}
				double num2 = 0.0;
				object edges2 = loop2.GetEdges();
				if (edges2 is object[] array3)
				{
					object[] array4 = array3;
					foreach (object obj2 in array4)
					{
						if (obj2 is Edge edge)
						{
							num2 += GetEdgeLengthMeters(edge);
						}
					}
				}
				if (num2 > num)
				{
					num = num2;
					loop = loop2;
				}
			}
			if (loop == null)
			{
				return false;
			}
			object edges3 = loop.GetEdges();
			if (!(edges3 is object[] array5) || array5.Length == 0)
			{
				return false;
			}
			edges = array5.OfType<Edge>().ToArray();
			return edges.Length != 0;
		}
		catch (Exception ex)
		{
			Log("TryGetOuterLoopEdges: " + ex.Message);
			return false;
		}
	}

	private static IEnumerable<Face2> EnumerateBodyFaces(Body2 body)
	{
		object raw = body.GetFaces();
		object[] arr = raw as object[];
		if (arr == null)
		{
			yield break;
		}
		object[] array = arr;
		foreach (object o in array)
		{
			if (o is Face2 f)
			{
				yield return f;
			}
		}
	}

	private static bool IsLikelyTubeEndFace(BodyPick pick, Face2 face)
	{
		if (!TryGetPlanarUnitNormal(face, out double[] n))
		{
			return false;
		}
		if (!TryGetFaceCenter(face, out double[] c))
		{
			return false;
		}
		if (!(pick.Body.GetBodyBox() is double[] array) || array.Length < 6)
		{
			return false;
		}
		double num = array[3] - array[0];
		double num2 = array[4] - array[1];
		double num3 = array[5] - array[2];
		int num4 = ((!(num >= num2) || !(num >= num3)) ? ((num2 >= num3) ? 1 : 2) : 0);
		double[] array2 = num4 switch
		{
			1 => new double[3] { 0.0, 1.0, 0.0 }, 
			0 => new double[3] { 1.0, 0.0, 0.0 }, 
			_ => new double[3] { 0.0, 0.0, 1.0 }, 
		};
		double num5 = Math.Abs(n[0] * array2[0] + n[1] * array2[1] + n[2] * array2[2]);
		if (num5 < 0.95)
		{
			return false;
		}
		double num6 = num4 switch
		{
			1 => c[1], 
			0 => c[0], 
			_ => c[2], 
		};
		double num7 = num4 switch
		{
			1 => array[1], 
			0 => array[0], 
			_ => array[2], 
		};
		double num8 = num4 switch
		{
			1 => array[4], 
			0 => array[3], 
			_ => array[5], 
		};
		double num9 = Math.Max((num8 - num7) * 0.05, 0.001);
		return Math.Abs(num6 - num7) < num9 || Math.Abs(num6 - num8) < num9;
	}

	private static bool TryGetFaceAsmBoundsMm(MathUtility math, BodyPick pick, Face2 face, out double minXm, out double minYm, out double minZm, out double maxXm, out double maxYm, out double maxZm)
	{
		minXm = (minYm = (minZm = double.PositiveInfinity));
		maxXm = (maxYm = (maxZm = double.NegativeInfinity));
		bool any = false;
		foreach (Edge item in EnumerateFaceEdges(face))
		{
			if (TryGetEdgeEndPoints(item, out double[] p, out double[] p2))
			{
				TransformPoint(math, pick, p, out p);
				TransformPoint(math, pick, p2, out p2);
				AddPointToAsmBoundsMm(p, ref minXm, ref minYm, ref minZm, ref maxXm, ref maxYm, ref maxZm);
				AddPointToAsmBoundsMm(p2, ref minXm, ref minYm, ref minZm, ref maxXm, ref maxYm, ref maxZm);
				any = true;
			}
		}
		return any && minXm <= maxXm && minYm <= maxYm && minZm <= maxZm;
	}

	private static void AddPointToAsmBoundsMm(double[] p, ref double minXm, ref double minYm, ref double minZm, ref double maxXm, ref double maxYm, ref double maxZm)
	{
		double val = p[0] * 1000.0;
		double val2 = p[1] * 1000.0;
		double val3 = p[2] * 1000.0;
		minXm = Math.Min(minXm, val);
		maxXm = Math.Max(maxXm, val);
		minYm = Math.Min(minYm, val2);
		maxYm = Math.Max(maxYm, val2);
		minZm = Math.Min(minZm, val3);
		maxZm = Math.Max(maxZm, val3);
	}

	private static bool TryProjectFaceBoundsMm(MathUtility math, BodyPick pick, Face2 face, double[] planeOrigin, double[] planeNormal, out double minU, out double maxU, out double minV, out double maxV)
	{
		minU = (minV = double.PositiveInfinity);
		maxU = (maxV = double.NegativeInfinity);
		BuildPlaneBasis(planeNormal, out double[] u, out double[] v);
		foreach (Edge item in EnumerateFaceEdges(face))
		{
			if (TryGetEdgeEndPoints(item, out double[] p, out double[] p2))
			{
				TransformPoint(math, pick, p, out p);
				TransformPoint(math, pick, p2, out p2);
				ProjectPointToPlaneInPlace(p, planeOrigin, planeNormal);
				ProjectPointToPlaneInPlace(p2, planeOrigin, planeNormal);
				AddUv(p, planeOrigin, u, v, ref minU, ref maxU, ref minV, ref maxV);
				AddUv(p2, planeOrigin, u, v, ref minU, ref maxU, ref minV, ref maxV);
			}
		}
		return minU < maxU && minV < maxV;
	}

	private static IEnumerable<Edge> EnumerateFaceEdges(Face2 face)
	{
		object raw = face.GetEdges();
		object[] arr = raw as object[];
		if (arr == null)
		{
			yield break;
		}
		object[] array = arr;
		foreach (object o in array)
		{
			if (o is Edge e)
			{
				yield return e;
			}
		}
	}

	private static void AddUv(double[] p, double[] o, double[] u, double[] v, ref double minU, ref double maxU, ref double minV, ref double maxV)
	{
		double val = Dot3(p, u) - Dot3(o, u);
		double val2 = Dot3(p, v) - Dot3(o, v);
		minU = Math.Min(minU, val);
		maxU = Math.Max(maxU, val);
		minV = Math.Min(minV, val2);
		maxV = Math.Max(maxV, val2);
	}

	private static void BuildPlaneBasis(double[] n, out double[] u, out double[] v)
	{
		double[] a = ((!(Math.Abs(n[2]) < 0.9)) ? new double[3] { 0.0, 1.0, 0.0 } : new double[3] { 0.0, 0.0, 1.0 });
		u = Normalize3(Cross3(a, n));
		v = Normalize3(Cross3(n, u));
	}

	private static void TransformPoint(MathUtility math, BodyPick pick, double[] p, out double[] outP)
	{
		outP = (double[])p.Clone();
		MathTransform mathTransform = pick.Component?.Transform2;
		if (mathTransform != null)
		{
			MathPoint mathPoint = (MathPoint)math.CreatePoint(p);
			mathPoint = (MathPoint)mathPoint.MultiplyTransform(mathTransform);
			outP = (double[])mathPoint.ArrayData;
		}
	}

	private static void TransformVector(MathUtility math, BodyPick pick, double[] v, out double[] outV)
	{
		outV = Normalize3(v);
		MathTransform mathTransform = pick.Component?.Transform2;
		if (mathTransform != null)
		{
			MathVector mathVector = (MathVector)math.CreateVector(v);
			mathVector = (MathVector)mathVector.MultiplyTransform(mathTransform);
			outV = Normalize3((double[])mathVector.ArrayData);
		}
	}

	private static void TransformToolPointToHostPart(MathUtility math, MatingPair mating, double[] pToolLocal, out double[] pHostLocal)
	{
		if (SamePartDocument(mating.Host.PartDoc, mating.Tool.PartDoc))
		{
			pHostLocal = (double[])pToolLocal.Clone();
			return;
		}
		double[] array = (double[])pToolLocal.Clone();
		MathTransform mathTransform = mating.Tool.Component?.Transform2;
		if (mathTransform != null)
		{
			MathPoint mathPoint = (MathPoint)math.CreatePoint(array);
			mathPoint = (MathPoint)mathPoint.MultiplyTransform(mathTransform);
			array = (double[])mathPoint.ArrayData;
		}
		MathTransform mathTransform2 = mating.Host.Component?.Transform2;
		if (mathTransform2 != null)
		{
			MathTransform transformObjIn = (MathTransform)mathTransform2.Inverse();
			MathPoint mathPoint2 = (MathPoint)math.CreatePoint(array);
			mathPoint2 = (MathPoint)mathPoint2.MultiplyTransform(transformObjIn);
			array = (double[])mathPoint2.ArrayData;
		}
		pHostLocal = array;
	}

	private static bool SamePartDocument(ModelDoc2 a, ModelDoc2 b)
	{
		if (a == b)
		{
			return true;
		}
		string text = a.GetPathName()?.Trim() ?? "";
		string text2 = b.GetPathName()?.Trim() ?? "";
		if (!string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(text2))
		{
			return string.Equals(text, text2, StringComparison.OrdinalIgnoreCase);
		}
		return string.Equals(a.GetTitle(), b.GetTitle(), StringComparison.OrdinalIgnoreCase);
	}

	private static bool TryModelPointsToSketch(ModelDoc2 doc, MathUtility math, double[] m0, double[] m1, out double[] s0, out double[] s1)
	{
		s0 = Array.Empty<double>();
		s1 = Array.Empty<double>();
		if (!TryModelPointToSketch(doc, math, m0, out s0) || !TryModelPointToSketch(doc, math, m1, out s1))
		{
			return false;
		}
		return true;
	}

	private static bool TryModelPointToSketch(ModelDoc2 doc, MathUtility math, double[] model3, out double[] sketch3)
	{
		sketch3 = Array.Empty<double>();
		try
		{
			Sketch activeSketch = doc.SketchManager.ActiveSketch;
			MathTransform modelToSketchTransform = activeSketch.ModelToSketchTransform;
			if (modelToSketchTransform == null)
			{
				return false;
			}
			MathPoint mathPoint = (MathPoint)math.CreatePoint(model3);
			mathPoint = (MathPoint)mathPoint.MultiplyTransform(modelToSketchTransform);
			double[] array = (double[])mathPoint.ArrayData;
			if (array == null || array.Length < 3)
			{
				return false;
			}
			sketch3 = new double[3]
			{
				array[0],
				array[1],
				array[2]
			};
			return true;
		}
		catch (Exception ex)
		{
			Log("TryModelPointToSketch: " + ex.Message);
			return false;
		}
	}

	private static bool TryEnterSketchOnHostFace(ModelDoc2 doc, Face2 face, out string? error)
	{
		error = null;
		try
		{
			if (doc.SketchManager.ActiveSketch != null)
			{
				doc.SketchManager.InsertSketch(UpdateEditRebuild: false);
			}
		}
		catch
		{
		}
		doc.ClearSelection2(All: true);
		if (TrySelectEntityFaceDirect(doc, face, "宿主插槽草图", out string diag) && TryInsertSketchOnSelectedFace(doc, "宿主插槽草图", out error))
		{
			return true;
		}
		Log("宿主插槽草图：iface Select4 未进草图（" + diag + "），尝试射线选面");
		doc.ClearSelection2(All: true);
		if (TrySelectSketchHostFaceByRay(doc, face, "宿主插槽草图") && TryInsertSketchOnSelectedFace(doc, "宿主插槽草图", out error))
		{
			return true;
		}
		if (error == null)
		{
			error = "无法在宿主面上创建草图。";
		}
		return false;
	}

	private static bool TryInsertSketchOnSelectedFace(ModelDoc2 doc, string tag, out string? error)
	{
		error = null;
		try
		{
			doc.SketchManager.InsertSketch(UpdateEditRebuild: true);
		}
		catch (Exception ex)
		{
			Log(tag + "：InsertSketch 异常: " + ex.Message);
			error = "无法在宿主面上创建草图。";
			return false;
		}
		if (doc.SketchManager.ActiveSketch != null)
		{
			return true;
		}
		error = "无法在宿主面上创建草图。";
		return false;
	}

	private static bool TrySelectEntityFaceDirect(ModelDoc2 doc, Face2 face, string tag, out string diag)
	{
		diag = "";
		try
		{
			bool flag = ((Entity)face).Select4(Append: false, null);
			SelectionMgr selectionMgr = (SelectionMgr)doc.SelectionManager;
			int selectedObjectCount = selectionMgr.GetSelectedObjectCount2(-1);
			int num = ((selectedObjectCount > 0) ? selectionMgr.GetSelectedObjectType3(1, -1) : (-1));
			bool flag2 = num == 2;
			object obj = ((selectedObjectCount > 0) ? selectionMgr.GetSelectedObject6(1, -1) : null);
			bool flag3 = obj != null && ComObjectIdentityEquals(obj, face);
			diag = $"Select4={flag} selCnt={selectedObjectCount} selType={num} sameIface={flag3}";
			Log(tag + "：" + diag);
			return flag && flag2 && selectedObjectCount == 1;
		}
		catch (Exception ex)
		{
			diag = "Select4 异常: " + ex.Message;
			Log(tag + "：" + diag);
			return false;
		}
	}

	private static bool TrySelectSketchHostFaceByRay(ModelDoc2 doc, Face2 face, string tag)
	{
		if (!TryGetFaceRepresentativePoint(face, out double[] p) || p.Length < 3)
		{
			Log(tag + "：射线选面失败（无面上点）");
			return false;
		}
		if (!TryGetPlanarUnitNormal(face, out double[] n) || n.Length < 3)
		{
			Log(tag + "：射线选面失败（非平面或无平面法向）");
			return false;
		}
		double worldX = p[0] + n[0] * 0.0002;
		double worldY = p[1] + n[1] * 0.0002;
		double worldZ = p[2] + n[2] * 0.0002;
		try
		{
			doc.ClearSelection2(All: true);
			bool flag = doc.Extension.SelectByRay(worldX, worldY, worldZ, 0.0 - n[0], 0.0 - n[1], 0.0 - n[2], 0.0001, 2, Append: false, 0, 0);
			if (!flag)
			{
				Log($"{tag}：SelectByRay 返回 false（面上点 ({p[0]:G6},{p[1]:G6},{p[2]:G6})）");
			}
			return flag;
		}
		catch (Exception ex)
		{
			Log(tag + "：SelectByRay 异常: " + ex.Message);
			return false;
		}
	}

	private static bool TryGetFaceRepresentativePoint(Face2 face, out double[] p)
	{
		p = Array.Empty<double>();
		try
		{
			object[] array = (object[])face.GetEdges();
			object[] array2 = array;
			foreach (object obj in array2)
			{
				if (!(obj is Edge edge))
				{
					continue;
				}
				Vertex vertex = (Vertex)edge.GetStartVertex();
				if (vertex != null)
				{
					double[] array3 = (double[])vertex.GetPoint();
					if (array3 != null && array3.Length >= 3)
					{
						p = new double[3]
						{
							array3[0],
							array3[1],
							array3[2]
						};
						return true;
					}
				}
			}
		}
		catch (Exception ex)
		{
			Log("TryGetFaceRepresentativePoint: " + ex.Message);
		}
		return false;
	}

	private static bool TrySelectFace(ModelDoc2 doc, Face2 face)
	{
		string diag;
		return TrySelectEntityFaceDirect(doc, face, "选面", out diag);
	}

	private static bool TryGetActiveSketchFeatureName(ModelDoc2 doc, out string name)
	{
		name = "";
		try
		{
			Sketch activeSketch = doc.SketchManager.ActiveSketch;
			if (activeSketch == null)
			{
				return false;
			}
			for (Feature feature = (Feature)doc.FirstFeature(); feature != null; feature = (Feature)feature.GetNextFeature())
			{
				object specificFeature = feature.GetSpecificFeature2();
				if (specificFeature != null && ComObjectIdentityEquals(specificFeature, activeSketch))
				{
					name = feature.Name ?? "";
					return !string.IsNullOrEmpty(name);
				}
			}
		}
		catch (Exception ex)
		{
			Log("TryGetActiveSketchFeatureName: " + ex.Message);
		}
		return false;
	}

	private static ModelDoc2 ResolveSketchTargetDoc(ISldWorks swApp, ModelDoc2 requested)
	{
		if (!(swApp.ActiveDoc is ModelDoc2 modelDoc))
		{
			return requested;
		}
		string text = requested.GetPathName()?.Trim() ?? "";
		string text2 = modelDoc.GetPathName()?.Trim() ?? "";
		if (!string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(text2) && string.Equals(text, text2, StringComparison.OrdinalIgnoreCase))
		{
			return modelDoc;
		}
		string text3 = requested.GetTitle()?.Trim() ?? "";
		string text4 = modelDoc.GetTitle()?.Trim() ?? "";
		if (!string.IsNullOrEmpty(text3) && !string.IsNullOrEmpty(text4) && string.Equals(text3, text4, StringComparison.OrdinalIgnoreCase))
		{
			return modelDoc;
		}
		return requested;
	}

	private static bool TryGetFacePlaneAnchor(Face2 face, out double[] normal, out double[] pointOnPlane)
	{
		normal = Array.Empty<double>();
		pointOnPlane = Array.Empty<double>();
		if (!TryGetPlanarUnitNormal(face, out normal))
		{
			return false;
		}
		foreach (Edge item in EnumerateFaceEdges(face))
		{
			if (TryGetEdgeEndPoints(item, out double[] p, out double[] _))
			{
				pointOnPlane = p;
				return true;
			}
		}
		try
		{
			Surface surface = face.IGetSurface();
			if (surface != null)
			{
				double[] array = (double[])surface.PlaneParams;
				if (array != null && array.Length >= 4)
				{
					double num = array[3];
					pointOnPlane = new double[3]
					{
						normal[0] * num,
						normal[1] * num,
						normal[2] * num
					};
					return true;
				}
			}
		}
		catch
		{
		}
		return false;
	}

	private static bool TryGetPlanarUnitNormal(Face2 face, out double[] n)
	{
		n = new double[3] { 0.0, 0.0, 1.0 };
		try
		{
			Surface surface = face.IGetSurface();
			if (surface == null || !surface.IsPlane())
			{
				return false;
			}
			double[] array = (double[])surface.PlaneParams;
			if (array == null || array.Length < 3)
			{
				return false;
			}
			n = Normalize3(new double[3]
			{
				array[0],
				array[1],
				array[2]
			});
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool TryGetFaceCenter(Face2 face, out double[] c)
	{
		c = Array.Empty<double>();
		try
		{
			object[] array = (object[])face.GetEdges();
			if (array == null || array.Length == 0)
			{
				return false;
			}
			double num = 0.0;
			double num2 = 0.0;
			double num3 = 0.0;
			int num4 = 0;
			object[] array2 = array;
			foreach (object obj in array2)
			{
				if (obj is Edge edge && TryGetEdgeEndPoints(edge, out double[] p, out double[] _))
				{
					num += p[0];
					num2 += p[1];
					num3 += p[2];
					num4++;
				}
			}
			if (num4 == 0)
			{
				return false;
			}
			c = new double[3]
			{
				num / (double)num4,
				num2 / (double)num4,
				num3 / (double)num4
			};
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool TryGetEdgeEndPoints(Edge edge, out double[] p0, out double[] p1)
	{
		p0 = Array.Empty<double>();
		p1 = Array.Empty<double>();
		try
		{
			Vertex vertex = edge.GetStartVertex() as Vertex;
			Vertex vertex2 = edge.GetEndVertex() as Vertex;
			if (vertex == null || vertex2 == null)
			{
				return false;
			}
			p0 = (double[])vertex.GetPoint();
			p1 = (double[])vertex2.GetPoint();
			return p0.Length >= 3 && p1.Length >= 3;
		}
		catch
		{
			return false;
		}
	}

	private static bool TryCurveEvaluate(Curve curve, double t, out double[] pt)
	{
		pt = Array.Empty<double>();
		try
		{
			object obj = curve.Evaluate(t);
			if (obj is double[] array && array.Length >= 3)
			{
				pt = new double[3]
				{
					array[0],
					array[1],
					array[2]
				};
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	private static double GetEdgeLengthMeters(Edge edge)
	{
		if (!TryGetEdgeEndPoints(edge, out double[] p, out double[] p2))
		{
			return 0.0;
		}
		double num = p2[0] - p[0];
		double num2 = p2[1] - p[1];
		double num3 = p2[2] - p[2];
		return Math.Sqrt(num * num + num2 * num2 + num3 * num3);
	}

	private static double SignedPlaneDistance(double[] p, double[] planeOrigin, double[] planeNormal)
	{
		double num = p[0] - planeOrigin[0];
		double num2 = p[1] - planeOrigin[1];
		double num3 = p[2] - planeOrigin[2];
		return num * planeNormal[0] + num2 * planeNormal[1] + num3 * planeNormal[2];
	}

	private static void ProjectPointToPlaneInPlace(double[] p, double[] origin, double[] normal)
	{
		double num = SignedPlaneDistance(p, origin, normal);
		p[0] -= num * normal[0];
		p[1] -= num * normal[1];
		p[2] -= num * normal[2];
	}

	private static double Dot3(double[] a, double[] b)
	{
		return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
	}

	private static double[] Cross3(double[] a, double[] b)
	{
		return new double[3]
		{
			a[1] * b[2] - a[2] * b[1],
			a[2] * b[0] - a[0] * b[2],
			a[0] * b[1] - a[1] * b[0]
		};
	}

	private static double[] Normalize3(double[] v)
	{
		double num = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
		if (num < 1E-15)
		{
			return new double[3] { 0.0, 0.0, 1.0 };
		}
		return new double[3]
		{
			v[0] / num,
			v[1] / num,
			v[2] / num
		};
	}

	private static bool ComObjectIdentityEquals(object? a, object? b)
	{
		if (a == null || b == null)
		{
			return a == null && b == null;
		}
		try
		{
			IntPtr iUnknownForObject = Marshal.GetIUnknownForObject(a);
			try
			{
				IntPtr iUnknownForObject2 = Marshal.GetIUnknownForObject(b);
				try
				{
					return iUnknownForObject == iUnknownForObject2;
				}
				finally
				{
					Marshal.Release(iUnknownForObject2);
				}
			}
			finally
			{
				Marshal.Release(iUnknownForObject);
			}
		}
		catch
		{
			return a == b;
		}
	}

	private static void Log(string msg)
	{
		Debug.WriteLine("[square_tube_slot] " + msg);
		Console.WriteLine("[square_tube_slot] " + msg);
	}

	// ================= 方管工艺槽2（简化版）=================
	// 需求：零件模式全自动。自动找到方管最长轴向（长度方向）的两个端面；
	// 每个端面按短边方向中点连线对半剖分（保留长边完整，短边取 min~mid 一半），
	// 画在端面本身的草图上；用"起始条件=从参考面偏移"的拉伸切除，
	// 偏移 6.5mm（Slot2FromEndOffsetMm），深度 = 板厚+0.5mm，往管内部切；
	// 最后把第一个凸台拉伸特征的深度尺寸（D1）加长 14mm（两端各 7mm 的等效补偿）。

	private const double Slot2FromEndOffsetMm = 6.5;

	private const double Slot2CutExtraMm = 0.5;

	private const double Slot2LengthenTotalMm = 14.0;

	/// <summary>方管工艺槽2 入口：<paramref name="partDoc"/> 必须是已保存的零件文档。</summary>
	public static bool run2(ISldWorks swApp, ModelDoc2 partDoc)
	{
		Log("======== 方管工艺槽2 开始 ======== 日志文件: " + LogFileHint);
		if (swApp == null || partDoc == null)
		{
			Log("中止：swApp 或 partDoc 为空");
			return false;
		}
		if (partDoc.GetType() != (int)swDocumentTypes_e.swDocPART)
		{
			swApp.SendMsgToUser("请在零件中使用「方管工艺槽2」。");
			return false;
		}
		Body2 body = EnumeratePartSolidBodies(partDoc).FirstOrDefault();
		if (body == null)
		{
			swApp.SendMsgToUser("未找到实体，请确认零件包含一个方管实体。");
			return false;
		}
		if (!TryGetTubeAxisAndEndFaces(body, out int axisIdx, out int longIdx, out int shortIdx, out double[] box, out Face2 faceMin, out Face2 faceMax))
		{
			swApp.SendMsgToUser("未能自动识别方管的两个端面（请确认零件是规则方管直段，且已保存）。");
			return false;
		}
		double thicknessMm = ResolveTubeWallThicknessMm(partDoc, body, faceMin ?? faceMax);
		if (thicknessMm <= 0.1)
		{
			swApp.SendMsgToUser("无法确定壁厚：请检查零件名（如含 40x40x2）或自定义属性「厚度」。");
			return false;
		}
		Log($"方管工艺槽2：长度轴={axisIdx} 长边轴={longIdx} 短边轴={shortIdx} 壁厚={thicknessMm:F2}mm " +
			$"包围盒(mm)=[{box[0] * 1000.0:F1},{box[1] * 1000.0:F1},{box[2] * 1000.0:F1}]~[{box[3] * 1000.0:F1},{box[4] * 1000.0:F1},{box[5] * 1000.0:F1}]");

		int okCount = 0;
		string err1 = null;
		if (faceMin != null && TryCreateEndSlot2(swApp, partDoc, faceMin, axisIdx, longIdx, shortIdx, box, thicknessMm, isMaxEnd: false, out err1))
		{
			okCount++;
		}
		else
		{
			Log("方管工艺槽2：端面(近端)切槽失败：" + err1);
		}

		// 上一刀已改变几何，Face2 引用可能失效，重新枚举后再处理另一端。
		body = EnumeratePartSolidBodies(partDoc).FirstOrDefault();
		if (body != null && TryGetTubeAxisAndEndFaces(body, out axisIdx, out longIdx, out shortIdx, out box, out faceMin, out faceMax) && faceMax != null
			&& TryCreateEndSlot2(swApp, partDoc, faceMax, axisIdx, longIdx, shortIdx, box, thicknessMm, isMaxEnd: true, out string err2))
		{
			okCount++;
		}
		else
		{
			Log("方管工艺槽2：端面(远端)切槽失败");
		}

		if (okCount == 0)
		{
			swApp.SendMsgToUser("两端工艺槽均未生成成功，请查看日志：" + LogFileHint);
			return false;
		}

		if (!TryLengthenFirstBossExtrude(partDoc, Slot2LengthenTotalMm, out string lenErr))
		{
			swApp.SendMsgToUser($"工艺槽已生成 {okCount}/2 端，但零件加长 {Slot2LengthenTotalMm:F0}mm 失败：{lenErr}");
			return true;
		}

		partDoc.EditRebuild3();
		Log("======== 方管工艺槽2 完成 ========");
		swApp.SendMsgToUser($"方管工艺槽2完成：已生成 {okCount}/2 端工艺槽，总长已加长 {Slot2LengthenTotalMm:F0}mm。");
		return true;
	}

	/// <summary>找到方管最长轴向（长度方向）及其两端面；同时给出截面内长边/短边对应的坐标轴索引。</summary>
	private static bool TryGetTubeAxisAndEndFaces(Body2 body, out int axisIdx, out int longIdx, out int shortIdx, out double[] box, out Face2 faceMin, out Face2 faceMax)
	{
		axisIdx = 0;
		longIdx = 1;
		shortIdx = 2;
		box = Array.Empty<double>();
		faceMin = null;
		faceMax = null;
		if (!(body.GetBodyBox() is double[] bb) || bb.Length < 6)
		{
			return false;
		}
		box = bb;
		double[] extents = new double[3] { bb[3] - bb[0], bb[4] - bb[1], bb[5] - bb[2] };
		axisIdx = 0;
		for (int i = 1; i < 3; i++)
		{
			if (extents[i] > extents[axisIdx])
			{
				axisIdx = i;
			}
		}
		int[] others = axisIdx switch
		{
			0 => new[] { 1, 2 },
			1 => new[] { 0, 2 },
			_ => new[] { 0, 1 },
		};
		longIdx = (extents[others[0]] >= extents[others[1]]) ? others[0] : others[1];
		shortIdx = (longIdx == others[0]) ? others[1] : others[0];

		double axisMin = bb[axisIdx];
		double axisMax = bb[axisIdx + 3];
		double tolM = Math.Max((axisMax - axisMin) * 0.02, 0.0005);
		double bestMinArea = -1.0;
		double bestMaxArea = -1.0;
		foreach (Face2 face in EnumerateBodyFaces(body))
		{
			if (!TryGetPlanarUnitNormal(face, out double[] n))
			{
				continue;
			}
			double perp = Math.Sqrt(Math.Max(0.0, n[0] * n[0] + n[1] * n[1] + n[2] * n[2] - n[axisIdx] * n[axisIdx]));
			if (Math.Abs(n[axisIdx]) < 0.98 || perp > 0.15)
			{
				continue;
			}
			if (!TryGetFaceCenter(face, out double[] c))
			{
				continue;
			}
			double areaM2;
			try
			{
				areaM2 = face.GetArea();
			}
			catch
			{
				continue;
			}
			if (Math.Abs(c[axisIdx] - axisMin) < tolM && areaM2 > bestMinArea)
			{
				bestMinArea = areaM2;
				faceMin = face;
			}
			else if (Math.Abs(c[axisIdx] - axisMax) < tolM && areaM2 > bestMaxArea)
			{
				bestMaxArea = areaM2;
				faceMax = face;
			}
		}
		return faceMin != null && faceMax != null;
	}

	private static double ResolveTubeWallThicknessMm(ModelDoc2 partDoc, Body2 body, Face2 endFace)
	{
		if (TryParseThicknessFromPartName(partDoc.GetTitle(), out double t1))
		{
			Log($"工艺槽2 壁厚={t1:F2}mm（来源=零件名）");
			return t1;
		}
		double t2 = get_thickness.run(partDoc);
		if (t2 > 0.1)
		{
			Log($"工艺槽2 壁厚={t2:F2}mm（来源=钣金/自定义属性）");
			return t2;
		}
		if (TryInferWallThicknessFromBodyLineEdges(body, out double t3))
		{
			Log($"工艺槽2 壁厚={t3:F2}mm（来源=方管线边）");
			return t3;
		}
		if (endFace != null && TryGetWallThicknessFromParallelFaces(body, endFace, out double t4))
		{
			Log($"工艺槽2 壁厚={t4:F2}mm（来源=平行内侧面）");
			return t4;
		}
		return 0.0;
	}

	/// <summary>在指定端面上画半剖分矩形草图，并用"起始条件=偏移"做拉伸切除。</summary>
	private static bool TryCreateEndSlot2(ISldWorks swApp, ModelDoc2 partDoc, Face2 endFace, int axisIdx, int longIdx, int shortIdx, double[] box, double thicknessMm, bool isMaxEnd, out string error)
	{
		error = null;
		partDoc = ResolveSketchTargetDoc(swApp, partDoc);
		MathUtility math = (MathUtility)swApp.GetMathUtility();

		double axisVal = isMaxEnd ? box[axisIdx + 3] : box[axisIdx];
		double shortMin = box[shortIdx];
		double shortMax = box[shortIdx + 3];
		double shortMid = (shortMin + shortMax) * 0.5;
		double longMin = box[longIdx];
		double longMax = box[longIdx + 3];

		double[] MakeCorner(double longVal, double shortVal)
		{
			double[] p = new double[3];
			p[axisIdx] = axisVal;
			p[longIdx] = longVal;
			p[shortIdx] = shortVal;
			return p;
		}

		double[][] corners = new[]
		{
			MakeCorner(longMin, shortMin),
			MakeCorner(longMax, shortMin),
			MakeCorner(longMax, shortMid),
			MakeCorner(longMin, shortMid),
		};

		string tag = isMaxEnd ? "工艺槽2_远端" : "工艺槽2_近端";
		if (!TryEnterSketchOnHostFace(partDoc, endFace, out string enterErr))
		{
			error = enterErr ?? "无法在端面上创建草图。";
			return false;
		}
		if (!TryDrawClosedRectangle(math, partDoc, corners, tag, thicknessMm, 0.0))
		{
			try { partDoc.SketchManager.InsertSketch(UpdateEditRebuild: false); } catch { }
			error = "半剖分矩形草图绘制失败。";
			return false;
		}
		if (!TryGetActiveSketchFeatureName(partDoc, out string sketchName))
		{
			try { partDoc.SketchManager.InsertSketch(UpdateEditRebuild: false); } catch { }
			error = "无法取得草图特征名。";
			return false;
		}
		partDoc.SketchManager.InsertSketch(UpdateEditRebuild: false);
		partDoc.EditRebuild3();

		double startOffsetM = Slot2FromEndOffsetMm / 1000.0;
		double depthM = (thicknessMm + Slot2CutExtraMm) / 1000.0;
		if (!TryFeatureCutWithStartOffset(partDoc, sketchName, endFace, depthM, startOffsetM))
		{
			error = "偏移切除失败。";
			return false;
		}
		partDoc.EditRebuild3();
		Log($"工艺槽2：{tag} 切除完成，偏移{Slot2FromEndOffsetMm:F2}mm 深度{thicknessMm + Slot2CutExtraMm:F2}mm");
		return true;
	}

	/// <summary>
	/// 起始条件=从参考面（草图平面本身）偏移 <paramref name="startOffsetM"/>，
	/// 再沿同方向切除 <paramref name="depthM"/> 深度。依次尝试 Dir / FlipStartOffset
	/// 组合，直到成功创建特征为止（不同零件草图基准面法向朝向不一致，无法唯一确定）。
	/// </summary>
	private static bool TryFeatureCutWithStartOffset(ModelDoc2 doc, string sketchName, Face2 hostFace, double depthM, double startOffsetM)
	{
		if (!TryGetFaceCenter(hostFace, out double[] c))
		{
			c = new double[3];
		}
		FeatureManager featureManager = doc.FeatureManager;
		(bool dir, bool flipStart)[] combos = new (bool dir, bool flipStart)[4]
		{
			(true, false),
			(true, true),
			(false, false),
			(false, true),
		};
		foreach ((bool dir, bool flipStart) combo in combos)
		{
			doc.ClearSelection2(All: true);
			bool selected = doc.Extension.SelectByID2(sketchName, "SKETCH", c[0], c[1], c[2], Append: false, 0, null, 0);
			if (!selected)
			{
				selected = doc.Extension.SelectByID2(sketchName, "SKETCH", 0.0, 0.0, 0.0, Append: false, 0, null, 0);
			}
			if (!selected)
			{
				continue;
			}
			Feature feature = featureManager.FeatureCut4(Sd: true, Flip: false, combo.dir, 0, 0, depthM, 0.0, Dchk1: false, Dchk2: false, Ddir1: false, Ddir2: false, 0.01745329251994, 0.01745329251994, OffsetReverse1: false, OffsetReverse2: false, TranslateSurface1: false, TranslateSurface2: false, NormalCut: false, UseFeatScope: true, UseAutoSelect: true, AssemblyFeatureScope: true, AutoSelectComponents: true, PropagateFeatureToParts: false, 3, startOffsetM, combo.flipStart, OptimizeGeometry: false);
			if (feature != null)
			{
				Log($"工艺槽2 切除成功 Dir={combo.dir} FlipStartOffset={combo.flipStart} 偏移={startOffsetM * 1000.0:F2}mm 深度={depthM * 1000.0:F2}mm");
				return true;
			}
		}
		return false;
	}

	/// <summary>把第一个凸台拉伸特征的深度尺寸（D1）在原值基础上加长 <paramref name="addMm"/>。</summary>
	private static bool TryLengthenFirstBossExtrude(ModelDoc2 partDoc, double addMm, out string error)
	{
		error = "";
		try
		{
			Feature boss = FindFirstBossExtrudeFeature(partDoc);
			if (boss == null)
			{
				error = "未找到第一个凸台拉伸特征。";
				return false;
			}
			Dimension depthDim = FindDepthDimension(boss);
			if (depthDim == null)
			{
				error = $"特征「{boss.Name}」未找到深度尺寸(D1)。";
				return false;
			}
			double oldM = depthDim.SystemValue;
			double newM = oldM + addMm / 1000.0;
			depthDim.SystemValue = newM;
			Log($"工艺槽2：{boss.Name} 深度 {oldM * 1000.0:F2}mm → {newM * 1000.0:F2}mm（+{addMm:F1}mm）");
			return true;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	private static Feature FindFirstBossExtrudeFeature(ModelDoc2 partDoc)
	{
		for (Feature feature = (Feature)partDoc.FirstFeature(); feature != null; feature = (Feature)feature.GetNextFeature())
		{
			string name = feature.Name ?? "";
			string typeName = feature.GetTypeName2() ?? "";
			bool looksLikeCut = name.Contains("切除") || name.Contains("Cut") || name.Contains("移除") || name.Contains("Remove");
			bool looksLikeBoss = name.Contains("凸台") || name.Contains("Boss") || name.Contains("基体") || name.Contains("Base");
			if (looksLikeCut)
			{
				continue;
			}
			if (string.Equals(typeName, "Extrusion", StringComparison.OrdinalIgnoreCase) || looksLikeBoss)
			{
				return feature;
			}
		}
		return null;
	}

	private static Dimension FindDepthDimension(Feature feature)
	{
		Dimension best = null;
		object dispDimObj = feature.GetFirstDisplayDimension();
		while (dispDimObj != null)
		{
			if (dispDimObj is DisplayDimension dispDim)
			{
				if (dispDim.GetDimension() is Dimension dim)
				{
					string fullName = dim.FullName ?? "";
					if (fullName.StartsWith("D1@", StringComparison.OrdinalIgnoreCase))
					{
						return dim;
					}
					if (best == null)
					{
						best = dim;
					}
				}
			}
			dispDimObj = feature.GetNextDisplayDimension(dispDimObj as DisplayDimension);
		}
		return best;
	}
    }
}
