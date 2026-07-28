using Microsoft.AspNetCore.Mvc;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Core.Services;
using PanelFlow.Web.Extensions;
using PanelFlow.Web.Filters;
using PanelFlow.Web.Models.Assembly;

namespace PanelFlow.Web.Controllers;

/// <summary>
/// 装配模块：装配工手机扫码看柜内元件清单，报价员/管理员可打印柜二维码标签。
/// </summary>
public class AssemblyController : Controller
{
    private readonly IAssemblyService _assemblyService;
    private readonly ICabinetQrService _qrService;
    private readonly ICabinetAssignService _assignService;
    private readonly ICabinetStatusService _statusService;
    private readonly ICabinetPhotoService _photoService;

    public AssemblyController(
        IAssemblyService assemblyService,
        ICabinetQrService qrService,
        ICabinetAssignService assignService,
        ICabinetStatusService statusService,
        ICabinetPhotoService photoService)
    {
        _assemblyService = assemblyService;
        _qrService = qrService;
        _assignService = assignService;
        _statusService = statusService;
        _photoService = photoService;
    }

    private CabinetStatusActor RequireActor()
    {
        var login = HttpContext.Session.GetLoginUser()
            ?? throw new InvalidOperationException("未登录");
        return new CabinetStatusActor
        {
            UserName = login.UserName,
            RoleJs = RoleMapper.GetRoleId(login.RoleName)
        };
    }

    /// <summary>装配任务入口：选一个报价单进去看它下面所有柜。</summary>
    [HttpGet]
    [RoleAuthorize(RoleNames.Admin, RoleNames.Assembler, RoleNames.Quoter, RoleNames.ProductionManager)]
    public IActionResult Index(string? fabh)
    {
        ViewData["Title"] = "装配任务";
        ViewData["BreadcrumbTitle"] = "装配任务";
        return View(new AssemblyIndexViewModel { Fabh = (fabh ?? string.Empty).Trim() });
    }

