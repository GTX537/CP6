# WP04-14 销售草稿、稳定行交期与导入

## 基线与范围

- 开工时远端 `main`、本地跟踪引用与 DEV-2 分离 HEAD 均为 `ab9a5238354987049b4acd0fc6cb22eb9c04abc7`（#1389）。远端分支和同卡 PR 查询为空。CP6-EXEC 已在 DEV-2 登记本卡，分支 `codex/wp04-14`。
- 直接前置 WP02-10、WP02-13、WP02-14、WP04-02、WP04-32、WP04-33、WP05-11、WP11-04、WP11-10，以及 WP02-13b、WP02-14b 均见基线台账 DONE。互斥范围为 `Main:erp-ord-owner` 和原卡四个入口文件。开工时 DEV-1 的 WP11-12 只占预算资源，交叉登记按追加实施。
- 执行起点为 2026-12-07 02:00 UTC，停模线 05:00 UTC。测试数据和外部引用均为本地隔离模拟。测试原件根目录为 `D:/CP6-test-artifacts/WP04-14/exec-20261207T020000Z/`。
- 交付前发现远端 `main` 已合入 WP11-12（#1390，`ca3936ab6244027db5efa38c394b0adca56151c8`）。复核共同文件后，两个登记入口的追加位置独立。Core 审查目录两侧都新增迁移，按派工卡由总控集成时重生成。当前验证采用开工基线，登记于 `scope-recheck.json`、`upstream-shared.diff` 和 `candidate-shared.diff`。DEV-2 仍由 CP6-EXEC 登记，DEV-1 后续登记 WP11-15，定义中的互斥资源无交集。INTEGRATION-1 空闲。

## 产品行为与原验收

| 原 scope／验收 | 本卡交付 | 原 AC 对应 |
| --- | --- | --- |
| 默认 Draft，保留来源意图与稳定 Line／Schedule | 新 Sales 入口在可信租户和销售部门下申请原订单号，保存无执行副作用的草稿。来源意图键逐字保存。行 ID 与交期 ID 分别由服务端分配。同一 SKU 可出现在多条商业行，调整显示顺序保留原身份。 | OD-R02-AC-004、009、010、058、096 |
| 商业、技术和地点字段 | 封闭编辑模型含交易对象、币种、付款、交付、责任人、地址、量与计价条件、日期节点、技术与供给地点。可用的产品、单位、币种、工程、文件和专业税码严格按已交付证据版本读取。可在后继草稿修订补录精确来源文件。资料缺项形成阻 Confirm 条件。 | OD-R02-AC-006、009、010、063、064 |
| 有效版与编辑版分离，白名单修改 | 每次编辑追加修订，头记录以版本条件更新。有效指针独立保存，历史快照不可变。既有 Line 和 Schedule ID 必须属于当前订单，交期不能换父行。来源映射一旦持久化便受保护。 | OD-R02-AC-006、010、079 |
| 删除纯草稿／放弃编辑，保护正式或被引用交期 | 作废纯草稿保留审计和原键回执。有有效版时放弃候选可保留有效版。删除交期前在订单根锁下查有效修订、WP04-32 的正式份额和已登记的外部引用。 | OD-R02-AC-007、011 |
| 预检完整明细，一行错误全批零写 | 支持 UTF-8 CSV 和单工作表 XLSX，原文件上限 512 KiB，每批及草稿上限 200 行／200 交期。预检逐行核稳定原键、准确引用和量纲，保存原文件和原摘要，草稿头不动。确认传预检 ID 和摘要，重新核当前权、文件、行、版本和期限，再写一次完整修订及原回执。 | OD-R02-AC-049、050、096、097、098 |
| Vue 提示缺项和恢复 | 受权订单页可打开草稿，读取编辑版和有效版、维护编辑稿、预检与保存整批。界面显示缺项与预检位置。回执检查原键、动作、对象、版本、业务 Scope 和当前身份。 | OD-R02-AC-006、049、050、055、056、079 |

R02 的原始场景以归档 `5096115db2722db7__ORD_R02.md` 为准。R04 表册以 `2d96e5c7c861f340031225780131513d501c800b8640d6435b35bbb22d0f3f11` 为准，草稿页 ORD03、行交期 ORD04 和批量工具 COM02 与该范围对应。原始工作簿只作设计核对，工作簿公式未执行。原始报价占用、批准、确认、释放和跨域财务接受仍按后继卡核销。

| 派工验收 | 本地验证位置 |
| --- | --- |
| 同 SKU 不同价格及不同来源的商业行分别持有身份 | `SalesOrderDraftPostgreSqlTests.cs:171` 明确对照两条同商品行，交换显示顺序后逐项核行与交期 UUID。 |
| 有一行错误则全批零草稿变化 | `SalesOrderDraftPostgreSqlTests.cs:233` 对照确认前后的版本、原件、原行键，另在写入阶段注入事务失败。 |
| 草稿可保存不完整字段并标阻 Confirm | `SalesOrderDraftPostgreSqlTests.cs:93` 及 `SalesOrderDraftPanel.spec.ts:66` 核阻 Confirm 条件及用户可见文本。后端 :131 验证准确原件补录、摘要错配零写和历史修订保真。 |
| 新销售单初始为 DRAFT | `SalesOrderDraftPostgreSqlTests.cs:93` 核订单行及下游执行记录。真实 `Program` 在 :425 拒绝客户端注入确认状态。 |
| 正式交期与外部已引用交期禁止删除 | `SalesOrderDraftPostgreSqlTests.cs:370` 在隔离夹具中登记两种明确标记的下游事实，核两类保护、参加者回滚及放弃编辑后有效版稳定。 |

## 下游合同

