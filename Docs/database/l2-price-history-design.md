# 二级属性历史价格库方案（仅壳体）

> **状态**：方案已确认并开始落地实现（DDL/SP 需在目标库执行；见交付物）。  
> **对照**：元件历史价 [`Docs/create-std-price-history.sql`](../create-std-price-history.sql)、[`Docs/SP_RefreshPriceHistory.sql`](../SP_RefreshPriceHistory.sql)；柜型 [`bjb-x-ktlx-design.md`](bjb-x-ktlx-design.md)。  
> **表结构**：[`bjb-structure.md`](bjb-structure.md)、[`.cursor/rules/bjb-schema.mdc`](../../.cursor/rules/bjb-schema.mdc)。

---

## 1. 背景与目标

### 1.1 现状

| 能力 | 范围 | 存储 |
|------|------|------|
| 「引用历史报价」 | 仅 `x_lx=11`、12 位元件 | `STD_PRICE_HISTORY`，唯一键 `x_wzdh` |
| 属性视图填价 | 辅料 12 / 壳体 13 / 安装 14 / 包装 15 等 8 位叶行 | **无**历史聚合；靠手工填 |
| 「同步壳体尺寸」 | 规范化 L2 壳体规格 → upsert L3（`x_mc` 如 `[柜]+P1控制柜`，单价 0） | 不写历史价 |

同尺寸壳体在历史方案中单价往往可复用，但现有元件库口径（`x_lx=11` + `F_CleanString`）不能直接复用：

- 混入同一 `x_wzdh` 唯一表会与元件价冲突；
- 壳体指纹应以 **尺寸规范化** 为主，与元件规格清洗不同。

### 1.2 目标

1. 建立**独立的壳体历史价格库**，按尺寸指纹聚合已成立方案中壳体（`x_lx=13`）叶行单价。  
2. 属性视图提供「引用历史壳体价格」；**仅壳体**，不覆盖辅料 / 安装 / 包装。  
3. **不加 `x_ktlx`**：柜型主要跟尺寸走；材质若未写入规格则接受「同尺寸同价」。  
4. 按钮放在「同步壳体尺寸」**之后**（先规范化尺寸，再按指纹查价）。

### 1.3 明确不做

| `x_lx` | 名称 | 历史价 |
|--------|------|--------|
| 12 | 辅料 | **不**入库、**不**刷新、**不**回填 |
| 13 | 壳体 | **做** |
| 14 | 安装 | **不** |
| 15 | 包装 | **不** |

对应存储过程**只处理壳体**（`x_lx=13`）。

---

## 2. 决策摘要

| 项 | 结论 | 原因 |
|----|------|------|
| 复用 `STD_PRICE_HISTORY` | **否** | 唯一键仅有 `x_wzdh`；与元件混表、刷新口径冲突 |
| 独立表 | **是** | 与元件库隔离；指纹口径为尺寸规范化 |
| 业务范围 | **仅 `x_lx=13` 壳体** | 辅料/安装/包装不需要历史价 |
| 唯一键 | **`(x_lx, x_wzdh)`**（实际恒为 `x_lx=13`） | 列保留 `x_lx` 标明语义；过滤与查询统一带 `x_lx=13` |
| 指纹含 `x_ktlx` | **否** | 类型按尺寸区分；材质才影响价，规格不含材质则不进键 |
| 指纹是否「拼」`x_lx` 进字符串 | **否** | `x_lx` 做列；指纹只表达尺寸身份 |
| UI / API | **仅壳体** | 与范围一致 |
| 刷新 SP | **仅 `x_lx=13`** | 与范围一致，不采 12/14/15 |
| 源数据口径 | **`dqzt=10` + 近 5 年** | 与元件库一致，准确度优先 |
| 按钮位置 | 同步壳体尺寸 **右侧（后）** | 先规范 `H*W*D`，再匹配历史价 |

---

## 3. 数据模型

### 3.1 表名

**`STD_L2_PRICE_HISTORY`**（与元件表 `STD_*` 命名一致；本方案**仅写入壳体**行）。

### 3.2 字段（对齐元件表，增加 `x_lx`）

