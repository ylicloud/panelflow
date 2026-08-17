-- ============================================================
-- STD_PRICE_SOURCE：历史价格有效来源白名单
-- 聚合公式：白名单 is_active=1 ∩ ¬ STD_PRICE_EXCLUSION
-- 种子/SP 自动纳入已成立：须近 5 年有有效元件价（与 SP 聚合 BJB 口径一致）
-- ============================================================

USE [DKZX_MIS_MSSQL]
GO

IF NOT EXISTS (SELECT * FROM sys.objects WHERE object_id = OBJECT_ID(N'[dbo].[STD_PRICE_SOURCE]') AND type = 'U')
BEGIN
    CREATE TABLE [dbo].[STD_PRICE_SOURCE] (
        [fabh]        VARCHAR(50) NOT NULL,
        [source_type] VARCHAR(20) NOT NULL,   -- Manual | Established
        [is_active]   BIT NOT NULL CONSTRAINT [DF_STD_PRICE_SOURCE_active] DEFAULT (1),
        [added_by]    NVARCHAR(50) NULL,
        [added_at]    DATETIME NOT NULL CONSTRAINT [DF_STD_PRICE_SOURCE_added] DEFAULT (GETDATE()),
        [updated_at]  DATETIME NOT NULL CONSTRAINT [DF_STD_PRICE_SOURCE_upd] DEFAULT (GETDATE()),
        CONSTRAINT [PK_STD_PRICE_SOURCE] PRIMARY KEY CLUSTERED ([fabh])
    );

    PRINT N'表 STD_PRICE_SOURCE 创建成功';
END
ELSE
BEGIN
    PRINT N'表 STD_PRICE_SOURCE 已存在，跳过创建';
END
GO

-- 首次灌入：已成立且近 5 年内有有效元件价的报价单
-- 口径与 SP_RefreshPriceHistory 聚合条件一致（勿灌入过旧、价格已失效的成立单）
DECLARE @fiveYearsAgo DATETIME = DATEADD(YEAR, -5, GETDATE());

INSERT INTO [dbo].[STD_PRICE_SOURCE] (fabh, source_type, is_active, added_by, added_at, updated_at)
SELECT DISTINCT
    LTRIM(RTRIM(f.fabh)),
    'Established',
    1,
    N'system-seed',
    GETDATE(),
    GETDATE()
FROM BJFAT f
WHERE f.dqzt = 10
  AND LTRIM(RTRIM(ISNULL(f.fabh, ''))) <> ''
  AND EXISTS (
      SELECT 1
      FROM BJB b
      WHERE LTRIM(RTRIM(b.fabh)) = LTRIM(RTRIM(f.fabh))
        AND b.x_lx = 11
        AND b.x_bj_dj > 0
        AND b.x_wzdh IS NOT NULL
        AND LTRIM(RTRIM(b.x_wzdh)) <> ''
        AND b.x_bjb_datetime IS NOT NULL
        AND b.x_bjb_datetime >= @fiveYearsAgo
  )
  AND NOT EXISTS (
      SELECT 1 FROM [dbo].[STD_PRICE_SOURCE] s
      WHERE LTRIM(RTRIM(s.fabh)) = LTRIM(RTRIM(f.fabh))
  );

PRINT N'STD_PRICE_SOURCE 已成立种子行数（近5年有效价）: ' + CAST(@@ROWCOUNT AS VARCHAR(20));
GO
