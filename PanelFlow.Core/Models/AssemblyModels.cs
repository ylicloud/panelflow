namespace PanelFlow.Core.Models;

/// <summary>
/// 装配扫码 - 一台柜的概要信息。
/// 从 BJB 树顶层节点提取（x_bm 长度 = 4 且下面有 x_lx=11 明细）。
/// </summary>
public class CabinetSummaryDto
{
    /// <summary>柜编码（x_bm，如 0001）</summary>
    public string CabinetCode { get; set; } = string.Empty;

    /// <summary>柜名称（x_mc，如 空调箱(K1_K2)）</summary>
    public string CabinetName { get; set; } = string.Empty;

    /// <summary>柜内元件明细行数（x_lx=11）</summary>
    public int ComponentRowCount { get; set; }

    /// <summary>柜内元件总数量（求和 x_sl）</summary>
    public decimal ComponentTotalQty { get; set; }
}

/// <summary>装配扫码 - 一个元件的展示数据。</summary>
public class AssemblyComponentDto
{
    /// <summary>树编码（x_bm）</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>位号（x_wzdh），历史数据可能为空</summary>
    public string PositionNo { get; set; } = string.Empty;

    /// <summary>元件名称（x_mc）</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>规格型号（x_ggxh）</summary>
    public string Spec { get; set; } = string.Empty;

    /// <summary>单位（x_dw）</summary>
    public string Unit { get; set; } = string.Empty;

    /// <summary>数量（x_sl）</summary>
    public decimal Quantity { get; set; }

    /// <summary>厂家（x_sccj）</summary>
    public string Manufacturer { get; set; } = string.Empty;
}

/// <summary>装配扫码 - 柜内元件清单的完整视图数据。</summary>
public class CabinetDetailDto
{
    public string Fabh { get; set; } = string.Empty;
    public string QuotationName { get; set; } = string.Empty;
    public string CabinetCode { get; set; } = string.Empty;
    public string CabinetName { get; set; } = string.Empty;
    public List<AssemblyComponentDto> Components { get; set; } = new();
}
