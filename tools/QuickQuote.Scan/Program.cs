using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PanelFlow.Core.Models.QuickQuote;
using PanelFlow.Core.Services.QuickQuote;
using PanelFlow.Infrastructure.Services;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
if (args.Length == 0)
{
    ScanChecks.Run();
    DetectionChecks.Run();
    return 0;
}
if (args is not ["--scan" or "--detect" or "--verify-samples", var directory] || !Directory.Exists(directory))
{
    Console.Error.WriteLine("无参数：合成回归；--scan 目录：逐页清点；--detect 目录：识别与待核对项；--verify-samples 目录：核对样例基线。");
    return 2;
}

var verify = args[0] == "--verify-samples";
var root = Path.GetFullPath(directory);
var paths = Directory.EnumerateFiles(root, "*", new EnumerationOptions
{
    RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint
}).Where(BomWorkbookScanner.IsCandidate).Order(StringComparer.Ordinal).ToArray();
if (paths.Length == 0)
{
    Console.Error.WriteLine("目录中没有可清点的 .xls 或 .xlsx 文件。");
    return 1;
}
var scanner = new BomWorkbookScanner(new());
var results = new List<BomFileScan>();
var watch = Stopwatch.StartNew();
foreach (var path in paths)
{
    var result = scanner.Scan(Path.GetRelativePath(root, path), () => File.OpenRead(path));
    results.Add(result);
    if (result.Workbook is not { } book)
    {
        Console.WriteLine($"{result.RelativePath}：{result.Status} {result.Reason}");
        continue;
    }
    if (args[0] != "--scan") continue;
    Console.WriteLine($"{result.RelativePath}：共 {result.SheetCount} 页，非空 {book.NonEmptySheetCount} 页，{book.NonEmptyRowCount} 行");
    foreach (var sheet in book.Sheets)
        Console.WriteLine($"  {sheet.SheetNo}. {sheet.Name} [{sheet.Visibility}] 非空 {sheet.Rows.Length} 行");
}
watch.Stop();

var complete = results.Where(r => r.Status == BomScanStatus.Complete).ToArray();
var failed = results.Count - complete.Length;
var books = complete.Select(r => r.Workbook!).ToArray();
var sheets = books.SelectMany(b => b.Sheets).ToArray();
var rows = sheets.SelectMany(s => s.Rows).ToArray();
var cells = rows.SelectMany(r => r.Cells).ToArray();
var xls = books.Count(b => b.Format == ".xls");
var nonEmpty = sheets.Count(s => !s.Rows.IsEmpty);
var single = books.Count(b => b.NonEmptySheetCount == 1);
Console.WriteLine($"Excel 清单 {results.Count} 份，成功 {books.Length}（xls {xls}，xlsx {books.Length - xls}），待处理 {failed}；扫描耗时 {watch.ElapsedMilliseconds} ms");
Console.WriteLine($"工作表 {sheets.Length}，非空 {nonEmpty}，空白 {sheets.Length - nonEmpty}；仅一页非空的工作簿 {single} 份");
Console.WriteLine($"原始非空行 {rows.Length}，保留单元格 {cells.Length}，公式 {cells.Count(c => c.Formula != null)}，错误 {cells.Count(c => c.Kind == BomValueKind.Error)}");
Console.WriteLine($"隐藏页 {sheets.Count(s => s.Visibility != BomSheetVisibility.Visible)}，隐藏非空行 {rows.Count(r => r.IsHidden)}，合并区域 {sheets.Sum(s => s.MergedRanges.Length)}");
var copies = complete.GroupBy(r => r.Sha256).Where(group => group.Count() > 1).ToArray();
Console.WriteLine($"二进制完全相同 {copies.Length} 组；仅提示，不排除任何工作簿。");
if (verify || args[0] == "--detect")
{
    watch.Restart();
    var detection = BomBatchDetector.Detect(complete);
    watch.Stop();
    Console.WriteLine($"M2 规则识别与批次比较耗时 {watch.ElapsedMilliseconds} ms");
    DetectionReport.Print(detection, verbose: !verify);
    if (verify && failed == 0)
    {
        try { DetectionChecks.VerifySamples(detection, complete); }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
if (!verify)
{
    foreach (var group in copies)
        Console.WriteLine($"  {string.Join("、", group.Select(r => r.RelativePath))}");
    return failed == 0 && books.Length != 0 ? 0 : 1;
}

// 仅用于这批固定样例的统计对照。以下分组不改变扫描结果，也不是导入时的去重策略。
var distinct = books.DistinctBy(b => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(b)))).ToArray();
var distinctPages = distinct.Sum(b => b.NonEmptySheetCount);
Console.WriteLine($"按清点内容分组：{distinct.Length} 份不同工作簿，非空 {distinctPages} 页，非空原始行 {distinct.Sum(b => b.NonEmptyRowCount)}。");
var errors = new List<string>();
void Expect(bool condition, string message)
{
    if (!condition) errors.Add(message);
}
Expect(books.Length == 144 && xls == 79 && failed == 0, "144 份（79 xls + 65 xlsx）均应读取成功");
Expect(sheets.Length == 571 && nonEmpty == 383 && single == 119, "571 页、383 非空、119 份只有一页非空");
Expect(rows.Length == 7163 && cells.Length == 49932 && sheets.Sum(s => s.MergedRanges.Length) == 108,
    "7163 个非空原始行、49932 个单元格及 108 个合并区域");
