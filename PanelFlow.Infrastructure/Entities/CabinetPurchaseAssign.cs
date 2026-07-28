namespace PanelFlow.Infrastructure.Entities;

public class CabinetPurchaseAssign
{
    public long Id { get; set; }
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;

    public string ItemCode { get; set; } = string.Empty;
    public string? ItemName { get; set; }
    public string? ItemSpec { get; set; }
    public string? ItemWzdh { get; set; }
    public decimal Quantity { get; set; }

    public string? PurchaserName { get; set; }
    public DateTime AssignedAt { get; set; }
    public string? AssignedBy { get; set; }
}
