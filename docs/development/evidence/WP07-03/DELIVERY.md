# WP07-03 询价修订、供应报价与选定依据

## 开工依据

DEV-2 在 `925669c5b49456efe96e53360211f95a846ad008` 领取 `codex/wp07-03`，责任资源为 `Main:PUR-RFQ-01`。9 个直接前置和递归涉及的 33 张卡均已 DONE，含 WP02-13b、WP02-14b。准确原目录含 248 条原 AC 和 47 条必需补充场景。工作簿 R04 保留 29 张表的逐行读取记录。证据目录为 `D:/CP6-test-artifacts/WP07-03/exec-20261203T053537Z/`。

## 编码前固定的不变量

| 对象 | 业务约束 |
| --- | --- |
| 询价、报价、采购选择 | 保存准确版本、前驱和不可变内容。报价后继保留旧报价和原选择引用。 |
| 命令 | 租户内唯一原键绑定主体、HTTP 方法、规范路径及完整原始 UTF-8 字节。同键异体拒绝。未知提交只按原键查询。 |
| 业务摘要 | RFQ-CANON-1 按字段所属的精度、集合身份与有序阶梯计算摘要，并保留规范正文以核对冲突。 |
| 商业依据 | 使用原报价和实际分配数量计算阶梯。按准确供应商、站点、结算币、目的地、付款、计价范围和适配版本形成组。固定费用按确切发生项计一次，拒绝跨组或无来源的费用。 |
| 来源保护 | 保存选择及冻结依据均不占源量。提交组时对准确 Grant、数量、单位和版本整组核实，任何一份失败均回滚。 |
| 采用与权限 | 商业伙伴、财务资料及适用汇率由提供者在实际消费者事务中核对。业务原件、用途、命令、审计共同提交。新效果在提交点核权，历史按当前普通对象读权逐项恢复。 |
| 兼容性 | 对未登记旧资料保留原入口。已登记对象不能通过旧写者跳过不可变版本、商业条件和原命令。 |
| 页面与重试 | 同身份共享原键和原正文。迟到响应只影响其匹配请求。已确认回滚可以同键同体重试，提交结果未知时保留恢复记录。 |

## 原卡交付与接受条件

| 原卡条目 | 本卡出口 | 验证 |
| --- | --- | --- |
| 保存不可变询价、供应报价原件及 Selection 修订 | 发行、正式收录、选择应用均按准确版本保存，草稿修改留存原文。询价的范围替代及供应商按行撤回都有明确前驱和凭据。 | T01、T05、T06 |
| 准确商业兼容组、阶梯、费用发生项和来源 Claim | 先按实际分配数量与单位确定阶梯，再按准确商业条件分组。组提交在一次事务内保护全部 PR 授权份额并写待领取清单。 | T06–T09 |
| 原字节命令、RFQ-CANON-1 及供应价格来源 | 原始请求、业务规范正文和业务摘要各自留存。供应价从已应用 Selection 的准确分配、供应报价版本和商业条件生成，可查发布、更替和停用。 | T01–T04、T06、T09 |
| 正例，同组选定报价形成准确 PO 依据，后继保持旧选择 | 两行各 3 件，旧单价 12，两行各 36，整组单次费用 30，清单合计 102。正式收录单价 14 的后继后，旧选择、供应价及采购依据仍指向旧报价。 | T06 用同一真实采购 Owner、PR 服务和 PostgreSQL 事务贯通，最后从 PO 参加者接口读取 102 及两份 Claim。 |
| 反例，同键改 JSON 字节，以及费用、币种或来源不兼容 | 同键增删外层空白得 409。重复发生项的来源改变、跨组固定费、重复 Grant 均失败。外币费用保留原币，缺直接换算依据时不产生可比总额。 | T01、T03、T07–T09 |
| 反例，越权新效果、既有原件的当前披露、UNKNOWN | 追加新效果前核验当前身份、范围和动作。已有原件保留。收窄或恢复来源读权会同时改变详情与按原键输出。丢失 COMMIT 回包只查原键，只有已证明回滚才能同键同体重试。 | T02–T05、T10、T11、T15 |

原登记的输出包括实际 Owner、持久化状态、原结果、相关页面及接口，还有旧写者台账、原 AC 和修订映射、PostgreSQL 验证与采用证据。源码前置、卡定义和远端采用依据在原件 `intake.json`、`upstream.json`，本卡不变更台账状态。

## 采用范围与环境

- **真实消费者。** `RfqRevisionOwner` 在本卡正式业务路径中采用共享 RFQ 采番、WP02-13 当前主体与事务、WP04-02 供应商资格和用途、物料及币种准确版本、WP07-01 PR 源份额。Selection 应用在同一事务内固定 WP11-04/FM15 购进税和 WP11-10/F09 选率。FM15 核对意图、用途、原结果及审计，F09 绑定已选择的准确版本和 `REFERENCE_ONLY`。本卡生成依据及 Claim，并向 PO 暴露参加者。实际 PO 建单、发行、确认由 WP07-04 接入。
- **模拟的业务事实。** 全部数据均由本机隔离夹具产生。PR 的 APPROVED/APPLIED 上游事实（计划卡 WP07-02 在 WP07-04 后接入）、审批、技术适用、附件对收件人的披露、送达／适配能力、商业条款映射、模拟金额换算策略和来源覆盖回执使用显式夹具。F09 与 FM15 走实际提供者的真实代码路径。夹具内用于选率的 `REAL` 是该专业合同的受测枚举。本轮没有生产数据、实际汇率交易、实际投递或生产环境运行。
- **数据库。** PostgreSQL 18，独立回环实例。迁移 `CP6.Persistence.PostgreSql/Migrations/Core/20261203055000_RfqRevisionOwner.cs:10` 增加 RFQ 私有 schema、版本、状态原件、原键、来源映射、逐范围绑定、税用途、组请求及本地封闭记录。由旧权限直接持有者承接相应粒度，原件按租户、法人、站点查询。共享库和实际部署另行验收。

