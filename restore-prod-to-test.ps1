#Requires -Version 5.1
<#
.SYNOPSIS
  一键将正式库最新完整备份还原到测试库。

.DESCRIPTION
  推荐在「开发本机」执行本脚本（不要在正式库服务器上跑）。

  原因：
    - 本机已能免密 SSH 正式库(192.168.8.3) 与测试库(192.168.8.7)，适合做编排入口
    - 正式库只读备份目录，不做任何 RESTORE，降低误操作风险
    - 真正的 RESTORE 通过 SSH 在测试库服务器上执行（.bak 需对本地 SQL Server 可读）
    - 开发人员一条命令即可完成，不必先登录测试机

  流程：
    1. SSH 正式库，查找最新 *_FULL_*.bak
    2. 经本机中转，将备份拷到测试库临时目录（scp -3）
    3. SSH 测试库：chown → SINGLE_USER → RESTORE WITH REPLACE → MULTI_USER
    4. 打印结果

.NOTES
  依赖：本机 OpenSSH 客户端（ssh / scp）、对两台服务器的免密 root（或可 sudo）登录。
  会覆盖测试库 DKZX_MIS_MSSQL 全部数据，执行前务必确认。
#>

[CmdletBinding()]
param(
    # 跳过交互确认（自动化场景慎用）
    [switch]$Force,

    # 指定正式库上的 .bak 路径；默认自动取最新完整备份
    [string]$BackupFile = ""
)

$ErrorActionPreference = "Stop"

# ---------- 可按环境修改 ----------
$ProdHost     = "192.168.8.3"
$TestHost     = "192.168.8.7"
$SshUser      = "sunny"
$DbName       = "DKZX_MIS_MSSQL"
$ProdBakDir   = "/var/opt/mssql/backup/full"
$TestStageDir = "/var/opt/mssql/backup/from-prod"
$LogicalData  = "DKZX_MIS_MSSQL_Data"
$LogicalLog   = "DKZX_MIS_MSSQL_Log"
# 测试库 sa 密码（与 Docs/backup-strategy.md 中 hp3 示例一致，请按实际修改）
$TestSaPassword = "sa"
# sqlcmd 路径（Ubuntu mssql-tools18；若为旧版可改为 /opt/mssql-tools/bin/sqlcmd）
$Sqlcmd = "/opt/mssql-tools18/bin/sqlcmd"
# ---------------------------------

function Invoke-Remote {
    param(
        [Parameter(Mandatory)][string]$HostName,
        [Parameter(Mandatory)][string]$RemoteCommand
    )
    & ssh -o BatchMode=yes -o StrictHostKeyChecking=accept-new "${SshUser}@${HostName}" $RemoteCommand
    if ($LASTEXITCODE -ne 0) {
        throw "远程命令失败: ${SshUser}@${HostName} (exit $LASTEXITCODE)"
    }
}

function Get-RemoteText {
    param(
        [Parameter(Mandatory)][string]$HostName,
        [Parameter(Mandatory)][string]$RemoteCommand
    )
    $out = & ssh -o BatchMode=yes -o StrictHostKeyChecking=accept-new "${SshUser}@${HostName}" $RemoteCommand
    if ($LASTEXITCODE -ne 0) {
        throw "远程命令失败: ${SshUser}@${HostName} (exit $LASTEXITCODE)"
    }
    return (($out | Out-String).Trim())
}

Write-Host ""
Write-Host "=== 正式库 → 测试库 一键还原 ===" -ForegroundColor Cyan
Write-Host "正式库: ${SshUser}@${ProdHost}"
Write-Host "测试库: ${SshUser}@${TestHost}"
Write-Host "数据库: $DbName"
Write-Host ""

# 1) 定位正式库最新完整备份
if ([string]::IsNullOrWhiteSpace($BackupFile)) {
    Write-Host "[1/5] 查找正式库最新完整备份..."
    $BackupFile = Get-RemoteText -HostName $ProdHost -RemoteCommand `
        "ls -1t `"$ProdBakDir`"/${DbName}_FULL_*.bak 2>/dev/null | head -1"
    if ([string]::IsNullOrWhiteSpace($BackupFile)) {
        throw "正式库未找到完整备份: $ProdBakDir/${DbName}_FULL_*.bak"
    }
} else {
    Write-Host "[1/5] 使用指定备份文件..."
}

$BakName = Split-Path -Leaf $BackupFile
$TestBakPath = "$TestStageDir/$BakName"
Write-Host "  备份文件: $BackupFile"
Write-Host ""

if (-not $Force) {
    Write-Host "即将用正式库备份覆盖测试库 [$DbName]，测试库现有数据将丢失。" -ForegroundColor Yellow
    $answer = Read-Host "确认继续？输入 yes 继续"
    if ($answer -ne "yes") {
        Write-Host "已取消。"
        exit 0
    }
    Write-Host ""
}

