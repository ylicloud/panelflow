-- ============================================================
-- 壳体尺寸规范化函数（对齐 C# HousingDimensionHelper）
-- 输出示例：2000*800*600；无法解析返回 NULL
-- ============================================================

USE [DKZX_MIS_MSSQL]
GO

CREATE OR ALTER FUNCTION [dbo].[F_NormalizeHousingDim]
(
    @raw NVARCHAR(400)
)
RETURNS NVARCHAR(100)
AS
BEGIN
    DECLARE @s NVARCHAR(400) = LTRIM(RTRIM(ISNULL(@raw, N'')));
    IF @s = N'' RETURN NULL;

    SET @s = REPLACE(REPLACE(REPLACE(REPLACE(@s, N' ', N''), NCHAR(9), N''), NCHAR(13), N''), NCHAR(10), N'');
    SET @s = REPLACE(REPLACE(REPLACE(REPLACE(@s, N'x', N'*'), N'X', N'*'), N'×', N'*'), N'＊', N'*');

    WHILE LEN(@s) > 0 AND LEFT(@s, 1) = N'*' SET @s = STUFF(@s, 1, 1, N'');
    WHILE LEN(@s) > 0 AND RIGHT(@s, 1) = N'*' SET @s = LEFT(@s, LEN(@s) - 1);

    DECLARE @i1 INT = CHARINDEX(N'*', @s);
    IF @i1 <= 0 RETURN NULL;
    DECLARE @i2 INT = CHARINDEX(N'*', @s, @i1 + 1);
    IF @i2 <= 0 RETURN NULL;
    IF CHARINDEX(N'*', @s, @i2 + 1) > 0 RETURN NULL;

    DECLARE @p1 NVARCHAR(50) = SUBSTRING(@s, 1, @i1 - 1);
    DECLARE @p2 NVARCHAR(50) = SUBSTRING(@s, @i1 + 1, @i2 - @i1 - 1);
    DECLARE @p3 NVARCHAR(50) = SUBSTRING(@s, @i2 + 1, 400);

    IF @p1 = N'' OR @p2 = N'' OR @p3 = N'' RETURN NULL;

    DECLARE @h DECIMAL(18,4) = TRY_CAST(@p1 AS DECIMAL(18,4));
    DECLARE @w DECIMAL(18,4) = TRY_CAST(@p2 AS DECIMAL(18,4));
    DECLARE @d DECIMAL(18,4) = TRY_CAST(@p3 AS DECIMAL(18,4));
    IF @h IS NULL OR @w IS NULL OR @d IS NULL RETURN NULL;

    DECLARE @hs NVARCHAR(50) = CASE WHEN @h = FLOOR(@h) THEN CAST(CAST(@h AS BIGINT) AS NVARCHAR(50)) ELSE CAST(@h AS NVARCHAR(50)) END;
    DECLARE @ws NVARCHAR(50) = CASE WHEN @w = FLOOR(@w) THEN CAST(CAST(@w AS BIGINT) AS NVARCHAR(50)) ELSE CAST(@w AS NVARCHAR(50)) END;
    DECLARE @ds NVARCHAR(50) = CASE WHEN @d = FLOOR(@d) THEN CAST(CAST(@d AS BIGINT) AS NVARCHAR(50)) ELSE CAST(@d AS NVARCHAR(50)) END;

    RETURN @hs + N'*' + @ws + N'*' + @ds;
END
GO