- `POST /api/main/v1/sales-orders` 使用 `Idempotency-Key`，接受明确来源类型、原意图键和六成员证据引用。新单成功回执带稳定订单 ID 和编辑版。新草稿缺专业原件时保留待补状态。
- `GET /api/main/v1/sales-orders/{orderId}` 返回版本、ETag 和缺项。编辑器用 `GET …/{orderId}/draft` 读取可见完整编辑稿。按原精确修订与行／交期选择字段用 `POST …/{orderId}/details/query`，可追溯导入批 ID 和原行键。精确历史采用当前同一普通全单读门和证明原件读门。
- `PUT …/{orderId}/draft` 及 `POST …/{orderId}/draft-cancellations` 使用 `If-Match` 和 `Idempotency-Key`。草稿缺项可填写后再提交。已正式或被引用交期的删除、占用原键异体分别在读门通过后报告 409。版本已过时报告 412。价格与技术引用只记录原件。
- 编辑字段 `supplementalSourceEvidence` 接受现有文件 Owner 的准确版本与 SHA-256。省略字段沿用上次草稿引用，空数组清除补录引用。初次提交的来源意图、根记录和历史凭证保留。历史 `sourceEvidenceRefs` 返回对应修订的初始及补录引用。
- `POST …/{orderId}/draft/import-previews` 是 multipart 文件预检。表头为 `rowKey,lineKind,item,quantity,priceTerms,scheduleQuantity,requiredDate,supplyTarget,sourceLine`。结构列使用同名编辑合同的 JSON 值。行键保留前导零，预检逐行报告错误和按单位汇总的交易数量。`POST …/{orderId}/draft/import-confirmations` 只收 `previewId` 和 `originalDigest`。
- `POST …/command-results/query` 接受原动作与原命令键。无法读取、范围外或没有原件均为 `ORDER_DRAFT_NOT_FOUND`。已证实 40001 整笔重试。提交回包丢失后只查原键。下游参加者在自己的事务内登记本地交期引用，来源 Owner 继续持有真实业务决定。
- Vue 面板提供手工草稿入口、备注、来源凭证补录、行交期维护的基本动作、导入及缺项反馈。其余商业、技术和地点引用通过编辑 API 提交，导入支持模板中的行级字段。

## 旧入口与迁移边界

旧 `POST /api/orders`、报价入站、版模建单以及欠交生成的旧业务号、确认默认值、FX 冻结和各自桥接保留。新入口另用 DRAFT 锚点。旧普通读详情过滤此类锚点，旧编辑、删除和取消在持有原有订单门后拒绝新锚点。旧订单使用原 DTO、既有写读权限和状态转换。新代码复用普通订单权限与部门范围、WP02 原结果账、WP04-32 的正式交期事实以及各专业原读端口。WP11-05 的信用政策提示与消息文件保留。

`20261207020000_SalesOrderDraftV1` 只新增 PostgreSQL 草稿表及约束。表按原订单表、原 schema USAGE 与原结果账的直接 ACL 派生授权。版本、原预检文件和引用不可变。版本只读角色可查版本元数据，持有原结果账直接读权的角色可查草稿快照与原始意图。生成器给 Core 审查目录增加本迁移与三个触发器，身份依赖投影的 Git 内容一致。沿用租户 ID 和现有应用读门。环境切换、真实迁移和 PrimaryWriter 启用保持 WP14 的独立授权边界。

## 剩余出口

| 直接下游 | 依赖边位置 | 仍需验证或采用的出口 |
| --- | --- | --- |
| WP04-12 | `task-definitions.json:5829` | 报价真正接受版、原来源行和 H07 额度在同事务落 Sales 草稿。OD-R02-AC-004、007、059、113 的报价独立事实待采用。 |
| WP04-15 | `task-definitions.json:6115` | 以实际候选修订和稳定交期做 ATP 与承诺采纳，再由 WP04-16 核正式 Confirm。OD-R02-AC-016、101 的商业副作用零外溢和真实金融采用待核。 |
| WP04-30 | `task-definitions.json:7419` | 售后新草稿使用真实补发意图及原范围，验证独立稳定身份。 |
| WP14-02 | `task-definitions.json:30370` | CRM 或授权外部源的真实业务原键、原系统规则及业务证据联验，外部来源授权缺证时保持阻 Confirm。 |
| WP14-03 | `task-definitions.json:30482` | 真实 ATP、确认、H10／H32 与 Planning 绑定，联验稳定交期与历史范围。 |
| WP14-06 | `task-definitions.json:31020` | 计价净额、财务政策与最终商业授权的完整场景。当前只记录准确计价输入及数量汇总，含税／折扣后净额、汇率正式采用和金融实效仍待验。 |
| WP14-08 | `task-definitions.json:31556` | 真实外部附件、供应技术／地点与异步撤权，跨 Owner 未知结果、原键恢复与专业许可。 |
| WP14-09 | `task-definitions.json:31966` | 生产迁移、真实旧数据映射、跨库采用与 PrimaryWriter 演练。旧订单系列不补造历史 Schedule 或有效版。 |

## 验证与自查

最终测试源码树为 `7deef4a055c768d8e16d0c2d8cd7a4c1edebe465`，记录于 `verified-final-source-tree.json`。证据包括测试预检、TRX、前端结构化结果、原件 SHA-256 和 PostgreSQL 清理日志。`contract-inputs.json`、`archived-inputs.json`、`dependencies.json` 分别固定设计合同、原验收归档和直接前置的远端采用提交。

测试端口使用 DEV-2 的 55471、55473 及受控 HTTP 55474–55479。`IdentityDirectoryHttpPostgresTests`、`IdentityDirectoryConfiguredHttpMatrixTests`、`IdentityDirectoryConfiguredHttpPostgresTests` 依赖动态 HTTP，未跑，原因：席位并行。按派工要求排除既有 OrderPriceCorrection 慢用例。首次回读席位状态和一次旧卡章节定位超过 20 KiB。早期预检构建与前端验证有短暂重叠，最终验证与复跑使用串行脚本。

### 测试原件

截至 2026-12-07 03:35:58 UTC，后端受影响集按用例去重后通过 251，失败及未执行各 0。ERP 动作反射、权限种子和交叉核对共 23 项通过，其中路由、种子和相关产品输入与此前执行时一致。最终重跑的八组进程退出码均为 0，见 `FINAL-EVIDENCE-DONE.json`。

前端 `OrderDraftReplacement.spec.ts`、`OrderReadOwner.spec.ts` 和 `SalesOrderDraftPanel.spec.ts` 共 56 项通过，失败及跳过各 0。`vue-tsc --build --force` 与 Vite 构建退出码均为 0。`final-web/vitest.json` 的 SHA-256 为 `5cbff4eb79e61481a981dfe15e48d21a725b2273509a70b935610d3b781e882c`。依赖锁与本地安装匹配见 `npm-lock-check.json`。

