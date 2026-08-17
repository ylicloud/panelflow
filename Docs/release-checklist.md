# PanelFlow 发布操作说明

单人、单线开发场景下的发布步骤。按本文操作后，首页「最近更新」与页脚版本号会同步更新。

## 相关文件

| 文件 | 作用 |
|------|------|
| `PanelFlow.Web/wwwroot/data/releases.json` | 首页「最近更新」的数据源（版本、Build、日期、更新条目） |
| `PanelFlow.Web/PanelFlow.Web.csproj` | `<Version>` / `<InformationalVersion>`，页脚与程序集版本 |

首页展示逻辑：`HomeController` 读取 `releases.json`，取数组**第一条**为当前版本；列表最多显示最近 3 条。

---

## 版本号约定

采用 `主.次.修订`（如 `1.4.0`）：

| 变更类型 | 如何升级 | 示例 |
|----------|----------|------|
| 不兼容的大改 / 里程碑 | 主版本 +1，次/修订归零 | `1.4.0` → `2.0.0` |
| 新功能 | 次版本 +1，修订归零 | `1.4.0` → `1.5.0` |
| 仅 Bug 修复、文案、小优化 | 修订 +1 | `1.4.0` → `1.4.1` |

**Build 号**：建议用发布日期 `yyyyMMdd`（如 `20260804`）。同一天多次发布可加后缀：`20260804.2`。

---

## 发布前检查

1. 功能已在本地验证通过（`dotnet build` 无错误；关键流程手测过）。
2. 工作区干净，或本次发布相关改动已准备好一并提交。
3. 确认当前版本号（打开 `releases.json` 第一条的 `version`）。

---

## 发布步骤（按顺序执行）

### 1. 确定新版本号与 Build

例如当前是 `1.4.0`，本次是新功能 → 新版本 `1.5.0`，Build `20260820`。

### 2. 更新 `releases.json`

路径：`PanelFlow.Web/wwwroot/data/releases.json`

在数组**最前面**插入一条（不要删旧记录，旧记录留给首页「历史」）：

```json
[
  {
    "version": "1.5.0",
    "build": "20260820",
    "date": "2026-08-20",
    "items": [
      "用一句话写清用户能感知的改动",
      "另一条改动说明",
      "修复：xxx 问题"
    ]
  },
  {
    "version": "1.4.0",
    ...
  }
]
```

注意：

- `items` 写给业务用户看，避免堆砌纯技术提交信息。
- JSON 必须合法（逗号、引号、括号配对）。
- `date` 建议 `yyyy-MM-dd`。

### 3. 同步修改 `PanelFlow.Web.csproj`

在 `<PropertyGroup>` 中与 `releases.json` 最新一条保持一致：

```xml
<!-- 发布版本：与 wwwroot/data/releases.json 最新一条 version 保持一致 -->
<Version>1.5.0</Version>
<InformationalVersion>1.5.0+20260820</InformationalVersion>
```

`InformationalVersion` 格式：`{version}+{build}`。

### 4. 本地确认首页显示

```powershell
cd D:\repos\panelflow\PanelFlow.Web
dotnet build
dotnet run
# 或：dotnet watch run
```

登录后打开首页，确认：

- 右上角徽章：`v1.5.0 · Build 20260820`
- 「最近更新」第一条为本次内容，并标「最新」
- 页脚：`v1.5.0`

### 5. 提交并推送

```powershell
cd D:\repos\panelflow
git add PanelFlow.Web/wwwroot/data/releases.json PanelFlow.Web/PanelFlow.Web.csproj
# 若有功能代码一并 add
git commit -m "release: v1.5.0 简要说明本次发布"
git push origin main
```

（若当前不在 `main`，先合并到 `main` 再 push。）

### 6.（可选）打 Git 标签

方便以后按版本回滚或对照：

```powershell
git tag -a v1.5.0 -m "发布 1.5.0"
git push origin v1.5.0
```

### 7. 部署到服务器

按现有部署方式更新服务器代码并重启应用，例如：

```powershell
git pull origin main
dotnet publish PanelFlow.Web/PanelFlow.Web.csproj -c Release -o <发布目录>
# 再按服务器惯例重启服务 / 覆盖站点目录
```

部署后在服务器首页再确认一次版本与更新说明。

---

## 检查清单（发布当天可勾选）

- [ ] 新版本号已确定（SemVer）
- [ ] `releases.json` 已在数组**顶部**新增一条
- [ ] `csproj` 的 `Version` / `InformationalVersion` 已与上面对齐
- [ ] 本地首页显示正确
- [ ] 已 commit / push（及可选 tag）
- [ ] 服务器已部署并验证首页

---

## 常见问题

**首页仍显示旧版本？**  
重启应用（`dotnet watch` 改 csproj 后通常需重启）；确认部署的是包含新 `releases.json` 的目录。

**JSON 读失败、显示「暂无更新记录」？**  
检查 `releases.json` 语法；看应用日志中是否有「读取发布说明失败」。

**只改了代码，忘了升版本？**  
补做步骤 2～3，再发一个修订版（如 `1.5.1`）或把说明并入下一次正式发布。

**要不要每次 commit 都改版本？**  
不必。只在**对内/对外发布、需要用户看到更新说明**时执行本文流程。日常开发用 commit message 即可。
