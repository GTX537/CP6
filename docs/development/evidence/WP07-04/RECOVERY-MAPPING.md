# 原键恢复、回执匹配与写者对照

## 原键及当前披露权

GET 原键经 `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:257`，同键写入重放经 `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Commands.cs:126`，封闭键占用和冲突经 `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Commands.cs:252`。三者均先调用 `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:233`。原件可读后才比较原方法、规范路径及原字节。

| 回执引用的对象或能力 | 普通读门 | GET 原键 | 同键同体／异体 | 封闭时键已占用 |
|---|---|---|---|---|
| 租户、真实主体、启用菜单、现动作、角色、字段及非空站点 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:59` | 复用 | 复用，之后再比指纹 | 复用，之后再决定 409 |
| PO、商业修订、行、交期、目标行和来源份额 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:156`、`CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:168` | 复用 | 复用，之后再比指纹 | 复用，之后再决定 409 |
| RFQ 来源组、准确报价、供应商、PR 原行、来源版本及商业依据 | `CP6.Core/Services/Pur/RfqRevisionOwner.Handoff.cs:79`、`CP6.Core/Services/Pur/RfqRevisionOwner.cs:78` | 复用 | 复用，之后再比指纹 | 复用，之后再决定 409 |
| 非 RFQ 来源包、物料、供应商、币种、源份额和技术版本 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Authorized.cs:33` | 复用 | 复用，之后再比指纹 | 复用，之后再决定 409 |
| 准备单及其可读来源、已验证依据和已建订单 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Preparation.cs:28` | 复用 | 复用，之后再比指纹 | 复用，之后再决定 409 |
| 审批决定、披露、原回应、当前声明、日历及确认政策的历史版本 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:204` | 复用 | 复用，之后再比指纹 | 复用，之后再决定 409 |
| FM15 本次版本／采用回执 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Tax.cs:52` | 复用 | 复用，之后再比指纹 | 复用，之后再决定 409 |
| F09 本次采用键、结果与准确汇率 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:192` | 复用 | 复用，之后再比指纹 | 复用，之后再决定 409 |
| 原命令的所属主体、历史站点及 journal 原字节 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs:233` | 复用 | 复用，之后再比指纹 | 复用，之后再决定 409 |
| 已封闭的采购组、原撤销请求及份额 | `CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.GroupStop.cs:19`；`CP6.Core/Services/Pur/RfqRevisionOwner.Handoff.cs:96` | 复用 | 先复用普通组及依据读门 | 先复用相同读门，再裁决占用 |

恢复探针覆盖两行订单新建、供应回应子件撤权与恢复、未命中及相同占用键异体时的顺序。各对象逐一撤权和传输字节对照的实测范围以自查表为准。

RFQ 普通组查询先校验原组。可选 PO 投影复用 PO 当前权限以及订单或停止原件读门。权限拒绝回滚投影的保存点，RFQ 继续返回原组正文。PO 原键恢复仍由上表读门裁决。`CP6.Core/Services/Pur/RfqRevisionOwner.Store.cs:249`、`CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.Commands.cs:76`。

## 浏览器回执必需字段

| 比较项 | 意图侧 | 回执侧及缺字段处理 |
|---|---|---|
| 当前身份、尝试代次、状态 | 原会话身份、正有限安全整数、已知状态必须齐全 | 与共享存储逐字段比对，迟到回包丢弃 |
| 原命令键、目标 ID | 规范化非零 UUID | commandId、targetId 同样检查；单边缺或双边缺均保留原键 |
| 原方法、路径和请求字节 | 原请求 SHA-256 及非空正文 | requestHash 必须存在且等于原值 |
| 动作、结果种类与效果 | 动作须为自身声明的能力 | outcome、effect、resource.kind 逐项核对固定组合 |
| 资源、版本与商业修订 | 按动作选择订单、修订或准备单身份 | resource.id、version、businessRevision 均必传；省略、继承属性、空串均拒绝 |
| 发行 | 意图须有合法 revision | 回执资源 UUID 与该修订按值相等 |
| 已记录的拒绝 | 确认意图 | 仅接受符合合同的 REJECTED、CONFIRMATION_BLOCKED 与交期错误码组合 |
| 原键封闭 | 绑定原键、封闭键、方法、准确路径及摘要 | 所有绑定均须存在并匹配；全局准备／审批命令明确要求 targetId 为 null |

