using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using PanelFlow.Core.Interfaces;
using PanelFlow.Core.Models;
using PanelFlow.Infrastructure.Data;
using PanelFlow.Infrastructure.Entities;
using QRCoder;

namespace PanelFlow.Infrastructure.Services;

public class CabinetQrService : ICabinetQrService
{
    private const string TokenChars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
    private const int TokenLength = 8;

    private readonly ApplicationDbContext _db;
    private readonly string _publicBaseUrl;

    public CabinetQrService(ApplicationDbContext db, IConfiguration configuration)
    {
        _db = db;
        _publicBaseUrl = (configuration["CabinetQr:PublicBaseUrl"] ?? string.Empty).Trim().TrimEnd('/');
    }

    public async Task<CabinetQrLinkDto> GetOrCreateLinkAsync(
        string fabh,
        string unitCode,
        string? createdBy,
        CancellationToken cancellationToken = default)
    {
        var quotationNo = NormalizeFabh(fabh);
        var cabinetCode = NormalizeUnitCode(unitCode);
        await EnsureCabinetExistsAsync(quotationNo, cabinetCode, cancellationToken);

        var existing = await _db.CabinetQrLinks
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.Fabh == quotationNo && x.UnitCode == cabinetCode && x.IsActive,
                cancellationToken);

        if (existing != null)
            return ToDto(existing);

        var entity = new CabinetQrLink
        {
            Token = await GenerateUniqueTokenAsync(cancellationToken),
            Fabh = quotationNo,
            UnitCode = cabinetCode,
            IsActive = true,
            CreatedAt = DateTime.Now,
            CreatedBy = string.IsNullOrWhiteSpace(createdBy) ? null : createdBy.Trim()
        };

        _db.CabinetQrLinks.Add(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return ToDto(entity);
    }

    public async Task<CabinetQrLinkDto?> ResolveTokenAsync(
        string token,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeToken(token);
        if (normalized == null)
            return null;

        var row = await _db.CabinetQrLinks
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Token == normalized && x.IsActive, cancellationToken);

        return row == null ? null : ToDto(row);
    }

    public async Task<CabinetQrViewModel?> BuildViewModelAsync(
        string token,
        bool showAuthorizedFields,
        string loginUrl,
        CancellationToken cancellationToken = default)
    {
        var link = await ResolveTokenAsync(token, cancellationToken);
        if (link == null)
            return null;

        var quotation = await _db.BjfatQuotations
            .AsNoTracking()
            .Where(x => x.fabh == link.Fabh)
            .Select(x => new { x.fabh, x.famc })
            .FirstOrDefaultAsync(cancellationToken);

        if (quotation == null)
            return null;

        var cabinetName = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == link.Fabh)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim()
            })
            .FirstOrDefaultAsync(
                x => x.Code == link.UnitCode,
                cancellationToken);

        var rows = await _db.BjbItems
            .AsNoTracking()
            .Where(x => x.fabh == link.Fabh)
            .Select(x => new
            {
                Code = (x.x_bm ?? string.Empty).Trim(),
                Name = (x.x_mc ?? string.Empty).Trim(),
                Spec = (x.x_ggxh ?? string.Empty).Trim(),
                Unit = (x.x_dw ?? string.Empty).Trim(),
                Price = x.x_bj_dj,
                Qty = x.x_sl,
                FloatRate = x.x_fdds,
                Vendor = (x.x_sccj ?? string.Empty).Trim()
            })
            .ToListAsync(cancellationToken);

        var components = rows
            .Where(x => x.Code.Length == 12
                        && x.Code.StartsWith(link.UnitCode, StringComparison.Ordinal)
                        && x.Code.Substring(4, 4) == "0001")
            .OrderBy(x => x.Code)
            .Select((x, index) =>
            {
                var qty = x.Qty ?? 0m;
                var price = x.Price ?? 0m;
                var floatRate = x.FloatRate ?? 0m;
                var amount = price * (1 + floatRate / 100m) * qty;
                return new CabinetQrComponentRow
                {
                    Seq = index + 1,
                    Name = x.Name,
                    Spec = x.Spec,
                    Unit = x.Unit,
                    Qty = qty,
                    UnitPrice = showAuthorizedFields ? price : null,
                    FloatRate = showAuthorizedFields ? floatRate : null,
                    Vendor = showAuthorizedFields ? x.Vendor : null,
                    Amount = showAuthorizedFields ? amount : null
                };
            })
            .ToList();

        var quotationName = (quotation.famc ?? string.Empty).Trim();
        return new CabinetQrViewModel
        {
            Token = link.Token,
            Fabh = link.Fabh.Trim(),
            QuotationName = string.IsNullOrWhiteSpace(quotationName) ? link.Fabh.Trim() : quotationName,
            UnitCode = link.UnitCode,
            CabinetName = string.IsNullOrWhiteSpace(cabinetName?.Name)
                ? link.UnitCode
                : cabinetName!.Name.Trim(),
            ShowAuthorizedFields = showAuthorizedFields,
            LoginUrl = loginUrl,
            Components = components
        };
    }

    public byte[] GenerateQrPng(string url, int pixelsPerModule = 8)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
        var qrCode = new PngByteQRCode(data);
        return qrCode.GetGraphic(pixelsPerModule);
    }

    private CabinetQrLinkDto ToDto(CabinetQrLink row) => new()
    {
        Token = row.Token,
        Fabh = row.Fabh.Trim(),
        UnitCode = row.UnitCode.Trim(),
        PublicUrl = BuildPublicUrl(row.Token)
    };

    private string BuildPublicUrl(string token)
    {
        if (string.IsNullOrWhiteSpace(_publicBaseUrl))
            return $"/c/{token}";

        return $"{_publicBaseUrl}/c/{token}";
    }

    private async Task EnsureCabinetExistsAsync(
        string fabh,
        string unitCode,
        CancellationToken cancellationToken)
    {
        var quotationExists = await _db.BjfatQuotations
            .AsNoTracking()
            .AnyAsync(x => x.fabh == fabh, cancellationToken);
        if (!quotationExists)
            throw new InvalidOperationException("报价单不存在");

        var cabinetExists = await _db.BjbItems
            .AsNoTracking()
            .AnyAsync(
                x => x.fabh == fabh && (x.x_bm ?? string.Empty).Trim() == unitCode,
                cancellationToken);
        if (!cabinetExists)
            throw new InvalidOperationException("控制柜不存在");
    }

    private async Task<string> GenerateUniqueTokenAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var token = CreateRandomToken();
            var exists = await _db.CabinetQrLinks
                .AsNoTracking()
                .AnyAsync(x => x.Token == token, cancellationToken);
            if (!exists)
                return token;
        }

        throw new InvalidOperationException("无法生成唯一短链标识，请稍后重试");
    }

    private static string CreateRandomToken()
    {
        Span<char> buffer = stackalloc char[TokenLength];
        Span<byte> randomBytes = stackalloc byte[TokenLength];
        RandomNumberGenerator.Fill(randomBytes);
        for (var i = 0; i < TokenLength; i++)
            buffer[i] = TokenChars[randomBytes[i] % TokenChars.Length];
        return new string(buffer);
    }

    private static string NormalizeFabh(string fabh)
    {
        var value = (fabh ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("报价单编号不能为空", nameof(fabh));
        return value;
    }

    private static string NormalizeUnitCode(string unitCode)
    {
        var value = (unitCode ?? string.Empty).Trim();
        if (value.Length != 4)
            throw new ArgumentException("控制柜编码必须为 4 位", nameof(unitCode));
        return value;
    }

    private static string? NormalizeToken(string token)
    {
        var value = (token ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
