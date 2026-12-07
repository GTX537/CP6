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
