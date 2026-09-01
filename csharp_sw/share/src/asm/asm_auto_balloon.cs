using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using View = SolidWorks.Interop.sldworks.View;

namespace tools
{
    public static class asm_auto_balloon
    {
        /// <summary>对当前视图执行自动球标，球标文字为零件/装配体文件名（无扩展名）。需已插入 BOM。</summary>
        public static void TryAutoBalloonFileName(DrawingDoc drawingDoc, ModelDoc2 drwModel, View view)
        {
            try
            {
                drwModel.ClearSelection2(true);
                drwModel.Extension.SelectByID2(view.Name, "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0);
                drawingDoc.ActivateView(view.Name);

                AutoBalloonOptions options = drawingDoc.CreateAutoBalloonOptions();
                options.Layout = (int)swBalloonLayoutType_e.swDetailingBalloonLayout_Square;
                options.ReverseDirection = false;
                // 每个实例都标（同零件多处出现时重复标），标注更密
                options.IgnoreMultiple = false;
                // 球标随后手动收紧到引线附着点旁，不搭磁力线
                options.InsertMagneticLine = false;
                options.LeaderAttachmentToFaces = false;
                options.Style = (int)swBalloonStyle_e.swBS_None;
                options.Size = (int)swBalloonFit_e.swBF_Tightest;
                options.UpperTextContent = (int)swBalloonTextContent_e.swBalloonTextFileName;
                options.UpperText = string.Empty;
                options.LowerTextContent = (int)swBalloonTextContent_e.swBalloonTextCustom;
                options.LowerText = string.Empty;
                options.Layername = "-None-";
                options.ItemNumberStart = 1;
                options.ItemNumberIncrement = 1;
                options.ItemOrder = (int)swBalloonItemNumbersOrder_e.swBalloonItemNumbers_DoNotChangeItemNumbers;
                options.EditBalloons = false;
                options.EditBalloonOption = (int)swEditBalloonOption_e.swEditBalloonOption_Resequence;

                object? notes = drawingDoc.AutoBalloon5(options);
                int count = notes is object[] noteArr ? noteArr.Length : 0;
                if (count > 0)
                {
                    CompactBalloonNotes(view, notes);
                    Console.WriteLine($"视图 {view.Name}：已自动球标 {count} 个（FileName）");
                }
                else
                {
                    Console.WriteLine(
                        $"视图 {view.Name}：未添加球标（可能已有球标、轻量零部件或未解析组件）");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"警告：视图 {view.Name} 自动球标失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 把球标文本收紧到各自引线附着点旁：默认 Square 布局会把文本撒在视图四周很远。
        /// 取每个球标的箭头位置（零部件附着点），文本中心摆在附着点旁
        /// （SetTextPoint 锚点为文本中心；左半视图放右侧、右半视图放左侧，默认在上方，贴图框顶部则放下方），
        /// 并按半宽/半高钳制在图框安全区内，与已摆放文本重叠时自动上移避让。
        /// </summary>
        private static void CompactBalloonNotes(View view, object notes)
        {
            try
            {
                if (notes is not object[] noteArray || noteArray.Length == 0)
                {
                    return;
                }

                double viewCx = 0;
                if (view.GetOutline() is double[] outline && outline.Length >= 4)
                {
                    viewCx = (outline[0] + outline[2]) / 2;
                }

                const double gapX = 0.004;
                const double gapY = 0.003;
                const double sheetLeft = 0.020;
                const double sheetRight = 0.290;
                const double sheetTop = 0.198;
                const double sheetBottom = 0.032;
                var placed = new List<double[]>();
                int moved = 0;

                foreach (object item in noteArray)
                {
                    if (item is not Note note)
                    {
                        continue;
                    }
                    try
                    {
                        // 附着点：优先箭头位置，取不到退回文本当前位置
                        double ax;
                        double ay;
                        if (note.GetArrowHeadCount() >= 1
                            && note.GetArrowHeadAtIndex(0) is double[] arrow
                            && arrow.Length >= 2)
                        {
                            ax = arrow[0];
                            ay = arrow[1];
                        }
                        else if (note.GetTextPoint() is double[] tp && tp.Length >= 2)
                        {
                            ax = tp[0];
                            ay = tp[1];
                        }
                        else
                        {
                            continue;
                        }

                        // 文本占位估算：字高 ×（中文按全宽、ASCII 按 0.68 宽）；
                        // 球标可能带项号前缀，且实际渲染比字高略宽，整体再留 15% 余量
                        string text = note.GetText() ?? string.Empty;
                        double charH = note.GetTextHeightAtIndex(0);
                        if (charH < 0.0035)
                        {
                            charH = 0.0035;
                        }
                        double w = 0;
                        foreach (char ch in text)
                        {
                            w += charH * (ch > 255 ? 1.1 : 0.68);
                        }
                        w = (w + charH * 2) * 1.15;
                        double h = charH * 1.7;

                        // SetTextPoint 锚点是文本中心：左半视图文本放附着点右侧，右半放左侧；默认放上方，贴顶则放下方
                        double cx = ax >= viewCx ? ax + gapX + w / 2 : ax - gapX - w / 2;
                        double cy = ay + gapY + h / 2;
                        cx = Math.Max(sheetLeft + w / 2, Math.Min(sheetRight - w / 2, cx));
                        if (cy + h / 2 > sheetTop)
                        {
                            cy = ay - gapY - h / 2;
                        }

                        for (int attempt = 0; attempt < 10; attempt++)
                        {
                            bool overlaps = false;
                            foreach (double[] r in placed)
                            {
                                if (Math.Abs(cx - r[0]) * 2 < w + r[2] && Math.Abs(cy - r[1]) * 2 < h + r[3])
                                {
                                    overlaps = true;
                                    break;
                                }
                            }
                            if (!overlaps)
                            {
                                break;
                            }
                            cy += h + 0.001;
                            cy = Math.Min(cy, sheetTop - h / 2);
                        }
                        placed.Add(new[] { cx, cy, w, h });

                        note.SetTextPoint(cx, cy, 0);
                        moved++;
                    }
                    catch
                    {
                        // 单个球标摆放失败不影响其余
                    }
                }

                Console.WriteLine($"球标收紧：{moved}/{noteArray.Length} 个文本已摆到引线附着点旁");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"警告：球标收紧失败：{ex.Message}");
            }
        }
    }
}
