using Microsoft.AspNetCore.Mvc;
using PanelFlow.Core.Interfaces;
using PanelFlow.Web.Models.Assembly;

namespace PanelFlow.Web.Controllers;

/// <summary>
/// 访客只读入口：扫码走 /g/{token} 可免登录看柜进度。
/// 只展示阶段和生命周期时间点，隐藏姓名/备注/照片/分配名单。
/// </summary>
public class GuestCabinetController : Controller
{
    private readonly ICabinetQrService _qrService;
    private readonly IAssemblyService _assemblyService;
    private readonly ICabinetStatusService _statusService;

    public GuestCabinetController(
        ICabinetQrService qrService,
        IAssemblyService assemblyService,
        ICabinetStatusService statusService)
    {
        _qrService = qrService;
        _assemblyService = assemblyService;
        _statusService = statusService;
    }

    [HttpGet]
    [Route("g/{token}")]
    public async Task<IActionResult> Resolve(string token)
    {
        var link = await _qrService.ResolveTokenAsync(token);
        if (link == null) return NotFound("无效的二维码链接。");

        var detail = await _assemblyService.GetCabinetDetailAsync(link.Fabh, link.UnitCode);
        if (detail == null) return NotFound("未找到该柜。");

        var status = await _statusService.GetOrCreateAsync(link.Fabh, link.UnitCode);
        return View("Cabinet", new GuestCabinetViewModel
        {
            CabinetName = detail.CabinetName,
            CabinetCode = detail.CabinetCode,
            Fabh = detail.Fabh,
            QuotationName = detail.QuotationName,
            Status = status
        });
    }
}
