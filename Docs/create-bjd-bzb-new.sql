-- ============================================================
-- 包装费费率库（新）- 建表 + 种子
-- 表：BJD_BZB_NEW
-- 用途：FillPrice「计算包装费用」与基础数据「包装费」维护页
-- 说明：与历史表 BJD_BZB 隔离，不改动 PB/汇总引擎所用旧表
-- ============================================================

USE [DKZX_MIS_MSSQL]
GO

IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[BJD_BZB_NEW]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[BJD_BZB_NEW] (
        [XH] INT NOT NULL,
        [ZD] DECIMAL(18,4) NULL,   -- 体积下限 m³
        [ZG] DECIMAL(18,4) NULL,   -- 体积上限 m³
        [JG] DECIMAL(18,2) NULL,   -- 单价 p（元/m³）；出口档为固定费
        CONSTRAINT [PK_BJD_BZB_NEW] PRIMARY KEY CLUSTERED ([XH] ASC)
    );
    PRINT N'表 BJD_BZB_NEW 创建成功';
END
ELSE
BEGIN
    PRINT N'表 BJD_BZB_NEW 已存在，跳过创建';
END
GO

-- 可重复执行：清空后按纸质「包装费计算表」重灌
DELETE FROM dbo.BJD_BZB_NEW;
GO

INSERT INTO dbo.BJD_BZB_NEW (XH, ZD, ZG, JG) VALUES
 (1,  0.1,  0.3,  472),
 (2,  0.3,  0.5,  448),
 (3,  0.5,  0.7,  431),
 (4,  0.7,  0.9,  413),
 (5,  0.9,  1.1,  395),
 (6,  1.1,  1.3,  378),
 (7,  1.3,  1.5,  360),
 (8,  1.5,  1.7,  342),
 (9,  1.7,  1.9,  325),
 (10, 1.9,  2.1,  307),
 (11, 2.1,  2.3,  289),
 (12, 2.3,  2.5,  271),
 (13, 2.5,  2.7,  254),
 (14, 2.7,  9999, 236),   -- 2.7 以上
 (15, NULL, NULL, 760),  -- 出口包装（固定费/柜；体积查表跳过）
 (16, NULL, NULL, 560);  -- 出口包装不出口
GO

PRINT N'BJD_BZB_NEW 种子数据已写入 16 行';
GO
