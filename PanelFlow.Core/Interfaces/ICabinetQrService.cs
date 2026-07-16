using PanelFlow.Core.Models;

namespace PanelFlow.Core.Interfaces;

public interface ICabinetQrService
{
    Task<CabinetQrLinkDto> GetOrCreateLinkAsync(
        string fabh,
        string unitCode,
        string? createdBy,
        CancellationToken cancellationToken = default);

    Task<CabinetQrLinkDto?> ResolveTokenAsync(
        string token,
        CancellationToken cancellationToken = default);

    Task<CabinetQrViewModel?> BuildViewModelAsync(
        string token,
        bool showAuthorizedFields,
        string loginUrl,
        CancellationToken cancellationToken = default);

    byte[] GenerateQrPng(string url, int pixelsPerModule = 8);
}