Expect(copies.Length == 9 && copies.All(g => g.Count() == 2), "9 对完全相同的工作簿应全部保留");
Expect(distinct.Length == 135 && distinctPages == 299, "按内容比较后 135 份、299 个非空页");
Expect(complete.All(r => r.SheetCount == r.Workbook!.Sheets.Length && r.Workbook.Sheets
    .Select((s, i) => s.SheetNo == i + 1).All(ok => ok)), "工作表编号完整连续");

BomWorkbook? Find(string name) => complete.FirstOrDefault(r => Path.GetFileName(r.RelativePath) == name)?.Workbook;
bool Has(string name, int rowNo, string text) => Find(name)?.Sheets[0].Rows
    .Any(row => row.RowNo == rowNo && row.Cells.Any(c => c.DisplayText.Contains(text, StringComparison.Ordinal))) == true;
string? At(string name, int rowNo, int columnNo) => Find(name)?.Sheets[0].Rows
    .SingleOrDefault(r => r.RowNo == rowNo)?.Cells.SingleOrDefault(c => c.ColumnNo == columnNo)?.DisplayText;
Expect(At("P101.xls", 1, 4) == "轴流风机" && At("P101.xls", 1, 6) == "2", "无表头首行及数量");
Expect(Has("XB282.xls", 3, "数量") && Has("XB282.xls", 4, "XB282"), "第三行表头与首行数据");
Expect(Has("XB106.xls", 1, "(1390)") && Has("XB106.xls", 2, "(252)"), "括号内容不丢失");
Expect(Has("XB101.xls", 1, "JRL151512"), "保留异常首行");
Expect(Has("T907.xlsx", 7, "提供件") && Has("T907.xlsx", 8, "提供件") && At("T907.xlsx", 11, 6) == "10" &&
    At("T907.xlsx", 11, 4) == null && At("T907.xlsx", 11, 5) == null,
    "保留供货提示与缺项行");
Expect(Find("B系统元件表.xlsx") is { Sheets.Length: 20, NonEmptySheetCount: 19 } b &&
    b.Sheets.Any(s => s.Name == "B202." && s.Rows.Any(r => r.Cells.Any(c => c.DisplayText == "1B202"))),
    "多页表保留页名和柜号差异");
Expect(Find("2625文丰板坯电源Z系统元件表.xls") is { Sheets.Length: 13, NonEmptySheetCount: 12 }, "多页 xls");
Expect(Find("福建鼎信板坯B系统部件汇总表.xlsx") is { Sheets.Length: 27, NonEmptySheetCount: 26 }, "名称含汇总表的多页 xlsx");
foreach (var error in errors) Console.Error.WriteLine($"不符合预期：{error}");
Console.WriteLine(errors.Count == 0 ? "样例清点基线及指定原文检查通过。" : $"未通过 {errors.Count} 项。");
return errors.Count == 0 ? 0 : 1;
