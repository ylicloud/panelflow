# BJB 表结构说明（报价表明细）

> 报价单明细主表，与头表 `BJFAT` 通过 `fabh`（方案编号 / 报价单编号）关联。  
> 本系统是围绕 `BJB` 树形编码与计价字段实现导入、填价、汇总的核心表。  
> 字段物理定义见 `Docs/database/databaseStructure.csv`（`dbo.BJB` 行）；C# 实体见 `PanelFlow.Infrastructure/Entities/BjbItem.cs`。

---

## 1. 表定位

| 项目 | 说明 |
|------|------|
| 表名 | `BJB` |
| 主关联 | `BJB.fabh` = `BJFAT.fabh` |
| 粒度 | 一行 = 树中一个节点（单元 / 属性分类 / 元件明细 / 特殊汇总行） |
| 逻辑主键 | 同一报价单内 `(fabh, x_bm)` 唯一（历史库无显式 PK，应用层保证） |

一张报价单在 `BJB` 中构成**一棵树 + 两条特殊行**：

- 正常业务行：`x_bm` 长度为 **4 / 8 / 12** 位（三级编码）
- 特殊行：`x_bm = '0'`（占位头行）、`x_bm = '9999'`（`x_mc = 总计` 汇总行）

新建报价单时事务内自动插入 `0` 与 `9999` 两行（见 `database-mapping.md` §8.3）。

---

## 2. 编码 `x_bm`：三级树（每级 4 位）

`x_bm`（`char(100)`）为**项目编码**，按长度分层：

```
[ 第1级 4位 ][ 第2级 4位 ][ 第3级 4位 ]
  单元编码     属性编码     明细序号
```

### 2.1 第 1 级（4 位）— 单元

- 从 `0001` 起按同级顺序递增（`0002`、`0003`…）
- 表示**报价单元**，常见为：
  - **控制柜**（导入 Excel 后生成）
  - **运费、保费、侧板、备件、附件** 等（结构维护时从通用项字典挂入的 Level 1 补充项）
- 若该单元**没有** 8 位子行，则视为 **Level 1 叶节点**（`NodeType = leaf`），在填价页直接展示自身行的价格字段
- 若有 8 位子行，则为 **控制柜节点**（`NodeType = cabinet`），其下挂属性分类

示例：`0001` = 第 1 个控制柜；`0003` = 第 3 个单元（可能是运费等）。

### 2.2 第 2 级（8 位）— 单元属性 / 费用分类

- 编码 = **父级 4 位** + **本层 4 位序号**（从 `0001` 递增）
- 表示该单元下的**属性分类**或**附加费用项**，例如：
  - `0001` 后缀 → **器件**（`x_lx = 1`，固定首位，锁定不可删）
  - `0002` → 辅料（`x_lx = 12`）
  - `0003` → 壳体（`x_lx = 13`）
  - `0004` → 安装（`x_lx = 14`）
  - `0005` → 包装（`x_lx = 15`）
  - 以及唛头、抽真空、干燥剂等（`x_lx = 16/17/18` 等，字典驱动）

示例：`00010001` = 第 1 柜下的「器件」节点；`00010002` = 同柜「辅料」。

**与第 3 级关系：**

- 仅 **器件**（后缀 `0001`）下挂 **12 位元件明细**（柜内元器件 BOM）
- 其他第 2 级节点通常**无** 12 位子行，在填价页作为**附加费用项**直接填价（规格、单价、数量等写在 8 位行自身）

判断规则（代码）：存在 `x_bm` 以该 8 位编码为前缀的 12 位行 → `HasLevel3Children = true`。

### 2.3 第 3 级（12 位）— 属性详情（目前主要是柜内元件）

- 编码 = **父级 8 位** + **本层 4 位序号**
- 当前业务中，**仅挂在「器件」节点（`…0001`）下**，表示**柜内元件**一行
- `x_lx = 11` 标识元件行；填价进度、历史价匹配、自动填价均以 `x_lx = 11` 且 `len(x_bm) = 12` 为口径

示例：`000100010001` = 第 1 柜 → 器件 → 第 1 个元件。

### 2.4 编码示例树

```text
BJFAT.fabh = 2026-02-012
├── x_bm=0                          （系统占位，UI 不展示为业务节点）
├── x_bm=0001  x_mc=1#控制柜        （Level 1 控制柜）
│   ├── x_bm=00010001  x_mc=器件    （Level 2，x_lx=1，有 12 位子行）
│   │   ├── x_bm=000100010001  x_mc=断路器 …   （Level 3 元件，x_lx=11）
│   │   └── x_bm=000100010002  x_mc=接触器 …
│   ├── x_bm=00010002  x_mc=辅料    （Level 2 附加费，无 12 位）
│   └── x_bm=00010003  x_mc=壳体
├── x_bm=0002  x_mc=运费            （Level 1 叶节点，无 8 位）
└── x_bm=9999  x_mc=总计            （汇总占位行）
```

