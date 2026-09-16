using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksAddinStudy
{
    /// <summary>
    /// Feudal3D 装配「特征素材」提取：对每个唯一零件文档输出
    ///  - 轻量三角网格（粗弦高、量化成整数，供前端体素反推盒特征）；
    ///  - 解析圆柱面清单（轴/圆心/半径/沿轴范围，mm，供前端直接生成精确圆柱特征与孔位）。
    /// 不再导出 GLB：装配由前端用 feudal3d 特征几何自行绘制（可编辑、可再生成 SolidWorks）。
    /// </summary>
    internal static class Feudal3dAssemblyGeometry
    {
        public sealed class BodyMesh
        {
            public float[] Positions = Array.Empty<float>();
            public uint[] Indices = Array.Empty<uint>();
        }

        /** 逐实体网格化（模型坐标，米）。SW2025 ITessellation：facet 按 int 全局索引，fin 链接顶点。 */
        public static bool TryTessellateBody(object bodyObj, double planeToleranceM, List<string> warnings, out BodyMesh mesh)
        {
            mesh = new BodyMesh();
            try
            {
                if (bodyObj is not Body2 body) return false;
                var tess = body.GetTessellation(null) as Tessellation;
                if (tess == null) return false;
                tess.NeedVertexNormal = false;
                tess.SurfacePlaneTolerance = planeToleranceM;
                tess.SurfacePlaneAngleTolerance = Math.PI / 90;
                if (!tess.Tessellate()) return false;
                int vertexCount = tess.GetVertexCount();
                int facetCount = tess.GetFacetCount();
                if (vertexCount < 3 || facetCount < 1) return false;
                var positions = new List<float>(vertexCount * 3);
                for (int i = 0; i < vertexCount; i++)
                {
                    if (tess.GetVertexPoint(i) is double[] p && p.Length >= 3)
                    {
                        positions.Add((float)p[0]); positions.Add((float)p[1]); positions.Add((float)p[2]);
                    }
                    else return false;
                }
                var indices = new List<uint>(facetCount * 3);
                // facet 按 int 全局索引；GetFaceFacets(face) 在 SW2025 返回 null，不能按面枚举
                for (int fid = 0; fid < facetCount; fid++)
                {
                    foreach (var idx in FacetTriangle(tess, fid))
                        indices.Add(idx);
                }
                if (indices.Count < 3) return false;
                mesh.Positions = positions.ToArray();
                mesh.Indices = indices.ToArray();
                return true;
            }
            catch (Exception ex)
            {
                warnings.Add("实体网格化失败: " + ex.Message);
                return false;
            }
        }

        /** 单个 facet → 三角形顶点索引；经有向 fin 边链接顶点（保绕向），失败退化为去重集合 */
        private static IEnumerable<uint> FacetTriangle(Tessellation tess, int facetId)
        {
            if (tess.GetFacetFins(facetId) is not int[] finIds || finIds.Length < 3) yield break;
            var edges = new List<int[]>(finIds.Length);
            foreach (var finId in finIds)
            {
                if (tess.GetFinVertices(finId) is int[] pair && pair.Length >= 2)
                    edges.Add(new[] { pair[0], pair[1] });
            }
            if (edges.Count < 3) yield break;
            int a = edges[0][0], b = edges[0][1];
            int? c = null;
            for (int i = 1; i < edges.Count && c == null; i++)
                if (edges[i][0] == b && edges[i][1] != a) c = edges[i][1];
            if (c == null)
                for (int i = 1; i < edges.Count && c == null; i++)
                    if (edges[i][1] == b && edges[i][0] != a) c = edges[i][0];
            if (c == null)
            {
                var distinct = new List<int>();
                foreach (var e in edges) { if (!distinct.Contains(e[0])) distinct.Add(e[0]); if (!distinct.Contains(e[1])) distinct.Add(e[1]); }
                if (distinct.Count < 3) yield break;
                yield return (uint)distinct[0]; yield return (uint)distinct[1]; yield return (uint)distinct[2];
                yield break;
            }
            yield return (uint)a; yield return (uint)b; yield return (uint)c.Value;
        }

        /**
         * MathTransform.ArrayData → glTF 列主序 4x4。
         * 实测 ArrayData 为「3x4 按列读 + 平移列」：a[0..2]=第0列，a[3..5]=第1列，a[6..8]=第2列，
         * a[9..11]=平移，a[12..15]=1,0,0,0（已与原生 SaveAs GLB 的节点矩阵逐元素核对）。
         */
        public static double[] MatrixOf(MathTransform tr)
        {
            var g = new double[16] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
            if (tr?.ArrayData is double[] a && a.Length >= 12)
            {
                for (int c = 0; c < 3; c++)
                    for (int r = 0; r < 3; r++)
                        g[c * 4 + r] = a[c * 3 + r];
                g[12] = a[9]; g[13] = a[10]; g[14] = a[11];
            }
            return g;
        }

        /** 提取一个实体的解析圆柱面清单（mm）。axis 指向 +t 方向的候选由前端归一。 */
        public static JObject AnalyzeCylinders(Body2 body)
        {
            var rows = new JArray();
            try
            {
                var faces = body.GetFaces() as object[] ?? Array.Empty<object>();
                var seen = new HashSet<string>();
                foreach (var f in faces.OfType<Face2>())
                {
                    try
                    {
                        if (f.GetSurface() is not Surface surf || !surf.IsCylinder()) continue;
                        if (surf.CylinderParams is not double[] p || p.Length < 7) continue;
                        double r = p[6] * 1000.0;
                        if (r <= 0.2 || r > 5000) continue; // 过滤噪声
                        var axis = new[] { p[3], p[4], p[5] };
                        var center = new[] { p[0], p[1], p[2] };
                        double lenMm = 0;
                        try
                        {
                            double areaM2 = f.GetArea();
                            lenMm = areaM2 / (2 * Math.PI * p[6]) * 1000.0; // 侧面积 → 沿轴长度（前端用网格顶点精化）
                        }
                        catch { }
                        // 同一圆柱可能被分成多片：按参数去重，沿轴范围由前端从网格顶点求出
                        string key = $"{Math.Round(axis[0], 4)},{Math.Round(axis[1], 4)},{Math.Round(axis[2], 4)},{Math.Round(center[0] * 100, 1)},{Math.Round(center[1] * 100, 1)},{Math.Round(center[2] * 100, 1)},{Math.Round(r, 2)}";
                        if (!seen.Add(key)) continue;
                        rows.Add(new JObject
                        {
                            ["axisM"] = new JArray(axis.Select(v => (JToken)Math.Round(v, 6))),
                            ["centerM"] = new JArray(center.Select(v => (JToken)Math.Round(v, 6))),
                            ["rMm"] = Math.Round(r, 3),
                            ["lenMm"] = Math.Round(lenMm, 2),
                        });
                    }
                    catch { }
                }
            }
            catch { }
            return new JObject { ["cylinders"] = rows };
        }

        /** 三角网格量化：位置 → 相对 bbox 最小角的整数步长（mm），索引不变。 */
        public static JObject QuantizeMesh(IReadOnlyList<BodyMesh> bodies, double stepMm)
        {
            double stepM = stepMm / 1000.0;
            double mnX = double.MaxValue, mnY = double.MaxValue, mnZ = double.MaxValue;
            foreach (var b in bodies)
                for (int i = 0; i + 2 < b.Positions.Length; i += 3)
                {
                    mnX = Math.Min(mnX, b.Positions[i]); mnY = Math.Min(mnY, b.Positions[i + 1]); mnZ = Math.Min(mnZ, b.Positions[i + 2]);
                }
            if (mnX == double.MaxValue) return null;
            var deltas = new List<int>();
            var indices = new List<int>();
            uint vertexBase = 0;
            foreach (var b in bodies)
            {
                for (int i = 0; i < b.Positions.Length; i += 3)
                {
                    deltas.Add((int)Math.Round((b.Positions[i] - mnX) / stepM));
                    deltas.Add((int)Math.Round((b.Positions[i + 1] - mnY) / stepM));
                    deltas.Add((int)Math.Round((b.Positions[i + 2] - mnZ) / stepM));
                }
                foreach (var idx in b.Indices) indices.Add((int)(idx + vertexBase));
                vertexBase += (uint)(b.Positions.Length / 3);
            }
            return new JObject
            {
                ["qMm"] = stepMm,
                ["minMm"] = new JArray { Math.Round(mnX * 1000, 3), Math.Round(mnY * 1000, 3), Math.Round(mnZ * 1000, 3) },
                ["pos"] = new JArray(deltas),
                ["idx"] = new JArray(indices),
            };
        }
    }
}
