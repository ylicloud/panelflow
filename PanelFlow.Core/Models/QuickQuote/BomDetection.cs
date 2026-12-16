using System.Collections.Immutable;
using PanelFlow.Core.Utilities;

namespace PanelFlow.Core.Models.QuickQuote;

public enum BomField { Serial, Cabinet, Tag, Placement, Name, Spec, Quantity, Unit, Manufacturer, Remark }
public enum BomSheetRole { Empty, Detail, Summary, Note, Mixed, Unknown }
public enum BomRowRole { Header, Note, CabinetTitle, Total, Detail, Unknown }
public enum BomConfidence { High, Medium, Low }
public enum BomCabinetSource { None, Column, Section, Sheet, File }
public enum BomIssue
{
    NoHeader, AmbiguousField, InferredCabinet, UnmappedColumn, MissingMapping, UnknownRow,
    CabinetConflict, SheetSuffix, MissingCabinet, MultipleCabinets, SingleDetail, Summary, Hidden, FormulaOrError,
    MissingIdentity, PartialIdentity, NumericSpec, InvalidQuantity, UnitConflict, FractionalQuantity,
    CustomerSupply, SupplyScope, RepeatedDetail, NoDetail
}

/// <summary>仅为核对建议。空坐标表示整页或文件级，所有原文通过 M1 坐标查回。</summary>
public sealed record BomFinding(BomIssue Issue, string Reason, int? RowNo = null, int? ColumnNo = null,
    string? Evidence = null);

public sealed record BomMapping(int FirstRow, int LastRow, int? HeaderRow,
    ImmutableDictionary<BomField, int> Columns, BomConfidence Confidence, string Evidence);

public sealed record BomComponent(
    string? Cabinet, BomCabinetSource CabinetSource, string? Tag, string? Placement,
    string? Name, string? Spec, decimal? Quantity, string? Unit, string? Manufacturer, string? Remark);

public sealed record BomDetectedRow(int RowNo, BomRowRole Role, BomComponent? Component = null);

/// <summary>同一页内的建议分柜，不代表实际台数。不同页的同号柜仍各自保留。</summary>
public sealed record BomUnitCandidate(string Code, ImmutableArray<int> RowNumbers)
{
    public int Ktlx => BjbKtlxHelper.InferFromUnitName(Code);
}

public sealed record BomDetectedSheet(
    int SheetNo, string Name, BomSheetRole Role, ImmutableArray<BomMapping> Mappings,
    ImmutableArray<BomDetectedRow> Rows, ImmutableArray<BomUnitCandidate> Units,
    ImmutableArray<BomFinding> Findings)
{
    public bool NeedsReview => !Findings.IsEmpty;
    public int DetailCount => Rows.Count(r => r.Role == BomRowRole.Detail);
}

public sealed record BomDetectedFile(string RelativePath, string? Sha256, ImmutableArray<BomDetectedSheet> Sheets);

public enum BomMatchKind { SameFile, SameNameRevision, SameCode, CrossGroupCode, SameConfiguration }
public sealed record BomLocation(string RelativePath, int? SheetNo = null, string? Cabinet = null);
public sealed record BomMatch(BomMatchKind Kind, ImmutableArray<BomLocation> Sources);
public sealed record BomReviewGroup(BomIssue Issue, string Directory, string Pattern, ImmutableArray<BomLocation> Sources);
public sealed record BomDetection(ImmutableArray<BomDetectedFile> Files, ImmutableArray<BomMatch> Matches,
    ImmutableArray<BomReviewGroup> ReviewGroups);
