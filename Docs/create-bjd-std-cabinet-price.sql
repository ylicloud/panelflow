-- ============================================================
-- 标准柜尺寸固定价 - 建表 + 种子
-- 表：BJD_STD_CABINET_PRICE
-- 用途：FillPrice「计算包装费用」优先按 壳体类型+尺寸 取固定包装总价
-- ============================================================

USE [DKZX_MIS_MSSQL]
GO

IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[BJD_STD_CABINET_PRICE]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[BJD_STD_CABINET_PRICE] (
        [id]              INT NOT NULL,
        [housing_type]    NVARCHAR(50) NOT NULL,   -- FBT柜 / 仿威图柜
        [x_ggxh]          NVARCHAR(50) NOT NULL,   -- 规范化 H*W*D，如 2200*800*600
        [housing_price]   DECIMAL(18,2) NULL,      -- 壳体固定报价（可选）
        [pack_domestic]   DECIMAL(18,2) NULL,      -- 国内包装总价（直接用）
        [pack_export]     DECIMAL(18,2) NULL,      -- 出口包装总价（直接用）
        CONSTRAINT [PK_BJD_STD_CABINET_PRICE] PRIMARY KEY CLUSTERED ([id] ASC)
    );

    CREATE UNIQUE NONCLUSTERED INDEX [UX_BJD_STD_CABINET_PRICE_type_ggxh]
    ON [dbo].[BJD_STD_CABINET_PRICE]([housing_type], [x_ggxh]);

    PRINT N'表 BJD_STD_CABINET_PRICE 创建成功';
END
ELSE
BEGIN
    PRINT N'表 BJD_STD_CABINET_PRICE 已存在，跳过创建';
END
GO

-- 可重复执行：清空后按纸质标准尺寸表重灌
DELETE FROM dbo.BJD_STD_CABINET_PRICE;
GO

INSERT INTO dbo.BJD_STD_CABINET_PRICE
    (id, housing_type, x_ggxh, housing_price, pack_domestic, pack_export)
VALUES
 -- FBT柜
 (1,  N'FBT柜',   N'2200*800*600',  3900,  750,  750),
 (2,  N'FBT柜',   N'2200*800*800',  4200,  750,  750),
 (3,  N'FBT柜',   N'2200*1000*600', 4200,  750,  750),
 (4,  N'FBT柜',   N'2200*1000*800', 4800,  830,  830),
 (5,  N'FBT柜',   N'2200*1200*600', 5200,  850,  850),
 (6,  N'FBT柜',   N'2200*1200*800', 5200,  970,  970),
 (7,  N'FBT柜',   N'2200*1400*600', 5200, 1400, 1400),
 (8,  N'FBT柜',   N'2200*1400*800', 5200, 1400, 1400),
 -- 仿威图柜
 (9,  N'仿威图柜', N'2200*800*800',  5200,  750,  750),
 (10, N'仿威图柜', N'2200*1200*800', 6200,  970,  970),
 (11, N'仿威图柜', N'1000*800*400',  2200,  450,  450),
 (12, N'仿威图柜', N'2200*1400*800', 6800, 1150, 1150),
 (13, N'仿威图柜', N'1300*3200*500', 8600, 1200, 1200);
GO

PRINT N'BJD_STD_CABINET_PRICE 种子已写入 13 行（FBT 8 + 仿威图 5）';
GO
