using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace PanelFlow.Infrastructure.Reports;

/// <summary>军标报表基类：A4、页眉页脚、中文字体。</summary>
public abstract class ReportDocumentBase : IDocument
{
    protected const string DocNoPlan = "Q/XZS GZ04.070-2025";
    protected const string DocNoVerify = "Q/XZS GZ04.071-2025";

    private static bool _fontRegistered;

    static ReportDocumentBase()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        RegisterChineseFont();
    }

    public abstract string Title { get; }
    public abstract string DocumentNo { get; }

    public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

    public void Compose(IDocumentContainer container)
    {
        container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.MarginHorizontal(36);
            page.MarginVertical(28);
            page.DefaultTextStyle(x => x.FontSize(9).FontFamily(GetFontFamily()));

            page.Header().Element(ComposeHeader);
            page.Content().Element(ComposeContent);
            page.Footer().Element(ComposeFooter);
        });
    }

    protected abstract void ComposeContent(IContainer container);

    protected virtual void ComposeHeader(IContainer container)
    {
        container.Column(col =>
        {
            col.Item().AlignCenter().Text(Title).FontSize(14).Bold();
            col.Item().PaddingTop(4).Row(row =>
            {
                row.RelativeItem().Text($"编号：{DocumentNo}").FontSize(8);
                row.RelativeItem().AlignRight().Text($"打印日期：{DateTime.Now:yyyy-MM-dd}").FontSize(8);
            });
            col.Item().PaddingTop(6).LineHorizontal(0.5f);
        });
    }

    protected virtual void ComposeFooter(IContainer container)
    {
        container.Column(col =>
        {
            col.Item().LineHorizontal(0.5f);
            col.Item().PaddingTop(4).Row(row =>
            {
                row.RelativeItem().Text("编制：____________").FontSize(8);
                row.RelativeItem().AlignCenter().Text("审核：____________").FontSize(8);
                row.RelativeItem().AlignRight().Text("单位负责人：____________").FontSize(8);
            });
            col.Item().PaddingTop(2).AlignCenter().Text(text =>
            {
                text.Span("第 ").FontSize(8);
                text.CurrentPageNumber().FontSize(8);
                text.Span(" / ").FontSize(8);
                text.TotalPages().FontSize(8);
                text.Span(" 页").FontSize(8);
            });
        });
    }

    protected static IContainer CellStyle(IContainer c) =>
        c.Border(0.5f).BorderColor(Colors.Grey.Medium).Padding(3);

    protected static IContainer HeaderCellStyle(IContainer c) =>
        CellStyle(c).Background(Colors.Grey.Lighten3).DefaultTextStyle(x => x.Bold());

    private static string _registeredFamily = "Arial";

    private static void RegisterChineseFont()
    {
        if (_fontRegistered) return;

        // Windows: 从系统 Fonts 目录挑一个中文字体
        var winFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var winCandidates = new (string File, string Family)[]
        {
            ("msyh.ttc",   "Microsoft YaHei"),
            ("msyhbd.ttc", "Microsoft YaHei"),
            ("simhei.ttf", "SimHei"),
            ("simsun.ttc", "SimSun")
        };
        foreach (var (file, family) in winCandidates)
        {
            if (TryRegister(Path.Combine(winFonts, file), family)) return;
        }

        // Linux: 常见的中文字体安装路径（fonts-noto-cjk / wqy-zenhei / wqy-microhei）
        var linuxCandidates = new (string Path, string Family)[]
        {
            ("/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc",     "Noto Sans CJK SC"),
            ("/usr/share/fonts/opentype/noto/NotoSerifCJK-Regular.ttc",    "Noto Serif CJK SC"),
            ("/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc",               "WenQuanYi Zen Hei"),
            ("/usr/share/fonts/truetype/wqy/wqy-microhei.ttc",             "WenQuanYi Micro Hei"),
            ("/usr/share/fonts/truetype/arphic/uming.ttc",                 "AR PL UMing CN")
        };
        foreach (var (path, family) in linuxCandidates)
        {
            if (TryRegister(path, family)) return;
        }
    }

    private static bool TryRegister(string path, string family)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var stream = File.OpenRead(path);
            FontManager.RegisterFont(stream);
            _registeredFamily = family;
            _fontRegistered = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string GetFontFamily()
    {
        RegisterChineseFont();
        return _fontRegistered ? _registeredFamily : "Arial";
    }
}
