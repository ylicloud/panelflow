using System.Globalization;
using System.Text.RegularExpressions;

namespace PanelFlow.Core.Utilities;

/// <summary>
/// 壳体规格尺寸：按 高*宽*深（H*W*D）解析与规范化。
/// </summary>
public static class HousingDimensionHelper
{
    public const decimal HeightMin = 100m;
    public const decimal HeightMax = 2200m;
    public const decimal WidthMin = 100m;
    public const decimal WidthMax = 1400m;
    public const decimal DepthMin = 100m;
    public const decimal DepthMax = 800m;

    /// <summary>示例：高*宽*深</summary>
    public const string ExampleSpec = "2000*800*600";

    private static readonly Regex SeparatorRegex = new(
        @"[xX\u00D7\uFF0A\*]+",
        RegexOptions.Compiled);

    private static readonly Regex SpacesRegex = new(@"\s+", RegexOptions.Compiled);

    public readonly record struct ParsedDimension(decimal Height, decimal Width, decimal Depth);

    /// <summary>
    /// 解析规格：仅认「三个数 + 分隔符」。分隔符可为 x/X/×/＊/* 及空白。
    /// </summary>
    public static bool TryParse(string? raw, out ParsedDimension dim, out string? error)
    {
        dim = default;
        error = null;
        var s = (raw ?? string.Empty).Trim();
        if (s.Length == 0)
        {
            error = "规格为空";
            return false;
        }

        s = SpacesRegex.Replace(s, "");
        s = SeparatorRegex.Replace(s, "*");
        // 去掉首尾多余 *
        s = s.Trim('*');

        var parts = s.Split('*', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3)
        {
            error = "须为高*宽*深三段数字（示例：" + ExampleSpec + "）";
            return false;
        }

        if (!TryParseNumber(parts[0], out var h)
            || !TryParseNumber(parts[1], out var w)
            || !TryParseNumber(parts[2], out var d))
        {
            error = "三段均须为有效数字（示例：" + ExampleSpec + "）";
            return false;
        }

        dim = new ParsedDimension(h, w, d);
        return true;
    }

    /// <summary>规范化为 H*W*D（ASCII *）。解析失败返回 null。</summary>
    public static string? TryNormalize(string? raw)
    {
        if (!TryParse(raw, out var dim, out _))
        {
            return null;
        }

        return FormatNormalized(dim.Height, dim.Width, dim.Depth);
    }

    public static List<string> GetRangeViolations(ParsedDimension dim)
    {
        var list = new List<string>();
        if (dim.Height < HeightMin || dim.Height > HeightMax)
            list.Add($"高 {dim.Height} 不在 {HeightMin}–{HeightMax}");
        if (dim.Width < WidthMin || dim.Width > WidthMax)
            list.Add($"宽 {dim.Width} 不在 {WidthMin}–{WidthMax}");
        if (dim.Depth < DepthMin || dim.Depth > DepthMax)
            list.Add($"深 {dim.Depth} 不在 {DepthMin}–{DepthMax}");
        return list;
    }

    public static string FormatNormalized(decimal h, decimal w, decimal d) =>
        $"{FormatNum(h)}*{FormatNum(w)}*{FormatNum(d)}";

    /// <summary>长方体表面积 2×(H×W + W×D + D×H)，单位与尺寸一致（mm²）。</summary>
    public static decimal ComputeSurfaceArea(decimal height, decimal width, decimal depth) =>
        2m * (height * width + width * depth + depth * height);

    public static decimal ComputeSurfaceArea(ParsedDimension dim) =>
        ComputeSurfaceArea(dim.Height, dim.Width, dim.Depth);

    /// <summary>从规范化或原始规格解析并计算表面积；失败返回 null。</summary>
    public static bool TryComputeSurfaceArea(string? raw, out decimal surfaceArea, out ParsedDimension dim)
    {
        surfaceArea = 0m;
        if (!TryParse(raw, out dim, out _))
            return false;
        surfaceArea = ComputeSurfaceArea(dim);
        return true;
    }

    private static bool TryParseNumber(string s, out decimal value) =>
        decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value)
        || decimal.TryParse(s, NumberStyles.Number, CultureInfo.GetCultureInfo("zh-CN"), out value);

    private static string FormatNum(decimal v)
    {
        if (v == decimal.Truncate(v))
            return ((long)v).ToString(CultureInfo.InvariantCulture);
        return v.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
