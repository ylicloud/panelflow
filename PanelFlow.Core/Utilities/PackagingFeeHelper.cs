namespace PanelFlow.Core.Utilities;

/// <summary>
/// 包装费计算：标准尺寸固定总价优先；否则体积/出口 JG ×1.14×1.03 后抹个位。
/// </summary>
public static class PackagingFeeHelper
{
    public const decimal HeightPadMm = 300m;
    public const decimal WidthPadMm = 200m;
    public const decimal DepthPadMm = 200m;
    public const decimal TaxFactor = 1.14m;
    public const decimal ExtraFactor = 1.03m;

    public const string HousingTypeFbt = "FBT柜";
    public const string HousingTypeRittalLike = "仿威图柜";

    public const string PackModeDomestic = "domestic";
    public const string PackModeExport = "export";

    public readonly record struct RateBand(decimal Zd, decimal Zg, decimal Jg);

    public readonly record struct StdPackRow(
        string HousingType,
        string Spec,
        decimal? PackDomestic,
        decimal? PackExport);

    /// <summary>垫尺寸体积（m³）。</summary>
    public static bool TryComputePaddedVolumeM3(string? spec, out decimal volumeM3, out string? error)
    {
        volumeM3 = 0m;
        error = null;
        if (!HousingDimensionHelper.TryParse(spec, out var dim, out var parseErr))
        {
            error = parseErr ?? "规格无法解析";
            return false;
        }

        var mm3 = (dim.Height + HeightPadMm) * (dim.Width + WidthPadMm) * (dim.Depth + DepthPadMm);
        volumeM3 = mm3 / 1_000_000_000m;
        if (volumeM3 <= 0m)
        {
            error = "体积无效";
            return false;
        }

        return true;
    }

    public static bool TryLookupUnitRate(IReadOnlyList<RateBand> rates, decimal volumeM3, out decimal unitRateP, out string? error)
    {
        unitRateP = 0m;
        error = null;
        foreach (var band in rates)
        {
            if (band.Zd <= volumeM3 && band.Zg >= volumeM3)
            {
                unitRateP = band.Jg;
                return true;
            }
        }

        error = $"体积 {volumeM3:0.####} m³ 未命中费率档";
        return false;
    }

    /// <summary>个位截断为 0（向下取到十位），如 702→700。</summary>
    public static decimal TruncateOnes(decimal fee) =>
        Math.Floor(fee / 10m) * 10m;

    /// <summary>基准价 ×1.14×1.03 后四舍五入到元，再抹个位。</summary>
    public static decimal ApplyFactorsAndTruncate(decimal baseJg)
    {
        var rounded = Math.Round(baseJg * TaxFactor * ExtraFactor, 0, MidpointRounding.AwayFromZero);
        return TruncateOnes(rounded);
    }

    /// <summary>
    /// 优先标准尺寸固定总价；否则国内查体积档 / 出口用 exportJg，再 ×系数并抹零。
    /// </summary>
    public static bool TryComputeFee(
        string? spec,
        string housingType,
        string packMode,
        IReadOnlyList<StdPackRow> stdRows,
        IReadOnlyList<RateBand> volumeRates,
        decimal? exportFixedJg,
        out decimal fee,
        out bool usedStdFixed,
        out string? error)
    {
        fee = 0m;
        usedStdFixed = false;
        error = null;

        var type = (housingType ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(type))
            type = HousingTypeFbt;

        var mode = (packMode ?? string.Empty).Trim();
        if (!string.Equals(mode, PackModeExport, StringComparison.OrdinalIgnoreCase))
            mode = PackModeDomestic;

        var normalized = HousingDimensionHelper.TryNormalize(spec);
        if (normalized == null)
        {
            error = "规格须为高*宽*深三段数字";
            return false;
        }

        // 1) 标准尺寸固定总价（录入已抹零，直接用）
        foreach (var row in stdRows)
        {
            if (!string.Equals(row.HousingType.Trim(), type, StringComparison.OrdinalIgnoreCase))
                continue;
            var rowSpec = HousingDimensionHelper.TryNormalize(row.Spec) ?? (row.Spec ?? string.Empty).Trim();
            if (!string.Equals(rowSpec, normalized, StringComparison.Ordinal))
                continue;

            decimal? fixedPack = string.Equals(mode, PackModeExport, StringComparison.OrdinalIgnoreCase)
                ? row.PackExport
                : row.PackDomestic;
            if (fixedPack is null)
                break; // 该模式无固定价 → 公式

            fee = fixedPack.Value;
            usedStdFixed = true;
            return true;
        }

        // 2) 公式
        if (string.Equals(mode, PackModeExport, StringComparison.OrdinalIgnoreCase))
        {
            if (exportFixedJg is null)
            {
                error = "出口包装费率（XH=15）未配置";
                return false;
            }

            fee = ApplyFactorsAndTruncate(exportFixedJg.Value);
            return true;
        }

        // 国内：Round(x*p) ×1.14×1.03 → 抹个位
        if (!TryComputePaddedVolumeM3(normalized, out var volumeM3, out error))
            return false;
        if (!TryLookupUnitRate(volumeRates, volumeM3, out var unitRateP, out error))
            return false;

        var mid = Math.Round(volumeM3 * unitRateP, 0, MidpointRounding.AwayFromZero);
        fee = TruncateOnes(Math.Round(mid * TaxFactor * ExtraFactor, 0, MidpointRounding.AwayFromZero));
        return true;
    }
}
