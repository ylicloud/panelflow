-- =============================================================================
-- F_CleanString 改为白名单策略，并与 C# SpecNormalizer.Normalize 对齐
-- 白名单：a-z、0-9、小数点 .、中文 U+4E00~U+9FFF、单位符 μωΩ°±℃φ
-- 示例：D-ST 2.5 → dst2.5；14KΩ → 14kω
-- =============================================================================
USE [DKZX_MIS_MSSQL];
GO

CREATE OR ALTER FUNCTION [dbo].[F_CleanString] (@inputString NVARCHAR(400))
RETURNS NVARCHAR(400)
AS
BEGIN
    -- author: zhao；白名单版：2026-07-28（对齐 PanelFlow SpecNormalizer）
    IF @inputString IS NULL OR LEN(@inputString) = 0
        RETURN NULL;

    DECLARE @result NVARCHAR(400) = LOWER(@inputString);
    SET @result = REPLACE(@result, CHAR(13), '');
    SET @result = REPLACE(@result, CHAR(10), '');
    SET @result = REPLACE(@result, CHAR(9), '');
    SET @result = REPLACE(@result, NCHAR(160), '');   -- 不间断空格
    SET @result = REPLACE(@result, NCHAR(8203), '');  -- 零宽空格

    DECLARE @i INT = 1;
    DECLARE @currentChar NCHAR(1);
    DECLARE @cleanResult NVARCHAR(400) = N'';
    DECLARE @parenDepth INT = 0;
    DECLARE @charCode INT;
    DECLARE @nextCloseHalf INT;
    DECLARE @nextCloseFull INT;

    -- 白名单额外字符（小数点 + 常用单位）。Ω 经 LOWER 后多为 ω，两端都列上更稳妥。
    DECLARE @allowedExtra NVARCHAR(20) = N'.μωΩ°±℃φ';

    WHILE @i <= LEN(@result)
    BEGIN
        SET @currentChar = SUBSTRING(@result, @i, 1);
        SET @charCode = UNICODE(@currentChar);

        -- 全角转半角
        IF @charCode = 12288
            SET @currentChar = N' ';
        ELSE IF @charCode BETWEEN 65281 AND 65374
            SET @currentChar = NCHAR(@charCode - 65248);

        SET @currentChar = LOWER(@currentChar);
        SET @charCode = UNICODE(@currentChar);

        IF @currentChar = N'('
        BEGIN
            SET @nextCloseHalf = CHARINDEX(N')', @result, @i + 1);
            SET @nextCloseFull = CHARINDEX(N'）', @result, @i + 1);
            IF @nextCloseHalf > 0 OR @nextCloseFull > 0
                SET @parenDepth = @parenDepth + 1;
        END
        ELSE IF @currentChar = N')'
        BEGIN
            IF @parenDepth > 0
                SET @parenDepth = @parenDepth - 1;
        END
        ELSE IF @parenDepth = 0
        BEGIN
            IF (@currentChar BETWEEN N'a' AND N'z')
               OR (@currentChar BETWEEN N'0' AND N'9')
               OR (@charCode BETWEEN 19968 AND 40959)  -- U+4E00~U+9FFF
               OR (CHARINDEX(@currentChar, @allowedExtra) > 0)
            BEGIN
                SET @cleanResult = @cleanResult + @currentChar;
            END
        END

        SET @i = @i + 1;
    END

    IF LEN(@cleanResult) = 0
        RETURN NULL;

    RETURN @cleanResult;
END;
GO

-- 冒烟校验（应输出 dst2.5 / 14kω）
SELECT dbo.F_CleanString(N'D-ST 2.5') AS wzdh_dst;
SELECT dbo.F_CleanString(N'14KΩ') AS wzdh_ohm;
GO

-- =============================================================================
-- 回刷存量特征码（建议维护窗口执行；先备份或在事务中核对差异量）
-- =============================================================================
/*
-- 口径说明（与 SP_RefreshPriceHistory 一致，缩小回刷范围）：
--   - 近 5 年：x_bjb_datetime >= DATEADD(YEAR, -5, GETDATE())
--   - 三级元件：LEN(LTRIM(RTRIM(x_bm))) = 12，且 x_lx = 11
--   （历史价聚合本身也只吃 x_lx=11 + 近 5 年 + 有报价日期的行）

-- 1) 预览差异量
SELECT COUNT(1) AS DiffCount
FROM BJB
WHERE x_bjb_datetime IS NOT NULL
  AND x_bjb_datetime >= DATEADD(YEAR, -5, GETDATE())
  AND x_lx = 11
  AND LEN(LTRIM(RTRIM(x_bm))) = 12
  AND LTRIM(RTRIM(ISNULL(x_ggxh, ''))) <> ''
  AND LTRIM(RTRIM(ISNULL(x_wzdh, ''))) <> LTRIM(RTRIM(ISNULL(dbo.F_CleanString(x_ggxh), '')));

-- 2) 回刷 BJB.x_wzdh（不必全表）
UPDATE BJB
SET x_wzdh = dbo.F_CleanString(x_ggxh)
WHERE x_bjb_datetime IS NOT NULL
  AND x_bjb_datetime >= DATEADD(YEAR, -5, GETDATE())
  AND x_lx = 11
  AND LEN(LTRIM(RTRIM(x_bm))) = 12
  AND LTRIM(RTRIM(ISNULL(x_ggxh, ''))) <> '';

-- 3) 重建历史价聚合
--    不需要先清空 STD_PRICE_HISTORY：
--    SP 内部 MERGE 会更新/插入，并对「源侧已不存在」的旧指纹自动 DELETE。
EXEC dbo.SP_RefreshPriceHistory;
*/
