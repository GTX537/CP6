# WP07-14a 三单匹配的收货原件核对

本段只回答指定收货叶的哪些原段已经验收。例中原片为 `[40,100)`，本次可核实 `[40,90)`，合计 50 个基准单位，折 5 箱。`[90,100)` 缺少验收证明。即使申请段全部验收，也不能由此推断现时可占用量或财务接收状态。

## 调用与边界

- [采购匹配内部读者](../../../../CP6.Core/Services/Pur/MatchFinanceSourceParticipant.cs)接收已有的收货服务实例。申请只指定预期身份、版本及区间。每次调用一次 [HandoffAsync](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.Handoff.cs#L31)。[普通读取](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.cs#L66)用独立可串行化事务检查当前主体、数据范围与商业读权，取同一快照，末次复核后回滚。它拒绝嵌入外层事务。没有跨快照拼单、缓存兜底或持锁承诺。
- GR 检查全单原叶、收货版本、验收投影、PO 投影、分区及当前专业依据。匹配侧核整单范围引用、叶范围、验收版本及引用、原片、份额、根、坐标单位及版本、采购单位、换算引用和原币。保留原 PO、修订、行、交期、商业引用、收货事实、验收引用及逐段质量决定。UUID 引用沿用 `SameReference`，其余标识、版本和摘要逐值核对。
- 先限定单个有效实收片，再按原坐标逐段求半开交集。跨作废空档、越界、空段、反向或没有任何已验收交集均拒绝。部分命中列出交集与未核实段。复用 GR 的八位数量解析与整数刻度换算，申请和交集逐个端点核 PO 六位精度。两端尾差相消也拒绝。没有估价、单价推导、金额计算或汇率换算。
- 无权、跨租户和缺叶沿用 `404 GR_ORIGINAL_NOT_FOUND`。GR 版本冲突映射为 `409 MATCH_SOURCE_SCOPE_CONFLICT` 并保留内层错误。原件引用变化、域标识变化、跨币、区间和精度分别报 `MATCH_SOURCE_CHANGED`、`MATCH_DOMAIN_IDENTITY_CONFLICT`、`MATCH_CURRENCY_MISMATCH`、`MATCH_RANGE_INVALID` 和 `MATCH_UOM_PRECISION`。
- 结果显式列出本段未核的全域保护、发票行、价格、匹配授权及已发布财务输入。没有可执行的 SourceBasis、财务计划、准入或占用。既有普通读取、审批、匹配写者、注册、API、页面、迁移和身份目录均未改动。

## 原卡验收与剩余工作

按[任务定义](../../task-definitions.json#L15240)与 [PUR-MATCH-01](../../../design-handbook/modules/PUR-MATCH-01.md#L520)核对。前置 WP02-10、WP02-13 含 13b、WP07-07 已由总控核实采用。WP07-14 仍开放。

| 原验收 | 本段覆盖 | 后续仍须验证 |
| --- | --- | --- |
| 原 GR 范围冻结后由 AP 同事务核完整来源 | 逐叶只读，保留验收、原币和区间证据 | 真实供应商发票及修订、全域与整票来源冻结、计划与完整 FinanceInput、AP 同事务最终复核 |
| MRX 到达先阻新正向，旧受理不自动封闭 | 未运行 | 独立正向和更正控制、保护域、所有写者共门、旧准入与更正关闭 |
| 未发布的 FinanceInput 不能用完整请求体冒充 | 只向真实 GR 取证，申请无验收量、价格或财务发布字段 | 发布原件、原键查询及伪造完整财务输入的拒绝 |
| 无 AP 结果仍可按现权读来源，不能称财务已接收 | 隔离库无应付单时读取原段，明确列出缺失证据 | 完整来源与 QueryResult 的独立披露、未知结果及恢复 |

本段对应 MATCH-AC011 的 GR 部分、012–015 的原段和身份检查、016 的当前证据要求、019 的精度边界、020 的原币比较、021 的撤权和跨租户。未覆盖这些条目所需的发票、全域、移动身份和正式准入部分。未按整条 AC 核销。应付建票、过账和正式关账不属原卡。

### 直接依赖本卡的出口

按 `task-definitions.json` 中 `dependencies` 直接含 WP07-14 的 11 条边逐行列出。本段不解锁任何一条。

| 依赖方 | 仍需的合同与联验 |
| --- | --- |
| [WP07-08](../../task-definitions.json#L14729) | 真实发票、整票匹配、共享预算及 AP 释放 |
| [WP07-09](../../task-definitions.json#L14807) | MRX、更正、原键查询与全腿关闭 |
| [WP11-18](../../task-definitions.json#L27544) | 无效果应付计划、同事务建票及独立审批 |
| [WP11-23](../../task-definitions.json#L27971) | 原义务、贷项分配与退款分轴 |
| [WP11-24](../../task-definitions.json#L28075) | 更正准入永久关闭、全路径目录及终态 |
| [WP11-37](../../task-definitions.json#L29227) | 完整分配、原准入及逐份额 GRNI 清算 |
| [WP11-66](../../task-definitions.json#L31658) | 原义务身份、共享预算与同事务占用 |
| [WP14-04](../../task-definitions.json#L35837) | 采购、来料检验、入库与供给联验 |
| [WP14-06](../../task-definitions.json#L36279) | 原义务、退货更正与关账联验 |
| [WP14-08](../../task-definitions.json#L36917) | 跨域撤权、未知、迟到及恢复 |
| [WP14-09](../../task-definitions.json#L37363) | 隔离副本前滚、旧写者切换及回退 |

## 逐入口权限与处理办法

唯一新增入口为采购匹配内部的 `ReadReceiptAsync`，要求调用人当前有权读取收货原件。未新增宿主接线。没有后台、对方或接手人身份，也没有新数据库对象、角色或授权。下表记录实际调用边界，不宣称已做生产角色授予或宿主联调。

| 环节 | 适用性及依据 |
| --- | --- |
| 宿主恢复准入 | 不适用。没有 HTTP 宿主入口，不调用恢复中间件，不新增普通库或带恢复标记库的系统目录权限。 |
| 登录、会话、审计 | 不适用。没有登录、刷新、浏览器会话、Space 写请求及其强制审计。没有新增或更改 GET，既有交接 HTTP 仅做回归。 |
| 身份与范围 | 复用现有主体和 IAM。[读围栏](../../../../CP6.Core/Services/Integration/OperationsOwnerV1.cs#L460)需要 `cp6_platform_admin_guard_v1` 的 USAGE，`root` 的 SELECT 和 FOR SHARE 所需 UPDATE。[范围快照](../../../../CP6.Core/Services/Sys/ScopeAuthorizationFenceV1.cs#L60)沿用 `cp6_scope_authorization_v1` 的 USAGE、environment 和 fences 的 SELECT，查询不锁 fences。`writers_ready()` 需 EXECUTE，内部核 `pg_trigger` 的权限写者覆盖。 |
| 收货、检验和采购 | 沿用当前租户、主体、组织、菜单、动作、数据范围、站点和字段许可。检验 query 和任务范围、收货 query 与 inspection.read、[原订单读门](../../../../CP6.Core/Services/Pur/PurchaseOrderCommercialOwner.cs#L70)的 query、source.read、commercial.read 均须满足。GR 读取原单、事实、收件、验收及 PO 快照，核 IQC 当前原件和 PO 发布原件，沿用原查询的 SELECT、已提交事实判定及其函数权限。末次授权复核后回滚。匹配侧无额外 SQL、触发器、锁或写入。 |

| 观察或错误 | 当前有权读者的处理 |
| --- | --- |
| 全部或部分验收 | 只展示本次交集、缺口和原件依据。需要办理时须另取完整来源与当前准入。暂未发布的能力不创建待办。 |
| 404 或人员、范围变化 | 不确认对象是否存在。核实本人权限和原叶定位，恢复后重新读取。 |
| 范围、投影或引用冲突 | 由收货方核对当前原件，补齐检验签发、收件与应用后重新选片。不得重用旧版。根、份额或单位矛盾由来源方查明，不能换一个域绕过。 |
| 无交集、跨空档、币种或精度不合 | 重新核对原币、单位和区间。无损换算仍不可行时保留原值，交来源方处理。 |
| 断线、暂时失败、已有外层事务 | 结束不适用的调用上下文，恢复后从读门重新查询。以上结果均无写入编号或持久终态。 |

每次只核一叶的一片，扫描该叶交接切片和验收段，结果随交集及缺口数线性增长。整单几十行时仍由 GR 核整单投影完整性。更正仅替换变化叶的原段，等待新整单投影期间不能用旧版推断其他叶的当前性。没有批量合并、自动换片、在锁内读取文件或新增外呼。

## 隔离验证

证据根为 `D:/CP6-test-artifacts/WP07-14/a-20270101T062611Z/`。基线 `242bb11672d79ba72e8fe6df1e24964c4f5d40c3`。运行步骤、锁和返回码见 steps.txt、timing.txt。Verify.slnx 和 build.ps1 固定十项目 Release、离线复用依赖、/m:2、默认编译服务，构建结束在同一独占步骤内关闭服务。每组测试独立经 heavy-guard，隔离 PostgreSQL 18，端口 55850–55899，`--no-build --jobs 1 --timeout-seconds 900`。各组的 summary.json、results/p001.trx 和 logs/p001.test.log 留作原件。

**数据边界。** 沿用 WP07-07 的 [采购夹具](../../../../CP6.Tests/Erp/PurchaseReceiptAdmissionPostgreSqlTests.cs#L978)、[PO 前置数据](../../../../CP6.Tests/Erp/GoodsReceiptProviderInboundPostgreSqlTests.cs#L265)及[检验夹具](../../../../CP6.Tests/Erp/IqcDecisionFixture.cs#L37)。隔离库预置 PO、RFQ 及其历史商业数据，外部来货、供应商回复、单位比例、检验观测、专业人员与政策样本、外部作废材料由夹具提供。未验证这些上游数据的完整生产签发流程。GR 登记及许可、入库实收、检验登记、审批和签发、商业收件与应用、PO 投影、当前权限和收货交接运行现有服务与 PostgreSQL。匹配核对不接收夹具构造的交接。HTTP 回归使用本地隔离宿主和模拟登录。无外部服务、真实业务库、生产迁移或财务效果。

| [新增用例](../../../../CP6.Tests/Erp/MatchFinanceSourcePostgreSqlTests.cs) | 核对内容 |
| --- | --- |
| Match_Handoff_OnlyAcceptedSlices | 复现原片尾端 100 与验收尾端 90 的差异。核交集 50、余段 10、子段、大写 UUID、跨空档、错根和份额、换算、单位版本、原币、单快照与零提交。 |
| Match_Handoff_VoidOrStaleNeverSelects | 同版本异叶错配，第二批作废后旧投影、缺叶、错版、旧验收与错摘要均拒绝。补齐后读新版，第一批原根与验收交集不变。 |
| Match_Handoff_HiddenAndMissing | 保存点、双连接提交可见性，撤权与缺键错误同体，拒绝嵌套事务。核匹配头行、应付头行和收货领取记录没有新增。 |
| Match_Handoff_LatePredecessorKeepsDecisionIdentity | 后版先到，补齐后核对验收及质量决定原引用，区间两侧均保留未证段。 |
| Match_Handoff_RejectsIncompleteOrForeignReferences | 引用缺失、空值、他方 Owner、标识、版本和摘要替换，拒绝后仍可用原引用重读。 |

原三例回归见 [GoodsReceiptAcceptanceFinishPostgreSqlTests.cs](../../../../CP6.Tests/Erp/GoodsReceiptAcceptanceFinishPostgreSqlTests.cs#L122) 的 Wp0707_W_line_handoff_current_version_and_hidden_subkeys、Wp0707_W_inexact_boundary_never_claims_or_applies、Wp0707_W_two_boxes_batches_only_changed_leaf_replaced。

### 结果和复用依据

| 步骤 | 核实结果 |
| --- | --- |
| build-red、red | 十项目 0 错误、321 警告。red.cs:32 用实收片直接比对验收边界，预期 90、实际 100，1 例按预期失败。该反例说明整片不能直接当验收段，未判 GR 原服务有误。 |
| build-candidate、green | 十项目 0 错误、321 警告。新增前四例全部通过，失败和跳过均为 0。红态中的整片仍为 60，匹配读者只返回已验收的 50。 |
| regression | 派工限定的三例全部通过，失败和跳过均为 0。沿用 build-candidate。 |
| build-reference、reference | 只在测试末尾补充引用缺字段等反例。十项目 0 错误、244 警告，补测 1/1 通过。三次构建均未在新增文件报告警告。 |

最终 8 个不同用例通过，无失败、无跳过。保留首次红态。verified-reference.json 按用例记录时长、结果及核对过的 TRX 摘要。测试在本地提交前运行，summary.json 的 head 为开工点。candidate-blobs.txt、final-blobs.txt 绑定实际源文件，candidate-tests.cs 是前四例的构建输入。reuse.txt 及 candidate-assemblies.json、final-assemblies.json 记录前 268 行未变，Core、WebApi 和租户工具程序集摘要相同，前七例复用原结果。未执行全量、Actions 或生产环境验证。
