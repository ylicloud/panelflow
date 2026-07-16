namespace PanelFlow.Infrastructure.Entities;

/// <summary>
/// 控制柜扫码短链映射（CABINET_QR_LINK）。
/// </summary>
public class CabinetQrLink
{
    public long Id { get; set; }
    public string Token { get; set; } = string.Empty;
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public string? CreatedBy { get; set; }
}
