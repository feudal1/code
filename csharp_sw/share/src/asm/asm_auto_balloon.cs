using System;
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
                options.IgnoreMultiple = true;
                options.InsertMagneticLine = true;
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
    }
}
