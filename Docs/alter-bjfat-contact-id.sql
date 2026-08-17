-- 报价单关联客户联系人（KHYLB_CONTACT.Id），可空以兼容历史数据
IF COL_LENGTH(N'dbo.BJFAT', N'contact_id') IS NULL
BEGIN
    ALTER TABLE dbo.BJFAT ADD contact_id INT NULL;
END
GO
