using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Core.Rules;
using PanelFlow.Core.Services;
using PanelFlow.Core.Utilities;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Extensions;
using PanelFlow.Web.Extensions;
using PanelFlow.Web.Filters;
using PanelFlow.Web.Helpers;
using PanelFlow.Web.Models.Quotation;
using System.ComponentModel.DataAnnotations;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using System.Globalization;
using System.Text.Json;

namespace PanelFlow.Web.Controllers;

[RoleAuthorize(RoleNames.Admin, RoleNames.Quoter, RoleNames.ProductionManager)]
public class QuotationController : Controller
{
    private readonly IQuotationService _quotationService;
    private readonly ApplicationDbContext _db;
    private readonly ILogger<QuotationController> _logger;
    private readonly IAuditLogService _auditLogService;
    private readonly IElementDictService _elementDictService;
    private readonly IQuotationStructureService _structureService;
    private readonly IQuotationSummaryService _summaryService;
    private readonly IPriceHistoryService _priceHistoryService;

    public QuotationController(
        IQuotationService quotationService,
        ApplicationDbContext db,
        ILogger<QuotationController> logger,
        IAuditLogService auditLogService,
        IElementDictService elementDictService,
        IQuotationStructureService structureService,
        IQuotationSummaryService summaryService,
        IPriceHistoryService priceHistoryService)
    {
        _quotationService = quotationService;
        _db = db;
        _logger = logger;
        _auditLogService = auditLogService;
        _elementDictService = elementDictService;
        _structureService = structureService;
        _summaryService = summaryService;
        _priceHistoryService = priceHistoryService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? keyword, bool includeHistory = false, int page = 1, int pageSize = 30)
    {
        ViewData["Title"] = "报价单";
        ViewData["BreadcrumbTitle"] = "报价单";
        ViewData["CurrentUserName"] = HttpContext.Session.GetLoginUser()?.UserName?.Trim() ?? string.Empty;

        var result = await _quotationService.GetListAsync(keyword, includeHistory, page, pageSize);
        return View(new QuotationListViewModel
        {
            Keyword = keyword?.Trim(),
            IncludeHistory = includeHistory,
            Page = result.Page,
            PageSize = result.PageSize,
            TotalCount = result.TotalCount,
            TotalPages = result.TotalPages,
            Items = result.Items
        });
    }

    [HttpGet]
    public IActionResult Create()
    {
        ViewData["Title"] = "新建报价单";
        ViewData["BreadcrumbTitle"] = "新建报价单";
        return View(new QuotationEditViewModel
        {
            CurrentStatus = 1
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(QuotationEditViewModel model)
    {
        ModelState.Remove(nameof(QuotationEditViewModel.CreatedAt));

        if (!ModelState.IsValid)
        {
            ViewData["Title"] = "新建报价单";
            ViewData["BreadcrumbTitle"] = "新建报价单";
            return View(model);
        }

        if (string.IsNullOrWhiteSpace(model.CustomerName) || string.IsNullOrWhiteSpace(model.CustomerAlias))
        {
            ModelState.AddModelError(string.Empty, "请先通过关键字搜索并选择客户");
            ViewData["Title"] = "新建报价单";
            ViewData["BreadcrumbTitle"] = "新建报价单";
            return View(model);
        }

        var loginUser = HttpContext.Session.GetLoginUser();
        var dto = ToCreateDto(model, loginUser?.UserName);
        var (success, message) = await _quotationService.CreateAsync(dto);
        await WriteQuotationAuditAsync(
            "CreateQuotation",
            dto.QuotationNo,
            success,
            success ? null : message,
            null,
            afterDto: dto);

        if (!success)
        {
            ModelState.AddModelError(string.Empty, message);
            ViewData["Title"] = "新建报价单";
            ViewData["BreadcrumbTitle"] = "新建报价单";
            return View(model);
        }

        TempData["SuccessMessage"] = message;
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> SearchCustomers(string? keyword)
    {
        var kw = (keyword ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(kw))
            return Json(Array.Empty<object>());

        // 仅包含有别名的客户；gsld/gsmc Trim 后与展示一致，再判空与关键字匹配
        var items = await _db.KhylbCustomers
            .AsNoTracking()
            .Where(x =>
                x.gsld.Trim() != string.Empty &&
                (x.gsmc.Trim().Contains(kw) || x.gsld.Trim().Contains(kw)))
            .OrderBy(x => x.gsmc)
            .Take(20)
            .Select(x => new
            {
                CompanyNo = (x.gsbh ?? string.Empty).Trim(),
                CompanyName = (x.gsmc ?? string.Empty).Trim(),
                Alias = (x.gsld ?? string.Empty).Trim()
            })
            .ToListAsync();

        return Json(items);
    }

    /// <summary>
    /// 按客户编号加载联系人（来源 KHYLB_CONTACT，与客户管理一致）。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> SearchContacts(string? companyNo)
    {
        var key = (companyNo ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(key))
            return Json(Array.Empty<object>());

        var items = await _db.KhylbCustomerContacts
            .AsNoTracking()
            .Where(x => x.gsbh == key && x.is_enabled)
            .OrderByDescending(x => x.is_default)
            .ThenBy(x => x.sort_no)
            .ThenBy(x => x.Id)
            .Select(x => new
            {
                Id = x.Id,
                ContactName = (x.lxr ?? string.Empty).Trim(),
                Phone = (x.lxdh ?? string.Empty).Trim(),
                Title = (x.zw ?? string.Empty).Trim(),
                IsDefault = x.is_default
            })
            .ToListAsync();

        return Json(items);
    }

    /// <summary>
    /// 结构维护页检索：与 Index 行操作条件一致，仅返回本人且未成立(dqzt≠10)的报价单。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> SearchQuotations(string? keyword)
    {
        var loginUser = HttpContext.Session.GetLoginUser();
        var loginUserName = (loginUser?.UserName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(loginUserName))
            return Json(Array.Empty<object>());

        var kw = (keyword ?? string.Empty).Trim();
        var cutoff = DateTime.Today.AddYears(-2);

        var query =
            from q in _db.BjfatQuotations.AsNoTracking().WhereOwnerOperable(loginUserName)
            join c0 in _db.KhylbCustomers.AsNoTracking()
                on q.khbh.Trim() equals c0.gsbh into cg
            from c in cg.DefaultIfEmpty()
            where q.fasj.HasValue && q.fasj.Value >= cutoff
            select new { q, c };

        if (!string.IsNullOrWhiteSpace(kw))
        {
            query = query.Where(x =>
                x.q.fabh.Contains(kw) ||
                x.q.famc.Contains(kw) ||
                x.q.bjr.Contains(kw) ||
                x.q.khbh.Contains(kw) ||
                (x.c != null && x.c.gsmc.Contains(kw)) ||
                (x.c != null && x.c.gsld.Contains(kw)));
        }

        var items = await query
            .OrderByDescending(x => x.q.fasj)
            .ThenByDescending(x => x.q.fabh)
            .Take(20)
            .Select(x => new
            {
                quotationNo = (x.q.fabh ?? string.Empty).Trim(),
                quotationName = (x.q.famc ?? string.Empty).Trim(),
                quoter = (x.q.bjr ?? string.Empty).Trim(),
                customerName = (x.c != null ? (x.c.gsmc ?? string.Empty).Trim() : string.Empty),
                currentStatus = x.q.dqzt
            })
            .ToListAsync();

        return Json(items);
    }

    [HttpGet]
    public IActionResult StructureMaintain()
    {
        ViewData["Title"] = "报价单结构维护";
        ViewData["BreadcrumbTitle"] = "报价单结构维护";
        return View();
    }

    [HttpGet]
    public async Task<IActionResult> Summary(string id)
    {
        var loginUser = HttpContext.Session.GetLoginUser();
        var loginUserName = (loginUser?.UserName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(loginUserName))
            return RedirectToAction("Login", "Account");

        var page = await _summaryService.GetPageAsync(id ?? string.Empty, loginUserName);
        if (page is null)
            return NotFound();

        ViewData["Title"] = "报价单汇总";
        ViewData["BreadcrumbTitle"] = "报价单汇总";
        return View(page);
    }

    [HttpGet]
    public async Task<IActionResult> PrecheckSummary(string id)
    {
        var result = await _summaryService.PrecheckAsync(id ?? string.Empty);
        return Json(new { success = true, data = result });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task Summarize(string id, bool ignoreEmptyComponentWarning = false)
    {
        var loginUser = HttpContext.Session.GetLoginUser();
        var loginUserName = (loginUser?.UserName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(loginUserName))
        {
            Response.ContentType = "application/x-ndjson; charset=utf-8";
            await WriteSummaryStreamLineAsync(new { type = "result", success = false, message = "登录已失效，请重新登录后再试" });
            return;
        }

        var quotationNo = (id ?? string.Empty).Trim();

        var page = await _summaryService.GetPageAsync(quotationNo, loginUserName);
        if (page is null)
        {
            Response.ContentType = "application/x-ndjson; charset=utf-8";
            await WriteSummaryStreamLineAsync(new { type = "result", success = false, message = "报价单不存在" });
            await WriteQuotationAuditEntryAsync(
                "RunSummary",
                quotationNo,
                false,
                "报价单不存在");
            return;
        }

        if (!page.CanEdit)
        {
            Response.ContentType = "application/x-ndjson; charset=utf-8";
            await WriteSummaryStreamLineAsync(new { type = "result", success = false, message = "当前报价单不可执行汇总操作" });
            await WriteQuotationAuditEntryAsync(
                "RunSummary",
                quotationNo,
                false,
                "当前报价单不可执行汇总操作");
            return;
        }

        Response.ContentType = "application/x-ndjson; charset=utf-8";
        Response.Headers.CacheControl = "no-cache";

        async Task Report(string message) =>
            await WriteSummaryStreamLineAsync(new { type = "progress", message });

        var result = await _summaryService.RunSummaryAsync(
            quotationNo,
            ignoreEmptyComponentWarning,
            Report,
            HttpContext.RequestAborted);

        await WriteQuotationAuditEntryAsync(
            "RunSummary",
            quotationNo,
            result.Success,
            result.Success ? null : result.Message,
            null,
            new
            {
                stage = result.Stage,
                ignoreEmptyComponentWarning
            });

        await WriteSummaryStreamLineAsync(new
        {
            type = "result",
            success = result.Success,
            message = result.Message,
            stage = result.Stage,
            needsConfirm = !result.Success && result.Stage == "Precheck"
        });
    }

    private async Task WriteSummaryStreamLineAsync(object payload)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(payload);
        await Response.WriteAsync(json + "\n");
        await Response.Body.FlushAsync();
    }

    [HttpGet]
    public async Task<IActionResult> GetSummaryStatus(string id)
    {
        var status = await _summaryService.GetStatusAsync(id ?? string.Empty);
        return Json(new { success = true, data = status });
    }

    [HttpGet]
    public async Task<IActionResult> GetSummaryHzb(string id)
    {
        var rows = await _db.BjbHzbItems.AsNoTracking()
            .Where(x => x.FABH == (id ?? string.Empty).Trim())
            .OrderBy(x => x.x_bm)
            .ToListAsync();
        return Json(new { success = true, data = rows });
    }

    [HttpGet]
    public async Task<IActionResult> GetSummaryXmyjb(string id)
    {
        var fabh = (id ?? string.Empty).Trim();
        var rows = await _db.BjbXmyjbItems.AsNoTracking()
            .Where(x => x.fabh == fabh)
            .OrderBy(x => x.x_sxh)
            .ToListAsync();
        return Json(new { success = true, data = rows });
    }

    [HttpGet]
    public async Task<IActionResult> GetSummaryXmyjhz(string id)
    {
        var fabh = (id ?? string.Empty).Trim();
        var rows = await _db.BjbXmyjhzItems.AsNoTracking()
            .Where(x => x.fabh == fabh)
            .OrderBy(x => x.x_flbh).ThenBy(x => x.x_ggxh)
            .ToListAsync();
        return Json(new { success = true, data = rows });
    }

    [HttpGet]
    public async Task<IActionResult> GetSummaryXmhz(string id)
    {
        var fabh = (id ?? string.Empty).Trim();
        var rows = await _db.BjbXmhzItems.AsNoTracking()
            .Where(x => x.fabh == fabh)
            .OrderBy(x => x.x_hzjb)
            .ToListAsync();
        return Json(new { success = true, data = rows });
    }

    [HttpGet]
    public async Task<IActionResult> GetQuotationTree(string fabh)
    {
        var loginUser = HttpContext.Session.GetLoginUser();
        var loginUserName = (loginUser?.UserName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(loginUserName))
        {
            return Unauthorized(new { success = false, message = "登录已失效，请重新登录后再试" });
        }

        var tree = await _structureService.GetTreeAsync(
            fabh ?? string.Empty, loginUserName, loginUser?.RoleName ?? string.Empty);
        if (tree == null)
        {
            return NotFound(new { success = false, message = "报价单不存在" });
        }

        return Json(new { success = true, data = tree });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyStructure([FromBody] StructureApplyRequest? request)
    {
        if (request == null)
        {
            return BadRequest(new { success = false, message = "请求无效" });
        }

        var loginUser = HttpContext.Session.GetLoginUser();
        var loginUserName = (loginUser?.UserName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(loginUserName))
        {
            return Unauthorized(new { success = false, message = "登录已失效，请重新登录后再试" });
        }

        var result = await _structureService.ApplyAsync(
            request, loginUserName, loginUser?.RoleName ?? string.Empty);

        if (!result.Success)
        {
            return BadRequest(new { success = false, message = result.Message });
        }

        return Ok(new
        {
            success = true,
            message = result.Message,
            addedCount = result.AddedCount,
            skippedCount = result.SkippedCount,
            deletedCount = result.DeletedCount,
            renamedCount = result.RenamedCount,
            reorderedCount = result.ReorderedCount,
            totalRowsWritten = result.TotalRowsWritten
        });
    }

    [HttpGet]
    public async Task<IActionResult> Edit(string id)
    {
        ViewData["Title"] = "编辑报价单";
        ViewData["BreadcrumbTitle"] = "编辑报价单";

        var loginUser = HttpContext.Session.GetLoginUser();
        var userName = (loginUser?.UserName ?? string.Empty).Trim();

        var dto = await _quotationService.GetByQuotationNoAsync(id);
        if (dto == null)
        {
            TempData["ErrorMessage"] = "报价单不存在";
            return RedirectToAction(nameof(Index));
        }

        var (allowed, accessMessage) = await _quotationService.ValidateEditAccessAsync(id, userName);
        if (!allowed)
        {
            TempData["ErrorMessage"] = accessMessage;
            return RedirectToAction(nameof(Index));
        }

        return View(await ToEditModelAsync(dto, userName));
    }

    /// <summary>
    /// 报价明细入口：导入元件 / 填写报价。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Price(string id, string? section)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
        {
            TempData["ErrorMessage"] = "报价单不存在";
            return RedirectToAction(nameof(Index));
        }

        var dto = await _quotationService.GetByQuotationNoAsync(quotationNo);
        if (dto == null)
        {
            TempData["ErrorMessage"] = "报价单不存在";
            return RedirectToAction(nameof(Index));
        }

        var normalizedSection = (section ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedSection != PriceSection.ImportComponents && normalizedSection != PriceSection.FillPrice)
        {
            normalizedSection = dto.CurrentStatus == 1 ? PriceSection.ImportComponents : PriceSection.FillPrice;
        }

        return normalizedSection == PriceSection.FillPrice
            ? RedirectToAction(nameof(FillPrice), new { id = quotationNo })
            : RedirectToAction(nameof(ImportComponents), new { id = quotationNo });
    }

    [HttpGet]
    public async Task<IActionResult> ImportComponents(string id)
    {
        var viewModel = await BuildQuotationPriceViewModelAsync(id, PriceSection.ImportComponents);
        if (viewModel == null)
        {
            TempData["ErrorMessage"] = "报价单不存在";
            return RedirectToAction(nameof(Index));
        }

        await WriteQuotationAuditEntryAsync(
            "OpenImportComponents",
            viewModel.QuotationNo,
            true,
            null,
            null,
            new { section = PriceSection.ImportComponents });

        ViewData["Title"] = "报价";
        ViewData["BreadcrumbTitle"] = "报价";
        return View(viewModel);
    }

    [HttpGet]
    public async Task<IActionResult> FillPrice(string id)
    {
        var viewModel = await BuildQuotationPriceViewModelAsync(id, PriceSection.FillPrice);
        if (viewModel == null)
        {
            TempData["ErrorMessage"] = "报价单不存在";
            return RedirectToAction(nameof(Index));
        }

        await WriteQuotationAuditEntryAsync(
            "OpenFillPrice",
            viewModel.QuotationNo,
            true,
            null,
            null,
            new { section = PriceSection.FillPrice });

        ViewData["Title"] = "报价";
        ViewData["BreadcrumbTitle"] = "报价";
        return View(viewModel);
    }

    /// <summary>
    /// 报价单详情：与填写报价相同的目录树与表格展示，只读。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Details(string id)
    {
        var viewModel = await BuildQuotationPriceViewModelAsync(id, PriceSection.FillPrice);
        if (viewModel == null)
        {
            TempData["ErrorMessage"] = "报价单不存在";
            return RedirectToAction(nameof(Index));
        }

        ViewData["Title"] = "报价单详情";
        ViewData["BreadcrumbTitle"] = "报价单详情";
        viewModel.IsReadOnlyView = true;
        viewModel.CanEdit = false;
        return View("FillPrice", viewModel);
    }

    private async Task<QuotationPriceViewModel?> BuildQuotationPriceViewModelAsync(string id, string activeSection)
    {
        ViewData["Title"] = "报价";
        ViewData["BreadcrumbTitle"] = "报价";

        var dto = await _quotationService.GetByQuotationNoAsync(id);
        if (dto == null)
        {
            return null;
        }

        var quotationNo = (dto.QuotationNo ?? string.Empty).Trim();

        // 一次性加载全部 BJB 行（4/8/12 位），在内存中构建树，避免多次往返数据库
        var allRows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Lx = x.x_lx,
                Ktlx = x.x_ktlx
            })
            .ToListAsync();

        // 过滤特殊行，按编码长度分组
        var rows4 = allRows.Where(x => x.Code.Length == 4 && x.Code != "0" && x.Code != "9999")
                           .OrderBy(x => x.Code).ToList();
        var rows8 = allRows.Where(x => x.Code.Length == 8).ToList();

        // 以Level 2编码前8位作为 HashSet，快速判断 HasLevel3Children
        var level3L2Prefixes = allRows
            .Where(x => x.Code.Length == 12)
            .Select(x => x.Code[..8])
            .ToHashSet(StringComparer.Ordinal);

        // 以Level 1编码作为 HashSet，快速判断 Level 1 节点是否有 Level 2 子行
        var level1WithChildren = rows8
            .Select(x => x.Code[..4])
            .ToHashSet(StringComparer.Ordinal);

        // 构建 Level 1 树节点（含 Level 2 子节点）
        var treeNodes = rows4.Select(l1 =>
        {
            var children = rows8
                .Where(l2 => l2.Code.StartsWith(l1.Code, StringComparison.Ordinal))
                .OrderBy(l2 => l2.Code)
                .Select(l2 => new QuotationTreeLevel2NodeViewModel
                {
                    Code = l2.Code,
                    Name = string.IsNullOrWhiteSpace(l2.Name) ? l2.Code : l2.Name,
                    HasLevel3Children = level3L2Prefixes.Contains(l2.Code)
                })
                .ToList();

            return new QuotationTreeNodeViewModel
            {
                Code = l1.Code,
                Name = string.IsNullOrWhiteSpace(l1.Name) ? l1.Code : l1.Name,
                NodeType = level1WithChildren.Contains(l1.Code) ? "cabinet" : "leaf",
                Ktlx = l1.Ktlx,
                Level2Children = children
            };
        }).ToList();

        // 构建属性视图树节点：Level 2 非器件行，按 x_lx 分组（x_lx=1 为器件，跳过）
        var attrNodes = rows8
            .Where(x => x.Lx.HasValue && x.Lx.Value != 1)
            .GroupBy(x => x.Lx!.Value)
            .Select(g => new QuotationAttrNodeViewModel
            {
                Xlx = g.Key,
                Name = g.First().Name,
                Count = g.Count()
            })
            .OrderBy(x => x.Xlx)
            .ToList();

        // 柜体类型汇总（主类型始终展示；其他仅 count>0 时追加）
        var ktlxCounts = rows4
            .Where(x => x.Ktlx.HasValue)
            .GroupBy(x => x.Ktlx!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        // 权限判断：报价人本人或管理员可编辑
        var loginUser = HttpContext.Session.GetLoginUser();
        var loginUserName = (loginUser?.UserName ?? string.Empty).Trim();
        var loginRole = (loginUser?.RoleName ?? string.Empty).Trim();
        var isAdmin = string.Equals(loginRole, RoleNames.Admin, StringComparison.OrdinalIgnoreCase);
        var isQuoter = string.Equals(loginRole, RoleNames.Quoter, StringComparison.OrdinalIgnoreCase);
        var owner = (dto.Quoter ?? string.Empty).Trim();
        var isOwner = string.Equals(owner, loginUserName, StringComparison.OrdinalIgnoreCase);
        var canEdit = isAdmin || isOwner;
        // 历史来源白名单：仅报价员本人；管理员不参与业务
        var canManagePriceSource = isQuoter && isOwner && !isAdmin;

        var membership = await _priceHistoryService.GetSourceMembershipAsync(quotationNo);

        var viewModel = new QuotationPriceViewModel
        {
            QuotationNo = quotationNo,
            QuotationName = (dto.QuotationName ?? string.Empty).Trim(),
            CurrentStatus = dto.CurrentStatus,
            ActiveSection = activeSection,
            TreeNodes = treeNodes,
            AttrNodes = attrNodes,
            CanEdit = canEdit,
            CanManagePriceSource = canManagePriceSource,
            IsInPriceSource = membership.IsIncluded,
            PriceSourceType = membership.SourceType,
            KtlxCabinetCount = ktlxCounts.GetValueOrDefault(BjbKtlxHelper.Cabinet),
            KtlxConsoleCount = ktlxCounts.GetValueOrDefault(BjbKtlxHelper.Console),
            KtlxBoxCount = ktlxCounts.GetValueOrDefault(BjbKtlxHelper.Box),
            KtlxCaseCount = ktlxCounts.GetValueOrDefault(BjbKtlxHelper.Case),
            KtlxOtherCount = ktlxCounts.GetValueOrDefault(BjbKtlxHelper.Other)
        };
        return viewModel;
    }

    // ──────────────────────────────────────────────────────────────────────
    // 一、二级叶节点填价：附加费用项 + 属性视图 + 保存
    // ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 获取指定控制柜（cabinet）的 Level 2 附加费用项，或 Level 1 叶节点（leaf）自身行。
    /// - cabinet：返回该柜下 x_bm.Length==8 且无12位子行的行（数据驱动，非硬编码）
    /// - leaf：返回 x_bm==unitCode 的 Level 1 行自身
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetCabinetAdditionalItems(string id, string unitCode)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        var code = (unitCode ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo) || string.IsNullOrWhiteSpace(code))
            return BadRequest(new { success = false, message = "报价单编号和节点编码不能为空" });

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Unit = (x.x_dw ?? string.Empty).Trim(),
                Price = x.x_bj_dj,
                Qty = x.x_sl,
                FloatRate = x.x_fdds,
                Vendor = (x.x_sccj ?? string.Empty).Trim()
            })
            .ToListAsync();

        // 构建 Level 3 → Level 2 前缀集合，用于判断 Level 2 节点是否有子行（数据驱动）
        var level3L2Prefixes = rows
            .Where(x => x.Code.Length == 12)
            .Select(x => x.Code[..8])
            .ToHashSet(StringComparer.Ordinal);

        var isLeaf = code.Length == 4
            && !rows.Any(x => x.Code.Length == 8 && x.Code.StartsWith(code, StringComparison.Ordinal));

        IEnumerable<object> items;
        if (isLeaf)
        {
            // Level 1 叶节点：返回自身行
            items = rows
                .Where(x => x.Code == code)
                .Select(x => (object)new
                {
                    x_bm = x.Code,
                    x_mc = x.Name,
                    x_ggxh = x.Spec,
                    x_dw = x.Unit,
                    x_bj_dj = x.Price ?? 0m,
                    x_sl = x.Qty ?? 0m,
                    x_fdds = x.FloatRate ?? 0m,
                    x_sccj = x.Vendor
                });
        }
        else
        {
            // cabinet：返回 Level 2 中无12位子行的附加费用项（数据驱动排除器件）
            items = rows
                .Where(x => x.Code.Length == 8
                    && x.Code.StartsWith(code, StringComparison.Ordinal)
                    && !level3L2Prefixes.Contains(x.Code))
                .OrderBy(x => x.Code)
                .Select(x => (object)new
                {
                    x_bm = x.Code,
                    x_mc = x.Name,
                    x_ggxh = x.Spec,
                    x_dw = x.Unit,
                    x_bj_dj = x.Price ?? 0m,
                    x_sl = x.Qty ?? 0m,
                    x_fdds = x.FloatRate ?? 0m,
                    x_sccj = x.Vendor
                });
        }

