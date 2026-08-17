namespace PanelFlow.Infrastructure.Entities;

/// <summary>包装费费率库（新，BJD_BZB_NEW）。与历史 BJD_BZB 隔离。</summary>
public class BjdBzbNewItem
{
    public int XH { get; set; }
    public decimal? ZD { get; set; }
    public decimal? ZG { get; set; }
    public decimal? JG { get; set; }
}
