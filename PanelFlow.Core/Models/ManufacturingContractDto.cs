namespace PanelFlow.Core.Models;

/// <summary>
/// 制造合同（XMYLB）展示与编辑 DTO。
/// </summary>
public class ManufacturingContractDto
{
    public string ContractNo { get; set; } = string.Empty;
    public string ProjectName { get; set; } = string.Empty;
    public string LegacyContractNo { get; set; } = string.Empty;
    public DateTime? SignDate { get; set; }
    public string Owner { get; set; } = string.Empty;
    public string ContractContent { get; set; } = string.Empty;
    public DateTime? DeliveryDate { get; set; }
    public decimal TotalAmount { get; set; }
    public string CustomerNo { get; set; } = string.Empty;
    public string SignCompany { get; set; } = string.Empty;
    public string QuotationPlanNo { get; set; } = string.Empty;
    public int CurrentStatus { get; set; }
    public string Remark { get; set; } = string.Empty;

    /// <summary>报价人（来自BJFAT.bjr），用于判断当前用户是否有权限编辑/删除。</summary>
    public string Quoter { get; set; } = string.Empty;

    /// <summary>关联报价单控制单元柜/台/箱/盒汇总，如「5柜3台2箱」；无则空。</summary>
    public string UnitTypeSummary { get; set; } = string.Empty;
}
