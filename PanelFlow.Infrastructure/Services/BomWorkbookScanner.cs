using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models.QuickQuote;

namespace PanelFlow.Infrastructure.Services;

/// <summary>单个工作簿的离线清点上限。超限整份标记为待处理，不截取部分数据。</summary>
public sealed record BomScanLimits(
    int MaxBytes = 32 * 1024 * 1024,
    long MaxExpandedBytes = 256L * 1024 * 1024,
    int MaxSheets = 512,
    int MaxCells = 1_000_000);

public sealed class BomWorkbookScanner(BomScanLimits limits) : IBomWorkbookScanner
{
    /// <summary>建立清单前过滤，只纳入支持的 Excel 工作簿，不包含 Office 临时文件。</summary>
    public static bool IsCandidate(string path) =>
        !Path.GetFileName(path).StartsWith("~$", StringComparison.Ordinal) &&
        Path.GetExtension(path).ToLowerInvariant() is ".xls" or ".xlsx";

    public BomFileScan Scan(string relativePath, Func<Stream> openRead, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsCandidate(relativePath))
            return new(relativePath, BomScanStatus.UnsupportedFormat, "仅支持非临时的 .xls 和 .xlsx 文件。");
        var extension = Path.GetExtension(relativePath).ToLowerInvariant();

        long? length = null;
        string? hash = null;
        int? sheetCount = null;
        int currentSheet = 0;
        int currentRow = 0;
        BomFileScan Failure(BomScanStatus status, string message) =>
            new(relativePath, status, message, length, hash, sheetCount);

        try
        {
            // 在同一份只读快照上做指纹与解析，兼容不可定位的输入流。
            using var buffer = new MemoryStream();
            using (var source = openRead())
            {
                if (source.CanSeek)
                {
                    length = source.Length - source.Position;
                    if (length > limits.MaxBytes)
                        return Failure(BomScanStatus.LimitExceeded, $"文件超过 {limits.MaxBytes} 字节。");
                }
                var chunk = new byte[81920];
                int read;
                while ((read = source.Read(chunk)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (buffer.Length + read > limits.MaxBytes)
                        return Failure(BomScanStatus.LimitExceeded, $"文件超过 {limits.MaxBytes} 字节。");
                    buffer.Write(chunk, 0, read);
                }
                if (length.HasValue && length != buffer.Length)
                    return Failure(BomScanStatus.ReadFailed, "实际读取长度与文件长度不符。");
            }

            length = buffer.Length;
            var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
            hash = Convert.ToHexString(SHA256.HashData(bytes));
            buffer.Position = 0;
            if (bytes.StartsWith("PK"u8))
            {
                using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
                if (archive.Entries.Sum(entry => entry.Length) > limits.MaxExpandedBytes)
                    return Failure(BomScanStatus.LimitExceeded, $"工作簿展开后超过 {limits.MaxExpandedBytes} 字节。");
                buffer.Position = 0;
            }

            cancellationToken.ThrowIfCancellationRequested();
            using var workbook = WorkbookFactory.Create(buffer);
            sheetCount = workbook.NumberOfSheets;
            if (sheetCount == 0)
                return Failure(BomScanStatus.InvalidWorkbook, "工作簿没有工作表。");
            if (sheetCount > limits.MaxSheets)
                return Failure(BomScanStatus.LimitExceeded, $"工作簿超过 {limits.MaxSheets} 页。");
            var format = workbook is HSSFWorkbook ? ".xls" : ".xlsx";
            if (format != extension)
                return Failure(BomScanStatus.FormatMismatch, $"文件内容为 {format}，与扩展名不符。");

            var formatter = new DataFormatter(CultureInfo.GetCultureInfo("zh-CN"))
            {
                UseCachedValuesForFormulaCells = true
            };
            var sheets = ImmutableArray.CreateBuilder<BomSheet>(sheetCount.Value);
            var cellCount = 0;
            for (var i = 0; i < sheetCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                currentSheet = i + 1;
                currentRow = 0;
                var sheet = workbook.GetSheetAt(i);
                var visibility = workbook.IsSheetVeryHidden(i) ? BomSheetVisibility.VeryHidden :
                    workbook.IsSheetHidden(i) ? BomSheetVisibility.Hidden : BomSheetVisibility.Visible;
                var ranges = ImmutableArray.CreateBuilder<BomMergedRange>(sheet.NumMergedRegions);
                for (var j = 0; j < sheet.NumMergedRegions; j++)
                {
                    var range = sheet.GetMergedRegion(j);
                    ranges.Add(new(range.FirstRow + 1, range.LastRow + 1, range.FirstColumn + 1, range.LastColumn + 1));
                }

                // 物理行包含纯样式行，先与 NPOI 独立计数核对，再发布过滤后的非空行。
                var expectedRows = sheet.PhysicalNumberOfRows;
                var visitedRows = 0;
                var rows = ImmutableArray.CreateBuilder<BomSourceRow>();
                foreach (IRow row in sheet)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    visitedRows++;
                    currentRow = row.RowNum + 1;
                    var physicalCells = row.Cells;
                    if (physicalCells.Count != row.PhysicalNumberOfCells)
                        return Failure(BomScanStatus.Incomplete, $"第 {currentSheet} 页第 {currentRow} 行单元格清点不完整。");
                    if (physicalCells.Count > limits.MaxCells - cellCount)
                        return Failure(BomScanStatus.LimitExceeded,
                            $"第 {currentSheet} 页第 {currentRow} 行超出全簿 {limits.MaxCells} 个物理单元格限制。");
                    cellCount += physicalCells.Count;
                    var cells = ImmutableArray.CreateBuilder<BomSourceCell>();
                    foreach (var cell in physicalCells)
                    {
                        var value = ReadCell(cell, formatter);
                        if (value != null) cells.Add(value);
                    }
                    if (cells.Count > 0)
                        rows.Add(new(currentRow, row.ZeroHeight, cells.ToImmutable()));
                }
                if (visitedRows != expectedRows)
                    return Failure(BomScanStatus.Incomplete, $"第 {currentSheet} 页应读 {expectedRows} 行，实读 {visitedRows} 行。");
                sheets.Add(new(currentSheet, sheet.SheetName, visibility, ranges.MoveToImmutable(), rows.ToImmutable()));
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(relativePath, BomScanStatus.Complete, null, length, hash, sheetCount,
                new(format, workbook.IsDate1904(), sheets.MoveToImmutable()));
        }
        catch (NPOI.EncryptedDocumentException)
        {
            return Failure(BomScanStatus.Encrypted, "工作簿已加密，请提供未加密副本。");
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            // NPOI 的损坏文件异常类型取决于文件格式；只隔离当前文件，不向页面返回客户内容。
            if (hash == null)
                return Failure(BomScanStatus.ReadFailed, $"读取文件失败（{ex.GetType().Name}）。");
            if (currentSheet == 0)
                return Failure(BomScanStatus.InvalidWorkbook, $"无法打开工作簿（{ex.GetType().Name}）。");
            var position = currentRow > 0 ? $"第 {currentRow} 行" : "";
            return Failure(BomScanStatus.Incomplete,
                $"第 {currentSheet} 页{position}未读取完整（{ex.GetType().Name}）。");
        }
    }

