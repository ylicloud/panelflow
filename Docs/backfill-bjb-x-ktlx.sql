-- 历史 Level 1 实体行按 x_mc 回填 x_ktlx（与 Docs/database/bjb-x-ktlx-design.md §5.1 一致）。
-- 前置：先执行 Docs/alter-bjb-x-ktlx.sql。
-- 仅更新：4 位业务行、当前 x_ktlx 为 NULL、且非费用项场景下按名称推断。
-- 费用项（运费/保费等）若名称无柜/台/箱/盒特征会变成 5（其他）；若需保持 NULL，请先排除后再跑，或事后手工改回。

UPDATE dbo.BJB
SET x_ktlx = CASE
    WHEN RIGHT(RTRIM(x_mc), 1) = N'柜' OR CHARINDEX(N'+P', RTRIM(x_mc)) > 0 THEN 1
    WHEN RIGHT(RTRIM(x_mc), 1) = N'台' OR CHARINDEX(N'+T', RTRIM(x_mc)) > 0 THEN 2
    WHEN RIGHT(RTRIM(x_mc), 1) = N'箱'
         OR CHARINDEX(N'+XB', RTRIM(x_mc)) > 0
         OR CHARINDEX(N'+B', RTRIM(x_mc)) > 0 THEN 3
    WHEN RIGHT(RTRIM(x_mc), 1) = N'盒' THEN 4
    ELSE 5
END
WHERE LEN(RTRIM(x_bm)) = 4
  AND RTRIM(x_bm) NOT IN (N'0', N'9999')
  AND x_ktlx IS NULL;
GO
