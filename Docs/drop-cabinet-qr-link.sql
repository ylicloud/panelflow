-- 柜码/扫码短链功能已下线，删除对应表（若存在）。
IF OBJECT_ID(N'dbo.CABINET_QR_LINK', N'U') IS NOT NULL
BEGIN
    DROP TABLE dbo.CABINET_QR_LINK;
END;
