using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using PanelFlow.Core.Models.QuickQuote;
using static PanelFlow.Core.Services.QuickQuote.BomColumnDetector;

namespace PanelFlow.Core.Services.QuickQuote;

/// <summary>只解释清点快照。每个非空源行恰有一条判断，所有判断均非最终导入决定。</summary>
public static partial class BomWorkbookDetector
{
    public static BomDetectedFile Detect(BomFileScan file)
    {
        if (file.Status != BomScanStatus.Complete || file.Workbook is not { } book ||
            book.Sheets.Length != file.SheetCount)
            throw new ArgumentException("只允许识别完整清点的工作簿。", nameof(file));
        var path = file.RelativePath.Replace('\\', '/');
        var stem = Path.GetFileNameWithoutExtension(path);
        var fileCode = Code(stem);
        var singlePage = book.NonEmptySheetCount == 1;
        return new(file.RelativePath, file.Sha256,
            [.. book.Sheets.Select(s => DetectSheet(s, path, fileCode, singlePage))]);
    }

    private static BomDetectedSheet DetectSheet(BomSheet sheet, string path, string? fileCode, bool singlePage)
    {
        if (sheet.Rows.IsEmpty)
            return new(sheet.SheetNo, sheet.Name, BomSheetRole.Empty, [], [], [], []);
        var findings = new List<BomFinding>();
        var sheetCode = Code(sheet.Name);
        if (sheet.Visibility != BomSheetVisibility.Visible)
            findings.Add(new(BomIssue.Hidden, "工作表已隐藏，需确认是否纳入"));
        if (Scope(path) is { } scope)
            findings.Add(new(BomIssue.SupplyScope, $"文件名或路径提示：{scope}"));
        if (Scope(sheet.Name) is { } sheetScope)
            findings.Add(new(BomIssue.SupplyScope, $"页名提示：{sheetScope}"));

        var source = sheet.Rows;
        var headers = FindHeaders(source);
        var mappings = new List<BomMapping>();
        var firstHeader = headers.Count == 0 ? source.Length : headers[0].Index;
        var prefix = source.Take(firstHeader).Where(r => !IsNote(r) && Section(r) == null).ToArray();
        if (WithoutHeader(prefix, findings) is { } inferred) mappings.Add(inferred);
        var headerRows = new HashSet<int>();
        for (var i = 0; i < headers.Count; i++)
        {
            var h = headers[i];
            var next = i + 1 < headers.Count ? headers[i + 1].Index : source.Length;
            for (int j = h.Index; j < h.Index + h.Height; j++) headerRows.Add(source[j].RowNo);
            var data = source[(h.Index + h.Height)..next];
            mappings.Add(FromHeader(h, source[h.Index].RowNo, source[next - 1].RowNo,
                data, sheetCode, fileCode, findings));
        }

        var rows = new List<BomDetectedRow>(source.Length);
        var segment = -1;
        string? section = null;
        var unmapped = new HashSet<(int Segment, int Column)>();
        var summary = sheet.Name.Contains("汇总") || source.Take(firstHeader)
            .Any(r => r.Cells.Length == 1 && r.Cells[0].DisplayText.Contains("汇总表"));
        foreach (var row in source)
        {
            while (segment + 1 < mappings.Count && mappings[segment + 1].FirstRow <= row.RowNo) segment++;
            var map = segment >= 0 && row.RowNo <= mappings[segment].LastRow ? mappings[segment] : null;
            if (row.IsHidden || row.Cells.Any(c => c.IsHidden))
                findings.Add(new(BomIssue.Hidden, "存在隐藏行或隐藏列", row.RowNo));
            foreach (var c in row.Cells)
            {
                if (c.Formula != null || c.Kind == BomValueKind.Error)
                    findings.Add(new(BomIssue.FormulaOrError, "公式缓存或错误值需核实", row.RowNo, c.ColumnNo));
                if (Scope(c.DisplayText) is { } hint)
                    findings.Add(new(BomIssue.SupplyScope, hint, row.RowNo, c.ColumnNo));
                if (CustomerSupply().Match(c.DisplayText) is { Success: true } supply)
                    findings.Add(new(BomIssue.CustomerSupply, $"含“{supply.Value}”，请核实采购属性",
                        row.RowNo, c.ColumnNo, supply.Value));
            }

            if (headerRows.Contains(row.RowNo))
                rows.Add(new(row.RowNo, BomRowRole.Header));
            else if (Section(row) is { } code)
            {
                section = code;
                rows.Add(new(row.RowNo, BomRowRole.CabinetTitle));
            }
            else if (IsNote(row))
                rows.Add(new(row.RowNo, BomRowRole.Note));
            else if (row.Cells[0].DisplayText.Trim().TrimEnd(':', '：') is "小计" or "合计" or "总计")
            {
                rows.Add(new(row.RowNo, BomRowRole.Total));
                findings.Add(new(BomIssue.Summary, "疑似合计行，核实计数来源", row.RowNo));
            }
            else if (map == null || !row.Cells.Any(c => map.Columns.Values.Contains(c.ColumnNo)))
            {
                rows.Add(new(row.RowNo, BomRowRole.Unknown));
                findings.Add(new(BomIssue.UnknownRow, "无法确定该行用途，请指定映射或行类型", row.RowNo));
            }
            else
            {
                foreach (var c in row.Cells)
                    if (!map.Columns.Values.Contains(c.ColumnNo) && unmapped.Add((segment, c.ColumnNo)))
                        findings.Add(new(BomIssue.UnmappedColumn, "该区段存在未映射的数据列", row.RowNo, c.ColumnNo));
                var component = ReadComponent(row, map, section, sheetCode, singlePage ? fileCode : null, findings);
                rows.Add(new(row.RowNo, BomRowRole.Detail, component));
            }
        }

        var details = rows.Where(r => r.Component != null).ToList();
        var units = details.Where(r => r.Component!.Cabinet != null)
            .GroupBy(r => r.Component!.Cabinet!, StringComparer.OrdinalIgnoreCase)
            .Select(g => new BomUnitCandidate(g.Key, [.. g.Select(r => r.RowNo)])).ToImmutableArray();
        if (units.Length > 1)
            findings.Add(new(BomIssue.MultipleCabinets, "同页有多个柜号，按源行建议分柜，请确认边界"));
        if (units.Length == 1)
        {
            var code = units[0].Code;
            if (sheetCode != null && !SameCode(code, sheetCode))
            {
                // 只有完整前缀一致时才允许作为同类后缀集中核对，绝不去掉前导数字。
                var suffix = ExportSuffix().Match(sheetCode);
                if (suffix.Success && SameCode(code, sheetCode[..suffix.Index]))
                    findings.Add(new(BomIssue.SheetSuffix, $"页名 {sheet.Name} 可能带导出后缀，建议采用柜号 {code}",
                        Evidence: suffix.Value));
                else
                    findings.Add(new(BomIssue.CabinetConflict, $"柜号 {code} 与页名 {sheet.Name} 不一致"));
            }
            if (singlePage && fileCode != null && !SameCode(code, fileCode))
                findings.Add(new(BomIssue.CabinetConflict, $"柜号 {code} 与文件编号 {fileCode} 不一致"));
        }
        if (details.Count == 1) findings.Add(new(BomIssue.SingleDetail, "仅一条明细，保留并核实"));
        if (details.Count == 0) findings.Add(new(BomIssue.NoDetail, "非空页未识别到明细，需确认用途"));
        if (summary) findings.Add(new(BomIssue.Summary, "疑似项目汇总页，不与分柜明细直接相加"));

        // 仅同柜、同标识且全字段一致时提示。序号不参与比对，型号括号保持原样。
        foreach (var group in details.Where(r => r.Component!.Cabinet != null)
                     .GroupBy(r => r.Component).Where(g => g.Count() > 1))
            findings.Add(new(BomIssue.RepeatedDetail,
                $"疑似重复明细：第 {string.Join("、", group.Select(r => r.RowNo))} 行，未合并", group.First().RowNo));

        var role = summary ? BomSheetRole.Summary :
            details.Count == 0 ? (rows.All(r => r.Role == BomRowRole.Note) ? BomSheetRole.Note : BomSheetRole.Unknown) :
            rows.Any(r => r.Role is BomRowRole.Unknown or BomRowRole.Total) || units.Length > 1
                ? BomSheetRole.Mixed : BomSheetRole.Detail;
        return new(sheet.SheetNo, sheet.Name, role, [.. mappings], [.. rows], units, [.. findings]);
    }

