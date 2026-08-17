using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace PanelFlow.Web.Models.Quotation;

/// <summary>汇总视图：按分组键写回点数/报价（仅本报价单）。</summary>
public sealed class ApplyFillSummaryGroupPriceRequest
{
    /// <summary>元件名称 x_mc（分组键一部分；允许空字符串表示空名称分组）。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>规格型号 x_ggxh。</summary>
    public string Spec { get; set; } = string.Empty;

    public decimal OldFloatRate { get; set; }
    public decimal OldQuotePrice { get; set; }
    public decimal NewFloatRate { get; set; }
    public decimal NewQuotePrice { get; set; }
}

/// <summary>汇总视图：精确替换规格型号（仅本报价单；可按名称限定）。</summary>
public sealed class ReplaceFillSummarySpecRequest
{
    [Required]
    public string OldSpec { get; set; } = string.Empty;

    [Required]
    public string NewSpec { get; set; } = string.Empty;

    /// <summary>空或省略 = 全单；非空 = 仅该 x_mc。</summary>
    public string? NameFilter { get; set; }

    /// <summary>为 true 时仅匹配 x_mc 为空的元件（优先于 NameFilter）。</summary>
    public bool EmptyNameOnly { get; set; }
}

/// <summary>汇总视图：对选中分组切换采购标志 x_cgf，并同步型号前缀「(客)」。</summary>
public sealed class ToggleCustomerProvidedSpecRequest
{
    [Required]
    [MinLength(1)]
    public List<ToggleCustomerProvidedSpecItem> Items { get; set; } = [];
}

public sealed class ToggleCustomerProvidedSpecItem
{
    /// <summary>元件名称 x_mc（允许空字符串）。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>当前规格型号 x_ggxh。</summary>
    public string Spec { get; set; } = string.Empty;

    /// <summary>当前采购标志：1=采购，0=客户提供。</summary>
    [JsonPropertyName("xcgf")]
    public int Xcgf { get; set; } = 1;

    /// <summary>该分组对应的 L3 编码（x_bm），优先按编码精确写回。</summary>
    public List<string> Codes { get; set; } = [];
}
