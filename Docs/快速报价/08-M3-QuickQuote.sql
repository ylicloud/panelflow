-- 由 QuickQuote.Drafts --generate-sql 从独立 EF 模型生成。仅在经确认的目标库首次执行。
-- 已存在任一同名对象时停止，不覆盖、不删表、不自动升级。
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
IF DB_ID() <= 4 OR @@TRANCOUNT <> 0 THROW 51000, N'请在独立用户库会话中执行', 1;
IF EXISTS (SELECT 1 FROM sys.objects WHERE schema_id = SCHEMA_ID('dbo') AND name IN ('QQ_BATCH','QQ_CABINET','QQ_DETAIL','QQ_FILE','QQ_GROUP','QQ_HEADER','QQ_ROW_DECISION','QQ_SHEET','QQ_SOURCE_ROW','QQ_STEP_LOG','QQ_TEMPLATE'))
    THROW 51001, N'已存在快速报价对象，请先核对结构，禁止覆盖', 1;
BEGIN TRY
BEGIN TRANSACTION;
CREATE TABLE [dbo].[QQ_BATCH] (
    [BatchId] bigint NOT NULL IDENTITY,
    [BatchNo] nvarchar(40) NOT NULL,
    [Owner] nvarchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL,
    [CreatedAt] datetime2(3) NOT NULL,
    [UpdatedAt] datetime2(3) NOT NULL,
    [State] varchar(24) NOT NULL,
    [ManifestVersion] int NOT NULL,
    [SelectedCount] int NOT NULL,
    [ComparisonsJson] nvarchar(max) NULL,
    [RowVer] rowversion NOT NULL,
    CONSTRAINT [PK_QQ_BATCH] PRIMARY KEY ([BatchId]),
    CONSTRAINT [CK_QQ_BATCH] CHECK (State IN ('Collecting','Scanning','Reviewing','Closed') AND SelectedCount > 0 AND ManifestVersion > 0),
    CONSTRAINT [CK_QQ_BATCH_ComparisonsJson] CHECK (ISJSON([ComparisonsJson]) = 1)
);



CREATE TABLE [dbo].[QQ_TEMPLATE] (
    [TemplateId] bigint NOT NULL IDENTITY,
    [Owner] nvarchar(100) NOT NULL,
    [TemplateKey] uniqueidentifier NOT NULL,
    [Version] int NOT NULL,
    [LayoutHash] binary(32) NOT NULL,
    [MappingJson] nvarchar(max) NOT NULL,
    [Enabled] bit NOT NULL,
    [CreatedAt] datetime2(3) NOT NULL,
    CONSTRAINT [PK_QQ_TEMPLATE] PRIMARY KEY ([TemplateId]),
    CONSTRAINT [CK_QQ_TEMPLATE] CHECK ([Version]>0),
    CONSTRAINT [CK_QQ_TEMPLATE_MappingJson] CHECK (ISJSON([MappingJson]) = 1)
);



CREATE TABLE [dbo].[QQ_FILE] (
    [FileId] bigint NOT NULL IDENTITY,
    [BatchId] bigint NOT NULL,
    [SelectionKey] uniqueidentifier NOT NULL,
    [FileVersion] int NOT NULL,
    [IsCurrent] bit NOT NULL,
    [RelativePath] nvarchar(max) NOT NULL,
    [OriginalName] nvarchar(512) NOT NULL,
    [ByteLength] bigint NOT NULL,
    [Sha256] binary(32) NULL,
    [StorageKey] nvarchar(256) NULL,
    [StoredAt] datetime2(3) NULL,
    [PurgedAt] datetime2(3) NULL,
    [UploadState] varchar(24) NOT NULL,
    [ParseState] varchar(24) NOT NULL,
    [Disposition] varchar(24) NOT NULL,
    [Reason] nvarchar(500) NULL,
    [LayoutHint] varchar(24) NOT NULL,
    [SheetCount] int NULL,
    [ParserVersion] nvarchar(40) NULL,
    [RunId] uniqueidentifier NULL,
    [LeaseUntil] datetime2(3) NULL,
    [Error] nvarchar(1000) NULL,
    CONSTRAINT [PK_QQ_FILE] PRIMARY KEY ([FileId]),
    CONSTRAINT [AK_QQ_FILE_BatchId_FileId] UNIQUE ([BatchId], [FileId]),
    CONSTRAINT [CK_QQ_FILE] CHECK (FileVersion > 0 AND ByteLength > 0 AND Disposition IN ('Pending','Include','Exclude')
AND ParseState IN ('Pending','Running','Complete','Failed')
AND (ParseState <> 'Running' OR (RunId IS NOT NULL AND LeaseUntil IS NOT NULL))
AND (Disposition <> 'Include' OR (ParseState='Complete' AND SheetCount IS NOT NULL AND SheetCount>0 AND Sha256 IS NOT NULL))
AND (Disposition <> 'Exclude' OR Reason IS NOT NULL)),
    CONSTRAINT [FK_QQ_FILE_QQ_BATCH_BatchId] FOREIGN KEY ([BatchId]) REFERENCES [dbo].[QQ_BATCH] ([BatchId])
);