    private static BomComponent ReadComponent(BomSourceRow row, BomMapping map, string? section,
        string? sheetCode, string? fileCode, List<BomFinding> findings)
    {
        int Column(BomField field) => map.Columns.GetValueOrDefault(field);
        string? Get(BomField field) => Value(row, Column(field));
        BomSourceCell? Cell(BomField field) => row.Cells.FirstOrDefault(c => c.ColumnNo == Column(field));
        var cabinet = Get(BomField.Cabinet);
        var origin = cabinet != null ? BomCabinetSource.Column : BomCabinetSource.None;
        if (cabinet == null && !map.Columns.ContainsKey(BomField.Cabinet))
        {
            cabinet = section ?? sheetCode ?? fileCode;
            origin = section != null ? BomCabinetSource.Section : sheetCode != null ? BomCabinetSource.Sheet :
                fileCode != null ? BomCabinetSource.File : BomCabinetSource.None;
        }
        if (cabinet == null)
            findings.Add(new(BomIssue.MissingCabinet, "缺少可靠柜号，需分配该行", row.RowNo));
        else if (section != null && !SameCode(cabinet, section))
            findings.Add(new(BomIssue.CabinetConflict, $"柜号与区段标题 {section} 不一致", row.RowNo));

        var name = Get(BomField.Name);
        var spec = Get(BomField.Spec);
        if (name == null && spec == null)
            findings.Add(new(BomIssue.MissingIdentity, "名称和型号均缺失，不补造", row.RowNo));
        else if (name == null || spec == null)
            findings.Add(new(BomIssue.PartialIdentity, "仅有名称或型号，请复核", row.RowNo));
        if (Cell(BomField.Spec)?.Kind == BomValueKind.Number)
            findings.Add(new(BomIssue.NumericSpec, "数值型型号，请核对前导零和精度", row.RowNo, Column(BomField.Spec)));

        var quantity = ParseQuantity(Cell(BomField.Quantity), out var suffix);
        var unit = Get(BomField.Unit);
        if (unit != null && suffix != null && !unit.Equals(suffix, StringComparison.OrdinalIgnoreCase))
        {
            findings.Add(new(BomIssue.UnitConflict, $"数量后缀 {suffix} 与单位 {unit} 冲突", row.RowNo));
            unit = null;
        }
        else unit ??= suffix;
        if (quantity == null)
            findings.Add(new(BomIssue.InvalidQuantity, "数量缺失、非正数、超精度或公式未核实", row.RowNo));
        else if (quantity % 1 != 0 && unit is not ("米" or "m" or "M" or "kg" or "千克"))
            findings.Add(new(BomIssue.FractionalQuantity, "请确认该单位能否使用小数", row.RowNo));
        return new(cabinet, origin, Get(BomField.Tag), Get(BomField.Placement), name, spec, quantity,
            unit, Get(BomField.Manufacturer), Get(BomField.Remark));
    }

