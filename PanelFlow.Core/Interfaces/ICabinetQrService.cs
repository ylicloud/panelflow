namespace PanelFlow.Core.Interfaces;

public interface ICabinetQrService
{
    Task<CabinetQrLinkDto> GetOrCreateLinkAsync(string fabh, string unitCode, string? createdBy, CancellationToken cancellationToken = default);
    Task<CabinetQrLinkDto?> ResolveTokenAsync(string token, CancellationToken cancellationToken = default);
    Task<List<CabinetQrLabelDto>> GetOrCreateProjectLabelsAsync(string fabh, string? createdBy, CancellationToken cancellationToken = default);
    byte[] GenerateQrPng(string url, int pixelsPerModule = 8);
}

public class CabinetQrLinkDto
{
    public string Token { get; set; } = string.Empty;
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public string PublicUrl { get; set; } = string.Empty;
}

public class CabinetQrLabelDto
{
    public string Fabh { get; set; } = string.Empty;
    public string QuotationName { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public string CabinetName { get; set; } = string.Empty;
    public string Token { get; set; } = string.Empty;
    public string PublicUrl { get; set; } = string.Empty;
    public byte[] QrPng { get; set; } = Array.Empty<byte>();
}
