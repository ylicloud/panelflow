using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using PanelFlow.Core.Models;
using PanelFlow.Core.Models.QuickQuote;
using PanelFlow.Core.Services.QuickQuote;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Entities.QuickQuote;

namespace PanelFlow.Infrastructure.Services.QuickQuote;

public sealed partial class QuickQuoteDraftService
{
    private string OriginalPath(string key)
    {
        if (!Path.IsPathFullyQualified(storage.PrivateRoot) || !Guid.TryParseExact(key, "N", out _))
            throw new InvalidOperationException("未正确配置私有原件目录。");
        return Path.Combine(storage.PrivateRoot, key);
    }

    private async Task<byte[]> StoreAsync(string key, Stream source, long length, CancellationToken ct)
    {
        var path = OriginalPath(key);
        Directory.CreateDirectory(storage.PrivateRoot);
        var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        try
        {
            await using var owned = output;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                if (output.Length + read > length || output.Length + read > storage.MaxFileBytes)
                    throw new InvalidDataException("超过清单声明大小。");
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            if (output.Length != length) throw new InvalidDataException("上传未完成。");
            return hash.GetHashAndReset();
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    private static async Task<QqFile> CurrentFile(QuickQuoteDbContext db, QqBatch batch, long id, CancellationToken ct) =>
        await db.Files.SingleOrDefaultAsync(f => f.BatchId == batch.BatchId && f.FileId == id && f.IsCurrent, ct)
            ?? throw new DraftConflictException();

    public Task<DraftSummary> ExcludeFailedFileAsync(LoginUser user, DraftRevision revision, long fileId, string reason,
        CancellationToken ct = default) => WriteAsync(user, revision, async (db, batch, h) =>
    {
        var file = await CurrentFile(db, batch, fileId, ct);
        if (file.ParseState != "Failed" || file.Disposition != "Pending" || h.CurrentStep > 2 ||
            string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
            throw new ValidationException("只能明确说明原因后移出失败的文件。");
        file.Disposition = "Exclude";
        file.Reason = reason.Trim();
        h.ContentVersion++;
        batch.ManifestVersion++;
        Record(db, h, batch.Owner, "ExcludeFailed", new { fileId, file.Error }, reason);
        await db.SaveChangesAsync(ct);
        await RefreshAsync(db, batch, h, ct);
    }, ct);

    public async Task<DraftSummary> ProcessAsync(LoginUser user, DraftRevision revision, long fileId,
        Stream? upload, CancellationToken ct = default)
    {
        var run = Guid.NewGuid();
        QqFile? claimed = null;
        var acquired = await WriteAsync(user, revision, async (db, batch, h) =>
        {
            var f = await CurrentFile(db, batch, fileId, ct);
            if (f.ParseState == "Complete") return;
            if (h.State != "Editing" || h.CurrentStep > 2 || f.Disposition == "Exclude" ||
                f.ParseState == "Running" && f.LeaseUntil > Now) throw new DraftConflictException();
            if ((upload == null) != (f.StorageKey != null))
                throw new DraftRuleException("已有原件请直接恢复；更换文件需先建立新版本。");
            f.RunId = run;
            f.LeaseUntil = Now.AddMinutes(storage.LeaseMinutes);
            f.ParseState = "Running";
            f.Error = null;
            batch.State = "Scanning";
            Step(h, f.StorageKey == null ? (byte)1 : (byte)2, "Running", new { fileId, run });
            Record(db, h, batch.Owner, "Claim", new { fileId, f.LeaseUntil }, run: run);
            claimed = f;
        }, ct);
        if (claimed == null) return acquired;
        var file = claimed;

        async Task<DraftSummary> Publish(Func<QuickQuoteDbContext, QqBatch, QqHeader, QqFile, Task> apply,
            CancellationToken token) => await WriteAsync(user, acquired.Revision, async (db, batch, h) =>
        {
            var target = await CurrentFile(db, batch, fileId, token);
            if (target.RunId != run || target.ParseState != "Running" || h.State != "Editing" || h.CurrentStep > 2)
                throw new DraftConflictException();
            await apply(db, batch, h, target);
        }, token, publishing: true);

        try
        {
            var key = file.StorageKey ?? run.ToString("N");
            var digest = file.Sha256;
            if (upload != null)
            {
                digest = await StoreAsync(key, upload, file.ByteLength, ct);
                try
                {
                    await Publish(async (db, batch, h, target) =>
                    {
                        target.StorageKey = key;
                        target.StoredAt = Now;
                        target.UploadState = "Stored";
                        target.Sha256 = digest;
                        await db.SaveChangesAsync(ct);
                        await RefreshAsync(db, batch, h, ct);
                    }, ct);
                }
                catch (DraftConflictException)
                {
                    // 此次上传已失去租约，未关联到任何文件版本；只清理本次创建的随机对象。
                    File.Delete(OriginalPath(key));
                    throw;
                }
            }
            var scan = scanner.Scan(file.RelativePath, () => File.OpenRead(OriginalPath(key)), ct);
            if (scan.Status != BomScanStatus.Complete)
                return await Failed(scan.Reason ?? "工作簿未完整读取。", scan.SheetCount);
            if (digest == null || scan.Sha256 != Convert.ToHexString(digest) || scan.ByteLength != file.ByteLength)
                return await Failed("原件指纹或大小发生变化，请核对后替换文件。", null);
            var detected = BomWorkbookDetector.Detect(scan);
            return await Publish(async (db, batch, h, target) =>
            {
                await SaveScanAsync(db, h, target, scan.Workbook!, detected, ct);
                target.ParseState = "Complete";
                target.Disposition = "Include";
                target.LeaseUntil = null;
                target.SheetCount = scan.SheetCount;
                target.ParserVersion = "M1-M2-v1";
                target.LayoutHint = detected.Sheets.Any(s => s.Units.Length > 1) ? "MultiUnit" :
                    scan.Workbook!.NonEmptySheetCount > 1 ? "BySheet" :
                    detected.Sheets.Sum(s => s.Units.Length) == 1 ? "OneUnit" : "Unknown";
                h.ContentVersion++;
                await db.SaveChangesAsync(ct);
                Record(db, h, batch.Owner, "Publish", new { fileId, scan.SheetCount, scan.Workbook!.NonEmptyRowCount }, run: run);
                await RefreshAsync(db, batch, h, ct);
            }, ct);
        }
        catch (Exception ex) when (ex is not (DraftConflictException or OutOfMemoryException))
        {
            var result = await Failed($"处理未完成（{ex.GetType().Name}），可重试。", null);
            if (ex is OperationCanceledException) throw;
            return result;
        }

        Task<DraftSummary> Failed(string message, int? count) => Publish(async (db, batch, h, target) =>
        {
            if (target.StorageKey == null) target.UploadState = "Failed";
            target.ParseState = "Failed";
            target.LeaseUntil = null;
            target.Error = message;
            target.SheetCount = count;
            await db.SaveChangesAsync();
            await RefreshAsync(db, batch, h, CancellationToken.None);
            Record(db, h, batch.Owner, "Failure", new { fileId }, message, run, "Failed");
        }, CancellationToken.None);
    }

    private sealed record SheetHints(int Version, bool Uses1904Dates, BomMergedRange[] Merges, BomDetectedSheet Detection);

    private static async Task SaveScanAsync(QuickQuoteDbContext db, QqHeader h, QqFile file,
        BomWorkbook book, BomDetectedFile detected, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(file.RelativePath) ?? "";
        var group = await db.Groups.SingleOrDefaultAsync(g => g.DraftId == h.DraftId && g.OriginalPath == directory, ct);
        if (group == null)
        {
            group = new QqGroup { BatchId = h.BatchId, DraftId = h.DraftId, OriginalPath = directory,
                DisplayName = directory.Length == 0 ? "未分组" : Path.GetFileName(directory) };
            db.Groups.Add(group);
        }
        var sheets = book.Sheets.Zip(detected.Sheets, (src, page) => new QqSheet
        {
            BatchId = h.BatchId, FileId = file.FileId, SheetNo = src.SheetNo, OriginalName = src.Name,
            Visibility = src.Visibility.ToString(), Role = page.Role.ToString(), NonEmptyCount = src.Rows.Length,
            Disposition = src.Rows.IsEmpty ? "Exclude" : "Pending", Reason = src.Rows.IsEmpty ? "空白页" : null,
            ContentHash = Hash(Json(src.Rows)), MappingJson = Json(new { Version = 1, page.Mappings }),
            HintsJson = Json(new SheetHints(1, book.Uses1904Dates, [.. src.MergedRanges], page with { Rows = [] }))
        }).ToArray();
        db.Sheets.AddRange(sheets);
        await db.SaveChangesAsync(ct);
        var noDetails = sheets.Where((_, i) => detected.Sheets[i].DetailCount == 0).Select(s => s.SheetId).ToHashSet();
        var pairs = new List<(QqSourceRow Source, BomDetectedRow Row)>();
        var units = new Dictionary<(long Sheet, string Code), QqCabinet>();
        for (int i = 0; i < sheets.Length; i++)
        {
            var sheet = sheets[i];
            var page = detected.Sheets[i];
            foreach (var u in page.Units)
            {
                var cabinet = new QqCabinet
                {
                    BatchId = h.BatchId, DraftId = h.DraftId, GroupId = group.GroupId, SourceSheetId = sheet.SheetId,
                    OriginalCode = u.Code, Ktlx = u.Ktlx, EvidenceJson = Json(new { Version = 1, file.FileId, sheet.SheetNo, u.RowNumbers }),
                    SortOrder = units.Count + 1
                };
                db.Cabinets.Add(cabinet);
                units.Add((sheet.SheetId, u.Code.ToUpperInvariant()), cabinet);
            }
            foreach (var (row, suggestion) in book.Sheets[i].Rows.Zip(page.Rows))
            {
                if (row.RowNo != suggestion.RowNo) throw new InvalidDataException("原行坐标不一致。");
                var json = Json(new { Version = 1, row.Cells });
                var source = new QqSourceRow { BatchId = h.BatchId, SheetId = sheet.SheetId, ExcelRowNo = row.RowNo,
                    IsHidden = row.IsHidden, CellsJson = json, RowHash = Hash(json) };
                db.Sources.Add(source);
                pairs.Add((source, suggestion));
            }
        }
        if (sheets.Length != book.Sheets.Length || pairs.Count != book.NonEmptyRowCount)
            throw new InvalidDataException("源行清点不平。");
        await db.SaveChangesAsync(ct);
        foreach (var (source, row) in pairs)
        {
            var part = row.Component;
            var nonDetail = row.Role is BomRowRole.Header or BomRowRole.Note or BomRowRole.CabinetTitle;
            var decision = new QqDecision
            {
                BatchId = h.BatchId, DraftId = h.DraftId, GroupId = group.GroupId, SourceRowId = source.SourceRowId,
                Disposition = nonDetail ? "NonDetail" : "Pending", Reason = nonDetail ? row.Role.ToString() : null,
                RecognizedJson = Json(row), InputQty = part?.Quantity, Unit = part?.Unit?.Length <= 64 ? part.Unit : null,
                ReviewState = nonDetail && !noDetails.Contains(source.SheetId) ? "Rule" : "Pending"
            };
            db.Decisions.Add(decision);
            if (part is { Cabinet: not null, Quantity: > 0 } && part.Unit?.Length is not > 64 &&
                units.TryGetValue((source.SheetId, part.Cabinet.ToUpperInvariant()), out var unit))
            {
                var detail = new QqDetail { BatchId = h.BatchId, DraftId = h.DraftId, CabinetId = unit.CabinetId,
                    SourceRowId = source.SourceRowId, SortOrder = row.RowNo };
                Fill(detail, part, part.Quantity.Value, null);
                db.Details.Add(detail);
            }
        }
    }

    private static void Fill(QqDetail d, BomComponent part, decimal quantity, byte? purchase)
    {
        d.Name = part.Name;
        d.Spec = part.Spec;
        d.DeviceTag = part.Tag;
        d.Placement = part.Placement;
        d.Manufacturer = part.Manufacturer;
        d.Remark = part.Remark;
        d.Unit = part.Unit;
        d.Quantity = quantity;
        d.PurchaseFlag = purchase;
        d.ReviewState = purchase == null ? "Pending" : "Confirmed";
    }

    private async Task RefreshAsync(QuickQuoteDbContext db, QqBatch batch, QqHeader h, CancellationToken ct)
    {
        var files = await db.Files.Where(f => f.BatchId == batch.BatchId && f.IsCurrent).OrderBy(f => f.FileId).ToArrayAsync(ct);
        var done = files.Count(f => f.Disposition == "Include");
        var failed = files.Count(f => f.ParseState == "Failed" && f.Disposition == "Pending");
        if (files.Length != batch.SelectedCount || files.Any(f => f.Disposition == "Pending") || done == 0)
        {
            var stored = files.Count(f => f.StorageKey != null);
            var waitingUpload = files.Any(f => f.StorageKey == null && f.Disposition == "Pending");
            Step(h, waitingUpload ? (byte)1 : (byte)2,
                failed > 0 ? "Failed" : files.Any(f => f.ParseState == "Running") ? "Running" : "Pending",
                new { Stored = stored, Done = done, Failed = failed, Total = batch.SelectedCount });
            return;
        }

        // 仅最后一份发布时重建跨文件比较，不读取原始单元格，不重新解析成功工作簿。
        var sheets = await CurrentSheets(db, h.BatchId).OrderBy(s => s.SheetNo).ToArrayAsync(ct);
        var source = await (from d in CurrentDecisions(db, h)
                            join r in db.Sources on d.SourceRowId equals r.SourceRowId
                            orderby r.ExcelRowNo select new { r.SheetId, d.RecognizedJson }).ToListAsync(ct);
        var rows = source.ToLookup(r => r.SheetId, r => JsonSerializer.Deserialize<BomDetectedRow>(r.RecognizedJson)!);
        var pages = sheets.ToLookup(s => s.FileId, s =>
        {
            var page = JsonSerializer.Deserialize<SheetHints>(s.HintsJson)!.Detection;
            if (rows[s.SheetId].Count() != s.NonEmptyCount) throw new InvalidDataException("草稿源行不完整。");
            return page with { Rows = [.. rows[s.SheetId]] };
        });
        var comparison = BomBatchDetector.Compare([.. files.Where(f => f.Disposition == "Include")
            .Select(f => new BomDetectedFile(f.RelativePath, Convert.ToHexString(f.Sha256!), [.. pages[f.FileId]]))]);
        batch.ComparisonsJson = Json(new { Version = 1, comparison.Matches, comparison.ReviewGroups });
        batch.State = "Reviewing";
        Step(h, 3, "Pending", new { Files = done, Sheets = sheets.Length, Rows = source.Count, Matches = comparison.Matches.Length });
    }

    // 合报后已删除的分稿仍有历史关联，不能仅凭可见的同批草稿列表开放替换。
    private static async Task<bool> CanReplaceAsync(QuickQuoteDbContext db, QqHeader h, string batchState,
        CancellationToken ct) => h.State == "Editing" && batchState != "Closed" &&
        !await db.Drafts.AnyAsync(d => d.BatchId == h.BatchId && d.DraftId != h.DraftId, ct);

    public Task<DraftSummary> ReplaceAsync(LoginUser user, DraftRevision revision, long fileId, long byteLength,
        bool reuseOriginal, CancellationToken ct = default) => WriteAsync(user, revision, async (db, b, h) =>
    {
        var f = await CurrentFile(db, b, fileId, ct);
        if (!await CanReplaceAsync(db, h, b.State, ct) ||
            reuseOriginal && (f.StorageKey == null || f.ByteLength != byteLength)) throw new DraftConflictException();
        var other = await db.Files.Where(x => x.BatchId == b.BatchId && x.IsCurrent && x.FileId != fileId)
            .SumAsync(x => x.ByteLength, ct);
        if (byteLength <= 0 || byteLength > storage.MaxFileBytes || other + byteLength > storage.MaxBatchBytes)
            throw new ValidationException("文件大小超出限制。");
        var sheetIds = db.Sheets.Where(s => s.FileId == fileId).Select(s => s.SheetId);
        var oldUnits = ActiveUnits(db, h).Where(c => c.SourceSheetId != null && sheetIds.Contains(c.SourceSheetId.Value));
        if (await db.Details.AnyAsync(d => oldUnits.Any(c => c.CabinetId == d.CabinetId) &&
            db.Sources.Any(r => r.SourceRowId == d.SourceRowId && !sheetIds.Contains(r.SheetId)), ct))
            throw new DraftRuleException("其他文件的行仍分配在这些单元上，须先解除关联。");
        await oldUnits.ExecuteUpdateAsync(u => u.SetProperty(c => c.ReviewState, "Retired"), ct);
        f.IsCurrent = false;
        f.LeaseUntil = null;
        if (f.ParseState == "Running") f.ParseState = "Failed";
        await db.SaveChangesAsync(ct);
        db.Files.Add(new QqFile
        {
            BatchId = b.BatchId, SelectionKey = f.SelectionKey, FileVersion = f.FileVersion + 1,
            RelativePath = f.RelativePath, OriginalName = f.OriginalName, ByteLength = byteLength,
            StorageKey = reuseOriginal ? f.StorageKey : null, Sha256 = reuseOriginal ? f.Sha256 : null,
            StoredAt = reuseOriginal ? f.StoredAt : null, UploadState = reuseOriginal ? "Stored" : "Pending"
        });
        b.ManifestVersion++;
        b.ComparisonsJson = null;
        b.State = "Scanning";
        h.ContentVersion++;
        Step(h, reuseOriginal ? (byte)2 : (byte)1, "Pending", new { fileId, reuseOriginal }, true);
        Record(db, h, b.Owner, "Replace", new { fileId, f.FileVersion, reuseOriginal });
    }, ct);
}
