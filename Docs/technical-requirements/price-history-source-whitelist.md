# 历史价格有效来源白名单

> 状态：已落地  
> 范围：`STD_PRICE_SOURCE`、`SP_RefreshPriceHistory`、FillPrice 汇总视图、PriceHistory 维护页  
> 取代：[`fill-price-sync-history.md`](fill-price-sync-history.md)（直写 `STD_PRICE_HISTORY` + SP 打补丁）

## 1. 目标

历史价格样本来源统一为：**有效来源白名单中的报价单**（再减去剔除清单）。

- 已成立报价单：自动进入白名单（`source_type=Established`）
- 未成立但已询价：报价员本人在汇总视图「纳入」
- 可「移出」；移出后下次（及立即）重算不再使用该单价格
- **管理员不参与**纳入/移出业务

## 2. 表 `STD_PRICE_SOURCE`

| 列 | 说明 |
|----|------|
| `fabh` | PK，报价单号 |
| `source_type` | `Manual` / `Established` |
| `is_active` | 1=参与聚合；0=已移出（软删除，避免已成立被 SP 再次自动插入） |
| `added_by` / `added_at` | 审计 |
| `updated_at` | 最近变更 |

首次部署：将现有 `BJFAT.dqzt=10` **且近 5 年内有有效元件价**（与 SP 聚合同口径：`x_lx=11`、`x_bj_dj>0`、指纹非空、`x_bjb_datetime` 近 5 年）的方案灌入为 `Established` + `is_active=1`。过旧成立单不入白名单。

## 3. 入出规则

| 动作 | 规则 |
|------|------|
| 新发现已成立 | SP/刷新前：`dqzt=10` 且白名单**无此 fabh** → INSERT Established。已存在（含 `is_active=0`）不自动复活 |
| 手工后成立 | 若行存在：`source_type` 改为 Established（不插第二行）；`is_active` 保持原值 |
| 纳入 | 本人报价员：INSERT 或 `is_active=1`；类型未成立则为 Manual，已成立则为 Established |
| 移出 | 本人报价员：`is_active=0`；下次及可选立即重算剔除 |

聚合：`is_active=1` 的白名单 JOIN BJB，再排除 `STD_PRICE_EXCLUSION`。

## 4. 权限

| 角色/场景 | 纳入/移出 | 已纳入标志 |
|-----------|-----------|------------|
| 报价员 + 本人 + `FillPrice` 汇总 | 可 | 显示 |
| 管理员 | **不可**（接口拒绝） | 可只读看 |
| `Quotation/Details` | 无按钮 | 可显示 |
| 非本人 | 不可 | 可只读看 |

校验：`RoleName == Quoter` 且 `bjr == 当前用户`；**禁止** `isAdmin ||` 放行。

## 5. UI

- FillPrice 汇总：徽章 +「纳入历史来源」/「移出历史来源」；纳入前可保留相对 `last_price` 超 50% 预检
- Details：仅徽章
- PriceHistory：Tab「有效来源」为主（只读列表 + 提示请在汇总视图操作）；「剔除清单」降级为次 Tab

## 6. SP

`SP_RefreshPriceHistory`：

1. 将尚不在白名单、且近 5 年有有效元件价的 `dqzt=10` INSERT 为 Established（与种子口径一致）  
2. 将白名单中已是 `dqzt=10` 的行 `source_type` 更新为 Established  
3. 仅从 `is_active=1` 来源聚合 MERGE `STD_PRICE_HISTORY`（元件行仍要求近 5 年）

不再依赖「未成立直写 last_price + last_date 保护」。

## 7. 迁移已落地的「同步直写」

- 按钮语义改为纳入/移出白名单，纳入后立即 `RefreshHistory`（或等价）
- 废弃对历史表的直接 upsert 作为主路径
