using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;

namespace SolidWorksAddinStudy.Services
{
    /// <summary>链传动齿轮位置计算服务。</summary>
    public static class ChainTransmissionService
    {
        /// <summary>链传动计算结果。</summary>
        public sealed class ChainCalcResult
        {
            /// <summary>节圆直径（mm）。</summary>
            public double PitchCircleDiameterMm { get; set; }

            /// <summary>齿数。</summary>
            public int ToothCount { get; set; }

            /// <summary>中心距（mm）。</summary>
            public double CenterDistanceMm { get; set; }

            /// <summary>电机中心到两节圆中心连线的垂直距离（mm）。</summary>
            public double MotorToCenterLineDistanceMm { get; set; }

            /// <summary>链条与水平线夹角（度）。</summary>
            public double ChainAngleDegrees { get; set; }

            /// <summary>备注说明。</summary>
            public string? Note { get; set; }
        }

        /// <summary>
        /// 计算链传动中电机中心位置。
        /// </summary>
        /// <param name="pitchCircleDiameterMm">节圆直径（mm）。</param>
        /// <param name="toothCount">齿数。</param>
        /// <param name="centerDistanceMm">两链轮中心距（mm）。</param>
        /// <param name="motorDistanceRangeStartMm">电机距离起始值（mm）。</param>
        /// <param name="motorDistanceRangeEndMm">电机距离结束值（mm）。</param>
        /// <returns>一系列计算结果。</returns>
        public static List<ChainCalcResult> CalculateMotorPositions(
            double pitchCircleDiameterMm,
            int toothCount,
            double centerDistanceMm,
            double motorDistanceRangeStartMm,
            double motorDistanceRangeEndMm)
        {
            var results = new List<ChainCalcResult>();

            // 验证参数
            if (pitchCircleDiameterMm <= 0 || toothCount <= 0 || centerDistanceMm <= 0)
            {
                return results;
            }

            // 节圆半径
            double radius = pitchCircleDiameterMm / 2.0;

            // 从起始到结束，每隔1mm计算一次
            for (double motorDist = motorDistanceRangeStartMm; 
                 motorDist <= motorDistanceRangeEndMm; 
                 motorDist += 1.0)
            {
                // 电机中心到链轮中心的水平距离
                double horizontalDist = motorDist;

                // 计算链条与水平线的夹角
                // tan(θ) = 中心距 / 水平距离
                double angleRad = Math.Atan(centerDistanceMm / horizontalDist);
                double angleDeg = angleRad * 180.0 / Math.PI;

                // 电机中心到两节圆中心连线的垂直距离
                // 这是从电机中心向两链轮中心连线作垂线的距离
                // 使用几何关系：垂直距离 = 中心距 * sin(θ)
                double verticalDist = centerDistanceMm * Math.Sin(angleRad);

                results.Add(new ChainCalcResult
                {
                    PitchCircleDiameterMm = Math.Round(pitchCircleDiameterMm, 2),
                    ToothCount = toothCount,
                    CenterDistanceMm = Math.Round(centerDistanceMm, 2),
                    MotorToCenterLineDistanceMm = Math.Round(verticalDist, 3),
                    ChainAngleDegrees = Math.Round(angleDeg, 3),
                    Note = $"电机距链轮{Math.Round(motorDist, 1)}mm时的位置"
                });
            }

            return results;
        }

        /// <summary>
        /// 根据JSON请求计算链传动位置。
        /// </summary>
        public static JObject CalculateFromRequest(JObject request)
        {
            try
            {
                // 解析参数
                double pitchCircleDiameter = GetDoubleValue(request, "pitchCircleDiameterMm", 45.16);
                int toothCount = GetIntValue(request, "toothCount", 11);
                double centerDistance = GetDoubleValue(request, "centerDistanceMm", 120.0);
                double rangeStart = GetDoubleValue(request, "rangeStartMm", 80.0);
                double rangeEnd = GetDoubleValue(request, "rangeEndMm", 150.0);

                // 执行计算
                var results = CalculateMotorPositions(
                    pitchCircleDiameter,
                    toothCount,
                    centerDistance,
                    rangeStart,
                    rangeEnd);

                // 构建返回结果
                var resultArray = new JArray();
                foreach (var result in results)
                {
                    resultArray.Add(new JObject
                    {
                        ["节圆直径_mm"] = result.PitchCircleDiameterMm,
                        ["齿数"] = result.ToothCount,
                        ["中心距_mm"] = result.CenterDistanceMm,
                        ["电机到中心连线距离_mm"] = result.MotorToCenterLineDistanceMm,
                        ["链条角度_度"] = result.ChainAngleDegrees,
                        ["备注"] = result.Note ?? ""
                    });
                }

                return new JObject
                {
                    ["success"] = true,
                    ["message"] = $"计算完成，共{results.Count}个位置点",
                    ["count"] = results.Count,
                    ["results"] = resultArray
                };
            }
            catch (Exception ex)
            {
                return new JObject
                {
                    ["success"] = false,
                    ["message"] = $"计算失败: {ex.Message}",
                    ["error"] = ex.ToString()
                };
            }
        }

        private static double GetDoubleValue(JObject obj, string key, double defaultValue)
        {
            if (obj == null || obj[key] == null)
                return defaultValue;

            if (double.TryParse(obj[key]!.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                return value;

            return defaultValue;
        }

        private static int GetIntValue(JObject obj, string key, int defaultValue)
        {
            if (obj == null || obj[key] == null)
                return defaultValue;

            if (int.TryParse(obj[key]!.ToString(), out int value))
                return value;

            return defaultValue;
        }
    }
}