| TRX | 计数（通过／失败／未执行） | SHA-256 |
| --- | --- | --- |
| `red/tests.trx` | 0／1／0，预期红灯 | `6950937fe6fc0c653a241654ee1c5a89dd62aaadf953a0dcf62576ffa6f1445f` |
| `candidate-affected/tests.trx` | 146／104／0，104 项在夹具新建冲突时中止 | `29196fce79a7d15d2176a8dd6d14896cb56f50ca542450b9ff567975a4f08845` |
| `regroup-tenant-management/tests.trx` | 89／0／0，套件清理超时 | `7e1af36cbef66f15f5763549f55adc06036df2b3891ec39546ffd2c4fb474710` |
| `retry-tenant-cleanup/tests.trx` | 89／0／0，原组复跑并正常停止 | `21a8021eda9adfc226b42ff762f0f7f8002aa2dba8101dbbb6a251c330540b1b` |
| `source-evidence-red/tests.trx` | 0／2／0，补录和快照 ACL 两项预期红灯 | `6cceb79036cd67bb1ba28debbb04166d23b51825bcc472e8ca078004a56fd21c` |
| `final-draft/tests.trx` | 11／0／0 | `a861bff362d46bf273ff75de934d9ec1e205d30429d4e0f5136be350c2e9557e` |
| `final-existing-orders/tests.trx` | 54／0／0 | `1cb209ff714c1c5d78cf4d9075f20268876f127df6d679406c79ccb7918c88e0` |
| `final-migrations-and-credit/tests.trx` | 25／0／0 | `2bd7b167da154ba5a4219df25787547bbdafd2083abffcb395d24b04aa394ecf` |
| `final-directory-authorization/tests.trx` | 6／0／0 | `54749477102f02f7048dae1d0c1b254112b8891f8cde8c8e43c3e593dcf7aa1a` |
| `final-directory-business/tests.trx` | 2／0／0 | `649a04a0f2f7b69dd8e9403f5e45714db4f84d8736aff0f09dc6180163c1fa4c` |
| `final-directory-catalog/tests.trx` | 5／0／0 | `66376dfa1fb2d4b6609dd9abea605f87583f761a2c843ec9f52004e862d665fb` |
| `final-directory-install/tests.trx` | 1／0／0 | `1b359d210519e8013d39c5f6c206c1eae5af54a7dc60ca965a10017590a507fc` |
| `final-directory-recovery/tests.trx` | 1／0／0 | `71b346a60a9fde0190b6de6fc46cd1fecb6e114141b2b42f4ae6324bad06cd52` |

`validation-union.json` 按测试名称保留最新一次执行结果，并列出所有参与汇总的 TRX 及 SHA-256。早先运行的既有用例结果仅在产品输入未受来源凭证修订影响时复用。测试结果以文件中的计数和实际执行状态为准。

### 主线对照

| 对照项 | 主线记录 | 候选结果及判定 |
| --- | --- | --- |
| 草稿版本存储 | 编写自动化后在开工基线运行首次探针，因缺目标迁移得到预期失败，`red/tests.trx` | 本卡新增草稿、旧表保真和列级授权等测试完成。首次探针是新场景的预期红灯。 |
| Identity Directory 真实 CLI 安装和只读检查 | MAIN-HEALTH-06 的 110 条去向表第 22 条，登记为恢复 | 对应现行用例在 `final-directory-install/tests.trx` 通过。 |
| Identity Directory 丢提交回执后只读恢复 | MAIN-HEALTH-06 的第 23 条，历史类型 `PRE_EXISTING`，去向为恢复 | 对应现行用例在 `final-directory-recovery/tests.trx` 通过。 |
| 首轮夹具初始化 | 104 条共享了同一个新建专用数据目录，夹具拒绝复用现有文件 | 按实际 xUnit 集合顺序分开，为每组配置全新同卡临时目录，按 TRX 测试名合并实际运行结果。 |
| 隔离库正常停止 | `CurrentPermissionPostgreSqlTests.cs:177`、`:260` 的 `pg_ctl` 等待窗口为 45 秒 | 分组首轮 89 项断言通过，测试进程在清理时返回 1。原件显示定时检查点耗时 157.911 秒。数据库随后正常停止。同候选同筛选复跑 89 项全通过且进程退出 0，原件为 `retry-tenant-cleanup/tests.trx`。 |
| 补录准确来源凭证与保护快照 | 补录测试对初版候选运行，分别复现 DTO 未接收补录字段、版本只读角色可读快照正文 | `source-evidence-red/tests.trx` 记录两个预期失败。修订候选以独立测试运行验证规约。 |

### 自查表

