using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using PanelFlow.Core.Models.QuickQuote;

namespace PanelFlow.Core.Services.QuickQuote;

/// <summary>批次比较只产生来源关联，不消除副本，也不替用户决定分单、续柜或数量。</summary>
public static class BomBatchDetector
{
    public static BomDetection Detect(IEnumerable<BomFileScan> completeFiles) =>
        Compare(completeFiles.Select(BomWorkbookDetector.Detect).ToImmutableArray());

    public static BomDetection Compare(ImmutableArray<BomDetectedFile> files)
    {
        var matches = ImmutableArray.CreateBuilder<BomMatch>();
        foreach (var group in files.Where(f => f.Sha256 != null).GroupBy(f => f.Sha256).Where(g => g.Count() > 1))
            matches.Add(new(BomMatchKind.SameFile, [.. group.Select(f => new BomLocation(f.RelativePath))]));
        foreach (var group in files.GroupBy(f => Path.GetFileName(Normalize(f.RelativePath)), StringComparer.OrdinalIgnoreCase))
            if (group.Select(f => f.Sha256).Distinct().Count() > 1)
                matches.Add(new(BomMatchKind.SameNameRevision, [.. group.Select(f => new BomLocation(f.RelativePath))]));

        var units = new List<(BomLocation Location, string? Configuration)>();
        foreach (var file in files)
        foreach (var sheet in file.Sheets.Where(s => !s.Units.IsEmpty))
        {
            var byRow = sheet.Rows.Where(r => r.Component != null).ToDictionary(r => r.RowNo, r => r.Component!);
            foreach (var unit in sheet.Units)
            {
                var location = new BomLocation(file.RelativePath, sheet.SheetNo, unit.Code);
                var parts = unit.RowNumbers.Select(n => byRow[n]).ToArray();
                // 不使用会清除型号括号的历史指纹。保留重复次数，忽略行序、位号与柜号。
                var configuration = parts.Any(c => c.Quantity == null || (c.Name == null && c.Spec == null))
                    ? null : string.Join('\n', parts.Select(c => JsonSerializer.Serialize(new
                    {
                        c.Name, c.Spec, c.Manufacturer, c.Unit, c.Remark,
                        Qty = c.Quantity!.Value.ToString("G29", CultureInfo.InvariantCulture)
                    })).Order(StringComparer.Ordinal));
                units.Add((location, configuration));
            }
        }
        foreach (var sameCode in units.GroupBy(u => u.Location.Cabinet, StringComparer.OrdinalIgnoreCase))
        {
            var directories = sameCode.GroupBy(u => Path.GetDirectoryName(Normalize(u.Location.RelativePath)),
                StringComparer.OrdinalIgnoreCase).ToArray();
            foreach (var group in directories.Where(g => g.Count() > 1))
                matches.Add(new(BomMatchKind.SameCode, [.. group.Select(u => u.Location)]));
            if (directories.Length > 1)
                matches.Add(new(BomMatchKind.CrossGroupCode, [.. sameCode.Select(u => u.Location)]));
        }
        foreach (var group in units.Where(u => u.Configuration != null).GroupBy(u => u.Configuration))
            if (group.Select(u => u.Location.Cabinet).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                matches.Add(new(BomMatchKind.SameConfiguration, [.. group.Select(u => u.Location)]));
        return new(files, matches.ToImmutable(), GroupReviews(files));
    }

    // 分组只建议一起查看同一类问题，不代表整页或其他供货、重复提示可一起放行。
    private static ImmutableArray<BomReviewGroup> GroupReviews(ImmutableArray<BomDetectedFile> files)
    {
        var candidates =
            from file in files
            let directory = Path.GetDirectoryName(Normalize(file.RelativePath)) ?? ""
            from sheet in file.Sheets
            where sheet.Mappings.Length == 1 && sheet.Mappings[0].Confidence != BomConfidence.Low
            from finding in sheet.Findings
            where finding.Issue is BomIssue.SheetSuffix or BomIssue.NoHeader or BomIssue.InferredCabinet
            let pattern = finding.Issue == BomIssue.SheetSuffix ? finding.Evidence! :
                string.Join(" ", sheet.Mappings[0].Columns.OrderBy(c => c.Value).Select(c => $"{c.Value}:{c.Key}"))
            group new BomLocation(file.RelativePath, sheet.SheetNo)
                by new { directory, finding.Issue, pattern } into g
            where g.Count() > 1
            select new BomReviewGroup(g.Key.Issue, g.Key.directory, g.Key.pattern, [.. g]);
        return [.. candidates];
    }

    private static string Normalize(string path) => path.Replace('\\', '/');
}