CREATE TABLE [dbo].[QQ_HEADER] (
    [DraftId] bigint NOT NULL IDENTITY,
    [BatchId] bigint NOT NULL,
    [DraftNo] nvarchar(40) NOT NULL,
    [DraftName] nvarchar(256) NOT NULL,
    [CreatedAt] datetime2(3) NOT NULL,
    [UpdatedAt] datetime2(3) NOT NULL,
    [CustomerNo] nvarchar(50) NULL,
    [ContactId] int NULL,
    [RequestedNo] nvarchar(50) NULL,
    [State] varchar(24) NOT NULL,
    [CurrentStep] tinyint NOT NULL,
    [StepStateJson] nvarchar(max) NOT NULL,
    [ContentVersion] int NOT NULL,
    [ConfirmedVersion] int NULL,
    [ConfirmedAt] datetime2(3) NULL,
    [ConfirmedBy] nvarchar(100) NULL,
    [ConfirmedHash] binary(32) NULL,
    [PromotedFabh] char(20) NULL,
    [PromotedAt] datetime2(3) NULL,
    [HeaderSnapshotJson] nvarchar(max) NULL,
    [RowVer] rowversion NOT NULL,
    CONSTRAINT [PK_QQ_HEADER] PRIMARY KEY ([DraftId]),
    CONSTRAINT [AK_QQ_HEADER_BatchId_DraftId] UNIQUE ([BatchId], [DraftId]),
    CONSTRAINT [CK_QQ_HEADER] CHECK (CurrentStep BETWEEN 1 AND 6 AND ContentVersion > 0 AND
((State IN ('Editing','Deleted') AND ConfirmedVersion IS NULL AND ConfirmedHash IS NULL)
  OR (State IN ('Confirmed','Promoted') AND ConfirmedVersion IS NOT NULL AND ConfirmedVersion=ContentVersion
      AND ConfirmedHash IS NOT NULL AND ConfirmedAt IS NOT NULL AND ConfirmedBy IS NOT NULL AND CurrentStep=6))
AND (State <> 'Promoted' OR (PromotedFabh IS NOT NULL AND PromotedAt IS NOT NULL AND HeaderSnapshotJson IS NOT NULL))),
    CONSTRAINT [CK_QQ_HEADER_HeaderSnapshotJson] CHECK (ISJSON([HeaderSnapshotJson]) = 1),
    CONSTRAINT [CK_QQ_HEADER_StepStateJson] CHECK (ISJSON([StepStateJson]) = 1),
    CONSTRAINT [FK_QQ_HEADER_QQ_BATCH_BatchId] FOREIGN KEY ([BatchId]) REFERENCES [dbo].[QQ_BATCH] ([BatchId])
);



CREATE TABLE [dbo].[QQ_SHEET] (
    [SheetId] bigint NOT NULL IDENTITY,
    [BatchId] bigint NOT NULL,
    [FileId] bigint NOT NULL,
    [SheetNo] int NOT NULL,
    [OriginalName] nvarchar(255) NOT NULL,
    [Visibility] varchar(24) NOT NULL,
    [Role] varchar(24) NOT NULL,
    [Disposition] varchar(24) NOT NULL,
    [Reason] nvarchar(500) NULL,
    [NonEmptyCount] int NOT NULL,
    [ContentHash] binary(32) NULL,
    [MappingJson] nvarchar(max) NOT NULL,
    [HintsJson] nvarchar(max) NOT NULL,
    CONSTRAINT [PK_QQ_SHEET] PRIMARY KEY ([SheetId]),
    CONSTRAINT [AK_QQ_SHEET_BatchId_SheetId] UNIQUE ([BatchId], [SheetId]),
    CONSTRAINT [CK_QQ_SHEET] CHECK (SheetNo > 0 AND NonEmptyCount >= 0 AND Disposition IN ('Pending','Include','Exclude')),
    CONSTRAINT [CK_QQ_SHEET_HintsJson] CHECK (ISJSON([HintsJson]) = 1),
    CONSTRAINT [CK_QQ_SHEET_MappingJson] CHECK (ISJSON([MappingJson]) = 1),
    CONSTRAINT [FK_QQ_SHEET_QQ_FILE_BatchId_FileId] FOREIGN KEY ([BatchId], [FileId]) REFERENCES [dbo].[QQ_FILE] ([BatchId], [FileId])
);