# 2) 准备测试库落盘目录
Write-Host "[2/5] 准备测试库接收目录..."
Invoke-Remote -HostName $TestHost -RemoteCommand `
    "sudo mkdir -p `"$TestStageDir`" && sudo chmod 755 `"$TestStageDir`""

# 3) 经本机中转拷贝（不依赖正式库↔测试库直连 SSH）
Write-Host "[3/5] 拷贝备份到测试库（经本机中转，文件较大时请耐心等待）..."
& scp -3 -o BatchMode=yes -o StrictHostKeyChecking=accept-new `
    "${SshUser}@${ProdHost}:${BackupFile}" `
    "${SshUser}@${TestHost}:${TestBakPath}"
if ($LASTEXITCODE -ne 0) {
    throw "scp -3 拷贝失败 (exit $LASTEXITCODE)。请确认本机 OpenSSH 支持 scp -3，且两台服务器均可免密登录。"
}

# 4) 权限交给 mssql，便于 SQL Server 读取
Write-Host "[4/5] 设置备份文件属主为 mssql..."
Invoke-Remote -HostName $TestHost -RemoteCommand `
    "sudo chown mssql:mssql `"$TestBakPath`" && sudo chmod 640 `"$TestBakPath`" && ls -lh `"$TestBakPath`""

# 5) 在测试库执行还原（单引号 here-string，避免 PowerShell 误展开）
Write-Host "[5/5] 在测试库执行 RESTORE..."
$restoreScript = @'
set -euo pipefail
SQLCMD='__SQLCMD__'
DB='__DB__'
BAK='__BAK__'
SA_PWD='__SA_PWD__'
DATA_NAME='__DATA_NAME__'
LOG_NAME='__LOG_NAME__'

if [ ! -x "$SQLCMD" ]; then
  if [ -x /opt/mssql-tools/bin/sqlcmd ]; then SQLCMD=/opt/mssql-tools/bin/sqlcmd
  elif [ -x /opt/mssql-tools18/bin/sqlcmd ]; then SQLCMD=/opt/mssql-tools18/bin/sqlcmd
  else echo "找不到 sqlcmd"; exit 1; fi
fi

DATA_DIR=$("$SQLCMD" -S localhost -U sa -P "$SA_PWD" -C -h -1 -W -Q "SET NOCOUNT ON; SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS NVARCHAR(260));" | tr -d '\r' | sed '/^$/d' | head -1)
if [ -z "$DATA_DIR" ]; then
  echo "无法获取 InstanceDefaultDataPath"
  exit 1
fi
echo "数据目录: $DATA_DIR"

"$SQLCMD" -S localhost -U sa -P "$SA_PWD" -C -Q "IF DB_ID('$DB') IS NOT NULL ALTER DATABASE [$DB] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;"

"$SQLCMD" -S localhost -U sa -P "$SA_PWD" -C -Q "RESTORE DATABASE [$DB] FROM DISK = N'$BAK' WITH REPLACE, RECOVERY, STATS = 10, MOVE N'$DATA_NAME' TO N'${DATA_DIR}${DB}.mdf', MOVE N'$LOG_NAME' TO N'${DATA_DIR}${DB}_log.ldf';"

"$SQLCMD" -S localhost -U sa -P "$SA_PWD" -C -Q "ALTER DATABASE [$DB] SET MULTI_USER;"

echo "RESTORE_OK"
'@

$restoreScript = $restoreScript.
    Replace('__SQLCMD__', $Sqlcmd).
    Replace('__DB__', $DbName).
    Replace('__BAK__', $TestBakPath).
    Replace('__SA_PWD__', $TestSaPassword).
    Replace('__DATA_NAME__', $LogicalData).
    Replace('__LOG_NAME__', $LogicalLog)

# 通过 stdin 传到远端 bash，避免引号层层转义问题
$restoreResult = $restoreScript | & ssh -o BatchMode=yes -o StrictHostKeyChecking=accept-new "${SshUser}@${TestHost}" "bash -s"
if ($LASTEXITCODE -ne 0) {
    throw "测试库还原失败 (exit $LASTEXITCODE)"
}
$restoreResult | ForEach-Object { Write-Host $_ }

if (($restoreResult | Out-String) -notmatch "RESTORE_OK") {
    throw "未检测到 RESTORE_OK，请检查上方 sqlcmd 输出。"
}

Write-Host ""
Write-Host "============================================================" -ForegroundColor Green
Write-Host "完成: 正式库备份 [$BakName] 已还原到测试库 [$DbName] @ $TestHost"
Write-Host "============================================================" -ForegroundColor Green
Write-Host ""
Write-Host "提示: 测试库临时备份保留在 $TestBakPath ，可按需手工清理。"