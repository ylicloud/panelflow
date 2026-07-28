IF OBJECT_ID(N'dbo.CABINET_STATUS', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CABINET_STATUS
    (
        Id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Fabh NVARCHAR(20) NOT NULL,
        UnitCode NVARCHAR(20) NOT NULL,

        AssignedAssembler NVARCHAR(50) NULL,
        AssignedInspector NVARCHAR(50) NULL,

        PurchaseOrdered BIT NOT NULL CONSTRAINT DF_CABINET_STATUS_PurchaseOrdered DEFAULT(0),
        PurchaseOrderedAt DATETIME NULL,
        PurchaseOrderedBy NVARCHAR(50) NULL,

        ArrivalChecked BIT NOT NULL CONSTRAINT DF_CABINET_STATUS_ArrivalChecked DEFAULT(0),
        ArrivalCheckedAt DATETIME NULL,
        ArrivalCheckedBy NVARCHAR(50) NULL,

        AssemblyProgress INT NOT NULL CONSTRAINT DF_CABINET_STATUS_AssemblyProgress DEFAULT(0),
        AssemblyNote NVARCHAR(500) NULL,
        AssemblyDone BIT NOT NULL CONSTRAINT DF_CABINET_STATUS_AssemblyDone DEFAULT(0),
        AssemblyDoneAt DATETIME NULL,
        AssemblyDoneBy NVARCHAR(50) NULL,

        QcNote NVARCHAR(500) NULL,
        QcDone BIT NOT NULL CONSTRAINT DF_CABINET_STATUS_QcDone DEFAULT(0),
        QcDoneAt DATETIME NULL,
        QcDoneBy NVARCHAR(50) NULL,

        ShipDone BIT NOT NULL CONSTRAINT DF_CABINET_STATUS_ShipDone DEFAULT(0),
        ShipDoneAt DATETIME NULL,
        ShipDoneBy NVARCHAR(50) NULL,

        CreatedAt DATETIME NOT NULL CONSTRAINT DF_CABINET_STATUS_CreatedAt DEFAULT(GETDATE())
    );

    CREATE UNIQUE INDEX UX_CABINET_STATUS_Fabh_UnitCode ON dbo.CABINET_STATUS(Fabh, UnitCode);
END;
