namespace PanelFlow.Infrastructure.Entities;

public class CabinetStatus
{
    public long Id { get; set; }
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

    public DateTime CreatedAt { get; set; }
}