### 2.5 重编码（排序）

- 树中增删、拖拽排序后，按**父子关系 + 同级顺序**重新生成 `x_bm`（父前缀 + 4 位序号），子节点随父节点一并变更
- 等价于 PB「报价单重新排序」；实现见 `QuotationStructureService.ReencodeTree`
- **保留计价字段**（`x_dj`、`x_bj_dj`、`x_sl` 等），只改结构字段（`x_bm`、`x_mc`、`x_lx` 等）

---

## 3. 类型字段 `x_lx`

`x_lx` 是节点的**稳定业务类型身份**，用于汇总分桶、属性视图分组、填价口径，**不等于**编码层级。

| 层级 | 典型 `x_lx` | 含义 |
|------|-------------|------|
| Level 1 | `1` | 单元（控制柜或费用项） |
| Level 2 | `1` | 器件（固定后缀 `0001`，其下挂元件） |
| Level 2 | `12` | 辅料 |
| Level 2 | `13` | 壳体 |
| Level 2 | `14` | 安装 |
| Level 2 | `15` | 包装 |
| Level 2 | `16`~`18` 等 | 唛头、抽真空、干燥剂等（字典扩展） |
| Level 3 | `11` | **元件 / 器件明细行**（柜内 BOM） |

**常用查询口径：**

- 柜内元件：`x_lx = 11` 且 `LEN(RTRIM(x_bm)) = 12`
- 器件节点（Level 2）：`x_lx = 1` 且 8 位编码后缀为 `0001`
- 填价进度：元件行 `x_bj_dj > 0` 视为已填价
- 历史价 / 自动填价：元件行且 `x_wzdh` 非空

属性视图（FillPrice）：按 Level 2 行的 `x_lx` 跨柜分组（跳过 `x_lx = 1` 的器件行；器件总览用柜体视图根节点「项目元件汇总」，不做属性视图双入口）。

**项目元件汇总 / 填价进度口径**（`GetProjectComponentSummary`、`GetProjectFillProgress`）：

- 12 位编码且中间四位 `0001`
- **排除**「同步壳体尺寸」写入的 L3：`x_mc` 为历史纯简称「柜/台/箱/盒」，或以 `[柜]`/`[台]`/`[箱]`/`[盒]` 开头（如 `[柜]+P1控制柜`）；判定见 `BjbKtlxHelper.IsSyncedHousingBodyName`（单价恒 0、不参与填价）
- 进度看板与汇总列表使用同一排除规则，避免未填价被同步行污染

**零价询价导出**（`ExportZeroPriceInquiryExcel`）：上述口径 + `x_bj_dj = 0`，按名称+规格汇总 `SUM(x_sl)`，Excel 仅三列：元件名称、规格型号、数量。FillPrice 根节点汇总视图提供按钮；HTTPS 下可另存为选路径，HTTP(IP) 回退浏览器下载文件夹（同 MergeExcel）。

### 3.1 柜体类型 `x_ktlx`（与 `x_lx` 分离）

Level 1 单元行上的 **柜 / 台 / 箱 / 盒** 身份由可空列 `x_ktlx` 表达，**不改变** Level 1 的 `x_lx = 1`。

- 只写在 4 位 Level 1 业务行；L2/L3 与 `0`/`9999` 保持 `NULL`
- 枚举：`1` 控制柜 / `2` 操作台 / `3` 操作箱 / `4` 操作盒 / `5` 其他 / `NULL` 非实体或不适用
- 导入时按 Level 1 `x_mc` 推断柜/台/箱/盒，否则为 `5`（其他）；详见方案文档 §5.1
- 完整方案（写入规则、统计口径、填价页汇总条、否决项）见 **[bjb-x-ktlx-design.md](bjb-x-ktlx-design.md)**；DDL 见 `Docs/alter-bjb-x-ktlx.sql`

---

## 4. 主要字段说明

以下与 `databaseStructure.csv` 及当前 C# 映射一致；**填价页主用字段**加粗。