`cp6.web/src/auth/poRecovery.ts:81`、`cp6.web/src/auth/poRecovery.ts:127`。`cp6.web/src/views/pur/PurchaseOrderCommercialPanel.spec.ts:31`。

## 既有写者及实际边界

| 写者或入口 | 写入对象及边界 |
|---|---|
| PurchaseOrderService.CreateAsync；旧 PurchaseOrderController.Create；PurchaseOrderView | 旧表与旧 DTO 继续原入口。登记 RFQ 来源及保留 PO 号受数据库触发器保护。 |
| PurchaseOrderService.SubmitForApprovalAsync、审批回调、CancelAsync、RefreshStatusAsync | 操作旧订单状态与锚点。新修订仅在 cp6_po_v1 发布或确认。 |
| PurchaseRequestService 与 RfqService 转 PO | 原调用 CreateAsync，旧 PR 通过原申请行查询，原 RFQ 按 SourceRfqNo 登记。新 PR 明确使用原生 Grant，RFQ 使用完整 Claim。 |
| GoodsReceiptService、ThreeWayMatchService、SubcontractService、PurReconcileService | 旧收货、三单匹配、委外和对账读写旧表预算、数量及状态。新分交期的接入见 WP07-06、WP07-12，财务联验见 WP14-06。 |
| PurchaseOrderCommercialPanel → PurchaseOrderController → PurchaseOrderCommercialOwner | 正常采购订单页面能建单、发行、登记回应和按交期确认。受控写入在同一 PostgreSQL 事务内。 |
| RfqRevisionOwner 与 PurchaseRequestSourceOwner | RFQ 保留原组和摘要；PR 在 PO 的外层事务执行份额并记出站事实。RFQ 的来源已入账仍需来源 Owner 完整覆盖凭据。 |

`CP6.Core/Services/Pur/PurchaseOrderService.cs:55`、`CP6.Persistence.PostgreSql/Migrations/Core/20261203210000_PurchaseOrderCommercialOwner.cs:135`、`CP6.Core/Services/Pur/PurchaseRequestSourceOwner.Po.cs:10`。

组级未执行凭证要求可信 RFQ 原请求、完整 Grant 集、唯一执行路径、代次和截止。创建与撤销共用创建键事务锁。已执行时回 TOO_LATE_EXECUTED；晚到建单可读原封闭结果。前端同时检查意图清单、目标、代次、原路由、份额、终态及空效果。

## 页面草稿和原键的作废入口

| 用户操作或页面事件 | 实际行为 | 代码位置 |
|---|---|---|
| 录入或编辑正文、改操作、重置准备单草稿 | 更新本面板的草稿代次，以本面板的回滚尝试快照比对共享记录 | `cp6.web/src/views/pur/PurchaseOrderCommercialPanel.vue:105`、`cp6.web/src/auth/poRecovery.ts:75` |
| 换订单或来源、改组键或摘要 | 清理本面板的派生草稿，旧响应不能回填新对象 | `cp6.web/src/views/pur/PurchaseOrderCommercialPanel.vue:106`、`cp6.web/src/views/pur/PurchaseOrderCommercialPanel.vue:174` |
| 加载订单或创建结果回填 | 先取得当前身份与代次，返回时再核对，按已读订单准备操作 | `cp6.web/src/views/pur/PurchaseOrderCommercialPanel.vue:125` |
| 收起或重开、换身份、卸载 | 作废本面板的待回包。打开时仅自动查询本面板持有或没有面板持有的原键。换身份时重新同步共享记录 | `cp6.web/src/views/pur/PurchaseOrderCommercialPanel.vue:176`、`cp6.web/src/views/pur/PurchaseOrderCommercialPanel.vue:187` |
| 原键查询、重放或封闭返回 | 比较共享存储中的身份、原键、代次和状态，仅处理对应尝试 | `cp6.web/src/auth/poRecovery.ts:136`、`cp6.web/src/auth/poRecovery.ts:188` |
