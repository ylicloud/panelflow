using PanelFlow.Core.Models;
using PanelFlow.Core.Models.QuickQuote;

namespace PanelFlow.Core.Interfaces;

public interface IQuickQuoteDraftService
{
    Task<DraftSummary> CreateAsync(LoginUser user, Guid requestId, IReadOnlyList<DraftSelection> manifest, CancellationToken ct = default);
    Task<List<DraftSummary>> ListAsync(LoginUser user, int offset = 0, CancellationToken ct = default);
    Task<DraftSnapshot> GetAsync(LoginUser user, long draftId, CancellationToken ct = default);
    Task<List<DraftRowInfo>> RowsAsync(LoginUser user, long draftId, long sheetId, int afterRow = 0, CancellationToken ct = default);
    Task<DraftSummary> ProcessAsync(LoginUser user, DraftRevision revision, long fileId, Stream? upload, CancellationToken ct = default);
    Task<DraftSummary> ReplaceAsync(LoginUser user, DraftRevision revision, long fileId, long byteLength, bool reuseOriginal, CancellationToken ct = default);
    Task<DraftSummary> ExcludeFailedFileAsync(LoginUser user, DraftRevision revision, long fileId, string reason, CancellationToken ct = default);
    Task<DraftTransfer> MoveRowsAsync(LoginUser user, DraftRevision source, DraftRevision? target,
        IReadOnlyList<long> sourceRowIds, string groupName, CancellationToken ct = default);
    Task<DraftSummary> AddUnitAsync(LoginUser user, DraftRevision revision, long groupId, string name, CancellationToken ct = default);
    Task<DraftSummary> ReviewUnitsAsync(LoginUser user, DraftRevision revision, IReadOnlyList<DraftUnitEdit> edits, CancellationToken ct = default);
    Task<DraftSummary> ReviewRowsAsync(LoginUser user, DraftRevision revision, IReadOnlyList<DraftRowEdit> edits, CancellationToken ct = default);
    Task<DraftSummary> ConfirmAsync(LoginUser user, DraftRevision revision, CancellationToken ct = default);
    Task<DraftSummary> ReopenAsync(LoginUser user, DraftRevision revision, byte step, string reason, CancellationToken ct = default);
}
