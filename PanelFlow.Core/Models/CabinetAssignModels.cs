namespace PanelFlow.Core.Models;

/// <summary>分配详情页 - 一行元件（BJB 快照 + 当前分配的采购员）。</summary>
public class CabinetAssignItemDto
{
    public string ItemCode { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public string ItemSpec { get; set; } = string.Empty;
    public string ItemWzdh { get; set; } = string.Empty;
    public decimal Quantity { get; set; }

    /// <summary>当前分配的采购员姓名（未分配时为空）。</summary>
    public string? PurchaserName { get; set; }

    /// <summary>true 表示该行在 BJB 里已经查不到，仅在快照里保留。</summary>
    public bool IsOrphan { get; set; }
}

/// <summary>分配详情页视图 DTO。</summary>
public class CabinetAssignViewDto
{
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public string CabinetName { get; set; } = string.Empty;
    public string QuotationName { get; set; } = string.Empty;

    public string? AssignedAssembler { get; set; }
    public string? AssignedInspector { get; set; }

    public List<CabinetAssignItemDto> Items { get; set; } = new();

    /// <summary>可分配采购员候选（js=3）。</summary>
    public List<AssignCandidateDto> PurchaserCandidates { get; set; } = new();

    /// <summary>可分配装配员候选（js=5）。</summary>
    public List<AssignCandidateDto> AssemblerCandidates { get; set; } = new();

    /// <summary>可分配质检员候选（js=4）。</summary>
    public List<AssignCandidateDto> InspectorCandidates { get; set; } = new();
}

/// <summary>下拉候选人。</summary>
public class AssignCandidateDto
{
    public string UserName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
}

/// <summary>保存分配的请求体。</summary>
public class CabinetAssignSaveRequest
{
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;

    public string? AssignedAssembler { get; set; }
    public string? AssignedInspector { get; set; }

    public List<CabinetAssignSavePurchaseRow> PurchaseAssignments { get; set; } = new();
}

public class CabinetAssignSavePurchaseRow
{
    public string ItemCode { get; set; } = string.Empty;
    public string? ItemName { get; set; }
    public string? ItemSpec { get; set; }
    public string? ItemWzdh { get; set; }
    public decimal Quantity { get; set; }
    public string? PurchaserName { get; set; }
}
