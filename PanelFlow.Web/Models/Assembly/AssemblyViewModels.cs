using PanelFlow.Core.Models;
using PanelFlow.Core.Services;

namespace PanelFlow.Web.Models.Assembly;

public class AssemblyIndexViewModel
{
    public string Fabh { get; set; } = string.Empty;
}

public class CabinetStatusLogViewModel
{
    public string Fabh { get; set; } = string.Empty;
    public string UnitCode { get; set; } = string.Empty;
    public string CabinetName { get; set; } = string.Empty;
    public string QuotationName { get; set; } = string.Empty;
    public List<CabinetStatusLogRow> Logs { get; set; } = new();
}

public class GuestCabinetViewModel
{
    public string Fabh { get; set; } = string.Empty;
    public string QuotationName { get; set; } = string.Empty;
    public string CabinetCode { get; set; } = string.Empty;
    public string CabinetName { get; set; } = string.Empty;
    public CabinetStatusDto Status { get; set; } = new();
}

public class CabinetScanViewModel
{
    public CabinetDetailDto Detail { get; set; } = new();
    public CabinetStatusDto Status { get; set; } = new();
    public List<CabinetPhotoDto> Photos { get; set; } = new();
    public List<CabinetAssignItemDto> MyPurchaseItems { get; set; } = new();
    public List<(string PurchaserName, int ItemCount)> PurchaserSummary { get; set; } = new();

    public string CurrentUserName { get; set; } = string.Empty;
    public string CurrentRoleName { get; set; } = string.Empty;
    public int CurrentRoleJs { get; set; }

    public bool IsAdmin => CurrentRoleName == RoleNames.Admin;
    public bool CanEditPurchase => IsAdmin || CurrentRoleName == RoleNames.Purchaser;
    public bool CanEditArrival => IsAdmin || CurrentRoleName == RoleNames.Warehouse;
    public bool CanEditAssembly => IsAdmin || CurrentRoleName == RoleNames.Assembler;
    public bool CanEditQc => IsAdmin || CurrentRoleName == RoleNames.QualityInspector;
    public bool CanEditShip => IsAdmin || CurrentRoleName == RoleNames.ProductionManager;
    public bool CanUploadPhoto => IsAdmin || CurrentRoleName == RoleNames.Assembler;
    public bool CanDeleteAnyPhoto => IsAdmin;
}

public class CabinetListViewModel
{
    public string Fabh { get; set; } = string.Empty;
    public List<CabinetListRow> Cabinets { get; set; } = new();
    public bool CanEditAssign { get; set; }
}

public class CabinetListRow
{
    public CabinetSummaryDto Cabinet { get; set; } = new();
    public string? AssignedAssembler { get; set; }
    public string? AssignedInspector { get; set; }
    public int PurchaserCount { get; set; }
    public string StageText { get; set; } = "待下单采购";
}

public class CabinetAssignViewModel
{
    public CabinetAssignViewDto View { get; set; } = new();
}

public class CabinetNotFoundViewModel
{
    public string Fabh { get; set; } = string.Empty;
    public string CabinetCode { get; set; } = string.Empty;
}
