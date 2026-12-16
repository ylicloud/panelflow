using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NPOI.XSSF.UserModel;
using PanelFlow.Core.Models;
using PanelFlow.Core.Models.QuickQuote;
using PanelFlow.Core.Services;
using PanelFlow.Infrastructure.Services;
using PanelFlow.Infrastructure.Services.QuickQuote;

internal static class DraftChecks
{
    private static readonly LoginUser User = new() { UserName = "测试员", RoleName = RoleNames.Quoter };

    public static async Task RunAsync(LocalFactory factory, string root)
    {
        QuickQuoteDraftService Service() => new(factory, new PermissionService(), new BomWorkbookScanner(new()),
            new DraftStorageOptions(root), TimeProvider.System);
        var service = Service();
        var content = Sample();
        var request = Guid.NewGuid();
        DraftSelection[] manifest = [new(Guid.NewGuid(), "组/柜.xlsx", content.Length),
            new(Guid.NewGuid(), "组/副本.xlsx", content.Length), new(Guid.NewGuid(), "忽略.pdf", 1)];
        var created = await service.CreateAsync(User, request, manifest);
        var id = created.Revision.DraftId;
        var replay = await service.CreateAsync(User, request, manifest);
        Check(created == replay && created.DraftNo.StartsWith("KS") && created.CurrentStep == 1, "重复建单");
        var stranger = new LoginUser { UserName = "他人", RoleName = RoleNames.Admin };
        await Reject<UnauthorizedAccessException>(() => service.GetAsync(stranger, id));
        await Reject<UnauthorizedAccessException>(() => service.CreateAsync(new LoginUser
            { UserName = User.UserName, RoleName = RoleNames.Viewer }, Guid.NewGuid(), manifest));
        Check((await service.ListAsync(stranger)).Count == 0 && (await service.ListAsync(User)).Single() == created, "本人列表");
        var start = await service.GetAsync(User, id);
        Check(start.Files.Count == 2 && start.Sheets.Count == 0, "清单先于解析保存");
        var first = start.Files[0].FileId;
        var second = start.Files[1].FileId;
        var after = await service.ProcessAsync(User, created.Revision, first, new MemoryStream(content));
        var partial = await Service().GetAsync(User, id);
        Check(partial.Files[0].ParseState == "Complete" && partial.Sheets.Count == 2,
            $"首文件发布：{partial.Files[0].Error}");
        await Reject<DraftConflictException>(() => service.ProcessAsync(User, created.Revision, second, new MemoryStream(content)));
        await service.ProcessAsync(User, after.Revision, second, new MemoryStream([1, 2]));
        var interrupted = await Service().GetAsync(User, id);
        Check(interrupted.Files[1].ParseState == "Failed" && interrupted.Sheets.Count == 2 &&
            interrupted.Draft.CurrentStep == 1, "上传中断不影响首文件，保持待上传");
        await service.ProcessAsync(User, interrupted.Draft.Revision, second, new MemoryStream(content));
        var ready = await Service().GetAsync(User, id);
        Check(ready.Draft.CurrentStep == 3 && ready.Files.All(f => f.HasOriginal) && ready.Units.Count == 2 &&
            ready.ComparisonsJson != null && ready.PendingRows == 2, $"恢复和批次识别：{ready.Files[1].Error}");
        Check(ready.CanReplace && ready.Siblings.Count == 0 && ready.Totals.Count == 0 &&
            ready.Files.All(f => f.ByteLength == content.Length && f.LayoutHint == "OneUnit") &&
            ready.Sheets.All(s => s.Visibility == "Visible" && s.DraftRows == s.NonEmptyCount &&
                s.PendingRows + s.NonDetailRows == s.DraftRows && s.DetailCount == s.PendingRows) &&
            ready.Units.All(u => u.AllocationCount == 1 && ready.Sheets.Any(s => s.SheetId == u.SourceSheetId)),
            "单稿文件清点、空白页及建议分配不算确认量");
        await Reject<DraftConflictException>(() => service.ReviewRowsAsync(User, ready.Draft.Revision, []));
        var retry = await service.ProcessAsync(User, ready.Draft.Revision, first, null);
        Check(retry == ready.Draft, "完成后重试幂等");
        Console.WriteLine("建单、本人权限、文件中断与恢复、原件保管、重复发布保护通过。");

        var edits = ready.Units.Select((c, i) => new DraftUnitEdit(c.CabinetId, $"柜{i + 1}", 1, "Full")).ToArray();
        var version = await service.ReviewUnitsAsync(User, retry.Revision, edits);
        await Reject<ValidationException>(() => service.ReviewRowsAsync(User, version.Revision, []));
        var sheet = ready.Sheets.First(s => s.FileId == first && s.NonEmptyCount > 0);
        var row = (await service.RowsAsync(User, id, sheet.SheetId)).Single(r => r.RowNo == 2);
        var other = (await service.RowsAsync(User, id, ready.Sheets.Single(s =>
            s.FileId == second && s.NonEmptyCount > 0).SheetId)).Single(r => r.RowNo == 2);
        var part = JsonSerializer.Deserialize<BomDetectedRow>(row.RecognizedJson)!.Component!;
        var edit = new DraftRowEdit(row.SourceRowId, "Include", part with { Spec = "人工修正" }, 0, "Total", 2,
            [new(edits[0].CabinetId, 3), new(edits[1].CabinetId, 7)]);
        var excluded = new DraftRowEdit(other.SourceRowId, "Exclude", Reason: "人工确认副本");
        await Reject<InvalidOperationException>(() => service.ReviewRowsAsync(User, version.Revision,
            [excluded, edit with { QtyMode = "PerUnit" }]));
        Check((await service.GetAsync(User, id)).PendingRows == 2, "多行修改原子性");
        var reviewed = await service.ReviewRowsAsync(User, version.Revision, [edit, excluded]);
        Check(reviewed.CurrentStep == 5, "清单确认前置状态");
        var preview = await service.GetAsync(User, id);
        Check(preview.Sheets.Single(s => s.SheetId == sheet.SheetId) is
            { DraftRows: 2, PendingRows: 0, IncludedRows: 1, ExcludedRows: 0, NonDetailRows: 1, DetailCount: 2 } &&
            preview.Sheets.Single(s => s.FileId == second && s.NonEmptyCount > 0) is
            { DraftRows: 2, PendingRows: 0, IncludedRows: 0, ExcludedRows: 1, NonDetailRows: 1, DetailCount: 0 } &&
            preview.Units.All(u => u.AllocationCount == 1) &&
            preview.Totals.Single() == new DraftQuantityTotal("只", 0, 10, 2), "跨页柜分摊按源页计明细，源行不翻倍");
        await Reject<ValidationException>(() => service.ReviewRowsAsync(User, reviewed.Revision, []));
        await Reject<DraftConflictException>(() => service.ReviewRowsAsync(User, version.Revision, [edit]));
        await using (var verification = await factory.CreateDbContextAsync())
        {
            var assigned = verification.Details.Where(d => d.DraftId == id && d.SourceRowId == row.SourceRowId);
            await assigned.ExecuteUpdateAsync(u => u.SetProperty(d => d.Quantity, d => 10m - d.Quantity));
            await Reject<InvalidOperationException>(() => service.ConfirmAsync(User, reviewed.Revision));
            await assigned.ExecuteUpdateAsync(u => u.SetProperty(d => d.Quantity, d => 10m - d.Quantity));
        }
        var confirmed = await service.ConfirmAsync(User, reviewed.Revision);
        Check(confirmed.State == "Confirmed" && confirmed.CurrentStep == 6, "冻结草稿");
        Check(!(await service.GetAsync(User, id)).CanReplace, "冻结单稿不得替换");
        var restored = (await Service().RowsAsync(User, id, sheet.SheetId)).Single(r => r.RowNo == 2);
        Check(restored.CellsJson == row.CellsJson && restored.CorrectedJson != null &&
            restored.Allocations.Sum(a => a.Quantity) == 10, "原文及分配保留");
        var reopened = await service.ReopenAsync(User, confirmed.Revision, 4, "复查分配");
        await Reject<DraftConflictException>(() => service.ConfirmAsync(User, confirmed.Revision));
        var advanced = await Service().ReviewRowsAsync(User, reopened.Revision, []);
        Check(advanced.CurrentStep == 5 && advanced.ContentVersion == reopened.ContentVersion &&
            advanced.Revision != reopened.Revision && (await service.GetAsync(User, id)).Draft == advanced,
            "第 4 步无待办时复验前进，只变并发版本");
        await Reject<DraftConflictException>(() => service.ReviewRowsAsync(User, reopened.Revision, []));
        var changed = await service.ReviewRowsAsync(User, advanced.Revision, [edit with
        {
            QtyMode = "PerUnit", Allocations = [new(edits[0].CabinetId, 10), new(edits[1].CabinetId, 10)]
        }]);
        await service.ConfirmAsync(User, changed.Revision);
        await using var db = await factory.CreateDbContextAsync();
        Check(await db.Logs.CountAsync(l => l.DraftId == id && l.Action == "Confirm") == 2 &&
            await db.Details.Where(d => d.DraftId == id && d.PurchaseFlag == 0).SumAsync(d => d.Quantity) == 20,
            "回退再确认、客供标记与每台用量");
        Check(await db.Sources.CountAsync() == 4 && await db.Decisions.CountAsync() == 4, "无重复源行");
        Console.WriteLine("人工更正、分配守恒、客供、冻结快照、回退与旧窗口冲突通过。");

        var redo = await service.CreateAsync(User, Guid.NewGuid(), [manifest[0]]);
        var redoId = redo.Revision.DraftId;
        var input = (await service.GetAsync(User, redoId)).Files.Single();
        var published = await service.ProcessAsync(User, redo.Revision, input.FileId, new MemoryStream(content));
        var rescan = await service.ReplaceAsync(User, published.Revision, input.FileId, content.Length, true);
        var replacement = await service.GetAsync(User, redoId);
        Check(replacement.Units.Count == 0 && replacement.Sheets.Count == 0 &&
            replacement.Files.Single().FileVersion == 2, "旧版本不可重复计入");
        await service.ProcessAsync(User, rescan.Revision, replacement.Files.Single().FileId, null);
        var finished = await Service().GetAsync(User, redoId);
        Check(finished.PendingRows == 1 && finished.Units.Count == 1 && finished.Sheets.Count == 2 &&
            await db.Files.CountAsync(f => f.SelectionKey == input.SelectionKey && !f.IsCurrent) == 1, "按原件重新识别");
        Console.WriteLine("文件版本隔离、无需重传的重新识别通过。");

        var split = await service.CreateAsync(User, Guid.NewGuid(), manifest);
        var splitId = split.Revision.DraftId;
        var splitFiles = (await service.GetAsync(User, splitId)).Files;
        foreach (var file in splitFiles)
            split = await service.ProcessAsync(User, split.Revision, file.FileId, new MemoryStream(content));
        var splitView = await service.GetAsync(User, splitId);
        var splitSheet = splitView.Sheets.First(s => s.NonEmptyCount > 0);
        var selected = await service.RowsAsync(User, splitId, splitSheet.SheetId);
        var splitRow = selected.Single(r => r.RowNo == 2).SourceRowId;
        var moved = await service.MoveRowsAsync(User, split.Revision, null, [splitRow], "项目二");
        var toId = moved.Target.Revision.DraftId;
        var sourceView = await service.GetAsync(User, splitId);
        var targetView = await service.GetAsync(User, toId);
        Check(sourceView.Siblings.Single() == moved.Target && targetView.Siblings.Single() == moved.Source &&
            !sourceView.CanReplace && !targetView.CanReplace, "同批其他草稿版本与拆单后替换限制");
        Check(sourceView.Sheets.Single(s => s.SheetId == splitSheet.SheetId) is
            { NonEmptyCount: 2, DraftRows: 1, NonDetailRows: 1, PendingRows: 0, DetailCount: 0 } &&
            targetView.Sheets.Single(s => s.SheetId == splitSheet.SheetId) is
            { NonEmptyCount: 2, DraftRows: 1, NonDetailRows: 0, PendingRows: 1, DetailCount: 1 } &&
            targetView.PendingRows == 1 && targetView.Sheets.Sum(s => s.DraftRows) == 1 &&
            targetView.Sheets.Sum(s => s.DetailCount) == 1, "同页拆单后按本稿统计");
        var movedRow = (await service.RowsAsync(User, toId, splitSheet.SheetId)).Single();
        Check((await service.RowsAsync(User, splitId, splitSheet.SheetId)).Count == 1 &&
            movedRow.SourceRowId == splitRow && movedRow.GroupId == targetView.Groups.Single().GroupId &&
            movedRow.GroupId != selected.Single(r => r.RowNo == 2).GroupId,
            "同页拆单，移动原行而非复制");
        var splitUnit = targetView.Units.Single();
        await Reject<Microsoft.Data.SqlClient.SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.QQ_DETAIL SET CabinetId={edits[0].CabinetId} WHERE SourceRowId={splitRow}"));
        var joined = await service.MoveRowsAsync(User, moved.Target.Revision, moved.Source.Revision, [splitRow], "合报");
        var merged = await service.GetAsync(User, splitId);
        Check(joined.Source.State == "Deleted" && merged.PendingRows == 2 && !merged.CanReplace && merged.Siblings.Count == 0 &&
            !await db.Details.AnyAsync(d => d.CabinetId == splitUnit.CabinetId), "合报不重复");
        await Reject<DraftConflictException>(() => service.ReplaceAsync(User, merged.Draft.Revision,
            splitFiles[0].FileId, content.Length, true));
        var duplicates = merged.Units;
        var keep = new DraftUnitEdit(duplicates[0].CabinetId, "A1", 1, "Full");
        var remove = new DraftUnitEdit(duplicates[1].CabinetId, "A1", 1, "Exclude", "同一柜的副本");
        await service.ReviewUnitsAsync(User, joined.Target.Revision, [keep, remove]);
        var checkedUnits = await service.GetAsync(User, splitId);
        Check(checkedUnits.Units.Count == 1 && checkedUnits.PendingRows == 2, "移出重复单元不删除任何源行");
        Console.WriteLine("同页分单、跨稿外键拒绝与合报通过。");

        await CheckWorkbenchAsync(service);

        var failed = await service.CreateAsync(User, Guid.NewGuid(), manifest);
        var failedFiles = (await service.GetAsync(User, failed.Revision.DraftId)).Files;
        var bad = await service.ProcessAsync(User, failed.Revision, failedFiles[0].FileId, new MemoryStream(new byte[content.Length]));
        var good = await service.ProcessAsync(User, bad.Revision, failedFiles[1].FileId, new MemoryStream(content));
        var proceed = await service.ExcludeFailedFileAsync(User, good.Revision, failedFiles[0].FileId, "确认损坏副本");
        Check(proceed.CurrentStep == 3, "明确排除失败文件后恢复");
        async Task<bool> Compete(string unit)
        {
            try
            {
                await Service().AddUnitAsync(User, proceed.Revision, (await service.GetAsync(User, proceed.Revision.DraftId))
                    .Groups.Single().GroupId, unit);
                return true;
            }
            catch (DraftConflictException) { return false; }
        }
        Check((await Task.WhenAll(Compete("并发甲"), Compete("并发乙"))).Count(x => x) == 1,
            "两个并发窗口只能提交一个版本");
        Console.WriteLine("排除失败项与双窗口并发提交通过。");

        // 只在本工具新建的空白 LocalDB 内注入故障，确保已写入的页和原始行随事务回滚。
        var fault = await service.CreateAsync(User, Guid.NewGuid(), [manifest[0]]);
        var faultId = fault.Revision.DraftId;
        var faultFile = (await service.GetAsync(User, faultId)).Files.Single();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER dbo.QQ_TEST_INTERRUPT ON dbo.QQ_DETAIL AFTER INSERT AS
            BEGIN
                THROW 51002, N'模拟写入中断', 1;
            END
            """);
        try { await service.ProcessAsync(User, fault.Revision, faultFile.FileId, new MemoryStream(content)); }
        finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.QQ_TEST_INTERRUPT"); }
        var aborted = await Service().GetAsync(User, faultId);
        Check(aborted.Files.Single() is { ParseState: "Failed", HasOriginal: true } &&
            !await db.Sheets.AnyAsync(s => s.FileId == faultFile.FileId) &&
            !await db.Decisions.AnyAsync(d => d.DraftId == faultId), "事务中断不能留下半份工作簿");
        var resumed = await service.ProcessAsync(User, aborted.Draft.Revision, faultFile.FileId, null);
        Check(resumed.CurrentStep == 3 && (await service.GetAsync(User, faultId)).PendingRows == 1, "失败重试复用原件");

        var late = await service.CreateAsync(User, Guid.NewGuid(), [manifest[0]]);
        var lateFile = (await service.GetAsync(User, late.Revision.DraftId)).Files.Single();
        await using var delayed = new PausedUpload(content);
        var originalAttempt = service.ProcessAsync(User, late.Revision, lateFile.FileId, delayed);
        await delayed.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var during = await Service().GetAsync(User, late.Revision.DraftId);
            await Reject<DraftConflictException>(() => service.ProcessAsync(User, during.Draft.Revision,
                lateFile.FileId, new MemoryStream(content)));
            await db.Files.Where(f => f.FileId == lateFile.FileId)
                .ExecuteUpdateAsync(u => u.SetProperty(f => f.LeaseUntil, DateTime.UtcNow.AddMinutes(-1)));
            var recovered = await Service().ProcessAsync(User, during.Draft.Revision, lateFile.FileId, new MemoryStream(content));
            Check(recovered.CurrentStep == 3, "过期执行可重新领取");
        }
        finally { delayed.Release.TrySetResult(); }
        await Reject<DraftConflictException>(() => originalAttempt);
        Check(await db.Sheets.CountAsync(s => s.FileId == lateFile.FileId) == 2, "迟到旧任务不重复发布");
        Console.WriteLine("写入中断回滚、原件重试、执行租约及迟到结果隔离通过。");
    }

    private sealed class PausedUpload(byte[] content) : MemoryStream(content)
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    public static async Task SamplesAsync(LocalFactory factory, string root, string directory)
    {
        var paths = Directory.EnumerateFiles(directory, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint
        }).Where(BomWorkbookScanner.IsCandidate).Order(StringComparer.Ordinal).ToArray();
        Check(paths.Length == 144, "限定固定回归样例");
        var manifest = paths.Select(p => new DraftSelection(Guid.NewGuid(), Path.GetRelativePath(directory, p),
            new FileInfo(p).Length)).ToArray();
        var service = new QuickQuoteDraftService(factory, new PermissionService(), new BomWorkbookScanner(new()),
            new DraftStorageOptions(root), TimeProvider.System);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var draft = await service.CreateAsync(User, Guid.NewGuid(), manifest);
        var start = await service.GetAsync(User, draft.Revision.DraftId);
        foreach (var file in start.Files)
        {
            await using var stream = File.OpenRead(Path.Combine(directory, file.RelativePath));
            draft = await service.ProcessAsync(User, draft.Revision, file.FileId, stream);
        }
        var saved = await service.GetAsync(User, draft.Revision.DraftId);
        foreach (var failure in saved.Files.Where(f => f.Error != null))
            Console.Error.WriteLine($"文件 {failure.FileId}: {failure.Error}");
        await using var db = await factory.CreateDbContextAsync();
        var count = await db.Decisions.CountAsync(d => d.DraftId == draft.Revision.DraftId);
        var parts = await db.Details.CountAsync(d => d.DraftId == draft.Revision.DraftId);
        Check(saved.Files.All(f => f.ParseState == "Complete") && saved.Sheets.Count == 571 && count == 7163 &&
            parts == 6708 && saved.PendingRows == 6708 && saved.Draft.CurrentStep == 3, "全量样本入库、回读及待核对数");
        Console.WriteLine($"M3 样本回读：144 份、571 页、{count} 行、{parts} 条候选分配、{saved.Units.Count} 个单元建议，{timer.ElapsedMilliseconds} ms。");
    }

    private static async Task CheckWorkbenchAsync(QuickQuoteDraftService service)
    {
        var content = Sample(workbench: true);
        var created = await service.CreateAsync(User, Guid.NewGuid(), [new(Guid.NewGuid(), "核对.xlsx", content.Length)]);
        var id = created.Revision.DraftId;
        var file = (await service.GetAsync(User, id)).Files.Single();
        await service.ProcessAsync(User, created.Revision, file.FileId, new MemoryStream(content));
        var view = await service.GetAsync(User, id);
        var sheet = view.Sheets.Single(s => s.Name == "A1");
        var notes = view.Sheets.Single(s => s.Name == "说明");
        var rows = await service.RowsAsync(User, id, sheet.SheetId);
        var note = (await service.RowsAsync(User, id, notes.SheetId)).Single();
        Check(notes is { Visibility: "Hidden", DraftRows: 1, NonDetailRows: 0, PendingRows: 1, DetailCount: 0 } &&
            note is { Disposition: "NonDetail", ReviewState: "Pending", IsHidden: true } && !rows[0].IsHidden &&
            view.PendingRows == 4, "隐藏页和隐藏行，待办优先于非明细");
        await service.AddUnitAsync(User, view.Draft.Revision, note.GroupId, "补录柜");
        var added = await service.GetAsync(User, id);
        var manual = added.Units.Single(u => u.SourceSheetId == null);
        var original = added.Units.Single(u => u.SourceSheetId == sheet.SheetId);
        Check(manual.AllocationCount == 0 && original.AllocationCount == 3, "补录柜无来源页和默认分配");
        var units = await service.ReviewUnitsAsync(User, added.Draft.Revision,
            [new(original.CabinetId, "主控柜", 1, "Full"), new(manual.CabinetId, "备用柜", 1, "Full")]);
        DraftRowEdit Assign(DraftRowInfo row, byte flag)
        {
            var part = JsonSerializer.Deserialize<BomDetectedRow>(row.RecognizedJson)!.Component!;
            return new(row.SourceRowId, "Include", part, flag, "Total", 1, [new(manual.CabinetId, part.Quantity!.Value)]);
        }
        var parts = await service.ReviewRowsAsync(User, units.Revision,
            [Assign(rows[1], 0), Assign(rows[2], 1), Assign(rows[3], 1)]);
        await Reject<ValidationException>(() => service.ReviewRowsAsync(User, parts.Revision, []));
        var complete = await service.ReviewRowsAsync(User, parts.Revision,
            [new(note.SourceRowId, "NonDetail", Reason: "确认说明")]);
        var totals = (await service.GetAsync(User, id)).Totals;
        Check(totals.Count == 3 && totals.Contains(new("只", 0, 10, 1)) && totals.Contains(new("只", 1, 2, 1)) &&
            totals.Contains(new("米", 1, 1.25m, 1)), "已确认量按单位与采购标志分别汇总");
        var error = await Reject<InvalidOperationException>(() => service.ConfirmAsync(User, complete.Revision));
        Check(error.Message.Contains("主控柜") && !error.Message.Contains("备用柜"), "指出未分配的正式柜名");
        await service.ReplaceAsync(User, complete.Revision, file.FileId, content.Length, true);
        var replaced = await service.GetAsync(User, id);
        Check(replaced.Totals.Count == 0 && replaced.Units.Single() is { SourceSheetId: null, AllocationCount: 0 }
            && replaced.PendingRows == 0, "替换后补录柜不计旧文件的已确认分配");
        Console.WriteLine("工作台页行互斥、分配统计、单元定位、零待办推进与版本隔离通过。");
    }

    private static byte[] Sample(bool workbench = false)
    {
        using var book = new XSSFWorkbook();
        var sheet = book.CreateSheet("A1");
        void Row(int index, params string[] values)
        {
            var row = sheet.CreateRow(index);
            for (var i = 0; i < values.Length; i++) row.CreateCell(i).SetCellValue(values[i]);
        }
        Row(0, "柜号", "名称", "型号", "数量", "单位");
        Row(1, "A1", "按钮", "K(1)", "10", "只");
        book.CreateSheet("空白");
        if (workbench)
        {
            Row(2, "A1", "指示灯", "LED", "2", "只");
            Row(3, "A1", "线缆", "RV", "1.25", "米");
            var note = book.CreateSheet("说明").CreateRow(0);
            note.CreateCell(0).SetCellValue("说明：项目供货范围");
            note.ZeroHeight = true;
            book.SetSheetHidden(2, true);
        }
        using var stream = new MemoryStream();
        book.Write(stream, leaveOpen: true);
        return stream.ToArray();
    }

    private static async Task<T> Reject<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T ex) { return ex; }
        throw new InvalidOperationException($"预期拒绝操作：{typeof(T).Name}");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException($"M3 回归失败：{message}");
    }
}
