# WP07-06 执行自查

## A–G

| 项 | 核对与证据 |
| --- | --- |
| A1 | [GR 联测](../../../../CP6.Tests/Erp/GoodsReceiptProviderInboundPostgreSqlTests.cs#L27) 比较不存在与撤权的 GR、到货和原键 404 正文原字节，另核跨租户专业原件与撤写权。 |
| A2 | [原键读门](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.cs#L145) 先查当前 `query`，按可信租户及当前操作人取得原键，再复用原件读门。联测覆盖撤权下同键异体、缺原键和已提交回包丢失，比较了状态及正文原字节。请求时延分布未单独量化。 |
| A3 | [PO 披露门](../../../../CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Receipt.cs#L20) 复用 PO 普通 `ReadOrder`，包括 RFQ、商业字段和现行源证明。详情与原命令共用到货和 PO 披露。 |
| A4 | [权限反射](../../../../CP6.Tests/PurPermissionAttributeTests.cs#L97) 按 HTTP 动词和模板登记新出口，原断言保留。 |
| B1 | [原 GR 入口](../../../../CP6.WebApi/Controllers/Pur/GoodsReceiptController.cs#L24) 继续调用原服务。新接口用版本路径独立解析。采购原入口、入库适配和旧 View 回归。 |
| B2 | 不适用。旧写端点及其绑定 DTO 未增加字段，新增版本路由进入独立 DTO。 |
| B3 | 不适用。旧采购确认及检收应用保留历史写者语义。 |
| C1 | [GR 叶构造](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.Scope.cs#L9) 共用稳定 Original、Source 与 Occurrence。IN 和 QA 联测按同一叶绑定。 |
| C2 | [边界 DTO](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderContractsV1.cs#L13) 新命令主键和幂等键要求小写 D 形。已存引用按 UUID 值比较。 |
| C3 | [请求 wire 用例](../../../../CP6.Tests/Pur/GoodsReceiptProviderPostgreSqlTests.cs#L19) 对照大写与规范请求。前端和 QA 联测包含大写等值比较。 |
| D1 | [前滚迁移](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261208061000_GoodsReceiptProviderV1.cs#L97) 用原表 ACL 直授和原 schema USAGE 派生。 |
| D2 | [实际角色探针](../../../../CP6.Tests/Pur/GoodsReceiptProviderPostgreSqlTests.cs#L28) 核部分历史读者和缺原 schema USAGE 的角色均无新业务权限。 |
| D3 | 同一探针核 PUBLIC、纯成员无直接授权、组员实际继承许可、撤组即失权及函数执行授权。 |
| D4 | 同一探针对照两份原头和原行的 SHA-256，前滚迁移保留历史。 |
| E1 | [面板原意图](../../../../cp6.web/src/views/pur/GoodsReceiptProviderPanel.vue#L209) 保存在当前 `identityStamp` 的会话槽。组件测试验证身份切换丢弃存档及迟到回包。 |
| E2 | [原键恢复](../../../../cp6.web/src/views/pur/GoodsReceiptProviderPanel.vue#L244) 在明确 `TECHNICAL_RETRY` 时保存回滚证明，关闭重开可同键同体重试。发出重试前清除回滚标记，再丢回包只查询原键。组件红态见 `frontend-rollback-red/vitest.log`，绿态见 `frontend-confirmed-rollback/vitest.log`。后端联测含 40001、40P01 与 COMMIT 应答丢失。 |
| E3 | 普通读响应绑定当前面板请求代次和准确标识。写响应匹配原动作、原键、准确原件与当前身份。组件测试覆盖关闭重开及身份变化后迟到回包。 |
| E4 | 初始表单、切模式、改对象、会话更换和重开按同一原意图入口处理。待确认期间锁定。明确回滚后可点[修改已回滚请求](../../../../cp6.web/src/views/pur/GoodsReceiptProviderPanel.vue#L160)，保留稿件并作废旧键。组件测试使用提交、修改、卸载重开和认证事件。 |
| E5 | 错误码映射到中文提示，未知提交与明确业务回滚分别处理。后者保留编辑能力。 |
| E6 | [回执比较](../../../../cp6.web/src/api/pur/goodsReceiptProvider.ts#L44) 校验输入及结果双方的原动作、原键、原件身份。缺字段处理为拒收并保留当前原键。Vitest 断言覆盖双侧缺、单侧缺和原型继承。逐动作字段盘点见 [交付报告](DELIVERY.md)。 |
| F1 | [IN 参加者](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.Inbound.cs#L142) 持用外层原生事务。GR 最终实收事实随同一 Stock／IN 事务提交。 |
| F2 | 联测注入 40001、40P01 与 COMMIT 回包丢失，核同键同体、只保存一份原业务效果。 |
| F3 | [预算聚合探针](../../../../CP6.Tests/Pur/GoodsReceiptProviderPostgreSqlTests.cs#L175) 和实际联测第二叶超量，两行均不能新占用。 |
| G1 | [交付报告](DELIVERY.md) 逐边记录 9 个直接下游和适用的后继。 |
| G2 | 隔离用例的实际消费者为 WP10-13 入库协议。真实到货与专业签发注册以及 WP10-14 的物理生产业务接线各有剩余出口。 |

## H 对抗探针

| 项 | 探针及实际观察 |
| --- | --- |
| H1 已提交事实 | `GoodsReceipt_G1_cut_excludes_own_grant_and_late_commit`。当前 cut 排除同事务授权和保存点子事务。第二连接固定旧 cut，另一连接提交后旧 cut 仍排除。联测另先写晚到的 PO 供应确认，当前预约预算继续只认已提交事实。`red-cut/tests.trx` 记录缺 GR 事实表，`green-cut/tests.trx` 记录前滚后的 1 项通过，`final-gr-authority/tests.trx` 记录最终绿态。 |
| H2 读门同体 | `GoodsReceipt_Purchase_source_40_60_grant_IN_adoption_unknown_quality_and_original_recovery`。不存在和撤权的 GR、到货、原键返回相同状态及正文原字节。撤权的异体占用走相同隐藏结果。 |
| H3 同事务同根一次 | `GoodsReceipt_H3_same_root_once_and_savepoint_restores_lock`。两参加者先后触达同 PO、到货和 GR 根，三个 SQL 锁计数均为 1。保存点回滚并再调用后均递增至 2。 |
| H4 强标签绑定目标 | `GoodsReceipt_Purchase_source_40_60_grant_IN_adoption_unknown_quality_and_original_recovery`。同版 40 和 60 的 GR，40 的标签用到 60 的更正请求返回 412。40 自身合法更正形成唯一范围后继。 |
| H5 跨 Owner 叶身份 | `GoodsReceipt_Purchase_source_40_60_grant_IN_adoption_unknown_quality_and_original_recovery` 覆盖后版先到、同事务暂存排除、缺口阻新登记、补链后同原键、IN 两批采用及同一原 Leaf。`qa-red/tests.trx` 记录把叶 ID 当收货根 ID 时的失败。`qa-alias-red/tests.trx` 记录等值的大写 `DocumentId`／`LineId` 被原字符串比较拒绝。修正用同一原叶定位并按 UUID 值匹配，保留回执的原引用。 |
| H6 互斥计量与守恒 | `GoodsReceipt_H5_H6_exact_split_aggregate_budget_and_nonprefix_void` 和联测共同覆盖 40／60 同源、第二叶导致合量超收、暂存量维持占用并阻断下一批、重叠区间、原 100 中段 VOID 与尾端维持、旧实收与质量轴独立。实收回执和范围后继共用同一 GR 事实，计量各自沿原轴。 |
| H7 设计卡引用 | 不适用，本卡为 CODE，源合同接线及原验收引用在 [AC 映射](AC.md)。 |

上述适用探针全部包含在 `final-gr-authority/tests.trx` 的 7 项结果中。红态原件和对应 SHA-256 见交付报告。
