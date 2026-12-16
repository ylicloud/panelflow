using PanelFlow.Core.Models.QuickQuote;
using PanelFlow.Core.Services.QuickQuote;

internal static class DetectionChecks
{
    public static void Run()
    {
        var header = Row(1, "柜号", "位号", "品名", "规格型号", "Qty", "单位", "品牌", "备注");
        var part = Row(2, "A1", "S1", "按钮", "X(1)", "10只", "只", "甲", "甲供");
        var mixed = Detect("Sheet1", header, part, Row(3, "B2", "S2", "灯", "X(2)", "3套", "件"),
            Row(4, "", "S3", "继电器", "X3", ""), Row(5, "小计", "", "", "", "13"));
        Check(mixed.Units.Length == 2 && mixed.Rows[1].Component is { Quantity: 10, Unit: "只", Manufacturer: "甲" }
            && mixed.Rows[2].Component?.Unit == null && mixed.Rows[3].Component is { Cabinet: null, Quantity: null }
            && mixed.Rows[4].Role == BomRowRole.Total && Has(mixed, BomIssue.CustomerSupply)
            && Has(mixed, BomIssue.MultipleCabinets) && Has(mixed, BomIssue.UnitConflict)
            && Has(mixed, BomIssue.MissingCabinet) && Has(mixed, BomIssue.InvalidQuantity), "多柜、供货、单位、缺值与小计");

        var sections = Detect("Sheet1", Row(1, "柜号：A1"), Row(2, "型号", "用量", "名称"),
            Row(3, "Y", "5套", "开关"), Row(4, "柜号：B1"), Row(5, "名称", "规格", "数量"),
            Row(6, "电线", "L", "1.25米"));
        Check(sections.Units.Length == 2 && sections.Mappings.Length == 2 &&
            sections.Rows[2].Component is { Cabinet: "A1", Quantity: 5, Unit: "套" } &&
            sections.Rows[5].Component is { Cabinet: "B1", Quantity: 1.25m, Unit: "米" }, "标题分柜、重复表头及换列");
        var combined = Detect("模拟控制柜", Row(1, "元件", "规格", "数"), Row(2, "名称", "型号", "量"),
            Row(3, "开关", "K", "2"), Row(4, "开关", "K", "2"));
        Check(combined.DetailCount == 2 && combined.Units.Single().Ktlx == 1 && Has(combined, BomIssue.RepeatedDetail),
            "双行表头及同柜疑似重复行保留");
        var ambiguous = Detect("Sheet2", Row(1, "名称", "数量", "数量"), Row(2, "灯", "1", "2"));
        Check(Has(ambiguous, BomIssue.AmbiguousField) && ambiguous.Rows[1].Component is { Cabinet: null, Quantity: null },
            "多数量列不擅选，通用页名不用作柜号");
        var tags = Detect("Sheet1", Row(1, "元件代号", "位置", "名称", "型号", "数量"),
            Row(2, "M1", "顶", "电机", "A", "2"), Row(3, "M2", "底", "电机", "A", "1"));
        Check(tags.Units.IsEmpty && tags.Rows[1].Component is { Tag: "M1", Placement: "顶" }, "不按位号拆柜");
        var hidden = part with { IsHidden = true, Cells = part.Cells.SetItem(4, part.Cells[4] with { Formula = "2+8" }) };
        var formula = Detect("A1", header, hidden);
        Check(Has(formula, BomIssue.Hidden) && Has(formula, BomIssue.FormulaOrError) &&
            formula.Rows[1].Component?.Quantity == null, "公式缓存不作为确认数量");
        var unknown = Detect("Sheet1", Row(1, "请核对"), Row(2, "其他未知内容"));
        Check(unknown.Role == BomSheetRole.Unknown && unknown.Rows.Length == 2 && unknown.NeedsReview, "未知页不丢失");
        Check(Has(Detect("A1_E9.", header, part), BomIssue.SheetSuffix) &&
            Has(Detect("1A1_E9.", header, part), BomIssue.CabinetConflict), "导出后缀与前导数字差异分开处理");
        var date = part with { Cells = part.Cells.SetItem(4,
            new BomSourceCell(5, false, BomValueKind.Number, "46000", "2025/12/9", null, "yyyy/m/d")) };
        Check(Has(Detect("A1", header, date), BomIssue.InvalidQuantity), "日期序列不得当作数量");
        Check(Detect("项目汇总", header, part).Role == BomSheetRole.Summary, "疑似汇总页仍保留候选");
        var limitRows = Enumerable.Range(2, 5001).Select(i => Row(i, "A1", $"K{i}", "灯", "Y", "2")).ToArray();
        Check(Detect("A1", [header, .. limitRows]).DetailCount == 5001, "不截断长清单");
        foreach (var bad in new[] { "-2", "0", "1.23456", "100000000000000", "待定", "10*2" })
            Check(Detect("A1", header, Row(2, "A1", "K", "灯", "Y", bad)).Rows[1].Component?.Quantity == null,
                $"拒绝异常数量 {bad}");

        var page = Sheet("A1", header, part);
        var batch = BomBatchDetector.Detect([
            File("一/清单.xlsx", "a", page, page with { SheetNo = 2, Name = "续页" }),
            File("二/清单.xlsx", "b", page),
            File("二/副本.xlsx", "b", page),
            File("三/B1.xlsx", "c", Sheet("B1", header, Row(2, "B1", "S2", "按钮", "X(1)", "10只", "只", "甲", "甲供"))) ]);
        Check(batch.Files.Sum(f => f.Sheets.Length) == 5 && Enum.GetValues<BomMatchKind>()
            .All(kind => batch.Matches.Any(m => m.Kind == kind)), "续页、跨目录同号、副本、同名修订及不同柜同配置");
        Console.WriteLine("M2 合成回归通过：表头、分柜、重复、数量、隐藏及供货异常。");
    }

