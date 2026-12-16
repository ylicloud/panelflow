namespace PanelFlow.Infrastructure.Entities.QuickQuote;

public sealed class QqBatch
{
    public long BatchId { get; set; }
    public required string BatchNo { get; set; }
    public required string Owner { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string State { get; set; } = "Collecting";
    public int ManifestVersion { get; set; } = 1;
    public int SelectedCount { get; set; }
    public string? ComparisonsJson { get; set; }
    public byte[] RowVer { get; set; } = [];
}

public sealed class QqHeader
{
    public long DraftId { get; set; }
    public long BatchId { get; set; }
    public string DraftNo { get; set; } = $"KS{Guid.NewGuid():N}";
    public required string DraftName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string? CustomerNo { get; set; }
    public int? ContactId { get; set; }
    public string? RequestedNo { get; set; }
    public string State { get; set; } = "Editing";
    public byte CurrentStep { get; set; } = 1;
    public string StepStateJson { get; set; } = "{}";
    public int ContentVersion { get; set; } = 1;
    public int? ConfirmedVersion { get; set; }
    public DateTime? ConfirmedAt { get; set; }
    public string? ConfirmedBy { get; set; }
    public byte[]? ConfirmedHash { get; set; }
    public string? PromotedFabh { get; set; }
    public DateTime? PromotedAt { get; set; }
    public string? HeaderSnapshotJson { get; set; }
    public byte[] RowVer { get; set; } = [];
}

public sealed class QqFile
{
    public long FileId { get; set; }
    public long BatchId { get; set; }
    public Guid SelectionKey { get; set; }
    public int FileVersion { get; set; } = 1;
    public bool IsCurrent { get; set; } = true;
    public required string RelativePath { get; set; }
    public required string OriginalName { get; set; }
    public long ByteLength { get; set; }
    public byte[]? Sha256 { get; set; }
    public string? StorageKey { get; set; }
    public DateTime? StoredAt { get; set; }
    public DateTime? PurgedAt { get; set; }
    public string UploadState { get; set; } = "Pending";
    public string ParseState { get; set; } = "Pending";
    public string Disposition { get; set; } = "Pending";
    public string? Reason { get; set; }
    public string LayoutHint { get; set; } = "Unknown";
    public int? SheetCount { get; set; }
    public string? ParserVersion { get; set; }
    public Guid? RunId { get; set; }
    public DateTime? LeaseUntil { get; set; }
    public string? Error { get; set; }
}

public sealed class QqSheet
{
    public long SheetId { get; set; }
    public long BatchId { get; set; }
    public long FileId { get; set; }
    public int SheetNo { get; set; }
    public required string OriginalName { get; set; }
    public required string Visibility { get; set; }
    public required string Role { get; set; }
    public string Disposition { get; set; } = "Pending";
    public string? Reason { get; set; }
    public int NonEmptyCount { get; set; }
    public byte[]? ContentHash { get; set; }
    public required string MappingJson { get; set; }
    public required string HintsJson { get; set; }
}

public sealed class QqSourceRow
{
    public long SourceRowId { get; set; }
    public long BatchId { get; set; }
    public long SheetId { get; set; }
    public int ExcelRowNo { get; set; }
    public bool IsHidden { get; set; }
    public required string CellsJson { get; set; }
    public required byte[] RowHash { get; set; }
}

public sealed class QqGroup
{
    public long GroupId { get; set; }
    public long BatchId { get; set; }
    public long DraftId { get; set; }
    public long? ParentGroupId { get; set; }
    public string Kind { get; set; } = "System";
    public string? OriginalPath { get; set; }
    public string? SuggestedName { get; set; }
    public required string DisplayName { get; set; }
    public int SortOrder { get; set; }
}

public sealed class QqDecision
{
    public long SourceRowId { get; set; }
    public long BatchId { get; set; }
    public long DraftId { get; set; }
    public long GroupId { get; set; }
    public string Disposition { get; set; } = "Pending";
    public string? Reason { get; set; }
    public required string RecognizedJson { get; set; }
    public string? CorrectedJson { get; set; }
    public string DecisionSource { get; set; } = "Rule";
    public string ReviewState { get; set; } = "Pending";
    public string? DecidedBy { get; set; }
    public DateTime? DecidedAt { get; set; }
    public string QtyMode { get; set; } = "Unknown";
    public decimal? InputQty { get; set; }
    public int? ExpectedUnits { get; set; }
    public string? Unit { get; set; }
}

public sealed class QqCabinet
{
    public long CabinetId { get; set; }
    public long BatchId { get; set; }
    public long DraftId { get; set; }
    public long GroupId { get; set; }
    public long? SourceSheetId { get; set; }
    public Guid UnitSetId { get; set; } = Guid.NewGuid();
    public int UnitIndex { get; set; } = 1;
    public string? OriginalCode { get; set; }
    public string? ConfirmedName { get; set; }
    public int? Ktlx { get; set; }
    public int SortOrder { get; set; }
    public required string EvidenceJson { get; set; }
    public string SupplyScope { get; set; } = "Unknown";
    public string? ScopeNote { get; set; }
    public string ReviewState { get; set; } = "Pending";
    public string? FormalUnitBm { get; set; }
}

public sealed class QqDetail
{
    public long DetailId { get; set; }
    public long BatchId { get; set; }
    public long DraftId { get; set; }
    public long SourceRowId { get; set; }
    public long CabinetId { get; set; }
    public int SortOrder { get; set; }
    public string? Name { get; set; }
    public string? Spec { get; set; }
    public string? Manufacturer { get; set; }
    public string? DeviceTag { get; set; }
    public string? Placement { get; set; }
    public string? Remark { get; set; }
    public string? Unit { get; set; }
    public decimal Quantity { get; set; }
    public byte? PurchaseFlag { get; set; }
    public string ReviewState { get; set; } = "Pending";
    public string? FormalBm { get; set; }
    public byte[]? FormalRowHash { get; set; }
}

public sealed class QqLog
{
    public long LogId { get; set; }
    public long BatchId { get; set; }
    public long DraftId { get; set; }
    public byte Step { get; set; }
    public required string Action { get; set; }
    public string Result { get; set; } = "Success";
    public Guid RunId { get; set; } = Guid.NewGuid();
    public int ContentVersion { get; set; }
    public required string Actor { get; set; }
    public DateTime OccurredAt { get; set; }
    public string? Reason { get; set; }
    public string? ChangesJson { get; set; }
    public string? SummaryJson { get; set; }
}

public sealed class QqTemplate
{
    public long TemplateId { get; set; }
    public required string Owner { get; set; }
    public Guid TemplateKey { get; set; }
    public int Version { get; set; }
    public required byte[] LayoutHash { get; set; }
    public required string MappingJson { get; set; }
    public bool Enabled { get; set; }
    public DateTime CreatedAt { get; set; }
}
