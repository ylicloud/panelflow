namespace PanelFlow.Infrastructure.Entities;

/// <summary>
/// STD_L2_PRICE_HISTORY：壳体（x_lx=13）按尺寸指纹聚合的历史报价。
/// 由 SP_RefreshL2PriceHistory 刷新。
/// </summary>
public class StdL2PriceHistory
{
    public int Id { get; set; }
    public int x_lx { get; set; } = 13;
    public string x_wzdh { get; set; } = string.Empty;
    public string? ggxh { get; set; }
    public string? x_mc { get; set; }
    public string? x_dw { get; set; }
    public string? x_sccj { get; set; }
    public decimal last_price { get; set; }
    public string? last_fabh { get; set; }
    public DateTime? last_date { get; set; }
    public decimal? avg_price { get; set; }
    public int avg_count { get; set; }
    public decimal? min_price { get; set; }
    public decimal? max_price { get; set; }
    public DateTime? updated_at { get; set; }
}
