using PanelFlow.Core.Models;

namespace PanelFlow.Core.Interfaces;

/// <summary>
/// 装配模块 - 扫码看柜内元件相关的查询服务。只读，不修改 BJB。
/// </summary>
public interface IAssemblyService
{
    /// <summary>列出该报价单下所有"柜"（BJB 顶层节点且下面有元件明细）。</summary>
    Task<List<CabinetSummaryDto>> ListCabinetsAsync(string fabh);

    /// <summary>取某台柜的完整元件清单（供装配工手机扫码查看）。</summary>
    Task<CabinetDetailDto?> GetCabinetDetailAsync(string fabh, string cabinetCode);
}
