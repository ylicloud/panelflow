using PanelFlow.Core.Models;

namespace PanelFlow.Core.Interfaces;

public interface IPriceHistoryService
{
    Task<PriceHistoryListResult> ListHistoryAsync(
        string? keyword, bool onlySuspect, int page, int pageSize, string? sortBy = "ggxh", bool sortAsc = true);
    Task<IReadOnlyList<PriceSourceRowDto>> GetSourceRowsAsync(string xWzdh);
    Task<(bool Success, string Message)> AddExclusionAsync(string fabh, string? xWzdh, string reason, string userName);
    Task<(bool Success, string Message)> RemoveExclusionAsync(int id, string userName);
    Task<IReadOnlyList<PriceExclusionDto>> ListExclusionsAsync();
    Task<(bool Success, string Message)> RefreshHistoryAsync(string userName);
    Task<(bool Success, string Message)> UpdateAttributesAsync(
        IReadOnlyList<PriceHistoryAttributeUpdateItem> items, string userName);
    Task<(bool Success, string Message, int AffectedCount)> BatchUpdateAttributesAsync(
        PriceHistoryBatchUpdateRequest request, string userName);

    Task<PriceSourceMembershipDto> GetSourceMembershipAsync(string fabh);
    Task<IReadOnlyList<PriceSourceListItemDto>> ListActiveSourcesAsync(string? keyword, int take = 200);

    /// <summary>预检：纳入白名单前相对历史 last_price 的大幅变价清单。</summary>
    Task<(bool Success, string Message, PublishPriceToHistoryPreview? Preview)> PreviewPublishFromQuotationAsync(
        string fabh);

    /// <summary>
    /// 纳入有效来源白名单并立即刷新历史价格。
    /// 有超阈值变价时须 <paramref name="confirmLargeChanges"/> = true。
    /// </summary>
    Task<PublishPriceToHistoryResult> IncludeSourceAndRefreshAsync(
        string fabh, string userName, bool confirmLargeChanges);

    /// <summary>移出有效来源白名单（软删除）并立即刷新历史价格。</summary>
    Task<PublishPriceToHistoryResult> ExcludeSourceAndRefreshAsync(string fabh, string userName);
}