    private static decimal? ParseQuantity(BomSourceCell? cell, out string? unit)
    {
        unit = null;
        if (cell is not { Formula: null, Kind: BomValueKind.Number or BomValueKind.Text, RawValue: { } raw })
            return null;
        var match = Amount().Match(raw.Trim());
        if (!match.Success) return null;
        if (match.Groups[2].Success) unit = match.Groups[2].Value;
        var digits = match.Groups[1].Value.TrimEnd('0');
        if (digits.Contains('.') && digits.Length - digits.IndexOf('.') > 5) return null;
        if (!decimal.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value) || value is <= 0 or >= 100_000_000_000_000m) return null;
        // 避免把日期序列、百分数或经过显示舍入的值当成真实用量。
        if (cell.Kind == BomValueKind.Number &&
            (!decimal.TryParse(cell.DisplayText, NumberStyles.Number, CultureInfo.InvariantCulture, out var displayed)
             || displayed != value)) return null;
        return value;
    }

    private static bool IsNote(BomSourceRow row) =>
        row.Cells.Length <= 2 && NotePrefix().IsMatch(row.Cells[0].DisplayText.Trim()) ||
        row.Cells.Length == 1 && Scope(row.Cells[0].DisplayText) != null;

    private static string? Section(BomSourceRow row)
    {
        if (row.Cells.Length is not (1 or 2)) return null;
        var text = string.Join(" ", row.Cells.Select(c => c.DisplayText.Trim()));
        var match = SectionTitle().Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? Code(string text)
    {
        text = text.Trim().TrimEnd('.');
        if (GenericSheet().IsMatch(text)) return null;
        return UnitCode().IsMatch(text) || text.EndsWith('柜') || text.EndsWith('台') ||
            text.EndsWith('箱') || text.EndsWith('盒') ? text : null;
    }

    private static string? Scope(string text)
    {
        if (text.Contains("只提供元件") || text.Contains("仅供元件") || text.Contains("只供元件"))
            return text.Contains("标牌") || text.Contains("铭牌") ? "仅供元件＋标牌" : "仅供元件";
        if (text.Contains("仅供壳体") || text.Contains("只提供壳体")) return "仅供壳体";
        if (text.Contains("仅加工") || text.Contains("只加工") || text.Contains("仅安装")) return "加工安装范围需确认";
        return text.Contains("不含") || text.Contains("供货范围") ? "特殊供货范围需确认" : null;
    }

    [GeneratedRegex(@"^([0-9]+(?:\.[0-9]+)?)\s*(只|套|个|件|台|米|根|组|块|对|箱|支|千克|kg|pcs|m)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Amount();
    [GeneratedRegex(@"^(项目名称|项目编号|工程名称|工程编号|项目号|说明[:：]|备注[:：]|封面|项目[:：])")]
    private static partial Regex NotePrefix();
    [GeneratedRegex(@"^(?:柜号|控制柜|单元号)\s*[:： ]\s*(\S+)$")]
    private static partial Regex SectionTitle();
    [GeneratedRegex(@"^(?:sheet|工作表|page)\s*\d*$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericSheet();
    [GeneratedRegex(@"^\+?[0-9]*[a-zA-Z]+[-_]*[0-9]+[a-zA-Z0-9_.-]*$")]
    private static partial Regex UnitCode();
    [GeneratedRegex(@"_E[0-9]+$", RegexOptions.IgnoreCase)]
    private static partial Regex ExportSuffix();
    [GeneratedRegex("甲供|甲方提供|客户提供|客户自备|客供|提供件|用户提供|业主提供")]
    private static partial Regex CustomerSupply();
}