| 项 | 证据／适用范围 |
| --- | --- |
| A1 | `OrderWriteOwnerV1.SalesDraft.cs:24` 与 `SalesOrderDraftOwnerV1.cs:186` 共用原订单完整范围检查。实际 Program 的 `SalesOrderDraftPostgreSqlTests.cs:425` 用例对照未发现与字段撤权后的详情、异体冲突、原结果，逐字节核对 404。 |
| A2 | `SalesOrderDraftOwnerV1.cs:158` 先过当前读权和范围，再按原动作和原键定位。实际 API 用例核回执撤权与原权恢复，未测响应时延分布。 |
| A3 | `OrderWriteOwnerV1.SalesDraft.cs:24`、同文件 `ExecuteDraftAsync` 复用 `OrderReadOwnerV1.ParticipateOrderReadAsync` 和 `RequireWholeOrderAsync`。`Ordinary_order_read_*` 既有回归覆盖普通门。 |
| A4 | `OwnerPermissionRoutes.cs:112` 按 HTTP 动词和实际路由追加。本卡反射输出见候选 TRX。 |
| B1 | `OrderWriteOwnerV1.cs:161` 之后识别新 DRAFT 锚点，旧创建仍走 `OrderService.cs:145`。`SalesOrderDraftPostgreSqlTests.cs:93` 与 `Ordinary_order_write_*`。 |
| B2 | N/A。旧路由和 `OrderDto` 的模型绑定合同未扩展。实际 HTTP 用例仅向新封闭 DTO 注入 `lifecycle`，其响应为 400。 |
| B3 | `OrderService.ReadOwner.cs:82` 和 `OrderWriteOwnerV1.cs:161` 针对本卡锚点，必要性见旧入口小节。旧回归保留原断言。 |
| C1 | `SalesOrderDraftOwnerV1.Values.cs:22` 按 GUID 值比较专业原件身份。版本归其 Owner，来源与操作键原值比较。 |
| C2 | `SalesOrderDraftSourcesV1.cs:112` 原件 UUID 要求 D 形并校验摘要及固定合同。外部原键按原值保存与比较。 |
| C3 | `SalesOrderDraftPanel.spec.ts:51` 覆盖原 UUID 大写形式和原键异体。`SalesOrderDraftPostgreSqlTests.cs:93` 覆盖前导零和原键字母大小写区分。 |
| D1 | `20261207020000_SalesOrderDraftV1.cs:96` 用原表 ACL 与原 schema 的直接 USAGE 派生。用例 `SalesOrderDraft_forward_migration_preserves_native_orders_and_derives_direct_grants`。 |
| D2 | 同迁移的列级 SELECT 和原件表 SELECT 分别检查原账直接读权。`SalesOrderDraftPostgreSqlTests.cs:517` 断言版本只读角色无法读快照、原命令、意图正文或预检原件。 |
| D3 | 同迁移用例核对 PUBLIC／成员零直接表权限、合法成员继承访问与撤组失权。新迁移复用旧不可变函数。 |
| D4 | 前滚用例逐字比较旧订单原行。`catalogue-verified.json` 记录从最新迁移生成的 Core 审查目录与身份依赖清单都同暂存 Git 内容逐字一致。 |
| E1 | `stores/salesOrderDraft.ts:93` 以身份戳持有原键、原请求体和重试状态。组件测试 :103 切换身份后丢弃旧记录。 |
| E2 | `SalesOrderDraftPanel.vue:301` 已证实回滚可同键同体重试。重发前恢复待确认状态，继续修改则清理已证实回滚的原尝试。组件测试 :103。 |
| E3 | `SalesOrderDraftPanel.vue:250`、:309 比较当前请求代次、身份、订单 ID、编辑版本和回执。换目标和离开编辑器作废旧请求，组件测试 :103。 |
| E4 | `stores/salesOrderDraft.ts:76` 统一处理打开、清空、修改备注、补录和移除凭证、增删行、移除交期、换文件、作废、重载和换身份。组件测试 :66 和 :84 走加载、备注输入、清空和补录凭证。 |
| E5 | `SalesOrderDraftPanel.vue:309` 及 `salesDraftMessages.ts` 按错误码本地化。业务拒绝回滚后清该命令，未知结果保留原键查询。 |
| E6 | `stores/salesOrderDraft.ts:22` 使用 `Object.hasOwn` 和非空／有限值检查。参与比较的是原动作、原键、UUID 对象、版本、结果 Scope 和状态。两侧同缺及单侧缺均拒绝。Vitest 见 `SalesOrderDraftPanel.spec.ts:51`。 |
| F1 | `SalesOrderDraftOwnerV1.Store.cs:107` 只在调用方的原生事务参加。`SalesOrderDraftPostgreSqlTests.cs:370` 对照外层回滚和提交。 |
| F2 | `OrderWriteOwnerV1.SalesDraft.cs:99` 处理确认中止和提交结果未知。PostgreSQL 用例 :308、:350 验证两连接 CAS、丢回包原键和 40001 整笔重试。 |
| F3 | `SalesOrderDraftPostgreSqlTests.cs:233` 验证第二行错误整批零写，再注入修订后回执写入失败，核草稿和原件一起回滚。 |
| G1 | 剩余出口表逐行列出八条直接下游边和相应原业务场景。 |
| G2 | 已接入真实 Program 控制器及订单页，隔离 PostgreSQL 后端实测与 Vue 组件交互分别登记。正式下游采用保持各自范围。 |

### 回执比较盘点

| 字段 | 比较语义 | 缺字段处理 |
| --- | --- | --- |
| 原动作、原命令键 | 原值逐项相等 | 意图或回执缺任一成员、为 null、undefined 或空串均拒绝。 |
| 订单 ID | 已有单比较 UUID 值，新建要求首次回执返回合法 UUID | 新建意图必须显式记录空目标。已有单意图或任一回执缺 ID 均拒绝。 |
| 目标修订 | 双方使用准确的十进制修订文本 | 双方均须有非空字段。缺字段、NaN 和非有限值均拒绝。 |
| 结果及可打开性 | 回执必须含原收件 ID、COMMITTED、ENTITY_APPLY 和布尔值 | 四项逐个核存在与类型。缺项保留待确认原记录。 |

## 交接

本次在 `codex/wp04-14` 形成一份本地提交。DEV-2 保留任务登记，供总控独立复核与集成。`CHANGED-FILES.txt` 列出 29 个文件，`RECEIPT.md` 记录提交 SHA、Git 树、工作区状态及复核原件。编译与隔离 PostgreSQL 数据清理凭据见 `CLEANUP-DONE.json`。


## R1 合并 WP11-12 与重生成 Core 审查目录

本轮在 DEV-2 的 `codex/wp04-14` 从 `1c443196e916d13c8ae656fb2b29e6b1be6dd9fe` 接续，基于已核实的远端 `main@ca3936ab6244027db5efa38c394b0adca56151c8`（WP11-12，#1390）。唯一冲突为 `IdentityDirectoryCoreCatalogV1.json`，合并提交 `bd21624ee87a2070a9d7dd471a8540e55b618708`（树 `c94d9ff3be36b45b099a38fc58d75dffac7db166`）取主线侧。`OwnerPermissionRoutes.cs` 自动保留销售九项路由以及预算 `FinBudgetDraftOwner` 和 `FinBudgetActualReportOwner` 两组登记。`Program.cs` 自动保留销售的两项 DI 登记和预算的 DI 与报告种子登记。其余 59 条双亲单侧路径逐一核对 Git blob。`SheetPriceWorkbookV1.cs` 采用 WP11-12 的主线版本。

生成器在全新的隔离 PostgreSQL 18 上定向执行 `Reviewed_catalog_matches_packaged_migrations`。相对合并主线，Core 审查目录的增量为下列四条。

| 类别 | 对象 |
| --- | --- |
| 迁移记录 | `20261207020000_SalesOrderDraftV1` |
| 触发器 | `cp6_sales_order_draft_v1.import_previews.sales_draft_immutable` |
| 触发器 | `cp6_sales_order_draft_v1.revisions.sales_draft_immutable` |
| 触发器 | `cp6_sales_order_draft_v1.schedule_references.sales_draft_immutable` |

