namespace PanelFlow.Infrastructure.Entities;

public class CabinetStatusLog
{
    public long Id { get; set; }
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public string FieldName { get; set; } = string.Empty;
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string Action { get; set; } = "Set";
    public string? ChangedBy { get; set; }
    public int? ChangedByRole { get; set; }
    public DateTime ChangedAt { get; set; }
    public string? Note { get; set; }
}
