USE [DKZX_MIS_MSSQL]
GO
/****** Object:  UserDefinedFunction [dbo].[F_CleanString] — 白名单版，对齐 C# SpecNormalizer ******/
SET ANSI_NULLS ON
GO
SET QUOTED_IDENTIFIER ON
GO
ALTER FUNCTION [dbo].[F_CleanString] (@inputString NVARCHAR(400))
RETURNS NVARCHAR(400)
AS
BEGIN
    -- author: zhao；白名单：a-z 0-9 . 中文 μωΩ°±℃φ
    IF @inputString IS NULL OR LEN(@inputString) = 0
        RETURN NULL;

    DECLARE @result NVARCHAR(400) = LOWER(@inputString);
    SET @result = REPLACE(@result, CHAR(13), '');
    SET @result = REPLACE(@result, CHAR(10), '');
    SET @result = REPLACE(@result, CHAR(9), '');
    SET @result = REPLACE(@result, NCHAR(160), '');
    SET @result = REPLACE(@result, NCHAR(8203), '');

    DECLARE @i INT = 1;
    DECLARE @currentChar NCHAR(1);
    DECLARE @cleanResult NVARCHAR(400) = N'';
    DECLARE @parenDepth INT = 0;
    DECLARE @charCode INT;
    DECLARE @nextCloseHalf INT;
    DECLARE @nextCloseFull INT;
    DECLARE @allowedExtra NVARCHAR(20) = N'.μωΩ°±℃φ';

    WHILE @i <= LEN(@result)
    BEGIN
        SET @currentChar = SUBSTRING(@result, @i, 1);
        SET @charCode = UNICODE(@currentChar);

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
               OR (@charCode BETWEEN 19968 AND 40959)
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
