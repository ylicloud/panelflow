namespace PanelFlow.Core.Models;

public static class PriceSourceTypes
{
    public const string Manual = "Manual";
    public const string Established = "Established";
}

/// <summary>某报价单在历史来源白名单中的状态。</summary>
public class PriceSourceMembershipDto
{
    public string fabh { get; set; } = string.Empty;
    public bool IsIncluded { get; set; }
    public string? SourceType { get; set; }
    public DateTime? AddedAt { get; set; }
}

/// <summary>维护页：有效来源列表行。</summary>
public class PriceSourceListItemDto
{
    public string fabh { get; set; } = string.Empty;
    public string? famc { get; set; }
    public string? bjr { get; set; }
    public int dqzt { get; set; }
    public string source_type { get; set; } = string.Empty;
    public bool is_active { get; set; }
    public string? added_by { get; set; }
    public DateTime added_at { get; set; }
    public DateTime updated_at { get; set; }
}
