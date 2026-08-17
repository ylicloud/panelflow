@echo off
REM ============================================================================
REM  本地开发库还原脚本（本机 WINCC02）
REM
REM  作用：
REM    将当前目录下指定的 .bak 完整备份，还原到本机 SQL Server 实例 WINCC02
REM    中的数据库 DKZX_MIS_MSSQL。典型场景：从正式库/测试库拷贝一份 .bak 到
REM    本机后，一键覆盖本地开发库，便于联调与排查。
REM
REM  与「正式库 → 测试库」一键同步无关：
REM    - 本脚本只操作本机 WINCC02，使用 Windows 集成认证 (sqlcmd -E)
REM    - 正式库(192.168.8.3) 刷到测试库(192.168.8.7) 请用 restore-prod-to-test.ps1
REM
REM  使用前：
REM    1. 把目标 .bak 放到本脚本同目录（或改下方 BAK_FILE 路径）
REM    2. 确认本机已安装 sqlcmd，且能连上 SERVER 实例
REM    3. 还原会断开该库现有连接并以 REPLACE 覆盖，请先确认无重要本地数据
REM ============================================================================
chcp 65001 >nul

set DB_NAME=DKZX_MIS_MSSQL
set BAK_FILE=%~dp0DKZX_MIS_MSSQL_FULL_20260522_212133.bak
set SERVER=WINCC02

echo.
echo === SQL Server 数据库还原脚本 (WINCC02) ===
echo 数据库: %DB_NAME%
echo 服务器: %SERVER%
echo 备份文件: %BAK_FILE%
echo.

REM 获取 SQL Server 默认数据目录
echo [1/4] 获取数据文件目录...
for /f "tokens=*" %%i in ('sqlcmd -S %SERVER% -E -h -1 -W -Q "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS NVARCHAR(260))"') do (
    set "DATA_DIR=%%i"
    goto :got_dir
)
:got_dir
echo 数据目录: %DATA_DIR%
echo.

echo [2/4] 断开现有连接...
sqlcmd -S %SERVER% -E -Q "IF DB_ID('%DB_NAME%') IS NOT NULL ALTER DATABASE [%DB_NAME%] SET SINGLE_USER WITH ROLLBACK IMMEDIATE"
echo.

echo [3/4] 还原数据库（含 MOVE）...
sqlcmd -S %SERVER% -E -Q "RESTORE DATABASE [%DB_NAME%] FROM DISK = '%BAK_FILE%' WITH REPLACE, RECOVERY, MOVE 'DKZX_MIS_MSSQL_Data' TO '%DATA_DIR%%DB_NAME%.mdf', MOVE 'DKZX_MIS_MSSQL_Log' TO '%DATA_DIR%%DB_NAME%_log.ldf'"

if %ERRORLEVEL% NEQ 0 (
    echo.
    echo 还原失败，请检查错误信息。
    pause
    exit /b 1
)

echo.
echo [4/4] 设置多用户模式...
sqlcmd -S %SERVER% -E -Q "ALTER DATABASE [%DB_NAME%] SET MULTI_USER"

echo.
echo ============================================================
echo 还原完成! 数据库 [%DB_NAME%] 已可用。
echo ============================================================
pause