## 下游采用合同

公开根路径为 `/api/pur/rfq/v1/`。每个产生业务效果的 POST/PATCH 请求必须带单个 `Idempotency-Key`，标识按小写 D 形传输。发送者保存原方法、规范路径、原键及未改动的 UTF-8 正文。版本令牌按返回值原样传回。业务日期与带时区时间、精确十进制文本及 Owner/ID/版本三元组按字段合同传输。接口目录见 `CP6.WebApi/Controllers/Pur/RfqRevisionController.cs:13`，传输类型见 `CP6.Core/Services/Pur/RfqRevisionContracts.cs:6`。

| 入口 | 必传输入及消费者动作 | 结果 |
| --- | --- | --- |
| `POST rfqs`、`PATCH rfq-revisions/{id}`、`POST rfqs/{id}/revisions`、`POST rfq-revisions/{id}/issue` | 草稿提供 purpose、siteKey、buyerKey、lines、suppliers、attachmentRefs。编辑传 expectedVersion 与允许的修改字段。后继提供 predecessorRevisionId、expectedRfqVersion、reason。发行提供 expectedVersion、effectiveAt。范围重复时还须提交原绑定、前驱、scopeAtomKeys、oldToNew、份额、策略和原因。 | 询价根、修订号、回执及有效范围。来源、审批和收件人披露均从可信登记取证。 `RfqRevisionOwner.Selection.cs:64` |
| `POST rfqs/{id}/quotes`、`PATCH quote-versions/{id}`、`POST quote-versions/{id}/{record,withdraw,successors}` | 提供 rfqRevisionId、supplierKey、receivedAt、channel、准确行和凭据。正式报价需要外部报价号或替代凭单。撤回需 expectedVersion、reason、effectiveAt、quoteLineIds、supplierEvidenceRef。 | 已收录版本不可覆盖。撤回只影响列明的行。后继需原令牌、新凭据和原因。 `RfqRevisionOwner.Inquiry.cs:175` |
| `POST comparisons[/preview]`、`POST decisions`、`POST approval-intents` | 对准 rfqRevisionId、评估数量／单位、时间、币种、报价版本、amountPolicyRef。选择提供 comparisonId、purpose、allocations、reason、expectedBindings。每项指向准确报价版本、报价行、供应商、数量、单位和 Grant。应用须 subject 原件与预期版本、policyRef、reason。 | 预览无副作用。持久比价及 Selection 保留费用的来源、发生键、原币及实际分配。 |
| `POST prices/from-decisions/{id}`、`POST prices/{id}/{publish,successors,stop}`、`POST prices/search` | 从准确 expectedDecisionVersion、allocationId、reason 生成。发布校验 expectedVersion，有重叠时逐个列 supersedePriceVersionIds 及 scopeManifestRef。停用按 expectedVersion、reason、effectiveAt、siteKeys。 | 来源标为 RFQ_DECISION，历史报价及选择链接可回读。搜索按当前读权、查询时点和发布／停用状态。 `RfqRevisionOwner.Prices.cs:34` |
| `POST bases`、`POST bases/{id}/{freeze,release}` | 指定 decisionId、expectedDecisionVersion、allocationIds、reason。冻结提交 expectedVersion、expectedDecisionApplicationRef、adapterContractRef。放行提交 expectedVersion、expectedContentHash。 | 清单含组的稳定 canonicalGroupKey、令牌、准确商业与交付摘要、每行阶梯、每个费用发生项和每份来源。冻结与放行均未占用源份额。 `RfqRevisionOwner.Basis.cs:268` |
| `POST groups/{id}/submit`、`GET groups/{id}` | 必传 basisId、expectedBasisVersion、expectedVersion（组令牌）、expectedManifestHash。保存原键。可在组提交前后分别投影 preparation、execution、sourceDisposition、relationState、cancellation 和终态信息。 | 202 表示组意图和整组保护已提交。相同组原结果可恢复。来源覆盖到齐才从 POTENTIAL 到 CONSUMED，PO execution 仍取决于 PO Owner。 `RfqRevisionOwner.Basis.cs:336` |
| PO 同连接参加者 | `CP6.Core/Services/Pur/RfqRevisionOwner.Handoff.cs:51` 的 `EnlistPoBasis(transaction, group, manifestHash, ct)` 要求同一 DbContext 的 Serializable 原生事务。领取 `PUR-RFQ-PO/1` 的 groupKey、generation、manifestHash、selectionId、basisId、evidenceMode、manifest、claims。下游用稳定 Claim ID 去重、保存 PO 与 Inbox，在外层提交前调用返回的 FinalAuthority。 | 当前目标能力、份额保护、原清单和最终身份均须吻合。PO 交易结果、外部关系及撤销回执由各自 Owner 确认。 |
| `GET commands/{id}`、`POST commands/{id}/fence-unobserved` | 查询只携原键。封闭只适用于本地、尚未观察到的可证明命令，单独保存封闭键。正文带 originalMethod、originalPath、originalRequestHash。原键和封闭键一起加锁。 | 完整原回执，或同体 404。封闭确认是 CANCELLED_NO_EFFECT。BUSY 或 ALREADY_OBSERVED 应再查原键。迟到的原写得到 410。外部组意图进入其自己的恢复合同。 `RfqRevisionOwner.Fence.cs:59` |

