using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.UserModel;
using PanelFlow.Core.Models.QuickQuote;
using PanelFlow.Infrastructure.Services;

internal static class ScanChecks
{
    public static void Run()
    {
        var scanner = new BomWorkbookScanner(new());
        foreach (var extension in new[] { ".xls", ".xlsx" })
        {
            var data = CreateWorkbook(extension);
            var path = $"目录/模拟{extension}";
            Stream Open() => new MemoryStream(data, writable: false);
            var result = scanner.Scan(path, Open);
            var book = result.Workbook ?? throw new InvalidOperationException($"{extension}：{result.Reason}");
            Check(result.Status == BomScanStatus.Complete && result.SheetCount == 4 && book.Sheets.Length == 4 &&
                result.RelativePath == path && result.ByteLength == data.Length && result.Sha256?.Length == 64, "清点与指纹");
            Check(book.NonEmptySheetCount == 3 && book.Sheets[1].Rows.IsEmpty, "纯样式空页");
            var first = book.Sheets[0];
            Check(first.Rows.Length == 2 && first.Rows[1].RowNo == 51 && first.Rows[1].IsHidden, "空行后的隐藏行");
            Check(first.Rows[0].Cells is [{ ColumnNo: 1, RawValue: " 001 " }, { ColumnNo: 4, IsHidden: true,
                DisplayText: "0007", Kind: BomValueKind.Number }], "间隔列、原文、隐藏列、前导零");
            Check(first.MergedRanges is [{ FirstRow: 1, LastRow: 2, FirstColumn: 1, LastColumn: 1 }], "合并区域");
            Check(first.Rows[1].Cells is [{ Kind: BomValueKind.Boolean, RawValue: "FALSE" },
                { Kind: BomValueKind.Number, DisplayText: "0" }], "布尔假值和零值");
            var hidden = book.Sheets[2];
            Check(hidden.Visibility == BomSheetVisibility.Hidden && hidden.SheetNo == 3 &&
                hidden.Rows.Length == 5001 && hidden.Rows[^1].RowNo == 5001, "隐藏页超过 5000 行");
            var last = book.Sheets[3];
            Check(last.Visibility == BomSheetVisibility.VeryHidden && last.Name == "公式" &&
                last.Rows[0].Cells is [{ Formula: "1/0", Kind: BomValueKind.Error },
                    { Formula: "2+3", Kind: BomValueKind.Number, DisplayText: "42" },
                    { Kind: BomValueKind.Error }], "错误公式、原有缓存和错误值");
            if (extension == ".xlsx")
            {
                Check(last.Rows[1].Cells is [{ Formula: "1+1", RawValue: null }], "无缓存公式不补零");
                Check(new BomWorkbookScanner(new(MaxExpandedBytes: 1)).Scan(path, Open).Status ==
                    BomScanStatus.LimitExceeded, "展开限制");
            }
            Check(new BomWorkbookScanner(new(MaxBytes: 10)).Scan(path, Open).Status == BomScanStatus.LimitExceeded,
                "文件限制");
            Check(new BomWorkbookScanner(new(MaxSheets: 2)).Scan(path, Open) is
                { Status: BomScanStatus.LimitExceeded, SheetCount: 4, Workbook: null }, "页数限制");
            Check(new BomWorkbookScanner(new(MaxCells: 50)).Scan(path, Open) is
                { Status: BomScanStatus.LimitExceeded, SheetCount: 4, Workbook: null }, "超限不发布半本");
            Check(scanner.Scan(extension == ".xls" ? "错.xlsx" : "错.xls", Open).Status ==
                BomScanStatus.FormatMismatch, "扩展名不符");
        }

        Stream NeverOpen() => throw new InvalidOperationException("不应读取");
        Check(BomWorkbookScanner.IsCandidate("资料/清单.XLS") && BomWorkbookScanner.IsCandidate("清单.XlsX"),
            "Excel 扩展名不区分大小写");
        foreach (var path in new[] { "附件.doc", "要求.DOCX", "图纸.pdf", "清单.xlsx.PDF", "资料/~$临时.XLSX", "宏.xlsm" })
        {
            Check(!BomWorkbookScanner.IsCandidate(path), "清单排除 " + path);
            Check(scanner.Scan(path, NeverOpen).Status == BomScanStatus.UnsupportedFormat, "不打开 " + path);
        }
        Check(scanner.Scan("缺失.xlsx", () => throw new IOException()).Status == BomScanStatus.ReadFailed, "打开失败");
        Check(scanner.Scan("损坏.xls", () => new MemoryStream([1, 2, 3])) is
            { Status: BomScanStatus.InvalidWorkbook, Workbook: null, SheetCount: null }, "损坏文件数量未知");
        try
        {
            scanner.Scan("取消.xls", NeverOpen, new CancellationToken(canceled: true));
            throw new InvalidOperationException("取消未生效");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("合成回归通过：两种格式、隐藏数据、合并区域、错误与缓存、5001 行、异常与限制。");
    }

    private static byte[] CreateWorkbook(string extension)
    {
        using IWorkbook book = extension == ".xls" ? new HSSFWorkbook() : new XSSFWorkbook();
        var sheet = book.CreateSheet("原文");
        var row = sheet.CreateRow(0);
        row.CreateCell(0).SetCellValue(" 001 ");
        var number = row.CreateCell(3);
        number.SetCellValue(7);
        var style = book.CreateCellStyle();
        style.DataFormat = book.CreateDataFormat().GetFormat("0000");
        number.CellStyle = style;
        sheet.SetColumnHidden(3, true);
        sheet.AddMergedRegion(new CellRangeAddress(0, 1, 0, 0));
        row = sheet.CreateRow(50);
        row.ZeroHeight = true;
        row.CreateCell(0).SetCellValue(false);
        row.CreateCell(1).SetCellValue(0);
        book.CreateSheet("空白").CreateRow(99).CreateCell(2).CellStyle = style;
        var big = book.CreateSheet("明细");
        for (var i = 0; i < 5001; i++)
            big.CreateRow(i).CreateCell(0).SetCellValue(i + 1);
        book.SetSheetHidden(2, SheetVisibility.Hidden);
        var formulas = book.CreateSheet("公式");
        book.SetSheetHidden(3, SheetVisibility.VeryHidden);
        row = formulas.CreateRow(0);
        var error = row.CreateCell(0);
        error.SetCellFormula("1/0");
        error.SetCellErrorValue(7);
        var cached = row.CreateCell(1);
        cached.SetCellFormula("2+3");
        cached.SetCellValue(42); // 故意与算式不同，验证扫描时没有重新计算。
        row.CreateCell(2).SetCellErrorValue(7);
        if (extension == ".xlsx") formulas.CreateRow(1).CreateCell(0).SetCellFormula("1+1");
        using var stream = new MemoryStream();
        book.Write(stream, leaveOpen: true);
        return stream.ToArray();
    }

    private static void Check(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException($"合成回归失败：{name}");
    }
}