| 字段 | 类型 | 说明 |
|------|------|------|
| `fabh` | char(20) | 报价单编号，关联 `BJFAT` |
| `x_bm` | char(100) | 树编码（见 §2） |
| `x_mc` | char(50) | 名称（柜名 / 分类名 / 元件名） |
| `x_ggxh` | char(50) | **规格型号**（元件匹配、历史价关键字段） |
| `x_dw` | char(10) | 单位 |
| `x_dj` | numeric(18,4) | 销售单价（历史字段，部分场景仍用） |
| **`x_bj_dj`** | numeric(18,4) | **报价单价**（FillPrice 主展示/编辑列） |
| `x_sl` | numeric(18,4) | 数量 |
| `x_fdds` | numeric(18,4) | 报价浮动（%） |
| `x_sccj` | char(50) | 厂家 |
| **`x_wzdh`** | char(100) | **物资代号 / 标准化指纹**（跨单匹配、历史价、别名） |
| `x_bjb_dj` | numeric(18,4) | 报价表单价 / 基准价 |
| `x_bjb_bj` | numeric(18,4) | 市场价 / 报价比价 |
| `x_bjb_datetime` | datetime | 报价表时间 |
| `x_bjb_fdds` | numeric(18,4) | 报价表浮动 |
| `x_bj_fdds` | numeric(18,4) | 本点数 |
| `x_wzfy` | numeric(18,4) | 物资费用 |
| `x_flbh` | char(50) | 分类编号（汇总用） |
| `x_key_ry` | char(50) | 关键人员 |
| `x_jsgsbh` | numeric | 系数 |
| `x_bz` | char(300) | 备注 |
| `x_lx` | int | 类型（见 §3） |
| `x_ktlx` | int NULL | **柜体类型**（仅 Level 1；见 §3.1 / [bjb-x-ktlx-design.md](bjb-x-ktlx-design.md)） |
| `x_cgf` | int | 采购标志：`1`=需采购（默认），`0`=不采购（客户提供）。填价汇总视图可切换；正式汇总时 `=0` 的元件金额不计入 `BJB_XMYJB.x_zje`，数量记入 `x_bcg_sl` |

**金额计算（填价 UI）：**

```text
行金额 = x_bj_dj × (1 + x_fdds / 100) × x_sl
```

---

## 5. 与本系统功能的对应关系

| 功能 | 涉及的 BJB 层级 / 字段 |
|------|------------------------|
| 导入元件 Excel | 生成 Level 1 柜 + Level 2 五类 + Level 3 元件行 |
| 填写报价 FillPrice | L1 柜 → 附加费用（8 位无子行）；L2「器件」→ 12 位元件表；根节点 → 项目元件汇总 / 零价询价导出 |
| 报价单详情 Details | 同 FillPrice 布局，只读（可导出零价询价） |
| 结构维护 | 增删改 L1/L2/L3 通用项，`x_bm` 重编码 |
| 引用历史报价 / 自动填价 | `x_lx=11` 元件行 + `x_wzdh` / `x_ggxh` |
| 报价单汇总 | 读 `BJB` 写入 `BJB_HZB`、`BJB_XMYJB` 等（见 `pb9报价单汇总与重排流程分析.md`） |

**代码入口：**

- 树构建：`QuotationController.BuildQuotationPriceViewModelAsync`
- 结构写回：`QuotationStructureService`
- 柜内元件 API：`GetCabinetComponents`（含 `x_bz`；12 位、`x_bm` 前缀匹配；显示序：普通元件在前，同步壳体尺寸行置底；组内再按 名称 → 去掉「(客)」的型号 → 编码）；字段自动保存含备注 `SaveCabinetComponentFields`
- 附加费用 API：`GetCabinetAdditionalItems`（8 位、无 12 位子行）
- 项目元件汇总：`GetProjectComponentSummary`（排除同步壳体尺寸 L3）
- 零价询价导出：`ExportZeroPriceInquiryExcel`

---

## 6. 约束与注意事项

1. **不要**在应用层随意改 `fabh`、`x_bm` 长度规则或 `x_lx` 语义（与 PB 汇总槽位 `x_zj1..x_zj10` 对齐）。
2. **不要**用 `x_bm` 位段或 `x_lx` 区分柜/台/箱/盒；柜型用 `x_ktlx`（见 §3.1）。
3. 删除报价单结构时，保留 `x_bm IN ('0','9999')` 的策略因功能而异（导入保存方案会 `DELETE … NOT IN ('0','9999')` 后整树重写）。
4. `char(n)` 字段按 GBK 字节计长度，导入截断见 `BjbImportFieldLimits`。
5. 实体 `BjbItem` 仅映射部分常用列；结构维护写回使用原生 SQL 写入更多列。
6. 异常编码（长度非 4/8/12）在结构服务中记为 **orphan**，不应在正常业务流程中出现。

---

## 7. 相关文档

- 柜体类型 `x_ktlx` 方案：`Docs/database/bjb-x-ktlx-design.md`
- 柜体类型 DDL：`Docs/alter-bjb-x-ktlx.sql`
- 壳体类型与材质分类（字典草稿）：`Docs/壳体类型与材质分类.md`
- 报价业务流程：`Docs/technical-requirements/quotation.md`
- 字段映射（新建/删除联动）：`Docs/database/database-mapping.md` §8
- 元件结构维护需求：`.kiro/specs/quotation-element-maintenance/requirements.md`
- 导入规则：`.kiro/specs/import-components-redesign/requirements.md`
- PB 汇总流程：`Docs/pb9报价单汇总与重排流程分析.md`