    private static BomSourceCell? ReadCell(ICell cell, DataFormatter formatter)
    {
        if (cell.CellType == CellType.Blank) return null;
        var isFormula = cell.CellType == CellType.Formula;
        var formula = isFormula ? cell.CellFormula : null;
        var type = isFormula ? cell.CachedFormulaResultType : cell.CellType;
        // XSSF 在缺少 <v> 时也可能报告数值类型；不得把缺失的计算结果变成 0。
        if (isFormula && cell is XSSFCell xssf && xssf.GetRawValue() is null or "")
            type = CellType.Blank;

        (BomValueKind? kind, string? raw) = type switch
        {
            CellType.String => (BomValueKind.Text, cell.StringCellValue),
            CellType.Numeric => (BomValueKind.Number, cell is XSSFCell number
                ? number.GetRawValue() : cell.NumericCellValue.ToString("R", CultureInfo.InvariantCulture)),
            CellType.Boolean => (BomValueKind.Boolean, cell.BooleanCellValue ? "TRUE" : "FALSE"),
            CellType.Error => (BomValueKind.Error, cell.ErrorCellValue.ToString(CultureInfo.InvariantCulture)),
            CellType.Blank when isFormula => ((BomValueKind?)null, (string?)null),
            _ => throw new InvalidDataException("无法解释单元格类型。")
        };
        if (!isFormula && string.IsNullOrWhiteSpace(raw)) return null;
        var display = kind == null ? "" : formatter.FormatCellValue(cell);
        return new(cell.ColumnIndex + 1, cell.Sheet.IsColumnHidden(cell.ColumnIndex), kind, raw,
            display, formula, kind == BomValueKind.Number ? cell.CellStyle.GetDataFormatString() : null);
    }
}
