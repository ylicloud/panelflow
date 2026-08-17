using PanelFlow.Core.Models;

namespace PanelFlow.Web.Models;

public class HomeIndexViewModel
{
    public LoginUser? User { get; set; }

    /// <summary>程序集版本，与 csproj Version / 最新发布 version 对齐。</summary>
    public string AppVersion { get; set; } = "0.0.0";

    /// <summary>当前 Build（优先取最新一条发布记录的 build）。</summary>
    public string AppBuild { get; set; } = string.Empty;

    /// <summary>按时间倒序的发布记录；首页展示最近若干条。</summary>
    public IReadOnlyList<ReleaseInfo> Releases { get; set; } = [];
}
