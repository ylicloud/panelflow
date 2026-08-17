# 技术需求（按模块）

本目录存放**可独立维护**的模块级技术需求说明，与 `../technical-logic.md`（总览与跨模块原则）搭配使用。

面向报价员的操作步骤见 **[用户操作手册](../user-manual/README.md)**（`Docs/user-manual/`）。

| 文件 | 内容 |
|------|------|
| [contract.md](contract.md) | 制造合同 `XMYLB` |
| [customer-and-contacts.md](customer-and-contacts.md) | 客户 `KHYLB`、联系人 `KHYLB_CONTACT` |
| [quotation.md](quotation.md) | 报价单 `BJFAT`、`BJB` |
| [fill-price-summary-view.md](fill-price-summary-view.md) | FillPrice「汇总视图」（跨柜 L3 元件汇总改价） |
| [fill-price-sync-history.md](fill-price-sync-history.md) | （已取代）FillPrice 直写历史价；见白名单方案 |
| [price-history-source-whitelist.md](price-history-source-whitelist.md) | 历史价格有效来源白名单 `STD_PRICE_SOURCE` |
| [quotation-reimport-sop.md](quotation-reimport-sop.md) | 报价单重新导入 Excel 操作指引（不改代码） |
| [price-query-api.md](price-query-api.md) | 元件历史价格查询 API（`/api/price`） |

字段级映射见 `../database-mapping.md`。
