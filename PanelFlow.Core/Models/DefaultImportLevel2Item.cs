namespace PanelFlow.Core.Models;

/// <summary>
/// 导入保存方案时写入控制柜下的默认第2级节点（来自通用项字典 IsDefaultOnImport）。
/// </summary>
public sealed class DefaultImportLevel2Item
{
    public string Name { get; init; } = string.Empty;

    public int Xlx { get; init; }

    /// <summary>规格型号 → BJB.x_ggxh。</summary>
    public string Ggxh { get; init; } = string.Empty;

    /// <summary>单位 → BJB.x_dw。</summary>
    public string DefaultUnit { get; init; } = string.Empty;

    /// <summary>数量 → BJB.x_sl。</summary>
    public decimal Amount { get; init; } = 1m;
}