**失败与恢复。** 输入合同错误 400。不可见对象、字段、菜单或动作均为 `404 RFQ_NOT_FOUND`。同键异体、版本或绑定冲突 409。费用／范围／目标能力等准入失败 422。带 `REJECTED` 与 `RFQ_APPROVAL_REJECTED` 的是已持久化决定，可查原件。其余业务拒绝按错误码修正。已确认回滚的 `503 TECHNICAL_RETRY` 可同键同体重试，`RFQ_OUTCOME_UNKNOWN`、丢响应或查询未命中保留原记录。计算和存储分别见 `RfqCommercialWire.cs:125`、`RfqRevisionOwner.cs:190`、`RfqRevisionOwner.Fence.cs:59`。

## 旧写者台账

旧 HTTP 入口位于 `CP6.WebApi/Controllers/Pur/RfqController.cs:28`，`cp6.web/src/views/pur/RfqView.vue` 保留旧工作区，同时装入询价修订面板。登记只在已迁移的 PostgreSQL schema 中按实际租户和业务键判定，已登记新原件不接受旧流程原地覆写。未登记继续执行原权限、DTO、校验和写入语义。

| 旧入口 | 登记检查及保留的原行为 |
| --- | --- |
| GET 列表、GET 单号 | `CP6.Core/Services/Pur/RfqService.cs:46`、`:65`。从普通旧详情和列表排除登记号，未登记原件继续可读。 |
| 从 PR 建询价 | `RfqService.cs:96`，按租户及已登记来源 PR 检查，沿用主线请购未命中的 E-PUR-067。 |
| 加供应商、报价、排名、选择 | `RfqService.cs:148`、`:195`、`:263`、`:300`。登记后沿用 E-PUR-061，未登记沿用各原有验收和错误码。 |
| 价格回写、转 PO | `RfqService.cs:347`、`:396`。在旧副作用之前核对登记。新实现分别采用带来源的供应价、准确依据与整组 Claim。 |
| 主线／候选同请求探针 | `CP6.Tests/Pur/RfqLegacyHttpPostgreSqlTests.cs:12`。旧报价 DTO 接受额外 expectedVersion。未邀请供应商的原响应为 `400 {"code":400,"message":"E-PUR-064"}`，无报价行。改为已邀请的 V1 后得 200 并写入 1.25。两棵树重放相同 UTF-8 请求。 |

## 原键恢复读门对照表

两种原键入口分别是原 POST/PATCH 携同键同体重放和 `GET commands/{id}`。两者在 `CP6.Core/Services/Pur/RfqRevisionOwner.cs:152` 汇入 Replay，再对每个引用调用普通读门。历史状态、来源及链接递归覆盖。一次读取以租户、法人、站点和准确版去重，允许审批、价格和组证明反向引用原件。失败整体返回固定 404，所有读判断在当前事务执行。

下表的类型名对应 `CP6.Core/Services/Pur/`。普通读门的来源细分在第二张表中。第一张表每行同时适用于 GET 原键和同键同体重放，末行另外列出封闭。表内行号对应复验源码。

| 原命令路径 | 回执引用的对象及须递归读取的原件 | 普通入口与实际共用读门 | 恢复复用 |
| --- | --- | --- | --- |
| create、revision.create、draft.edit | 根、准确询价修订及前驱、买方、物料、供应商、收件人、附件、技术与 PR 来源 | rfq-revisions、rfqs 详情 → `RfqRevisionOwner.Store.cs:128` Readable 和 `RfqRevisionOwner.cs:78` Visible，附表的准确来源读门 | 是，T01、T03、T05 |
| issue，含已写拒绝 | 本修订、旧范围／修订、发行申请及决定、附件、各供应商／收件人披露、来源 Grant | 修订详情 → Readable、历史状态及来源。审批证明的 subject 与范围替代的前驱均进入准确业务原件 | 是，T05、T06 |
| quote.create、quote.edit、quote.record、quote.successor | 报价版本、前驱、响应询价及行、供应商、物料、币种、外部凭据、商业条款与附件 | quote-versions 详情 → Readable → 关联询价、前驱、Source | 是，T05、T06 |
| quote.withdraw | 以上报价原件、撤回行、供应商撤回凭据及凭据指向的准确报价 | 普通报价与 sources → Readable、SourceDocuments、Source | 是，T06 |
| compare | 比价快照、准确询价、全部参与比较的报价原件、物料、供应商、币种、金额／舍入／费用及专业依据 | comparisons → Readable → 报价、询价和准确来源 | 是，T06、T08、T10 |
| decision.edit、approval.submit，含已写拒绝 | Selection、前驱、Comparison、报价行、份额、策略／审批、技术、税用途和适用选率／Use | decisions → Readable → 相关原件、财务普通读门及当前用途披露 | 是，T05、T06、T10、T11 |
| price.edit、price.successor、price.publish、price.stop，含已写拒绝 | 价格版本、前驱、源 Selection、准确报价行、审批、替代清单、停用的旧价及接续价 | prices 详情／prices/search → Readable，已发布和已停用状态中的价格 ID 与准确范围清单也回到 Readable | 是，T06 |
| basis.prepare、basis.freeze、basis.release | 依据、已应用 Selection、版本化物料／供应商／币种、Grant、Adapter、冻结组与商业／交付清单 | bases 详情 → Readable → Selection 和可信适配版本。组自身读取另查 conversion.read | 是，T06–T11 |
| conversion.submit（含同组别名原结果） | 原组／Claim、Basis、Selection、PR 份额、当前组覆盖凭据和贡献引用 | groups 详情 → Readable、`RfqRevisionOwner.Handoff.cs:114` ReadCoverage，还须 conversion.read 和 Commercial 字段。任一覆盖事实不可读则普通组及组回执同时隐藏 | 是，T06 |
| command.fence，同键重放及两键 GET | 原发起者、原可见法人／站点、原命令和封闭键。带资源的命令还复核原资源及全部来源 | `RfqRevisionOwner.Fence.cs:20` ReadFence，必要时调用 Readable，已有提交走 Replay | 是，T04、T15 |