三个触发器的类型均为 58、状态为 `O`、参数数为 0，调用已有的 `cp6_main_owner_v1.immutable()`。已有函数和触发器条目逐项一致。重生成目录的 SHA-256 为 `16da34238fd333f754ea28782ea6d12a5eb50165721c9fa7a11e6f0afbdc4f0e`。生成的 `IdentityDirectoryDependenciesV1.json` 与主线 Git 内容逐字节一致，SHA-256 均为 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。

产品和测试输入树为 `1ad27a4729ee126eb90c79a3da3b46aa38b26a06`。原范围、正反例与 OD-R02 原 AC 的映射见本报告「产品行为与原验收」，真实报价、ATP 与正式确认、财务采用、外部证据和环境迁移见「剩余出口」。本轮在同一候选树上复核订单、预算及最新目录之间的衔接。原前端 Vitest 覆盖中用于自查的销售组件输入逐字节相同，复用已有结果 `final-web/vitest.json`（SHA-256 `5cbff4eb79e61481a981dfe15e48d21a725b2273509a70b935610d3b781e882c`）。本轮前端另跑 `vue-tsc --build --force`，退出码为 0。

本轮证据位于 `D:/CP6-test-artifacts/WP04-14/merge-r1-20261207T034230Z/`。首次席位状态摘要筛选过宽，工具输出被截断，随后按 DEV-2 固定键重新限量核对。源码和补丁正文经总控指定的 `read-masked.ps1` 回读。

### R1 验证结果

| 本轮组 | 通过／失败／未执行 | 退出状态 |
| --- | --- | --- |
| 生成器，另计 | 1／0／0 | 0 |
| 销售草稿 | 10／1／0 | 1，真实 API 夹具启动失败 |
| 既有订单单元和 Owner 组 | 71／5／0 | Owner 组退出 1，五项真实 API 夹具启动失败 |
| 预算草稿 | 19／0／0 | 0 |
| Core 目录守卫 | 5／0／0 | 0 |
| 非动态身份目录 | 33／0／0 | 0 |
| 迁移、迁移归属及开通清单 | 23／0／0 | PostgreSQL 迁移组断言全过，集合清理超时导致进程退出 1 |
| 六组权限反射 | 32／0／0 | 0 |
| 权限种子 | 84／0／0 | 0 |

合并后的最终候选单次执行 283 项，TRX 计 277 通过、6 失败、0 未执行。16 份 TRX 的逐组摘要及退出码见 `TRX-SHA256.tsv`。`preflight.json` 记录 15 组预检、唯一用例数与实际类。PostgreSQL 实际监听 55471。真实 API 测试配置仅使用 55474–55479，六项均在绑定端口前结束。动态 HTTP 三组 `IdentityDirectoryHttpPostgresTests`、`IdentityDirectoryConfiguredHttpMatrixTests`、`IdentityDirectoryConfiguredHttpPostgresTests` 未跑，原因：席位并行。按卡排除 OrderPriceCorrection 慢用例、全量套件及 SQL Server 旧矩阵。

| 主线或原候选对照 | R1 实测与归因 |
| --- | --- |
| 原候选实际 Program 样例通过，原执行脚本显式提供 `DOTNET_ROOT` | 本轮脚本漏设此变量，`AuthenticationStatePostgreSqlTests.cs:277` 的 `Path.Combine` 在启动宿主前以 `ArgumentNullException(path1)` 结束六项。方法与根因见 `fixture-launch-failures.txt` 和 `fixture-launch-diagnosis.json`。本轮六项 HTTP 断言待验证。 |
| 原候选 DELIVERY 记录同类 PostgreSQL 检查点耗时超出夹具停止窗口 | 本轮 PostgreSQL 迁移断言 16／0／0。WAL 检查点耗时 114.393 秒，关闭请求至实际停止约 67 秒。集合清理报 `TaskCanceledException`，退出码 1。PostgreSQL 日志确认数据库最终正常停止，见 `logs/postgres/`。 |
| MAIN-HEALTH-06 记录身份目录真实 CLI 安装与丢回包后的只读恢复历史结果 | 两项在合并候选分别通过，见 `identityInstall`、`identityRecovery` TRX。 |

按返工卡一次验证限制保留上述原始结果，R1 的真实 API 验证及迁移组正常退出仍待总控处理。复核证据含两侧登记补丁、逐对象目录补丁、TRX 与临时目录清理记录。两份 R1 提交保留在 DEV-2 的本地任务分支，远端任务分支仍指向原候选，DEV-2 继续登记 `CP6:WP04-14`。

### R1 自查表

