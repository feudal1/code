using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace tools
{
    /// <summary>面类别上下偏差（mm，符号按填写：有 - 为负，无 - 不为负）。</summary>
    public static class FaceCategoryTolerance
    {
        static readonly Regex Symmetric = new(
            @"^(?:±|\+/?\-)\s*([0-9]+(?:\.[0-9]+)?)$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static readonly Regex Bilateral = new(
            @"^([\+\-]?\s*[0-9]+(?:\.[0-9]+)?)\s*[/\^]\s*([\+\-]?\s*[0-9]+(?:\.[0-9]+)?)$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static bool HasLimits(double? upperMm, double? lowerMm)
        {
            return (upperMm.HasValue && Math.Abs(upperMm.Value) > 1e-12)
                || (lowerMm.HasValue && Math.Abs(lowerMm.Value) > 1e-12);
        }

        public static string Format(double? upperMm, double? lowerMm)
        {
            if (!HasLimits(upperMm, lowerMm))
            {
                return "";
            }

            double u = upperMm ?? 0;
            double l = lowerMm ?? 0;
            if (IsSymmetric(u, l))
            {
                return "±" + FormatAbs(Math.Abs(u));
            }

            return FormatSigned(u) + "/" + FormatSigned(l);
        }

        public static bool IsSymmetric(double upperMm, double lowerMm)
        {
            return upperMm > 1e-12
                && lowerMm < -1e-12
                && Math.Abs(upperMm + lowerMm) < 1e-9;
        }

        public static bool TryParse(string? text, out double? upperMm, out double? lowerMm)
        {
            upperMm = null;
            lowerMm = null;
            string t = (text ?? "").Trim().Replace(" ", "").Replace("＋", "+").Replace("－", "-");
            if (string.IsNullOrWhiteSpace(t))
            {
                return true;
            }

            var sym = Symmetric.Match(t);
            if (sym.Success
                && double.TryParse(sym.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double s)
                && s > 0)
            {
                upperMm = s;
                lowerMm = -s;
                return true;
            }

            var bil = Bilateral.Match(t);
            if (bil.Success
                && TryParseSigned(bil.Groups[1].Value, out double u)
                && TryParseSigned(bil.Groups[2].Value, out double l))
            {
                upperMm = u;
                lowerMm = l;
                return true;
            }

            if (TryParseSigned(t, out double one) && Math.Abs(one) > 1e-12)
            {
                upperMm = one;
                lowerMm = one;
                return true;
            }

            return false;
        }

        public static bool TryParseInput(string? raw, out double? value)
        {
            value = null;
            string t = (raw ?? "").Trim().Replace(" ", "").Replace("＋", "+").Replace("－", "-");
            if (string.IsNullOrWhiteSpace(t))
            {
                return true;
            }

            if (!TryParseSigned(t, out double v))
            {
                return false;
            }

            value = v;
            return true;
        }

        static bool TryParseSigned(string raw, out double value)
        {
            value = 0;
            string t = (raw ?? "").Trim().Replace(" ", "").Replace("＋", "+").Replace("－", "-");
            if (string.IsNullOrWhiteSpace(t))
            {
                return false;
            }

            return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        static string FormatAbs(double v)
        {
            return v.ToString("0.####", CultureInfo.InvariantCulture);
        }

        static string FormatSigned(double v)
        {
            string abs = FormatAbs(Math.Abs(v));
            return v < 0 ? "-" + abs : "+" + abs;
        }
    }
}
