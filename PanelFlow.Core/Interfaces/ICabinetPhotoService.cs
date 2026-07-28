using PanelFlow.Core.Models;

namespace PanelFlow.Core.Interfaces;

/// <summary>
/// 装配照片服务：文件系统存图 + DB 存元数据。
/// 每柜最多 5 张，单张 ≤ 5MB，仅接受 JPEG/PNG。
/// </summary>
public interface ICabinetPhotoService
{
    Task<List<CabinetPhotoDto>> ListAsync(
        string fabh,
        string unitCode,
        CancellationToken cancellationToken = default);

    Task<CabinetPhotoDto> UploadAsync(
        CabinetPhotoUploadRequest request,
        string uploadedBy,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        long id,
        CancellationToken cancellationToken = default);
}
