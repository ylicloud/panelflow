using PanelFlow.Core.Models.QuickQuote;

namespace PanelFlow.Core.Interfaces;

public interface IBomWorkbookScanner
{
    /// <summary>每个清单项独立扫描。相对路径仅作标识；需要读取时才打开流，由扫描器释放。</summary>
    BomFileScan Scan(string relativePath, Func<Stream> openRead, CancellationToken cancellationToken = default);
}