    /// <summary>报价单下所有柜的列表（装配工点某个柜进入清单）。</summary>
    [HttpGet]
    [Route("Assembly/Cabinets/{fabh}")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.Assembler, RoleNames.Quoter, RoleNames.ProductionManager)]
    public async Task<IActionResult> Cabinets(string fabh)
    {
        ViewData["Title"] = "选择控制柜";
        ViewData["BreadcrumbTitle"] = "装配 / 选择控制柜";
        var trimmed = (fabh ?? string.Empty).Trim();
        var cabinets = await _assemblyService.ListCabinetsAsync(trimmed);

        var rows = new List<CabinetListRow>(cabinets.Count);
        foreach (var cab in cabinets)
        {
            var status = await _statusService.GetOrCreateAsync(trimmed, cab.CabinetCode);
            var purchasers = await _assignService.GetPurchaserSummaryAsync(trimmed, cab.CabinetCode);
            rows.Add(new CabinetListRow
            {
                Cabinet = cab,
                AssignedAssembler = status.AssignedAssembler,
                AssignedInspector = status.AssignedInspector,
                PurchaserCount = purchasers.Count,
                StageText = status.StageText
            });
        }

        var role = HttpContext.Session.GetLoginUser()?.RoleName ?? string.Empty;
        return View(new CabinetListViewModel
        {
            Fabh = trimmed,
            Cabinets = rows,
            CanEditAssign = role == RoleNames.Admin || role == RoleNames.ProductionManager
        });
    }

    /// <summary>生产管理 / 管理员的分配详情页。</summary>
    [HttpGet]
    [Route("Assembly/Assign/{fabh}/{unitCode}")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.ProductionManager)]
    public async Task<IActionResult> Assign(string fabh, string unitCode)
    {
        var view = await _assignService.GetAssignViewAsync(fabh, unitCode);
        if (view == null)
        {
            ViewData["Title"] = "未找到该柜";
            return View("CabinetNotFound", new CabinetNotFoundViewModel
            {
                Fabh = (fabh ?? string.Empty).Trim(),
                CabinetCode = (unitCode ?? string.Empty).Trim()
            });
        }
        ViewData["Title"] = $"分配 - {view.CabinetName}";
        ViewData["BreadcrumbTitle"] = $"装配 / 分配 / {view.CabinetName}";
        return View(new CabinetAssignViewModel { View = view });
    }

    /// <summary>保存分配（装配员/质检员 + 采购员元件行分配）。</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Assembly/Assign/Save")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.ProductionManager)]
    public async Task<IActionResult> AssignSave([FromForm] CabinetAssignSaveRequest request)
    {
        var login = HttpContext.Session.GetLoginUser();
        if (login == null) return Unauthorized();
        var actor = new CabinetStatusActor
        {
            UserName = login.UserName,
            RoleJs = RoleMapper.GetRoleId(login.RoleName)
        };

        try
        {
            await _assignService.SaveAsync(request, actor);
            TempData["Ok"] = "分配已保存";
        }
        catch (Exception ex)
        {
            TempData["Err"] = ex.Message;
        }
        return RedirectToAction(nameof(Assign),
            new { fabh = request.Fabh, unitCode = request.UnitCode });
    }

    /// <summary>扫码落地页（登录角色可见）：顶部生命周期 + 进度条 + 按角色的操作区。</summary>
    [HttpGet]
    [Route("Assembly/Cabinet/{fabh}/{cabinetCode}")]
    [RoleAuthorize(
        RoleNames.Admin, RoleNames.Assembler, RoleNames.Quoter, RoleNames.ProductionManager,
        RoleNames.Purchaser, RoleNames.QualityInspector, RoleNames.Warehouse)]
    public async Task<IActionResult> Cabinet(string fabh, string cabinetCode)
    {
        var detail = await _assemblyService.GetCabinetDetailAsync(fabh, cabinetCode);
        if (detail == null)
        {
            ViewData["Title"] = "未找到该柜";
            return View("CabinetNotFound", new CabinetNotFoundViewModel
            {
                Fabh = (fabh ?? string.Empty).Trim(),
                CabinetCode = (cabinetCode ?? string.Empty).Trim()
            });
        }

        var f = detail.Fabh;
        var u = detail.CabinetCode;
        var status = await _statusService.GetOrCreateAsync(f, u);
        var photos = await _photoService.ListAsync(f, u);
        var summary = await _assignService.GetPurchaserSummaryAsync(f, u);

        var login = HttpContext.Session.GetLoginUser();
        var vm = new CabinetScanViewModel
        {
            Detail = detail,
            Status = status,
            Photos = photos,
            PurchaserSummary = summary,
            CurrentUserName = login?.UserName ?? string.Empty,
            CurrentRoleName = login?.RoleName ?? string.Empty,
            CurrentRoleJs = login == null ? -1 : RoleMapper.GetRoleId(login.RoleName)
        };

        if (vm.CurrentRoleName == RoleNames.Purchaser && !string.IsNullOrEmpty(vm.CurrentUserName))
        {
            vm.MyPurchaseItems = await _assignService.GetPurchaserItemsAsync(f, u, vm.CurrentUserName);
        }

        ViewData["Title"] = $"{detail.CabinetName} - 装配";
        ViewData["BreadcrumbTitle"] = $"装配 / {detail.CabinetName}";
        return View(vm);
    }

    // ============ 状态操作 ============

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Assembly/Status/Purchase")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.Purchaser)]
    public Task<IActionResult> StatusPurchase(string fabh, string unitCode, bool value)
        => RunStatus(fabh, unitCode,
            (a, ct) => _statusService.SetPurchaseAsync(fabh, unitCode, value, a, ct),
            value ? "已下单采购" : "已撤销下单采购");

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Assembly/Status/ArrivalCheck")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.Warehouse)]
    public Task<IActionResult> StatusArrivalCheck(string fabh, string unitCode, bool value)
        => RunStatus(fabh, unitCode,
            (a, ct) => _statusService.SetArrivalCheckAsync(fabh, unitCode, value, a, ct),
            value ? "已到货检验" : "已撤销到货检验");

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Assembly/Status/Assembly")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.Assembler)]
    public Task<IActionResult> StatusAssembly(string fabh, string unitCode, int progress, string? note)
        => RunStatus(fabh, unitCode,
            (a, ct) => _statusService.UpdateAssemblyProgressAsync(fabh, unitCode, progress, note, a, ct),
            "已保存装配进度");

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Assembly/Status/AssemblyDone")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.Assembler)]
    public Task<IActionResult> StatusAssemblyDone(string fabh, string unitCode, bool value)
        => RunStatus(fabh, unitCode,
            (a, ct) => _statusService.SetAssemblyDoneAsync(fabh, unitCode, value, a, ct),
            value ? "装配完成" : "已撤销装配完成");

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Assembly/Status/QcDone")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.QualityInspector)]
    public Task<IActionResult> StatusQcDone(string fabh, string unitCode, bool value, string? note)
        => RunStatus(fabh, unitCode,
            (a, ct) => _statusService.SetQcDoneAsync(fabh, unitCode, value, note, a, ct),
            value ? "质检完成" : "已撤销质检完成");

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Assembly/Status/Ship")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.ProductionManager)]
    public Task<IActionResult> StatusShip(string fabh, string unitCode, bool value)
        => RunStatus(fabh, unitCode,
            (a, ct) => _statusService.SetShipAsync(fabh, unitCode, value, a, ct),
            value ? "已发货" : "已撤销发货");

    private async Task<IActionResult> RunStatus(
        string fabh, string unitCode,
        Func<CabinetStatusActor, CancellationToken, Task<CabinetStatusDto>> action,
        string okMsg)
    {
        try
        {
            await action(RequireActor(), HttpContext.RequestAborted);
            TempData["Ok"] = okMsg;
        }
        catch (Exception ex)
        {
            TempData["Err"] = ex.Message;
        }
        return RedirectToAction(nameof(Cabinet),
            new { fabh, cabinetCode = unitCode });
    }

    /// <summary>管理员查看某柜的流转历史。</summary>
    [HttpGet]
    [Route("Assembly/Status/Log/{fabh}/{unitCode}")]
    [RoleAuthorize(RoleNames.Admin)]
    public async Task<IActionResult> StatusLog(string fabh, string unitCode)
    {
        var f = (fabh ?? string.Empty).Trim();
        var u = (unitCode ?? string.Empty).Trim();
        var detail = await _assemblyService.GetCabinetDetailAsync(f, u);
        if (detail == null)
        {
            ViewData["Title"] = "未找到该柜";
            return View("CabinetNotFound", new CabinetNotFoundViewModel
            {
                Fabh = f,
                CabinetCode = u
            });
        }

        var logs = await _statusService.GetLogAsync(f, u);
        ViewData["Title"] = $"{detail.CabinetName} - 流转历史";
        ViewData["BreadcrumbTitle"] = $"装配 / {detail.CabinetName} / 流转历史";
        return View(new CabinetStatusLogViewModel
        {
            Fabh = f,
            UnitCode = u,
            CabinetName = detail.CabinetName,
            QuotationName = detail.QuotationName,
            Logs = logs
        });
    }

    // ============ 装配照片 ============

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Assembly/Photo/Upload")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.Assembler)]
    public async Task<IActionResult> PhotoUpload(string fabh, string unitCode, IFormFile file)
    {
        var login = HttpContext.Session.GetLoginUser();
        if (login == null) return Unauthorized();

        try
        {
            if (file == null || file.Length == 0)
                throw new InvalidOperationException("未选择文件或文件为空");

            using var ms = new MemoryStream();
            await file.CopyToAsync(ms);
            await _photoService.UploadAsync(new CabinetPhotoUploadRequest
            {
                Fabh = fabh,
                UnitCode = unitCode,
                OriginalFileName = file.FileName,
                ContentType = file.ContentType,
                Content = ms.ToArray()
            }, login.UserName);
            TempData["Ok"] = "照片已上传";
        }
        catch (Exception ex)
        {
            TempData["Err"] = ex.Message;
        }
        return RedirectToAction(nameof(Cabinet),
            new { fabh, cabinetCode = unitCode });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("Assembly/Photo/Delete")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.Assembler)]
    public async Task<IActionResult> PhotoDelete(long id, string fabh, string unitCode)
    {
        try
        {
            await _photoService.DeleteAsync(id);
            TempData["Ok"] = "照片已删除";
        }
        catch (Exception ex)
        {
            TempData["Err"] = ex.Message;
        }
        return RedirectToAction(nameof(Cabinet),
            new { fabh, cabinetCode = unitCode });
    }

    /// <summary>导出柜二维码短链到 Excel，供手持设备批量打印。</summary>
    [HttpGet]
    [Route("Assembly/LabelsExcel/{fabh}")]
    [RoleAuthorize(RoleNames.Admin, RoleNames.Quoter, RoleNames.ProductionManager)]
    public async Task<IActionResult> LabelsExcel(string fabh)
    {
        var currentUser = HttpContext.Session.GetLoginUser()?.UserName;
        var labels = await _qrService.GetOrCreateProjectLabelsAsync(fabh, currentUser);
        if (labels.Count == 0)
            return NotFound("该报价单下无柜级节点。");

        using var workbook = new XSSFWorkbook();
        var sheet = workbook.CreateSheet("柜二维码");

        var headerFont = workbook.CreateFont();
        headerFont.IsBold = true;
        var headerStyle = workbook.CreateCellStyle();
        headerStyle.SetFont(headerFont);

        var header = sheet.CreateRow(0);
        header.CreateCell(0).SetCellValue("项目名称");
        header.Cells[0].CellStyle = headerStyle;
        header.CreateCell(1).SetCellValue("URL");
        header.Cells[1].CellStyle = headerStyle;

        for (var i = 0; i < labels.Count; i++)
        {
            var lbl = labels[i];
            var row = sheet.CreateRow(i + 1);
            row.CreateCell(0).SetCellValue($"{lbl.QuotationName} {lbl.CabinetName}");
            row.CreateCell(1).SetCellValue(lbl.PublicUrl);
        }

        sheet.SetColumnWidth(0, 40 * 256);
        sheet.SetColumnWidth(1, 40 * 256);

        using var ms = new MemoryStream();
        workbook.Write(ms, leaveOpen: true);
        var bytes = ms.ToArray();

        var safeFabh = fabh.Trim().Replace('/', '_').Replace('\\', '_');
        return File(bytes,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"柜二维码_{safeFabh}.xlsx");
    }
}