| 来源或对象 | 普通读取与恢复的共用位置 | 适用检查 |
| --- | --- | --- |
| 主体、菜单、动作、字段、站点、数据范围 | `RfqRevisionOwner.cs:47` AccessNow、`:78` Visible、`:152` Replay | 读之前核对主体、租户、当前菜单、角色、字段、真选站点。结果需原主体及 command.read 和 Result。当前动作撤权控制新效果，原读取按当前读权。 |
| 版本、前驱、状态、关联原件 | `RfqRevisionOwner.Store.cs:128` Readable、`:243` SourceDetail | 按准确 ID 取原件。读取每个历史状态的来源，追到所有已登记链接及前驱。询价、报价、Selection、比价、Basis、供应价各自的详情共用。 |
| 物料、币种 | `CP6.Core/Services/Erp/CommercialProductIdentityReader.cs:136`、`CP6.Core/Services/Erp/CurrencyPolicyOwnerV1.cs:48` | Source 同时验证映射读权、Owner、原 ID、版本、摘要与业务代码，进入提供者当前读取。 |
| 供应商 | `CP6.Core/Services/Erp/BusinessPartnerWorkspaceV1.Query.cs:12` ReadSupplierReference | 按法人、历史准确版本、主体的当前档案范围与字段，核对供应商身份和原摘要。实际供应商用途另核当前准入。 |
| PR 准确观察、授权份额、原责任行 | `CP6.Core/Services/Pur/PurchaseRequestSourceOwner.Queries.cs:276` RfqLeaf | 原生同连接、真实 PR 读权／范围、单据版本、行和 Grant。使用与历史可读分别核对。 |
| 财务税版本、FM15 采购税用途回执 | `CP6.Core/Services/Fin/GlAccountWorkflowOwnerV1.Participation.cs:12`、`RfqRevisionOwner.Basis.cs:19`、`CP6.Core/Services/Fin/FinMasterUseParticipantV1.cs:196` | 专业 Owner 重核主体、上下文、准确税原件、绑定消费者及原结果。撤销后原命令与 Selection 详情同时隐藏，恢复后逐字节输出原回执。 |
| F09 Rate、选率、已采用的 Use | `CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs:45`、`:58`、`:68` | 读取源率、历史选择、按原消费者命令取 Use，核对原 ID 与摘要。新用途另查选率当前有效性。 |
| 买方、目的地、收件人、附件、策略、审批、技术、费用、纯来源原件 | `RfqRevisionOwner.Store.cs:26` Source、`:112` SourceDocuments | 按站点、证据模式、主体和准确版本检查来源读权，递归凭据中的版本引用。审批的 subject、撤回证明的报价、范围清单的价格、覆盖回执的组均进入普通业务读门。 |
| 来源覆盖、组处置 | `RfqRevisionOwner.Store.cs:250` Group、`RfqRevisionOwner.Handoff.cs:114` ReadCoverage | 当前组、当次准确清单和全部覆盖事实共同可读，部分／重复贡献或错误摘要不构成来源确认。 |

## 验收用例索引

下表保留实际测试方法名或唯一选择器。源码行号与每组判断对应。后端类位于 `CP6.Tests/Pur/`，权限反射组位于 `CP6.Tests/`。测试数据、回执、清单和模拟控制仅在隔离环境创建。T01 至 T13 及 T15 全部通过。T14 的采购权限反射全部通过，ERP、MES、WMS 的既有失败及相同主线诊断见后文运行表。

