namespace PanelFlow.Core.Models;

/// <summary>柜派生阶段（不入库，全部从字段派生）。</summary>
public enum CabinetStage
{
    /// <summary>待下单采购</summary>
    WaitingPurchase = 0,

    /// <summary>待到货检验</summary>
    WaitingArrivalCheck = 1,

    /// <summary>待装配</summary>
    WaitingAssembly = 2,

    /// <summary>装配中</summary>
    Assembling = 3,

    /// <summary>待质检</summary>
    WaitingQc = 4,

    /// <summary>待发货</summary>
    WaitingShip = 5,

    /// <summary>已发货（终态）</summary>
    Shipped = 6
}

/// <summary>柜状态视图 DTO：主表字段 + 派生阶段。</summary>
public class CabinetStatusDto
{
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;

    public string? AssignedAssembler { get; set; }
    public string? AssignedInspector { get; set; }

    public bool PurchaseOrdered { get; set; }
    public DateTime? PurchaseOrderedAt { get; set; }
    public string? PurchaseOrderedBy { get; set; }

    public bool ArrivalChecked { get; set; }
    public DateTime? ArrivalCheckedAt { get; set; }
    public string? ArrivalCheckedBy { get; set; }

    public int AssemblyProgress { get; set; }
    public string? AssemblyNote { get; set; }
    public bool AssemblyDone { get; set; }
    public DateTime? AssemblyDoneAt { get; set; }
    public string? AssemblyDoneBy { get; set; }

    public string? QcNote { get; set; }
    public bool QcDone { get; set; }
    public DateTime? QcDoneAt { get; set; }
    public string? QcDoneBy { get; set; }

    public bool ShipDone { get; set; }
    public DateTime? ShipDoneAt { get; set; }
    public string? ShipDoneBy { get; set; }

    public CabinetStage Stage { get; set; }
    public string StageText { get; set; } = string.Empty;
}

/// <summary>柜流转日志展示行。</summary>
public class CabinetStatusLogRow
{
    public long Id { get; set; }
    public string FieldName { get; set; } = string.Empty;
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? ChangedBy { get; set; }
    public int? ChangedByRole { get; set; }
    public DateTime ChangedAt { get; set; }
    public string? Note { get; set; }
}

/// <summary>操作上下文（谁在改）。</summary>
public class CabinetStatusActor
{
    public string UserName { get; set; } = string.Empty;
    public int RoleJs { get; set; }
}