        return Ok(new { success = true, rows = items.ToList() });
    }

    /// <summary>
    /// 属性视图：按 x_lx 返回全项目所有控制柜该属性的行，每行含控制柜信息。
    /// xlx=0 时返回所有 Level 1 叶节点（无 Level 2 子行）。
    /// 对于缺少该属性行的控制柜，补充 isPlaceholder=true 的占位记录。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetAttributeItems(string id, int xlx)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Unit = (x.x_dw ?? string.Empty).Trim(),
                Price = x.x_bj_dj,
                Qty = x.x_sl,
                FloatRate = x.x_fdds,
                Vendor = (x.x_sccj ?? string.Empty).Trim(),
                Lx = x.x_lx,
                Ktlx = x.x_ktlx
            })
            .ToListAsync();

        if (xlx == 0)
        {
            // 特殊：Level 1 叶节点（无任何 8 位子行）
            var level1WithChildren = rows
                .Where(x => x.Code.Length == 8)
                .Select(x => x.Code[..4])
                .ToHashSet(StringComparer.Ordinal);

            var leafItems = rows
                .Where(x => x.Code.Length == 4 && x.Code != "0" && x.Code != "9999"
                    && !level1WithChildren.Contains(x.Code))
                .OrderBy(x => x.Code)
                .Select(x => (object)new
                {
                    cabinetCode = (string?)null,
                    cabinetName = (string?)null,
                    x_bm = x.Code,
                    x_mc = x.Name,
                    x_ggxh = x.Spec,
                    x_dw = x.Unit,
                    x_bj_dj = x.Price ?? 0m,
                    x_sl = x.Qty ?? 0m,
                    x_fdds = x.FloatRate ?? 0m,
                    x_sccj = x.Vendor,
                    x_ktlx = x.Ktlx,
                    ktlxLabel = BjbKtlxHelper.GetShortName(x.Ktlx),
                    isPlaceholder = false
                })
                .ToList();

            return Ok(new { success = true, rows = leafItems });
        }

        // 按 x_lx 查目标属性行，建立"控制柜编码 → 属性行"映射
        var attrByL1 = rows
            .Where(x => x.Code.Length == 8 && x.Lx == xlx)
            .ToDictionary(x => x.Code[..4], x => x, StringComparer.Ordinal);

        // 取全部 cabinet 控制柜（有 Level 2 子行的 Level 1 节点）
        var level2L1Prefixes = rows
            .Where(x => x.Code.Length == 8)
            .Select(x => x.Code[..4])
            .ToHashSet(StringComparer.Ordinal);

        // 控制柜名称 / 柜型 map（Level 1）
        var cabinetNameMap = rows
            .Where(x => x.Code.Length == 4 && level2L1Prefixes.Contains(x.Code))
            .ToDictionary(x => x.Code, x => string.IsNullOrWhiteSpace(x.Name) ? x.Code : x.Name,
                StringComparer.Ordinal);

        var cabinetKtlxMap = rows
            .Where(x => x.Code.Length == 4 && level2L1Prefixes.Contains(x.Code))
            .ToDictionary(x => x.Code, x => x.Ktlx, StringComparer.Ordinal);

        var result = level2L1Prefixes
            .OrderBy(c => c)
            .Select(cabCode =>
            {
                var cabName = cabinetNameMap.TryGetValue(cabCode, out var n) ? n : cabCode;
                var ktlx = cabinetKtlxMap.TryGetValue(cabCode, out var k) ? k : null;
                var ktlxLabel = BjbKtlxHelper.GetShortName(ktlx);
                if (attrByL1.TryGetValue(cabCode, out var attr))
                {
                    return (object)new
                    {
                        cabinetCode = cabCode,
                        cabinetName = cabName,
                        x_bm = attr.Code,
                        x_mc = attr.Name,
                        x_ggxh = attr.Spec,
                        x_dw = attr.Unit,
                        x_bj_dj = attr.Price ?? 0m,
                        x_sl = attr.Qty ?? 0m,
                        x_fdds = attr.FloatRate ?? 0m,
                        x_sccj = attr.Vendor,
                        x_ktlx = ktlx,
                        ktlxLabel,
                        isPlaceholder = false
                    };
                }
                // 该控制柜缺少此属性行，返回占位记录（仍带 Level1 柜型）
                return (object)new
                {
                    cabinetCode = cabCode,
                    cabinetName = cabName,
                    x_bm = (string?)null,
                    x_mc = (string?)null,
                    x_ggxh = (string?)null,
                    x_dw = (string?)null,
                    x_bj_dj = 0m,
                    x_sl = 0m,
                    x_fdds = 0m,
                    x_sccj = (string?)null,
                    x_ktlx = ktlx,
                    ktlxLabel,
                    isPlaceholder = true
                };
            })
            .ToList();

        return Ok(new { success = true, rows = result });
    }

    /// <summary>
    /// 按精确 x_bm 批量 UPDATE Level 1/2 叶节点行的多个字段（规格/单位/单价/数量/浮动/厂家）。
    /// 不触发 x_bm 重排序；仅允许报价人本人或管理员操作。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveLeafItemFields([FromBody] SaveLeafItemFieldsRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.QuotationNo))
            return BadRequest(new { success = false, message = "请求参数不完整" });
        if (request.Items == null || request.Items.Count == 0)
            return Ok(new { success = true, message = "无需更新" });

        var quotationNo = request.QuotationNo.Trim();

        // 权限校验
        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null)
            return Unauthorized(new { success = false, message = "请先登录" });

        var dto = await _quotationService.GetByQuotationNoAsync(quotationNo);
        if (dto == null)
            return BadRequest(new { success = false, message = "报价单不存在" });
        if (dto.CurrentStatus == 10)
            return BadRequest(new { success = false, message = "已成立的报价单不允许修改" });

        var loginUserName = (loginUser.UserName ?? string.Empty).Trim();
        var loginRole = (loginUser.RoleName ?? string.Empty).Trim();
        var isAdmin = string.Equals(loginRole, RoleNames.Admin, StringComparison.OrdinalIgnoreCase);
        var owner = (dto.Quoter ?? string.Empty).Trim();
        if (!isAdmin && !string.Equals(owner, loginUserName, StringComparison.OrdinalIgnoreCase))
            return StatusCode(403, new { success = false, message = "无权修改此报价单" });

        // 属性视图「辅料」(x_lx=12) 只读；柜体视图附加费用项不传 AttributeXlx，不受影响
        if (request.AttributeXlx == 12)
            return BadRequest(new { success = false, message = "辅料不允许在属性视图中修改" });

        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            var ktlxUpdated = false;
            var isHousingAttr = request.AttributeXlx == 13;
            foreach (var item in request.Items)
            {
                var code = (item.Code ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(code))
                {
                    // BJB 历史列多为 NOT NULL 的 char；未填时写空格，避免 UPDATE 写入 NULL 失败
                    var rawSpec = string.IsNullOrWhiteSpace(item.Spec) ? " " : item.Spec.Trim();
                    var unit = string.IsNullOrWhiteSpace(item.Unit) ? " " : item.Unit.Trim();
                    var vendor = string.IsNullOrWhiteSpace(item.Vendor) ? " " : item.Vendor.Trim();
                    var dj = item.Price * (1 + (item.FloatRate) / 100m);

                    // 壳体属性：可解析则写规范化尺寸到 x_ggxh / x_wzdh（尺寸指纹，非 SpecNormalizer）
                    string spec = rawSpec;
                    string? housingWzdh = null;
                    if (isHousingAttr && code.Length == 8)
                    {
                        var normalized = HousingDimensionHelper.TryNormalize(rawSpec);
                        if (normalized != null)
                        {
                            spec = normalized;
                            housingWzdh = normalized;
                        }
                    }

                    if (housingWzdh != null)
                    {
                        await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB SET
    x_ggxh      = {spec},
    x_wzdh      = {housingWzdh},
    x_dw        = {unit},
    x_bj_dj     = {item.Price},
    x_bjb_dj    = {item.Price},
    x_bjb_bj    = {item.Price},
    x_sl        = {item.Qty},
    x_fdds      = {item.FloatRate},
    x_sccj      = {vendor},
    x_dj        = {dj}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {code}");
                    }
                    else
                    {
                        await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB SET
    x_ggxh      = {spec},
    x_dw        = {unit},
    x_bj_dj     = {item.Price},
    x_bjb_dj    = {item.Price},
    x_bjb_bj    = {item.Price},
    x_sl        = {item.Qty},
    x_fdds      = {item.FloatRate},
    x_sccj      = {vendor},
    x_dj        = {dj}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {code}");
                    }
                }

                // Level1 柜体类型：有 4 位柜码且显式要求更新时写入 x_ktlx
                if (!item.UpdateKtlx)
                {
                    continue;
                }

                var cabCode = (item.CabinetCode ?? string.Empty).Trim();
                if (cabCode.Length != 4 || cabCode is "0" or "9999")
                {
                    continue;
                }

                if (!BjbKtlxHelper.IsValidHousingType(item.Ktlx))
                {
                    await tx.RollbackAsync();
                    return BadRequest(new { success = false, message = $"壳体类型无效（柜 {cabCode}，仅允许柜/台/箱/盒或空）" });
                }

                await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB SET x_ktlx = {item.Ktlx}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {cabCode}");
                ktlxUpdated = true;
            }

            await tx.CommitAsync();

            object? ktlxCounts = null;
            if (ktlxUpdated)
            {
                ktlxCounts = await BuildKtlxCountsAsync(quotationNo);
            }

            return Ok(new
            {
                success = true,
                message = $"已保存 {request.Items.Count} 行",
                ktlxCounts
            });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "SaveLeafItemFields 失败。quotationNo={QuotationNo}", quotationNo);
            return StatusCode(500, new { success = false, message = $"保存失败：{ex.Message}" });
        }
    }

    private async Task<object> BuildKtlxCountsAsync(string quotationNo)
    {
        var level1 = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new { Code = (x.x_bm ?? string.Empty).Trim(), x.x_ktlx })
            .ToListAsync();

        var counts = level1
            .Where(x => x.Code.Length == 4 && x.Code is not ("0" or "9999") && x.x_ktlx.HasValue)
            .GroupBy(x => x.x_ktlx!.Value)
            .ToDictionary(g => g.Key, g => g.Count());

        return new
        {
            cabinet = counts.GetValueOrDefault(BjbKtlxHelper.Cabinet),
            console = counts.GetValueOrDefault(BjbKtlxHelper.Console),
            box = counts.GetValueOrDefault(BjbKtlxHelper.Box),
            @case = counts.GetValueOrDefault(BjbKtlxHelper.Case),
            other = counts.GetValueOrDefault(BjbKtlxHelper.Other)
        };
    }

    /// <summary>
    /// 将各控制柜「壳体」(Level2, x_lx=13) 的规格/单位/数量/厂家，按 Level1.x_ktlx
    /// upsert 到该柜「器件」下的 Level3 元件：名称形如「[柜]+P1控制柜」（单价相关字段置 0，避免重复计价）。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncHousingSpecToCabinetBody([FromBody] SyncHousingSpecRequest? request)
    {
        var quotationNo = (request?.QuotationNo ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null)
            return Unauthorized(new { success = false, message = "请先登录" });

        var dto = await _quotationService.GetByQuotationNoAsync(quotationNo);
        if (dto == null)
            return BadRequest(new { success = false, message = "报价单不存在" });
        if (dto.CurrentStatus == 10)
            return BadRequest(new { success = false, message = "已成立的报价单不允许修改" });

        var loginUserName = (loginUser.UserName ?? string.Empty).Trim();
        var loginRole = (loginUser.RoleName ?? string.Empty).Trim();
        var isAdmin = string.Equals(loginRole, RoleNames.Admin, StringComparison.OrdinalIgnoreCase);
        var owner = (dto.Quoter ?? string.Empty).Trim();
        if (!isAdmin && !string.Equals(owner, loginUserName, StringComparison.OrdinalIgnoreCase))
            return StatusCode(403, new { success = false, message = "无权修改此报价单" });

        const int housingXlx = 13;
        const int packagingXlx = 15;

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Unit = (x.x_dw ?? string.Empty).Trim(),
                Qty = x.x_sl,
                Vendor = (x.x_sccj ?? string.Empty).Trim(),
                Lx = x.x_lx,
                Ktlx = x.x_ktlx
            })
            .ToListAsync();

        var level1ByCab = rows
            .Where(x => x.Code.Length == 4 && x.Code is not ("0" or "9999"))
            .GroupBy(x => x.Code, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.First(),
                StringComparer.Ordinal);

        var housings = rows
            .Where(x => x.Code.Length == 8 && x.Lx == housingXlx)
            .ToList();

        var packagingByCab = rows
            .Where(x => x.Code.Length == 8 && x.Lx == packagingXlx)
            .GroupBy(x => x.Code[..4], StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => x.Code, StringComparer.Ordinal).Last(),
                StringComparer.Ordinal);

        if (housings.Count == 0)
            return Ok(new { success = true, updated = 0, inserted = 0, skippedNoSpec = 0, skippedNoType = 0, packagingSynced = 0, message = "没有壳体行" });

        // 有规格的行必须可解析为高*宽*深，否则整单拒绝（禁止带病运行）
        var formatErrors = new List<string>();
        foreach (var housing in housings)
        {
            if (string.IsNullOrWhiteSpace(housing.Spec))
                continue;
            if (!HousingDimensionHelper.TryParse(housing.Spec, out _, out var parseErr))
            {
                var cabName = rows.FirstOrDefault(r => r.Code == housing.Code[..4])?.Name ?? housing.Code[..4];
                formatErrors.Add($"{cabName}：{housing.Spec}（{parseErr}）");
            }
        }

        if (formatErrors.Count > 0)
        {
            return BadRequest(new
            {
                success = false,
                message = "壳体规格无法抽出高*宽*深（示例："
                          + HousingDimensionHelper.ExampleSpec
                          + "；允许夹杂说明如「不锈钢2200*1000*800」）。请修正后再同步：\n"
                          + string.Join("\n", formatErrors.Take(30))
                          + (formatErrors.Count > 30 ? $"\n…共 {formatErrors.Count} 处" : "")
            });
        }

        var skippedNoSpec = 0;
        var skippedNoType = 0;
        var skippedNoPackaging = 0;
        var packagingSynced = 0;
        var updated = 0;
        var inserted = 0;
        var normalizedHousing = 0;

        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            foreach (var housing in housings)
            {
                var cabinetCode = housing.Code[..4];
                if (string.IsNullOrWhiteSpace(housing.Spec))
                {
                    skippedNoSpec++;
                    continue;
                }

                if (!level1ByCab.TryGetValue(cabinetCode, out var level1)
                    || !level1.Ktlx.HasValue
                    || level1.Ktlx.Value < BjbKtlxHelper.Cabinet
                    || level1.Ktlx.Value > BjbKtlxHelper.Case)
                {
                    skippedNoType++;
                    continue;
                }

                var ktlx = level1.Ktlx.Value;
                // Level1.x_mc 原文不裁剪；例：[柜]+P1控制柜
                var bodyName = BjbKtlxHelper.FormatSyncedHousingBodyName(ktlx, level1.Name);
                if (string.IsNullOrEmpty(bodyName))
                {
                    skippedNoType++;
                    continue;
                }

                var normalized = HousingDimensionHelper.TryNormalize(housing.Spec);
                if (normalized == null)
                {
                    await tx.RollbackAsync();
                    return BadRequest(new { success = false, message = $"柜 {cabinetCode} 规格无法规范化" });
                }

                var spec = normalized;
                var unit = string.IsNullOrWhiteSpace(housing.Unit) ? " " : housing.Unit.Trim();
                var vendor = string.IsNullOrWhiteSpace(housing.Vendor) ? " " : housing.Vendor.Trim();
                var qty = housing.Qty ?? 0m;
                // 壳体 L2 指纹 = 规范化尺寸（含 *），勿用 SpecNormalizer（会去掉 *）
                var housingWzdh = spec;
                // L3 同步壳体元件仍走元件指纹口径
                var elementWzdh = SpecNormalizer.Normalize(spec);

                // 写回 L2 壳体规格与尺寸指纹（即使规格已规范，也补齐 x_wzdh）
                var housingSpecChanged = !string.Equals(housing.Spec.Trim(), spec, StringComparison.Ordinal);
                await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB SET x_ggxh = {spec}, x_wzdh = {housingWzdh}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {housing.Code}");
                if (housingSpecChanged)
                    normalizedHousing++;

                // 同步规格到同柜包装属性（x_lx=15）
                if (packagingByCab.TryGetValue(cabinetCode, out var packaging))
                {
                    await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB SET x_ggxh = {spec}, x_wzdh = {housingWzdh}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {packaging.Code}");
                    packagingSynced++;
                }
                else
                {
                    skippedNoPackaging++;
                }

                var devicePrefix = cabinetCode + "0001";
                var deviceComponents = rows
                    .Where(x => x.Code.Length == 12
                                && x.Code.StartsWith(devicePrefix, StringComparison.Ordinal))
                    .OrderBy(x => x.Code, StringComparer.Ordinal)
                    .ToList();

                var syncedBodyRows = deviceComponents
                    .Where(x => BjbKtlxHelper.IsSyncedHousingBodyName(x.Name))
                    .OrderBy(x => x.Code, StringComparer.Ordinal)
                    .ToList();

                if (syncedBodyRows.Count > 0)
                {
                    var keep = syncedBodyRows[^1];
                    foreach (var dup in syncedBodyRows.Take(syncedBodyRows.Count - 1))
                    {
                        await _db.Database.ExecuteSqlInterpolatedAsync($@"
DELETE FROM BJB
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {dup.Code}");
                    }

                    var affected = await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB SET
    x_mc     = {bodyName},
    x_ggxh   = {spec},
    x_dw     = {unit},
    x_sl     = {qty},
    x_sccj   = {vendor},
    x_wzdh   = {elementWzdh},
    x_bj_dj  = 0,
    x_bjb_dj = 0,
    x_bjb_bj = 0,
    x_dj     = 0,
    x_lx     = 11
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {keep.Code}");
                    if (affected > 0)
                        updated++;
                }
                else
                {
                    var maxSeq = 0;
                    foreach (var c in deviceComponents)
                    {
                        if (c.Code.Length == 12
                            && int.TryParse(c.Code.AsSpan(8, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var seq)
                            && seq > maxSeq)
                        {
                            maxSeq = seq;
                        }
                    }

                    var newCode = $"{devicePrefix}{(maxSeq + 1).ToString("D4", CultureInfo.InvariantCulture)}";
                    await _db.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO BJB
(fabh, x_bm, x_mc, x_dw, x_dj, x_fdds, x_sl, x_bj_fdds, x_bj_dj, x_bjb_bj, x_bjb_dj,
 x_bjb_datetime, x_bjb_fdds, x_wzfy, x_flbh, x_ggxh, x_sccj, x_key_ry, x_jsgsbh, x_bz, x_wzdh, x_lx, x_cgf, x_ktlx)
VALUES
({quotationNo}, {newCode}, {bodyName}, {unit}, {0m}, {0m}, {qty}, {0m}, {0m}, {0m}, {0m},
 NULL, {0m}, {0m}, {string.Empty}, {spec}, {vendor}, {string.Empty}, {0m}, {string.Empty}, {elementWzdh}, {11}, {1}, {null})");
                    inserted++;
                }
            }

            await tx.CommitAsync();
            var total = updated + inserted;
            var skipParts = new List<string>();
            if (skippedNoSpec > 0) skipParts.Add($"{skippedNoSpec} 个无规格");
            if (skippedNoType > 0) skipParts.Add($"{skippedNoType} 个未选柜/台/箱/盒");
            if (skippedNoPackaging > 0) skipParts.Add($"{skippedNoPackaging} 个无包装行");
            var skipMsg = skipParts.Count > 0 ? "；跳过：" + string.Join("，", skipParts) : "";
            var normMsg = normalizedHousing > 0 ? $"；已规范化 {normalizedHousing} 条壳体规格" : "";
            var pkgMsg = packagingSynced > 0 ? $"；包装规格已同步 {packagingSynced} 条" : "";

            return Ok(new
            {
                success = true,
                updated,
                inserted,
                skippedNoSpec,
                skippedNoType,
                skippedNoPackaging,
                packagingSynced,
                normalizedHousing,
                message = total > 0
                    ? $"已同步 {total} 条壳体尺寸元件（更新 {updated}，新增 {inserted}，名称如 [柜]+单元名，单价为 0）{pkgMsg}{normMsg}{skipMsg}"
                    : packagingSynced > 0
                        ? $"包装规格已同步 {packagingSynced} 条{normMsg}{skipMsg}"
                        : skipParts.Count > 0
                            ? $"未同步：{string.Join("，", skipParts)}"
                            : "无需更新"
            });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "SyncHousingSpecToCabinetBody 失败。quotationNo={QuotationNo}", quotationNo);
            return StatusCode(500, new { success = false, message = $"同步失败：{ex.Message}" });
        }
    }

    /// <summary>
    /// 按包装行规格计算包装费：标准尺寸固定总价优先，否则公式×系数后抹个位；仅填充单价为 0 的行。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CalculatePackagingFee([FromBody] CalculatePackagingFeeRequest? request)
    {
        var quotationNo = (request?.QuotationNo ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var housingType = string.IsNullOrWhiteSpace(request?.HousingType)
            ? PackagingFeeHelper.HousingTypeFbt
            : request!.HousingType.Trim();
        var packMode = string.Equals(request?.PackMode, PackagingFeeHelper.PackModeExport, StringComparison.OrdinalIgnoreCase)
            ? PackagingFeeHelper.PackModeExport
            : PackagingFeeHelper.PackModeDomestic;

        if (!string.Equals(housingType, PackagingFeeHelper.HousingTypeFbt, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(housingType, PackagingFeeHelper.HousingTypeRittalLike, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { success = false, message = "壳体类型须为 FBT柜 或 仿威图柜" });
        }

        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null)
            return Unauthorized(new { success = false, message = "请先登录" });

        var dto = await _quotationService.GetByQuotationNoAsync(quotationNo);
        if (dto == null)
            return BadRequest(new { success = false, message = "报价单不存在" });
        if (dto.CurrentStatus == 10)
            return BadRequest(new { success = false, message = "已成立的报价单不允许修改" });

        var loginUserName = (loginUser.UserName ?? string.Empty).Trim();
        var loginRole = (loginUser.RoleName ?? string.Empty).Trim();
        var isAdmin = string.Equals(loginRole, RoleNames.Admin, StringComparison.OrdinalIgnoreCase);
        var owner = (dto.Quoter ?? string.Empty).Trim();
        if (!isAdmin && !string.Equals(owner, loginUserName, StringComparison.OrdinalIgnoreCase))
            return StatusCode(403, new { success = false, message = "无权修改此报价单" });

        const int packagingXlx = 15;

        List<PackagingFeeHelper.RateBand> rates;
        decimal? exportFixedJg = null;
        List<PackagingFeeHelper.StdPackRow> stdRows;
        try
        {
            var rateRows = await _db.BjdBzbNewItems.AsNoTracking()
                .OrderBy(x => x.XH)
                .ToListAsync();
            rates = rateRows
                .Where(x => x.ZD.HasValue && x.ZG.HasValue && x.JG.HasValue)
                .Select(x => new PackagingFeeHelper.RateBand(x.ZD!.Value, x.ZG!.Value, x.JG!.Value))
                .ToList();
            exportFixedJg = rateRows.FirstOrDefault(x => x.XH == 15 && x.JG.HasValue)?.JG;

            var stdDb = await _db.BjdStdCabinetPriceItems.AsNoTracking().ToListAsync();
            stdRows = stdDb
                .Select(x => new PackagingFeeHelper.StdPackRow(
                    (x.HousingType ?? string.Empty).Trim(),
                    (x.Spec ?? string.Empty).Trim(),
                    x.PackDomestic,
                    x.PackExport))
                .ToList();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "读取包装费率/标准尺寸表失败");
            return BadRequest(new
            {
                success = false,
                message = "无法读取包装费率表，请先执行 Docs/create-bjd-bzb-new.sql 与 Docs/create-bjd-std-cabinet-price.sql"
            });
        }

        if (rates.Count == 0 && packMode == PackagingFeeHelper.PackModeDomestic)
            return BadRequest(new { success = false, message = "包装费率表为空，请先维护基础数据「包装费」" });
        if (packMode == PackagingFeeHelper.PackModeExport && exportFixedJg is null)
            return BadRequest(new { success = false, message = "出口包装费率（BJD_BZB_NEW XH=15）未配置" });

        var packagingRows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo && x.x_lx == packagingXlx)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                BjDj = x.x_bj_dj ?? 0m,
                FloatRate = x.x_fdds ?? 0m
            })
            .ToListAsync();

        var leafRows = packagingRows.Where(x => x.Code.Length == 8).ToList();
        var total = leafRows.Count;
        var zeroRows = leafRows.Where(x => x.BjDj == 0m).ToList();
        var updated = 0;
        var stdHit = 0;
        var skippedAlreadyPriced = leafRows.Count - zeroRows.Count;
        var skippedErrors = new List<string>();

        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            foreach (var row in zeroRows)
            {
                if (!PackagingFeeHelper.TryComputeFee(
                        row.Spec, housingType, packMode, stdRows, rates, exportFixedJg,
                        out var fee, out var usedStd, out var err))
                {
                    var cab = row.Code.Length >= 4 ? row.Code[..4] : row.Code;
                    skippedErrors.Add($"{cab}：{err}");
                    continue;
                }

                if (usedStd) stdHit++;

                var dj = fee * (1 + row.FloatRate / 100m);
                var affected = await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB SET
    x_bj_dj  = {fee},
    x_bjb_dj = {fee},
    x_bjb_bj = {fee},
    x_dj     = {dj}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {row.Code}
  AND x_lx = {packagingXlx}
  AND ISNULL(x_bj_dj, 0) = 0");
                if (affected > 0)
                    updated++;
            }

            await tx.CommitAsync();
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "CalculatePackagingFee 失败。quotationNo={QuotationNo}", quotationNo);
            return StatusCode(500, new { success = false, message = $"计算失败：{ex.Message}" });
        }

        var skipCalc = skippedErrors.Count;
        var modeLabel = packMode == PackagingFeeHelper.PackModeExport ? "出口包装" : "国内包装";
        var parts = new List<string>
        {
            $"{housingType}/{modeLabel}",
            $"已填充 {updated} 条（其中标准尺寸 {stdHit} 条）"
        };
        if (skippedAlreadyPriced > 0) parts.Add($"跳过已有单价 {skippedAlreadyPriced} 条");
        if (skipCalc > 0) parts.Add($"无法计算 {skipCalc} 条");
        if (total == 0) parts = ["当前报价单无包装行"];

        var detail = skippedErrors.Count > 0
            ? "\n" + string.Join("\n", skippedErrors.Take(20))
              + (skippedErrors.Count > 20 ? $"\n…共 {skippedErrors.Count} 处" : "")
            : "";

        return Ok(new
        {
            success = true,
            updated,
            stdHit,
            skippedAlreadyPriced,
            skippedErrors = skipCalc,
            total,
            housingType,
            packMode,
            message = string.Join("；", parts) + detail
        });
    }

    [HttpGet]
    public async Task<IActionResult> GetCabinetComponents(string id, string unitCode)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        var cabinetCode = (unitCode ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo) || string.IsNullOrWhiteSpace(cabinetCode))
            return BadRequest(new { success = false, message = "报价单编号和节点编码不能为空" });

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Unit = (x.x_dw ?? string.Empty).Trim(),
                Price = x.x_bj_dj,
                Qty = x.x_sl,
                FloatRate = x.x_fdds,
                Vendor = (x.x_sccj ?? string.Empty).Trim(),
                Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                Cgf = x.x_cgf,
                Remark = (x.x_bz ?? string.Empty).Trim()
            })
            .ToListAsync();

        var components = OrderCabinetDeviceComponents(
                rows.Where(x => IsCabinetDeviceComponent(x.Code, cabinetCode)),
                x => x.Name,
                x => x.Spec,
                x => x.Code)
            .Select((x, index) => new
            {
                seq = index + 1,
                x_bm = x.Code,
                x_mc = x.Name,
                x_ggxh = x.Spec,
                x_dw = x.Unit,
                x_dj = x.Price ?? 0m,
                x_sl = x.Qty ?? 0m,
                x_fdds = x.FloatRate ?? 0m,
                x_sccj = x.Vendor,
                // 如果 DB 中 x_wzdh 为空，实时计算
                x_wzdh = string.IsNullOrWhiteSpace(x.Wzdh) ? SpecNormalizer.Normalize(x.Spec) : x.Wzdh,
                x_cgf = NormalizeCgf(x.Cgf),
                x_bz = x.Remark
            })
            .ToList();

        return Ok(new { success = true, rows = components });
    }

    /// <summary>
    /// 柜体视图查找：从 startUnitCode 起向后遍历各控制柜器件行，
    /// 在名称/规格/厂家/备注/单价中做包含匹配（不区分大小写）。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> SearchCabinetDeviceComponents(
        string id,
        string? keyword,
        string? startUnitCode)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        var kw = (keyword ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });
        if (string.IsNullOrWhiteSpace(kw))
            return Ok(new { success = true, hits = Array.Empty<object>() });

        var kwLower = kw.ToLowerInvariant();

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Vendor = (x.x_sccj ?? string.Empty).Trim(),
                Remark = (x.x_bz ?? string.Empty).Trim(),
                Price = x.x_bj_dj ?? 0m
            })
            .ToListAsync();

        var cabinets = rows
            .Where(x => x.Code.Length == 4 && x.Code is not ("0" or "9999"))
            .GroupBy(x => x.Code, StringComparer.Ordinal)
            .Select(g => new { Code = g.Key, Name = g.First().Name })
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();

        if (cabinets.Count == 0)
            return Ok(new { success = true, hits = Array.Empty<object>() });

        var startCode = (startUnitCode ?? string.Empty).Trim();
        var startIdx = 0;
        if (!string.IsNullOrEmpty(startCode))
        {
            var found = cabinets.FindIndex(c => string.Equals(c.Code, startCode, StringComparison.Ordinal));
            if (found >= 0)
                startIdx = found;
        }

        static bool ContainsIgnoreCase(string text, string needle) =>
            !string.IsNullOrEmpty(needle)
            && (text ?? string.Empty).Contains(needle, StringComparison.OrdinalIgnoreCase);

        static string ResolveMatchField(string name, string spec, string vendor, string remark, decimal price, string needle)
        {
            if (ContainsIgnoreCase(name, needle)) return "name";
            if (ContainsIgnoreCase(spec, needle)) return "spec";
            if (ContainsIgnoreCase(vendor, needle)) return "vendor";
            if (ContainsIgnoreCase(remark, needle)) return "remark";
            var priceText = price.ToString("0.##", CultureInfo.InvariantCulture);
            var priceFixed = price.ToString("0.00", CultureInfo.InvariantCulture);
            if (ContainsIgnoreCase(priceText, needle) || ContainsIgnoreCase(priceFixed, needle))
                return "price";
            return "name";
        }

        var hits = new List<object>();
        for (var i = startIdx; i < cabinets.Count; i++)
        {
            var cab = cabinets[i];
            var components = OrderCabinetDeviceComponents(
                rows.Where(x => IsCabinetDeviceComponent(x.Code, cab.Code)),
                x => x.Name,
                x => x.Spec,
                x => x.Code);

            for (var rowIndex = 0; rowIndex < components.Count; rowIndex++)
            {
                var c = components[rowIndex];
                var priceText = c.Price.ToString("0.##", CultureInfo.InvariantCulture);
                var priceFixed = c.Price.ToString("0.00", CultureInfo.InvariantCulture);
                var matched = ContainsIgnoreCase(c.Name, kwLower)
                              || ContainsIgnoreCase(c.Spec, kwLower)
                              || ContainsIgnoreCase(c.Vendor, kwLower)
                              || ContainsIgnoreCase(c.Remark, kwLower)
                              || ContainsIgnoreCase(priceText, kwLower)
                              || ContainsIgnoreCase(priceFixed, kwLower);
                if (!matched)
                    continue;

                hits.Add(new
                {
                    unitCode = cab.Code,
                    unitName = string.IsNullOrWhiteSpace(cab.Name) ? cab.Code : cab.Name,
                    code = c.Code,
                    rowIndex,
                    matchField = ResolveMatchField(c.Name, c.Spec, c.Vendor, c.Remark, c.Price, kwLower)
                });
            }
        }

        return Ok(new { success = true, hits, startUnitCode = cabinets[startIdx].Code });
    }

    /// <summary>
    /// 柜体视图：按 x_bm 自动保存 12 位元件行的名称/规格/单位/数量/浮动/厂家/备注（不含单价，单价走既有同步路径）。
    /// 规格变更时重算 x_wzdh；并按当前单价与浮动回写 x_dj。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCabinetComponentFields([FromBody] SaveCabinetComponentFieldsRequest? request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.QuotationNo))
            return BadRequest(new { success = false, message = "请求参数不完整" });
        if (request.Items == null || request.Items.Count == 0)
            return Ok(new { success = true, message = "无需更新", affected = 0 });

        var quotationNo = request.QuotationNo.Trim();

        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null)
            return Unauthorized(new { success = false, message = "请先登录" });

        var dto = await _quotationService.GetByQuotationNoAsync(quotationNo);
        if (dto == null)
            return BadRequest(new { success = false, message = "报价单不存在" });
        if (dto.CurrentStatus == 10)
            return BadRequest(new { success = false, message = "已成立的报价单不允许修改" });

        var loginUserName = (loginUser.UserName ?? string.Empty).Trim();
        var loginRole = (loginUser.RoleName ?? string.Empty).Trim();
        var isAdmin = string.Equals(loginRole, RoleNames.Admin, StringComparison.OrdinalIgnoreCase);
        var owner = (dto.Quoter ?? string.Empty).Trim();
        if (!isAdmin && !string.Equals(owner, loginUserName, StringComparison.OrdinalIgnoreCase))
            return StatusCode(403, new { success = false, message = "无权修改此报价单" });

        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            var affected = 0;
            foreach (var item in request.Items)
            {
                var code = (item.Code ?? string.Empty).Trim();
                if (code.Length != 12 || code.Substring(4, 4) != "0001")
                    continue;

                var name = string.IsNullOrWhiteSpace(item.Name) ? " " : item.Name.Trim();
                var spec = string.IsNullOrWhiteSpace(item.Spec) ? " " : item.Spec.Trim();
                var unit = string.IsNullOrWhiteSpace(item.Unit) ? " " : item.Unit.Trim();
                var vendor = string.IsNullOrWhiteSpace(item.Vendor) ? " " : item.Vendor.Trim();
                var remark = BjbImportFieldLimits.Limit(item.Remark, BjbImportFieldLimits.XBz);
                if (string.IsNullOrWhiteSpace(remark))
                    remark = " ";
                var wzdh = SpecNormalizer.Normalize(spec);
                if (string.IsNullOrWhiteSpace(wzdh))
                    wzdh = " ";
                var dj = item.Price * (1 + item.FloatRate / 100m);

                affected += await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB SET
    x_mc     = {name},
    x_ggxh   = {spec},
    x_dw     = {unit},
    x_sl     = {item.Qty},
    x_fdds   = {item.FloatRate},
    x_sccj   = {vendor},
    x_bz     = {remark},
    x_wzdh   = {wzdh},
    x_dj     = {dj}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {code}
  AND LEN(LTRIM(RTRIM(x_bm))) = 12
  AND SUBSTRING(LTRIM(RTRIM(x_bm)), 5, 4) = '0001'");
            }

            await tx.CommitAsync();
            return Ok(new { success = true, message = $"已保存 {affected} 条元件字段", affected });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "SaveCabinetComponentFields 失败。quotationNo={QuotationNo}", quotationNo);
            return StatusCode(500, new { success = false, message = $"保存失败：{ex.Message}" });
        }
    }

    /// <summary>
    /// 与 GetCabinetComponents 相同行序（名称 → 去掉「(客)」的型号 → x_bm）；LEFT JOIN STD_PRICE_BJ，关联 b.x_key_ry = s.ggxh。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetCabinetReferenceBj(string id, string unitCode)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        var cabinetCode = (unitCode ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo) || string.IsNullOrWhiteSpace(cabinetCode))
            return BadRequest(new { success = false, message = "报价单编号和节点编码不能为空" });

        var bjb = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim()
            })
            .ToListAsync();

        var ordered = OrderCabinetDeviceComponents(
            bjb.Where(x => IsCabinetDeviceComponent(x.Code, cabinetCode)),
            x => x.Name,
            x => x.Spec,
            x => x.Code);

        var sqlRows = await _db.Database.SqlQueryRaw<CabinetReferenceBjKeyedRow>($@"
SELECT LTRIM(RTRIM(b.x_bm)) AS Code, s.bj AS RefBj
FROM BJB AS b
LEFT JOIN STD_PRICE_BJ AS s
    ON b.x_key_ry = s.ggxh
WHERE b.fabh = {{0}}
  AND LEN(b.x_bm) = 12
  AND SUBSTRING(b.x_bm, 1, 4) = {{1}}
  AND SUBSTRING(b.x_bm, 5, 4) = '0001'",
            quotationNo, cabinetCode).ToListAsync();

        var bjByCode = sqlRows
            .GroupBy(x => (x.Code ?? string.Empty).Trim(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().RefBj, StringComparer.Ordinal);

        return Ok(new
        {
            success = true,
            rows = ordered
                .Select(x => new { refBj = bjByCode.TryGetValue(x.Code, out var bj) ? bj : null })
                .ToList()
        });
    }

    /// <summary>
    /// 获取指定控制柜下元件的参考价格（来自 STD_PRICE_HISTORY）。
    /// 返回数组与 GetCabinetComponents 行序一一对应，无匹配记录的位置返回 null。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetReferencePrice(string id, string unitCode)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        var cabinetCode = (unitCode ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo) || string.IsNullOrWhiteSpace(cabinetCode))
            return BadRequest(new { success = false, message = "报价单编号和节点编码不能为空" });

        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null)
            return Unauthorized(new { success = false, message = "登录已失效，请重新登录" });

        _logger.LogInformation("[GetReferencePrice] 开始查询参考价格。fabh={Fabh}, unitCode={UnitCode}", quotationNo, cabinetCode);

        // 查询当前控制柜下的元件行，与 GetCabinetComponents 使用相同筛选和排序
        var bjbRows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                Lx = x.x_lx
            })
            .ToListAsync();

        _logger.LogInformation("[GetReferencePrice] 查询到 BJB 行数={Total}, fabh={Fabh}", bjbRows.Count, quotationNo);

        var components = OrderCabinetDeviceComponents(
            bjbRows.Where(x => IsCabinetDeviceComponent(x.Code, cabinetCode)),
            x => x.Name,
            x => x.Spec,
            x => x.Code);

        _logger.LogInformation("[GetReferencePrice] 过滤后元件行数={Count} (Length==12 && StartsWith({CabinetCode}) && Substring(4,4)==\"0001\")", components.Count, cabinetCode);

        // 如果过滤条件 Substring(4,4)=="0001" 导致为空，打印前几行的实际 Substring 值
        if (components.Count == 0 && bjbRows.Count > 0)
        {
            var sampleRows = bjbRows
                .Where(x => x.Code.Length == 12 && x.Code.StartsWith(cabinetCode, StringComparison.Ordinal))
                .Take(5)
                .Select(x => new { x.Code, Sub4_4 = x.Code.Length >= 8 ? x.Code.Substring(4, 4) : "N/A" })
                .ToList();
            _logger.LogWarning("[GetReferencePrice] Substring(4,4) 过滤导致结果为空！前5行样本: {@Samples}", sampleRows);
        }

        if (components.Count == 0)
            return Ok(new { success = true, rows = Array.Empty<ReferencePriceRow?>() });

        // 计算每行的 x_wzdh（DB 为空时实时计算）
        var wzdhList = components
            .Select(x => string.IsNullOrWhiteSpace(x.Wzdh) ? SpecNormalizer.Normalize(x.Spec) : x.Wzdh)
            .ToList();

        // 收集非空的 x_wzdh 用于批量查询
        var distinctWzdh = wzdhList
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Distinct()
            .ToList();

        _logger.LogInformation("[GetReferencePrice] 去重后 x_wzdh 数量={DistinctCount}, 空 wzdh 行数={EmptyCount}",
            distinctWzdh.Count, wzdhList.Count(w => string.IsNullOrWhiteSpace(w)));

        // 打印前5个 wzdh 样本
        if (distinctWzdh.Count > 0)
        {
            var sample = distinctWzdh.Take(5).ToList();
            _logger.LogInformation("[GetReferencePrice] wzdh 样本（前5）: {Samples}", string.Join(" | ", sample));
        }

        // 批量查询 STD_PRICE_HISTORY
        var priceMap = new Dictionary<string, StdPriceHistoryDto>(StringComparer.OrdinalIgnoreCase);
        if (distinctWzdh.Count > 0)
        {
            var priceRecords = await _db.StdPriceHistories
                .AsNoTracking()
                .Where(p => distinctWzdh.Contains(p.x_wzdh))
                .Select(p => new StdPriceHistoryDto
                {
                    Wzdh = p.x_wzdh,
                    LastPrice = p.last_price,
                    AvgPrice = p.avg_price,
                    MinPrice = p.min_price,
                    MaxPrice = p.max_price,
                    AvgCount = p.avg_count
                })
                .ToListAsync();

            _logger.LogInformation("[GetReferencePrice] STD_PRICE_HISTORY 匹配到 {MatchCount}/{DistinctCount} 条记录",
                priceRecords.Count, distinctWzdh.Count);

            // 如果匹配为0但有 wzdh，打印样本帮助排查
            if (priceRecords.Count == 0 && distinctWzdh.Count > 0)
            {
                _logger.LogWarning("[GetReferencePrice] STD_PRICE_HISTORY 匹配为0！检查 wzdh 是否存在于表中。样本 wzdh: {Samples}",
                    string.Join(" | ", distinctWzdh.Take(3)));
            }

            foreach (var rec in priceRecords)
            {
                var key = (rec.Wzdh ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(key))
                {
                    priceMap[key] = rec;
                }
            }

            // DEBUG: 打印 priceMap 的 key 和 wzdhList 的值，确认是否匹配
            if (priceRecords.Count > 0)
            {
                var mapKeys = priceMap.Keys.Take(3).ToList();
                var listKeys = wzdhList.Where(w => !string.IsNullOrWhiteSpace(w)).Take(3).ToList();
                _logger.LogInformation("[GetReferencePrice] priceMap keys 样本: [{MapKeys}], wzdhList 样本: [{ListKeys}]",
                    string.Join(", ", mapKeys.Select(k => $"'{k}' (len={k.Length})")),
                    string.Join(", ", listKeys.Select(k => $"'{k}' (len={k.Length})")));
            }
        }

        // 按行序构建结果数组，无匹配返回 null
        var matchCount = 0;
        var missCount = 0;
        var rows = wzdhList
            .Select((wzdh, idx) =>
            {
                if (string.IsNullOrWhiteSpace(wzdh))
                    return null;

                if (!priceMap.TryGetValue(wzdh, out var price))
                {
                    missCount++;
                    if (missCount <= 3)
                        _logger.LogWarning("[GetReferencePrice] TryGetValue 未命中: wzdh='{Wzdh}' (len={Len}), priceMap.Count={MapCount}",
                            wzdh, wzdh.Length, priceMap.Count);
                    return null;
                }

                matchCount++;
                return new ReferencePriceRow
                {
                    LastPrice = price.LastPrice,
                    AvgPrice = price.AvgPrice,
                    MinPrice = price.MinPrice,
                    MaxPrice = price.MaxPrice,
                    AvgCount = price.AvgCount
                };
            })
            .ToList();

        _logger.LogInformation("[GetReferencePrice] 最终结果: 总行数={Total}, 匹配={Match}, 未命中={Miss}, null(空wzdh)={Null}",
            rows.Count, matchCount, missCount, rows.Count - matchCount - missCount);

        return Ok(new { success = true, rows });
    }

    [HttpGet]
    public async Task<IActionResult> GetProjectComponentSummary(string id)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Unit = (x.x_dw ?? string.Empty).Trim(),
                // 与柜体视图 GetCabinetComponents 一致：汇总「单价」列取 x_bj_dj（报价单价），
                // 勿用 x_dj——历史数据常只维护了 x_bj_dj，x_dj 要等 SavePlan 才按浮动率回写。
                Price = x.x_bj_dj ?? 0m,
                Qty = x.x_sl ?? 0m,
                FloatRate = x.x_fdds ?? 0m,
                Vendor = (x.x_sccj ?? string.Empty).Trim()
            })
            .ToListAsync();

        // 排除同步壳体尺寸写入的 L3（[柜]+单元名 或历史纯简称），此类行单价恒 0、不参与填价总览
        var summary = rows
            .Where(x => x.Code.Length == 12
                        && x.Code.Substring(4, 4) == "0001"
                        && !BjbKtlxHelper.IsSyncedHousingBodyName(x.Name))
            .GroupBy(x => new
            {
                x.Name,
                x.Spec,
                x.Unit,
                x.Price,
                x.FloatRate,
                x.Vendor
            })
            .Select((g, index) => new
            {
                seq = index + 1,
                x_mc = g.Key.Name,
                x_ggxh = g.Key.Spec,
                x_dw = g.Key.Unit,
                x_dj = g.Key.Price,
                x_sl = g.Sum(x => x.Qty),
                x_fdds = g.Key.FloatRate,
                x_sccj = g.Key.Vendor,
                // 金额小计 = Σ(x_bj_dj * (1 + x_fdds/100) * x_sl)，与柜体金额列公式一致
                amount = g.Sum(x => x.Price * (1 + x.FloatRate / 100m) * x.Qty),
                matchKey = BuildSummaryMatchKey(g.Select(x => x.Code))
            })
            .OrderBy(x => x.x_mc)
            .ThenBy(x => x.x_ggxh)
            .ThenBy(x => x.x_dw)
            .ThenBy(x => x.x_dj)
            .ThenBy(x => x.x_fdds)
            .ThenBy(x => x.x_sccj)
            .ToList();

        return Ok(new { success = true, rows = summary });
    }

    /// <summary>
    /// 汇总视图：本单 L3 元件按 (x_mc, x_ggxh, x_fdds, x_bj_dj, x_cgf) 分组；可选按名称筛选。
    /// 同时返回名称树节点列表，供左侧目录刷新。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetFillSummaryGroups(string id, string? name = null, bool emptyName = false)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var nameFilter = (name ?? string.Empty).Trim();

        var quotation = await _db.BjfatQuotations
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new { x.fabh, x.famc })
            .FirstOrDefaultAsync();
        if (quotation == null)
            return NotFound(new { success = false, message = "报价单不存在" });

        var allRows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                QuotePrice = x.x_bj_dj ?? 0m,
                Qty = x.x_sl ?? 0m,
                FloatRate = x.x_fdds ?? 0m,
                Cgf = x.x_cgf,
                Lx = x.x_lx
            })
            .ToListAsync();

        var cabinetNames = allRows
            .Where(x => x.Code.Length == 4 && x.Code != "0" && x.Code != "9999")
            .GroupBy(x => x.Code)
            .ToDictionary(
                g => g.Key,
                g => string.IsNullOrWhiteSpace(g.First().Name) ? g.Key : g.First().Name,
                StringComparer.Ordinal);

        var components = allRows
            .Where(x => IsFillSummaryComponent(x.Code, x.Name, x.Lx))
            .Select(x => new
            {
                x.Code,
                x.Name,
                x.Spec,
                QuotePrice = NormalizeCgf(x.Cgf) == 0 ? 0m : x.QuotePrice,
                x.Qty,
                x.FloatRate,
                Cgf = NormalizeCgf(x.Cgf),
                EffectiveWzdh = string.IsNullOrWhiteSpace(x.Wzdh)
                    ? SpecNormalizer.Normalize(x.Spec)
                    : x.Wzdh
            })
            .ToList();

        var nameNodes = components
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .Select(g => new
            {
                name = g.Key,
                rowCount = g.Count(),
                groupCount = g.Select(x => (x.Spec, x.FloatRate, x.QuotePrice, x.Cgf)).Distinct().Count()
            })
            .OrderBy(x => string.IsNullOrEmpty(x.name) ? "\uFFFF" : x.name, StringComparer.Ordinal)
            .ToList();

        // emptyName=true：仅 x_mc 为空；有 name：按名称；否则全单
        var scoped = emptyName
            ? components.Where(x => string.IsNullOrEmpty(x.Name)).ToList()
            : !string.IsNullOrEmpty(nameFilter)
                ? components.Where(x => string.Equals(x.Name, nameFilter, StringComparison.Ordinal)).ToList()
                : components;

        var groupDrafts = scoped
            .GroupBy(x => new { x.Name, x.Spec, x.FloatRate, x.QuotePrice, x.Cgf })
            .Select(g =>
            {
                var qty = g.Sum(x => x.Qty);
                var unitPrice = g.Key.QuotePrice * (1 + g.Key.FloatRate / 100m);
                var amount = g.Sum(x => x.QuotePrice * (1 + x.FloatRate / 100m) * x.Qty);
                var codes = g.Select(x => x.Code).Distinct(StringComparer.Ordinal).OrderBy(c => c).ToList();
                var cabinets = g
                    .Select(x => x.Code.Length >= 4 ? x.Code[..4] : string.Empty)
                    .Where(c => !string.IsNullOrEmpty(c))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(c => c)
                    .Select(c => cabinetNames.TryGetValue(c, out var n) ? n : c)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                var wzdh = g
                    .Select(x => x.EffectiveWzdh)
                    .FirstOrDefault(w => !string.IsNullOrWhiteSpace(w))
                    ?? string.Empty;
                return new
                {
                    x_mc = g.Key.Name,
                    x_ggxh = g.Key.Spec,
                    x_wzdh = wzdh,
                    unitPrice,
                    x_sl = qty,
                    x_fdds = g.Key.FloatRate,
                    x_bj_dj = g.Key.QuotePrice,
                    x_cgf = g.Key.Cgf,
                    amount,
                    codes,
                    cabinets,
                    rowCount = g.Count()
                };
            })
            // 按去掉「(客)」后的型号排序，避免切换客户提供后该行跳到别处
            .OrderBy(x => x.x_mc, StringComparer.Ordinal)
            .ThenBy(x => CustomerProvidedSpecMarker.RemovePrefix(x.x_ggxh), StringComparer.Ordinal)
            .ThenBy(x => x.x_fdds)
            .ThenBy(x => x.codes.Count > 0 ? x.codes[0] : string.Empty, StringComparer.Ordinal)
            .ToList();

        var distinctWzdh = groupDrafts
            .Select(g => g.x_wzdh)
            .Where(w => !string.IsNullOrWhiteSpace(w))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var priceMap = new Dictionary<string, StdPriceHistoryDto>(StringComparer.OrdinalIgnoreCase);
        if (distinctWzdh.Count > 0)
        {
            var priceRecords = await _db.StdPriceHistories
                .AsNoTracking()
                .Where(p => distinctWzdh.Contains(p.x_wzdh))
                .Select(p => new StdPriceHistoryDto
                {
                    Wzdh = p.x_wzdh,
                    LastPrice = p.last_price,
                    AvgPrice = p.avg_price,
                    MinPrice = p.min_price,
                    MaxPrice = p.max_price,
                    AvgCount = p.avg_count
                })
                .ToListAsync();

            foreach (var rec in priceRecords)
            {
                var key = (rec.Wzdh ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(key))
                    priceMap[key] = rec;
            }
        }

        var groups = groupDrafts
            .Select((g, index) =>
            {
                ReferencePriceRow? refPrice = null;
                if (!string.IsNullOrWhiteSpace(g.x_wzdh)
                    && priceMap.TryGetValue(g.x_wzdh, out var hist))
                {
                    refPrice = new ReferencePriceRow
                    {
                        LastPrice = hist.LastPrice,
                        AvgPrice = hist.AvgPrice,
                        MinPrice = hist.MinPrice,
                        MaxPrice = hist.MaxPrice,
                        AvgCount = hist.AvgCount
                    };
                }

                return new
                {
                    seq = index + 1,
                    g.x_mc,
                    g.x_ggxh,
                    g.x_wzdh,
                    g.unitPrice,
                    g.x_sl,
                    g.x_fdds,
                    g.x_bj_dj,
                    g.x_cgf,
                    g.amount,
                    g.codes,
                    g.cabinets,
                    g.rowCount,
                    lastPrice = refPrice?.LastPrice,
                    avgPrice = refPrice?.AvgPrice,
                    minPrice = refPrice?.MinPrice,
                    maxPrice = refPrice?.MaxPrice,
                    avgCount = refPrice?.AvgCount
                };
            })
            .ToList();

        var quotationName = string.IsNullOrWhiteSpace(quotation.famc) ? quotation.fabh : quotation.famc!.Trim();
        return Ok(new
        {
            success = true,
            quotationName,
            nameFilter = nameFilter,
            emptyName,
            names = nameNodes,
            rows = groups
        });
    }

    /// <summary>
    /// 汇总视图：按型号指纹取最近 N 条历史价格来源（只读，默认 10）。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetRecentPriceSources(string xWzdh, int take = 10)
    {
        var wzdh = (xWzdh ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(wzdh))
            return BadRequest(new { success = false, message = "型号指纹不能为空" });

        take = Math.Clamp(take, 1, 50);
        var items = await _priceHistoryService.GetSourceRowsAsync(wzdh);
        var recent = items.Take(take).ToList();
        return Ok(new { success = true, x_wzdh = wzdh, items = recent });
    }

    /// <summary>
    /// 汇总视图：预览按分组键将受影响的本单 L3 行与柜列表（写回前确认用）。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> PreviewFillSummaryGroupPrice(
        string id,
        string? name = null,
        string? spec = null,
        decimal oldFloatRate = 0m,
        decimal oldQuotePrice = 0m)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var matches = await FindFillSummaryGroupRowsAsync(
            quotationNo,
            (name ?? string.Empty).Trim(),
            (spec ?? string.Empty).Trim(),
            oldFloatRate,
            oldQuotePrice);

        var cabinets = matches
            .Select(x => x.CabName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        return Ok(new
        {
            success = true,
            rowCount = matches.Count,
            cabinetCount = cabinets.Count,
            cabinets
        });
    }

    /// <summary>
    /// 汇总视图：将当前分组的点数/报价写回本单全部匹配 L3，并按公式写 x_dj。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyFillSummaryGroupPrice(string id, [FromBody] ApplyFillSummaryGroupPriceRequest? request)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        if (request == null)
            return BadRequest(new { success = false, message = "请求体不能为空" });

        if (request.NewQuotePrice < 0 || request.NewFloatRate < -100)
            return BadRequest(new { success = false, message = "报价不能为负，点数不能小于 -100" });

        var name = (request.Name ?? string.Empty).Trim();
        var spec = (request.Spec ?? string.Empty).Trim();
        // 允许 name 为空：对应树节点「(空名称)」分组

        var matches = await FindFillSummaryGroupRowsAsync(
            quotationNo, name, spec, request.OldFloatRate, request.OldQuotePrice);
        if (matches.Count == 0)
            return Ok(new { success = true, updatedRows = 0, cabinets = Array.Empty<string>(), message = "未找到匹配的元件行" });

        var unitPrice = request.NewQuotePrice * (1 + request.NewFloatRate / 100m);

        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            var affected = 0;
            foreach (var row in matches)
            {
                affected += await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB
SET x_bj_dj = {request.NewQuotePrice},
    x_bjb_bj = {request.NewQuotePrice},
    x_bjb_dj = {request.NewQuotePrice},
    x_fdds = {request.NewFloatRate},
    x_dj = {unitPrice}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {row.Code}");
            }

            await tx.CommitAsync();

            var cabinets = matches
                .Select(x => x.CabName)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();

            var label = $"{name} {spec}".Trim();
            return Ok(new
            {
                success = true,
                updatedRows = affected,
                cabinetCount = cabinets.Count,
                cabinets,
                message = $"已更新「{label}」共 {affected} 条（涉及 {cabinets.Count} 个柜）：{string.Join("、", cabinets)}"
            });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "汇总视图改价失败。quotationNo={QuotationNo}", quotationNo);
            return StatusCode(500, new { success = false, message = $"写回失败：{ex.Message}" });
        }
    }

    /// <summary>
    /// 汇总视图：预览精确替换 x_ggxh 的影响范围。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> PreviewReplaceFillSummarySpec(
        string id,
        string? oldSpec = null,
        string? nameFilter = null,
        bool emptyName = false)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var old = (oldSpec ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(old))
            return BadRequest(new { success = false, message = "查找型号不能为空" });

        var matches = await FindFillSummarySpecRowsAsync(quotationNo, old, nameFilter, emptyName);
        var cabinets = matches
            .Select(x => x.CabName)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        string scopeLabel;
        if (emptyName)
            scopeLabel = "当前范围：名称「(空名称)」（仅该名称）";
        else if (string.IsNullOrWhiteSpace(nameFilter))
            scopeLabel = "当前范围：当前报价单";
        else
            scopeLabel = $"当前范围：名称「{nameFilter.Trim()}」（仅该名称）";

        return Ok(new
        {
            success = true,
            scopeLabel,
            rowCount = matches.Count,
            cabinetCount = cabinets.Count,
            cabinets
        });
    }

    /// <summary>
    /// 汇总视图：精确替换 x_ggxh，并重算 x_wzdh；范围随名称筛选（空=全单）。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReplaceFillSummarySpec(string id, [FromBody] ReplaceFillSummarySpecRequest? request)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        if (request == null)
            return BadRequest(new { success = false, message = "请求体不能为空" });

        var oldSpec = (request.OldSpec ?? string.Empty).Trim();
        var newSpec = (request.NewSpec ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(oldSpec))
            return BadRequest(new { success = false, message = "查找型号不能为空" });
        if (string.IsNullOrEmpty(newSpec))
            return BadRequest(new { success = false, message = "替换型号不能为空" });
        if (string.Equals(oldSpec, newSpec, StringComparison.Ordinal))
            return BadRequest(new { success = false, message = "新旧型号相同，无需替换" });

        var matches = await FindFillSummarySpecRowsAsync(quotationNo, oldSpec, request.NameFilter, request.EmptyNameOnly);
        if (matches.Count == 0)
            return Ok(new { success = true, updatedRows = 0, cabinets = Array.Empty<string>(), message = "未找到精确匹配的型号行" });

        var newWzdh = SpecNormalizer.Normalize(newSpec);
        var limitedSpec = BjbImportFieldLimits.Limit(newSpec, BjbImportFieldLimits.XGgxh);
        var limitedWzdh = BjbImportFieldLimits.Limit(newWzdh, BjbImportFieldLimits.XWzdh);

        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            var affected = 0;
            foreach (var row in matches)
            {
                affected += await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB
SET x_ggxh = {limitedSpec},
    x_wzdh = {limitedWzdh}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {row.Code}");
            }

            await tx.CommitAsync();

            var cabinets = matches
                .Select(x => x.CabName)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();

            string scopeLabel;
            if (request.EmptyNameOnly)
                scopeLabel = "名称「(空名称)」";
            else if (string.IsNullOrWhiteSpace(request.NameFilter))
                scopeLabel = "当前报价单";
            else
                scopeLabel = $"名称「{request.NameFilter.Trim()}」";

            return Ok(new
            {
                success = true,
                updatedRows = affected,
                cabinetCount = cabinets.Count,
                cabinets,
                message = $"已在{scopeLabel}将型号「{oldSpec}」替换为「{limitedSpec}」，共 {affected} 条（{cabinets.Count} 个柜）：{string.Join("、", cabinets)}"
            });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "汇总视图替换型号失败。quotationNo={QuotationNo}", quotationNo);
            return StatusCode(500, new { success = false, message = $"替换失败：{ex.Message}" });
        }
    }

    /// <summary>
    /// 汇总视图：对选中分组切换采购标志 x_cgf（客户提供 / 采购），并同步型号前缀「(客)」。
    /// x_cgf=1 → 0 且加前缀；x_cgf=0 → 1 且去前缀。按 (名称, 当前型号, 当前 x_cgf) 匹配本单 L3。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleCustomerProvidedSpec(string id, [FromBody] ToggleCustomerProvidedSpecRequest? request)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        if (request?.Items == null || request.Items.Count == 0)
            return BadRequest(new { success = false, message = "请先选中要标记的行" });

        // 去重：有编码按编码；否则 (name, spec, cgf)。加前缀超长时 Limit 保留「(客)」、截断型号末尾
        var unique = new List<(string Name, string Spec, int OldCgf, int NewCgf, string NewSpec, bool Truncated, List<string> Codes)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in request.Items)
        {
            var name = (item.Name ?? string.Empty).Trim();
            var spec = (item.Spec ?? string.Empty).Trim();
            var oldCgf = NormalizeCgf(item.Xcgf);
            var codes = (item.Codes ?? [])
                .Select(c => (c ?? string.Empty).Trim())
                .Where(c => c.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var key = codes.Count > 0
                ? "codes:" + string.Join(",", codes.OrderBy(c => c, StringComparer.Ordinal))
                : name + "\u001F" + spec + "\u001F" + oldCgf;
            if (!seen.Add(key))
                continue;

            var newCgf = oldCgf == 0 ? 1 : 0;
            var aligned = CustomerProvidedSpecMarker.AlignSpec(spec, newCgf);
            var limited = BjbImportFieldLimits.Limit(aligned, BjbImportFieldLimits.XGgxh);
            var truncated = !string.Equals(limited, aligned, StringComparison.Ordinal);
            unique.Add((name, spec, oldCgf, newCgf, limited, truncated, codes));
        }

        if (unique.Count == 0)
            return Ok(new { success = true, updatedRows = 0, cabinets = Array.Empty<string>(), message = "无需变更" });

        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            var affected = 0;
            var allCabinets = new HashSet<string>(StringComparer.Ordinal);
            var added = 0;
            var removed = 0;
            var truncatedGroups = 0;

            foreach (var (name, spec, oldCgf, newCgf, newSpec, truncated, codes) in unique)
            {
                var matches = codes.Count > 0
                    ? await FindFillSummaryByCodesAsync(quotationNo, codes)
                    : await FindFillSummaryNameSpecRowsAsync(quotationNo, name, spec, oldCgf);
                if (matches.Count == 0)
                    continue;

                var newWzdh = BjbImportFieldLimits.Limit(
                    SpecNormalizer.Normalize(newSpec), BjbImportFieldLimits.XWzdh);

                foreach (var row in matches)
                {
                    if (newCgf == 0)
                    {
                        affected += await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB
SET x_ggxh = {newSpec},
    x_wzdh = {newWzdh},
    x_cgf = 0,
    x_bj_dj = 0,
    x_bjb_bj = 0,
    x_bjb_dj = 0,
    x_dj = 0
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {row.Code}");
                    }
                    else
                    {
                        affected += await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB
SET x_ggxh = {newSpec},
    x_wzdh = {newWzdh},
    x_cgf = 1
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {row.Code}");
                    }
                    allCabinets.Add(row.CabName);
                }

                if (newCgf == 0)
                    added++;
                else
                    removed++;
                if (truncated)
                    truncatedGroups++;
            }

            await tx.CommitAsync();

            var cabinets = allCabinets.OrderBy(x => x, StringComparer.Ordinal).ToList();
            var truncNote = truncatedGroups > 0
                ? $"；其中 {truncatedGroups} 组因超出规格长度已截断末尾（客户提供件可接受）"
                : string.Empty;
            return Ok(new
            {
                success = true,
                updatedRows = affected,
                groupCount = unique.Count,
                markedGroups = added,
                unmarkedGroups = removed,
                truncatedGroups,
                cabinetCount = cabinets.Count,
                cabinets,
                message = $"已切换客户提供：标为客户提供 {added} 组 / 恢复采购 {removed} 组，共 {affected} 条（{cabinets.Count} 个柜）{truncNote}"
            });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "汇总视图切换客户提供标记失败。quotationNo={QuotationNo}", quotationNo);
            return StatusCode(500, new { success = false, message = $"标记失败：{ex.Message}" });
        }
    }

    /// <summary>
    /// 导出单价为 0 的柜内元件（询价用）：按名称+规格汇总数量，列仅名称/规格/数量。
    /// 口径与项目元件汇总一致（12 位、中间四位 0001、排除同步壳体尺寸 L3）。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> ExportZeroPriceInquiryExcel(string id)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null || string.IsNullOrWhiteSpace(loginUser.UserName))
            return Unauthorized(new { success = false, message = "登录已失效，请重新登录后再试" });

        var quotation = await _db.BjfatQuotations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.fabh == quotationNo);
        if (quotation == null)
            return NotFound(new { success = false, message = "报价单不存在" });

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Price = x.x_bj_dj ?? 0m,
                Qty = x.x_sl ?? 0m,
                Cgf = x.x_cgf
            })
            .ToListAsync();

        var zeroPriceGroups = rows
            .Where(x => x.Code.Length == 12
                        && x.Code.Substring(4, 4) == "0001"
                        && !BjbKtlxHelper.IsSyncedHousingBodyName(x.Name)
                        && (x.Cgf ?? 1) != 0
                        && x.Price == 0m)
            .GroupBy(x => new { x.Name, x.Spec })
            .Select(g => new
            {
                Name = g.Key.Name,
                Spec = g.Key.Spec,
                Qty = g.Sum(x => x.Qty)
            })
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .ThenBy(x => x.Spec, StringComparer.Ordinal)
            .ToList();

        if (zeroPriceGroups.Count == 0)
            return BadRequest(new { success = false, message = "没有单价为 0 的元件可导出" });

        var workbook = new XSSFWorkbook();
        var sheet = workbook.CreateSheet("零价询价");
        var headers = new[] { "元件名称", "规格型号", "数量" };
        var headerRow = sheet.CreateRow(0);
        for (var c = 0; c < headers.Length; c++)
            headerRow.CreateCell(c).SetCellValue(headers[c]);

        var excelRowIndex = 1;
        foreach (var item in zeroPriceGroups)
        {
            var row = sheet.CreateRow(excelRowIndex++);
            row.CreateCell(0).SetCellValue(item.Name);
            row.CreateCell(1).SetCellValue(item.Spec);
            row.CreateCell(2).SetCellValue(Convert.ToDouble(item.Qty));
        }

        for (var c = 0; c < headers.Length; c++)
            sheet.AutoSizeColumn(c);

        using var ms = new MemoryStream();
        workbook.Write(ms, leaveOpen: true);
        ms.Position = 0;

        var safeFabh = quotationNo.Replace('/', '-').Replace('\\', '-');
        var fileName = $"{safeFabh}-零价询价.xlsx";
        return File(
            ms.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            fileName);
    }

    /// <summary>
    /// 查询某个元件在本报价单内被哪些控制柜使用。
    /// 优先按 codes（逗号分隔的 12 位 x_bm，来自汇总 matchKey）定位分组内行；
    /// 否则按标准化指纹 x_wzdh 识别（Req 17）。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetProjectComponentUsage(string id, string? wzdh = null, string? codes = null)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var codeList = (codes ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (codeList.Count > 0)
        {
            var codeSet = new HashSet<string>(codeList, StringComparer.Ordinal);
            var rowsByCodes = await _db.BjbItems
                .AsNoTracking()
                .Where(x => x.fabh == quotationNo)
                .Select(x => new
                {
                    Code = (x.x_bm ?? string.Empty).Trim(),
                    Name = (x.x_mc ?? string.Empty).Trim(),
                    Qty = x.x_sl ?? 0m,
                    Price = x.x_bj_dj ?? 0m,
                    Vendor = (x.x_sccj ?? string.Empty).Trim(),
                    Lx = x.x_lx
                })
                .ToListAsync();

            var cabinetNamesByCode = rowsByCodes
                .Where(x => x.Code.Length == 4 && x.Code != "9999")
                .GroupBy(x => x.Code)
                .ToDictionary(
                    g => g.Key,
                    g => string.IsNullOrWhiteSpace(g.First().Name) ? g.Key : g.First().Name,
                    StringComparer.Ordinal);

            var usageByCodes = rowsByCodes
                .Where(x => x.Lx == 11
                            && x.Code.Length == 12
                            && x.Code.Substring(4, 4) == "0001"
                            && codeSet.Contains(x.Code))
                .GroupBy(x => x.Code[..4])
                .Select(g => new
                {
                    unitCode = g.Key,
                    unitName = cabinetNamesByCode.TryGetValue(g.Key, out var unitName) ? unitName : g.Key,
                    qty = g.Sum(x => x.Qty),
                    priceMin = g.Min(x => x.Price),
                    priceMax = g.Max(x => x.Price),
                    vendors = g.Select(x => x.Vendor)
                        .Where(v => !string.IsNullOrEmpty(v))
                        .Distinct()
                        .OrderBy(v => v)
                        .ToList()
                })
                .OrderBy(x => x.unitCode)
                .ToList();

            return Ok(new { success = true, rows = usageByCodes });
        }

        var targetWzdh = (wzdh ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(targetWzdh))
        {
            // Req 17.6：元件未填规格型号时，明确返回无法识别，不统计使用情况
            return Ok(new
            {
                success = true,
                rows = Array.Empty<object>(),
                message = "该元件未填规格型号，无法识别使用情况"
            });
        }

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                Qty = x.x_sl ?? 0m,
                Price = x.x_bj_dj ?? 0m,
                Vendor = (x.x_sccj ?? string.Empty).Trim(),
                Lx = x.x_lx
            })
            .ToListAsync();

        var cabinetNames = rows
            .Where(x => x.Code.Length == 4 && x.Code != "9999")
            .ToDictionary(x => x.Code, x => string.IsNullOrWhiteSpace(x.Name) ? x.Code : x.Name);

        // 对元件行实时计算 wzdh 兜底：DB 中 x_wzdh 字段可能尚未刷新；同时只考察元件行（Lx==11、Code.Length==12、Substring(4,4)=="0001"）
        var components = rows
            .Where(x => x.Lx == 11
                        && x.Code.Length == 12
                        && x.Code.Substring(4, 4) == "0001")
            .Select(x => new
            {
                x.Code,
                x.Name,
                x.Spec,
                x.Qty,
                x.Price,
                x.Vendor,
                EffectiveWzdh = string.IsNullOrWhiteSpace(x.Wzdh) ? SpecNormalizer.Normalize(x.Spec) : x.Wzdh
            })
            .Where(x => string.Equals(x.EffectiveWzdh, targetWzdh, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var usage = components
            .GroupBy(x => x.Code[..4])
            .Select(g => new
            {
                unitCode = g.Key,
                unitName = cabinetNames.TryGetValue(g.Key, out var unitName) ? unitName : g.Key,
                qty = g.Sum(x => x.Qty),
                // 同一柜中可能有多条同型号但不同价格/厂家的行，便于用户在面板里看出差异
                priceMin = g.Min(x => x.Price),
                priceMax = g.Max(x => x.Price),
                vendors = g.Select(x => x.Vendor)
                    .Where(v => !string.IsNullOrEmpty(v))
                    .Distinct()
                    .OrderBy(v => v)
                    .ToList()
            })
            .OrderBy(x => x.unitCode)
            .ToList();

        return Ok(new { success = true, rows = usage });
    }

    /// <summary>
    /// 查询某 x_wzdh 在本报价单内的使用统计（行数、涉及控制柜），供改价前提示用户。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetComponentWzdhSyncStats(string id, string wzdh)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var targetWzdh = (wzdh ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(targetWzdh))
        {
            return Ok(new
            {
                success = true,
                totalRows = 0,
                cabinetCount = 0,
                cabinets = Array.Empty<object>(),
                message = "该元件未填规格型号，无法识别为同一型号"
            });
        }

        var matches = await FindComponentRowsByWzdhAsync(quotationNo, targetWzdh);
        var cabinets = matches
            .GroupBy(x => x.CabCode)
            .Select(g => new
            {
                unitCode = g.Key,
                unitName = g.First().CabName,
                rowCount = g.Count()
            })
            .OrderBy(x => x.unitCode)
            .ToList();

        return Ok(new
        {
            success = true,
            totalRows = matches.Count,
            cabinetCount = cabinets.Count,
            cabinets,
            message = matches.Count == 0
                ? "本项目中未找到相同型号的元件"
                : $"本项目中共有 {matches.Count} 处使用（{cabinets.Count} 个控制柜）"
        });
    }

    /// <summary>
    /// 按 x_wzdh 将单价同步写入本报价单内所有匹配的元件行（x_bj_dj / x_dj 等字段与 SaveProjectComponentSummary 一致）。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyComponentPriceByWzdh(string id, [FromBody] ApplyComponentPriceByWzdhRequest? request)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        if (request == null)
            return BadRequest(new { success = false, message = "请求体不能为空" });

        if (request.NewPrice < 0)
            return BadRequest(new { success = false, message = "单价不能为负数" });

        var explicitCodes = (request.Codes ?? new List<string>())
            .Select(c => c.Trim())
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        List<WzdhComponentMatch> matches;
        if (explicitCodes.Count > 0)
        {
            matches = await FindComponentRowsByCodesAsync(quotationNo, explicitCodes);
        }
        else
        {
            var targetWzdh = (request.Wzdh ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(targetWzdh))
                return BadRequest(new { success = false, message = "型号指纹为空，无法同步" });
            matches = await FindComponentRowsByWzdhAsync(quotationNo, targetWzdh);
        }

        if (matches.Count == 0)
        {
            return Ok(new
            {
                success = true,
                updatedRows = 0,
                cabinetCount = 0,
                message = "未找到需要同步的元件行"
            });
        }

        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            var affected = 0;
            foreach (var row in matches)
            {
                affected += await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB
SET x_bj_dj = {request.NewPrice},
    x_bjb_bj = {request.NewPrice},
    x_bjb_dj = {request.NewPrice},
    x_dj = {request.NewPrice}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {row.Code}");
            }

            await tx.CommitAsync();

            var cabinetCount = matches.Select(x => x.CabCode).Distinct(StringComparer.Ordinal).Count();
            var sampleName = matches[0].Name;
            var sampleSpec = matches[0].Spec;
            var label = string.IsNullOrWhiteSpace(sampleName)
                ? (request.Wzdh ?? string.Empty).Trim()
                : $"{sampleName} {sampleSpec}".Trim();

            var message = affected > 0
                ? $"已将「{label}」在本项目的 {affected} 处单价统一更新为 ¥{request.NewPrice:F2}（涉及 {cabinetCount} 个控制柜）。"
                : "未更新任何记录";

            return Ok(new
            {
                success = true,
                updatedRows = affected,
                cabinetCount,
                message
            });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "同步元件单价失败。quotationNo={QuotationNo}", quotationNo);
            return StatusCode(500, new { success = false, message = $"同步失败：{ex.Message}" });
        }
    }

    /// <summary>
    /// 获取整张报价单的填价进度与异常聚合，供 FillPrice 页右上"进度看板"使用。
    /// 实现对应 spec：.kiro/specs/fill-progress-dashboard/spec.md  Req B-1 / B-2 / B-3。
    ///
    /// 设计要点：
    ///   * 元件行口径与 GetProjectComponentSummary 一致
    ///     （x_lx=11 且 x_bm.Length=12 且 Substring(4,4)="0001"，且排除 x_mc∈{柜,台,箱,盒}），
    ///     避免不同端点"总数对不上"的视觉灾难。
    ///   * 异常 4 类计数互斥规则：negative / zero_price 与 deviation / missing_spec 之间
    ///     允许共存（例如一个 wzdh 空且单价负的行会同时计入 missing_spec 与 negative）。
    ///     这是为了让前端"按类别筛选"时不漏掉任何一类问题。
    ///   * RowSeq：按 x_bm 字典序在柜内枚举从 1 开始，与 Handsontable 表格行号
    ///     （loadCabinetComponents 加载后的展示顺序）保持一致，前端点击"跳转"才能定位。
    ///   * STD_PRICE_HISTORY 用 Dictionary&lt;wzdh,avg_price&gt; 内存查找，
    ///     OrdinalIgnoreCase 比较器与现有 AutoFillPriceFromHistory 一致。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetProjectFillProgress(string id)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        // ── 1. 拉取本报价单所有 BJB 行（柜行 + 元件行），用于元件枚举与柜名映射 ──
        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                Price = x.x_bj_dj ?? 0m,
                Lx = x.x_lx
            })
            .ToListAsync();

        // 柜行 → 柜名映射；"9999" 是历史系统约定的非控制柜节点，与既有逻辑保持一致剔除
        var cabinetNames = rows
            .Where(x => x.Code.Length == 4 && x.Code != "9999")
            .GroupBy(x => x.Code)
            .ToDictionary(g => g.Key, g => string.IsNullOrWhiteSpace(g.First().Name) ? g.Key : g.First().Name);

        // 元件行筛选 + 按 x_bm 字典序排序，建立柜内 RowSeq（排除同步壳体尺寸 L3）
        var components = rows
            .Where(x => x.Lx == 11
                        && x.Code.Length == 12
                        && x.Code.Substring(4, 4) == "0001"
                        && !BjbKtlxHelper.IsSyncedHousingBodyName(x.Name))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();

        if (components.Count == 0)
        {
            return Ok(new
            {
                success = true,
                data = new ProjectFillProgressDto()
            });
        }

        // ── 2. 一次性预取所需 STD_PRICE_HISTORY，避免 N+1 ──
        // 先把 wzdh 兜底好（DB 字段空 → SpecNormalizer.Normalize(x_ggxh)），再去重，最后查库
        var componentInputs = components
            .Select(c => new FillProgressComponentInput(
                CabinetCode: c.Code[..4],
                CabinetName: cabinetNames.TryGetValue(c.Code[..4], out var n) ? n : c.Code[..4],
                Name: c.Name,
                Spec: c.Spec,
                EffectiveWzdh: string.IsNullOrWhiteSpace(c.Wzdh) ? SpecNormalizer.Normalize(c.Spec) : c.Wzdh,
                Price: c.Price))
            .ToList();

        var effectiveWzdhs = componentInputs
            .Select(x => x.EffectiveWzdh)
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var avgPriceMap = await _db.StdPriceHistories
            .AsNoTracking()
            .Where(h => effectiveWzdhs.Contains(h.x_wzdh) && h.avg_count > 0)
            .Select(h => new { h.x_wzdh, h.avg_price })
            .ToListAsync();

        var avgByWzdh = new Dictionary<string, decimal?>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in avgPriceMap)
        {
            if (!string.IsNullOrEmpty(h.x_wzdh))
            {
                avgByWzdh[h.x_wzdh] = h.avg_price;
            }
        }

        // ── 3. 调纯函数完成异常归类与计数（同一逻辑被属性测试覆盖） ──
        var dto = FillProgressCalculator.Calculate(componentInputs, avgByWzdh);
        return Ok(new { success = true, data = dto });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveProjectComponentSummary(string id, [FromBody] QuotationProjectSummarySaveRequest? request)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        if (request == null || request.Items.Count == 0)
            return BadRequest(new { success = false, message = "没有可保存的修改" });

        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            var affected = 0;
            var matched = 0;
            var submitted = request.Items.Count;
            foreach (var item in request.Items)
            {
                var parsedKey = ParseSummaryMatchKey(item.MatchKey);
                if (parsedKey == null)
                {
                    // Backward compatibility: older frontend payload without matchKey.
                    parsedKey = BuildSummaryMatchKeyFromLegacyItem(item);
                    if (parsedKey == null)
                    {
                        continue;
                    }
                }

                var newUnit = (item.NewUnit ?? string.Empty).Trim();
                var newVendor = (item.NewVendor ?? string.Empty).Trim();

                if (parsedKey.Codes.Count > 0)
                {
                    var affectedByCodes = 0;
                    foreach (var code in parsedKey.Codes)
                    {
                        var trimmedCode = code.Trim();
                        if (string.IsNullOrWhiteSpace(trimmedCode))
                        {
                            continue;
                        }

                        matched += await _db.Database.SqlQueryRaw<int>($@"
SELECT COUNT(1)
FROM BJB
WHERE fabh = {{0}}
  AND LTRIM(RTRIM(x_bm)) = {{1}}", quotationNo, trimmedCode).FirstAsync();

                        affectedByCodes += await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB
SET x_dw = {newUnit},
    x_dj = {item.NewPrice},
    x_fdds = {item.NewFloatRate},
    x_sccj = {newVendor},
    x_bj_dj = {item.NewPrice},
    x_bjb_bj = {item.NewPrice},
    x_bjb_dj = {item.NewPrice}
WHERE fabh = {quotationNo}
  AND LTRIM(RTRIM(x_bm)) = {trimmedCode}");
                    }

                    affected += affectedByCodes;
                    continue;
                }

                var matchedCountSql = await _db.Database.SqlQueryRaw<int>(@"
SELECT COUNT(1)
FROM BJB
WHERE fabh = {0}
  AND LEN(LTRIM(RTRIM(x_bm))) = 12
  AND SUBSTRING(LTRIM(RTRIM(x_bm)), 5, 4) = '0001'
  AND LTRIM(RTRIM(x_mc)) = {1}
  AND LTRIM(RTRIM(x_ggxh)) = {2}
  AND LTRIM(RTRIM(ISNULL(x_dw, ''))) = {3}
  AND CAST(ISNULL(x_dj, 0) AS decimal(18,2)) = CAST({4} AS decimal(18,2))
  AND CAST(ISNULL(x_fdds, 0) AS decimal(18,2)) = CAST({5} AS decimal(18,2))
  AND LTRIM(RTRIM(ISNULL(x_sccj, ''))) = {6}",
                    quotationNo, parsedKey.Name, parsedKey.Spec, parsedKey.Unit, parsedKey.Price, parsedKey.FloatRate, parsedKey.Vendor).ToListAsync();
                matched += matchedCountSql.FirstOrDefault();

                affected += await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB
SET x_dw = {newUnit},
    x_dj = {item.NewPrice},
    x_fdds = {item.NewFloatRate},
    x_sccj = {newVendor},
    x_bj_dj = {item.NewPrice},
    x_bjb_bj = {item.NewPrice},
    x_bjb_dj = {item.NewPrice}
WHERE fabh = {quotationNo}
  AND LEN(LTRIM(RTRIM(x_bm))) = 12
  AND SUBSTRING(LTRIM(RTRIM(x_bm)), 5, 4) = '0001'
  AND LTRIM(RTRIM(x_mc)) = {parsedKey.Name}
  AND LTRIM(RTRIM(x_ggxh)) = {parsedKey.Spec}
  AND LTRIM(RTRIM(ISNULL(x_dw, ''))) = {parsedKey.Unit}
  AND CAST(ISNULL(x_dj, 0) AS decimal(18,2)) = CAST({parsedKey.Price} AS decimal(18,2))
  AND CAST(ISNULL(x_fdds, 0) AS decimal(18,2)) = CAST({parsedKey.FloatRate} AS decimal(18,2))
  AND LTRIM(RTRIM(ISNULL(x_sccj, ''))) = {parsedKey.Vendor}");
            }

            await tx.CommitAsync();
            var message = matched > 0
                ? $"提交 {submitted} 组修改，命中 {matched} 条记录，更新成功 {affected} 条。"
                : $"提交 {submitted} 组修改，命中 0 条记录，请检查旧值匹配。";
            return Ok(new { success = true, message });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "保存项目元件汇总失败。quotationNo={QuotationNo}", quotationNo);
            return StatusCode(500, new { success = false, message = $"保存失败：{ex.Message}" });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UploadImportExcel(string id, IFormFile? file)
    {
        var quotationNo = (id ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(quotationNo))
            return Json(new { success = false, message = "报价单编号不能为空" });

        if (file == null || file.Length <= 0)
            return Json(new { success = false, message = "请选择 Excel 文件" });

        if (file.Length > 10L * 1024 * 1024)
            return Json(new { success = false, message = "文件大小不能超过 10 MB" });

        var ext = Path.GetExtension(file.FileName);
        if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase))
        {
            return Json(new { success = false, message = "仅支持 .xls / .xlsx 文件" });
        }

        var dto = await _quotationService.GetByQuotationNoAsync(quotationNo);
        if (dto == null)
            return Json(new { success = false, message = "报价单不存在" });

        try
        {
            await using var stream = file.OpenReadStream();
            using var workbook = WorkbookFactory.Create(stream);
            var sheet = workbook.NumberOfSheets > 0 ? workbook.GetSheetAt(0) : null;
            if (sheet == null)
                return Json(new { success = false, message = "Excel 中没有可读取的工作表" });

            var formatter = new DataFormatter();
            var evaluator = workbook.GetCreationHelper().CreateFormulaEvaluator();

            var rows = new List<List<string>>();
            var consecutiveEmptyRows = 0;
            const int colCount = BjbImportFieldLimits.ImportColumnCount;

            // 第 1 行视为标题行，导入时跳过。
            var dataStartRow = sheet.FirstRowNum + 1;
            for (var r = dataStartRow; r <= sheet.LastRowNum; r++)
            {
                var row = sheet.GetRow(r);
                var item = new List<string>(colCount);
                var hasValue = false;
                for (var c = 0; c < colCount; c++)
                {
                    var cell = row?.GetCell(c, MissingCellPolicy.RETURN_BLANK_AS_NULL);
                    var text = cell == null ? string.Empty : formatter.FormatCellValue(cell, evaluator).Trim();
                    item.Add(text);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        hasValue = true;
                    }
                }

                if (!hasValue)
                {
                    consecutiveEmptyRows++;
                    if (consecutiveEmptyRows >= 5)
                    {
                        break;
                    }

                    continue;
                }

                consecutiveEmptyRows = 0;
                rows.Add(item);
                if (rows.Count >= 5000)
                {
                    break;
                }
            }

            await WriteQuotationAuditEntryAsync(
                "UploadImportExcel",
                quotationNo,
                true,
                null,
                null,
                new
                {
                    fileName = file.FileName,
                    rowCount = rows.Count,
                    reachedLimit = rows.Count >= 5000
                });

            return Json(new
            {
                success = true,
                rows,
                rowCount = rows.Count,
                reachedLimit = rows.Count >= 5000
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Excel 解析失败 fabh={fabh}", id);
            await WriteQuotationAuditEntryAsync(
                "UploadImportExcel",
                quotationNo,
                false,
                ex.Message,
                null,
                new { fileName = file.FileName });
            return Json(new { success = false, message = $"Excel 读取失败：{ex.Message}" });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult SaveImportExcel([FromBody] QuotationExcelSaveRequest? request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.QuotationNo))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var workbook = new XSSFWorkbook();
        var sheet = workbook.CreateSheet("元件表");
        var headers = new[] { "序号", "单元号", "名称", "规格", "单价", "数量", "生产厂家", "总价", "备注" };

        var headerRow = sheet.CreateRow(0);
        for (var c = 0; c < headers.Length; c++)
        {
            headerRow.CreateCell(c).SetCellValue(headers[c]);
        }

        var rows = request.Rows ?? [];
        for (var r = 0; r < rows.Count; r++)
        {
            var row = sheet.CreateRow(r + 1);
            var cols = rows[r] ?? [];
            for (var c = 0; c < headers.Length; c++)
            {
                var value = c < cols.Count ? (cols[c] ?? string.Empty) : string.Empty;
                row.CreateCell(c).SetCellValue(value);
            }
        }

        for (var c = 0; c < headers.Length; c++)
        {
            sheet.AutoSizeColumn(c);
        }

        using var ms = new MemoryStream();
        workbook.Write(ms, leaveOpen: true);
        ms.Position = 0;

        var quotationNo = request.QuotationNo.Trim();
        var fileName = $"报价元件表_{quotationNo}_{DateTime.Now:yyyyMMddHHmmss}.xlsx";
        return File(
            ms.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            fileName);
    }

    /// <summary>
    /// 导出方案 Excel：从 BJB 生成可再导入的元件表（与打开 Excel / 另存表格格式一致，含备注）。
    /// 可选 <paramref name="units"/>：逗号分隔的 4 位柜码，仅导出指定控制柜及其元件。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> ExportPlanExcel(string? id, string? units)
    {
        if (string.IsNullOrWhiteSpace(id))
            return BadRequest(new { success = false, message = "方案编号不能为空" });

        var fabh = id.Trim();
        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null || string.IsNullOrWhiteSpace(loginUser.UserName))
            return Unauthorized(new { success = false, message = "登录已失效，请重新登录后再试" });

        var quotation = await _db.BjfatQuotations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.fabh == fabh);
        if (quotation == null)
            return NotFound(new { success = false, message = "方案不存在" });

        var allRows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == fabh)
            .ToListAsync();

        var cabinets = allRows
            .Where(x =>
            {
                var code = (x.x_bm ?? string.Empty).Trim();
                return code.Length == 4
                    && !string.Equals(code, "0", StringComparison.Ordinal)
                    && !string.Equals(code, "9999", StringComparison.Ordinal);
            })
            .OrderBy(x => (x.x_bm ?? string.Empty).Trim(), StringComparer.Ordinal)
            .ToList();

        if (cabinets.Count == 0)
            return BadRequest(new { success = false, message = "当前方案暂无控制柜，无法导出" });

        HashSet<string>? unitFilter = null;
        if (!string.IsNullOrWhiteSpace(units))
        {
            var requested = units
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(code => code.Length == 4 && code.All(char.IsDigit))
                .Distinct(StringComparer.Ordinal)
                .ToHashSet(StringComparer.Ordinal);

            if (requested.Count == 0)
                return BadRequest(new { success = false, message = "未指定有效的控制柜编码" });

            unitFilter = requested;
            cabinets = cabinets
                .Where(x => unitFilter.Contains((x.x_bm ?? string.Empty).Trim()))
                .ToList();

            if (cabinets.Count == 0)
                return BadRequest(new { success = false, message = "所选控制柜在当前方案中不存在" });
        }

        var workbook = new XSSFWorkbook();
        var sheet = workbook.CreateSheet("元件表");
        var headers = new[] { "序号", "单元号", "名称", "规格", "单价", "数量", "生产厂家", "总价", "备注" };
        var headerRow = sheet.CreateRow(0);
        for (var c = 0; c < headers.Length; c++)
        {
            headerRow.CreateCell(c).SetCellValue(headers[c]);
        }

        var excelRowIndex = 1;
        var serial = 1;
        foreach (var cabinet in cabinets)
        {
            var unitCode = (cabinet.x_bm ?? string.Empty).Trim();
            var unitName = string.IsNullOrWhiteSpace(cabinet.x_mc) ? unitCode : cabinet.x_mc.Trim();

            // 柜标题行：第2列写展示名，便于再导入时作为单元号
            var titleRow = sheet.CreateRow(excelRowIndex++);
            titleRow.CreateCell(0).SetCellValue(serial.ToString(CultureInfo.InvariantCulture));
            titleRow.CreateCell(1).SetCellValue(unitName);
            titleRow.CreateCell(2).SetCellValue(string.Empty);
            titleRow.CreateCell(3).SetCellValue(string.Empty);
            titleRow.CreateCell(4).SetCellValue(string.Empty);
            titleRow.CreateCell(5).SetCellValue("1");
            titleRow.CreateCell(6).SetCellValue(string.Empty);
            titleRow.CreateCell(7).SetCellValue(string.Empty);
            titleRow.CreateCell(8).SetCellValue(string.Empty);
            serial += 1;

            var components = allRows
                .Where(x =>
                {
                    var code = (x.x_bm ?? string.Empty).Trim();
                    return x.x_lx == 11
                        && code.Length >= 4
                        && code.StartsWith(unitCode, StringComparison.Ordinal);
                })
                .OrderBy(x => (x.x_bm ?? string.Empty).Trim(), StringComparer.Ordinal)
                .ToList();

            foreach (var component in components)
            {
                var price = component.x_bj_dj ?? component.x_dj ?? 0m;
                var qty = component.x_sl ?? 0m;
                var total = price * qty;
                var row = sheet.CreateRow(excelRowIndex++);
                row.CreateCell(0).SetCellValue(serial.ToString(CultureInfo.InvariantCulture));
                row.CreateCell(1).SetCellValue(string.Empty);
                row.CreateCell(2).SetCellValue((component.x_mc ?? string.Empty).Trim());
                row.CreateCell(3).SetCellValue((component.x_ggxh ?? string.Empty).Trim());
                row.CreateCell(4).SetCellValue(price.ToString("0.####", CultureInfo.InvariantCulture));
                row.CreateCell(5).SetCellValue(qty.ToString("0.####", CultureInfo.InvariantCulture));
                row.CreateCell(6).SetCellValue((component.x_sccj ?? string.Empty).Trim());
                row.CreateCell(7).SetCellValue(total.ToString("0.####", CultureInfo.InvariantCulture));
                row.CreateCell(8).SetCellValue((component.x_bz ?? string.Empty).Trim());
                serial += 1;
            }
        }

        for (var c = 0; c < headers.Length; c++)
        {
            sheet.AutoSizeColumn(c);
        }

        using var ms = new MemoryStream();
        workbook.Write(ms, leaveOpen: true);
        ms.Position = 0;

        var fileName = unitFilter != null
            ? $"方案元件表_{fabh}_部分_{DateTime.Now:yyyyMMddHHmmss}.xlsx"
            : $"方案元件表_{fabh}_{DateTime.Now:yyyyMMddHHmmss}.xlsx";
        return File(
            ms.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            fileName);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SavePlan([FromBody] QuotationPlanSaveRequest? request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Fabh))
            return BadRequest(new { success = false, message = "方案编号不能为空" });

        var fabh = request.Fabh.Trim();
        var loginUser = HttpContext.Session.GetLoginUser();
        var loginUserName = (loginUser?.UserName ?? string.Empty).Trim();
        var loginRole = (loginUser?.RoleName ?? string.Empty).Trim();
        var isAdmin = string.Equals(loginRole, RoleNames.Admin, StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(loginUserName))
            return Unauthorized(new { success = false, message = "登录已失效，请重新登录后再试" });

        var quotation = await _db.BjfatQuotations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.fabh == fabh);
        if (quotation == null)
            return NotFound(new { success = false, message = "方案不存在" });

        var owner = (quotation.bjr ?? string.Empty).Trim();
        var isOwner = string.Equals(owner, loginUserName, StringComparison.OrdinalIgnoreCase);
        if (!isAdmin && !isOwner)
            return StatusCode(403, new { success = false, message = "仅报价人本人或管理员可保存该方案" });

        var tableRows = request.TableJson ?? [];
        if (tableRows.Count == 0)
            return BadRequest(new { success = false, message = "表格为空，无法保存方案" });

        var treeNodeNames = (request.TreeNodeNames ?? [])
            .Select(x => (x ?? string.Empty).Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();
        if (treeNodeNames.Count == 0)
            return BadRequest(new { success = false, message = "目录树为空，请先执行目录预览后再保存方案" });

        // 显式前置校验：目录树节点数量必须等于表格单元拆分总数（Σ SplitCount）。
        // BuildRowsFromTable 内部仍保留 InvalidOperationException 兜底（第二道防线）。
        var sourceUnits = ParseSourceUnits(tableRows);
        var expected = sourceUnits.Sum(u => u.SplitCount);
        if (expected != treeNodeNames.Count)
        {
            return BadRequest(new
            {
                success = false,
                message = "目录树节点数量与表格单元拆分数量不一致，请重新执行目录预览"
            });
        }

        var saveMode = (request.SaveMode ?? "overwrite").Trim();
        if (!string.Equals(saveMode, "append", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(saveMode, "overwrite", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { success = false, message = "保存模式无效，请使用 overwrite 或 append" });
        }

        var isAppend = string.Equals(saveMode, "append", StringComparison.OrdinalIgnoreCase);

        // 追加前：单元名称不得与已有柜名/柜码冲突（避免把本方案 Excel 再追加一次）
        List<string> existingCabinetNames = [];
        HashSet<string> existingXbmTrimmed = new(StringComparer.Ordinal);
        var startUnitSeq = 0;
        if (isAppend)
        {
            var existingRows = await _db.BjbItems
                .AsNoTracking()
                .Where(x => x.fabh == fabh)
                .Select(x => new { x.x_bm, x.x_mc, x.x_lx })
                .ToListAsync();

            foreach (var row in existingRows)
            {
                var code = (row.x_bm ?? string.Empty).Trim();
                if (code.Length > 0)
                {
                    existingXbmTrimmed.Add(code);
                }
            }

            startUnitSeq = GetMaxUnitSeq(existingRows.Select(x => x.x_bm));

            existingCabinetNames = existingRows
                .Select(x => new
                {
                    Code = (x.x_bm ?? string.Empty).Trim(),
                    Name = (x.x_mc ?? string.Empty).Trim()
                })
                .Where(x => x.Code.Length == 4
                            && !string.Equals(x.Code, "0", StringComparison.Ordinal)
                            && !string.Equals(x.Code, "9999", StringComparison.Ordinal))
                .SelectMany(x => new[] { x.Name, x.Code })
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var conflictNames = treeNodeNames
                .Where(n => existingCabinetNames.Contains(n, StringComparer.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .ToList();
            if (conflictNames.Count > 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = $"追加失败：以下单元号/名称与原方案重复，请修改 Excel 后再追加：{string.Join("、", conflictNames)}"
                });
            }

            var newUnitCount = treeNodeNames.Count;
            if (startUnitSeq + newUnitCount > 9999)
            {
                return BadRequest(new
                {
                    success = false,
                    message = $"追加失败：柜码将超过 9999（当前最大 {startUnitSeq:D4}，本次新增 {newUnitCount}）。"
                });
            }
        }

        // 第2级默认节点改由通用项字典驱动（Level=2 且 IsDefaultOnImport=1 且 IsEnabled=1，按 SortOrder）。
        // 字典为空时回退到内置默认 5 类，保证行为不退化。
        var defaultLevel2Nodes = await _elementDictService.GetDefaultImportLevel2Async();
        var rowsToInsert = BuildRowsFromTable(tableRows, treeNodeNames, defaultLevel2Nodes, startUnitSeq);
        if (rowsToInsert.Count == 0)
            return BadRequest(new { success = false, message = "未解析到可保存的目录/元件数据" });

        if (isAppend)
        {
            var colliding = rowsToInsert
                .Select(r => (r.Xbm ?? string.Empty).Trim())
                .Where(c => c.Length > 0 && existingXbmTrimmed.Contains(c))
                .Distinct(StringComparer.Ordinal)
                .Take(10)
                .ToList();
            if (colliding.Count > 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = $"追加失败：生成的编码与原方案冲突（{string.Join("、", colliding)}），请刷新页面后重试。"
                });
            }
        }

        // --- 负价格校验（Req 10.1, 10.2）：在任何 DB 操作之前 fail fast ---
        var negativePriceRows = rowsToInsert
            .Where(r => r.Xlx == 11 && r.XbjDj < 0)
            .Select(r => new { name = r.Xmc.Trim(), code = r.Xbm.Trim() })
            .ToList();
        if (negativePriceRows.Count > 0)
        {
            return BadRequest(new
            {
                success = false,
                message = "存在负数单价的元件，无法保存",
                negativePriceItems = negativePriceRows
            });
        }

        var lengthErrors = BjbImportFieldLimits.ValidateImportTable(
            tableRows, treeNodeNames, SpecNormalizer.Normalize);
        if (lengthErrors.Count > 0)
        {
            return BadRequest(new
            {
                success = false,
                message = lengthErrors[0],
                lengthErrors = lengthErrors.Take(20).ToList()
            });
        }

        // --- 计算 x_dj 和 x_wzdh（Req 10.4, 10.5, 12.6）---
        foreach (var row in rowsToInsert)
        {
            // x_wzdh: NormalizeSpec 处理 x_ggxh（BuildRowsFromTable 已设置，此处确保一致性）
            if (row.Xlx == 11)
            {
                row.Xwzdh = BjbImportFieldLimits.Limit(
                    SpecNormalizer.Normalize(row.Xggxh), BjbImportFieldLimits.XWzdh);
            }

            // x_dj = x_bj_dj * (1 + x_fdds / 100)，x_fdds 为 NULL 视为 0
            var fdds = row.Xfdds;
            row.Xdj = row.XbjDj * (1 + fdds / 100m);
        }

        // 校验通过后改为 NDJSON 流式回报进度：(已保存单元数 / 总单元数)
        // 仅以 4 位柜节点为准推进进度，避免用 x_bm 前 4 位 GroupBy 在边界情况下合并错组。
        var cabinetRows = rowsToInsert
            .Where(x => x.Xlx == 1 && (x.Xbm ?? string.Empty).Trim().Length == 4)
            .OrderBy(x => (x.Xbm ?? string.Empty).Trim(), StringComparer.Ordinal)
            .ToList();
        var unitCount = cabinetRows.Count;
        var componentCount = rowsToInsert.Count(x => x.Xlx == 11);
        var progressTotal = unitCount;

        var rowsByUnit = new Dictionary<string, List<BjbWriteRow>>(StringComparer.Ordinal);
        foreach (var row in rowsToInsert)
        {
            var code = (row.Xbm ?? string.Empty).Trim();
            if (code.Length < 4)
            {
                continue;
            }

            var unitKey = code.Length == 4 ? code : code[..4];
            if (!rowsByUnit.TryGetValue(unitKey, out var list))
            {
                list = [];
                rowsByUnit[unitKey] = list;
            }

            list.Add(row);
        }

        var shortCodeRows = rowsToInsert
            .Where(r => string.IsNullOrWhiteSpace(r.Xbm) || r.Xbm.Trim().Length < 4)
            .ToList();

        HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()
            ?.DisableBuffering();
        Response.StatusCode = StatusCodes.Status200OK;
        Response.ContentType = "application/x-ndjson; charset=utf-8";
        Response.Headers.CacheControl = "no-cache";

        var jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        await using var writer = new StreamWriter(Response.Body, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        async Task EmitAsync(object payload)
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(payload, jsonOptions));
            await writer.FlushAsync();
        }

        await EmitAsync(new
        {
            type = "progress",
            current = 0,
            total = progressTotal,
            saveMode = isAppend ? "append" : "overwrite",
            message = $"正在保存方案…（0/{progressTotal}）"
        });

        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            if (!isAppend)
            {
                await _db.Database.ExecuteSqlInterpolatedAsync(
                    $@"DELETE FROM BJB WHERE fabh = {fabh} AND x_bm NOT IN ('0', '9999')");
            }

            // 与 PB 导入一致：CUR_SJ → x_bjb_datetime，记录本次 Excel 导入/保存时间
            var importTime = DateTime.Now;

            var current = 0;
            foreach (var cabinet in cabinetRows)
            {
                var unitKey = (cabinet.Xbm ?? string.Empty).Trim();
                if (!rowsByUnit.TryGetValue(unitKey, out var groupRows))
                {
                    groupRows = [cabinet];
                }

                foreach (var row in groupRows)
                {
                    var xbm = (row.Xbm ?? string.Empty).Trim();
                    await _db.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO BJB
(fabh, x_bm, x_mc, x_dw, x_dj, x_fdds, x_sl, x_bj_fdds, x_bj_dj, x_bjb_bj, x_bjb_dj,
 x_bjb_datetime, x_bjb_fdds, x_wzfy, x_flbh, x_ggxh, x_sccj, x_key_ry, x_jsgsbh, x_bz, x_wzdh, x_lx, x_cgf, x_ktlx)
VALUES
({fabh}, {xbm}, {row.Xmc}, {row.Xdw}, {row.Xdj}, {row.Xfdds}, {row.Xsl}, {0m}, {row.XbjDj}, {row.XbjbBj}, {row.XbjbDj},
 {importTime}, {0m}, {0m}, {string.Empty}, {row.Xggxh}, {row.Xsccj}, {string.Empty}, {0m}, {row.Xbz}, {row.Xwzdh}, {row.Xlx}, {1}, {row.Xktlx})");
                }

                current += 1;
                await EmitAsync(new
                {
                    type = "progress",
                    current,
                    total = progressTotal,
                    unitCode = unitKey,
                    message = $"正在保存方案…（{current}/{progressTotal}）"
                });
            }

            foreach (var row in shortCodeRows)
            {
                var xbm = (row.Xbm ?? string.Empty).Trim();
                await _db.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO BJB
(fabh, x_bm, x_mc, x_dw, x_dj, x_fdds, x_sl, x_bj_fdds, x_bj_dj, x_bjb_bj, x_bjb_dj,
 x_bjb_datetime, x_bjb_fdds, x_wzfy, x_flbh, x_ggxh, x_sccj, x_key_ry, x_jsgsbh, x_bz, x_wzdh, x_lx, x_cgf, x_ktlx)
VALUES
({fabh}, {xbm}, {row.Xmc}, {row.Xdw}, {row.Xdj}, {row.Xfdds}, {row.Xsl}, {0m}, {row.XbjDj}, {row.XbjbBj}, {row.XbjbDj},
 {importTime}, {0m}, {0m}, {string.Empty}, {row.Xggxh}, {row.Xsccj}, {string.Empty}, {0m}, {row.Xbz}, {row.Xwzdh}, {row.Xlx}, {1}, {row.Xktlx})");
            }

            if (unitCount > 0 && quotation.dqzt == 1)
            {
                await _db.Database.ExecuteSqlInterpolatedAsync(
                    $@"UPDATE BJFAT SET dqzt = {0} WHERE fabh = {fabh} AND dqzt = {1}");
            }
            else if (!isAppend && unitCount == 0 && quotation.dqzt == 0)
            {
                await _db.Database.ExecuteSqlInterpolatedAsync(
                    $@"UPDATE BJFAT SET dqzt = {1} WHERE fabh = {fabh} AND dqzt = {0}");
            }

            await tx.CommitAsync();
            var doneMessage = isAppend
                ? $"追加保存成功：本次新增 {unitCount} 个单元，{componentCount} 个元件。"
                : $"保存成功：共 {unitCount} 个单元，{componentCount} 个元件。";
            await WriteQuotationAuditEntryAsync(
                "SaveImportPlan",
                fabh,
                true,
                null,
                null,
                new
                {
                    saveMode = isAppend ? "append" : "overwrite",
                    unitCount,
                    componentCount,
                    totalRows = rowsToInsert.Count,
                    tableRowCount = tableRows.Count
                });
            await EmitAsync(new
            {
                type = "done",
                success = true,
                saveMode = isAppend ? "append" : "overwrite",
                unitCount,
                componentCount,
                totalRows = rowsToInsert.Count,
                message = doneMessage
            });
        }
        catch (InvalidOperationException ex)
        {
            await tx.RollbackAsync();
            await WriteQuotationAuditEntryAsync(
                "SaveImportPlan",
                fabh,
                false,
                ex.Message,
                null,
                new { saveMode = isAppend ? "append" : "overwrite" });
            await EmitAsync(new { type = "error", success = false, message = ex.Message });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "保存方案失败。fabh={Fabh}, user={User}", fabh, loginUserName);
            await WriteQuotationAuditEntryAsync(
                "SaveImportPlan",
                fabh,
                false,
                ex.Message,
                null,
                new { saveMode = isAppend ? "append" : "overwrite" });
            await EmitAsync(new
            {
                type = "error",
                success = false,
                message = $"保存方案失败：{ex.Message}"
            });
        }

        return new EmptyResult();
    }

    /// <summary>
    /// 自动填价：查询历史报价并批量更新当前报价单中单价为0的元件行，返回价格映射和统计信息。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AutoFillPriceFromHistory([FromBody] AutoFillPriceRequest? request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Fabh))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var fabh = request.Fabh.Trim();

        // ── 权限校验 ──
        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null || string.IsNullOrWhiteSpace(loginUser.UserName))
            return Unauthorized(new { success = false, message = "登录已失效，请重新登录后再试" });

        var loginUserName = loginUser.UserName.Trim();
        var loginRole = (loginUser.RoleName ?? string.Empty).Trim();
        var isAdmin = string.Equals(loginRole, RoleNames.Admin, StringComparison.OrdinalIgnoreCase);

        var quotation = await _db.BjfatQuotations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.fabh == fabh);
        if (quotation == null)
            return NotFound(new { success = false, message = "报价单不存在" });

        var owner = (quotation.bjr ?? string.Empty).Trim();
        var isOwner = string.Equals(owner, loginUserName, StringComparison.OrdinalIgnoreCase);
        if (!isAdmin && !isOwner)
            return StatusCode(403, new { success = false, message = "仅报价人本人或管理员可执行自动填价" });

        if (quotation.dqzt == 10)
            return BadRequest(new { success = false, message = "已成立的报价单不允许修改价格" });

        try
        {
            // ── 查询 BJB 中 x_lx=11、x_bm.Trim().Length=12 的元件行 ──
            var allComponents = await _db.BjbItems
                .AsNoTracking()
                .Where(x => x.fabh == fabh && x.x_lx == 11)
                .Select(x => new
                {
                    Code = (x.x_bm ?? string.Empty).Trim(),
                    Spec = (x.x_ggxh ?? string.Empty).Trim(),
                    Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                    BjbDj = x.x_bjb_dj ?? 0m
                })
                .ToListAsync();

            // 仅保留 x_bm 长度为 12 的元件行
            var elementRows = allComponents
                .Where(x => x.Code.Length == 12)
                .ToList();

            var total = elementRows.Count;

            // 跳过 x_ggxh 为空的行（Req 2.3）
            var validRows = elementRows
                .Where(x => !string.IsNullOrWhiteSpace(x.Spec))
                .ToList();

            // 对 x_wzdh 为空的行实时调用 NormalizeSpec 计算指纹（Req 2.2）
            var rowsWithWzdh = validRows
                .Select(x => new
                {
                    x.Code,
                    x.Spec,
                    x.BjbDj,
                    Wzdh = string.IsNullOrWhiteSpace(x.Wzdh) ? SpecNormalizer.Normalize(x.Spec) : x.Wzdh
                })
                .Where(x => !string.IsNullOrEmpty(x.Wzdh))
                .ToList();

            if (rowsWithWzdh.Count == 0)
            {
                // 无有效元件行，返回空结果不报错（Req 2.6）
                return Ok(new AutoFillPriceResult
                {
                    Success = true,
                    Matched = 0,
                    Updated = 0,
                    Unmatched = total,
                    Total = total,
                    Message = total == 0
                        ? "当前报价单无元件数据"
                        : $"已匹配 0/{total} 个元件的历史报价，{total} 个元件无历史记录",
                    Prices = new Dictionary<string, PriceInfo>()
                });
            }

            // ── 批量查询 STD_PRICE_HISTORY 获取匹配价格（Req 2.4, 2.5）──
            var wzdhSet = rowsWithWzdh
                .Select(x => x.Wzdh)
                .Distinct()
                .ToList();

            var wzdhParams = string.Join(",", wzdhSet.Select((_, i) => $"{{{i}}}"));
            var sql = $@"
SELECT 
    h.x_wzdh AS Wzdh,
    h.last_price AS Price,
    LTRIM(RTRIM(ISNULL(h.x_dw, ''))) AS Unit,
    LTRIM(RTRIM(ISNULL(h.x_sccj, ''))) AS Vendor
FROM STD_PRICE_HISTORY h
WHERE h.x_wzdh IN ({wzdhParams})";

            var historyRows = await _db.Database.SqlQueryRaw<AutoFillPriceRow>(
                sql, wzdhSet.Cast<object>().ToArray()).ToListAsync();

            // 使用 OrdinalIgnoreCase 比较器：SQL Server 默认排序规则大小写不敏感，
            // DB 中存储的 x_wzdh 可能与输入大小写不一致，避免后续 ContainsKey/TryGetValue 漏匹配。
            var priceMap = new Dictionary<string, AutoFillPriceRow>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in historyRows)
            {
                var key = (row.Wzdh ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(key))
                {
                    priceMap[key] = row;
                }
            }

            // ── 统计匹配情况 ──
            var matchedWzdhCodes = rowsWithWzdh
                .Where(x => priceMap.ContainsKey(x.Wzdh))
                .ToList();

            var matched = matchedWzdhCodes.Count;
            // 无指纹的行 + 有指纹但无匹配的行
            var unmatched = total - matched;

            // ── 在事务中批量更新 x_bjb_dj=0 的行（Req 5.1, 5.2, 5.3）──
            var rowsToUpdate = matchedWzdhCodes
                .Where(x => x.BjbDj == 0m)
                .ToList();

            var updated = 0;

            if (rowsToUpdate.Count > 0)
            {
                await using var tx = await _db.Database.BeginTransactionAsync();
                try
                {
                    foreach (var row in rowsToUpdate)
                    {
                        var historyPrice = priceMap[row.Wzdh].Price;
                        var affectedRows = await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB
SET x_bjb_dj = {historyPrice},
    x_bjb_bj = {historyPrice},
    x_bj_dj = {historyPrice}
WHERE fabh = {fabh}
  AND LTRIM(RTRIM(x_bm)) = {row.Code}
  AND x_lx = 11
  AND ISNULL(x_bjb_dj, 0) = 0");
                        updated += affectedRows;
                    }

                    await tx.CommitAsync();
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync();
                    _logger.LogError(ex, "自动填价批量更新失败。fabh={Fabh}, 预期更新={ExpectedCount}", fabh, rowsToUpdate.Count);
                    return StatusCode(500, new AutoFillPriceResult
                    {
                        Success = false,
                        Message = "自动填价更新失败，数据已回滚，请稍后重试"
                    });
                }
            }

            // ── 构建价格映射返回前端（Req 5.4）──
            // key 使用前端实际持有的 wzdh（即 currentRowWzdh，来自 GetCabinetComponents），
            // 而非 DB 返回的 wzdh 原始大小写，避免前端 prices[wzdh] 查找失败。
            var skipped = matched - updated;
            var prices = new Dictionary<string, PriceInfo>(StringComparer.Ordinal);
            foreach (var inputWzdh in wzdhSet)
            {
                if (priceMap.TryGetValue(inputWzdh, out var info))
                {
                    prices[inputWzdh] = new PriceInfo
                    {
                        Price = info.Price,
                        Unit = info.Unit,
                        Vendor = info.Vendor
                    };
                }
            }

            var message = $"已匹配 {matched}/{total} 个元件的历史报价，实际更新 {updated} 个" +
                          (skipped > 0 ? $"（{skipped} 个已有价格跳过）" : string.Empty) +
                          (unmatched > 0 ? $"，{unmatched} 个元件无历史记录" : string.Empty);

            return Ok(new AutoFillPriceResult
            {
                Success = true,
                Matched = matched,
                Updated = updated,
                Unmatched = unmatched,
                Total = total,
                Message = message,
                Prices = prices
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "自动填价查询失败。fabh={Fabh}", fabh);
            return StatusCode(500, new AutoFillPriceResult
            {
                Success = false,
                Message = "自动填价失败，请稍后重试"
            });
        }
    }

    /// <summary>
    /// 汇总视图：预览纳入历史来源前的大幅变价清单。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> PreviewSyncPriceToHistory([FromBody] SyncPriceToHistoryRequest? request)
    {
        var access = await ValidatePriceSourceOwnerQuoterAsync(request?.Fabh);
        if (access.ErrorResult != null)
            return access.ErrorResult;

        var (success, message, preview) = await _priceHistoryService.PreviewPublishFromQuotationAsync(access.Fabh!);
        if (!success || preview == null)
            return BadRequest(new { success = false, message });

        return Ok(new
        {
            success = true,
            preview = new
            {
                insertCount = preview.InsertCount,
                updateCount = preview.UpdateCount,
                zeroPriceSkipped = preview.ZeroPriceSkipped,
                noSpecSkipped = preview.NoSpecSkipped,
                conflictFingerprintCount = preview.ConflictFingerprintCount,
                publishCandidateCount = preview.PublishCandidateCount,
                requiresLargeChangeConfirm = preview.RequiresLargeChangeConfirm,
                largeChanges = preview.LargeChanges.Select(x => new
                {
                    x.x_wzdh,
                    x.x_mc,
                    x.x_ggxh,
                    historyLastPrice = x.HistoryLastPrice,
                    historyLastFabh = x.HistoryLastFabh,
                    historyLastDate = x.HistoryLastDate,
                    currentPrice = x.CurrentPrice,
                    changePercent = x.ChangePercent
                })
            }
        });
    }

    /// <summary>
    /// 汇总视图：纳入历史来源白名单并刷新历史价格（仅报价员本人）。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> IncludePriceSource([FromBody] SyncPriceToHistoryRequest? request)
    {
        var access = await ValidatePriceSourceOwnerQuoterAsync(request?.Fabh);
        if (access.ErrorResult != null)
            return access.ErrorResult;

        var result = await _priceHistoryService.IncludeSourceAndRefreshAsync(
            access.Fabh!,
            access.UserName!,
            request?.ConfirmLargeChanges == true);

        if (!result.Success)
        {
            return BadRequest(new
            {
                success = false,
                message = result.Message,
                requiresLargeChangeConfirm = result.RequiresLargeChangeConfirm,
                preview = new
                {
                    insertCount = result.InsertCount,
                    updateCount = result.UpdateCount,
                    zeroPriceSkipped = result.ZeroPriceSkipped,
                    noSpecSkipped = result.NoSpecSkipped,
                    conflictFingerprintCount = result.ConflictFingerprintCount,
                    requiresLargeChangeConfirm = result.RequiresLargeChangeConfirm,
                    largeChanges = result.LargeChanges.Select(x => new
                    {
                        x.x_wzdh,
                        x.x_mc,
                        x.x_ggxh,
                        historyLastPrice = x.HistoryLastPrice,
                        historyLastFabh = x.HistoryLastFabh,
                        historyLastDate = x.HistoryLastDate,
                        currentPrice = x.CurrentPrice,
                        changePercent = x.ChangePercent
                    })
                }
            });
        }

        return Ok(new
        {
            success = true,
            message = result.Message,
            insertCount = result.InsertCount,
            updateCount = result.UpdateCount,
            zeroPriceSkipped = result.ZeroPriceSkipped,
            isInPriceSource = true
        });
    }

    /// <summary>
    /// 汇总视图：移出历史来源白名单并刷新历史价格（仅报价员本人）。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExcludePriceSource([FromBody] SyncPriceToHistoryRequest? request)
    {
        var access = await ValidatePriceSourceOwnerQuoterAsync(request?.Fabh);
        if (access.ErrorResult != null)
            return access.ErrorResult;

        var result = await _priceHistoryService.ExcludeSourceAndRefreshAsync(access.Fabh!, access.UserName!);
        if (!result.Success)
            return BadRequest(new { success = false, message = result.Message });

        return Ok(new { success = true, message = result.Message, isInPriceSource = false });
    }

    /// <summary>查询当前报价单是否在有效历史来源白名单（只读，任意登录用户）。</summary>
    [HttpGet]
    public async Task<IActionResult> GetPriceSourceMembership(string id)
    {
        var fabh = (id ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(fabh))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var membership = await _priceHistoryService.GetSourceMembershipAsync(fabh);
        return Ok(new
        {
            success = true,
            isIncluded = membership.IsIncluded,
            sourceType = membership.SourceType,
            addedAt = membership.AddedAt
        });
    }

    /// <summary>已废弃：请改用 IncludePriceSource。</summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> SyncPriceToHistory([FromBody] SyncPriceToHistoryRequest? request)
        => IncludePriceSource(request);

    private async Task<(IActionResult? ErrorResult, string? Fabh, string? UserName)> ValidatePriceSourceOwnerQuoterAsync(
        string? fabhRaw)
    {
        if (string.IsNullOrWhiteSpace(fabhRaw))
            return (BadRequest(new { success = false, message = "报价单编号不能为空" }), null, null);

        var fabh = fabhRaw.Trim();
        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null || string.IsNullOrWhiteSpace(loginUser.UserName))
            return (Unauthorized(new { success = false, message = "登录已失效，请重新登录后再试" }), null, null);

        var loginUserName = loginUser.UserName.Trim();
        var loginRole = (loginUser.RoleName ?? string.Empty).Trim();
        var isAdmin = string.Equals(loginRole, RoleNames.Admin, StringComparison.OrdinalIgnoreCase);
        var isQuoter = string.Equals(loginRole, RoleNames.Quoter, StringComparison.OrdinalIgnoreCase);

        if (isAdmin || !isQuoter)
            return (StatusCode(403, new { success = false, message = "仅报价员可维护历史来源；管理员不参与此业务" }), null, null);

        var quotation = await _db.BjfatQuotations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.fabh == fabh);
        if (quotation == null)
            return (NotFound(new { success = false, message = "报价单不存在" }), null, null);

        var owner = (quotation.bjr ?? string.Empty).Trim();
        if (!string.Equals(owner, loginUserName, StringComparison.OrdinalIgnoreCase))
            return (StatusCode(403, new { success = false, message = "只能维护自己创建的报价单的历史来源" }), null, null);

        return (null, fabh, loginUserName);
    }

    /// <summary>
    /// 引用壳体历史价格：匹配 STD_L2_PRICE_HISTORY（仅 x_lx=13），填充单价为 0 的壳体叶行。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AutoFillL2PriceFromHistory([FromBody] AutoFillL2PriceRequest? request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.Fabh))
            return BadRequest(new { success = false, message = "报价单编号不能为空" });

        var fabh = request.Fabh.Trim();
        const int housingXlx = 13;

        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null || string.IsNullOrWhiteSpace(loginUser.UserName))
            return Unauthorized(new { success = false, message = "登录已失效，请重新登录后再试" });

        var loginUserName = loginUser.UserName.Trim();
        var loginRole = (loginUser.RoleName ?? string.Empty).Trim();
        var isAdmin = string.Equals(loginRole, RoleNames.Admin, StringComparison.OrdinalIgnoreCase);

        var quotation = await _db.BjfatQuotations
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.fabh == fabh);
        if (quotation == null)
            return NotFound(new { success = false, message = "报价单不存在" });

        var owner = (quotation.bjr ?? string.Empty).Trim();
        var isOwner = string.Equals(owner, loginUserName, StringComparison.OrdinalIgnoreCase);
        if (!isAdmin && !isOwner)
            return StatusCode(403, new { success = false, message = "仅报价人本人或管理员可执行自动填价" });

        if (quotation.dqzt == 10)
            return BadRequest(new { success = false, message = "已成立的报价单不允许修改价格" });

        try
        {
            var housingRows = await _db.BjbItems
                .AsNoTracking()
                .Where(x => x.fabh == fabh && x.x_lx == housingXlx)
                .Select(x => new
                {
                    Code = (x.x_bm ?? string.Empty).Trim(),
                    Spec = (x.x_ggxh ?? string.Empty).Trim(),
                    Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                    BjbDj = x.x_bjb_dj ?? 0m,
                    FloatRate = x.x_fdds ?? 0m
                })
                .ToListAsync();

            var leafRows = housingRows.Where(x => x.Code.Length == 8).ToList();
            var total = leafRows.Count;

            var rowsWithWzdh = leafRows
                .Select(x =>
                {
                    var wzdh = !string.IsNullOrWhiteSpace(x.Wzdh)
                        ? HousingDimensionHelper.TryNormalize(x.Wzdh) ?? HousingDimensionHelper.TryNormalize(x.Spec)
                        : HousingDimensionHelper.TryNormalize(x.Spec);
                    return new
                    {
                        x.Code,
                        x.BjbDj,
                        x.FloatRate,
                        Wzdh = wzdh ?? string.Empty
                    };
                })
                .Where(x => !string.IsNullOrEmpty(x.Wzdh))
                .ToList();

            if (rowsWithWzdh.Count == 0)
            {
                return Ok(new AutoFillPriceResult
                {
                    Success = true,
                    Matched = 0,
                    Updated = 0,
                    Unmatched = total,
                    Total = total,
                    Message = total == 0
                        ? "当前报价单无壳体数据"
                        : $"已匹配 0/{total} 条壳体历史价格，{total} 条无历史记录（请确认规格为高*宽*深）",
                    Prices = new Dictionary<string, PriceInfo>()
                });
            }

            var wzdhSet = rowsWithWzdh.Select(x => x.Wzdh).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            var historyRows = await _db.StdL2PriceHistories
                .AsNoTracking()
                .Where(h => h.x_lx == housingXlx && wzdhSet.Contains(h.x_wzdh))
                .Select(h => new
                {
                    h.x_wzdh,
                    h.last_price,
                    Unit = (h.x_dw ?? string.Empty).Trim(),
                    Vendor = (h.x_sccj ?? string.Empty).Trim()
                })
                .ToListAsync();

            var priceMap = new Dictionary<string, (decimal Price, string Unit, string Vendor)>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in historyRows)
            {
                var key = (row.x_wzdh ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(key))
                    priceMap[key] = (row.last_price, row.Unit, row.Vendor);
            }

            var matchedRows = rowsWithWzdh.Where(x => priceMap.ContainsKey(x.Wzdh)).ToList();
            var matched = matchedRows.Count;
            var unmatched = total - matched;
            var rowsToUpdate = matchedRows.Where(x => x.BjbDj == 0m).ToList();
            var updated = 0;

            if (rowsToUpdate.Count > 0)
            {
                await using var tx = await _db.Database.BeginTransactionAsync();
                try
                {
                    foreach (var row in rowsToUpdate)
                    {
                        var historyPrice = priceMap[row.Wzdh].Price;
                        var dj = historyPrice * (1 + row.FloatRate / 100m);
                        var affectedRows = await _db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE BJB
SET x_bjb_dj = {historyPrice},
    x_bjb_bj = {historyPrice},
    x_bj_dj = {historyPrice},
    x_dj = {dj},
    x_wzdh = {row.Wzdh}
WHERE fabh = {fabh}
  AND LTRIM(RTRIM(x_bm)) = {row.Code}
  AND x_lx = {housingXlx}
  AND ISNULL(x_bjb_dj, 0) = 0");
                        updated += affectedRows;
                    }

                    await tx.CommitAsync();
                }
                catch (Exception ex)
                {
                    await tx.RollbackAsync();
                    _logger.LogError(ex, "壳体历史填价批量更新失败。fabh={Fabh}", fabh);
                    return StatusCode(500, new AutoFillPriceResult
                    {
                        Success = false,
                        Message = "壳体历史填价更新失败，数据已回滚，请稍后重试"
                    });
                }
            }

            var skipped = matched - updated;
            var prices = new Dictionary<string, PriceInfo>(StringComparer.Ordinal);
            foreach (var inputWzdh in wzdhSet)
            {
                if (priceMap.TryGetValue(inputWzdh, out var info))
                {
                    prices[inputWzdh] = new PriceInfo
                    {
                        Price = info.Price,
                        Unit = info.Unit,
                        Vendor = info.Vendor
                    };
                }
            }

            var message = $"已匹配 {matched}/{total} 条壳体历史价格，实际更新 {updated} 条"
                          + (skipped > 0 ? $"（{skipped} 条已有价格跳过）" : string.Empty)
                          + (unmatched > 0 ? $"，{unmatched} 条无历史记录" : string.Empty);

            return Ok(new AutoFillPriceResult
            {
                Success = true,
                Matched = matched,
                Updated = updated,
                Unmatched = unmatched,
                Total = total,
                Message = message,
                Prices = prices
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "壳体历史填价查询失败。fabh={Fabh}", fabh);
            return StatusCode(500, new AutoFillPriceResult
            {
                Success = false,
                Message = "壳体历史填价失败，请稍后重试"
            });
        }
    }

    /// <summary>
    /// 壳体价格估算（只读）：按表面积在 STD_L2_PRICE_HISTORY 中找最接近尺寸，不写库。
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> EstimateHousingPrice(string? spec)
    {
        var loginUser = HttpContext.Session.GetLoginUser();
        if (loginUser == null || string.IsNullOrWhiteSpace(loginUser.UserName))
            return Unauthorized(new { success = false, message = "登录已失效，请重新登录后再试" });

        if (!HousingDimensionHelper.TryComputeSurfaceArea(spec, out var targetSa, out var dim))
        {
            return Ok(new
            {
                success = false,
                message = "规格须为高*宽*深三段数字（示例：" + HousingDimensionHelper.ExampleSpec + "）"
            });
        }

        const int housingXlx = 13;
        const decimal maxRelDiff = 0.20m; // 面积相对差 >20% 时提示偏差较大

        var historyRows = await _db.StdL2PriceHistories
            .AsNoTracking()
            .Where(h => h.x_lx == housingXlx && h.last_price > 0)
            .Select(h => new { h.x_wzdh, h.last_price, h.avg_price, h.avg_count, h.last_fabh, h.last_date })
            .ToListAsync();

        if (historyRows.Count == 0)
        {
            return Ok(new
            {
                success = false,
                message = "壳体历史价格库为空，无法估算"
            });
        }

        var normalized = HousingDimensionHelper.FormatNormalized(dim.Height, dim.Width, dim.Depth);
        string? bestWzdh = null;
        decimal bestSa = 0m;
        decimal bestDiff = decimal.MaxValue;
        decimal bestPrice = 0m;
        decimal? bestAvg = null;
        var bestCount = 0;
        string? bestFabh = null;
        DateTime? bestDate = null;
        var exactMatch = false;

        foreach (var row in historyRows)
        {
            var wzdh = (row.x_wzdh ?? string.Empty).Trim();
            if (wzdh.Length == 0) continue;
            if (!HousingDimensionHelper.TryComputeSurfaceArea(wzdh, out var sa, out _))
                continue;

            if (string.Equals(wzdh, normalized, StringComparison.OrdinalIgnoreCase))
            {
                exactMatch = true;
                bestWzdh = wzdh;
                bestSa = sa;
                bestDiff = 0m;
                bestPrice = row.last_price;
                bestAvg = row.avg_price;
                bestCount = row.avg_count;
                bestFabh = row.last_fabh;
                bestDate = row.last_date;
                break;
            }

            var diff = Math.Abs(sa - targetSa);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                bestWzdh = wzdh;
                bestSa = sa;
                bestPrice = row.last_price;
                bestAvg = row.avg_price;
                bestCount = row.avg_count;
                bestFabh = row.last_fabh;
                bestDate = row.last_date;
            }
        }

        if (bestWzdh == null)
        {
            return Ok(new
            {
                success = false,
                message = "历史库中无可解析尺寸的样本"
            });
        }

        var relDiff = targetSa > 0 ? bestDiff / targetSa : 1m;
        var withinThreshold = exactMatch || relDiff <= maxRelDiff;

        return Ok(new
        {
            success = true,
            exactMatch,
            withinThreshold,
            maxRelDiffPercent = maxRelDiff * 100m,
            input = new
            {
                spec = normalized,
                height = dim.Height,
                width = dim.Width,
                depth = dim.Depth,
                surfaceArea = targetSa
            },
            estimate = new
            {
                price = bestPrice,
                avgPrice = bestAvg,
                avgCount = bestCount,
                refSpec = bestWzdh,
                refSurfaceArea = bestSa,
                surfaceAreaDiff = bestDiff,
                surfaceAreaDiffPercent = Math.Round(relDiff * 100m, 2),
                lastFabh = bestFabh,
                lastDate = bestDate
            },
            message = exactMatch
                ? $"精确命中历史尺寸 {bestWzdh}，价格 {bestPrice:0.##}（非估算）"
                : withinThreshold
                    ? $"估算参考价 {bestPrice:0.##}（参考尺寸 {bestWzdh}，面积差 {relDiff * 100m:0.#}%）"
                    : $"最近样本面积差达 {relDiff * 100m:0.#}%（>{maxRelDiff * 100m:0.#}%），参考价 {bestPrice:0.##} 仅供谨慎参考"
        });
    }

    // 可见性说明：从 private 提升为 internal 以便 PanelFlow.Web.Tests 通过
    // [InternalsVisibleTo("PanelFlow.Web.Tests")] 直接调用。本调整仅扩大可见范围、
    // 不改变方法行为，与设计文档 design.md "风险与未验证项" 中 "BuildRowsFromTable
    // 当前位于 Controller 内部，PBT 测试需要将其从 internal 升级访问可见性" 一致。
    /// <summary>
    /// 导入时为每个控制柜固定插入的第 2 级默认节点（与历史 PB 行为等价）。
    /// 当未传入字典默认列表时作为回退，保证编码顺序：器件固定首位（其下挂 12 位元件）。
    /// </summary>
    private static readonly IReadOnlyList<DefaultImportLevel2Item> FallbackDefaultLevel2Nodes =
    [
        new() { Name = "器件", Xlx = 1, Amount = 1m },
        new() { Name = "辅料", Xlx = 12, Amount = 1m },
        new() { Name = "壳体", Xlx = 13, Amount = 1m },
        new() { Name = "安装", Xlx = 14, Amount = 1m },
        new() { Name = "包装", Xlx = 15, Amount = 1m }
    ];

    internal static List<BjbWriteRow> BuildRowsFromTable(
        List<List<string?>> tableRows,
        List<string> treeNodeNames,
        IReadOnlyList<DefaultImportLevel2Item>? defaultLevel2Nodes = null,
        int startUnitSeq = 0)
    {
        var level2Nodes = defaultLevel2Nodes is { Count: > 0 }
            ? defaultLevel2Nodes
            : FallbackDefaultLevel2Nodes;
        var sourceUnits = ParseSourceUnits(tableRows);
        if (sourceUnits.Count == 0)
        {
            return [];
        }

        var expectedNodeCount = sourceUnits.Sum(x => x.SplitCount);
        if (expectedNodeCount != treeNodeNames.Count)
        {
            throw new InvalidOperationException("目录树节点数量与表格单元拆分数量不一致，请重新执行目录预览。");
        }

        if (startUnitSeq < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(startUnitSeq), "起始单元序号不能为负数。");
        }

        var result = new List<BjbWriteRow>();
        var unitSeq = startUnitSeq;
        var treeIndex = 0;
        foreach (var sourceUnit in sourceUnits)
        {
            for (var splitIndex = 0; splitIndex < sourceUnit.SplitCount; splitIndex++)
            {
                unitSeq += 1;
                var currentUnitCode = unitSeq.ToString("D4", CultureInfo.InvariantCulture);
                var unitNodeName = treeNodeNames[treeIndex];
                treeIndex += 1;
                var limitedUnitName = BjbImportFieldLimits.Limit(unitNodeName, BjbImportFieldLimits.XMc);

                result.Add(new BjbWriteRow
                {
                    Xbm = currentUnitCode,
                    Xmc = limitedUnitName,
                    Xggxh = string.Empty,
                    Xsccj = string.Empty,
                    Xdj = 0m,
                    Xsl = 1m,
                    XbjDj = 0m,
                    XbjbBj = 0m,
                    XbjbDj = 0m,
                    Xlx = 1,
                    Xktlx = BjbKtlxHelper.InferFromUnitName(limitedUnitName)
                });

                for (var nodeIdx = 0; nodeIdx < level2Nodes.Count; nodeIdx++)
                {
                    var suffix = (nodeIdx + 1).ToString("D4", CultureInfo.InvariantCulture);
                    result.Add(CreateFixedNode(currentUnitCode, suffix, level2Nodes[nodeIdx]));
                }

                var componentSeq = 0;
                foreach (var component in sourceUnit.Components)
                {
                    componentSeq += 1;
                    var componentCode = $"{currentUnitCode}0001{componentSeq.ToString("D4", CultureInfo.InvariantCulture)}";
                    result.Add(new BjbWriteRow
                    {
                        Xbm = componentCode,
                        Xmc = component.Name,
                        Xggxh = component.Spec,
                        Xsccj = component.Vendor,
                        Xbz = component.Remark,
                        Xwzdh = BjbImportFieldLimits.Limit(
                            SpecNormalizer.Normalize(component.Spec), BjbImportFieldLimits.XWzdh),
                        Xdj = component.Price,
                        Xsl = component.Qty,
                        XbjDj = component.Price,
                        XbjbBj = component.Price,
                        XbjbDj = component.Price,
                        Xlx = 11
                    });
                }
            }
        }

        return result;
    }

    // 可见性说明：从 private 提升为 internal，与上方 BuildRowsFromTable 同步，
    // 便于 PanelFlow.Web.Tests 在 PBT 测试中直接复用。
    internal static List<SourceUnitBlock> ParseSourceUnits(List<List<string?>> tableRows)
    {
        var units = new List<SourceUnitBlock>();
        SourceUnitBlock? currentUnit = null;

        foreach (var rawRow in tableRows)
        {
            var row = NormalizeColumns(rawRow);
            var c2UnitMarker = row[1];
            var c3Name = row[2];
            var c4Spec = row[3];
            var c5Price = row[4];
            var c6Qty = row[5];
            var c7Vendor = row[6];
            var c9Remark = row.Count > 8 ? row[8] : string.Empty;

            if (!string.IsNullOrWhiteSpace(c2UnitMarker))
            {
                var splitCount = ParseSplitCount(c6Qty);
                currentUnit = new SourceUnitBlock
                {
                    SplitCount = splitCount
                };
                units.Add(currentUnit);
                continue;
            }

            if (currentUnit == null)
            {
                continue;
            }

            var hasComponentData = !string.IsNullOrWhiteSpace(c3Name)
                                   || !string.IsNullOrWhiteSpace(c4Spec)
                                   || !string.IsNullOrWhiteSpace(c5Price)
                                   || !string.IsNullOrWhiteSpace(c6Qty)
                                   || !string.IsNullOrWhiteSpace(c7Vendor);
            if (!hasComponentData)
            {
                continue;
            }

            currentUnit.Components.Add(new ComponentSourceRow
            {
                Name = BjbImportFieldLimits.Limit(c3Name, BjbImportFieldLimits.XMc),
                Spec = BjbImportFieldLimits.Limit(c4Spec, BjbImportFieldLimits.XGgxh),
                Vendor = BjbImportFieldLimits.Limit(c7Vendor, BjbImportFieldLimits.XSccj),
                Remark = BjbImportFieldLimits.Limit(c9Remark, BjbImportFieldLimits.XBz),
                Price = ParseDecimal(c5Price),
                Qty = ParseDecimal(c6Qty)
            });
        }

        return units;
    }

    private static int ParseSplitCount(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out value);
        }

        if (value <= 0)
        {
            return 1;
        }

        // 与前端 buildSplitNames 一致：最多拆 99
        var n = Math.Max(1, (int)Math.Floor(value));
        return Math.Min(99, n);
    }

    /// <summary>
    /// 从已有 x_bm 推断最大 4 位柜序号（含 L2/L3 前缀），跳过 0/9999。
    /// </summary>
    internal static int GetMaxUnitSeq(IEnumerable<string?> codes)
    {
        var max = 0;
        foreach (var raw in codes)
        {
            var code = (raw ?? string.Empty).Trim();
            if (code.Length < 4)
            {
                continue;
            }

            var prefix = code[..4];
            if (string.Equals(prefix, "9999", StringComparison.Ordinal)
                || string.Equals(prefix, "0000", StringComparison.Ordinal))
            {
                continue;
            }

            if (int.TryParse(prefix, NumberStyles.None, CultureInfo.InvariantCulture, out var seq)
                && seq > max)
            {
                max = seq;
            }
        }

        return max;
    }

    private static List<string> NormalizeColumns(List<string?>? source)
    {
        var colCount = BjbImportFieldLimits.ImportColumnCount;
        var normalized = new List<string>(colCount);
        for (var i = 0; i < colCount; i++)
        {
            var value = source != null && i < source.Count ? source[i] : string.Empty;
            normalized.Add((value ?? string.Empty).Trim());
        }

        return normalized;
    }

    private static decimal ParseDecimal(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text))
            return 0m;

        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var byInvariant)
            ? byInvariant
            : decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out var byCurrent)
                ? byCurrent
                : 0m;
    }

    private static BjbWriteRow CreateFixedNode(string unitCode, string suffix, DefaultImportLevel2Item item)
    {
        // 与结构维护挂入口径一致：数量为 0 时按 1 写入，避免附加费用项数量全 0。
        var amount = item.Amount > 0 ? item.Amount : 1m;
        return new BjbWriteRow
        {
            Xbm = $"{unitCode}{suffix}",
            Xmc = BjbImportFieldLimits.Limit(item.Name, BjbImportFieldLimits.XMc),
            Xggxh = BjbImportFieldLimits.Limit(item.Ggxh, BjbImportFieldLimits.XGgxh),
            Xdw = BjbImportFieldLimits.Limit(item.DefaultUnit, BjbImportFieldLimits.XDw),
            Xsccj = string.Empty,
            Xdj = 0m,
            Xsl = amount,
            XbjDj = 0m,
            XbjbBj = 0m,
            XbjbDj = 0m,
            Xlx = item.Xlx
        };
    }

    private sealed record WzdhComponentMatch(string Code, string CabCode, string CabName, string Name, string Spec);

    /// <summary>
    /// 在本报价单内按 x_wzdh（含 NormalizeSpec 兜底）查找所有元件行。
    /// 口径与 GetProjectComponentUsage 一致。
    /// </summary>
    private async Task<List<WzdhComponentMatch>> FindComponentRowsByWzdhAsync(string quotationNo, string targetWzdh)
    {
        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Wzdh = (x.x_wzdh ?? string.Empty).Trim(),
                Lx = x.x_lx
            })
            .ToListAsync();

        var cabinetNames = rows
            .Where(x => x.Code.Length == 4 && x.Code != "9999")
            .GroupBy(x => x.Code)
            .ToDictionary(g => g.Key, g => string.IsNullOrWhiteSpace(g.First().Name) ? g.Key : g.First().Name);

        return rows
            .Where(x => x.Lx == 11
                        && x.Code.Length == 12
                        && x.Code.Substring(4, 4) == "0001")
            .Select(x => new
            {
                x.Code,
                x.Name,
                x.Spec,
                EffectiveWzdh = string.IsNullOrWhiteSpace(x.Wzdh) ? SpecNormalizer.Normalize(x.Spec) : x.Wzdh,
                CabCode = x.Code[..4]
            })
            .Where(x => string.Equals(x.EffectiveWzdh, targetWzdh, StringComparison.OrdinalIgnoreCase))
            .Select(x => new WzdhComponentMatch(
                x.Code,
                x.CabCode,
                cabinetNames.TryGetValue(x.CabCode, out var cabName) ? cabName : x.CabCode,
                x.Name,
                x.Spec))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<List<WzdhComponentMatch>> FindComponentRowsByCodesAsync(string quotationNo, IReadOnlyList<string> codes)
    {
        if (codes.Count == 0)
            return new List<WzdhComponentMatch>();

        var codeSet = new HashSet<string>(codes, StringComparer.Ordinal);
        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Lx = x.x_lx
            })
            .ToListAsync();

        var cabinetNames = rows
            .Where(x => x.Code.Length == 4 && x.Code != "9999")
            .GroupBy(x => x.Code)
            .ToDictionary(g => g.Key, g => string.IsNullOrWhiteSpace(g.First().Name) ? g.Key : g.First().Name);

        return rows
            .Where(x => x.Lx == 11
                        && x.Code.Length == 12
                        && x.Code.Substring(4, 4) == "0001"
                        && codeSet.Contains(x.Code))
            .Select(x => new WzdhComponentMatch(
                x.Code,
                x.Code[..4],
                cabinetNames.TryGetValue(x.Code[..4], out var cabName) ? cabName : x.Code[..4],
                x.Name,
                x.Spec))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();
    }

    private static bool IsFillSummaryComponent(string code, string name, int? lx)
    {
        // 与 GetProjectComponentSummary 一致：12 位、中间 0001、排除同步壳体尺寸 L3；不以 x_lx 再过滤
        _ = lx;
        var trimmed = (code ?? string.Empty).Trim();
        return trimmed.Length == 12
               && trimmed.Substring(4, 4) == "0001"
               && !BjbKtlxHelper.IsSyncedHousingBodyName(name);
    }

    /// <summary>柜内器件元件：12 位、本柜前缀、中间码 0001。</summary>
    private static bool IsCabinetDeviceComponent(string code, string cabinetCode)
    {
        var c = (code ?? string.Empty).Trim();
        var cab = (cabinetCode ?? string.Empty).Trim();
        return c.Length == 12
               && cab.Length > 0
               && c.StartsWith(cab, StringComparison.Ordinal)
               && c.Substring(4, 4) == "0001";
    }

    /// <summary>
    /// 柜内元件显示序：普通元件在前，同步壳体尺寸行（[柜]+单元名 等）置底；
    /// 组内再按 名称 → 去掉「(客)」的型号 → 编码。
    /// </summary>
    private static List<T> OrderCabinetDeviceComponents<T>(
        IEnumerable<T> rows,
        Func<T, string> nameSelector,
        Func<T, string> specSelector,
        Func<T, string> codeSelector)
        => rows
            .OrderBy(x => BjbKtlxHelper.IsSyncedHousingBodyName(nameSelector(x)) ? 1 : 0)
            .ThenBy(x => nameSelector(x) ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(x => CustomerProvidedSpecMarker.RemovePrefix(specSelector(x)), StringComparer.Ordinal)
            .ThenBy(x => codeSelector(x) ?? string.Empty, StringComparer.Ordinal)
            .ToList();

    /// <summary>采购标志：仅 0 为不采购（客户提供），其余（含空）视为 1。</summary>
    private static int NormalizeCgf(int? value) => value == 0 ? 0 : 1;

    private async Task<List<WzdhComponentMatch>> FindFillSummaryGroupRowsAsync(
        string quotationNo,
        string name,
        string spec,
        decimal floatRate,
        decimal quotePrice)
    {
        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                QuotePrice = x.x_bj_dj ?? 0m,
                FloatRate = x.x_fdds ?? 0m,
                Lx = x.x_lx
            })
            .ToListAsync();

        var cabinetNames = rows
            .Where(x => x.Code.Length == 4 && x.Code != "0" && x.Code != "9999")
            .GroupBy(x => x.Code)
            .ToDictionary(g => g.Key, g => string.IsNullOrWhiteSpace(g.First().Name) ? g.Key : g.First().Name);

        return rows
            .Where(x => IsFillSummaryComponent(x.Code, x.Name, x.Lx)
                        && string.Equals(x.Name, name, StringComparison.Ordinal)
                        && string.Equals(x.Spec, spec, StringComparison.Ordinal)
                        && x.FloatRate == floatRate
                        && x.QuotePrice == quotePrice)
            .Select(x => new WzdhComponentMatch(
                x.Code,
                x.Code[..4],
                cabinetNames.TryGetValue(x.Code[..4], out var cabName) ? cabName : x.Code[..4],
                x.Name,
                x.Spec))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<List<WzdhComponentMatch>> FindFillSummarySpecRowsAsync(
        string quotationNo,
        string oldSpec,
        string? nameFilter,
        bool emptyNameOnly = false)
    {
        var filter = (nameFilter ?? string.Empty).Trim();
        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Lx = x.x_lx
            })
            .ToListAsync();

        var cabinetNames = rows
            .Where(x => x.Code.Length == 4 && x.Code != "0" && x.Code != "9999")
            .GroupBy(x => x.Code)
            .ToDictionary(g => g.Key, g => string.IsNullOrWhiteSpace(g.First().Name) ? g.Key : g.First().Name);

        return rows
            .Where(x => IsFillSummaryComponent(x.Code, x.Name, x.Lx)
                        && string.Equals(x.Spec, oldSpec, StringComparison.Ordinal)
                        && (emptyNameOnly
                            ? string.IsNullOrEmpty(x.Name)
                            : string.IsNullOrEmpty(filter) || string.Equals(x.Name, filter, StringComparison.Ordinal)))
            .Select(x => new WzdhComponentMatch(
                x.Code,
                x.Code[..4],
                cabinetNames.TryGetValue(x.Code[..4], out var cabName) ? cabName : x.Code[..4],
                x.Name,
                x.Spec))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<List<WzdhComponentMatch>> FindFillSummaryNameSpecRowsAsync(
        string quotationNo,
        string name,
        string spec,
        int xcgf)
    {
        var cgf = NormalizeCgf(xcgf);
        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Cgf = x.x_cgf,
                Lx = x.x_lx
            })
            .ToListAsync();

        var cabinetNames = rows
            .Where(x => x.Code.Length == 4 && x.Code != "0" && x.Code != "9999")
            .GroupBy(x => x.Code)
            .ToDictionary(g => g.Key, g => string.IsNullOrWhiteSpace(g.First().Name) ? g.Key : g.First().Name);

        return rows
            .Where(x => IsFillSummaryComponent(x.Code, x.Name, x.Lx)
                        && string.Equals(x.Name, name, StringComparison.Ordinal)
                        && string.Equals(x.Spec, spec, StringComparison.Ordinal)
                        && NormalizeCgf(x.Cgf) == cgf)
            .Select(x => new WzdhComponentMatch(
                x.Code,
                x.Code[..4],
                cabinetNames.TryGetValue(x.Code[..4], out var cabName) ? cabName : x.Code[..4],
                x.Name,
                x.Spec))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();
    }

    private async Task<List<WzdhComponentMatch>> FindFillSummaryByCodesAsync(
        string quotationNo,
        IReadOnlyList<string> codes)
    {
        var codeSet = codes
            .Select(c => (c ?? string.Empty).Trim())
            .Where(c => c.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
        if (codeSet.Count == 0)
            return [];

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == quotationNo)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Lx = x.x_lx
            })
            .ToListAsync();

        var cabinetNames = rows
            .Where(x => x.Code.Length == 4 && x.Code != "0" && x.Code != "9999")
            .GroupBy(x => x.Code)
            .ToDictionary(g => g.Key, g => string.IsNullOrWhiteSpace(g.First().Name) ? g.Key : g.First().Name);

        return rows
            .Where(x => codeSet.Contains(x.Code) && IsFillSummaryComponent(x.Code, x.Name, x.Lx))
            .Select(x => new WzdhComponentMatch(
                x.Code,
                x.Code[..4],
                cabinetNames.TryGetValue(x.Code[..4], out var cabName) ? cabName : x.Code[..4],
                x.Name,
                x.Spec))
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();
    }

    private static string BuildSummaryMatchKey(IEnumerable<string> codes)
    {
        return $"codes:{string.Join(",", codes.Select(x => NormalizeKeyPart(x)).Where(x => !string.IsNullOrWhiteSpace(x)).OrderBy(x => x))}";
    }

    private static SummaryMatchKey? ParseSummaryMatchKey(string? matchKey)
    {
        var raw = (matchKey ?? string.Empty).Trim();
        if (raw.StartsWith("codes:", StringComparison.OrdinalIgnoreCase))
        {
            var codes = raw["codes:".Length..]
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(NormalizeKeyPart)
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return new SummaryMatchKey
            {
                Codes = codes
            };
        }

        var parts = raw.Split("||");
        if (parts.Length != 6)
        {
            return null;
        }

        if (!decimal.TryParse(parts[3], NumberStyles.Number, CultureInfo.InvariantCulture, out var price))
        {
            return null;
        }

        if (!decimal.TryParse(parts[4], NumberStyles.Number, CultureInfo.InvariantCulture, out var floatRate))
        {
            return null;
        }

        return new SummaryMatchKey
        {
            Name = parts[0],
            Spec = parts[1],
            Unit = parts[2],
            Price = price,
            FloatRate = floatRate,
            Vendor = parts[5]
        };
    }

    private static SummaryMatchKey? BuildSummaryMatchKeyFromLegacyItem(QuotationProjectSummaryUpdateItem item)
    {
        var name = NormalizeKeyPart(item.Name);
        var spec = NormalizeKeyPart(item.Spec);
        var unit = NormalizeKeyPart(item.OldUnit);
        var vendor = NormalizeKeyPart(item.OldVendor);

        if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(spec))
        {
            return null;
        }

        return new SummaryMatchKey
        {
            Name = name,
            Spec = spec,
            Unit = unit,
            Price = item.OldPrice,
            FloatRate = item.OldFloatRate,
            Vendor = vendor
        };
    }

    private static string NormalizeKeyPart(string? value)
    {
        return (value ?? string.Empty).Trim();
    }