| 编号 | 实际用例或探针 | 本次核对 |
| --- | --- | --- |
| T01 | `RfqRevisionOwnerPostgreSqlTests.cs` 的 `WP07_03_actual_HTTP_uses_current_login_shared_numbering_and_preserves_the_original_bytes` | 真实登录、旧采番规则、中间件及新 HTTP 写入与按原键查询。 |
| T02 | 同文件 `WP07_03_parallel_same_command_creates_one_revision_and_returns_the_same_bytes`、`WP07_03_serialization_retry_uses_original_key_and_draft_revision_allocates_once` | 不同连接同时提交同原键，40001 整笔恢复，唯一原件及编号。 |
| T03 | 同文件 `WP07_03_raw_http_bytes_and_lost_commit_acknowledgement_recover_one_result` | 注入 PostgreSQL 提交回包丢失，查询得到原 201，空白改动导致 409。 |
| T04 | 同文件 `WP07_03_fence_contends_with_the_original_command_and_permanently_closes_only_a_local_no_effect` | 原锁冲突 BUSY，本地封闭确认、迟到拒绝、组外部效果隔离。 |
| T05 | 同文件 `WP07_03_current_source_read_controls_detail_and_exact_command_recovery` | 同一 PostgreSQL 库中的两个租户、站点失效、字段与动作撤权、深层附件及嵌套审批业务原件，详情／原键 404 同体与恢复原字节，含耗时探针。 |
| T06 | `RfqCommercialFlowPostgreSqlTests.cs:109` 的 `WP07_03_selected_quotes_freeze_exact_basis_successor_preserves_selection_and_submission_protects_all_grants` | 正常业务链、准确 PO 依据、第二份失败整组回滚、旧选择、价格版本、逐行撤回、发行范围替代、组读权。 |
| T07 | `RfqCommercialBasisTests.cs:32` 的 `Real_allocation_uses_ordered_tiers_and_one_group_fee` | 同一 120 件样本的整量 1200 和累进 1400，各保存实际阶梯与一次组费用。 |
| T08 | 同文件 `Foreign_fee_requires_a_direct_conversion_policy_and_retains_its_source_amount`、`Quote_goods_and_fee_convert_separately_and_target_capability_is_required` | 原币、逐项有效换算与舍入，120×2+30=270，目标承载拒绝。 |
| T09 | 同文件 `Quantity_policy_zero_price_and_delivery_capability_are_checked_without_default_values`、`Group_fee_cannot_cross_currency_or_change_its_origin_and_grants_cannot_repeat`、`Command_includes_outer_whitespace_while_business_digest_normalizes_sets_and_decimals` | 数量／单位、零价、交期、费用来源与分组、字节和 RFQ-CANON-1 两类摘要。 |
| T10 | `RfqCommercialFlowPostgreSqlTests.cs:113` 的 `WP07_03_F09_real_selected_rate_is_bound_to_the_applied_selection_as_reference_only` | RFQ 真实消费选率，回读实际 Use。分别撤销来源映射和 erp-fx-rate:history，核对普通详情与原结果，再恢复。 |
| T11 | 同文件 `:116` 的 `WP07_03_FM15_real_purchase_tax_receipt_finalizes_with_the_selection_and_source_history` | 真实购进税用途、意图及原结果与 RFQ 应用同事务。分别撤销来源映射和 fin-account:tax-history，重核普通详情与原回执后恢复。 |
| T12 | `RfqRevisionMigrationPostgreSqlTests.cs:13` 的 `WP07_03_forward_keeps_original_rows_and_grants_follow_direct_business_roles` | 前滚前后四份旧资料、直接 grantee、纯成员撤组、业务写通、旧入口登记。 |
| T13 | `RfqLegacyHttpPostgreSqlTests.cs:12` 的 `WP07_03_legacy_HTTP_unregistered_quote_uses_the_original_DTO_and_exact_business_error` | 同一旧 HTTP 请求在两棵树重放，分别记录响应摘要和实际数据库变化。 |
| T14 | `PurPermissionAttributeTests.cs:89` 的 `RfqRevisionEndpoints` 和 API Explorer 枚举，另含 `ErpPermissionAttributeTests`、`MesPermissionAttributeTests`、`WmsPermissionAttributeTests` | 比较 HTTP 动词与完整模板。已存在的反射基线差异按下面的逐项对照登记。 |
| T15 | `cp6.web/src/views/pur/RfqRevisionPanel.spec.ts:29` 起的 11 个组件用例 | 使用真实组件按钮。折叠／重开、换身份、迟到回包、按规范 UUID 匹配、确认回滚和已记录拒绝、本地封闭的双键校验。 |

## 交付前自查

