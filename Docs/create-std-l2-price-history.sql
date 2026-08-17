-- ============================================================
-- 壳体历史价格库 - 建表
-- 表：STD_L2_PRICE_HISTORY（仅 x_lx=13 壳体）
-- 对照：Docs/database/l2-price-history-design.md
-- ============================================================

USE [DKZX_MIS_MSSQL]
GO

IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[STD_L2_PRICE_HISTORY]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[STD_L2_PRICE_HISTORY] (
        [id]          INT IDENTITY(1,1) PRIMARY KEY,
        [x_lx]        INT NOT NULL,                     -- 固定 13（壳体）
        [x_wzdh]      NVARCHAR(400) NOT NULL,           -- 尺寸指纹，如 2000*800*600
        [ggxh]        NVARCHAR(400) NULL,               -- 原始规格
        [x_mc]        NVARCHAR(100) NULL,
        [x_dw]        VARCHAR(10) NULL,
        [x_sccj]      NVARCHAR(100) NULL,
        [last_price]  DECIMAL(18,4) NOT NULL,
        [last_fabh]   VARCHAR(50) NULL,
        [last_date]   DATETIME NULL,
        [avg_price]   DECIMAL(18,4) NULL,
        [avg_count]   INT DEFAULT 0,
        [min_price]   DECIMAL(18,4) NULL,
        [max_price]   DECIMAL(18,4) NULL,
        [updated_at]  DATETIME DEFAULT GETDATE(),
        CONSTRAINT [CK_STD_L2_PRICE_HISTORY_lx] CHECK ([x_lx] = 13)
    );

    CREATE UNIQUE NONCLUSTERED INDEX [UX_STD_L2_PRICE_HISTORY_lx_wzdh]
    ON [dbo].[STD_L2_PRICE_HISTORY]([x_lx], [x_wzdh]);

    PRINT N'表 STD_L2_PRICE_HISTORY 创建成功';
END
ELSE
BEGIN
    PRINT N'表 STD_L2_PRICE_HISTORY 已存在，跳过创建';
END
GO
