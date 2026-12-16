using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Core.Models.QuickQuote;
using PanelFlow.Core.Services;
using PanelFlow.Infrastructure.Services.QuickQuote;
using PanelFlow.Web.Extensions;
using PanelFlow.Web.Filters;
using PanelFlow.Web.Models;

namespace PanelFlow.Web.Controllers;

[RoleAuthorize(RoleNames.Admin, RoleNames.Quoter)]
[AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class QuickQuoteController(ILogger<QuickQuoteController> logger,
    IQuickQuoteDraftService? drafts = null, DraftStorageOptions? options = null) : Controller
{
    [HttpGet]
    public IActionResult Index() => options == null ? NotFound() :
        View(new QuickQuotePage(options.MaxFiles, options.MaxBatchBytes, options.MaxFileBytes));

    [HttpGet]
    public Task<IActionResult> List(int offset = 0) =>
        Run((s, u, ct) => s.ListAsync(u, Math.Max(0, offset), ct));

    [HttpGet]
    public Task<IActionResult> Snapshot(long draftId) => Run((s, u, ct) => s.GetAsync(u, draftId, ct));

    [HttpGet]
    public Task<IActionResult> Rows(long draftId, long sheetId, int afterRow = 0) =>
        Run((s, u, ct) => s.RowsAsync(u, draftId, sheetId, Math.Max(0, afterRow), ct));

    [HttpPost]
    public Task<IActionResult> Create([FromBody] QuickQuoteCreate input) => Run((s, u, ct) =>
    {
        if (input.Files == null || input.Files.Any(f => f == null || string.IsNullOrWhiteSpace(f.RelativePath)))
            throw new ValidationException("请选择有效的 Excel 文件。");
        return s.CreateAsync(u, input.RequestId, input.Files, ct);
    });

    // 单份原件直接流式传输，保留旧菜单的全局 multipart 上限。
    [HttpPost, RequestSizeLimit(32L * 1024 * 1024)]
    [Consumes("application/octet-stream")]
    public Task<IActionResult> Process([FromQuery] QuickQuoteFileChange input) =>
        Run((s, u, ct) => s.ProcessAsync(u, input.Revision(), input.FileId,
            input.ReuseOriginal ? null : Request.Body, ct));

    [HttpPost]
    public Task<IActionResult> Replace([FromBody] QuickQuoteFileChange input) => Run((s, u, ct) =>
        s.ReplaceAsync(u, input.Revision(), input.FileId, input.ByteLength, input.ReuseOriginal, ct));

    [HttpPost]
    public Task<IActionResult> ExcludeFile([FromBody] QuickQuoteFileChange input) => Run((s, u, ct) =>
        s.ExcludeFailedFileAsync(u, input.Revision(), input.FileId, input.Reason ?? "", ct));

    [HttpPost]
    public Task<IActionResult> Move([FromBody] QuickQuoteMove input) => Run((s, u, ct) =>
        s.MoveRowsAsync(u, input.Revision(), input.Target?.Revision(), input.SourceRowIds, input.GroupName, ct));

    [HttpPost]
    public Task<IActionResult> AddUnit([FromBody] QuickQuoteNewUnit input) => Run((s, u, ct) =>
        s.AddUnitAsync(u, input.Revision(), input.GroupId, input.Name, ct));

    [HttpPost]
    public Task<IActionResult> Units([FromBody] QuickQuoteReview<DraftUnitEdit> input) =>
        Run((s, u, ct) => s.ReviewUnitsAsync(u, input.Revision(), Checked(input.Edits), ct));

    [HttpPost]
    public Task<IActionResult> Review([FromBody] QuickQuoteReview<DraftRowEdit> input) =>
        Run((s, u, ct) => s.ReviewRowsAsync(u, input.Revision(), Checked(input.Edits), ct));

    [HttpPost]
    public Task<IActionResult> Confirm([FromBody] QuickQuoteChange input) =>
        Run((s, u, ct) => s.ConfirmAsync(u, input.Revision(), ct));

    [HttpPost]
    public Task<IActionResult> Reopen([FromBody] QuickQuoteReopen input) => Run((s, u, ct) =>
        s.ReopenAsync(u, input.Revision(), input.Step, input.Reason, ct));

    private static T[] Checked<T>(T[]? edits) where T : class
    {
        if (edits == null || edits.Any(e => e == null ||
            e is DraftRowEdit r && r.Allocations?.Any(a => a == null) == true))
            throw new ValidationException("请检查核对记录是否完整。");
        return edits;
    }

    private async Task<IActionResult> Run<T>(Func<IQuickQuoteDraftService, LoginUser, CancellationToken, Task<T>> action)
    {
        if (drafts == null) return NotFound();
        if (HttpContext.Session.GetLoginUser() is not { } user) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest(new { message = "请检查必填项、数值格式及文本长度。" });
        try
        {
            return Json(await action(drafts, user, HttpContext.RequestAborted));
        }
        catch (DraftConflictException e) { return Conflict(new { message = e.Message }); }
        catch (UnauthorizedAccessException) { return StatusCode(403, new { message = "无权操作该草稿。" }); }
        catch (ValidationException e) { return BadRequest(new { message = e.Message }); }
        catch (DraftRuleException e) { return BadRequest(new { message = e.Message }); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "快速报价 {Action} 失败", RouteData.Values["action"]);
            return StatusCode(500, new { message = "草稿服务暂不可用，请刷新核对保存状态或联系管理员。" });
        }
    }
}
