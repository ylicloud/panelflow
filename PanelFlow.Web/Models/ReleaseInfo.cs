namespace PanelFlow.Web.Models;

/// <summary>
/// 单次发布说明（对应 wwwroot/data/releases.json 中的一项）。
/// </summary>
public class ReleaseInfo
{
    public string Version { get; set; } = string.Empty;

    public string Build { get; set; } = string.Empty;

    /// <summary>发布日期，建议格式 yyyy-MM-dd。</summary>
    public string Date { get; set; } = string.Empty;

    public List<string> Items { get; set; } = [];
}
