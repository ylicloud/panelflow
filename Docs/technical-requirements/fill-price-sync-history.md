# FillPrice「同步到历史价格」需求说明

> **状态：已被取代**  
> 请改读 [`price-history-source-whitelist.md`](price-history-source-whitelist.md)（有效来源白名单）。  
> 下文保留作已交付「直写 `STD_PRICE_HISTORY`」实现的备查，新功能勿再按此扩展。

---

历史价格表原先仅由夜间 `SP_RefreshPriceHistory` 从**已成立**（`BJFAT.dqzt=10`）报价单聚合。报价员在未成立单里已询到的最新价无法进入历史库，导致「引用历史报价」滞后。

目标：

- **不**把全部未成立单（含临时/测试）自动灌进历史库；
- 仅当报价员在汇总视图显式点击「同步到历史价格」时，把**本单**已填元件价写入 `STD_PRICE_HISTORY.last_price`；
- 写入前相对历史 `last_price` 做 **50%** 大幅变价预检；
- 夜间 SP 不得覆盖/删除这些询价发布。

## 2. 入口

| 项 | 约定 |
|----|------|
| 位置 | FillPrice **汇总视图**状态栏，「导出零价询价」左侧 |
| 可见 | `CanEdit` 且非只读，且 `dqzt ≠ 10` |
| 范围 | **始终全单**，不受左侧名称树筛选影响 |
| 键 | 按 `x_wzdh`（指纹），与历史表唯一键一致 |

## 3. 写入口径

- `x_lx = 11`、`LEN(TRIM(x_bm)) = 12`、`x_bj_dj > 0`、指纹非空（空则 `NormalizeSpec(x_ggxh)`）
- 跳过单价 0、无规格
- 同一 `x_wzdh` 本单多价：取一条（`x_bjb_datetime` 最新，并列 `x_bm` 较大），预览提示冲突数
- **不写** 壳体表 `STD_L2_PRICE_HISTORY`

### 字段策略

| 字段 | 行为 |
|------|------|
| `last_price` / `last_fabh` / `last_date` | 覆盖；`last_date = 点击时刻` |
| `ggxh` / `x_mc` | 用本单样本 |
| `x_dw` / `x_sccj` | 库中已有非空则保留 |
| `avg_*` / min / max | 不改；新型号插入时 `avg_price=last_price`、`avg_count=0` |

## 4. 变价预检（50%）

相对历史表 `last_price`（非本单旧值）：

- 历史无此指纹 → 「新增」，不做百分比校验
- 双方均非 0，且 `|本单价 − last_price| / |last_price| > 50%` → 列入待确认清单
- 本单价为 0 → 跳过，不发布
- 阈值常量 `0.5`，不做成页面配置

流程：`PreviewSyncPriceToHistory` → 前端确认（有超 50% 则展示清单）→ `SyncPriceToHistory`（须带确认标志，否则服务端拒绝）。

## 5. 夜间 SP 保护

源数据仍仅 `dqzt=10`。

- `WHEN MATCHED`：始终刷新均价统计；**仅当** `source.last_date >= target.last_date`（或 target 为空）时覆盖 `last_*` / ggxh / x_mc
- `WHEN NOT MATCHED BY SOURCE`：勿无条件 DELETE；`last_fabh` 仍指向未成立单的行保留

部署时须在目标库手工执行更新后的 `SP_RefreshPriceHistory.sql`。

## 6. 与「引用历史报价」关系

自动填价取 `last_price`（非均价）。同步成功后，其它报价单再点「引用历史报价」即可用到本次询价。

## 7. PriceHistory 维护页

- 主表增加「最新日期」列（`last_date`）
- 来源下钻：若 `last_fabh` 为未成立单，亦列出并标明「询价发布」

## 8. 明确不做

- 不把全部未成立单纳入 SP
- 不改自动填价取均价
- 不改壳体历史库
- 不加新表/新列
- 变价清单不支持逐行跳过
