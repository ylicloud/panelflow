# 智能导入｜DeepSeek 辅助识别试验

状态：独立工具已通过离线自检，**尚未取得线上结果**。暂停 [5080 本地试验](04-本地模型对照试验.md)。本次仅验证模型能否指出疑点及其依据，不涉及正式报价系统、客户文件或数据库。

## 1. 先验证哪些判断

[试验程序](../../tools/QuickQuote.Probe/Program.cs)内置 9 个独立的虚构片段，每个只有一个目标判断。不读目录、文件或剪贴板，不接收用户传入的样本。线上只发分类说明、片段编号及模拟单元格，标准答案及必要坐标只用于本机评分。

- S1～S3：无表头首行是数据、标题和列值不符、说明后才是表头。
- S4：页名与实际柜号不一致，不能悄悄改号。
- S5～S6：区别「客户提供」与「本厂仅供应部分内容」。
- S7：只有数量没有名称和型号，不能丢弃或补造。
- S8～S9：真正的同页多柜与同柜不同位号，成对检查误分柜。

## 2. 如何执行

在仓库根目录使用 .NET 10 SDK。先运行 `dotnet run --project tools/QuickQuote.Probe`。默认仅验证模拟答复和异常处理，不调用模型。试验项目独立于 Web 和解决方案，不随网站发布。

需要实测时，在 [DeepSeek 控制台](https://platform.deepseek.com/api_keys) 撤销已在聊天中出现的旧密钥并新建专用密钥。不要把密钥贴入对话、命令行参数、项目配置或脚本。可由操作者在自己的 PowerShell 终端运行下列代码，在隐藏输入提示中输入新密钥，仅在本次试验期间设置进程变量：

```powershell
$secret = Read-Host '输入新 DeepSeek Key（不回显）' -AsSecureString
try {
    $env:DEEPSEEK_API_KEY = [System.Net.NetworkCredential]::new('', $secret).Password
    dotnet .\tools\QuickQuote.Probe\bin\Debug\net10.0\QuickQuote.Probe.dll --live
} finally {
    Remove-Item Env:DEEPSEEK_API_KEY -ErrorAction SilentlyContinue
    $secret.Dispose()
}
```

`--live` 会产生一次按量计费的请求，9 段合批，无自动重试。上例适用于事先没有配置同名变量的独立终端。若由部署环境注入新密钥，可在完成离线自检后直接执行 `dotnet run --project tools/QuickQuote.Probe --no-build -- --live`。不要发送带有密钥的截图或终端记录。

## 3. 结果怎么读

- [官方接口](https://api-docs.deepseek.com/zh-cn/)：固定 `https://api.deepseek.com/chat/completions`，`deepseek-flash`，关闭思考，非流式 [JSON 输出](https://api-docs.deepseek.com/zh-cn/guides/json_mode)，最多 1,400 输出 Token，超时 30 秒。不跟随重定向。
- 仅显示 HTTP 状态、耗时、服务返回的用量、已校验的分类与证据坐标，不打印原始请求、原始答复或异常正文。成本以实际账单为准，不能用输出上限当作实际用量。
- 每个片段必须恰好出现一次。未知类别、未提供的坐标、空答、截断、额外字段等整批不采纳。结构合格后再逐项评分：分类正确且包含全部必要坐标才算命中。坐标存在不等于推理正确，仍须人工查看。`Review` 表示需人工判断。
- 联网退出码：0 全部命中；1 返回有效但存在偏差；2 配置、网络、协议或校验失败。无法取得有效答复时不计算命中率。离线自检的通过数不是模型成绩。

## 4. 何时可用于业务

先记录每轮命中、误判场景、人工复核、耗时和用量。需检验稳定性时再人工决定是否重复，单次命中不说明可直接上线。**合成试验不替代真实 Excel 解析、分柜和数量核对。**

正式对照须在本地识别服务完成后，使用相同 NPOI 清点结果和冻结的规则版本，A 组为纯规则，B 组只为未决片段增加建议。真实资料默认仅本地处理。外发前必须另行批准数据范围和脱敏方案，未批准时只用合成数据对照。按[需求 TC11](01-智能导入需求说明.md)分别记录疑难样本数、可用建议数、错误建议、人工修正次数与总用时。不能降低漏项、数量及供货核对标准。没有实际收益的场景不启用。
