using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Core.Models.QuickQuote;
using PanelFlow.Core.Services;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Entities.QuickQuote;

namespace PanelFlow.Infrastructure.Services.QuickQuote;

public sealed record DraftStorageOptions(string PrivateRoot, int MaxFiles = 200,
    long MaxBatchBytes = 512L * 1024 * 1024, int MaxFileBytes = 32 * 1024 * 1024, int LeaseMinutes = 10);

public sealed partial class QuickQuoteDraftService(
    IDbContextFactory<QuickQuoteDbContext> factory, IPermissionService permissions,
    IBomWorkbookScanner scanner, DraftStorageOptions storage, TimeProvider clock) : IQuickQuoteDraftService
{
    // 保持即时返回值与 SQL Server datetime2(3) 回读精度一致。
    private DateTime Now => DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds()).UtcDateTime;
    private static string Json(object value) => JsonSerializer.Serialize(value);
    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
    private static void Validate(object input) =>
        Validator.ValidateObject(input, new ValidationContext(input), validateAllProperties: true);

    private string Owner(LoginUser user)
    {
        if (string.IsNullOrWhiteSpace(user.UserName) || user.UserName.Length > 100 ||
            user.RoleName is not (RoleNames.Quoter or RoleNames.Admin) ||
            !permissions.HasAccess(user.RoleName, "Quotation", "Index"))
            throw new UnauthorizedAccessException("无快速报价权限。");
        return user.UserName.Trim();
    }

    private static DraftSummary Summary(QqHeader h) => new(new(h.DraftId, Convert.ToBase64String(h.RowVer)),
        h.DraftNo, h.DraftName, h.State, h.CurrentStep, h.ContentVersion, DateTime.SpecifyKind(h.UpdatedAt, DateTimeKind.Utc));

    private static IQueryable<QqHeader> Owned(QuickQuoteDbContext db, string owner) =>
        db.Drafts.Where(d => d.State != "Deleted" && db.Batches.Any(b => b.BatchId == d.BatchId && b.Owner == owner));

    private static IQueryable<QqSheet> CurrentSheets(QuickQuoteDbContext db, long batchId) =>
        db.Sheets.Where(s => s.BatchId == batchId && db.Files.Any(f => f.FileId == s.FileId &&
            f.IsCurrent && f.Disposition == "Include"));

    private static IQueryable<QqSourceRow> CurrentSources(QuickQuoteDbContext db, long batchId) =>
        from r in db.Sources
        join s in CurrentSheets(db, batchId) on r.SheetId equals s.SheetId
        select r;

    private static IQueryable<QqDecision> CurrentDecisions(QuickQuoteDbContext db, QqHeader h) =>
        from d in db.Decisions
        join r in CurrentSources(db, h.BatchId) on d.SourceRowId equals r.SourceRowId
        where d.DraftId == h.DraftId
        select d;

    private static IQueryable<QqCabinet> ActiveUnits(QuickQuoteDbContext db, QqHeader h) =>
        db.Cabinets.Where(c => c.DraftId == h.DraftId && c.ReviewState != "Retired");

    private void Record(QuickQuoteDbContext db, QqHeader h, string actor, string action, object changes,
        string? reason = null, Guid? run = null, string result = "Success")
    {
        db.Logs.Add(new QqLog
        {
            BatchId = h.BatchId, DraftId = h.DraftId, Actor = actor, Action = action,
            Step = h.CurrentStep, ContentVersion = h.ContentVersion, RunId = run ?? Guid.NewGuid(),
            OccurredAt = Now, ChangesJson = Json(changes), Reason = reason, Result = result
        });
    }

    private void Step(QqHeader h, byte step, string status, object progress, bool invalidate = false)
    {
        h.CurrentStep = step;
        h.UpdatedAt = Now;
        h.StepStateJson = Json(new
        {
            Version = 1, Current = step, Status = status, Progress = progress, h.UpdatedAt,
            Steps = Enumerable.Range(1, 6).Select(i => i < step ? "Complete" : i == step ? status :
                invalidate ? "Invalidated" : "NotStarted")
        });
    }

    public async Task<DraftSummary> CreateAsync(LoginUser user, Guid requestId, IReadOnlyList<DraftSelection> manifest,
        CancellationToken ct = default)
    {
        var owner = Owner(user);
        var files = manifest.Where(m => BomWorkbookScanner.IsCandidate(m.RelativePath))
            .Select(m => m with { RelativePath = m.RelativePath.Replace('\\', '/') }).ToArray();
        if (requestId == Guid.Empty || files.Length == 0 || files.Length > storage.MaxFiles ||
            files.Select(m => m.SelectionKey).Distinct().Count() != files.Length)
            throw new ValidationException("请选择有效 Excel 清单，每个选择项须有独立标识。");
        foreach (var m in files)
        {
            Validate(m);
            if (m.SelectionKey == Guid.Empty || m.RelativePath.Contains(':') ||
                m.RelativePath.Split('/').Any(p => p is "" or "." or ".." || p.Length > 255) ||
                m.ByteLength > storage.MaxFileBytes)
                throw new ValidationException("文件路径、选择项标识或大小不符合要求。");
        }
        if (files.Sum(f => f.ByteLength) > storage.MaxBatchBytes)
            throw new ValidationException("批次超过允许的文件总大小。");
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var number = $"QQ{requestId:N}";
        var prior = await db.Batches.FromSqlInterpolated(
            $"SELECT * FROM dbo.QQ_BATCH WITH (UPDLOCK,HOLDLOCK) WHERE BatchNo={number}").SingleOrDefaultAsync(ct);
        if (prior != null)
        {
            if (prior.Owner != owner) throw new UnauthorizedAccessException();
            var previous = await db.Files.Where(f => f.BatchId == prior.BatchId && f.FileVersion == 1)
                .Select(f => new DraftSelection(f.SelectionKey, f.RelativePath, f.ByteLength)).ToArrayAsync(ct);
            if (!previous.OrderBy(x => x.SelectionKey).SequenceEqual(files.OrderBy(x => x.SelectionKey)))
                throw new DraftConflictException();
            var existing = await db.Drafts.Where(h => h.BatchId == prior.BatchId).OrderBy(h => h.DraftId).FirstAsync(ct);
            await tx.CommitAsync(ct);
            return Summary(existing);
        }
        var batch = new QqBatch { Owner = owner, BatchNo = number, CreatedAt = Now, UpdatedAt = Now, SelectedCount = files.Length };
        db.Batches.Add(batch);
        await db.SaveChangesAsync(ct);
        var draft = new QqHeader
        {
            BatchId = batch.BatchId, DraftName = Path.GetFileNameWithoutExtension(files[0].RelativePath), CreatedAt = Now
        };
        Step(draft, 1, "Pending", new { Total = files.Length, Stored = 0 });
        db.Drafts.Add(draft);
        db.Files.AddRange(files.Select(m => new QqFile
        {
            BatchId = batch.BatchId, SelectionKey = m.SelectionKey, ByteLength = m.ByteLength,
            RelativePath = m.RelativePath, OriginalName = Path.GetFileName(m.RelativePath)
        }));
        await db.SaveChangesAsync(ct);
        Record(db, draft, owner, "Create", new { batch.SelectedCount, draft.DraftNo });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Summary(draft);
    }

    // 所有变更均按批次、草稿顺序加锁。解析和上传在事务外；发布结果另查 RunId。
    private async Task<DraftSummary> WriteAsync(LoginUser user, DraftRevision revision,
        Func<QuickQuoteDbContext, QqBatch, QqHeader, Task> change, CancellationToken ct, bool publishing = false)
    {
        var owner = Owner(user);
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var batch = await db.Batches.FromSqlInterpolated($"""
            SELECT b.* FROM dbo.QQ_BATCH b WITH (UPDLOCK,HOLDLOCK)
            WHERE b.Owner={owner} AND EXISTS (SELECT 1 FROM dbo.QQ_HEADER h
            WHERE h.DraftId={revision.DraftId} AND h.BatchId=b.BatchId)
            """).SingleOrDefaultAsync(ct) ?? throw new UnauthorizedAccessException();
        var draft = await db.Drafts.SingleAsync(d => d.DraftId == revision.DraftId && d.BatchId == batch.BatchId, ct);
        if (draft.State is "Promoted" or "Deleted" || batch.State == "Closed" ||
            !publishing && revision.RowVersion != Convert.ToBase64String(draft.RowVer))
            throw new DraftConflictException();
        await change(db, batch, draft);
        batch.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Summary(draft);
    }

    private static async Task<List<DraftSummary>> SummariesAsync(IQueryable<QqHeader> query, CancellationToken ct)
    {
        var drafts = await query.AsNoTracking()
            .Select(h => new QqHeader { DraftId = h.DraftId, DraftName = h.DraftName, DraftNo = h.DraftNo,
                RowVer = h.RowVer, UpdatedAt = h.UpdatedAt, CurrentStep = h.CurrentStep,
                ContentVersion = h.ContentVersion, State = h.State }).ToListAsync(ct);
        return drafts.ConvertAll(Summary);
    }

    public async Task<List<DraftSummary>> ListAsync(LoginUser user, int offset = 0, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await SummariesAsync(Owned(db, Owner(user)).OrderByDescending(d => d.UpdatedAt)
            .ThenByDescending(d => d.DraftId).Skip(offset).Take(50), ct);
    }

    public async Task<DraftSnapshot> GetAsync(LoginUser user, long draftId, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var h = await Owned(db, Owner(user)).AsNoTracking().SingleOrDefaultAsync(d => d.DraftId == draftId, ct)
            ?? throw new UnauthorizedAccessException();
        var batch = await db.Batches.Where(b => b.BatchId == h.BatchId)
            .Select(b => new { b.ComparisonsJson, b.State }).SingleAsync(ct);
        var canReplace = await CanReplaceAsync(db, h, batch.State, ct);
        var siblings = await SummariesAsync(db.Drafts.Where(d => d.BatchId == h.BatchId &&
            d.DraftId != draftId && d.State != "Deleted").OrderBy(d => d.DraftId), ct);
        var files = await db.Files.Where(f => f.BatchId == h.BatchId && f.IsCurrent).OrderBy(f => f.FileId)
            .Select(f => new DraftFileInfo(f.FileId, f.SelectionKey, f.FileVersion, f.RelativePath,
                f.ParseState, f.Error, f.SheetCount,
                f.LeaseUntil.HasValue ? DateTime.SpecifyKind(f.LeaseUntil.Value, DateTimeKind.Utc) : null,
                f.StorageKey != null, f.Disposition, f.Reason,
                f.ByteLength, f.LayoutHint)).ToListAsync(ct);
        var groups = await db.Groups.Where(g => g.DraftId == draftId).OrderBy(g => g.GroupId)
            .Select(g => new DraftGroupInfo(g.GroupId, g.DisplayName, g.OriginalPath)).ToListAsync(ct);

        // 分别按源行和分配聚合，避免一行分摊多柜时重复计行。无本稿源行的页仍保留。
        var sources = CurrentSources(db, h.BatchId);
        var rowCounts = from d in db.Decisions
                        join r in sources on d.SourceRowId equals r.SourceRowId
                        where d.DraftId == draftId
                        group d by r.SheetId into g
                        select new
                        {
                            SheetId = g.Key, Rows = g.Count(),
                            Pending = g.Count(d => d.ReviewState == "Pending"),
                            Included = g.Count(d => d.ReviewState != "Pending" && d.Disposition == "Include"),
                            Excluded = g.Count(d => d.ReviewState != "Pending" && d.Disposition == "Exclude"),
                            NonDetail = g.Count(d => d.ReviewState != "Pending" && d.Disposition == "NonDetail")
                        };
        var allocations = from d in db.Details
                          join r in sources on d.SourceRowId equals r.SourceRowId
                          where d.DraftId == draftId
                          select new { r.SheetId, d.CabinetId, d.ReviewState, d.Unit, d.PurchaseFlag, d.Quantity };
        var bySheet = allocations.GroupBy(a => a.SheetId).Select(g => new { SheetId = g.Key, Count = g.Count() });
        var sheets = await (from s in CurrentSheets(db, h.BatchId)
                            join rows in rowCounts on s.SheetId equals rows.SheetId into counts
                            from n in counts.DefaultIfEmpty()
                            join a in bySheet on s.SheetId equals a.SheetId into details
                            from d in details.DefaultIfEmpty()
                            orderby s.FileId, s.SheetNo
                            select new DraftSheetInfo(s.SheetId, s.FileId, s.SheetNo, s.OriginalName, s.NonEmptyCount,
                                s.Role, s.MappingJson, s.HintsJson, s.Visibility, (int?)n.Rows ?? 0, (int?)n.Pending ?? 0,
                                (int?)n.Included ?? 0, (int?)n.Excluded ?? 0, (int?)n.NonDetail ?? 0, (int?)d.Count ?? 0))
            .ToListAsync(ct);
        var byUnit = allocations.GroupBy(a => a.CabinetId).Select(g => new { CabinetId = g.Key, Count = g.Count() });
        var units = await (from c in ActiveUnits(db, h)
                           join a in byUnit on c.CabinetId equals a.CabinetId into details
                           from d in details.DefaultIfEmpty()
                           orderby c.SortOrder, c.CabinetId
                           select new DraftUnit(c.CabinetId, c.GroupId, c.OriginalCode, c.ConfirmedName, c.Ktlx,
                               c.SupplyScope, c.ScopeNote, c.ReviewState, c.SourceSheetId, (int?)d.Count ?? 0))
            .ToListAsync(ct);
        var totals = await allocations.Where(a => a.ReviewState == "Confirmed")
            .GroupBy(a => new { a.Unit, a.PurchaseFlag }).OrderBy(g => g.Key.Unit).ThenBy(g => g.Key.PurchaseFlag)
            .Select(g => new DraftQuantityTotal(g.Key.Unit, g.Key.PurchaseFlag, g.Sum(a => a.Quantity), g.Count()))
            .ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new(Summary(h), h.StepStateJson, batch.ComparisonsJson, files, sheets, units,
            sheets.Sum(s => s.PendingRows), groups, siblings, canReplace, totals);
    }

    public async Task<List<DraftRowInfo>> RowsAsync(LoginUser user, long draftId, long sheetId, int afterRow = 0,
        CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var h = await Owned(db, Owner(user)).SingleOrDefaultAsync(d => d.DraftId == draftId, ct)
            ?? throw new UnauthorizedAccessException();
        var rows = await (from d in db.Decisions
                          join r in CurrentSources(db, h.BatchId) on d.SourceRowId equals r.SourceRowId
                          where d.DraftId == draftId && r.SheetId == sheetId && r.ExcelRowNo > afterRow
                          orderby r.ExcelRowNo
                          select new { r.SourceRowId, r.ExcelRowNo, r.CellsJson, d.RecognizedJson, d.CorrectedJson,
                              d.Disposition, d.ReviewState, d.Reason, r.IsHidden, d.GroupId }).Take(200).ToListAsync(ct);
        var ids = rows.Select(r => r.SourceRowId).ToList();
        var details = await db.Details.Where(d => d.DraftId == draftId && ids.Contains(d.SourceRowId))
            .Select(d => new { d.SourceRowId, d.CabinetId, d.Quantity }).ToListAsync(ct);
        var lookup = details.ToLookup(d => d.SourceRowId, d => new DraftAllocation(d.CabinetId, d.Quantity));
        await tx.CommitAsync(ct);
        return rows.ConvertAll(r => new DraftRowInfo(r.SourceRowId, r.ExcelRowNo, r.CellsJson, r.RecognizedJson,
            r.CorrectedJson, r.Disposition, r.ReviewState, r.Reason, lookup[r.SourceRowId].ToList(), r.IsHidden, r.GroupId));
    }
}