    public static void VerifySamples(BomDetection batch, BomFileScan[] source)
    {
        Check(batch.Files.Length == source.Length && batch.Files.Zip(source).All(pair =>
            pair.First.RelativePath == pair.Second.RelativePath &&
            pair.First.Sheets.Length == pair.Second.SheetCount &&
            pair.First.Sheets.Zip(pair.Second.Workbook!.Sheets).All(p =>
                p.First.SheetNo == p.Second.SheetNo && p.First.Name == p.Second.Name &&
                p.First.Rows.Select(r => r.RowNo).SequenceEqual(p.Second.Rows.Select(r => r.RowNo)))),
            "逐文件逐页比对 M1 原始行坐标");
        var pages = batch.Files.DistinctBy(f => f.Sha256).SelectMany(f => f.Sheets)
            .Where(s => s.Role != BomSheetRole.Empty).ToArray();
        var rows = pages.SelectMany(p => p.Rows).ToArray();
        Console.WriteLine($"按工作簿指纹分组（仅回归）：{pages.Length} 非空页，候选 {pages.Sum(s => s.DetailCount)} 行，" +
            $"表头 {rows.Count(r => r.Role == BomRowRole.Header)} 行，说明 {rows.Count(r => r.Role == BomRowRole.Note)} 行，" +
            $"未定 {rows.Count(r => r.Role == BomRowRole.Unknown)} 行，页内待复核 {pages.Count(p => p.NeedsReview)} 页。");
        Check(batch.Files.Length == 144 && batch.Files.SelectMany(f => f.Sheets).Sum(s => s.Rows.Length) == 7163 &&
            rows.Length == 5680 && pages.Length == 299, "逐文件保留全部非空原行");
        Check(pages.Count(p => p.Mappings.Any(m => m.HeaderRow == null)) == 36 &&
            pages.Count(p => p.Mappings.Any(m => m.HeaderRow == 3)) == 54, "无表头与第三行表头");
        Check(pages.Sum(s => s.DetailCount) == 5309 && pages.Count(s => s.DetailCount == 1) == 5,
            "候选行与单行有效页数");
        Check(pages.All(s => s.Units.Length == 1 && s.Units[0].RowNumbers.Length == s.DetailCount)
            && rows.All(r => r.Role != BomRowRole.Detail || r.Component?.Quantity > 0),
            "固定样例的候选归属覆盖与正数量检查");
        BomDetectedSheet First(string name) => batch.Files.First(f => Path.GetFileName(f.RelativePath) == name).Sheets[0];
        Check(First("P101.xls").Rows[0].Component is { Cabinet: "P101", Name: "轴流风机", Quantity: 2 }, "首行数据");
        Check(First("P401.xlsx").Mappings[0].Columns[BomField.Cabinet] == 2 &&
            First("P401.xlsx").Mappings[0].Columns[BomField.Tag] == 3, "错标柜号和位号");
        var compact = First("XB106.xls").Rows;
        Check(compact is [{ Component: { Name: null, Quantity: 1, Cabinet: "XB106" } }, { Component.Quantity: 1 }]
            && compact[0].Component!.Spec!.Contains("(1390)") && compact[1].Component!.Spec!.Contains("(252)"), "简表括号");
        Check(Has(First("XB101.xls"), BomIssue.MissingIdentity) &&
            First("T907.xlsx").Rows.Single(r => r.RowNo == 11).Component is { Quantity: 10, Name: null, Spec: null }, "缺项保留");
        Check(new[] { 7, 8 }.All(n => First("T907.xlsx").Findings.Any(f => f.Issue == BomIssue.CustomerSupply
            && f.RowNo == n && f.ColumnNo == 5)), "型号中的提供件证据");
        var scope = First("T901只提供元件及制作标牌.xls");
        Check(scope.Findings.Any(f => f.Issue == BomIssue.SupplyScope && f.Reason.Contains("元件＋标牌")), "供货范围");
        Check(pages.Any(p => p.Name == "B202." && Has(p, BomIssue.CabinetConflict) &&
            p.Units.Any(u => u.Code == "1B202")), "页名与柜号冲突");
        Check(batch.ReviewGroups.Any(g => g.Issue == BomIssue.SheetSuffix && g.Pattern == "_E9") &&
            batch.ReviewGroups.All(g => g.Sources.All(l =>
                Path.GetDirectoryName(l.RelativePath.Replace('\\', '/')) == g.Directory)) &&
            batch.ReviewGroups.All(g => g.Issue != BomIssue.CabinetConflict), "同类建议按目录集中核对，不含柜号冲突");
        Check(batch.Matches.Count(m => m.Kind == BomMatchKind.SameFile) == 9 &&
            batch.Matches.Any(m => m.Kind == BomMatchKind.CrossGroupCode), "不跨项目删除副本或同号柜");
        Console.WriteLine("M2 固定样例候选基线和重点异常检查通过。");
    }

    private static BomSourceRow Row(int n, params string[] cells) =>
        new(n, false, [.. cells.Select((v, i) => new BomSourceCell(i + 1, false, BomValueKind.Text, v, v, null, null))
            .Where(c => c.DisplayText != "")]);
    private static BomSheet Sheet(string name, params BomSourceRow[] rows) => new(1, name, BomSheetVisibility.Visible, [], [.. rows]);
    private static BomFileScan File(string name, string hash, params BomSheet[] sheets) =>
        new(name, BomScanStatus.Complete, null, 1, hash, sheets.Length, new(".xlsx", false, [.. sheets]));
    private static BomDetectedSheet Detect(string name, params BomSourceRow[] rows) =>
        BomWorkbookDetector.Detect(File("清单.xlsx", "a", Sheet(name, rows))).Sheets[0];
    private static bool Has(BomDetectedSheet sheet, BomIssue issue) => sheet.Findings.Any(f => f.Issue == issue);
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException($"M2 回归失败：{name}");
    }
}