| 列 | 类型 | 说明 |
|----|------|------|
| `id` | INT IDENTITY PK | 代理主键 |
| `x_lx` | INT NOT NULL | 固定写入 **13**（壳体）；查询/MERGE 均带此条件 |
| `x_wzdh` | NVARCHAR(400) NOT NULL | 尺寸指纹（见 §4） |
| `ggxh` | NVARCHAR(400) NULL | 最新样本的原始规格 |
| `x_mc` | NVARCHAR(100) NULL | 最新样本名称 |
| `x_dw` | VARCHAR(10) NULL | 单位 |
| `x_sccj` | NVARCHAR(100) NULL | 厂商（属性行常空，保留列） |
| `last_price` | DECIMAL(18,4) NOT NULL | 最新报价（取价字段同元件：`x_bj_dj`） |
| `last_fabh` | VARCHAR(50) NULL | 来源方案 |
| `last_date` | DATETIME NULL | 最新报价时间 |
| `avg_price` / `min_price` / `max_price` | DECIMAL(18,4) NULL | 近 5 年统计 |
| `avg_count` | INT DEFAULT 0 | 样本数 |
| `updated_at` | DATETIME DEFAULT GETDATE() | 刷新时间 |

**唯一索引**：`UX_STD_L2_PRICE_HISTORY_lx_wzdh ON (x_lx, x_wzdh)`。

可选检查约束：`CK_STD_L2_PRICE_HISTORY_lx CHECK (x_lx = 13)`（推荐，防止误写其它类型）。

### 3.3 与 `STD_PRICE_HISTORY` 的关系

```
STD_PRICE_HISTORY     ← 仅 x_lx=11 元件，键 = x_wzdh
STD_L2_PRICE_HISTORY  ← 仅 x_lx=13 壳体（LEN(x_bm)=8），键 = (x_lx, x_wzdh)
```

两套刷新 SP、两套引用 API，互不 MERGE。辅料 / 安装 / 包装**不**进入本表。

---

## 4. 指纹口径（`x_wzdh`）

### 4.1 壳体 `x_lx=13`（唯一范围）

- 使用 **`HousingDimensionHelper`**：解析高\*宽\*深，统一分隔符为 ASCII `*`，格式如 `2000*800*600`。  
- **不**使用元件侧的 `SpecNormalizer` / `F_CleanString`（会吞掉尺寸语义或引入无关字符规则）。  
- 解析失败：该行**不入历史库**、引用时**不匹配**。  
- **不含** `x_ktlx`、材质编码。

### 4.2 其它二级

**不做**：12 / 14 / 15 无指纹规则、无入库、无引用入口。

### 4.3 BJB 行上是否持久化 `x_wzdh`

建议与元件对齐，避免每次实时算法漂移：

| 时机 | 行为 |
|------|------|
| 属性页保存叶行 / 同步壳体尺寸写回规格 | `x_lx=13` 且可解析 → 写入规范化尺寸到 `x_ggxh` **且** `x_wzdh` |
| 引用历史价时 `x_wzdh` 为空 | 实时用 `HousingDimensionHelper.TryNormalize(x_ggxh)` 补算；仍失败则跳过 |
| 刷新 SP | 优先已存 `x_wzdh`；空则用 SQL 侧尺寸规范化（或仅采已写指纹的行——实现时二选一，见 §9） |

---

## 5. 刷新存储过程

### 5.1 名称

**`SP_RefreshL2PriceHistory`**

（与 `SP_RefreshPriceHistory` 并列；Agent 任务可同日调度或紧随其后。）

### 5.2 源数据筛选

与元件库对齐的业务口径，**且仅壳体**：

```
BJB
  INNER JOIN BJFAT ON fabh
WHERE BJFAT.dqzt = 10                          -- 已成立
  AND BJB.x_bj_dj > 0
  AND BJB.x_bjb_datetime IS NOT NULL
  AND BJB.x_bjb_datetime >= DATEADD(YEAR, -5, GETDATE())
  AND LEN(LTRIM(RTRIM(BJB.x_bm))) = 8          -- Level 2 叶
  AND BJB.x_lx = 13                            -- 仅壳体；不含 12/14/15
  AND 指纹非空                                   -- 见 §4
```

口径已确认：仅已成立（`dqzt=10`）+ 近 5 年，与元件 `STD_PRICE_HISTORY` 一致。

