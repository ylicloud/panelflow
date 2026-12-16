using PanelFlow.Core.Models.QuickQuote;

internal static class DetectionReport
{
    public static void Print(BomDetection batch, bool verbose)
    {
        var linked = batch.Matches.SelectMany(m => m.Sources).ToLookup(l => l.RelativePath);
        var nonEmpty = 0;
        var mapped = 0;
        var localReview = 0;
        var linkedReview = 0;
        var all = batch.Files.SelectMany(f => f.Sheets).ToArray();
        foreach (var file in batch.Files)
        {
            if (verbose) Console.WriteLine($"{file.RelativePath}：{file.Sheets.Length} 页，候选明细 {file.Sheets.Sum(s => s.DetailCount)} 行");
            foreach (var sheet in file.Sheets.Where(s => s.Role != BomSheetRole.Empty))
            {
                nonEmpty++;
                if (sheet.Mappings.Length > 0 && sheet.DetailCount > 0) mapped++;
                if (sheet.NeedsReview) localReview++;
                if (sheet.NeedsReview || linked[file.RelativePath].Any(l => l.SheetNo == null || l.SheetNo == sheet.SheetNo))
                    linkedReview++;
                if (!verbose) continue;
                Console.WriteLine($"  页 {sheet.SheetNo} {sheet.Name} [{sheet.Role}]，候选 {sheet.DetailCount} 行，" +
                    $"建议柜号：{string.Join("、", sheet.Units.Select(u => $"{u.Code}({u.RowNumbers.Length}行)"))}");
                foreach (var map in sheet.Mappings)
                {
                    var columns = string.Join(" ", map.Columns.OrderBy(p => p.Value).Select(p => $"{p.Value}:{p.Key}"));
                    Console.WriteLine($"    行 {map.FirstRow}～{map.LastRow} [{map.Confidence}] {map.Evidence}；{columns}");
                }
                var conflicts = sheet.Findings.Where(f => f.Issue == BomIssue.UnitConflict).Select(f => f.RowNo).ToHashSet();
                var byRow = sheet.Rows.Where(r => r.Component != null).ToDictionary(r => r.RowNo, r => r.Component!);
                foreach (var unit in sheet.Units)
                {
                    var parts = unit.RowNumbers.Where(n => !conflicts.Contains(n) && byRow[n].Quantity != null)
                        .Select(n => byRow[n]).ToArray();
                    var quantities = parts.GroupBy(c => c.Unit ?? "未注明")
                        .Select(g => $"{g.Key}：{g.Sum(c => c.Quantity)}");
                    Console.WriteLine($"    {unit.Code} 原始用量（未展开）：{string.Join("，", quantities)}；" +
                        $"数量无效或单位冲突未计 {unit.RowNumbers.Length - parts.Length} 行");
                }
                foreach (var item in sheet.Findings)
                {
                    var row = item.RowNo == null ? "" : $"第{item.RowNo}行";
                    var col = item.ColumnNo == null ? "" : $"第{item.ColumnNo}列";
                    Console.WriteLine($"    待核对 {row}{col}：{item.Reason}");
                }
            }
        }
        Console.WriteLine($"M2：{nonEmpty} 个非空页，{mapped} 页有列建议和候选明细；页内待复核 {localReview} 页，含批次关联共 {linkedReview} 页。");
        Console.WriteLine($"页内仅有后缀、无表头或错标列提示 {all.Count(s => s.NeedsReview && s.Findings.All(f =>
            f.Issue is BomIssue.SheetSuffix or BomIssue.NoHeader or BomIssue.InferredCabinet))} 页；批次关联仍需独立核对。");
        Console.WriteLine($"候选明细 {all.Sum(s => s.DetailCount)} 行，未定行 {all.Sum(s => s.Rows.Count(r => r.Role == BomRowRole.Unknown))}，" +
            $"无表头建议 {all.SelectMany(s => s.Mappings).Count(m => m.HeaderRow == null)} 段。");
        foreach (var group in all.SelectMany(s => s.Findings).GroupBy(f => (f.Issue, f.Evidence)))
            Console.WriteLine($"  {group.Key.Issue} {group.Key.Evidence}：{group.Count()} 条提示");
        foreach (var group in batch.ReviewGroups.GroupBy(g => g.Issue))
        {
            Console.WriteLine($"  {group.Key}：{group.Sum(g => g.Sources.Length)} 条可集中核对，按目录和规则分为 {group.Count()} 组");
            if (verbose)
                foreach (var item in group)
                    Console.WriteLine($"    {item.Directory} [{item.Pattern}]：{item.Sources.Length} 页");
        }
        foreach (var group in batch.Matches.GroupBy(m => m.Kind))
        {
            Console.WriteLine($"  {group.Key}：{group.Count()} 组待比对");
            if (!verbose) continue;
            foreach (var match in group)
                Console.WriteLine("    " + string.Join("；", match.Sources.Select(l =>
                    l.SheetNo == null ? l.RelativePath : $"{l.RelativePath} 第{l.SheetNo}页 {l.Cabinet}")));
        }
        Console.WriteLine("以上为规则建议，未确认归属、采购或台数，未删除任何重复项。");
    }
}