CREATE TABLE [dbo].[QQ_GROUP] (
    [GroupId] bigint NOT NULL IDENTITY,
    [BatchId] bigint NOT NULL,
    [DraftId] bigint NOT NULL,
    [ParentGroupId] bigint NULL,
    [Kind] varchar(24) NOT NULL,
    [OriginalPath] nvarchar(max) NULL,
    [SuggestedName] nvarchar(256) NULL,
    [DisplayName] nvarchar(256) NOT NULL,
    [SortOrder] int NOT NULL,
    CONSTRAINT [PK_QQ_GROUP] PRIMARY KEY ([GroupId]),
    CONSTRAINT [AK_QQ_GROUP_BatchId_DraftId_GroupId] UNIQUE ([BatchId], [DraftId], [GroupId]),
    CONSTRAINT [CK_QQ_GROUP] CHECK (ParentGroupId IS NULL OR ParentGroupId <> GroupId),
    CONSTRAINT [FK_QQ_GROUP_QQ_GROUP_BatchId_DraftId_ParentGroupId] FOREIGN KEY ([BatchId], [DraftId], [ParentGroupId]) REFERENCES [dbo].[QQ_GROUP] ([BatchId], [DraftId], [GroupId]),
    CONSTRAINT [FK_QQ_GROUP_QQ_HEADER_BatchId_DraftId] FOREIGN KEY ([BatchId], [DraftId]) REFERENCES [dbo].[QQ_HEADER] ([BatchId], [DraftId])
);



CREATE TABLE [dbo].[QQ_STEP_LOG] (
    [LogId] bigint NOT NULL IDENTITY,
    [BatchId] bigint NOT NULL,
    [DraftId] bigint NOT NULL,
    [Step] tinyint NOT NULL,
    [Action] varchar(24) NOT NULL,
    [Result] varchar(24) NOT NULL,
    [RunId] uniqueidentifier NOT NULL,
    [ContentVersion] int NOT NULL,
    [Actor] nvarchar(100) NOT NULL,
    [OccurredAt] datetime2(3) NOT NULL,
    [Reason] nvarchar(500) NULL,
    [ChangesJson] nvarchar(max) NULL,
    [SummaryJson] nvarchar(max) NULL,
    CONSTRAINT [PK_QQ_STEP_LOG] PRIMARY KEY ([LogId]),
    CONSTRAINT [CK_QQ_STEP_LOG] CHECK ([Step] BETWEEN 1 AND 6),
    CONSTRAINT [CK_QQ_STEP_LOG_ChangesJson] CHECK (ISJSON([ChangesJson]) = 1),
    CONSTRAINT [CK_QQ_STEP_LOG_SummaryJson] CHECK (ISJSON([SummaryJson]) = 1),
    CONSTRAINT [FK_QQ_STEP_LOG_QQ_HEADER_BatchId_DraftId] FOREIGN KEY ([BatchId], [DraftId]) REFERENCES [dbo].[QQ_HEADER] ([BatchId], [DraftId])
);



