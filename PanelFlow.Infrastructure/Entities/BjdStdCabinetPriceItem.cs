namespace PanelFlow.Infrastructure.Entities;

/// <summary>标准柜尺寸固定价（BJD_STD_CABINET_PRICE）。</summary>
public class BjdStdCabinetPriceItem
{
    public int Id { get; set; }

    /// <summary>壳体类型：FBT柜 / 仿威图柜。</summary>
    public string HousingType { get; set; } = string.Empty;

    /// <summary>规范化尺寸 H*W*D。</summary>
    public string Spec { get; set; } = string.Empty;

    public decimal? HousingPrice { get; set; }
    public decimal? PackDomestic { get; set; }
    public decimal? PackExport { get; set; }
}