| 项 | 核对证据 |
| --- | --- |
| A1 | `OrderWriteOwnerV1.SalesDraft.cs:25–33` 走普通订单全范围门。`SalesOrderDraftPostgreSqlTests.cs:425` 的实际 Program 用例设计逐字节对照缺失和撤权后的详情、冲突、回执 404。首轮原件通过，R1 在宿主启动处失败。 |
| A2 | `SalesOrderDraftOwnerV1.cs:158–176` 先核可读范围，再定位原动作、原键和目标。同一实际 Program 用例覆盖撤权与查回原结果，R1 HTTP 断言因宿主启动失败待验证。响应时延分布未测。 |
| A3 | `OrderWriteOwnerV1.SalesDraft.cs:31` 与 `ExecuteDraftAsync` 复用普通订单全范围和读参与者。`orderOwners` 含普通订单读取和授权回归。 |
| A4 | `OwnerPermissionRoutes.cs:112` 按动词和模板登记销售路由。双亲差异保留 9 项销售登记及两个预算集合。断言见 `permissionReflection`、`budgetDraft`。 |
| B1 | `OrderWriteOwnerV1.cs:161`、`OrderService.ReadOwner.cs:82` 沿用原候选的锚点边界。旧单创建、读取和替换见 `SalesOrderDraft_is_draft_has_no_execution_effect_and_keeps_original_key`、`Ordinary_order_*`。R1 旧订单组的 5 项真实 Program 断言待验证。 |
| B2 | N/A。共同源码只合并追加登记，候选差异无旧订单 DTO 变更。 |
| B3 | 原卡「旧入口与迁移边界」记录 DRAFT 锚点及其旧读写隔离。双亲单侧路径 blob 核对保留原候选实现，旧订单回归沿用原断言。 |
| C1 | `SalesOrderDraftOwnerV1.Values.cs:22` 按 GUID 值比对原件，`salesOrderDraft.ts:35–46` 按 UUID 值比对订单目标。`salesDraft` 含精确原件与稳定 ID 用例。 |
| C2 | `SalesOrderDraftSourcesV1.cs:112` 校验原件 UUID、摘要与合同。`SalesOrderDraft_accepts_later_exact_source_evidence_without_replacing_order_intent_or_history` 核验补录。 |
| C3 | `SalesOrderDraftPanel.spec.ts:51–63` 覆盖大写 UUID，复用首轮 `final-web/vitest.json` 同一前端输入结果。 |
| D1 | `20261207020000_SalesOrderDraftV1.cs:96–103` 按原件直接 ACL 派生。`SalesOrderDraft_forward_migration_preserves_native_orders_and_derives_direct_grants` 核验派生。 |
| D2 | `SalesOrderDraftPostgreSqlTests.cs:517` 的前滚用例核版本只读角色不能读快照、原命令、意图及预检原件。 |
| D3 | 同一前滚用例核 PUBLIC 和纯成员直接授权、合法组成员与撤组失权。新增触发器均复用现有不可变函数。 |
| D4 | 同一前滚用例核旧订单原行。`BudgetDraftMigrationPostgreSqlTests.cs:46,79` 核四份预算旧原件。`catalog-equivalence.json` 记录生成目录和依赖投影。 |
| E1 | `salesOrderDraft.ts:49–66,93` 以身份戳持有原键和原正文。复用 `SalesOrderDraftPanel.spec.ts:103` 换身份场景。 |
| E2 | `SalesOrderDraftPanel.vue:301,309` 处理确认回滚后原键原体重试及改稿。复用 `SalesOrderDraftPanel.spec.ts:103`。 |
| E3 | `SalesOrderDraftPanel.vue:250,309` 核请求代次、当前身份、订单、版本和回执。切换目标使旧在途响应失效。复用组件用例第 103 行。 |
| E4 | `salesOrderDraft.ts:76` 的失效入口沿用原卡 E4 清单。复用 `SalesOrderDraftPanel.spec.ts:66,84` 的替换、清空及补录路径。 |
| E5 | `SalesOrderDraftPanel.vue:309` 与 `salesDraftMessages.ts` 分别处理本地化回滚拒绝与未知结果。复用原前端结果。 |
| E6 | `salesOrderDraft.ts:18–46` 用 `Object.hasOwn` 核意图和回执必需字段，拒绝空值及非有限数字。复用 `SalesOrderDraftPanel.spec.ts:51–63` 两侧同缺与单侧缺的用例。逐字段见原报告回执比较盘点。 |
| F1 | `SalesOrderDraftOwnerV1.Store.cs:107` 参加外层事务。`SalesOrderDraft_formal_and_externally_referenced_schedules_are_protected_and_abandon_keeps_effective` 核外层回滚。 |
| F2 | `OrderWriteOwnerV1.SalesDraft.cs:99` 区分确认中止与提交未知。`SalesOrderDraft_40001_restarts_the_whole_original_command` 与 `SalesOrderDraft_same_expected_head_has_one_winner_and_lost_commit_recovers_original` 核整笔重试和 COMMIT 回包丢失。 |
| F3 | `SalesOrderDraftPostgreSqlTests.cs:233` 的 `SalesOrderDraft_import_one_bad_row_leaves_zero_effect_and_valid_batch_replays_across_preview` 核第二行失败及回执写失败后的回滚。 |
| G1 | `DELIVERY.md:49–58` 的八项出口分别对应 `task-definitions.json:5829,6115,7419,30370,30482,31020,31556,31966`。 |
| G2 | `SalesOrderDraftController.cs:16`、订单页消费已交付合同。首轮实际 Program 在隔离 PostgreSQL 使用模拟来源。R1 端到端 HTTP 证据受夹具配置阻塞。真实报价、ATP／确认、财务实效、外部证据及迁移沿原依赖边交付。 |

本轮于 2026-12-07 04:11:03 UTC 完成收尾清理。编译输出和 11 套隔离 PostgreSQL 数据目录已清除，DEV-2 的 55471–55479 无监听，清单见本轮原件目录的 cleanup.json。

## R2 修订读门、同事务根锁和订单强标签

本轮在 DEV-2 的 `codex/wp04-14` 从 `994f92aa0b38a71eb518353d9391942db44bc699` 接续，开工远端主线为 `ca3936ab6244027db5efa38c394b0adca56151c8`。总控复核原件为 `D:/CP6-test-artifacts/WP04-14/coord-verify-20261207T034230Z/RECEIPT.md`，当时对 `1c443196e916d13c8ae656fb2b29e6b1be6dd9fe` 判定 FAIL。逐项证据在该目录的 `trx/candidate/coord-probes/exact-detail-read.json`、`schedule-protection.json` 和复核记录的强标签条目。

1. 精确详情先复用普通订单全范围读门。缺订单、缺指定修订和撤权统一为逐字节相同的 `404 ORDER_DRAFT_NOT_FOUND`，业务事实零写入。已持久化指针指向损坏原件时保留 `503 ORDER_DRAFT_ORIGINAL_UNAVAILABLE`。按原键重放使用不同订单 ID 时，先按 ID 顺序复核两单读权，再处理异体冲突。
2. 交期引用通过 `OrderSourceFacts.LockNative` 参加原生事务。根锁沿用 `FiscalPeriodWriteGateV1.cs:110` 的 PostgreSQL 事务局部登记做法，取得 `FOR UPDATE` 后以租户和订单 ID 登记。相同事务内的后续参加者复用根锁。保存点回滚撤销其后取得的锁和登记。明细沿用现有加锁顺序。
3. 新销售草稿接口按商业合同签发带引号的强标签 `"ORD1:{orderId}:{base64url-rowversion}"`。行版本来自草稿根行的 `head_version`，编码为 8 字节大端、无填充的 Base64URL。读门和动作校验通过后按完整标签比较订单身份和头版本。版本前置校验遇到错单、弱标签、通配符或多个标签时给出 `412 ORDER_DRAFT_VERSION_STALE`，缺头保留 428。Vue 校验标签绑定并以精确整数计算后继版本，保留请求中的原标签用于重试。旧订单合同沿用 R1 已复核的边界。