CREATE TABLE [dbo].[QQ_SOURCE_ROW] (
    [SourceRowId] bigint NOT NULL IDENTITY,
    [BatchId] bigint NOT NULL,
    [SheetId] bigint NOT NULL,
    [ExcelRowNo] int NOT NULL,
    [IsHidden] bit NOT NULL,
    [CellsJson] nvarchar(max) NOT NULL,
    [RowHash] binary(32) NOT NULL,
    CONSTRAINT [PK_QQ_SOURCE_ROW] PRIMARY KEY ([SourceRowId]),
    CONSTRAINT [AK_QQ_SOURCE_ROW_BatchId_SourceRowId] UNIQUE ([BatchId], [SourceRowId]),
    CONSTRAINT [CK_QQ_SOURCE_ROW] CHECK (ExcelRowNo > 0),
    CONSTRAINT [CK_QQ_SOURCE_ROW_CellsJson] CHECK (ISJSON([CellsJson]) = 1),
    CONSTRAINT [FK_QQ_SOURCE_ROW_QQ_SHEET_BatchId_SheetId] FOREIGN KEY ([BatchId], [SheetId]) REFERENCES [dbo].[QQ_SHEET] ([BatchId], [SheetId])
);



CREATE TABLE [dbo].[QQ_CABINET] (
    [CabinetId] bigint NOT NULL IDENTITY,
    [BatchId] bigint NOT NULL,
    [DraftId] bigint NOT NULL,
    [GroupId] bigint NOT NULL,
    [SourceSheetId] bigint NULL,
    [UnitSetId] uniqueidentifier NOT NULL,
    [UnitIndex] int NOT NULL,
    [OriginalCode] nvarchar(max) NULL,
    [ConfirmedName] nvarchar(256) NULL,
    [Ktlx] int NULL,
    [SortOrder] int NOT NULL,
    [EvidenceJson] nvarchar(max) NOT NULL,
    [SupplyScope] varchar(24) NOT NULL,
    [ScopeNote] nvarchar(1000) NULL,
    [ReviewState] varchar(24) NOT NULL,
    [FormalUnitBm] char(4) NULL,
    CONSTRAINT [PK_QQ_CABINET] PRIMARY KEY ([CabinetId]),
    CONSTRAINT [AK_QQ_CABINET_BatchId_DraftId_CabinetId] UNIQUE ([BatchId], [DraftId], [CabinetId]),
    CONSTRAINT [CK_QQ_CABINET] CHECK (UnitIndex > 0 AND (Ktlx IS NULL OR Ktlx BETWEEN 1 AND 5)),
    CONSTRAINT [CK_QQ_CABINET_EvidenceJson] CHECK (ISJSON([EvidenceJson]) = 1),
    CONSTRAINT [FK_QQ_CABINET_QQ_GROUP_BatchId_DraftId_GroupId] FOREIGN KEY ([BatchId], [DraftId], [GroupId]) REFERENCES [dbo].[QQ_GROUP] ([BatchId], [DraftId], [GroupId]),
    CONSTRAINT [FK_QQ_CABINET_QQ_SHEET_BatchId_SourceSheetId] FOREIGN KEY ([BatchId], [SourceSheetId]) REFERENCES [dbo].[QQ_SHEET] ([BatchId], [SheetId])
);



CREATE TABLE [dbo].[QQ_ROW_DECISION] (
    [SourceRowId] bigint NOT NULL,
    [BatchId] bigint NOT NULL,
    [DraftId] bigint NOT NULL,
    [GroupId] bigint NOT NULL,
    [Disposition] varchar(24) NOT NULL,
    [Reason] nvarchar(500) NULL,
    [RecognizedJson] nvarchar(max) NOT NULL,
    [CorrectedJson] nvarchar(max) NULL,
    [DecisionSource] varchar(24) NOT NULL,
    [ReviewState] varchar(24) NOT NULL,
    [DecidedBy] nvarchar(100) NULL,
    [DecidedAt] datetime2(3) NULL,
    [QtyMode] varchar(24) NOT NULL,
    [InputQty] decimal(18,4) NULL,
    [ExpectedUnits] int NULL,
    [Unit] nvarchar(64) NULL,
    CONSTRAINT [PK_QQ_ROW_DECISION] PRIMARY KEY ([SourceRowId]),
    CONSTRAINT [AK_QQ_ROW_DECISION_BatchId_DraftId_SourceRowId] UNIQUE ([BatchId], [DraftId], [SourceRowId]),
    CONSTRAINT [CK_QQ_ROW_DECISION] CHECK (Disposition IN ('Pending','Include','Exclude','NonDetail') AND QtyMode IN ('Unknown','PerUnit','Total')
AND (Disposition NOT IN ('Exclude','NonDetail') OR Reason IS NOT NULL)
AND (Disposition <> 'Include' OR (InputQty IS NOT NULL AND InputQty>0 AND ExpectedUnits IS NOT NULL
    AND ExpectedUnits>0 AND QtyMode <> 'Unknown'))),
    CONSTRAINT [CK_QQ_ROW_DECISION_CorrectedJson] CHECK (ISJSON([CorrectedJson]) = 1),
    CONSTRAINT [CK_QQ_ROW_DECISION_RecognizedJson] CHECK (ISJSON([RecognizedJson]) = 1),
    CONSTRAINT [FK_QQ_ROW_DECISION_QQ_GROUP_BatchId_DraftId_GroupId] FOREIGN KEY ([BatchId], [DraftId], [GroupId]) REFERENCES [dbo].[QQ_GROUP] ([BatchId], [DraftId], [GroupId]),
    CONSTRAINT [FK_QQ_ROW_DECISION_QQ_SOURCE_ROW_BatchId_SourceRowId] FOREIGN KEY ([BatchId], [SourceRowId]) REFERENCES [dbo].[QQ_SOURCE_ROW] ([BatchId], [SourceRowId])
);



