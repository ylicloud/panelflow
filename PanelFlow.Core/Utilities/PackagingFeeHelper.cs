namespace PanelFlow.Core.Utilities;

/// <summary>
/// 包装费：垫尺寸体积 → 查费率档 → Round(x*p)*1.14*1.03。
/// </summary>
public static class PackagingFeeHelper
{
    public const decimal HeightPadMm = 300m;
    public const decimal WidthPadMm = 200m;
    public const decimal DepthPadMm = 200m;
    public const decimal TaxFactor = 1.14m;
    public const decimal ExtraFactor = 1.03m;

    public readonly record struct RateBand(decimal Zd, decimal Zg, decimal Jg);

    /// <summary>
    /// 垫尺寸体积（m³）：(H+300)*(W+200)*(D+200)/1e9。
    /// </summary>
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

    /// <summary>按顺序取首条 ZD≤x≤ZG 的 JG。</summary>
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

    /// <summary>
    /// fee = Round( Round(x*p) * 1.14 * 1.03 )，中间与最终均取整（四舍五入，AwayFromZero）。
    /// </summary>
    public static bool TryComputeFee(
        string? spec,
        IReadOnlyList<RateBand> rates,
        out decimal fee,
        out decimal volumeM3,
        out decimal unitRateP,
        out string? error)
    {
        fee = 0m;
        volumeM3 = 0m;
        unitRateP = 0m;
        if (!TryComputePaddedVolumeM3(spec, out volumeM3, out error))
            return false;
        if (!TryLookupUnitRate(rates, volumeM3, out unitRateP, out error))
            return false;

        var raw = volumeM3 * unitRateP;
        var rounded = Math.Round(raw, 0, MidpointRounding.AwayFromZero);
        // 乘系数后小数部分四舍五入到元
        fee = Math.Round(rounded * TaxFactor * ExtraFactor, 0, MidpointRounding.AwayFromZero);
        return true;
    }
}
