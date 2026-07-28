using PanelFlow.Core.Models;

namespace PanelFlow.Core.Interfaces;

/// <summary>
/// 柜分配服务：装配员/质检员分配写 CABINET_STATUS，
/// 采购员按元件行分配写 CABINET_PURCHASE_ASSIGN（BJB 快照）。
/// </summary>
public interface ICabinetAssignService
{
    /// <summary>取分配详情页视图（含元件行 + 候选人）。</summary>
    Task<CabinetAssignViewDto?> GetAssignViewAsync(
        string fabh,
        string unitCode,
        CancellationToken cancellationToken = default);

    /// <summary>一次保存全部分配（装配员/质检员 + 采购员分配表）。</summary>
    Task SaveAsync(
        CabinetAssignSaveRequest request,
        CabinetStatusActor actor,
        CancellationToken cancellationToken = default);

    /// <summary>查该柜的采购员分配简报（顶部摘要用）。</summary>
    Task<List<(string PurchaserName, int ItemCount)>> GetPurchaserSummaryAsync(
        string fabh,
        string unitCode,
        CancellationToken cancellationToken = default);

    /// <summary>查该采购员在此柜负责的元件行。</summary>
    Task<List<CabinetAssignItemDto>> GetPurchaserItemsAsync(
        string fabh,
        string unitCode,
        string purchaserName,
        CancellationToken cancellationToken = default);
}