| 项目 | 检查结果与证据 |
| --- | --- |
| A1 | `CP6.Core/Services/Pur/RfqRevisionOwner.cs:47`、`:78` 与 `CP6.WebApi/Controllers/Pur/RfqRevisionController.cs:204` 的 Failure。T05 比较无记录、跨租户、无站点、无字段／动作、存在但附件不可读及更深层原件不可读的固定 404。两个租户由 `CP6.Tests/Erp/OrderPriceCorrectionPostgreSqlTests.cs:44` 在同一数据库分别用新 TenantId 建立。T06 核对当前组覆盖读门。 |
| A2 | `RfqRevisionOwner.cs:98` 的 Run 先过当前主体和站点范围门，再查原键。原查询与命中不可见共用 `CP6.WebApi/Controllers/Pur/RfqRevisionController.cs:186` 的 Denied，采用相同正文及 250 毫秒响应下限。T05 留存两类探针的毫秒样本和逐字节断言。隔离机器的计时样本不作为所有负载的恒时证明。 |
| A3 | `RfqRevisionOwner.Store.cs:26`、`:112`、`:128`、`RfqRevisionOwner.Handoff.cs:114` 为来源、被引用原件和组的同一读门。T05、T06、T10、T11 验证嵌套附件、组覆盖、财务及主数据读权改变。 |
| A4 | `CP6.Tests/PurPermissionAttributeTests.cs:89`、`:212`、`:268` 按 HTTP 动词与完整模板核对 API Explorer 路由。T14。ERP/MES/WMS 的主线反射断言及名单未修改，差异逐项见运行表。 |
| B1 | `CP6.Core/Services/Pur/RfqService.cs:14`、`:19`、`:24`。先发现并判定登记，未登记继续旧逻辑。T12、T13 及 RfqServiceTests。 |
| B2 | `CP6.Tests/Pur/RfqLegacyHttpPostgreSqlTests.cs:12`。T13 在基线及候选运行同一 HTTP 探针。旧 DTO 开放附加字段，从未邀请供应商引出的原 400 与正文、受邀供应商 200 和落库均核对。基线额外覆盖文件仅此测试，见 baseline-test-overlay.json。 |
| B3 | `RfqService.cs:96`、`:148`、`:195`、`:263`、`:300`、`:347`、`:396`。登记对象按原卡不可变修订、商业依据和原键 scope 切至新 Owner，旧无权限写者不能旁路。T06、T12 及旧写者台账。 |
| C1 | `CP6.Core/Services/Pur/RfqCommercialWire.cs:27`、`CP6.Core/Services/Pur/RfqRevisionContracts.cs:67` 的 RfqSourceObservation.Read、`cp6.web/src/auth/rfqRecovery.ts:6`。库内 UUID 值和旧文本统一规范后核对 Grant、责任行和业务回执。T06、T09、T15。外部业务代码保持逐字比较。 |
| C2 | `RfqCommercialWire.cs:60`、`:99`，新公开 GUID 要求小写非空 D 形，旧公开 DTO 仍走原模型绑定。T09、T13。 |
| C3 | `CP6.Tests/Pur/RfqCommercialBasisTests.cs:118` 外部大写花括号获拒，T06 读取存量表示，`cp6.web/src/views/pur/RfqRevisionPanel.spec.ts:61` 的恢复按 UUID 值匹配。 |
| D1 | `CP6.Persistence.PostgreSql/Migrations/Core/20261203055000_RfqRevisionOwner.cs:158`、`:169` 读取 aclexplode 的直接持有角色，逐表匹配。T12。 |
| D2 | 同迁移 `:175`、`:179`。持旧询价头读权可读新单头并调用登记函数。读取或写入命令、保护组、请求及结果，须同时持有对应业务原件和 journal 权限。T12 比较仅有旧单头／行读权的目录角色与完整业务组。 |
| D3 | 同迁移 `:156` 及 `CP6.Tests/Pur/RfqRevisionMigrationPostgreSqlTests.cs:13`。T12 人为设置默认授权，枚举 PUBLIC 和纯成员的直接 ACL 为零，再 SET ROLE 实写、撤组并验证失权。 |
| D4 | 同迁移 `:10`、`:195`。T12 在迁移前创建原询价头、行、供应商、报价，逐份比较迁移前后 SHA-256，再经旧入口读取。Down 明确拒绝。 |
| E1 | `cp6.web/src/auth/rfqRecovery.ts:23`、`:28`、`:93`。原键、方法、路径、原正文和 identityStamp 放在共享 shallowRef 与会话存储。T15 覆盖身份更换、重复实例和折叠重开。 |
| E2 | `rfqRecovery.ts:68`、`:93`、retryRfq。T15 点击重试校验原键同正文，收到 UNKNOWN 后只查原键，一次 404 保留恢复记录。已确认回滚可更改草稿并使原提交键失效。 |
| E3 | `rfqRecovery.ts:46`、`:58`、`cp6.web/src/views/pur/RfqRevisionPanel.vue:103`、`:118`。按身份、请求序号、操作路径、UUID、种类及预期效果匹配。本地封闭还核两个键。T15 验证迟到成功、拒绝与错误对象不会替换当前视图。 |
| E4 | `RfqRevisionPanel.vue:103` 的 reset 及 `rfqRecovery.ts:49`。实际入口共六个，为编辑字段、取消编辑、新建询价、刷新列表、切换对象、折叠面板。另有换身份清除及成功接收原件的统一路径。T15 以 `cp6.web/src/views/pur/RfqRevisionPanel.spec.ts:72` 的六个参数行分别从按钮或输入框操作。 |
| E5 | `RfqRevisionPanel.vue:96`、`:141`、`rfqRecovery.ts:68`。T15 以保存的拒绝回执显示原决定，对写前拒绝显示错误码对应的简体中文及可执行下一步。 |
| F1 | `RfqRevisionOwner.cs:98`、`RfqRevisionOwner.Basis.cs:163`、`:336`、`RfqRevisionOwner.Handoff.cs:51`。PR、供应商、税、选率及 PO 参加者共用调用者的原生事务，参加者不提交。T06、T10、T11。 |
| F2 | `RfqRevisionOwner.cs:98` 的 RetrySerialization 与 CommitAsync 结果未知分支。T02、T03 在双连接、40001 和已提交回包丢失情况下核对唯一原件及回执。 |
| F3 | `RfqRevisionOwner.Basis.cs:336`、`CP6.Tests/Pur/RfqCommercialFlowPostgreSqlTests.cs:366` 的第二份 PR Grant 故障注入。T06 逐表核对 0 Claim、0 组请求，同键正确重做后为 2 Claim、1 请求。 |
| G1 | `docs/development/task-definitions.json:13452` 及直接下游定义 L13533、L30610、L30990、L31474、L31886 反查得到五条直接下游边，原件见 intake.json 的 edges。下表逐一列出出口。`AC-MAPPING.md` 逐行对应全部原编号及补充场景。 |
| G2 | `RfqRevisionOwner.Selection.cs:27`、`RfqRevisionOwner.Basis.cs:40`、`:163`、`:336`。T06、T10、T11 实际通过 RFQ 业务服务采用供应商、PR、F09、FM15 原生合同，T01 另外贯通实际登录入口。PO 及 WP14 接续的独立效果按依赖边登记。 |

## 原 AC 剩余出口与责任边

| task-definitions 的直接依赖边 | 本卡可交给对方的事实 | 对方待执行的原验收 |
| --- | --- | --- |
| WP07-03 → WP07-04，PO 来源最终门、创建发行与确认 | 已放行的准确 Basis、按组稳定的 manifestHash、Grant/Claim ID、`EnlistPoBasis` 及最终核权 | 将真实 PO 的创建、发行、确认、Inbox 幂等与同连接最终来源门结合。按原组处理接受、拒绝、超时和目标行。 |
| WP07-03 → WP14-04，采购来料、检验入库与供给更新闭环 | 选定版本、商业／交付摘要、组投影及按来源覆盖的贡献 | 以实际 PO、到货、检验、入库及供给原件复演，逐份核对关系与数量水位。 |
| WP07-03 → WP14-06，财务原义务、退货纠正与关账闭环 | 原币、收费发生键、准确购进税版本、F09 reference 与用途原件 | 采用真实 PO 和财务原义务，联验分摊余差、退货／调整、关账和实际金额回查。 |
| WP07-03 → WP14-08，跨域撤权、Unknown、迟到及恢复专项 | 原字节键、原回执、整组待领取意图、统一读门、本地未观察封闭 | 跨真实收发 Owner 验证换身份、撤权、迟到／乱序、未知结果、独立来源确认及跨域恢复。 |
| WP07-03 → WP14-09，PostgreSQL 旧写者兼容与迁移回退演练 | 前滚迁移、直接角色授权与旧写者登记闸、旧程序重放原件 | 在独占环境按顺序演练切换及应用兼容回退，对照实际部署与远端版本、每份旧数据及授权摘要。 |

