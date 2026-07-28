using PanelFlow.Core.Models;

namespace PanelFlow.Core.Interfaces;

/// <summary>
/// 柜状态服务：读写 CABINET_STATUS，并写 CABINET_STATUS_LOG。
/// 状态派生（Stage）在读取时计算，不落库。
/// </summary>
public interface ICabinetStatusService
{
    /// <summary>取柜状态；若不存在则按需创建初始行后返回。</summary>
    Task<CabinetStatusDto> GetOrCreateAsync(
        string fabh,
        string unitCode,
        CancellationToken cancellationToken = default);

    /// <summary>下单采购 set / 撤销。</summary>
    Task<CabinetStatusDto> SetPurchaseAsync(
        string fabh, string unitCode, bool value, CabinetStatusActor actor,
        CancellationToken cancellationToken = default);

    /// <summary>到货检验 set / 撤销（同步维护柜出生时间点）。</summary>
    Task<CabinetStatusDto> SetArrivalCheckAsync(
        string fabh, string unitCode, bool value, CabinetStatusActor actor,
        CancellationToken cancellationToken = default);

    /// <summary>更新装配进度和备注（不改 AssemblyDone）。</summary>
    Task<CabinetStatusDto> UpdateAssemblyProgressAsync(
        string fabh, string unitCode, int progress, string? note, CabinetStatusActor actor,
        CancellationToken cancellationToken = default);

    /// <summary>装配完成 set / 撤销。</summary>
    Task<CabinetStatusDto> SetAssemblyDoneAsync(
        string fabh, string unitCode, bool value, CabinetStatusActor actor,
        CancellationToken cancellationToken = default);

    /// <summary>质检完成 set / 撤销。</summary>
    Task<CabinetStatusDto> SetQcDoneAsync(
        string fabh, string unitCode, bool value, string? note, CabinetStatusActor actor,
        CancellationToken cancellationToken = default);

    /// <summary>发货完成 set / 撤销。</summary>
    Task<CabinetStatusDto> SetShipAsync(
        string fabh, string unitCode, bool value, CabinetStatusActor actor,
        CancellationToken cancellationToken = default);

    /// <summary>读流转日志（按时间倒序）。</summary>
    Task<List<CabinetStatusLogRow>> GetLogAsync(
        string fabh, string unitCode,
        CancellationToken cancellationToken = default);
}