### 入口核对

| 入口 | 判定及证据 |
| --- | --- |
| 摘要、草稿、指定修订详情 | `RequireVisible` 先读门，再查根和请求修订。当前编辑版、有效版的已持久化指针走必需原件读取。历史按同一来源披露权限查询。实际 HTTP 用例在 `SalesOrderDraftPostgreSqlTests.cs:469`。 |
| 新建、原键查询、写命令重放 | 已占用原意图先核原订单可见性。原键查找先核当前可读范围，命中后核原操作者和原订单，异目标重放再核请求单并保持既有原键冲突。测试见 `:425`、`:469`、`:600`。 |
| 保存、作废、预检和导入确认 | 均在当前读门下使用完整强标签。保存体的编辑版用于 CAS 上下文判定。导入确认按租户、订单、操作者和预检键查原件，缺失为同体 404，再核版本、摘要和期限。整批保存与回执随同一事务。 |
| 重复来源与交期引用参加者 | 重复来源先过来源订单读门，再认准确有效版。可信外层事务中的交期登记先锁订单根，再核版本和成员。缺版本或交期返回 404，已经存在且失效的旧版给出 412。用例见 `:564`。 |

### 红绿证据

本轮原件在 `D:/CP6-test-artifacts/WP04-14/rework-r2-20261207T052518Z/`。红态后端 `trx/candidate/red/tests.trx` 的 3 项均按预期失败，分别为缺修订返回 503、同事务根锁计数为 2、错单标签未拒绝。SHA-256 为 `1d15d2863e853fe7ad601e7a82e3464ae1282b79ceea159573c2414164e788a1`。绿态 `trx/candidate/draft/tests.trx` 的 14 项全通过，含三项 R2 回归和原卡草稿验收。SHA-256 为 `cfca5d56e61ca0199ece325ced8e8912065cc48f48f6b3125d184ed38bfd7c8f`。

Vue 红态 `frontend-red-vitest.json` 复现新强标签导致保存请求未发送。首次绿态已发送正确请求，模拟回执沿用了固定命令键，触发了原回执校验。夹具改为回显本次请求键，原件保留在 `frontend-initial-green/`。最终四份 spec 共 61 项全通过，`vue-tsc --build --force` 退出码为 0。最终 Vitest JSON 的 SHA-256 为 `049f56ed160e3a813c80e1062c544f2bdb2d660a840408303e795da6523cad6c`。

原卡的 scope、正反例和 OD-R02 原 AC 对应关系继续引用本报告「产品行为与原验收」。R2 的草稿组覆盖同 SKU 行与交期身份、导入失败零草稿变化、缺项阻 Confirm、默认 Draft 和正式或被引用交期的删除保护。真实报价、正式确认、ATP、财务采用、外部证据和生产迁移继续沿「剩余出口」的八条直接依赖边推进。迁移及 Core 审查目录相对 R1 字节相同，本轮运行隔离迁移断言并沿用 R1 目录生成证据。

### 第 4 条同组及单跑对照

两组候选和 `ab9a5238` 基线使用逐方法相同的筛选。基线在 DEV-2 的同一物理工作树短暂切换到指定提交编译和测试，完成后回到原任务分支。每组使用独立 PostgreSQL 数据目录及本卡端口。

| 用例 | 最终候选组内 | 最终候选单跑 | `ab9a5238` 同组 | 归因 |
| --- | --- | --- | --- | --- |
| `Order_cancel_serializes_duplicate_calls_and_fences_raw_child_writers` | 通过，组 54／54 | 通过，1／1 | 通过，组 54／54 | 总控旧复核的空引用本轮未复现。 |
| `Fm15_registered_receivable_freezes_output_tax_in_actual_invoice_and_replays_original` | 503 `TECHNICAL_RETRY` | 通过，1／1 | 503 `TECHNICAL_RETRY` | 相同组内失败指纹 `8f9681a946b518236be0c72ebf014689c71aa3e11cea5544d78c0591553164b3`。列为 PRE_EXISTING 候选，由总控裁定。 |

财务对照组两侧均为 12 通过、3 失败。除上表 Fm15 外，`Professional_tax_freezes_real_invoice_and_preserves_old_segments_and_receipt` 和 `Professional_zero_output_requires_policy_and_invoice_rights_and_preserves_retry_identity` 在两侧均出现 `CALENDAR_GAP`，指纹分别为 `2c9e60d78b945fd0e96631fc8ff251af5561412af594c829fa804748c1bd03f0` 与 `2acd807876b57599aef496b97ba7b9dc65a1e31bc11d5d637ef7996f95928729`。指纹计算采用去掉回车并规范化 UUID 和十六进制值的失败消息文本。Fm15 同组失败而隔离单跑通过，组内顺序或共享状态的具体触发点待总控复核。完整对照及 TRX 摘要见 `comparison.json` 和 `TRX-SHA256.tsv`。

### 受影响集与清理

最终候选每组首轮共执行 328 项，325 通过、3 失败、0 未执行。三项失败均来自上述财务同组对照，基线均有同指纹。权限反射 32 项和权限种子 84 项各为零失败。所有分组的用例计数、退出码和 TRX SHA-256 见 `verification-table.md`、`TRX-SHA256.tsv` 和 `backend-summary.json`。本轮逐项 A–G 自查与必需回执字段处理记录在 `selfcheck.md`。

| PostgreSQL 迁移 | 断言 | 夹具清理 | TRX SHA-256 |
| --- | --- | --- | --- |
| 首轮 | 18／18 通过 | `TenantManagementPostgres` 清理阶段 `TaskCanceledException`，测试进程退出 1 | `ef8791c3945f1b5afa628d36e3298468ffc43d88415fee62165784da7ef55c6a` |
| 按同一筛选单独复跑 | 18／18 通过 | 相同清理超时，测试进程退出 1。隔离实例之后正常关闭，数据已清理 | `98c77d0681e0767e3feca3d494118a6c630ce464c09e032741ac3a478a3b83dc` |

