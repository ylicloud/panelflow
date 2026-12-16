using System.Collections.Immutable;

namespace PanelFlow.Core.Models.QuickQuote;

public enum BomScanStatus
{
    Complete, UnsupportedFormat, ReadFailed,
    InvalidWorkbook, Encrypted, FormatMismatch, LimitExceeded, Incomplete
}

public enum BomSheetVisibility { Visible, Hidden, VeryHidden }
public enum BomValueKind { Text, Number, Boolean, Error }

/// <summary>失败或跳过时不发布部分工作簿；未知页数与零个非空页含义不同。</summary>
public sealed record BomFileScan(
    string RelativePath, BomScanStatus Status, string? Reason = null,
    long? ByteLength = null, string? Sha256 = null, int? SheetCount = null,
    BomWorkbook? Workbook = null);

public sealed record BomWorkbook(string Format, bool Uses1904Dates, ImmutableArray<BomSheet> Sheets)
{
    public int NonEmptySheetCount => Sheets.Count(sheet => !sheet.Rows.IsEmpty);
    public int NonEmptyRowCount => Sheets.Sum(sheet => sheet.Rows.Length);
}

// 页、行、列及合并区域均按 Excel 从 1 开始计数，不按过滤后的列表位置重排。
public sealed record BomSheet(
    int SheetNo, string Name, BomSheetVisibility Visibility,
    ImmutableArray<BomMergedRange> MergedRanges, ImmutableArray<BomSourceRow> Rows);

public sealed record BomMergedRange(int FirstRow, int LastRow, int FirstColumn, int LastColumn);

public sealed record BomSourceRow(int RowNo, bool IsHidden, ImmutableArray<BomSourceCell> Cells);

/// <summary>
/// 公式与缓存分离；有公式时 Kind 和 RawValue 表示缓存类型和值，缺失缓存时均为空。
/// 数字原值不带格式，DisplayText 仅用于预览，不能直接作为确认数量。
/// </summary>
public sealed record BomSourceCell(
    int ColumnNo, bool IsHidden, BomValueKind? Kind, string? RawValue,
    string DisplayText, string? Formula, string? NumberFormat);
