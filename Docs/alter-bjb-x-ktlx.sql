-- BJB 增加壳体/柜体类型（可空）。
-- 用途：Level 1 单元区分 控制柜/操作台/操作箱/操作盒/其他；PB 不读写该列即可共存。
-- 方案说明：Docs/database/bjb-x-ktlx-design.md
-- 枚举：1=控制柜 2=操作台 3=操作箱 4=操作盒 5=其他 NULL=非实体或不适用
-- 导入推断见 Docs/database/bjb-x-ktlx-design.md §5.1（按 x_mc 末字柜/台/箱/盒或标记 +P/+T/+B/+XB，默认其他=5）
-- 执行前请确认相关存储过程未使用按位置的 INSERT VALUES(...)。

IF COL_LENGTH(N'dbo.BJB', N'x_ktlx') IS NULL
BEGIN
    ALTER TABLE dbo.BJB ADD x_ktlx INT NULL;
END
GO