复跑的 `migration-retry-postgres-shutdown.txt` 记录 WAL 检查点耗时 123.427 秒，收到快速关闭请求后 PostgreSQL 继续完成检查点并记录正常停止。迁移归属与清单组另外 7／7 通过。

权限反射组的 TRX 为 `Completed`，32 项断言全通过。首次监听监测误将两天前启动的代理进程计入本轮，导致外层脚本中断。已用 `port-monitor-attribution.json` 复核进程创建时间及端口归属，修正本卡监测器并从未执行的权限种子组续跑。反射组保留首次 TRX。

测试脚本显式设置 `DOTNET_ROOT`，在 55471–55479 范围内运行隔离 PostgreSQL 和真实 API。组执行前均保存方法预检。原复核中的动态 GL 浏览器用例因席位并行列为未跑。本轮范围排除 OrderPriceCorrection 慢用例和全量套件。编译停用构建服务器，本卡编译输出和隔离实例数据已清除，清理及端口证据见 `CLEANUP-DONE.json`。DEV-2 的任务分支及席位登记保留给总控复核。

## 同 PR 台账与总控复核

产品候选 `a47bf7eb60b768f166796b1da5056f2a93c25030`（树 `9a2044bc03fa2e66faa7aed3551f5667895eefd4`）与台账登记同在 [PR #1391](https://github.com/GTX537/CP6/pull/1391)。此处卡级 DONE 和台账中的 `remote_main_sha` 仅为待核包含的候选祖先；须待 PR 合并受保护的 main，且总控核实远端同时包含产品候选和台账提交后才生效。目标 ERP-ORD-01 保持开放，不能据此宣称原 AC、必需修订或真实下游已完成。

| 顺序 | 裁定及原件 |
| --- | --- |
| 独立复核 FAIL | 候选 `1c443196e916d13c8ae656fb2b29e6b1be6dd9fe` 后端 401/4、前端 17/0；缺修订与撤权响应不同体、同事务重复订单根锁、强 ETag 未绑定订单 ID。原件 `D:/CP6-test-artifacts/WP04-14/coord-verify-20261207T034230Z/RECEIPT.md`。 |
| 合并 R1 总控核对 PASS | 两侧路由与注册保留，Core 目录相对主线仅增本迁移对象。依据 `D:/CP6-test-artifacts/WP04-14/WP04-14-MERGE-R1-CARD-20261207.md`，裁定载于 `D:/CP6-test-artifacts/WP04-14/WP04-14-LEDGER-CARD-20261207.md`。六项 HTTP 因漏设 `DOTNET_ROOT` 宿主未启动，迁移清理超时；总控认定环境问题，R2 已设置该变量复跑相关 HTTP。 |
| R2 与总控直接复核 PASS | 三项回归先红后绿；缺修订与撤权同体 404，已持久化指针损坏保留 503；事务局部登记根锁并与保存点回滚一致；强 ETag 为 `"ORD1:{orderId}:{base64url}"`。原件 `D:/CP6-test-artifacts/WP04-14/rework-r2-20261207T052518Z/RECEIPT.md`，依据 `D:/CP6-test-artifacts/WP04-14/WP04-14-REWORK-R2-CARD-20261207.md`，裁定载于台账派工卡。 |
| PRE_EXISTING | 两项 `CALENDAR_GAP` 和 `Fm15_registered_receivable_freezes_output_tax_in_actual_invoice_and_replays_original` 的组内 `503 TECHNICAL_RETRY` 与基线 `ab9a5238` 同组同指纹；Fm15 单跑通过。`Order_cancel_serializes_duplicate_calls_and_fences_raw_child_writers` 在 R2 组内和单跑均通过。总控裁定原件为台账派工卡，对照见 `D:/CP6-test-artifacts/WP04-14/rework-r2-20261207T052518Z/comparison.json`。 |

R2 受影响集首轮为 325/328，三项财务失败按上述裁定保留原始结果；迁移首轮与单独复跑各为 18/18 断言通过，但两次均在夹具清理超时，测试进程退出 1，不能将进程记为通过。销售草稿 14/14、前端 61/61、`vue-tsc` 通过、权限反射 32/32、种子 84/84；各组和未运行范围见 R2 原件。

所属目标的 236 条原验收目录及 42 条必需运行修订在台账中仍为 NOT_RUN。下表按本报告「剩余出口」逐条登记本卡直接依赖边；WP04-16 是 WP04-15 之后的正式确认出口。其他目标范围未在本次台账卡中逐条审查，继续由既有目标覆盖卡核对。

| 归属 | 本卡剩余出口 |
| --- | --- |
| WP04-12 | OD-R02-AC-004、007、059、113 的真实报价接受、来源行及 H07 额度。 |
| WP04-15 → WP04-16 | OD-R02-AC-016、101 的实际候选、ATP 和承诺采纳，后继正式确认。 |
| WP04-30 | 售后真实补发意图、原范围及稳定身份。 |
| WP14-02 | CRM／授权外部源真实原键、规则与业务证据联验。 |
| WP14-03 | ATP、确认、H10／H32 和 Planning 真实采用。 |
| WP14-06 | 计价净额、财务政策、汇率与最终商业授权。 |
| WP14-08 | 外部附件、供应技术／地点、撤权与未知结果恢复。 |
| WP14-09 | 生产迁移、旧数据映射、跨库采用和 PrimaryWriter 演练。 |

### 有效时间与迁移登记

以每轮 `launch.ps1` 的最后写入 UTC 至同目录 `run.done` 所载完成 UTC 为口径，不计轮间等待、总控复核与台账工作：首轮 6,066.200 秒、合并 R1 1,855.035 秒、R2 4,537.453 秒，合计 **12,458.688 秒**，低于 M 卡预算 14,400 秒。原件依次为 `D:/CP6-test-artifacts/WP04-14/dispatch-20261207/`、`merge-r1-dispatch-20261207/` 和 `rework-r2-dispatch-20261207/`。45 项递归严格前置及余卡均 DONE，定向核对原件为 `D:/CP6-test-artifacts/WP04-14/ledger-session/strict-prerequisites.txt`。

前滚迁移为 `20261207020000_SalesOrderDraftV1`；生成器同步更新 `IdentityDirectoryCoreCatalogV1.json`，相对主线仅增加本迁移对象。迁移验证为隔离环境，本次没有真实库迁移。