原文 248 条和必需补充 47 条已按目录逐项核对。14 条已验证，20 条已验证部分判断，261 条未执行原例。原编号、归档行、原输入、当前判定、尚缺的场景与责任方见同目录 [原验收逐项映射](AC-MAPPING.md)。没有适当未完成依赖边的条目标“建议新补充卡”及具体 Owner，例如 RFQ/OA 审批矩阵、收件投递、手工供应价和 FILE/JOB 导出。完整跨域配方与未实际运行的场景保留未验状态。

归档逐行原件为证据目录中的 `original-ac.json`、`workbook-rows.json`。原设计 SHA-256 为 `1787bb4e78ef25872d90f5897307f1259208449b9948010e274c45b21cb3a586`，R04 工作簿为 `c40f8da3f565cff61beb8bcb64e8d6cf62f7a0fe3b84a6b1dc215c526411e501`。原文历史字段保持原样，本地执行结果单独记录。

## 最终运行原件与结果

所有结果按下列 Git 源码树登记。基线比较只叠加相同的旧 HTTP 测试探针，产品文件来自主线原 blob。构建包含根 Directory.Build.props，使用 .NET SDK 10.0.404 Release 和锁定依赖，PostgreSQL 18 只监听回环。每个阶段单独 restore/build，后端与前端依次运行。

| 用途 | 源码提交／树 | .NET 运行数、结果 | 原件及 SHA-256 |
| --- | --- | --- | --- |
| 全量候选 | `ad8afc880989465240235165957fa408dfacd937` ／ `174d24bab87a1d43a22b3c0dc7ed69317ee71cef` | 256 条，245 通过，8 失败，3 跳过。54 个文件／229 个方法，回环 55474 | `candidate-backend.trx`，`b4c334d47b7ccb6b3c0b6c559e3c9ca00de029e511c930e5f11b4ad0c5c7c9fc` |
| 派工主线对照 | `925669c5b49456efe96e53360211f95a846ad008` ／ `34c53b60d9a35a5aad8d4d3d3373f5d584f95e9c` | 10 条，1 通过，9 失败，0 跳过。同样失败项及 B2 探针，回环 55475 | `baseline-backend.trx`，`7c1604162ed0f75114fc027d136bbf4d1d8030e1c7ac5f68e46d2c989170f8d2` |
| 修正后受影响组 | `60024ca29466c83554a295b206037144add82906` ／ `66a5096ef9a6d4907527e8915d324a7d6e9f2f91` | 106 条，105 通过，1 失败，0 跳过。18 个文件／77 个方法，回环 55476 | `recheck-backend.trx`，`a8914f6e77ff35b9db79fb22613684c901664435b713f79ba15ab36ba316d03b` |

测试过滤器、方法到源码的映射及完整计数见 final.runsettings、final-groups.json、recheck.runsettings 与各 *-trx-summary.json。全量验收在候选树执行一次。修正后，嵌套凭据引用的业务原件和组来源覆盖记录均复用普通读门，相关 RFQ 测试组在修正树复验。前端修正可为空的错误文案类型，另在修正树运行组件、类型检查与 Vite 构建。其余未改输入复用全量候选原件。

### .NET 首轮与复验失败逐项对照

| 测试 | 候选诊断 | 指定主线重放 |
| --- | --- | --- |
| `CurrencyPolicy_forward_migration_preserves_existing_codes_max_menu_ID_and_requires_explicit_grants`（candidate） | PostgreSQL 42703，Sys_FieldAuditLogs 缺少 AuditAtUtc。 | PRE_EXISTING，诊断全文相同 |
| `W631_forward_match_migration_retains_existing_row_keys_and_validates_tenant_relationship`（recheck） | PostgreSQL 42703，Sys_FieldAuditLogs 缺少 AuditAtUtc。 | PRE_EXISTING，诊断全文相同 |
| `ErpPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption`（candidate） | 变更端点权限点缺失/键不合约定/豁免冲突: BusinessPartnerWorkspaceController.Query：变更端点缺 [RequirePermission] 且不在只读 POST 豁免清单 | PRE_EXISTING，诊断全文相同 |
| `MesPermissionAttributeTests.AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged`（candidate） | Expected: Tuple ("mes-machine", "query") Actual:   Tuple ("mes-machine", "add") | PRE_EXISTING，诊断全文相同 |
| `MesPermissionAttributeTests.EveryNonGetAction_IsGuarded_WithConventionalKey`（candidate） | MachineController.CreateOperation requires its own action | PRE_EXISTING，诊断全文相同 |
| `MesPermissionAttributeTests.MesControllers_AreDiscovered`（candidate） | Expected: 11 Actual:   18 | PRE_EXISTING，诊断全文相同 |
| `Wms.WmsPermissionAttributeTests.EveryMutatingAction_HasRequirePermission_WithConventionalKey`（candidate） | Mutating WMS actions have missing or invalid permissions. InventoryIdentityController.Command: mutating action is missing RequirePermission | PRE_EXISTING，诊断全文相同 |
| `Wms.WmsPermissionAttributeTests.ReadOnlyGetAction_UsesAReadOrManagementPermissionWhenPresent`（candidate） | Expected: Tuple ("wms-stock", "query") Actual:   null | PRE_EXISTING，诊断全文相同 |
| `Wms.WmsPermissionAttributeTests.WmsControllers_AreDiscovered`（candidate） | Expected: 43 Actual:   70 | PRE_EXISTING，诊断全文相同 |