CREATE TABLE [dbo].[QQ_DETAIL] (
    [DetailId] bigint NOT NULL IDENTITY,
    [BatchId] bigint NOT NULL,
    [DraftId] bigint NOT NULL,
    [SourceRowId] bigint NOT NULL,
    [CabinetId] bigint NOT NULL,
    [SortOrder] int NOT NULL,
    [Name] nvarchar(max) NULL,
    [Spec] nvarchar(max) NULL,
    [Manufacturer] nvarchar(max) NULL,
    [DeviceTag] nvarchar(max) NULL,
    [Placement] nvarchar(max) NULL,
    [Remark] nvarchar(max) NULL,
    [Unit] nvarchar(64) NULL,
    [Quantity] decimal(18,4) NOT NULL,
    [PurchaseFlag] tinyint NULL,
    [ReviewState] varchar(24) NOT NULL,
    [FormalBm] char(12) NULL,
    [FormalRowHash] binary(32) NULL,
    CONSTRAINT [PK_QQ_DETAIL] PRIMARY KEY ([DetailId]),
    CONSTRAINT [CK_QQ_DETAIL] CHECK (Quantity > 0 AND (PurchaseFlag IS NULL OR PurchaseFlag IN (0,1))),
    CONSTRAINT [FK_QQ_DETAIL_QQ_CABINET_BatchId_DraftId_CabinetId] FOREIGN KEY ([BatchId], [DraftId], [CabinetId]) REFERENCES [dbo].[QQ_CABINET] ([BatchId], [DraftId], [CabinetId]),
    CONSTRAINT [FK_QQ_DETAIL_QQ_ROW_DECISION_BatchId_DraftId_SourceRowId] FOREIGN KEY ([BatchId], [DraftId], [SourceRowId]) REFERENCES [dbo].[QQ_ROW_DECISION] ([BatchId], [DraftId], [SourceRowId])
);



CREATE UNIQUE INDEX [IX_QQ_BATCH_BatchNo] ON [dbo].[QQ_BATCH] ([BatchNo]);



CREATE INDEX [IX_QQ_BATCH_Owner_UpdatedAt] ON [dbo].[QQ_BATCH] ([Owner], [UpdatedAt]);



CREATE INDEX [IX_QQ_CABINET_BatchId_DraftId_GroupId] ON [dbo].[QQ_CABINET] ([BatchId], [DraftId], [GroupId]);



CREATE INDEX [IX_QQ_CABINET_BatchId_SourceSheetId] ON [dbo].[QQ_CABINET] ([BatchId], [SourceSheetId]);



CREATE UNIQUE INDEX [IX_QQ_CABINET_DraftId_UnitSetId_UnitIndex] ON [dbo].[QQ_CABINET] ([DraftId], [UnitSetId], [UnitIndex]);



CREATE INDEX [IX_QQ_DETAIL_BatchId_DraftId_CabinetId] ON [dbo].[QQ_DETAIL] ([BatchId], [DraftId], [CabinetId]);



CREATE INDEX [IX_QQ_DETAIL_BatchId_DraftId_SourceRowId] ON [dbo].[QQ_DETAIL] ([BatchId], [DraftId], [SourceRowId]);



CREATE INDEX [IX_QQ_DETAIL_DraftId_CabinetId_SortOrder] ON [dbo].[QQ_DETAIL] ([DraftId], [CabinetId], [SortOrder]);



