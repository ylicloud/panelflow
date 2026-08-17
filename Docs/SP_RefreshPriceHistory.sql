-- ============================================================
-- SP_RefreshPriceHistory 存储过程
-- 功能：每日刷新 STD_PRICE_HISTORY 聚合表
-- 执行频率：SQL Server Agent 每天凌晨 2:00
-- 数据库：SQL Server 2022
-- 依赖：
--   STD_PRICE_SOURCE    有效来源白名单（见 create-std-price-source.sql）
--   STD_PRICE_EXCLUSION 剔除来源表（见 create-std-price-exclusion.sql）
--
-- 口径：
--   - 仅白名单 is_active=1 的报价单参与聚合
--   - 再排除 STD_PRICE_EXCLUSION
--   - 仅 x_bjb_datetime 非空且近 5 年、x_lx=11、x_bj_dj>0
--   - 刷新前：将尚不在白名单、且近 5 年有有效元件价的已成立单 INSERT 为 Established
--     （不复活 is_active=0；口径与 create-std-price-source 种子一致）
--   - 刷新前：白名单中已 dqzt=10 的行 source_type 更新为 Established
-- ============================================================

USE [DKZX_MIS_MSSQL]
GO

CREATE OR ALTER PROCEDURE [dbo].[SP_RefreshPriceHistory]
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @fiveYearsAgo DATETIME = DATEADD(YEAR, -5, GETDATE());

    -- 1) 新已成立单进入白名单（仅 INSERT 缺失 fabh；须近 5 年有有效元件价；不复活已移出）
    INSERT INTO [dbo].[STD_PRICE_SOURCE] (fabh, source_type, is_active, added_by, added_at, updated_at)
    SELECT
        LTRIM(RTRIM(f.fabh)),
        'Established',
        1,
        N'system-established',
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

    -- 2) 已在白名单且现为已成立 → 来源类型改为 Established（不改 is_active）
    UPDATE s
    SET s.source_type = 'Established',
        s.updated_at = GETDATE()
    FROM [dbo].[STD_PRICE_SOURCE] s
    INNER JOIN BJFAT f ON LTRIM(RTRIM(s.fabh)) = LTRIM(RTRIM(f.fabh))
    WHERE f.dqzt = 10
      AND s.source_type <> 'Established';

    -- 3) 聚合
    ;WITH LatestRow AS (
        SELECT
            LTRIM(RTRIM(b.x_wzdh))          AS x_wzdh,
            LTRIM(RTRIM(b.x_ggxh))          AS x_ggxh,
            LTRIM(RTRIM(b.x_mc))            AS x_mc,
            LTRIM(RTRIM(b.x_dw))            AS x_dw,
            LTRIM(RTRIM(b.x_sccj))          AS x_sccj,
            b.x_bj_dj,
            LTRIM(RTRIM(b.fabh))            AS fabh,
            b.x_bjb_datetime,
            ROW_NUMBER() OVER (
                PARTITION BY LTRIM(RTRIM(b.x_wzdh))
                ORDER BY b.x_bjb_datetime DESC, b.fabh DESC
            ) AS rn
        FROM BJB b
        INNER JOIN [dbo].[STD_PRICE_SOURCE] s
            ON LTRIM(RTRIM(b.fabh)) = LTRIM(RTRIM(s.fabh))
           AND s.is_active = 1
        WHERE b.x_wzdh IS NOT NULL
          AND LTRIM(RTRIM(b.x_wzdh)) != ''
          AND b.x_bjb_datetime IS NOT NULL
          AND b.x_bjb_datetime >= @fiveYearsAgo
          AND b.x_lx = 11
          AND b.x_bj_dj > 0
          AND NOT EXISTS (
              SELECT 1 FROM [dbo].[STD_PRICE_EXCLUSION] e
              WHERE LTRIM(RTRIM(e.fabh)) = LTRIM(RTRIM(b.fabh))
                AND (e.x_wzdh IS NULL OR LTRIM(RTRIM(e.x_wzdh)) = LTRIM(RTRIM(b.x_wzdh)))
          )
    ),
    RecentStats AS (
        SELECT
            LTRIM(RTRIM(b.x_wzdh))          AS x_wzdh,
            AVG(b.x_bj_dj)                  AS avg_price,
            COUNT(*)                         AS avg_count,
            MIN(b.x_bj_dj)                  AS min_price,
            MAX(b.x_bj_dj)                  AS max_price
        FROM BJB b
        INNER JOIN [dbo].[STD_PRICE_SOURCE] s
            ON LTRIM(RTRIM(b.fabh)) = LTRIM(RTRIM(s.fabh))
           AND s.is_active = 1
        WHERE b.x_wzdh IS NOT NULL
          AND LTRIM(RTRIM(b.x_wzdh)) != ''
          AND b.x_bjb_datetime IS NOT NULL
          AND b.x_bjb_datetime >= @fiveYearsAgo
          AND b.x_lx = 11
          AND b.x_bj_dj > 0
          AND NOT EXISTS (
              SELECT 1 FROM [dbo].[STD_PRICE_EXCLUSION] e
              WHERE LTRIM(RTRIM(e.fabh)) = LTRIM(RTRIM(b.fabh))
                AND (e.x_wzdh IS NULL OR LTRIM(RTRIM(e.x_wzdh)) = LTRIM(RTRIM(b.x_wzdh)))
          )
        GROUP BY LTRIM(RTRIM(b.x_wzdh))
    ),
    SourceData AS (
        SELECT
            lr.x_wzdh,
            lr.x_ggxh       AS ggxh,
            lr.x_mc,
            lr.x_dw,
            lr.x_sccj,
            lr.x_bj_dj      AS last_price,
            lr.fabh          AS last_fabh,
            lr.x_bjb_datetime AS last_date,
            rs.avg_price,
            rs.avg_count,
            rs.min_price,
            rs.max_price
        FROM LatestRow lr
        LEFT JOIN RecentStats rs ON lr.x_wzdh = rs.x_wzdh
        WHERE lr.rn = 1
    )
    MERGE INTO [dbo].[STD_PRICE_HISTORY] AS target
    USING SourceData AS source
    ON target.x_wzdh = source.x_wzdh

    WHEN MATCHED THEN
        UPDATE SET
            target.ggxh       = source.ggxh,
            target.x_mc       = source.x_mc,
            target.x_dw       = CASE WHEN NULLIF(LTRIM(RTRIM(target.x_dw)), '') IS NOT NULL
                                     THEN target.x_dw ELSE source.x_dw END,
            target.x_sccj     = CASE WHEN NULLIF(LTRIM(RTRIM(target.x_sccj)), '') IS NOT NULL
                                     THEN target.x_sccj ELSE source.x_sccj END,
            target.last_price = source.last_price,
            target.last_fabh  = source.last_fabh,
            target.last_date  = source.last_date,
            target.avg_price  = source.avg_price,
            target.avg_count  = source.avg_count,
            target.min_price  = source.min_price,
            target.max_price  = source.max_price,
            target.updated_at = GETDATE()

    WHEN NOT MATCHED BY TARGET THEN
        INSERT (x_wzdh, ggxh, x_mc, x_dw, x_sccj,
                last_price, last_fabh, last_date,
                avg_price, avg_count, min_price, max_price,
                updated_at)
        VALUES (source.x_wzdh, source.ggxh, source.x_mc, source.x_dw, source.x_sccj,
                source.last_price, source.last_fabh, source.last_date,
                source.avg_price, source.avg_count, source.min_price, source.max_price,
                GETDATE())

    WHEN NOT MATCHED BY SOURCE THEN
        DELETE;

    PRINT N'SP_RefreshPriceHistory 刷新完成，影响行数: ' + CAST(@@ROWCOUNT AS VARCHAR(20));
END
GO
