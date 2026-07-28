using Microsoft.AspNetCore.Mvc;
using PanelFlow.Core.Interfaces;
using PanelFlow.Web.Extensions;

namespace PanelFlow.Web.Controllers;

public class ShortLinkController : Controller
{
    private readonly ICabinetQrService _qrService;

    public ShortLinkController(ICabinetQrService qrService)
    {
        _qrService = qrService;
    }

    /// <summary>登录用户短链：未登录直接转访客只读页。</summary>
    [HttpGet]
    [Route("c/{token}")]
    public async Task<IActionResult> Resolve(string token)
    {
        var link = await _qrService.ResolveTokenAsync(token);
        if (link == null)
            return NotFound("无效的二维码链接。");

        if (HttpContext.Session.GetLoginUser() == null)
            return RedirectToAction("Resolve", "GuestCabinet", new { token });

        return RedirectToAction("Cabinet", "Assembly",
            new { fabh = link.Fabh, cabinetCode = link.UnitCode });
    }
}
