using Markdig;
using Microsoft.AspNetCore.Hosting;

namespace PanelFlow.Web.Help;

public interface IHelpManualService
{
    string? ResolveManualRoot();
    bool TryLoadMarkdown(string docId, out string markdown, out string title);
    string ToSafeHtml(string markdown);
}

public sealed class HelpManualService : IHelpManualService
{
    private readonly IWebHostEnvironment _env;
    private readonly MarkdownPipeline _pipeline;

    public HelpManualService(IWebHostEnvironment env)
    {
        _env = env;
        _pipeline = new MarkdownPipelineBuilder()
            .UseAdvancedExtensions()
            .UseAutoLinks()
            .Build();
    }

    public string? ResolveManualRoot()
    {
        var candidates = new[]
        {
            Path.Combine(_env.ContentRootPath, "Docs", "user-manual"),
            Path.GetFullPath(Path.Combine(_env.ContentRootPath, "..", "Docs", "user-manual")),
            Path.Combine(AppContext.BaseDirectory, "Docs", "user-manual"),
        };

        foreach (var path in candidates)
        {
            if (Directory.Exists(path) && File.Exists(Path.Combine(path, "README.md")))
                return path;
        }

        return null;
    }

    public bool TryLoadMarkdown(string docId, out string markdown, out string title)
    {
        markdown = string.Empty;
        title = HelpDocumentCatalog.NormalizeDocId(docId);

        if (!HelpDocumentCatalog.TryGetFileName(docId, out var fileName))
            return false;

        var root = ResolveManualRoot();
        if (root is null)
            return false;

        var fullPath = Path.GetFullPath(Path.Combine(root, fileName));
        var rootFull = Path.GetFullPath(root);
        if (!fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
            return false;

        markdown = File.ReadAllText(fullPath);
        title = ExtractTitle(markdown) ?? fileName;
        return true;
    }

    public string ToSafeHtml(string markdown)
    {
        var rewritten = RewriteRelativeMarkdownLinks(markdown);
        return Markdown.ToHtml(rewritten, _pipeline);
    }

    private static string? ExtractTitle(string markdown)
    {
        using var reader = new StringReader(markdown);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                return trimmed[2..].Trim();
        }

        return null;
    }

    /// <summary>
    /// 将手册内相对链接（如 06-fill-price.md、./faq.md）转为 /Help/Topic?doc=...
    /// </summary>
    internal static string RewriteRelativeMarkdownLinks(string markdown)
    {
        // [text](path.md) or [text](./path.md#anchor)
        return System.Text.RegularExpressions.Regex.Replace(
            markdown,
            @"\[([^\]]+)\]\((?:\./)?([^)\s#]+)\.md(#[^)\s]+)?\)",
            m =>
            {
                var text = m.Groups[1].Value;
                var id = HelpDocumentCatalog.NormalizeDocId(m.Groups[2].Value);
                var anchor = m.Groups[3].Success ? m.Groups[3].Value : string.Empty;
                if (!HelpDocumentCatalog.Documents.ContainsKey(id))
                    return m.Value;
                return $"[{text}](/Help/Topic?doc={Uri.EscapeDataString(id)}{anchor})";
            },
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
}
