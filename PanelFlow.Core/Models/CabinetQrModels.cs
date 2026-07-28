namespace PanelFlow.Core.Models;

public class CabinetQrLinkDto
{
    public string Token { get; set; } = string.Empty;
    public string PublicUrl { get; set; } = string.Empty;
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
}

public class CabinetQrViewModel
{
    public string Token { get; set; } = string.Empty;
    public string Fabh { get; set; } = string.Empty;
    public string QuotationName { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public string CabinetName { get; set; } = string.Empty;
    public bool ShowAuthorizedFields { get; set; }
    public bool IsLoggedIn { get; set; }
    public string? LoginUserDisplayName { get; set; }
    public string LoginUrl { get; set; } = string.Empty;
    public List<CabinetQrComponentRow> Components { get; set; } = [];
}

public class CabinetQrComponentRow
{
    public int Seq { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Spec { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal Qty { get; set; }
    public decimal? UnitPrice { get; set; }
    public decimal? FloatRate { get; set; }
    public string? Vendor { get; set; }
    public decimal? Amount { get; set; }
}