逐项完整错误、原断言与主线重放见 comparison.json。两棵树的旧 HTTP 探针均返回原 400 正文，UTF-8 SHA-256 为 `8134f6c742f60c94c310920708e0f9ecc533a2feece004fe9a2146d9398dcfa1`，合法旧请求均为 200。测试覆盖文件的字节摘要见 baseline-test-overlay.json。

### 前端

| 运行 | 实际结果 | 原件 |
| --- | --- | --- |
| rfq-components | 1 个文件，11 条，11 通过，0 失败，0 跳过 | `rfq-components.json`，`4ae98e724eca07c2e2c4e19f2427b08fb859f0db727e0136bea9dea53f2e986e` |
| vitest-all | 417 个文件，3918 条，3915 通过，3 失败，0 跳过 | `vitest-all.json`，`d89001e7742bf46bbcbd3221bdf2fa4eaff8e93567d5a2d289f29f30bfdb4542` |
| baseline-vitest | 3 个文件，11 条，8 通过，3 失败，0 跳过 | `baseline-vitest.json`，`0c0bcfd72b9492466c93ecb9321ab9c43764c8c12c189a37a250ec8f8f158897` |
| recheck-vitest | 1 个文件，11 条，11 通过，0 失败，0 跳过 | `recheck-vitest.json`，`17ac329ea69c28b5e6c026cac34450f653be589f5c09452d469b99e6f536cfe5` |
| vue-tsc | 退出 2 | `vue-tsc.log` |
| vite | 退出 0 | `vite.log` |
| baseline-vue-tsc | 退出 0 | `baseline-vue-tsc.log` |
| recheck-vue-tsc | 退出 0 | `recheck-vue-tsc.log` |
| recheck-vite | 退出 0 | `recheck-vite.log` |

| 前端失败文件／用例 | 指定主线重放 |
| --- | --- |
| `src/main.spec.ts` × permission preload at application startup does not issue protected requests from login with a stale authenticated marker | PRE_EXISTING，路径归一后诊断全文相同 |
| `src/main.spec.ts` × permission preload at application startup retains preload on an authenticated workspace | PRE_EXISTING，路径归一后诊断全文相同 |
| `src/views/wms/StockQcOwner.spec.ts`（收集阶段） | PRE_EXISTING，路径归一后诊断全文相同 |
| `src/views/space/__tests__/SpaceHomeView.spec.ts` × Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存 | PRE_EXISTING，路径归一后诊断全文相同 |

类型检查在首轮候选的 RfqRevisionPanel.vue 第 113、122、148、160、166 行报 TS2322。五处调用共用同一错误消息函数。指定主线退出 0，修正后的失败分支均返回字符串，复验退出 0，组件与构建结果见上表。

首轮 TRX 的 229 个筛选方法全部出现。256 是包含参数化数据行后的条数。逐个结果有 3 条 `NotExecuted`，与控制台及 total 减 executed 一致，本表用逐行计数。相关用例分别是业务伙伴 Unicode 15.0 一致性、业务伙伴实际 Vue 页面、总账真实浏览器流程。复验提供官方数据、已构建候选前端、Playwright 和本机浏览器。实际业务观测、迁移前后逐份摘要、404 耗时和旧 HTTP 正文摘要见 `rfq-observed.json`。

首轮 RFQ 新增 18/18，既有 RfqServiceTests 33/33，采购路由反射 5/5。ERP 权限反射包含 19 条逐端点诊断，逐项与主线比较完整清单。开发期的试编译和定向测试只用于定位，正式计数采用所列源码树与原件。

修正树的 77 个方法均出现在 TRX，共 106 条，105 通过、1 失败、0 跳过。首轮跳过的 3 项均在修正树通过。业务伙伴用构建产物走真实 Main，原件为 recheck-business-partner-browser.json。总账浏览器完成 5 步、只有 1 次发布，并验证原操作恢复，原件为 recheck-gl-browser.json。Unicode 用实际 15.0 数据逐行验证。新增的采购 PO／三累计锚回归发现旧 W631 前滚匹配测试的 42703，涉及 Sys_FieldAuditLogs.AuditAtUtc，独立主线对照列在上表。

三次业务贯通的清单均为 2 行货款 36.0000、36.0000，一笔费用 30.0000，合计 102.0000，保护 2 份来源。来源状态为 CONFIRMED，PO 执行为 PENDING。迁移前后的 4 份旧原件 SHA-256 逐份相等。不可见／未命中的 404 在修正树实测分别用时 251／254 毫秒，正文逐字节相同。

交付时 DEV-1 已从 WP10-01 转为 WP09-02，其锁定的质量策略、最终质量门及四个质量入口与本卡 44 个改动路径、Main:PUR-RFQ-01 均无交集。DEV-2 仍由 CP6-EXEC 持有，核验原件为 resource-final.json。

### 分支、工作区与重复核对

起点为派工基线 925669c5（#1367）。复核时远端已采用 WP10-01（#1368）。两次基线之间变更的 39 个路径与本卡改动无交集。共享身份入口保留 identityStamp 和 AUTH_EVENT，权限 Owner 的差异限于其包装写入时记录 HoldsWriteFence。本卡只在固定 DEV-2 修改 Main:PUR-RFQ-01 范围，开发、基线及修正运行均未合入另线提交。原件为 remote-advance-paths.txt、review-paths.json 和 workflow-review.json。

从席位登记到交付检查为 9570 秒（UTC 2026-12-03 05:35:21Z 至 2026-12-03 08:14:51Z）。固定席位保持 ACTIVE，分支 `codex/wp07-03` 由总控接续。本地提交后工作区与端口状态分别见 final-status.txt、seat-final.txt、cleanup.json。当前报告为复验后的文档登记，受验源码与其 tree 已列于运行表。实际远端采用、PR、合并、部署和释放席位由总控流程另行记录。