**排除**：

- `x_lx∈{12,14,15}`（辅料 / 安装 / 包装）——本 SP **一律不处理**；  
- `x_lx=1` 的器件节点（后缀 `0001`）；  
- 12 位元件（走元件库）；  
- L3 同步壳体尺寸行（`[柜]+单元名` 或历史纯简称，单价恒 0，本来也不会入池）。

剔除名单：首版可不接 `STD_PRICE_EXCLUSION`；若后续需要，按 `(x_lx, x_wzdh)` 扩展或另表，**不**与元件剔除混用主键。

### 5.3 聚合规则（对齐元件）

对每个 `(x_lx=13, x_wzdh)`：

1. **最新价**：近 5 年内按 `fabh DESC` 取第一条 → `last_price/last_fabh/last_date/ggxh/x_mc/x_dw/x_sccj`。  
2. **统计**：同分区上 `AVG/MIN/MAX(x_bj_dj)`、`COUNT`。  
3. **MERGE** upsert 进 `STD_L2_PRICE_HISTORY`（写入行的 `x_lx` 恒为 13）。

壳体指纹在 SQL 侧：推荐 **与 C# `HousingDimensionHelper` 同规则**；若短期只采「已写入规范化 `x_wzdh`」的行，刷新前需有一次回填脚本（见 §9）。

---

## 6. 应用层 API 与权限

### 6.1 接口

**`POST /Quotation/AutoFillL2PriceFromHistory`**（名称可微调）

请求体示例：

```json
{
  "fabh": "方案编号"
}
```

`x_lx` **固定为 13**（可不传；若传则必须为 13，否则拒绝）。

行为（镜像 `AutoFillPriceFromHistory`，改范围与表）：

1. 权限：报价人本人或管理员；`dqzt=10` 禁止改价。  
2. 查询当前单 `fabh` 下 `LEN(x_bm)=8` 且 `x_lx=13` 的行。  
3. 规格空 / 指纹算不出 → 计入未匹配。  
4. 批量查 `STD_L2_PRICE_HISTORY WHERE x_lx=13 AND x_wzdh IN (...)`。  
5. **仅当** `x_bjb_dj`（及写回口径与现有一致的 `x_bj_dj` 等）为 0 时更新，**不覆盖**已填非零价。  
6. 事务内批量更新；返回 `matched / updated / unmatched / total` 与可选价格映射（供前端刷表）。

### 6.2 可选：参考价列（非必做）

属性表若需「参考价」列，可另加 `GetL2ReferencePrice(fabh)`，逻辑同元件参考价，仅查 `x_lx=13`。首版可只做一键填价。

### 6.3 与「引用历史报价」的隔离

| 按钮 | 视图 | 表 | `x_lx` |
|------|------|-----|--------|
| 引用历史报价 | 柜/器件元件表 | `STD_PRICE_HISTORY` | 11 |
| 引用历史壳体价格 | 属性视图（壳体） | `STD_L2_PRICE_HISTORY` | 13 |

---

## 7. 前端（属性视图）

### 7.1 按钮

- 文案：**「引用历史壳体价格」**  
- 位置：`#sync-housing-spec-btn` **之后**（同一状态栏右侧按钮组）。  
- 显隐：与「同步壳体尺寸」一致——仅壳体属性节点（`x_lx=13`）且 `CanEdit` 时显示。  
- 辅料 / 安装 / 包装节点：**不**显示该按钮。  
- 权限/只读：与现有属性编辑一致。

### 7.2 推荐操作顺序

1. 同步壳体尺寸（解析失败禁止；范围可确认）→ 规格与 `x_wzdh` 规范化。  
2. 引用历史壳体价格 → 按指纹填单价为 0 的行。  

允许只做第 2 步：对已是标准 `H*W*D` 的行仍可命中；非标准规格命中率低。

### 7.3 交互

- 执行中禁用按钮 + 提示「正在匹配历史壳体价格…」。  
- 完成后信息栏：`已匹配 M/N …，更新 K 行，U 行无历史记录`。  
- 幂等：重复点击只填仍为 0 的单价。  
- 成功后刷新属性表（或局部 setData），保证金额列重算。

---

## 8. 实现顺序（建议）

