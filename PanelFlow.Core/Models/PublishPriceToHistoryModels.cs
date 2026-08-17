namespace PanelFlow.Core.Models;

/// <summary>FillPrice 同步到历史价格：预览结果。</summary>
public class PublishPriceToHistoryPreview
{
    public int InsertCount { get; set; }
    public int UpdateCount { get; set; }
    public int ZeroPriceSkipped { get; set; }
    public int NoSpecSkipped { get; set; }
    public int ConflictFingerprintCount { get; set; }
    public int PublishCandidateCount { get; set; }
    public bool RequiresLargeChangeConfirm { get; set; }
    public IReadOnlyList<PublishPriceLargeChangeItem> LargeChanges { get; set; } = [];
}

/// <summary>相对历史 last_price 变动超过阈值的元件。</summary>
public class PublishPriceLargeChangeItem
{
    public string x_wzdh { get; set; } = string.Empty;
    public string? x_mc { get; set; }
    public string? x_ggxh { get; set; }
    public decimal HistoryLastPrice { get; set; }
    public string? HistoryLastFabh { get; set; }
    public DateTime? HistoryLastDate { get; set; }
    public decimal CurrentPrice { get; set; }
    public decimal ChangePercent { get; set; }
}

/// <summary>FillPrice 同步到历史价格：写入结果。</summary>
public class PublishPriceToHistoryResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public int InsertCount { get; set; }
    public int UpdateCount { get; set; }
    public int ZeroPriceSkipped { get; set; }
    public int NoSpecSkipped { get; set; }
    public int ConflictFingerprintCount { get; set; }
    public bool RequiresLargeChangeConfirm { get; set; }
    public IReadOnlyList<PublishPriceLargeChangeItem> LargeChanges { get; set; } = [];
}
