using System.ComponentModel.DataAnnotations;

namespace PanelFlow.Core.Models.QuickQuote;

public sealed record DraftSelection(Guid SelectionKey, [property: Required] string RelativePath,
    [property: Range(1, long.MaxValue)] long ByteLength);

/// <summary>RowVersion 取自最近读取的服务端快照。内容版本不代替多窗口并发校验。</summary>
public sealed record DraftRevision(long DraftId, [property: Required] string RowVersion);
public sealed record DraftSummary(DraftRevision Revision, string DraftNo, string Name, string State,
    int CurrentStep, int ContentVersion, DateTime UpdatedAt);
public sealed record DraftFileInfo(long FileId, Guid SelectionKey, int FileVersion, string RelativePath,
    string ParseState, string? Error, int? SheetCount, DateTime? LeaseUntil, bool HasOriginal, string Disposition, string? Reason,
    long ByteLength, string LayoutHint);
public sealed record DraftGroupInfo(long GroupId, string Name, string? OriginalPath);
public sealed record DraftTransfer(DraftSummary Source, DraftSummary Target);
public sealed record DraftUnit(long CabinetId, long GroupId, string? Code, string? Name, int? Ktlx,
    string Scope, string? Note, string ReviewState, long? SourceSheetId, int AllocationCount);
/// <summary>NonEmptyCount 为原页行数；DraftRows 只计本稿，分为待核对、纳入、排除和非明细。DetailCount 含建议分配。</summary>
public sealed record DraftSheetInfo(long SheetId, long FileId, int SheetNo, string Name, int NonEmptyCount,
    string Role, string MappingJson, string HintsJson, string Visibility, int DraftRows, int PendingRows,
    int IncludedRows, int ExcludedRows, int NonDetailRows, int DetailCount);
/// <summary>按单位和采购标志汇总已确认的逐柜分配，不再乘台数。</summary>
public sealed record DraftQuantityTotal(string? Unit, byte? PurchaseFlag, decimal Quantity, int DetailCount);
public sealed record DraftSnapshot(DraftSummary Draft, string StepsJson, string? ComparisonsJson,
    IReadOnlyList<DraftFileInfo> Files, IReadOnlyList<DraftSheetInfo> Sheets, IReadOnlyList<DraftUnit> Units,
    int PendingRows, IReadOnlyList<DraftGroupInfo> Groups, IReadOnlyList<DraftSummary> Siblings, bool CanReplace,
    IReadOnlyList<DraftQuantityTotal> Totals);
public sealed record DraftRowInfo(long SourceRowId, int RowNo, string CellsJson, string RecognizedJson,
    string? CorrectedJson, string Disposition, string ReviewState, string? Reason, IReadOnlyList<DraftAllocation> Allocations,
    bool IsHidden, long GroupId);

public sealed record DraftUnitEdit(long CabinetId, [property: Required, MaxLength(256)] string Name, int Ktlx,
    [property: Required, MaxLength(24)] string Scope, [property: MaxLength(1000)] string? Note = null);
public sealed record DraftAllocation(long CabinetId, decimal Quantity);
public sealed record DraftRowEdit(long SourceRowId, string Disposition, BomComponent? Component = null,
    byte? PurchaseFlag = null, string QtyMode = "Unknown", int? ExpectedUnits = null,
    IReadOnlyList<DraftAllocation>? Allocations = null, [property: MaxLength(500)] string? Reason = null);

public sealed class DraftConflictException() : InvalidOperationException("草稿已变更或本次执行已失效，请刷新后核对。");
public sealed class DraftRuleException(string message) : InvalidOperationException(message);

public static class DraftRules
{
    public static bool ValidQuantity(decimal quantity) =>
        quantity is > 0 and < 100_000_000_000_000m && decimal.Round(quantity, 4) == quantity;

    public static void Validate(DraftRowEdit edit)
    {
        if (edit.Disposition is "Exclude" or "NonDetail")
        {
            if (string.IsNullOrWhiteSpace(edit.Reason) || edit.Allocations?.Count > 0 || edit.Component != null ||
                edit.PurchaseFlag != null || edit.ExpectedUnits != null || edit.QtyMode != "Unknown")
                throw new DraftRuleException("排除或标记非明细须说明原因，且不能分配元件。");
            return;
        }

        var part = edit.Component;
        if (edit.Disposition != "Include" || part?.Quantity is not decimal input || !ValidQuantity(input)
            || string.IsNullOrWhiteSpace(part.Name) && string.IsNullOrWhiteSpace(part.Spec)
            || part.Unit?.Length > 64 || edit.PurchaseFlag is not (0 or 1))
            throw new DraftRuleException("请核对名称、规格、数量、单位及采购属性。");
        if (edit.Allocations is not { Count: > 0 } items || items.Count != edit.ExpectedUnits ||
            items.Select(a => a.CabinetId).Distinct().Count() != items.Count ||
            items.Any(a => !ValidQuantity(a.Quantity)) ||
            (edit.QtyMode switch
            {
                "PerUnit" => items.Any(a => a.Quantity != input),
                "Total" => items.Sum(a => a.Quantity) != input,
                _ => true
            }))
            throw new DraftRuleException("台数、用量口径或逐柜分配不一致。");
        if (part.Unit?.Trim().ToUpperInvariant() is "个" or "只" or "台" or "套" or "件" or "组" or "对" or "块" or "支" or "根" or "PCS" &&
            items.Any(a => a.Quantity % 1 != 0))
            throw new DraftRuleException("该单位不能分割为小数。");
    }
}