按项目惯例：`Model → Service/Helper → Controller → View → JS`，外加 DDL/SP。

| 步骤 | 内容 |
|------|------|
| 1 | DDL：`Docs/create-std-l2-price-history.sql`（建表 + 唯一索引；可选 `x_lx=13` 检查约束） |
| 2 | SP：`Docs/SP_RefreshL2PriceHistory.sql`（**仅 `x_lx=13`**）；可选 Agent 作业说明 |
| 3 | 回填：历史已成立方案中壳体行规范化 `x_wzdh`（或 SP 内联规范化）后首次刷新 |
| 4 | 实体 `StdL2PriceHistory` + `DbSet` 映射（或首版继续 `SqlQueryRaw`，与元件一致） |
| 5 | 保存/同步壳体时写规范化 `x_ggxh` + `x_wzdh`（若同步已写规格，补 `x_wzdh`） |
| 6 | `AutoFillL2PriceFromHistory` API（固定壳体） |
| 7 | FillPrice 属性栏按钮 + `quotation-fill-price.js` |
| 8 | 手工验证：同尺寸已成立单 → 刷新 → 新单引用填价 |

**不改**：元件「引用历史报价」、`STD_PRICE_HISTORY`、别名表；辅料/安装/包装填价流程保持手工。

---

## 9. 风险与未决项

| 风险 | 说明 | 缓解 |
|------|------|------|
| 材质未进指纹 | 同尺寸不同材质会共价 | 材质进规格或未来加列；业务接受均价/最新价 |
| SQL 与 C# 尺寸规范化不一致 | 刷新命中率漂移 | 统一 Helper；或 SP 只认已规范化的 `x_wzdh` + 回填脚本 |
| 历史脏规格 | `操作箱 600W×…` 等无法解析 | 不入库；同步尺寸后再引用 |
| 样本过少 | 新尺寸无历史 | UI 明确未匹配数；不报错 |

**已拍板（无需再议）**：

| 项 | 结论 |
|----|------|
| 独立表 / 不加 `x_ktlx` / 键 `(x_lx, x_wzdh)` / 按钮在同步后 | 是 |
| 业务 / UI / API / SP | **仅壳体 `x_lx=13`**；12 辅料、14 安装、15 包装**不**保留历史价 |
| 源数据口径 | **仅 `BJFAT.dqzt=10`（已成立）+ 近 5 年**（`x_bjb_datetime`），与元件库一致 |

---

## 10. 验收要点

1. 库中存在 `STD_L2_PRICE_HISTORY`，唯一约束 `(x_lx, x_wzdh)`；表中仅有 `x_lx=13`（若有检查约束则违反插入失败）。  
2. `SP_RefreshL2PriceHistory` 跑通后：仅壳体、可解析尺寸且单价>0、已成立近 5 年的样本入表；同尺寸一条；**无** 12/14/15 行。  
3. 属性视图壳体节点：同步按钮后可见「引用历史壳体价格」；其它属性节点不显示。  
4. 单价为 0 的壳体行，指纹命中后写入历史 `last_price`；已有单价不被覆盖。  
5. 元件「引用历史报价」行为与数据不变。  
6. 解析失败的规格不产生错误更新，计入未匹配。

---

## 11. 交付物清单（实现时）

| 文件（拟定） | 用途 |
|--------------|------|
| `Docs/create-std-l2-price-history.sql` | 建表 |
| `Docs/create-f-normalize-housing-dim.sql` | 尺寸规范化函数（对齐 HousingDimensionHelper） |
| `Docs/SP_RefreshL2PriceHistory.sql` | 刷新（仅壳体） |
| `Docs/backfill-bjb-l2-housing-wzdh.sql` | （可选）壳体 `x_wzdh` 回填 |
| `PanelFlow.Infrastructure/Entities/StdL2PriceHistory.cs` | 实体 |
| `QuotationController.AutoFillL2PriceFromHistory` | 自动填价 |
| `FillPrice.cshtml` + `quotation-fill-price.js` | 按钮与交互 |
| 本文档 | 方案备查 |

---

*方案确认日期：2026-07-30；范围补充：仅壳体（同日）。实现以本文为准；若变更键或指纹口径，先改本文再改代码。*