CREATE UNIQUE INDEX [IX_QQ_DETAIL_DraftId_FormalBm] ON [dbo].[QQ_DETAIL] ([DraftId], [FormalBm]) WHERE [FormalBm] IS NOT NULL;



CREATE UNIQUE INDEX [IX_QQ_DETAIL_SourceRowId_CabinetId] ON [dbo].[QQ_DETAIL] ([SourceRowId], [CabinetId]);



CREATE INDEX [IX_QQ_FILE_BatchId_IsCurrent_Disposition] ON [dbo].[QQ_FILE] ([BatchId], [IsCurrent], [Disposition]);



CREATE UNIQUE INDEX [IX_QQ_FILE_BatchId_SelectionKey] ON [dbo].[QQ_FILE] ([BatchId], [SelectionKey]) WHERE [IsCurrent] = 1;



CREATE UNIQUE INDEX [IX_QQ_FILE_BatchId_SelectionKey_FileVersion] ON [dbo].[QQ_FILE] ([BatchId], [SelectionKey], [FileVersion]);



CREATE INDEX [IX_QQ_FILE_BatchId_Sha256] ON [dbo].[QQ_FILE] ([BatchId], [Sha256]);



CREATE INDEX [IX_QQ_GROUP_BatchId_DraftId_ParentGroupId] ON [dbo].[QQ_GROUP] ([BatchId], [DraftId], [ParentGroupId]);



CREATE INDEX [IX_QQ_HEADER_BatchId_State_UpdatedAt] ON [dbo].[QQ_HEADER] ([BatchId], [State], [UpdatedAt]);



CREATE UNIQUE INDEX [IX_QQ_HEADER_DraftNo] ON [dbo].[QQ_HEADER] ([DraftNo]);



CREATE INDEX [IX_QQ_HEADER_PromotedFabh] ON [dbo].[QQ_HEADER] ([PromotedFabh]) WHERE [PromotedFabh] IS NOT NULL;



CREATE INDEX [IX_QQ_ROW_DECISION_BatchId_DraftId_GroupId] ON [dbo].[QQ_ROW_DECISION] ([BatchId], [DraftId], [GroupId]);



CREATE UNIQUE INDEX [IX_QQ_ROW_DECISION_BatchId_SourceRowId] ON [dbo].[QQ_ROW_DECISION] ([BatchId], [SourceRowId]);



CREATE INDEX [IX_QQ_ROW_DECISION_DraftId_Disposition_ReviewState] ON [dbo].[QQ_ROW_DECISION] ([DraftId], [Disposition], [ReviewState]);



CREATE INDEX [IX_QQ_SHEET_BatchId_FileId] ON [dbo].[QQ_SHEET] ([BatchId], [FileId]);



CREATE UNIQUE INDEX [IX_QQ_SHEET_FileId_SheetNo] ON [dbo].[QQ_SHEET] ([FileId], [SheetNo]);



CREATE INDEX [IX_QQ_SOURCE_ROW_BatchId_SheetId] ON [dbo].[QQ_SOURCE_ROW] ([BatchId], [SheetId]);



CREATE UNIQUE INDEX [IX_QQ_SOURCE_ROW_SheetId_ExcelRowNo] ON [dbo].[QQ_SOURCE_ROW] ([SheetId], [ExcelRowNo]);



CREATE INDEX [IX_QQ_STEP_LOG_BatchId_DraftId] ON [dbo].[QQ_STEP_LOG] ([BatchId], [DraftId]);



CREATE INDEX [IX_QQ_STEP_LOG_BatchId_RunId] ON [dbo].[QQ_STEP_LOG] ([BatchId], [RunId]);



CREATE INDEX [IX_QQ_STEP_LOG_DraftId_OccurredAt] ON [dbo].[QQ_STEP_LOG] ([DraftId], [OccurredAt]);



CREATE INDEX [IX_QQ_TEMPLATE_Owner_LayoutHash_Enabled] ON [dbo].[QQ_TEMPLATE] ([Owner], [LayoutHash], [Enabled]);



CREATE UNIQUE INDEX [IX_QQ_TEMPLATE_Owner_TemplateKey_Version] ON [dbo].[QQ_TEMPLATE] ([Owner], [TemplateKey], [Version]);
COMMIT;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK;
    THROW;
END CATCH;
