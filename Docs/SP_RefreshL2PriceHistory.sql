-- ============================================================
-- SP_RefreshL2PriceHistory（性能优化版）
-- 功能：刷新 STD_L2_PRICE_HISTORY（仅壳体 x_lx=13）
-- 口径：BJFAT.dqzt=10、近 5 年、单价>0、LEN(x_bm)=8、尺寸指纹可解析
--
-- 慢的原因（旧版）：
--   1) 标量 UDF F_NormalizeHousingDim 在 WHERE/SELECT 中对海量 BJB 行逐行调用
--   2) HousingSrc CTE 被 LatestRow + RecentStats 引用两次，易重复计算
--   3) JOIN/过滤上的 LTRIM/RTRIM/LEN 不利于走索引
--
-- 优化：
--   1) 先按廉价条件筛入 #cand（不含 UDF）
--   2) 优先用已回填的 x_wzdh；仅空指纹再调用 UDF 规范化 x_ggxh
--   3) 物化 #src 后只聚合一次
-- ============================================================

USE [DKZX_MIS_MSSQL]
GO

CREATE OR ALTER PROCEDURE [dbo].[SP_RefreshL2PriceHistory]
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @fiveYearsAgo DATETIME = DATEADD(YEAR, -5, GETDATE());

    IF OBJECT_ID('tempdb..#ok_fabh') IS NOT NULL DROP TABLE #ok_fabh;
    IF OBJECT_ID('tempdb..#cand') IS NOT NULL DROP TABLE #cand;
    IF OBJECT_ID('tempdb..#src') IS NOT NULL DROP TABLE #src;

    -- 已成立方案编号（先缩小 JOIN 右侧）
    SELECT LTRIM(RTRIM(fabh)) AS fabh
    INTO #ok_fabh
    FROM BJFAT
    WHERE dqzt = 10;

    CREATE UNIQUE CLUSTERED INDEX IX_ok_fabh ON #ok_fabh(fabh);

    -- 廉价过滤：不含 UDF
    SELECT
        LTRIM(RTRIM(b.x_ggxh)) AS x_ggxh,
        LTRIM(RTRIM(b.x_wzdh)) AS x_wzdh_raw,
        LTRIM(RTRIM(b.x_mc)) AS x_mc,
        LTRIM(RTRIM(b.x_dw)) AS x_dw,
        LTRIM(RTRIM(b.x_sccj)) AS x_sccj,
        b.x_bj_dj,
        LTRIM(RTRIM(b.fabh)) AS fabh,
        b.x_bjb_datetime
    INTO #cand
    FROM BJB b
    INNER JOIN #ok_fabh f ON LTRIM(RTRIM(b.fabh)) = f.fabh
    WHERE b.x_lx = 13
      AND b.x_bj_dj > 0
      AND b.x_bjb_datetime IS NOT NULL
      AND b.x_bjb_datetime >= @fiveYearsAgo
      AND LEN(LTRIM(RTRIM(b.x_bm))) = 8;

    -- 指纹：已回填且形如 a*b*c（恰好两个 *）则直接用，避免标量 UDF；否则再规范化 x_ggxh
    SELECT
        13 AS x_lx,
        CASE
            WHEN c.x_wzdh_raw IS NOT NULL
                 AND c.x_wzdh_raw <> N''
                 AND LEN(c.x_wzdh_raw) - LEN(REPLACE(c.x_wzdh_raw, N'*', N'')) = 2
                THEN c.x_wzdh_raw
            ELSE dbo.F_NormalizeHousingDim(c.x_ggxh)
        END AS x_wzdh,
        c.x_ggxh,
        c.x_mc,
        c.x_dw,
        c.x_sccj,
        c.x_bj_dj,
        c.fabh,
        c.x_bjb_datetime
    INTO #src
    FROM #cand c;

    -- 去掉无法解析的行
    DELETE FROM #src WHERE x_wzdh IS NULL OR LTRIM(RTRIM(x_wzdh)) = N'';

    CREATE NONCLUSTERED INDEX IX_src_wzdh ON #src(x_lx, x_wzdh);

    ;WITH LatestRow AS (
        SELECT
            x_lx,
            x_wzdh,
            x_ggxh,
            x_mc,
            x_dw,
            x_sccj,
            x_bj_dj,
            fabh,
            x_bjb_datetime,
            ROW_NUMBER() OVER (
                PARTITION BY x_lx, x_wzdh
                ORDER BY fabh DESC
            ) AS rn
        FROM #src
    ),
    RecentStats AS (
        SELECT
            x_lx,
            x_wzdh,
            AVG(x_bj_dj) AS avg_price,
            COUNT(*) AS avg_count,
            MIN(x_bj_dj) AS min_price,
            MAX(x_bj_dj) AS max_price
        FROM #src
        GROUP BY x_lx, x_wzdh
    ),
    SourceData AS (
        SELECT
            lr.x_lx,
            lr.x_wzdh,
            lr.x_ggxh AS ggxh,
            lr.x_mc,
            lr.x_dw,
            lr.x_sccj,
            lr.x_bj_dj AS last_price,
            lr.fabh AS last_fabh,
            lr.x_bjb_datetime AS last_date,
            rs.avg_price,
            rs.avg_count,
            rs.min_price,
            rs.max_price
        FROM LatestRow lr
        INNER JOIN RecentStats rs
            ON lr.x_lx = rs.x_lx AND lr.x_wzdh = rs.x_wzdh
        WHERE lr.rn = 1
    )
    MERGE INTO [dbo].[STD_L2_PRICE_HISTORY] AS target
    USING SourceData AS source
    ON target.x_lx = source.x_lx AND target.x_wzdh = source.x_wzdh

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
        INSERT (x_lx, x_wzdh, ggxh, x_mc, x_dw, x_sccj,
                last_price, last_fabh, last_date,
                avg_price, avg_count, min_price, max_price,
                updated_at)
        VALUES (source.x_lx, source.x_wzdh, source.ggxh, source.x_mc, source.x_dw, source.x_sccj,
                source.last_price, source.last_fabh, source.last_date,
                source.avg_price, source.avg_count, source.min_price, source.max_price,
                GETDATE())

    WHEN NOT MATCHED BY SOURCE THEN
        DELETE;

    PRINT N'SP_RefreshL2PriceHistory 刷新完成，影响行数: ' + CAST(@@ROWCOUNT AS VARCHAR(20));
END
GO
