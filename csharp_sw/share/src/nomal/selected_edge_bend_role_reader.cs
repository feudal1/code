using System;
using System.Collections.Generic;
using System.Text;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace tools
{
    /// <summary>选中边是否在外环（Loop2.IsOuter）上：outer / inter；以面积较大的相邻面为准。</summary>
    public static class SelectedEdgeBendRoleReader
    {
        public static bool TryClassify(Edge edge, out string lineKind, out string? error)
        {
            lineKind = "";
            error = null;
            if (edge == null)
            {
                error = "边为空";
                return false;
            }

            if (!TryGetJudgmentFace(edge, out var judgeFace, out error) || judgeFace == null)
            {
                return false;
            }

            try
            {
                lineKind = EdgeIsOnFaceOuterLoop(edge, judgeFace) ? "outer" : "inter";
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static bool TryClassifyFromSelection(ModelDoc2 doc, out string lineKind, out string? error)
        {
            lineKind = "";
            error = null;
            if (!TryGetSelectedEdge(doc, out var edge, out error) || edge == null)
            {
                return false;
            }

            return TryClassify(edge, out lineKind, out error);
        }

        public static bool TryAnalyzeFromSelection(ModelDoc2 doc, out string report, out string? error)
        {
            report = "";
            error = null;
            if (!TryGetSelectedEdge(doc, out var edge, out error) || edge == null)
            {
                return false;
            }

            report = BuildReport(edge);
            return true;
        }

        public static string FormatResult(string lineKind) => lineKind;

        public static string BuildReport(Edge edge)
        {
            var adjacentFaces = CollectAdjacentFaces(edge);
            if (adjacentFaces.Count == 0)
            {
                return "无相邻面";
            }

            if (!TryGetJudgmentFace(edge, out var judgeFace, out var error) || judgeFace == null)
            {
                return error ?? "无法分析选中边";
            }

            bool onOuter = EdgeIsOnFaceOuterLoop(edge, judgeFace);
            var sb = new StringBuilder();
            sb.AppendLine(onOuter ? "outer" : "inter");

            int judgeOrdinal = adjacentFaces.IndexOf(judgeFace) + 1;
            double judgeAreaMm2 = judgeFace.GetArea() * 1_000_000;
            sb.AppendLine($"判定依据: 相邻面{judgeOrdinal}（面积 {judgeAreaMm2:F2} mm²，取面积较大相邻面）");

            for (int i = 0; i < adjacentFaces.Count; i++)
            {
                var face = adjacentFaces[i];
                bool isJudge = ReferenceEquals(face, judgeFace);
                AppendFaceLoopReport(sb, face, i + 1, edge, isJudge);
            }

            return sb.ToString().TrimEnd();
        }

        static List<Face> CollectAdjacentFaces(Edge edge)
        {
            var faces = new List<Face>();
            foreach (object fo in (object[])edge.GetTwoAdjacentFaces())
            {
                if (fo is Face face)
                {
                    faces.Add(face);
                }
            }

            return faces;
        }

        static bool TryGetJudgmentFace(Edge edge, out Face? judgeFace, out string? error)
        {
            judgeFace = null;
            error = null;

            var faces = CollectAdjacentFaces(edge);
            if (faces.Count == 0)
            {
                error = "无相邻面";
                return false;
            }

            double bestArea = -1;
            foreach (var face in faces)
            {
                double area = face.GetArea();
                if (judgeFace == null || area > bestArea)
                {
                    judgeFace = face;
                    bestArea = area;
                }
            }

            return judgeFace != null;
        }

        static void AppendFaceLoopReport(StringBuilder sb, Face face, int faceOrdinal, Edge edge, bool isJudgeFace)
        {
            double areaMm2 = face.GetArea() * 1_000_000;
            string judgeTag = isJudgeFace ? "，←判定面" : "";

            int loopCount = 0;
            try
            {
                loopCount = face.GetLoopCount();
            }
            catch
            {
                // ignored
            }

            int edgeLoopIndex = 0;
            int loopIndex = 0;
            for (Loop2? loop = face.GetFirstLoop() as Loop2; loop != null; loop = loop.GetNext() as Loop2)
            {
                loopIndex++;
                if (LoopContainsEdge(loop, edge))
                {
                    edgeLoopIndex = loopIndex;
                }
            }

            if (loopIndex > 0 && loopCount != loopIndex)
            {
                loopCount = loopIndex;
            }

            if (edgeLoopIndex > 0)
            {
                sb.AppendLine(
                    $"相邻面{faceOrdinal}: 面积 {areaMm2:F2} mm²，共{loopCount}个loop，选中边在第{edgeLoopIndex}个loop{judgeTag}");
            }
            else
            {
                sb.AppendLine(
                    $"相邻面{faceOrdinal}: 面积 {areaMm2:F2} mm²，共{loopCount}个loop，选中边未匹配到任何loop{judgeTag}");
            }

            loopIndex = 0;
            for (Loop2? loop = face.GetFirstLoop() as Loop2; loop != null; loop = loop.GetNext() as Loop2)
            {
                loopIndex++;
                bool isOuter = false;
                int edgeCount = 0;
                int vertexCount = 0;
                bool isSingular = false;
                try
                {
                    isOuter = loop.IsOuter();
                }
                catch
                {
                    // ignored
                }

                try
                {
                    isSingular = loop.IsSingular();
                }
                catch
                {
                    // ignored
                }

                try
                {
                    edgeCount = loop.GetEdgeCount();
                }
                catch
                {
                    // ignored
                }

                try
                {
                    vertexCount = loop.GetVertexCount();
                }
                catch
                {
                    // ignored
                }

                string marker = loopIndex == edgeLoopIndex ? " ←选中边" : "";
                sb.AppendLine(
                    $"  loop{loopIndex}: IsOuter={isOuter}, IsSingular={isSingular}, " +
                    $"EdgeCount={edgeCount}, VertexCount={vertexCount}{marker}");
            }
        }

        static bool TryGetSelectedEdge(ModelDoc2 doc, out Edge? edge, out string? error)
        {
            edge = null;
            error = null;

            var selMgr = doc.SelectionManager as SelectionMgr;
            if (selMgr == null)
            {
                error = "无法获取选择管理器";
                return false;
            }

            int count = selMgr.GetSelectedObjectCount2(-1);
            for (int i = 1; i <= count; i++)
            {
                if (selMgr.GetSelectedObjectType3(i, -1) != (int)swSelectType_e.swSelEDGES)
                {
                    continue;
                }

                if (selMgr.GetSelectedObject6(i, -1) is Edge selectedEdge)
                {
                    edge = selectedEdge;
                    return true;
                }
            }

            error = "请先在图形区选中一条边";
            return false;
        }

        static bool LoopContainsEdge(Loop2 loop, Edge edge)
        {
            if (loop.GetEdges() is not object[] edges)
            {
                return false;
            }

            foreach (object e in edges)
            {
                if (ReferenceEquals(e, edge))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>边是否属于该面的外环（<see cref="Loop2.IsOuter"/>）。</summary>
        static bool EdgeIsOnFaceOuterLoop(Edge edge, Face face)
        {
            try
            {
                for (Loop2? loop = face.GetFirstLoop() as Loop2; loop != null; loop = loop.GetNext() as Loop2)
                {
                    if (!loop.IsOuter())
                    {
                        continue;
                    }

                    if (LoopContainsEdge(loop, edge))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // ignored
            }

            return false;
        }
    }
}
