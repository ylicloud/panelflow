namespace PanelFlow.Infrastructure.Entities;

/// <summary>
/// STD_PRICE_SOURCE：历史价格有效来源白名单。
/// is_active=1 的报价单参与 SP_RefreshPriceHistory 聚合。
/// </summary>
public class StdPriceSource
{
    public string fabh { get; set; } = string.Empty;
    /// <summary>Manual | Established</summary>
    public string source_type { get; set; } = "Manual";
    public bool is_active { get; set; } = true;
    public string? added_by { get; set; }
    public DateTime added_at { get; set; }
    public DateTime updated_at { get; set; }
}