﻿    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(QuotationEditViewModel model)
    {
        ModelState.Remove(nameof(QuotationEditViewModel.CreatedAt));
        var loginUser = HttpContext.Session.GetLoginUser();
        var userName = (loginUser?.UserName ?? string.Empty).Trim();

        async Task<IActionResult> ReturnEditViewAsync()
        {
            ViewData["Title"] = "编辑报价单";
            ViewData["BreadcrumbTitle"] = "编辑报价单";
            await PopulateRenameFabhFlagsAsync(model, userName);
            return View(model);
        }

        if (!ModelState.IsValid)
            return await ReturnEditViewAsync();

        if (string.IsNullOrWhiteSpace(model.CustomerName) || string.IsNullOrWhiteSpace(model.CustomerAlias))
        {
            ModelState.AddModelError(string.Empty, "请先通过关键字搜索并选择客户");
            return await ReturnEditViewAsync();
        }

        var before = await _quotationService.GetByQuotationNoAsync(model.QuotationNo);
        if (before == null)
        {
            TempData["ErrorMessage"] = "报价单不存在";
            return RedirectToAction(nameof(Index));
        }

        var dto = ToEditDto(model, before);
        var (success, message) = await _quotationService.UpdateAsync(dto, userName);
        await WriteQuotationAuditAsync(
            "UpdateQuotation",
            dto.QuotationNo,
            success,
            success ? null : message,
            before,
            afterDto: dto);

        if (!success)
        {
            ModelState.AddModelError(string.Empty, message);
            return await ReturnEditViewAsync();
        }

        TempData["SuccessMessage"] = message;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RenameQuotationNo(string id, string newQuotationNo)
    {
        var loginUser = HttpContext.Session.GetLoginUser();
        var userName = (loginUser?.UserName ?? string.Empty).Trim();
        var oldFabh = (id ?? string.Empty).Trim();
        var newFabh = (newQuotationNo ?? string.Empty).Trim();
        var before = await _quotationService.GetByQuotationNoAsync(oldFabh);

        var result = await _quotationService.RenameFabhAsync(oldFabh, newFabh, userName);

        await WriteQuotationAuditAsync(
            "RenameFabh",
            oldFabh,
            result.Success,
            result.Success ? null : result.Message,
            before,
            result.NewFabh,
            result.AffectedRows,
            newFabh);

        if (!result.Success)
        {
            TempData["ErrorMessage"] = result.Message;
            return RedirectToAction(nameof(Edit), new { id = oldFabh });
        }

        TempData["SuccessMessage"] = $"{result.Message}：{oldFabh} → {result.NewFabh}。请更新书签或收藏链接。";
        return RedirectToAction(nameof(Edit), new { id = result.NewFabh });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(string id)
    {
        var loginUser = HttpContext.Session.GetLoginUser();
        var quotationNo = (id ?? string.Empty).Trim();
        var before = await _quotationService.GetByQuotationNoAsync(quotationNo);
        var (success, message) = await _quotationService.DeleteAsync(id, loginUser?.UserName ?? string.Empty);
        await WriteQuotationAuditAsync(
            "DeleteQuotation",
            quotationNo,
            success,
            success ? null : message,
            before);

        TempData[success ? "SuccessMessage" : "ErrorMessage"] = success ? $"报价单 {quotationNo} 已删除" : message;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// 浅拷贝报价单（BJFAT + BJB），生成新编号；不含汇总/合同/采购。
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Clone(QuotationCloneRequest request)
    {
        var loginUser = HttpContext.Session.GetLoginUser();
        var userName = (loginUser?.UserName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(userName))
        {
            TempData["ErrorMessage"] = "登录已失效，请重新登录后再试";
            return RedirectToAction(nameof(Index));
        }

        if (request == null || string.IsNullOrWhiteSpace(request.SourceFabh))
        {
            TempData["ErrorMessage"] = "源报价单编号不能为空";
            return RedirectToAction(nameof(Index));
        }

        var sourceFabh = request.SourceFabh.Trim();
        var sourceBefore = await _quotationService.GetByQuotationNoAsync(sourceFabh);

        try
        {
            var (success, message, newFabh) = await _quotationService.CloneAsync(
                request.SourceFabh,
                request.NewFabh ?? string.Empty,
                request.NewName,
                request.CustomerNo,
                request.Remark,
                userName);

            var afterDto = success && !string.IsNullOrWhiteSpace(newFabh)
                ? await _quotationService.GetByQuotationNoAsync(newFabh)
                : null;
            await WriteQuotationAuditAsync(
                "CloneQuotation",
                sourceFabh,
                success,
                success ? null : message,
                sourceBefore,
                newFabh: success ? newFabh : null,
                afterDto: afterDto);

            TempData[success ? "SuccessMessage" : "ErrorMessage"] = message;
            if (success && !string.IsNullOrWhiteSpace(newFabh))
            {
                return RedirectToAction(nameof(Details), new { id = newFabh });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "复制报价单失败。source={Source}, new={New}, user={User}",
                request.SourceFabh, request.NewFabh, userName);
            await WriteQuotationAuditEntryAsync(
                "CloneQuotation",
                sourceFabh,
                false,
                ex.Message,
                sourceBefore == null ? null : BuildQuotationAuditPayload(sourceBefore),
                new
                {
                    attemptedNewFabh = (request.NewFabh ?? string.Empty).Trim(),
                    newName = request.NewName,
                    customerNo = request.CustomerNo,
                    remark = request.Remark
                });
            TempData["ErrorMessage"] = $"复制报价单失败：{ex.Message}";
        }

        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public IActionResult MergeExcel()
    {
        ViewData["Title"] = "Excel合并";
        ViewData["BreadcrumbTitle"] = "Excel合并";
        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MergeExcelFile(IFormFile? file, [FromForm] int startSeqNo = 0)
    {
        if (file == null || file.Length <= 0)
            return Json(new { success = false, message = "请选择 Excel 文件" });

        var fileName = file.FileName;
        var ext = Path.GetExtension(fileName);
        if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase))
        {
            return Json(new { success = false, message = "仅支持 .xls / .xlsx 文件" });
        }

        try
        {
            await using var stream = file.OpenReadStream();
            using var workbook = WorkbookFactory.Create(stream);
            var sheet = workbook.NumberOfSheets > 0 ? workbook.GetSheetAt(0) : null;
            if (sheet == null)
            {
                await WriteMergeExcelAuditAsync(
                    "MergeExcelFile",
                    fileName,
                    false,
                    "Excel 中没有可读取的工作表",
                    new { fileName, startSeqNo });
                return Json(new { success = false, message = "Excel 中没有可读取的工作表" });
            }

            // 使用 Excel 文件名（去除扩展名）作为单元号
            var unitName = Path.GetFileNameWithoutExtension(fileName) ?? "未知";
            var formatter = new DataFormatter();
            var evaluator = workbook.GetCreationHelper().CreateFormulaEvaluator();

            var headerRow = sheet.GetRow(sheet.FirstRowNum);
            if (headerRow == null)
            {
                await WriteMergeExcelAuditAsync(
                    "MergeExcelFile",
                    fileName,
                    false,
                    "Excel 标题行无效",
                    new { fileName, startSeqNo, unitName });
                return Json(new { success = false, message = "Excel 标题行无效" });
            }

            var colNameIndex = -1;
            var colSpecIndex = -1;
            var colQtyIndex = -1;
            var colVendorIndex = -1;
            var colRemarkIndex = -1;

            for (var c = 0; c < headerRow.LastCellNum; c++)
            {
                var headerCell = headerRow.GetCell(c, MissingCellPolicy.RETURN_BLANK_AS_NULL);
                if (headerCell == null) continue;
                var headerText = formatter.FormatCellValue(headerCell, evaluator).Trim();
                switch (headerText)
                {
                    case "名称":
                        colNameIndex = c;
                        break;
                    case "型号规格":
                        colSpecIndex = c;
                        break;
                    case "数量":
                        colQtyIndex = c;
                        break;
                    case "厂商":
                    case "生产厂家":
                        colVendorIndex = c;
                        break;
                    case "备注":
                        colRemarkIndex = c;
                        break;
                }
            }

            // 必须包含全部 5 个字段，否则忽略该文件
            if (colNameIndex < 0 || colSpecIndex < 0 || colQtyIndex < 0 || colVendorIndex < 0 || colRemarkIndex < 0)
            {
                const string ignoredMessage = "Excel 缺少必需列（名称/型号规格/数量/厂商/备注），已忽略";
                await WriteMergeExcelAuditAsync(
                    "MergeExcelFile",
                    fileName,
                    false,
                    ignoredMessage,
                    new { fileName, startSeqNo, unitName, ignored = true });
                return Json(new
                {
                    success = false,
                    ignored = true,
                    message = ignoredMessage
                });
            }

            var rows = new List<List<string>>();
            var seqNo = startSeqNo;
            var dataStartRow = sheet.FirstRowNum + 1;

            seqNo++;
            rows.Add(new List<string>
            {
                seqNo.ToString(),
                unitName,
                string.Empty,
                string.Empty,
                "0.0",
                "1",
                string.Empty,
                "0.0",
                string.Empty
            });

            for (var r = dataStartRow; r <= sheet.LastRowNum; r++)
            {
                var row = sheet.GetRow(r);
                if (row == null) continue;

                var name = colNameIndex >= 0
                    ? formatter.FormatCellValue(row.GetCell(colNameIndex), evaluator).Trim()
                    : string.Empty;
                var spec = colSpecIndex >= 0
                    ? formatter.FormatCellValue(row.GetCell(colSpecIndex), evaluator).Trim()
                    : string.Empty;
                var qty = colQtyIndex >= 0
                    ? formatter.FormatCellValue(row.GetCell(colQtyIndex), evaluator).Trim()
                    : string.Empty;
                var vendor = colVendorIndex >= 0
                    ? formatter.FormatCellValue(row.GetCell(colVendorIndex), evaluator).Trim()
                    : string.Empty;
                var remark = colRemarkIndex >= 0
                    ? formatter.FormatCellValue(row.GetCell(colRemarkIndex), evaluator).Trim()
                    : string.Empty;

                if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(spec) && string.IsNullOrWhiteSpace(qty))
                    continue;

                seqNo++;
                var qtyValue = decimal.TryParse(qty, NumberStyles.Number, CultureInfo.InvariantCulture, out var q)
                    ? q
                    : (decimal.TryParse(qty, NumberStyles.Number, CultureInfo.CurrentCulture, out var q2) ? q2 : 1m);

                rows.Add(new List<string>
                {
                    seqNo.ToString(),
                    string.Empty,
                    name,
                    spec,
                    "0.0",
                    qtyValue.ToString(CultureInfo.InvariantCulture),
                    vendor,
                    "0.0",
                    remark
                });

                if (rows.Count >= 5000)
                    break;
            }

            var reachedLimit = rows.Count >= 5000;
            await WriteMergeExcelAuditAsync(
                "MergeExcelFile",
                fileName,
                true,
                null,
                new
                {
                    fileName,
                    unitName,
                    startSeqNo,
                    rowCount = rows.Count,
                    lastSeqNo = seqNo,
                    reachedLimit
                });

            return Json(new
            {
                success = true,
                rows,
                rowCount = rows.Count,
                lastSeqNo = seqNo,
                reachedLimit
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "读取合并Excel失败。FileName={FileName}", fileName);
            await WriteMergeExcelAuditAsync(
                "MergeExcelFile",
                fileName,
                false,
                ex.Message,
                new { fileName, startSeqNo });
            return Json(new { success = false, message = $"Excel 读取失败：{ex.Message}" });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> GetSheetCount(IFormFile? file)
    {
        if (file == null || file.Length <= 0)
            return Json(new { success = false, message = "文件无法读取" });

        var ext = Path.GetExtension(file.FileName);
        if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase))
        {
            return Json(new { success = false, message = "仅支持 .xls / .xlsx 文件" });
        }

        try
        {
            await using var stream = file.OpenReadStream();
            using var workbook = WorkbookFactory.Create(stream);

            var sheetCount = workbook.NumberOfSheets;
            var sheetNames = new List<string>(sheetCount);
            for (var i = 0; i < sheetCount; i++)
            {
                sheetNames.Add(workbook.GetSheetName(i));
            }

            await Task.CompletedTask;

            return Json(new { success = true, sheetCount, sheetNames });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "读取Sheet信息失败。FileName={FileName}", file.FileName);
            return Json(new { success = false, message = "文件无法读取" });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MergeExcelMultiSheet(IFormFile? file, [FromForm] int startSeqNo = 0)
    {
        if (file == null || file.Length <= 0)
            return Json(new { success = false, message = "文件无法读取或不包含任何 Sheet" });

        var ext = Path.GetExtension(file.FileName);
        if (!string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase))
        {
            return Json(new { success = false, message = "仅支持 .xls / .xlsx 文件" });
        }

        try
        {
            await using var stream = file.OpenReadStream();
            using var workbook = WorkbookFactory.Create(stream);

            var totalSheets = workbook.NumberOfSheets;
            if (totalSheets == 0)
            {
                await WriteMergeExcelAuditAsync(
                    "MergeExcelMultiSheet",
                    file.FileName,
                    false,
                    "文件无法读取或不包含任何 Sheet",
                    new { fileName = file.FileName, startSeqNo });
                return Json(new { success = false, message = "文件无法读取或不包含任何 Sheet" });
            }

            var rows = new List<List<string>>();
            var seqNo = startSeqNo;
            var importedSheets = 0;
            var ignoredSheets = 0;
            var ignoredSheetNames = new List<string>();
            var ignoredSheetReasons = new List<string>();
            var reachedLimit = false;
            var usedUnitCodes = new HashSet<string>(StringComparer.Ordinal);
            var allSheetNames = new List<string>();

            // 收集所有 Sheet 原始名称（用于单元号冲突检测）
            for (var s = 0; s < totalSheets; s++)
                allSheetNames.Add(workbook.GetSheetName(s));

            // 按 Sheet 索引升序遍历
            for (var i = 0; i < totalSheets; i++)
            {
                var sheet = workbook.GetSheetAt(i);
                if (sheet == null)
                {
                    ignoredSheets++;
                    ignoredSheetNames.Add(workbook.GetSheetName(i));
                    ignoredSheetReasons.Add("Sheet 为空");
                    continue;
                }

                // 2.2 - 表头列映射与 Sheet 有效性检测
                var headerRow = sheet.GetRow(0);
                if (headerRow == null)
                {
                    ignoredSheets++;
                    ignoredSheetNames.Add(sheet.SheetName);
                    ignoredSheetReasons.Add("无表头行");
                    continue;
                }

                int colName = -1, colSpec = -1, colQty = -1, colVendor = -1, colRemark = -1;
                for (var c = headerRow.FirstCellNum; c < headerRow.LastCellNum; c++)
                {
                    var cell = headerRow.GetCell(c);
                    if (cell == null) continue;
                    var cellValue = cell.ToString()?.Trim() ?? string.Empty;

                    if (cellValue == "名称") colName = c;
                    else if (cellValue == "型号规格" || cellValue == "规格型号" || cellValue == "规格" || cellValue == "型号") colSpec = c;
                    else if (cellValue == "数量") colQty = c;
                    else if (cellValue == "厂商" || cellValue == "生产厂家") colVendor = c;
                    else if (cellValue == "备注") colRemark = c;
                }

                if (colName < 0 || colSpec < 0 || colQty < 0 || colVendor < 0 || colRemark < 0)
                {
                    ignoredSheets++;
                    ignoredSheetNames.Add(sheet.SheetName);
                    var missing = new List<string>();
                    if (colName < 0) missing.Add("名称");
                    if (colSpec < 0) missing.Add("型号规格");
                    if (colQty < 0) missing.Add("数量");
                    if (colVendor < 0) missing.Add("厂商");
                    if (colRemark < 0) missing.Add("备注");
                    ignoredSheetReasons.Add($"缺少列：{string.Join("、", missing)}");
                    continue;
                }
                // 2.3 - 单元号唯一性生成
                var sheetName = sheet.SheetName;
                string unitCode;
                if (!usedUnitCodes.Contains(sheetName))
                {
                    unitCode = sheetName;
                }
                else
                {
                    var n = 2;
                    while (true)
                    {
                        var candidate = sheetName + "_" + n;
                        if (!usedUnitCodes.Contains(candidate)
                            && !allSheetNames.Any(name => string.Equals(name, candidate, StringComparison.OrdinalIgnoreCase)))
                        {
                            unitCode = candidate;
                            break;
                        }
                        n++;
                    }
                }
                usedUnitCodes.Add(unitCode);

                // 2.4 - 数据行解析与合并行生成

                // 插入 UnitHeaderRow
                seqNo++;
                rows.Add(new List<string> { seqNo.ToString(), unitCode, "", "", "", "1", "", "", "" });

                if (rows.Count >= 5000)
                {
                    reachedLimit = true;
                    break;
                }

                // 从第 2 行开始逐行读取数据
                var consecutiveEmptyRows = 0;
                var sheetFullyProcessed = true;

                for (var rowIdx = 1; rowIdx <= sheet.LastRowNum; rowIdx++)
                {
                    var dataRow = sheet.GetRow(rowIdx);

                    var nameValue = dataRow?.GetCell(colName)?.ToString()?.Trim() ?? "";
                    var specValue = dataRow?.GetCell(colSpec)?.ToString()?.Trim() ?? "";
                    var qtyValue = dataRow?.GetCell(colQty)?.ToString()?.Trim() ?? "";

                    // 判断三列是否同时为空
                    if (string.IsNullOrEmpty(nameValue) && string.IsNullOrEmpty(specValue) && string.IsNullOrEmpty(qtyValue))
                    {
                        consecutiveEmptyRows++;
                        if (consecutiveEmptyRows >= 5)
                            break; // 连续 5 行空行，停止当前 Sheet
                        continue;
                    }

                    // 有效行：重置空行计数
                    consecutiveEmptyRows = 0;

                    var vendorValue = dataRow?.GetCell(colVendor)?.ToString()?.Trim() ?? "";
                    var remarkValue = dataRow?.GetCell(colRemark)?.ToString()?.Trim() ?? "";

                    seqNo++;
                    rows.Add(new List<string>
                    {
                        seqNo.ToString(),
                        "",
                        nameValue,
                        specValue,
                        "0.0",
                        qtyValue,
                        vendorValue,
                        "0.0",
                        remarkValue
                    });

                    if (rows.Count >= 5000)
                    {
                        reachedLimit = true;
                        sheetFullyProcessed = false;
                        break;
                    }
                }

                if (reachedLimit)
                {
                    if (!sheetFullyProcessed)
                    {
                        // 当前 Sheet 未完整处理，不计入 importedSheets
                    }
                    break;
                }

                importedSheets++;
            }

            await Task.CompletedTask;

            await WriteMergeExcelAuditAsync(
                "MergeExcelMultiSheet",
                file.FileName,
                true,
                null,
                new
                {
                    fileName = file.FileName,
                    startSeqNo,
                    rowCount = rows.Count,
                    lastSeqNo = seqNo,
                    reachedLimit,
                    totalSheets,
                    importedSheets,
                    ignoredSheets,
                    ignoredSheetNames,
                    ignoredSheetReasons
                });

            return Json(new
            {
                success = true,
                rows,
                rowCount = rows.Count,
                lastSeqNo = seqNo,
                reachedLimit,
                totalSheets,
                importedSheets,
                ignoredSheets,
                ignoredSheetNames,
                ignoredSheetReasons
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "多Sheet合并解析失败。FileName={FileName}", file.FileName);
            await WriteMergeExcelAuditAsync(
                "MergeExcelMultiSheet",
                file.FileName,
                false,
                ex.Message,
                new { fileName = file.FileName, startSeqNo });
            return Json(new { success = false, message = "Excel 解析失败，请检查文件格式" });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExportMergedExcel([FromBody] MergedExcelExportRequest? request)
    {
        if (request == null || request.Rows.Count == 0)
            return BadRequest(new { success = false, message = "没有可导出的数据" });

        var workbook = new XSSFWorkbook();
        var sheet = workbook.CreateSheet("合并元件表");
        var headers = new[] { "序号", "单元号", "名称", "规格", "单价", "数量", "生产厂家", "总价", "备注" };

        var headerRow = sheet.CreateRow(0);
        for (var c = 0; c < headers.Length; c++)
        {
            headerRow.CreateCell(c).SetCellValue(headers[c]);
        }

        var rows = request.Rows;
        for (var r = 0; r < rows.Count; r++)
        {
            var row = sheet.CreateRow(r + 1);
            var cols = rows[r] ?? [];
            for (var c = 0; c < headers.Length; c++)
            {
                var value = c < cols.Count ? (cols[c] ?? string.Empty) : string.Empty;
                row.CreateCell(c).SetCellValue(value);
            }
        }

        for (var c = 0; c < headers.Length; c++)
        {
            sheet.AutoSizeColumn(c);
        }

        using var ms = new MemoryStream();
        workbook.Write(ms, leaveOpen: true);
        ms.Position = 0;

        var fileName = $"合并元件表_{DateTime.Now:yyyyMMddHHmmss}.xlsx";

        // 统计单元号数量（用于审计记录）
        var unitCount = rows.Count(row => row != null && row.Count > 1 && !string.IsNullOrWhiteSpace(row[1]));

        // 写入审计日志
        var loginUser = HttpContext.Session.GetLoginUser();
        await _auditLogService.WriteAsync(new()
        {
            ActionType = "ExportMergedExcel",
            Module = "Quotation",
            EntityName = "MergedExcel",
            EntityId = fileName,
            UserName = loginUser?.UserName ?? string.Empty,
            DisplayName = loginUser?.DisplayName ?? string.Empty,
            RoleName = loginUser?.RoleName ?? string.Empty,
            ClientIp = HttpContext.Connection.RemoteIpAddress?.ToString(),
            UserAgent = Request.Headers.UserAgent.ToString(),
            IsSuccess = true,
            AfterData = JsonSerializer.Serialize(new
            {
                fileName,
                rowCount = rows.Count,
                unitCount
            })
        });

        return File(
            ms.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            fileName);
    }

    private static QuotationDto ToDto(QuotationEditViewModel model)
    {
        return new QuotationDto
        {
            QuotationNo = model.QuotationNo,
            CreatedAt = model.CreatedAt,
            QuotationName = model.QuotationName ?? string.Empty,
            PlanModelNo = model.PlanModelNo,
            Quoter = model.Quoter ?? string.Empty,
            Remark = model.Remark ?? string.Empty,
            CustomerNo = model.CustomerNo ?? string.Empty,
            ContactId = model.ContactId,
            PlanType = model.PlanType,
            CurrentStatus = model.CurrentStatus
        };
    }

    private static QuotationDto ToEditDto(QuotationEditViewModel model, QuotationDto before)
    {
        return new QuotationDto
        {
            QuotationNo = model.QuotationNo,
            CreatedAt = before.CreatedAt,
            QuotationName = model.QuotationName ?? string.Empty,
            PlanModelNo = before.PlanModelNo,
            Quoter = before.Quoter,
            Remark = model.Remark ?? string.Empty,
            CustomerNo = model.CustomerNo ?? string.Empty,
            ContactId = model.ContactId,
            PlanType = before.PlanType,
            CurrentStatus = before.CurrentStatus
        };
    }

    private static QuotationDto ToCreateDto(QuotationEditViewModel model, string? loginUserName)
    {
        return new QuotationDto
        {
            QuotationNo = model.QuotationNo,
            CreatedAt = DateTime.Now,
            QuotationName = model.QuotationName ?? string.Empty,
            PlanModelNo = 0,
            Quoter = (loginUserName ?? string.Empty).Trim(),
            Remark = model.Remark ?? string.Empty,
            CustomerNo = model.CustomerNo ?? string.Empty,
            ContactId = model.ContactId,
            PlanType = 1,
            CurrentStatus = 1
        };
    }

    private async Task<QuotationEditViewModel> ToEditModelAsync(QuotationDto dto, string userName)
    {
        var model = new QuotationEditViewModel
        {
            QuotationNo = dto.QuotationNo,
            CreatedAt = dto.CreatedAt,
            QuotationName = dto.QuotationName,
            PlanModelNo = dto.PlanModelNo,
            Quoter = dto.Quoter,
            Remark = dto.Remark,
            CustomerNo = dto.CustomerNo,
            ContactId = dto.ContactId,
            PlanType = dto.PlanType,
            CurrentStatus = dto.CurrentStatus
        };

        if (!string.IsNullOrWhiteSpace(dto.CustomerNo))
        {
            var customerNo = dto.CustomerNo.Trim();
            var customer = await _db.KhylbCustomers
                .AsNoTracking()
                .Where(x => x.gsbh == customerNo)
                .Select(x => new
                {
                    CompanyName = (x.gsmc ?? string.Empty).Trim(),
                    Alias = (x.gsld ?? string.Empty).Trim()
                })
                .FirstOrDefaultAsync();

            if (customer != null)
            {
                model.CustomerName = customer.CompanyName;
                model.CustomerAlias = customer.Alias;
            }
        }

        await PopulateRenameFabhFlagsAsync(model, userName);
        return model;
    }

﻿    private async Task PopulateRenameFabhFlagsAsync(QuotationEditViewModel model, string userName)
    {
        var (canRename, message) = await _quotationService.CanRenameFabhAsync(model.QuotationNo, userName);
        model.CanRenameFabh = canRename;
        model.RenameFabhBlockedReason = canRename ? null : message;
    }

    private static object BuildQuotationAuditPayload(QuotationDto dto, string? attemptNewFabh = null)
    {
        return new
        {
            fabh = dto.QuotationNo,
            quotationName = dto.QuotationName,
            dqzt = dto.CurrentStatus,
            fasj = dto.CreatedAt,
            khbh = dto.CustomerNo,
            contactId = dto.ContactId,
            bjr = dto.Quoter,
            bz = dto.Remark,
            attemptNewFabh
        };
    }

    private Task WriteMergeExcelAuditAsync(
        string actionType,
        string entityId,
        bool success,
        string? errorMessage,
        object? afterData)
    {
        return WriteQuotationAuditEntryAsync(
            actionType,
            string.IsNullOrWhiteSpace(entityId) ? "MergedExcel" : entityId.Trim(),
            success,
            errorMessage,
            null,
            afterData,
            entityName: "MergedExcel");
    }

    private async Task WriteQuotationAuditEntryAsync(
        string actionType,
        string entityId,
        bool success,
        string? errorMessage = null,
        object? beforeData = null,
        object? afterData = null,
        string entityName = "BJFAT")
    {
        var loginUser = HttpContext.Session.GetLoginUser();
        await _auditLogService.WriteAsync(new AuditLogEntry
        {
            ActionType = actionType,
            Module = "Quotation",
            EntityName = entityName,
            EntityId = entityId.Trim(),
            UserName = loginUser?.UserName ?? string.Empty,
            DisplayName = loginUser?.DisplayName,
            RoleName = loginUser?.RoleName,
            ClientIp = HttpContext.Connection.RemoteIpAddress?.ToString(),
            UserAgent = Request.Headers.UserAgent.ToString(),
            IsSuccess = success,
            ErrorMessage = errorMessage,
            BeforeData = beforeData == null ? null : JsonSerializer.Serialize(beforeData),
            AfterData = afterData == null ? null : JsonSerializer.Serialize(afterData)
        });
    }

    private async Task WriteQuotationAuditAsync(
        string actionType,
        string entityId,
        bool success,
        string? errorMessage,
        QuotationDto? before,
        string? newFabh = null,
        IReadOnlyDictionary<string, int>? affectedRows = null,
        string? attemptedNewFabh = null,
        QuotationDto? afterDto = null)
    {
        object? beforePayload = before == null
            ? null
            : BuildQuotationAuditPayload(before, attemptedNewFabh);
        object? afterPayload = success && !string.IsNullOrWhiteSpace(newFabh)
            ? new { fabh = newFabh, affectedRows }
            : afterDto == null
                ? null
                : BuildQuotationAuditPayload(afterDto);

        await WriteQuotationAuditEntryAsync(
            actionType,
            entityId,
            success,
            errorMessage,
            beforePayload,
            afterPayload);
    }

}

public class QuotationCloneRequest
{
    [Required(ErrorMessage = "源报价单编号不能为空")]
    [StringLength(20)]
    public string SourceFabh { get; set; } = string.Empty;

    [Required(ErrorMessage = "请输入新报价单编号")]
    [StringLength(20, ErrorMessage = "新编号最多 20 个字符")]
    public string NewFabh { get; set; } = string.Empty;

    [StringLength(50, ErrorMessage = "名称最多 50 个字符")]
    public string? NewName { get; set; }

    [StringLength(10)]
    public string? CustomerNo { get; set; }

    [StringLength(50)]
    public string? Remark { get; set; }
}

public class QuotationListViewModel
{
    public string? Keyword { get; set; }
    public bool IncludeHistory { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 30;
    public int TotalCount { get; set; }
    public int TotalPages { get; set; } = 1;
    public List<QuotationDto> Items { get; set; } = [];

    public static string GetStatusText(int status)
    {
        return status switch
        {
            0 => "草稿",
            1 => "(无内容)",
            10 => "已成立",
            _ => status.ToString()
        };
    }
}

public class QuotationEditViewModel
{
    [Required(ErrorMessage = "请输入报价单编号")]
    [StringLength(20, ErrorMessage = "报价单编号最多 20 个字符")]
    [Display(Name = "报价单编号")]
    public string QuotationNo { get; set; } = string.Empty;

    [DataType(DataType.Date)]
    [Display(Name = "创建时间")]
    public DateTime? CreatedAt { get; set; }

    [Required(ErrorMessage = "请输入报价单名称")]
    [StringLength(50, ErrorMessage = "报价单名称最多 50 个字符")]
    [Display(Name = "报价单名称")]
    public string? QuotationName { get; set; }

    [Display(Name = "方案模型编号")]
    public decimal? PlanModelNo { get; set; }

    [StringLength(10, ErrorMessage = "报价人最多 10 个字符")]
    [Display(Name = "报价人")]
    public string? Quoter { get; set; }

    [StringLength(50, ErrorMessage = "备注最多 50 个字符")]
    [Display(Name = "备注")]
    public string? Remark { get; set; }

    [Required(ErrorMessage = "请选择客户")]
    [StringLength(10, ErrorMessage = "客户编号最多 10 个字符")]
    [Display(Name = "客户编号")]
    public string? CustomerNo { get; set; }

    [StringLength(50, ErrorMessage = "客户名称最多 50 个字符")]
    [Display(Name = "客户名称")]
    public string? CustomerName { get; set; }

    [StringLength(10, ErrorMessage = "别名最多 10 个字符")]
    [Display(Name = "别名")]
    public string? CustomerAlias { get; set; }

    [Display(Name = "联系人")]
    public int? ContactId { get; set; }

    [Display(Name = "方案类型")]
    public decimal PlanType { get; set; }

    [Display(Name = "当前状态")]
    public int CurrentStatus { get; set; }

    public bool CanRenameFabh { get; set; }

    public string? RenameFabhBlockedReason { get; set; }
}

public static class PriceSection
{
    public const string ImportComponents = "import";
    public const string FillPrice = "fill";
}

public class QuotationExcelSaveRequest
{
    public string QuotationNo { get; set; } = string.Empty;
    public List<List<string?>> Rows { get; set; } = [];
}

public class QuotationPlanSaveRequest
{
    public string Fabh { get; set; } = string.Empty;
    public List<List<string?>> TableJson { get; set; } = [];
    public List<string?> TreeNodeNames { get; set; } = [];

    /// <summary>overwrite（默认）整单覆盖；append 追加到已有柜之后并续编柜码。</summary>
    [System.Text.Json.Serialization.JsonPropertyName("saveMode")]
    public string SaveMode { get; set; } = "overwrite";
}

public class AutoFillPriceRequest
{
    public string Fabh { get; set; } = string.Empty;
}

public class SyncPriceToHistoryRequest
{
    public string Fabh { get; set; } = string.Empty;

    /// <summary>存在超 50% 变价时须为 true，否则服务端拒绝写入。</summary>
    public bool ConfirmLargeChanges { get; set; }
}

public class QuotationProjectSummarySaveRequest
{
    public List<QuotationProjectSummaryUpdateItem> Items { get; set; } = [];
}

public class QuotationProjectSummaryUpdateItem
{
    public string MatchKey { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Spec { get; set; } = string.Empty;
    public string OldUnit { get; set; } = string.Empty;
    public decimal OldPrice { get; set; }
    public decimal OldFloatRate { get; set; }
    public string OldVendor { get; set; } = string.Empty;
    public string NewUnit { get; set; } = string.Empty;
    public decimal NewPrice { get; set; }
    public decimal NewFloatRate { get; set; }
    public string NewVendor { get; set; } = string.Empty;
}

public class MergedExcelExportRequest
{
    public List<List<string?>> Rows { get; set; } = [];
}

internal class BjbWriteRow
{
    public string Xbm { get; set; } = string.Empty;
    public string Xmc { get; set; } = string.Empty;
    public string Xggxh { get; set; } = string.Empty;
    public string Xdw { get; set; } = string.Empty;
    public string Xsccj { get; set; } = string.Empty;
    public string Xwzdh { get; set; } = string.Empty;
    public string Xbz { get; set; } = string.Empty;
    public decimal Xdj { get; set; }
    public decimal Xsl { get; set; }
    public decimal Xfdds { get; set; }
    public decimal XbjDj { get; set; }
    public decimal XbjbBj { get; set; }
    public decimal XbjbDj { get; set; }
    public int Xlx { get; set; }
    /// <summary>柜体类型；仅 Level 1 写入推断值，L2/L3 为 null。</summary>
    public int? Xktlx { get; set; }
}

internal class SourceUnitBlock
{
    public int SplitCount { get; set; } = 1;
    public List<ComponentSourceRow> Components { get; set; } = [];
}

internal class ComponentSourceRow
{
    public string Name { get; set; } = string.Empty;
    public string Spec { get; set; } = string.Empty;
    public string Vendor { get; set; } = string.Empty;
    public string Remark { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public decimal Qty { get; set; }
}

internal class SummaryMatchKey
{
    public List<string> Codes { get; set; } = [];
    public string Name { get; set; } = string.Empty;
    public string Spec { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public decimal FloatRate { get; set; }
    public string Vendor { get; set; } = string.Empty;
}

internal class CabinetReferenceBjKeyedRow
{
    public string? Code { get; set; }
    public decimal? RefBj { get; set; }
}

internal class AutoFillPriceRow
{
    public string Wzdh { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string Unit { get; set; } = string.Empty;
    public string Vendor { get; set; } = string.Empty;
}

internal class StdPriceHistoryDto
{
    public string Wzdh { get; set; } = string.Empty;
    public decimal LastPrice { get; set; }
    public decimal? AvgPrice { get; set; }
    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public int AvgCount { get; set; }
}

public class SaveLeafItemFieldsRequest
{
    public string QuotationNo { get; set; } = string.Empty;

    /// <summary>当前属性视图的 x_lx；为 13 时写壳体尺寸指纹到 x_wzdh。</summary>
    public int? AttributeXlx { get; set; }

    public List<LeafItemUpdateRow> Items { get; set; } = [];
}

public class AutoFillL2PriceRequest
{
    public string Fabh { get; set; } = string.Empty;
}

public class SyncHousingSpecRequest
{
    public string QuotationNo { get; set; } = string.Empty;
}

public class CalculatePackagingFeeRequest
{
    public string QuotationNo { get; set; } = string.Empty;

    /// <summary>FBT柜 / 仿威图柜</summary>
    public string? HousingType { get; set; }

    /// <summary>domestic / export</summary>
    public string? PackMode { get; set; }
}

public class LeafItemUpdateRow
{
    public string Code { get; set; } = string.Empty;
    public string? Spec { get; set; }
    public string? Unit { get; set; }
    public decimal Price { get; set; }
    public decimal Qty { get; set; }
    public decimal FloatRate { get; set; }
    public string? Vendor { get; set; }

    /// <summary>Level1 柜码（4 位）；与 UpdateKtlx 一起用于写 x_ktlx。</summary>
    public string? CabinetCode { get; set; }

    /// <summary>柜体类型 1–5；null 表示清空。</summary>
    public int? Ktlx { get; set; }

    /// <summary>为 true 时更新对应柜的 x_ktlx（允许 Ktlx=null 清空）。</summary>
    public bool UpdateKtlx { get; set; }
}

public class SaveCabinetComponentFieldsRequest
{
    public string QuotationNo { get; set; } = string.Empty;
    public List<CabinetComponentFieldRow> Items { get; set; } = [];
}

public class CabinetComponentFieldRow
{
    public string Code { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Spec { get; set; }
    public string? Unit { get; set; }
    public decimal Price { get; set; }
    public decimal Qty { get; set; }
    public decimal FloatRate { get; set; }
    public string? Vendor { get; set; }
    public string? Remark { get; set; }
}
