-- ============================================================
-- 回填壳体行 x_ggxh / x_wzdh 为规范化尺寸（可选，首次部署建议执行）
-- 依赖：dbo.F_NormalizeHousingDim
-- 仅更新可解析为高*宽*深的壳体叶行（x_lx=13, LEN(x_bm)=8）
-- 范围：仅 x_bjb_datetime 非空且在近 5 年内（与 SP_RefreshL2PriceHistory 口径一致）
-- ============================================================

USE [DKZX_MIS_MSSQL]
GO

DECLARE @fiveYearsAgo DATETIME = DATEADD(YEAR, -5, GETDATE());

-- 预览
SELECT TOP 50
    fabh,
    LTRIM(RTRIM(x_bm)) AS x_bm,
    LTRIM(RTRIM(x_ggxh)) AS x_ggxh,
    LTRIM(RTRIM(x_wzdh)) AS x_wzdh_old,
    dbo.F_NormalizeHousingDim(x_ggxh) AS x_wzdh_new,
    x_bjb_datetime
FROM BJB
WHERE x_lx = 13
  AND LEN(LTRIM(RTRIM(x_bm))) = 8
  AND x_bjb_datetime IS NOT NULL
  AND x_bjb_datetime >= @fiveYearsAgo
  AND dbo.F_NormalizeHousingDim(x_ggxh) IS NOT NULL
  AND (
        LTRIM(RTRIM(ISNULL(x_wzdh, ''))) <> dbo.F_NormalizeHousingDim(x_ggxh)
     OR LTRIM(RTRIM(ISNULL(x_ggxh, ''))) <> dbo.F_NormalizeHousingDim(x_ggxh)
  );

/*
DECLARE @fiveYearsAgo DATETIME = DATEADD(YEAR, -5, GETDATE());

UPDATE BJB
SET
    x_ggxh = dbo.F_NormalizeHousingDim(x_ggxh),
    x_wzdh = dbo.F_NormalizeHousingDim(x_ggxh)
WHERE x_lx = 13
  AND LEN(LTRIM(RTRIM(x_bm))) = 8
  AND x_bjb_datetime IS NOT NULL
  AND x_bjb_datetime >= @fiveYearsAgo
  AND dbo.F_NormalizeHousingDim(x_ggxh) IS NOT NULL;

PRINT N'壳体尺寸指纹回填完成（近5年），影响行数: ' + CAST(@@ROWCOUNT AS VARCHAR(20));

-- 回填后刷新历史库
-- EXEC dbo.SP_RefreshL2PriceHistory;
*/
GO
