using Microsoft.AspNetCore.Mvc;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Services;
using PanelFlow.Web.Extensions;

namespace PanelFlow.Web.Controllers;

public class CabinetController : Controller
{
    private readonly ICabinetQrService _cabinetQrService;

    public CabinetController(ICabinetQrService cabinetQrService)
    {
        _cabinetQrService = cabinetQrService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string token, CancellationToken cancellationToken)
    {
        var loginUser = HttpContext.Session.GetLoginUser();
        var showAuthorized = CanViewAuthorizedFields(loginUser);
        var returnUrl = $"{Request.Path}{Request.QueryString}";
        var loginUrl = Url.Action("Login", "Account", new { returnUrl }) ?? "/Account/Login";

        var model = await _cabinetQrService.BuildViewModelAsync(
            token,
            showAuthorized,
            loginUrl,
            cancellationToken);

        if (model == null)
            return View("NotFound");

        model.IsLoggedIn = loginUser != null;
        model.LoginUserDisplayName = loginUser?.DisplayName ?? loginUser?.UserName;
        return View(model);
    }

    private static bool CanViewAuthorizedFields(PanelFlow.Core.Models.LoginUser? user) =>
        user != null && (
            user.RoleName == RoleNames.Admin
            || user.RoleName == RoleNames.Quoter
            || user.RoleName == RoleNames.ProductionManager);
}
