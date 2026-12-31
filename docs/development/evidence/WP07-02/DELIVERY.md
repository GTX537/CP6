# WP07-02 采购申请审批与转单

## 甲段 · 已登记申请的只读核对

DEV-3 从 Main 的 `5c729c7c27e6765192e182dfa037e923113e1171` 开始。范围按 [任务定义](../../task-definitions.json) WP07-02、[采购申请规范](../../../design-handbook/modules/PUR-PR-01.md) 和本轮派工甲段划分。前置 S01-02、S01-05、S02-00、WP02-10、WP02-13 及余卡 WP02-13b、WP07-01、WP07-04、WP12-07、WP12-19 均为 DONE。本段不关闭整卡或整项目标。

### 读取合同与权限清单

采购员通过有来源申请的单号链接 `?sourcePrId=<prId>` 进入。沿用 `GET /api/pur/pr/v1/requests/{prId:guid}` 和 `pur-pr:query`，由 `PrSourceController.Draft` 选择 `view=readiness`。原 GET 不带此选择时保留原合同。旧 `prNo`、旧申请表、旧审批面板、写请求及机间来源状态均不变。无新路由、权限动作、数据库对象、授权迁移或业务写者。现有反射登记见 `PurPermissionAttributeTests.cs:69–82,233–239`。

下表仅对应上述人工查询。除注明的锁和函数外均为 SELECT，所有涉及的模式需 USAGE。登录和身份条件依据当前主线代码核对。普通成员探针从控制器进入，复用 WP07-01 隔离主体，未经过真实登录中间件。

| 顺序与条件 | 当前读取、锁和函数 | 依据 |
| --- | --- | --- |
| 认证前恢复准入 · 宿主目标库连接（含普通库） | 先查数据库注释，需 pg_catalog 的 USAGE、pg_catalog.pg_database 的 SELECT、pg_catalog.current_database() 和 pg_catalog.shobj_description(oid,text) 的 EXECUTE。普通库无恢复标记且未配置控制源时，检查到此结束，随后认证。标记与配置不匹配或数据库权限不足时，宿主在控制器之前返回 503、no-store。 | Program.cs:3910–3914，PrivacyRestoreAdmissionMiddlewareV1.cs:8–18,26，PrivacyRestoreAdmissionV1.cs:13–22，PrivacyRestoreNativeV1.cs:28–31 |
| 恢复标记有效且已配置控制源 · 候选目标库连接 | 另需 cp6_privacy_disposition_v1 的 USAGE、cp6_privacy_disposition_v1.restore_admission 的 SELECT，核对候选编号与目标库身份。除上述目录权限外还需 pg_catalog.inet_server_addr()、pg_catalog.inet_server_port() 的 EXECUTE。 | PrivacyRestoreAdmissionV1.cs:23–30，PrivacyRestoreNativeV1.cs:24–27 |
| 同一恢复条件 · 独立控制源连接 | 核对源库身份，需 pg_catalog 的 USAGE、pg_database 的 SELECT、current_database()、inet_server_addr() 和 inet_server_port() 的 EXECUTE。在独立事务中依次执行 cp6_authentication_v1.acquire() 和其内层的 cp6_platform_admin_guard_v1.acquire()，需两模式 USAGE、两函数 EXECUTE、cp6_platform_admin_guard_v1.root 的 SELECT 和 UPDATE(revision)。再以对应模式 USAGE 和表 SELECT 读取 cp6_scope_authorization_v1.environment、cp6_privacy_disposition_v1.restore_epoch 和 restore_outcomes，核实环境、版本及 APPLIED 结果。源库锁持有到下游响应序列化结束，与采购读事务分开。上述恢复专用权限由相应连接角色持有，无需授给普通采购读者。 | PrivacyRestoreAdmissionV1.cs:31–51，PrivacyRestoreNativeV1.cs:24–32，AuthenticationCompletionGateV1.cs:10–15，AuthenticationPolicyGuardPostgreSqlV1.cs:10–12，PlatformAdminGuardPostgreSqlV1.cs:16–27，PrivacyRestoreAdmissionMiddlewareV1.cs:17–27 |
| Web 身份及结束前复查 | 已认证单一主体、当前登录及有效租户。缓存黑名单，public 下 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，cp6_authentication_v1 下 access_sessions、session_evidence、interactions。带会话族时查原刷新族，存在浏览器会话时另查 Sys_BrowserSessions。代理身份复核原操作者。Web 不取设备锁。 | Program.cs:1243–1246，OrderPriceCorrectionAuthenticationV1.cs:9–28，AccessTokenAuthentication.cs:29–95，AuthenticationInteractionStoreV1.cs:135–146，AuthenticationSessionAuthorityV1.cs:14–42，AuthenticationPolicyV1.cs:49–58，CrmOidcDirectory.cs:71–99 |
| 读事务入口 | 自有 PostgreSQL Serializable 事务，cp6_platform_admin_guard_v1.root 单行 FOR SHARE 需 SELECT 和 UPDATE(revision)。不执行写入口的 acquire，不持有采购业务表的 SHARE 表锁。 | PurchaseRequestSourceOwner.cs:63–90，OperationsOwnerV1.cs:460–466 |
| 当前读权 | cp6_main_owner_v1.pr_installations，cp6_authentication_v1.identity_admission_revisions，public 模式的 Sys_Users、Sys_Tenants、Sys_Roles、Sys_UserRole、Sys_Dept、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm。主体、角色、租户均有效，启用菜单登记的 query 动作与角色动作取交集，Request、Source、Result 三个字段都可读。 | PurchaseRequestSourceOwner.cs:93–153，PostgreSqlPermissionReader.cs:33–99，CurrentFieldPermissionSourceReaderV1.cs:59–117，CP6ContextModelSnapshot.cs:20379–22074。探针从 EF 模型逐表解析并断言共 11 张。 |
| 范围 | EXECUTE cp6_main_owner_v1.pr_access_for(uuid,uuid)，定义者在 pr_access 上按法人、基地 FOR SHARE。有效 can_read 和当前对象创建人、部门范围同时成立。本人、同部门、健康部门树、自定义部门、全部沿用 Scope。部门树及自定义范围只认健康部门。 | PurchaseRequestSourceOwner.cs:128–173，PostgreSqlOrganizationV1.cs:20–35，20261201163500_PurchaseRequestSources.cs:93–95 |
| 业务原件 | cp6_main_owner_v1 下的 pr_heads、pr_revisions、pr_slots、pr_lines、pr_assignments、pr_shares、pr_roots、pr_claims、pr_outbox。普通快照读，不持有根、份额或头的写锁。 | PurchaseRequestSourceOwner.Queries.cs:256–265，PurchaseRequestSourceOwner.Readiness.cs |
| 来源依据 | 人工来源 EXECUTE pr_options_for(uuid,uuid,text)，定义者按选项顺序对 pr_manual_options 取 FOR SHARE。计划来源 EXECUTE pr_registry_for(uuid,jsonb)，定义者对 pr_source_registry 取 FOR SHARE。均在 cp6_main_owner_v1 内，不要求调用者直接读写这些授权源。两个函数和 pr_access_for 内层无其他自定义函数。 | 20261201163500_PurchaseRequestSources.cs:93–105，PurchaseRequestSourceOwner.cs:175–180，PurchaseRequestSourceOwner.Queries.cs:117–149 |
| 内置操作与完成 | pg_catalog 的 JSON 构造、聚合、转换、bpcharsend、convert_from、clock_timestamp 和数量聚合等按内置权限执行。原主体及最早授权期限复核通过后提交只读结果。40001 复用 Run 的整笔重试。 | PurchaseRequestSourceOwner.cs:68–85 |

### 乙段接口与待定事项

- `PurchaseRequestSourceOwner.ReadReadiness(pr, expectedRevision, ct)` 只返回当前版本。可选的 `expectedRevision` 是上一次观察值。发生变化时响应保留当前内容并标记 `REVISION_CHANGED`，没有按旧版取数的能力。业务修订和八位份额都是十进制字符串。页面每次重查先撤下上一份，再核对当前申请、请求代次、身份和权限。申请链接和原命令恢复仍各自按原键运行。
- 一次读内核对头与修订范围、正文摘要、行内容、分配、根总量与单位、逐叶冻结数量、保护版本和 PR 执行绑定。只加总同一申请行的同类叶。占用取 PROTECTED，已转取 EXECUTED，剩余取 FREE。返还及阻断不归入剩余。未明或不一致时三栏为 null 并给原因，冲突分配不披露其他申请。未把旧申请的订单号或估价当作执行证明。
- `canSubmit=false`，没有生产审批来源时始终返回 `APPROVAL_SOURCE_MISSING`。单据上的审批状态只描述现有登记，不能独立证明获批版本。技术依据、交期、供应依据、来源登记、份额问题按行列出。建议供应商不证明当前资格。页面不签发票据，不写状态。本段没有从外部系统核实实时技术变更、商业价格或现有批准的真实性。
- 乙段须决定 OA 独立资格、生产路由及撤回登记，按 MainProcurement / PUR_PR / PURCHASE_REQUEST_APPROVAL 冻结准确修订和审批轮。不可将此读投影或时间戳当作写许可。提交、收件、应用、撤回按规范分轴，写事务重取授权、原件及当前版本。重组和撤销的业务锁沿规范 Root/Share → PR Head → Group；PO 锁外前驱与同事务绑定由丁段分别复核。甲段的只读范围锁不能替代这些锁。

### 原验收及交接

| 范围 | 本次边界与剩余责任 |
| --- | --- |
| AC006、008、009、052 | 本段读取技术依据、日期约束、估价与份额。按 AC009 的无政策分支，原估价按币种及计价单位分列，缺估价不补零，不计算服务端合计。真实技术依据复查及送审拦截留乙，商业与转单校验留丁。 |
| AC007、010–011、013–018、036、039–040、042、047、053–054 | 乙段实现修订、准确快照、审批决定与撤回分轴、连续回执、原结果及当前授权。甲段只观察当前修订，未验证审批提交、审批人资格、决定真实性或写入 CAS。 |
| AC005、012、019–024、043、049、051、057 | 丙段接续拆合预览、跨头锁与 CAS、谱系、撤销和继续保护。甲段只读当前分配。 |
| AC025–035、037–038、045、048–050、055–056 | 丁段接续商业和技术解析、冻结与创建键、PR/RFQ 争量、真正的 PO、P→E 同提交、处置、跨租户恢复及未明不换键。乙丙丁各自保留自己的写者、原件恢复和越权反验。 |
| 其余来源、连续场景及 R1 | [WP07-01 出口表](../WP07-01/DELIVERY.md) 的 AC001–005、041、044、046 和 N01–N10 归属不变。N01 权威版本到审批转单留乙丁，N08 时间线留丙，RFQ 来源状态适配留丁，CP22 真实计划调用方仍归 WP06-11。PO 交接见 [WP07-04](../WP07-04/DELIVERY.md)。 |
| WP14-04 | 真实采购来料、检验入库与供给更新链。 |
| WP14-06 | 财务原义务、退货纠正和关账链。 |
| WP14-08 | 跨域撤权、结果未明、迟到及恢复。 |
| WP14-09 | PostgreSQL 存量来源证据、旧写者切换与兼容回退演练。 |

### 甲段验证

本机证据根目录为 `D:/CP6-test-artifacts/WP07-02/a-20261229T234717Z/`。构建和测试均由 heavy-guard 分步执行。十项目清单见 `release.slnx`，使用 .NET 10.0.404、PostgreSQL 18.6、Node 20.19.0。后端按 `run-cp6-tests.py --no-build --jobs 1 --configuration Release --timeout-seconds 900 --ports 55850-55879` 运行，各次精确过滤条件及结果见对应 partitions.json、summary.json 和 TRX。测试时 HEAD 为开工基线，含本卡工作区修改，提交后的源码清单和工作流核对见本机回执。

| 验证 | 结果及证据 |
| --- | --- |
| 红态 | `red/results/p001.trx` 一条新增用例因缺少送审前只读投影失败。 `ui-red.log` 五条新场景缺展示或重取，旧链接对照通过。 |
| 最终构建 | `build-final.log` 十项目均为 Release，/m:2、0 错误、314 条警告，未见本卡文件警告。 |
| PostgreSQL 新用例 | `final/results/p001.trx` 的 WP07_02a_current_revision_accounts_for_whole_leaves_and_hides_unreadable_requests 通过，1/1、无跳过。复算 SHA-256 为 `9f33a96ddd5a2bd4324ca890c91a6dcc8d26f9113f68bab2789329eba80d8cba`。隔离库建单、读取、真实 PR 占用和执行绑定、当前权限查询、授权撤组和原件行版本均实测。 |
| 业务断言 | 100 分为已转 40、保护 10、空闲 50。未明不补零。两头重复指向同一叶时双方均未知。保留历史分配时只计当前修订。大写 UUID 可识别。CNY、USD、不同计价单位与缺失估价分开。技术、交期、供应、登记和审批缺口分别呈现。旧申请仍由旧服务读取。 |
| 读权断言 | 每次以独立控制器上下文比较 404 和完整序列化正文。随机不存在、跨租户、其他法人、部门不符、无可读基地、字段隐藏、菜单停用、动作撤销和撤组均同体。普通组成员在读事务前 SET ROLE，读取人工和计划两类对象，撤组后无模式 USAGE 及表 SELECT。 |
| 后端回归复用 | `green/results/p001.trx` 的 PurControllers_AreDiscovered 及 `green/results/p002.trx` 的 WP07_01_Manual_authority_creates_one_draft_with_all_obligations_and_rechecks_disclosure、WP07_01_plan_original_queries_require_current_site_and_department_for_both_keys 均通过。后续只修正新探针和新投影下冲突分配的原因分类，未变更上述三条的输入。该次新探针失败另列，不把整次运行记为通过。 |
| 页面 | `ui-fixed.log` 新组件用例 7/7。 `ui-green.log` 中原 PrApproval 和 PrSourceForm 两文件共 11 条通过，后续只修新组件的占位符与说明，不重跑无关输入。 `types.time` 和 `types.log` 记录 vue-tsc --build 退出 0。 |
| 浏览器 | `build-browser.log` 构建实际 PrReadiness 组件，`browser.log` 记录 gstack 在 55898–55899 上核对首版、刷新换版和撤权。截图为 `ui/first.png`、`ui/changed.png`、`ui/hidden.png`。浏览器只测该组件，模拟 HTTP、身份与权限。Vitest 挂载真实 PrView 父页与 PrReadiness 组件，模拟网络和路由，用桩替代 PrSourceForm 与 ApprovalPanel。 |

**失败与修正记录。** `build-red.log` 的空 JSON 花括号误作插值，改为参数化后 `build-red2.log` 通过。新用例三次夹具修正依次为补齐 NativeGrant 和 PrRevision、撤组后改按目录 OID 探测权限、模拟另一头用未被历史占用的修订 3。原失败分别见 `green/results/p002.trx`、`fixture/results/p001.trx`、`acl/results/p001.trx`。最终保留数据库约束，不改 PO 参加者。页面初验两条因显示字面量占位符失败，改为直接绑定版本和数量后通过。

**模拟与未测。** 使用 WP07-01 的固定主体和模拟计划参与者，批准头、后继修订、迟滞分配、跨租户样本、登记失效及订单标识均为隔离库造样。使用 PR 参加者写执行绑定，未创建真实 PO。未经过生产认证中间件、真实 OA、供应商或 PLM。未实测宿主 HTTP 缓存头、全量、实际部署或真实迁移。未推送、未操作 PR 或台账。本地候选仍待独立复核和远端采用。

## 乙一段 · 修订、送审资格和提交原件

基线 `eb9925ad349d4b6cf3c9f2290c48f1b014f65ba1` 已含甲段 #1589 和 7aac165a8 的修订。只服务有来源登记的申请。生产宿主未登记采购 OA 资格、决定、撤回或发送方。校验明确返回 `APPROVAL_SOURCE_MISSING`，有动作权但缺登记时新送审返回 503 `NOT_CONFIGURED`，不写提交、发件或批准。未登记动作按当前权限拒绝。隔离测试的审批人、期限、路由、技术现行性、来源现行性、采购政策及供应证明均为模拟。计划接入沿用隔离计划参加者。真实控制器、当前权限、PostgreSQL、OA 原文解析器、提交与发件原件走产品路径。未向 OA 投递，未注册全域业务类型，未生成采购订单。

### 入口权限与锁

以下每条人工路径从宿主开始。所有列出的模式均要求 USAGE，读表需 SELECT，调用函数需 EXECUTE。未授予业务角色恢复管理权限。旧机间来源和人工建单继续使用甲段和 WP07-01 的权限清单。普通读取 `GET requests/{prId}`（不带 view）在此之外，业务版本大于 1 时还要 cp6_main_owner_v1.pr_changes 的 SELECT，用来取本版修订人和时间（PurchaseRequestSourceOwner.Queries.cs:230–233）。没有 operations 直接授权的只读组不会从 20270112100000 得到这项权限，须另行授予。未接审批来源时 `view=readiness` 不读该表，接入后也需要。

管理员须在启用的 `pur-pr` 菜单下逐项登记 `revise`、`history.read`、`approval.read`、`approval.submit`、`withdraw`、`approval.apply`，再按职责分别授权。六项均不由种子默认授予角色。页面修订需要读历史版和修订权，读取人工授权选项还要 `pur-pr:add`，送审需要同时具备审批读取和提交权。人工撤回和作废阻断轮共用 `withdraw`。人工读写与内部应用均保留 `pur-pr:query` 和对象范围门。

| 路径 | 必经顺序、角色与内层依赖 |
| --- | --- |
| 所有 Web 请求进入宿主 | Program.cs:3910–3911,3945，先由 PrivacyRestoreAdmissionMiddlewareV1 检查恢复标记。普通目标连接需 pg_catalog.pg_database、current_database()、shobj_description(oid,text)。有标记时另需 cp6_privacy_disposition_v1.restore_admission、inet_server_addr()、inet_server_port()，独立控制源另取 cp6_authentication_v1.acquire() → cp6_platform_admin_guard_v1.acquire() → root 行锁及 UPDATE(revision)，再读 cp6_scope_authorization_v1.environment、cp6_privacy_disposition_v1.restore_epoch、restore_outcomes。权限不足或不匹配时在控制器前 503、no-store。各连接条件和持锁期见甲段表 15–17 行。 |
| 身份和当前权限 | Program.cs:1830,1244。当前 Web 单一主体、有效租户、登录会话及代理原人依甲段表 18–21 行。public.Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens、Sys_BrowserSessions，cp6_authentication_v1.access_sessions、session_evidence、interactions、identity_admission_revisions。进入 Owner 后读 public.Sys_Roles、Sys_UserRole、Sys_Dept、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm。启用菜单、动作交集、本人或部门范围、法人和基地、Request/Source/Result 披露权同时生效。结束前再核当前主体、有效期。非 Space 控制器，不写 Space_AuditEvent，不经过 cp6_space_gate_v1.job_inputs。 |
| 公共对象读门 | 以下业务表均在 cp6_main_owner_v1。Run 以 Serializable 开始。读取用 cp6_platform_admin_guard_v1.root FOR SHARE，需 UPDATE(revision)。写入改走认证 acquire 及内层平台门。读 pr_installations、调用 pr_access_for 对 pr_access 按法人和基地 FOR SHARE。先有 query 和可读范围，再由 pr_heads、pr_slots、pr_revisions 定位对象并校验范围和摘要。无权和缺对象同体 404。完整历史版在对象可读但缺字段时整体 403。写入额外核 can_draft 和 Request/Source 写权。 |
| GET requests/{prId}/revisions/{revision} | 公共门加 history.read，精确读 pr_revisions、pr_changes，核租户、环境、申请、修订号和摘要。返回原规范字节、前版、作者、当前控制版本及相对当前版的差异字段。 |
| GET requests/{prId}?view=readiness、validation、approval-context | 公共门。上下文另需 approval.read。读 pr_lines、pr_assignments、pr_shares、pr_roots、pr_claims、pr_outbox。pr_options_for 在 pr_manual_options 上按选项顺序 FOR SHARE，计划另由 pr_registry_for 对 pr_source_registry FOR SHARE。定义者函数不授调用者授权源写权。校验无写、无许可，供应证明缺失只在政策明确允许且没有建议供应商时改提示待寻源。 |
| GET commands/{commandId}?prId=…、POST requests/{prId}/commands/{commandId}/check | 公共门、当前本人及目标、pr_changes、operations 原文原结果。只读核对不取业务写锁，不发供应使用回执。未登记且当前可确定的阻断返回业务原因，无法完整预判写入时返回 UNDETERMINED。NOT_OBSERVED 不证明没有效果。旧 GET 不带 prId 仍走原创建查询。 |
| POST requests/{prId}/revisions | 写门、公共门、命令事务咨询锁、pr_changes / operations 查重、revise、选项和计划登记、按根 FOR UPDATE、按份额 FOR UPDATE、申请头 FOR UPDATE，随后整版、叶、控制、原件复查。需 UPDATE(root_id)、UPDATE(version)、头的业务版、控制版、状态、审批轮和指针列权限。新增 pr_revisions、pr_lines、pr_assignments，人工加行还写 pr_roots、pr_shares。pr_changes 记录原请求，头 CAS、operations 原结果和审计随外层提交。 |
| 人工新增或更新建议供应商 | 修订写门内从 Supplier 进入 BpUseParticipant.EnlistAsync，与修订共用同一连接和事务。逐项权限见下表。只读核对不调用伙伴使用参加者。 |
| POST requests/{prId}/submit | 写门和对象读门、命令锁与查重、approval.read 和独立的 approval.submit、登记、排序根、份额、头、整版、当前资格。写 pr_changes、pr_outbox、pr_submissions 和头 CAS，写 operations 的结果和审计，最后一次等待后以数据库统一时点再核期限和资格。无网络。原提交查询 Submission 经公共门和 approval.read 读 pr_submissions、pr_outbox、pr_revisions 并用 OA 解析器核对。 |
| 旧回调 | PurchaseRequestService.LoadCallbackTargetAsync 在 PostgreSQL 对来源号或申请标识读 pr_heads。命中登记申请时拒绝缺版旧决定 UNVERIFIED_LEGACY，不改状态。未命中沿用旧流程、旧表锁和实例关联。 |

#### 建议供应商的附加权限

依次核对 `PurchaseRequestSourceOwner.Commands.cs` 的 Supplier、`BpUseParticipant.cs:45–137`、`BpUseScopeGate.cs:16–84` 和 `BusinessPartnerWorkspaceV1.Use.cs:351–417`、`Store.cs:204–243`。下列模式均需 USAGE。每张取 FOR SHARE 的表除 SELECT 外还要至少一列 UPDATE，括号给出可用列。SHARE 表锁另需能取该锁的表级权限，例如表级 UPDATE。权限不足导致数据库拒绝时返回 503 `AUTHORITY_FENCE_UNAVAILABLE`，保留原编号查回或原文重试。普通组用例没有建议供应商，本表依据代码与 [伙伴门清单](../WP04-42/DELIVERY.md) 核对。

| 顺序与条件 | 表、函数与锁 |
| --- | --- |
| 切换与锁序 | pg_catalog.to_regclass、pg_backend_pid 需 EXECUTE，pg_catalog.pg_locks、main_bp.use_writer_scopes 需 SELECT。对估算、产品、报价、订单仅以 regclass 核锁序。cp6_platform_admin_guard_v1.root 取 FOR SHARE，需 UPDATE(revision)。 |
| 法人共享门 | 逐层 EXECUTE main_bp.lock_use_scope(uuid,text,boolean) → main_bp.use_scope_held(uuid,text,boolean) → main_bp.use_scope_key(uuid,text)。pg_catalog.pg_locks、pg_database 需 SELECT，current_database、pg_backend_pid、hashtextextended、pg_advisory_xact_lock_shared 需 EXECUTE。采购传 false，独占分支才用 pg_advisory_xact_lock。函数权限已从 PUBLIC 收回，见 20261120052000_BusinessPartnerUseV1.cs:19–48,163–166。 |
| 当前守卫与法人范围 | public."T_WebBusinessPartner" 需 SELECT 和 ROW SHARE 表锁。EXECUTE main_bp.use_guards_ready()，内层 SELECT pg_catalog.pg_trigger，EXECUTE current_setting、unnest、format、to_regclass。核 main_bp.guard_use_business_partner()、guard_use_scope_catalogue() 的触发器登记，不直接执行触发函数。main_bp.scopes、main_bp.use_writer_scopes 均需 SELECT，FOR SHARE 各需 UPDATE(legal_entity_key)。 |
| 原件、伙伴及角色依赖 | main_bp.use_receipts 需 SELECT、INSERT。main_bp.option_values 取 FOR SHARE，需 SELECT、UPDATE(code)。逐个角色读 public."T_WebBusinessPartner"、main_bp.heads、main_bp.profile_revisions、main_bp.relations、main_bp.bases 和 public."M_Base"，均需 SELECT。M_Base 另取 FOR SHARE，需 UPDATE("BaseCd")，使用 rtrim。采购不带账户映射。 |
| 有财务上下文及财务引用时 | 另核伙伴 query、finance-reference-read、字段与原人权限及提交前复验。BusinessPartnerFinanceReferenceReader.cs:75–170,351–382 读取 cp6_fin_mfg_v1.ledgers、members、contexts，伙伴身份 cp6_business_partner_identity_v1.heads、versions，适用时读 cp6_fin_gl_v1.roots。旧财务路径另读 public."T_WebBusinessPartner"、public."Fin_BankAccount"、cp6_bp_finance_ref_v1.scopes、links、versions、frontiers、guards，这七张表和上述三张账簿范围表取 SHARE NOWAIT。旧银行需 EXECUTE cp6_bp_finance_ref_v1.bank_proof(jsonb,uuid) → bank_material(jsonb)，内层用 encode、sha256、convert_to、jsonb_build_array。伙伴身份核对需 EXECUTE cp6_business_partner_identity_v1.payload(jsonb)（已从 PUBLIC 收回，内层用 jsonb_build_object），并对 cp6_business_partner_identity_v1.heads、versions 取 SHARE 表锁。操作人的伙伴数据范围为本部门、本部门及下级或自定义部门时，另需 cp6_operations_owner_v1.department_mappings 的 SELECT。 |
| 供应商付款银行来自正式银行主数据时 | 在上一行之外，GlAccountWorkflowOwnerV1.BankMapping 要求当前操作人有财务银行资料的查看动作及对应内容、字段披露权，缺权答 NOT_AUTHORIZED。账套共享门读 pg_catalog.pg_locks 并调用 pg_try_advisory_xact_lock_shared、hashtextextended。cp6_fin_gl_v1 需 roots、books、segments、versions、timelines、bank_proofs、bank_revocations、bank_formats、bank_secrets 的 SELECT，以及 lock_bank_file(uuid,uuid) 的 EXECUTE（已从 PUBLIC 收回）。cp6_file_content_v1 需 contents、heads、events、dispositions 的 SELECT。核对供应商与收款方另读 main_bp.base_grants，需 SELECT，并要求伙伴 profile-query 动作及伙伴基本字段、角色、关系的读取权。数据库权限缺项答 503，缺 contents 或 heads 的读权时原因码为 OWNER_PARTICIPANT_UNPROVEN，其余为 AUTHORITY_FENCE_UNAVAILABLE，重试不会成功。依据 GlAccountWorkflowOwnerV1.BankDisclosure.cs:47–79、.BankSources.cs、.SupplierBank.cs，GlAccountWorkflowStoreV1.cs，GlAccountScopeGateV1.cs:28–32，20261130103000_SupplierBeneficiaryBank.cs:75。这条路径未用普通角色实跑。 |

前滚 20270112100000 只从 pr_slots、operations、pr_heads、pr_revisions 的直接授权交集授予变更原件权限，提交还需 pr_outbox 对应授权。无 PUBLIC 或成员展开授权。pr_changes 和 pr_submissions 的 UPDATE、DELETE、TRUNCATE 使用原 cp6_main_owner_v1.immutable() 语句级触发器，身份目录按对象登记。没有放宽未知对象检查。单一活动轮由每张申请唯一头上的状态和 last_submission 指向。原件按申请、轮次、命令和发件号防重，下一轮保留 replaces。乙二须共用控制版本和绑定入口，审批收件或状态文本不能代替生效事实。

### 乙一返工的来源和独立审批规则

1. 修订沿用原申请日期、申请人和部门。当前操作人须通过现有对象范围、字段、修订动作及 can_draft 检查。新增人工行用操作人当前授权和业务日写入新根的 source_portion，人工或计划申请均不改原单头。计划行仍不能放宽交期。
2. 先核原件、份额和登记。人工份额以原 authorizationRef 的政策编号和版本、冻结的 conversionEvidenceRef 查登记。政策编号不同不查对方政策，原选项不披露时也返回 SOURCE_VERIFICATION_RESTRICTED。只有同一政策才可用 pr_options_for(uuid,uuid,text) 按原版本复查，缺失或 BLOCKED 阻断，STALE 仅能证明原换算登记。原份额、原版本及原正文不变。
3. 当前物料、单位、用途与技术依据必须相符，估价和建议供应商要在同一有效选项中。修订按改后内容核对。同版 KEEP 保留失效估价时允许保存，查阅和送审校验标明“估价已失效，送审前要换”，送审阻断。计划原估价沿用计划登记，人工替换后也核现行选项。换版必须通过现行条件，条件不符分别报 SOURCE_POLICY_MISMATCH、ESTIMATE_STALE 或 SUPPLIER_STALE。
4. 接入审批来源且当前版本高于 1 时，按租户、申请和当前版读取 pr_changes 的 REVISE 主体，需 SELECT。未接入审批来源时普通只读组仍可查看修订后的申请，无需变更原件读权。审批人排除建单人、提交人、申请人和本版修订人，资格核验与 OA separationSubjectIds 共用同一集合。非空申请人无法解析为非零系统用户编号时返回 REQUESTER_ID_UNRESOLVED。pr_submissions.eligibility 的 request.reviewedPolicy 记录实际复核的来源政策，和 OA 审批政策分开。原份额与现行政策版本不同时，审批原文 snapshot.immutableEvidenceRefs 在修订引用后追加复核政策，读原件与资格证据逐项核对。

### 页面和查回

| 比对项 | 处理 | 缺字段处理 |
| --- | --- | --- |
| 查看与编辑 | 当前身份、代次、申请、版号、当前控制版本。历史版按完整规范原文与 SHA-256 校对后才进入编辑区。 | 缺必需字段、无效引用、错主体不采用。 |
| 提交前 | 取浏览器锁，重读该身份和申请存档，修订重读全版，送审重读校验与上下文。校验 checkedAt、上下文 asOf 是观察时刻，重取时允许变化。 | 存储、锁、查询各自提示。未通过不发命令。 |
| 首答与查回 | 同一个 matchesResult 校对原命令全文、目标、原号、效果、版号、轮次、结果种类和查询地址。换申请、权限、身份或卸载作废旧请求，按身份和申请保留未决。 | 对必填两侧执行自有字段、非空、格式检查。显式可空字段依合同处理。错轮、原文异体、返回未知都保留原号。 |
| 未观察到 | matchesMissing 核原编号、查询地址、无效果观察、记录时间和空资源，matchesCheck 核目标、原号、整份正文和 UNDETERMINED。两处均需 provesNoEffect 为 false。 | 任一必需字段缺失、异体或应为空的资源不为 null 时不采信。404 不能证明没有登记。 |

修订入口包括备注、日期及约束、授权估价及建议、人工新增。取消编辑、查看其他版、切换单据、权限变化和重新校验统一撤下旧编辑内容。发送前才生成新编号，先同步持久化，再 POST。首次明确拒绝保留填写内容，改稿重发生成新号。跨页签存档变化作废在途请求，退出登录时 newEpoch 清理本次身份的采购申请存档。

未决不自动重发。查回无需页面锁，改写存档、清除、重试和结束需要锁。明确回滚、AUTHORITY_FENCE_UNAVAILABLE 或双重查回未观察到登记时，允许原编号原文重试，刷新后仍可用。重发前先把存档改回结果未明，在途刷新只能查回。重试被明确拒绝或版本已前进时，本人可在查回后选择再次核实并结束。结束时再次查原号、核对原文和当前条件，清除前最后查一次原号。已登记则采用原结果，查询失败保留原号。同版修订恢复填写内容，版本过期提示刷新。迟到请求仍受原号防重和版本控制。

### 余项与后继

| 接续阶段 | 乙一复核余项 |
| --- | --- |
| 乙二 | F6 审批快照的 262144 字节上限目前只在提交时核对，校验可能显示可送审。乙二应在校验时提前提示，确需拆分的单据交丙段。F8 建单答复仍给固定 rowVersion，页面先重读当前版再修订，直接复用建单值可能返回 412，乙二接入时统一。 |
| 乙二 | 独立审批人口径（主总控 2026-12-30 裁定）。乙一只排除当前版的修订人。乙二启用前改为排除上次批准应用之后所有版本的修订人，从未批准过的从建单起算，避免有人审批含自己改动的内容。生产未启用前不影响使用。 |
| 乙二 | F9 修订和提交 POST 在对象存在但字段不可读时可能返回 403，缺对象返回 404，沿用普通读取差异，待统一披露口径。F10 OperLogFilter 对 POST 尝试写 public."Sys_OperLogs"，需 public 的 USAGE 和表 INSERT，失败不影响业务，不能代替 operations 的同事务审计。 |
| 丙 | F7 计划交期为 UNKNOWN 时该行不能编辑，也不能送审，需计划端更正或丙段提供取消路径。丙段同时接续超限申请的拆分、重组和来源保护。 |
| 丙 | 技术依据换版后，旧申请不能修订也不能送审，目前只能另建申请。丙段提供取消或按新技术依据重建的路径。 |

本段覆盖 AC006–011、013、040、052–054 的修订与提交分支。既有估价分币种、计价单位展示，不作为成交价。AC054 的真实拆分新版交丙联验。乙二负责 AC014–018、036、039、042、047 的决定、撤回、恢复和真实登记，丙、丁、R1 及其余原 AC 仍逐行按甲段出口表 37–41 行，真实 PO 缺参加者分支由丁承担。直接下游 WP14-04 接来料链，WP14-06 接财务处置，WP14-08 接撤权与未明恢复，WP14-09 接前滚存量与旧写者切换。不关闭整卡。

### 乙一验证与限制

证据根为 `D:/CP6-test-artifacts/WP07-02/b1-20261230T034000Z/`。十项目清单 release.slnx，步骤与精确参数见 step.ps1、各组 partitions.json 和 results。使用本机 PostgreSQL 18 隔离库，端口范围 55952–55999。每个重步骤独立经过 heavy-guard，后端单作业、Release、无构建、900 秒上限。按最后影响范围保留证据，不累加重复执行的用例。

| 证据 | 观察 |
| --- | --- |
| pg-red、ui-red | 原创建拒绝附加 policyLocator 后，新增检查分别失败于 Validation 未实现和详情缺校验按钮。 |
| pg-green/p001、pg-fk/p001 | 权限反射与旧审批 P0 共 16 项通过。第一次迁移暴露四列外键引用两列主键的 42830 错误。显式指定四列后身份目录 5 项通过，含未知对象拒绝。前两组的权限模板和目录输入在后续未变。 |
| pg-fk/p002、pg-link-red、pg-link/p001 | 初验 10 项通过。增补丢答探针复现 queryRef 缺少 prId，统一 ChangeQuery 后最终 14 项通过，未跳过。覆盖甲段 2 项、旧来源 4 项和乙一 8 项。包括两个不同主体争同一版本、错目标、非法用途、保护叶、授权人工加行、整笔重试、回包丢失、撤组、最终资格撤销回滚、暂存不可见和两轮字节绑定。 |
| ui-green、ui-replay | 四个组件文件 40 项通过。新增两项回放单独通过，仅选这两项，未把其余 20 个过滤项算作新通过。PrRevision.fixture.json 来自 pg-link-red 隔离建样的控制器序列化输出，字段改动逐项验证。未使用真实业务样本。 |
| pg-dispatch/p001 | 追加的隔离收件端用例通过。PrRevisionPostgreSqlTests.cs:491–末尾从 OA 收件控制器核对固定 POST 路由，第二条数据库连接只取已提交的发件原文，模拟两次投递中断，原键仍查回同一轮，提交和发件各一份。模拟处理器没有外部网络传输。 |
| build-dispatch、types-replay | 十项目 Release /m:2 最终编译通过，239 个警告、0 错误。新增样本及两个页面和测试的定向 vue-tsc --noEmit 退出 0。未运行整库类型检查。 |
| 未覆盖 | 无真实登录、实际 OA 登记和网络联验。普通角色从控制器前切换，认证中间件依代码核查。无生产发送任务、决定收件、撤回、真实拆合、商业资格或 PO 联验。没有执行真实库迁移、全量回归或浏览器端到端。 |

### 乙一返工 R1 验证

DEV-3 在 `codex/wp07-02y` 从候选 `77b6cd54cfb7781f2a466daaa3eadf39079504b5` 开始。证据根为 `D:/CP6-test-artifacts/WP07-02/y-20261230T061907Z/`。各步骤独立经 heavy-guard，命令和用时见 step.ps1、各步 args 与 steps.txt。后端 Release 十项目、/m:2，隔离 PostgreSQL 18 使用 55850–55899，单作业、无构建、每组上限 900 秒。

| 证据 | 结果 |
| --- | --- |
| pg-red/results/p001.trx、ui-red.log | 新增后端 5 项、组件 8 项均红。分别复现隔天或同事修订、失效估价、政策换版、申请人映射及断线、刷新、留稿、退出清理、提示问题。前端过滤未选中的用例不计通过。 |
| build-green.log、pg-green/results/p001.trx | 0 个编译错误。5 条 WP07_02y_ 和 9 条 WP07_02b1_ 全通过。双连接同号同文只提交一次，换版复核引用 v2 而份额保留 v1。含原版逐字节核对、驳回模拟、修改日期、计划加行、原选项 BLOCKED、其他政策、独立审批与原键恢复。 |
| pg-reader-red、build-reader-green.log、pg-reader-green | 自查追加普通只读组第二版探针，初验因无 pr_changes 读权失败。仅在有审批来源时查修订人。最终增量构建 76 个警告、0 错误，改动文件未见警告。新增只读组、隔天修订、同事修订、版本竞争和普通业务组共 5 项通过。其余输入未受读权条件影响，复用前组，去重共 15 项，无跳过。 |
| ui-green.log、types-green.time | PrReadiness 和 PrRevision 两个组件文件 41 项全通过，定向 vue-tsc --noEmit 退出 0。实测组件交互、原号与原文核对、重发在途重挂、拒绝留稿、结束前迟到结果、退出清理。HTTP、身份和浏览器锁为模拟，合法原件样本沿用乙一隔离库序列化。 |

业务日、目录选项、政策升级、驳回后状态和审批来源均为隔离建样。未接真实 OA、计划方、伙伴及财务系统，未做真实登录、浏览器端到端或全量回归。仅本地提交，未执行远程操作、真实库迁移或发布。权限清单按代码核对，仍待独立复核。

## 乙二 · 审批决定收件、应用、撤回与原链恢复

DEV-2 从 Main `0aae39ed90aa7d93b3d362037b9eddb1e9a97b42` 接续。甲 #1589、乙一 #1594 已采用。本段只处理已登记来源的申请。OA 审批与采购应用分别展示，批准只授权一个申请版本。不会创建 PO、改变来源数量或占用份额。没有为生产登记 PR 审批来源、业务路由、任务、发送进程或放行角色。生产缺来源时校验拒绝送审，机间请求拒绝受理。历史、审批读视图和命令原件仍按当前披露权开放。

宿主目前没有提供 OA 的 `subject-view` 和 `my-task` 接口。接入真实来源时，决定收件、原事件查询、回执链查询和应用结果查询四条机间入口须一起确定机间身份、租户上下文及授权边界。Program.cs:3910–3914、3942–3946 依次执行恢复准入、认证、租户中间件、CSRF 等检查和授权。隐藏路由的 AllowAnonymous 不会自动建立可信租户，也不跳过 CSRF。未满足宿主要求的 POST 可先收到 403。下表中缺登记的 503 仅指已到达采购域的请求。

### 原件及事务顺序

1. 乙一的 Binding 生成 MainProcurement / PUR_PR / PURCHASE_REQUEST_APPROVAL、pr-approval:{PR}:{revision} 和 AUTHORIZE_PR_REVISION。对照原修订字节、摘要、提交、上一轮、轮次、发件号和政策。校验提前报告 262144 字节限制。建单回复改用绑定租户、申请与控制版本的八字节值。送审和批准应用均排除建单人、提交人、申请人及上次批准应用后的历次修订人。无法确认实际办理人的批准保留阻断原因。
2. 收件事务 I 独立于应用。先验证机器登记、原 OA 事件、准确提交，再按事件及提交轮次串行。Inbox 保存规范字节，事件同文查回，异文、换决定或换实例隔离。流以租户、实例、主体版和应用单元唯一，事件按序号、收件时点和编号排序，只有从 1 起的连续段可用。收件时点只用于同序号排序。RecoverPredecessor 只取第一个缺失的准确前驱，经独立事务重新收件。读回后重新计算连续位置。
3. 应用事务 A 拒绝外层事务和未提交输入。核可信收件、申请、提交、轮次、版本与应用授权。只有批准复核当前资格、政策、技术、估价和来源量。采购政策编号和送审版本取自原件 eligibility.request.reviewedPolicy。按原送审人、租户、申请法人和基地核对该编号的现行版本，应用人的范围和有效期单独核验。版本不同记 BLOCKED / POLICY_CHANGED，即使新旧条款相同也须作废本轮、退回修订。查不到同编号的有效授权行或版本为空白记 BLOCKED / SOURCE_VERIFICATION_RESTRICTED。两者均不推进申请头，不按新版自动放行。版本一致后照常复核，OA 审批政策和隔离名单仍单独比较。驳回直接进入 REJECTED，回执记录实际办理人或系统执行引用。命中送审隔离名单或无独立人工办理人时标记 REJECTED_NOT_INDEPENDENT，审计保留完整办理事实、应用主体和 nonIndependent。控制行 CAS、原结果和审计、回执、发件同笔。链按前一编号、版本、摘要及 BLOCKED 状态绑定，逐项对照 Outbox 与 operations。相同阻断不重复写。错轮错版留 STALE，不改当前头。批准有按申请和修订过滤的唯一约束。
4. 原送审人以 commandId、reason、同名幂等头和单一强 If-Match 撤回。核原提交与当前 OA 上下文，已收到决定或已应用答 409。本地先提交时记录撤回意图、前后版本、OA 版本、原撤回事实及命令、Outbox、审计和原结果。撤回中禁止新轮。OA 已终结时即使回送答 409，也等待原链决定，不靠运输状态改业务头。应用同轮批准或驳回时确认本地撤回原件和前后版本，记 STALE / WITHDRAWAL_WON，同笔进入 DRAFT / WITHDRAWN。OA 撤回终态仍逐项核对理由和撤回人后生效。收件与应用各自提交，收口不要求采购员另办一次操作。
5. 已收到本轮批准且末项为 BLOCKED 时，有权的采购员可 POST void-round。请求含 commandId、reason 和 blockedReceiptId，同时核幂等头与强 If-Match。作废与恢复应用争用同一流锁和控制版本。作废胜出时保留决定和原 BLOCKED 回执，追加 STALE / ROUND_VOIDED，申请转 DRAFT / STALE。重放只取终态，新轮以 replacesSubmissionId 指向原轮。即使申请版本未变，阻断回执换号也要重新确认。
6. 原有 P0 未登记目标仍走原判断。来源单号或按值相等的申请标识命中时，旧回调记录 UNVERIFIED_LEGACY 并拒绝关联，不能授予审批权。隔离记录随调用方事务，外层回滚时不会自行提交。当前送审轮等待决定时优先显示 PENDING。

### 逐入口权限、锁和依赖

所有列出的模式需 USAGE，含 pg_catalog。表默认 SELECT，额外写权与 EXECUTE 单列。甲段和乙一的恢复、登录、数据范围及建议供应商明细表仍适用。各事务在 PostgreSQL Serializable 中执行，禁止锁内联网。

| 入口和角色 | 按实际调用顺序需要的权限 |
| --- | --- |
| 全部 HTTP 入口，包括隐藏机间路由 | Program.cs:3910–3911,3945 在认证前走 PrivacyRestoreAdmissionMiddlewareV1。普通目标库需 pg_catalog.pg_database、current_database()、shobj_description(oid,text)。有标记时另需目标 cp6_privacy_disposition_v1.restore_admission 和 inet_server_addr()、inet_server_port()。独立控制源复查数据库身份，EXECUTE cp6_authentication_v1.acquire() → cp6_platform_admin_guard_v1.acquire()，平台 root 需 SELECT、UPDATE(revision)，读 cp6_scope_authorization_v1.environment、cp6_privacy_disposition_v1.restore_epoch、restore_outcomes。只给恢复连接这些专用权限。核验失败在业务入口前答 503、no-store。 |
| 人工请求、应用执行主体 | 登录和有效会话按甲段表。public.Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens、Sys_BrowserSessions，cp6_authentication_v1.access_sessions、session_evidence、interactions。当前权限使用 identity_admission_revisions 及 public.Sys_Roles、Sys_UserRole、Sys_Dept、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm，代理另验原人。非 Space，无 Space_AuditEvent、cp6_cp936_length_v1 或 job_inputs。Program.cs:38–47 的 OperLogFilter 对 POST 尝试 INSERT public."Sys_OperLogs"，不能替代 operations 同事务审计。 |
| 人工共用门 | 读入口对 cp6_platform_admin_guard_v1.root FOR SHARE，需 UPDATE(revision)。写入口 EXECUTE 两层 acquire。随后读 cp6_main_owner_v1.pr_installations、当前角色菜单动作和字段，EXECUTE pr_access_for(uuid,uuid) 由定义者对 pr_access 排序 FOR SHARE。query、启用范围、Request/Source/Result 读权齐备才可读。读 pr_heads、pr_slots、pr_revisions、控制版本并校验环境、租户、法人、基地和部门。写另核动作和字段。结束复核当前人及最早有效期。下列 pr_ 表、operations 和 immutable() 均在 cp6_main_owner_v1。 |
| 建单、修订、校验与送审 | 沿用乙一逐入口表。校验与送审在有审批来源且版本高于 1 时读 pr_changes 与 pr_application_receipts 确定应排除的修订人。建单版本计算不额外取锁。上下文需 approval.read，活动轮读 pr_submissions、pr_revisions、pr_outbox 核验原提交。修订和提交的无读权 POST 均按对象不存在同体隐藏。完整版本的字段例外仍为 403。 |
| GET approval-view、原命令 GET 和 POST check | 人工读门。视图另需 approval.read，读 pr_submissions、pr_outbox、pr_approval_quarantine、pr_decision_streams、pr_decision_inbox、pr_application_receipts、operations。按原号只读 pr_changes 和 operations，核本人和目标。撤回 check 还查当前读权、withdraw、原提交、控制状态、OA 观察和决定流。作废 check 以 blockedReceiptId 区分，复用作废的授权、原件、版本和回执判断。两者均不取写锁，不能证明迟到命令无效时只答 NOT_OBSERVED / UNDETERMINED。 |
| POST withdraw | 人工写门、对象和 approval.read、命令咨询锁、pr_changes 和 operations 防重、withdraw、can_draft、Request/Source 写权。核 pr_submissions、pr_outbox、pr_revisions 及发起人和 OA 版本。按 pr_assignments 对应的根、份额、头排序 FOR UPDATE，分别需 pr_roots.UPDATE(root_id)、pr_shares.UPDATE(version) 和 pr_heads.UPDATE(control_version,approval)。核决定流，CAS 后 INSERT pr_changes、pr_outbox、pr_withdrawals、operations。最后一批复核 OA 上下文和期限。 |
| 机间 POST approval-results/v2 与按事件 GET | 认证前共用门之后仅信 IPrWorkflowSource 对当前调用、操作、租户、环境、主体及受众的登记，不按浏览器会话、请求声明或旧回调赋权。未注册答 503，登记不匹配答 403。写先取两层 acquire，读用平台 root FOR SHARE。再读 pr_installations，I 读原提交及发件、修订，调用 OA 原解析器核生产者原字节。pg_advisory_xact_lock、hashtextextended 按事件和轮次取锁，读流及 Inbox，INSERT pr_decision_streams、pr_decision_inbox 或 pr_approval_quarantine。事件查询只按登记申请查 Inbox、流及已提交回执。结束重核登记和数据库时间。 |
| 内部 ApplyDecision | 无面向用户的决定 POST。写门、登记的 APPLY 主体及 CanApply、query、对象范围和 Request/Source/Result 读权、approval.apply、Request/Source 写权。无需 approval.read、approval.submit、can_draft 或与送审人相同的政策。读 Inbox、pr_submissions、pr_outbox、pr_revisions。本轮有权批准时以原送审人调用既有 pr_access_for(uuid,uuid)，由定义者按法人和基地排序对 pr_access 取 FOR SHARE。只取匹配范围、冻结编号且查询时未过期的版本。版本一致才 EXECUTE pr_options_for(uuid,uuid,text) → pr_manual_options FOR SHARE，计划另 EXECUTE pr_registry_for(uuid,jsonb) → pr_source_registry FOR SHARE。按流取咨询锁，按撤回同序取根、份额和头，另需头 UPDATE(document_state)。核流、Inbox、回执、原结果。撤回读 pr_withdrawals，批准复核另读行、分配、根、份额、pr_claims、pr_changes。INSERT operations、pr_outbox、pr_application_receipts。最后以数据库同一时点核当前主体、期限和适用的审批资格。 |
| POST void-round | 人工写门、当前对象读权、withdraw、can_draft、Request/Source 写权，不限原送审人。命令咨询锁后查 pr_changes 和 operations。核 pr_submissions、pr_outbox、pr_revisions、pr_decision_streams、pr_decision_inbox。按应用同序取流咨询锁及根、份额、头行锁，列权限同撤回并需头 UPDATE(document_state)。核 pr_application_receipts 和原结果，CAS 后 INSERT operations、pr_outbox、pr_application_receipts、pr_changes。同一事务复核当前主体和授权期限。无需向 OA 发新决定。 |
| 机间 GET receipts / result、回送 | 机间读门、流和 Inbox、pr_application_receipts、pr_outbox、operations。页游标绑定主体、范围、流、起点、快照上限和时限。RELAY 另读 pr_withdrawals。读取完成后按固定 /internal/oa/app/v2/application-receipts 或 /internal/oa/app/v2/submissions/{id}/withdraw 回送。无用户指定地址。接收端 OA 自有权限不授给采购角色。 |
| 旧回调、迁移和内部函数 | 旧入口只在来源候选上查 pr_heads，登记命中才 INSERT pr_approval_quarantine。前滚 20270115100000 按 pg_class.relacl、aclexplode 和 pg_roles 取 pr_submissions、pr_changes、operations、pr_outbox 的相同直接授权交集。五张新表从 PUBLIC 收回，语句级不可变触发器执行已有 immutable()，无内层业务表读取。内置 sha256、convert_from、decode、JSON 提取、聚合、clock_timestamp、pg_current_xact_id_if_assigned、咨询锁及类型转换用 pg_catalog 默认权限。新增登记未放宽未知触发器拒绝。 |

### 页面和原号核对

| 返回 | 双侧核对 | 缺字段处理 |
| --- | --- | --- |
| 申请上下文、审批视图 | 当前身份、申请、版本、控制值、完整摘要、政策 owner/id/version/digest、轮次、引用和状态组合。取页面锁后再读，只有观察时刻 asOf 可变化。 | 标识按值比较，必需项须为自有字段且格式有效。缺失不启用操作，不将未知当作未提交。 |
| OA SubjectView 与 my-task | 固定主体、整份政策、实例和提交轮，当前任务全文、任务和实例双版本。决定只发 OA 原任务入口。 | 未提供本人任务、错版本、任一读取失败均不显示决定按钮。未配置的生产路由不能由测试样本补足。 |
| 撤回、作废首答与查回 | 原键、整份输入、原强标签、申请、轮次、实例、结果、资源、查回地址和时间。作废还核当前阻断回执和专属结果 PR_ROUND_VOIDED。OA 投票原结果按原命令、任务和实例核对。 | 两边同缺或单边缺都拒绝。合法可空字段依合同。正文或 no-store 不符保留原编号。 |
| 退出、换身份、换单、版本变更、撤权、卸载、存档同步 | 作废旧请求，撤下旧内容。审批未决按身份和申请隔离。编辑理由只在发送时生成编号，存档后才 POST。只读查回无需锁，清除和重试需要锁。 | 存储不可用、无页面锁、查询失败分别提示。撤回原件缺失需继续核对，404 不证明未登记。 |

### 原验收出口

本段对应 AC014–018、036、039、042、047 及 AC040 缺来源分支。生产采用仍需真实 PR 业务登记、OA SubjectView 和当前任务、可信审批与撤回、外部技术权威以及收发运维联验。丙接 AC005、012、019–024、043、049、051、054、057、N08，丁接 AC025–035、037–038、040 的 PO 分支、045、048–050、055–056 和 N01 转换联验。其余保持甲段出口表及乙一的计划交期、技术换版、拆分待办。直接下游 WP14-04 来料链、WP14-06 财务处置、WP14-08 撤权与未明恢复、WP14-09 前滚存量和旧写者切换。未关闭整卡。

### 乙二实测和复用

证据根为 `D:/CP6-test-artifacts/WP07-02/b2-20261230T074924Z/`。每个重步骤经 heavy-guard 单独排队。Release 十项目 /m:2，PostgreSQL 18 隔离端口 55471–55479，测试 --no-build、--jobs 1，每组上限 900 秒。步骤、参数、时间和结果分别见 step.ps1、*.args、*.time 和每组 results。以下后端用例去重后 58 项，未跳过。

| 原件 | 结果及复用依据 |
| --- | --- |
| build-red、pg-red/p001、ui-red | 先复现建单控制版本固定、缺 Inbox 和详情没有审批入口。基线只运行新增用例。 |
| build-green、pg-green/p001、p002、p003 | 权限反射全类 6 项和身份目录两项通过。实际迁移、触发器清单和权限路由之后未改。业务 16 项通过 15，初始 160 行样本未触发快照上限。复用其中控制版本、提交未应用、隐藏对象及字段撤权 4 项，其余受影响项由后两组覆盖。 |
| build-final、pg-final/p001、p002 | 十项目 316 警告、0 错误。10 项旧审批 P0 及 29 项采购业务、前滚和 OA 原回执乱序测试均通过。隔离原文 160 行 246155 字节可送审，200 行 307675 字节拦截，见 p002.trx 的 readiness_rejects_large_snapshot_before_submission。普通组成员从控制器进入，先修订再送审、收件、应用，撤组后不可读，旧原件逐行摘要未变。对照 OA 的真实证据引用格式后，另核 PLM 通知未实施、错误实施版、错 Owner、实际审批人、来源变化、控制版本、撤回与迟到原轮、40001、提交后断线、回送 412。 |
| pg-evidence/p001 | 7 项通过。以更新后的 OA 证据格式再验同事务拒绝和双连接、补前驱、撤回原件与重放、未授权实际办理人、异文和旧回调、应用提交回包丢失。逐例汇总见 counts.ps1。 |
| UI 首轮 | ui-green 的 PrReadiness、PrRevision、PrSourceForm、PrApproval、PrDecision 五文件 82 项通过。PrDecision.fixture.json 取自 pg-green/p003 的 PR_B2_FIXTURE，是隔离库控制器序列化样本。types-green 定位到测试把撤回样本标成整个联合类型，改用 satisfies 保留精确分支。 |

隔离模拟项包括具名租户及操作者、OA 来源与当前权限、任务、技术变更及实施引用、外部网络和浏览器存储锁。决定、撤回、回执按现有 OA 解析器读写。回执 1、3、2 用采购原件和隔离接收端验证，另跑现有 OA 原生入站乱序用例，但没有把真实 OA 生产登记接入 PR。未运行真实登录、生产网络、真实库迁移、端到端浏览器或全量回归。无其他席位操作。

定向 vue-tsc --noEmit 在 types-final、types-vote-green 均退出 0。追加的 ui-vote-red 只选三项，结束前迟到登记和正确任务状态通过。模拟 OA 将同意请求回成驳回状态时，初验错误显示已登记。依 WfStatus.cs:16–23 核对任务状态，ui-vote-green 仅选受影响的两条均通过。组件合计去重 85 项，过滤项不计通过。OA 原生决定入口见 TaskDecisionController.cs:36–58、125–135、174–181，实际生产没有可供采购使用的 SubjectView、my-task 登记，本轮只模拟对应响应，缺供给时不显示可操作任务。

传输前驱补充说明：撤回首次使用固化的 OA 提交版本。若 OA 回 412，RelayApproval 在事务外只读原提交的 withdraw-context，再用本地登记、原实例、原操作、原政策、控制值逐一核实。仅匹配且有新版本时以原正文再送一次，仍有疑问保留发件。该分支增加对 pr_heads、pr_submissions、pr_revisions、pr_outbox 和 operations 的只读访问，不改撤回原文。PLM 变更通知存在时，只有准确同版通知和可核实的 PLM 实施回执才解除阻断。

### 乙二返工 R1 验证与复用

DEV-3 的 WP07-02w 从候选 `bdc4fdd51075a9cc10a9c5987de2f68fc3083185` 接续。证据根为 `D:/CP6-test-artifacts/WP07-02/w-20261230T103823Z/`。作废与撤回使用不同的命令原件和审计，因此仅在尚未合入的 20270115100000 的 pr_changes_kind_check 增加 VOID_ROUND。没有新增表、触发器、函数、授权或迁移。两项目录验证确认现有迁移及对象登记与新装库一致，目录文件无须改动。

| 证据 | 实测 |
| --- | --- |
| build-red、pg-red、ui-red | 14 个新增后端用例和 22 个新增组件用例先失败。组件过滤掉的 32 项不计。 |
| build-green、pg-green | 十项目 Release /m:2 构建成功。权限反射 6 项、身份目录 2 项、WP07_02b2_ 19 项及 WP07_02w_ 14 项通过。扩展的普通组前滚用例在第二轮收件时复用了第一轮模拟 OA 实例，按合同收到 409。 |
| build-forward、pg-forward | 只修正前滚用例的第二轮模拟实例号。十项目增量构建 239 个警告、0 错误，变更文件没有警告。单独复验该用例通过。前滚前后旧原件摘要一致，普通组从修订、送审、收件、阻断、作废走到再修订、再送及批准，撤组后失权。复用输入未变的前组 41 项，后端去重共 42 项通过，无跳过。 |
| ui-green、types-green | PrDecision、PrReadiness、PrRevision 三文件共 102 项通过，定向 vue-tsc --noEmit 退出 0。PrVoidRound.fixture.json 由隔离库控制器实测返回提取。核对在途重挂、原号重试、失效再查、锁内重读、换身份、退出清理、回执引用和字段缺失。 |

各步分别经 heavy-guard。PostgreSQL 18 使用 DEV-3 端口 55850–55899，--no-build、--jobs 1，单组限 900 秒。双连接验证作废和恢复批准仅一方生效，注入 40001 与提交后断线核原号恢复。三类驳回、四类阻断作废和两种撤回竞争均验至修订再送及原决定重放。仅有 query、approval.apply 和必要对象、字段权限的另一主体能应用批准和驳回。人员、政策、技术通知、OA 及回送端、浏览器 API 为隔离模拟，未联验真实登录、生产网络、实际业务来源或宿主机间授权，未运行全量回归或真实库迁移。

### 乙二返工 R2 · 采购政策现行版本

DEV-2 的 WP07-02x 从 `7f45bb27e43d2619c988540127c930a5d9b1846f` 接续，仅处理 W1。上一轮的政策升版用例变更了模拟 OA 的审批政策，未覆盖送审人的采购政策升版。本轮保留 v1 可用选项，直接变更隔离库 pr_access 的现行版本。证据根为 `D:/CP6-test-artifacts/WP07-02/x-20261230T130053Z/`。

| 证据 | 实测 |
| --- | --- |
| build-red.log、pg-red/results/p001.trx | 仅跑 6 条新用例。升版改单位、只升版号、同编号仅在其他基地或应用人名下可查、版本空白，均复现误记 APPLIED。现行版未变和升版后驳回两条对照通过。 |
| build-green.log、pg-green/results/p001.trx | 6 条 WP07_02x、13 条 WP07_02w 和 11 条 WP07_02b2 应用路径用例全部通过，无跳过。两次十项目 Release /m:2 构建均为 316 个警告、0 错误。各步单独经 heavy-guard，PostgreSQL 18 使用 55471–55479、--no-build、--jobs 1、单组限 900 秒。 |

升版阻断后重放同一回执，申请仍为 SUBMITTED，业务版本和控制值未变。作废后，若 v2 仅允许 BOX，原 EA 申请仍报 SOURCE_POLICY_MISMATCH。隔离样本补登记 v2 的可用 EA 选项后，修订再送成功，新轮引用 v2，原送审字节不变。只升版号也须另起一轮。驳回、撤回和作废不要求原采购政策仍为现行版。

现行版由原送审人在该租户、法人和基地的政策登记证明，不能从历史选项推断。未接入真实政策维护和 OA 服务，未验证生产授权行的维护与切换时序。未改迁移或页面，未跑页面及全量回归。作废后页面提示、同版再送与 OA 版本查询、超时驳回及撤权后查回仍按前次复核留待后续处理。原验收出口不变。

## 丙段 · 拆分合并、取消和来源账（含 DEV-3 返工 R1）

DEV-4 从 Main `aba658b36543105820b8e8cfeced9be968a4a1e4` 开工，已含乙二 #1600。只办理已登记来源的采购申请。拆合、取消和来源读各自登记，角色须另授。原建单、计划分配、OA 决定、旧审批回执、采购订单和旧 DTO 均不改写。本段不创建采购订单，不配置实际审批方、计划返还方和跨 Owner 无效果证明方。

### 验收和操作出路

|原验收|可办理的状态与结果|阻断时的出路和证据|
|---|---|---|
|005|旧缺料、工单沿原数据范围查历史。只有来源单号时不据此创建 Grant。|来源负责人补齐登记与批准原件再办。A1、A3 核旧合同、可见旧单和不可读子键。|
|019、022、049|DRAFT、REJECTED、APPROVED 且参与叶全为 F。经办人提交全部源头、行、目标和每份分配。预览留规范输入输出、主体、有效授权摘要、到期和控制，目标新号为空。|法人、站点、申请人和部门必须一致。物料、单位、用途、技术、估价、建议供应商、交期约束或日期不同则分行，期望日期也不例外。手工指定不兼容的同一目标行按字段路径更正。预览和确认按同一函数核对每个目标的 262144 字节上限。换算不能精确表示则调整分配。到期、换版、异体、已耗须分别查原号或重新预览。B1–B4、C1–C2。|
|020、021、024、051、054、057|确认按预览分配。父仅留历史。保留头增加修订转 DRAFT/STALE，新头 DRAFT/NOT_SUBMITTED，合并原头 SUPERSEDED_BY_MERGE/STALE。重启、丢回包、同号和原号查询均回同一目标映射。|新头按原根回读计划原件和现行登记，有权人重新送审。原轮仅供核对，旧批复不得替代新批准。N01 的第二次送审冻结版本 2，N08 的 MERGE-A、MERGE-B 原业务版本分别为 4、2。B1、B2、C3。|
|023、043 份额侧|每个根单独验证 A=F+P+E+U+R+B。父叶不再计入，复拆合并不新增根。来源不完整、权属重复或执行原件冲突时不返回虚假的零余额。|P/U/B 由原效果责任人核对。完整无效果且需求有效时只解除保护，另组必须用新意图。B 需要阻断前状态。C2、C3、D2、D3。|
|012、N05|有 E 直接 409，交 PO Owner 正式处置，不改原单。无 E 有 P/U/B 且未接入证明方时答 409，列出份额、占用编号及已知占用人，原保护和单据不变。提供方已接入且证明不足时才登记 202 待办。无占用人工来源由本 Owner 同笔确认返还。纯 CANCEL_LINE 走同一判定。|在申请上读取待办号、登记人、时间与责任方。仍有取消权和该申请读写权的同事可按同号接手，等采购执行、后台处理和来源占用三路证明及必要的返还确认。未产生释放或返还前可撤回待办，恢复原审批和单据状态。缺证明不释放。计划来源无接收确认时报告 SOURCE_RETURN_UNCONFIRMED。D1–D4。|
|审批在途、迟到、断线、换人|送审中先按乙二撤回或核实决定，阻断轮按原回执作废。已取消、已合并、已关闭只查历史。|普通原号由原人查回。已登记的取消待办可由有权同事接手，登记人和实际经办人分别留痕。登录切换清理旧身份的拆合及取消存档，服务端待办不随之删除。C4、D1、乙二回归。|

### 逐入口权限和事务

下表所有模式需 USAGE，读表需 SELECT，函数需 EXECUTE。未标模式的 pr_ 表、operations、immutable() 均属 cp6_main_owner_v1。普通读和原号核对不取业务写锁。服务在本机 PostgreSQL Serializable 外层事务中运行，拒绝嵌套业务提交。序列化失败从头重试，其他未知提交只按原编号查回。

|入口、角色|宿主、原件与锁序|
|---|---|
|所有 HTTP，认证前|Program.cs 的 PrivacyRestoreAdmissionMiddlewareV1 需要 pg_catalog.pg_database、current_database()、shobj_description(oid,text)。有恢复标记时另查 cp6_privacy_disposition_v1.restore_admission、inet_server_addr()、inet_server_port()。独立恢复连接调用 cp6_authentication_v1.acquire() → cp6_platform_admin_guard_v1.acquire()，在 root 上需 UPDATE(revision)，读取 cp6_scope_authorization_v1.environment、cp6_privacy_disposition_v1.restore_epoch、restore_outcomes。仅恢复身份持此附加权限。失败在域入口之前返回 503。|
|人工登录和公共读门|public.Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens、Sys_BrowserSessions，cp6_authentication_v1.access_sessions、session_evidence、interactions、identity_admission_revisions。读 public.Sys_Roles、Sys_UserRole、Sys_Dept、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm。写调用两层 acquire，读对平台 root 取 FOR SHARE，需 UPDATE(revision)。pr_installations 固定环境，pr_access_for 由定义者对 pr_access 按法人站点 FOR SHARE。query、菜单、部门、法人、站点和 Request/Source/Result 当前读权不可缺。核 pr_heads、pr_slots、pr_revisions，拆合新头另核 pr_movement_heads。末检当前人和最早期限。非 Space，不走 Space_AuditEvent、cp6_cp936_length_v1、job_inputs 或空间 fences。POST 宿主操作日志另需 INSERT public.Sys_OperLogs。|
|GET requests/by-number，合并经办人|按租户与完整单号精确查 pr_heads，要求 source.read、history.read、restructure、can_draft 和 Request/Source 写权。逐头复用 FrameFor 的普通读门，返回标识、单号和版本。无范围、未命中、不可见和撤权均同体 404。|
|GET requests/{prId} 及 readiness，取消经办人|已处于 CANCEL_PENDING 且有来源读、历史读、取消权、can_draft 和 Request/Source 写权才查 pr_cancel_work、pr_cancel_results、pr_changes。只返回待办元数据，其他读者仍可按原规则看申请。|
|GET source-ledger，来源读者|另需 source.read、history.read。按相关根展开全部责任申请并逐头复用读门。读 pr_assignments、pr_roots、pr_shares、pr_lineage_edges、pr_movement_heads、pr_returns、pr_claims、pr_outbox、pr_po_dispositions、cp6_po_v1.portions。核历史占用与处置另读 pr_cancel_work、pr_cancel_results、pr_changes，用 convert_from 和 jsonb_array_elements 核纯行取消的准确行。无权同体 404，证据不全的集合为 null。只按当前有效叶计量。|
|POST restructure/preview，经办人|来源读门加 restructure、can_draft、Request/Source 写权。不存在登记头时只对有原数据范围的旧单读 public.Pur_PurchaseRequest。读 pr_lines、当前根和来源账，pr_options_for、pr_registry_for 由定义者在 pr_manual_options、pr_source_registry 取 FOR SHARE，须有内层对应 UPDATE。审批来源可用时另读 pr_changes、pr_application_receipts。只 INSERT pr_previews、pr_preview_control。|
|POST restructure/confirm，经办人|先咨询锁 pg_advisory_xact_lock(hashtextextended(...)) 锁命令，核 pr_changes、operations 和本人。重验全部来源和预览。一次按排序去重的根、份额、头 FOR UPDATE，需 pr_roots.UPDATE(root_id)、pr_shares.UPDATE(version,state)、pr_heads.UPDATE(control_version,business_revision,approval,document_state)。首写条件 UPDATE pr_preview_control(consumed_by)，之后 INSERT pr_changes、pr_heads、pr_revisions、pr_lines、pr_shares、pr_assignments、pr_outbox、pr_movement_heads、pr_lineage_edges、operations。分号需 pr_numbers 的 SELECT、INSERT、UPDATE(last_number)。所有输出、原批准引用与审计同交。无控制流反向取锁。|
|POST cancel、纯 CANCEL_LINE，取消人|来源读门加 cancel、can_draft、Request/Source 写权。配置责任方时先在写事务外观察，再核原命令，按同序取根、份额、头锁，核当前 Claim、PO 份额、执行回执和处置。缺实际证明提供方时不模拟。读写 pr_cancel_work、pr_cancel_results、pr_returns 需 SELECT、INSERT。其余写 pr_heads、pr_shares、pr_revisions、pr_lines、pr_assignments、pr_changes、pr_outbox、pr_movement_heads、operations，列权限同确认。无真实转换组可锁，不向 PO 发取消。|
|POST cancel 的 RESUME、WITHDRAW 与 END|与取消相同的当前业务读写权。接手与撤回先读 pr_changes、pr_cancel_work 的登记原文，原命令锁后重新核对控制版本。续办沿原证明、根、份额、头顺序。撤回不请求外部证明，锁后复核 pr_cancel_results、pr_returns，条件更新 pr_heads 并增加控制版本。两路只允许一份 pr_cancel_results，写 pr_outbox、operations 留实际经办人。END 只封存本人未登记的取消稿，在原命令锁内写 pr_changes、pr_movement_heads、pr_outbox、operations，既有结果优先，不改份额或单据。|
|GET commands、POST check，原人或取消接手人|按申请和命令读 pr_changes、operations、pr_movement_heads、pr_cancel_work、pr_cancel_results，核本人和所有相关头。仅对有待办登记的取消原件，允许仍有上述取消权的同事核对。确认过的预览不再校验到期。未命中时核对按上面对应入口读取当前前提，绝不消费预览、分号或追加待办。NOT_OBSERVED 不证明未生效。|
|历史、送审和 OA 应用|原读门及原动作不变，沿乙二的提交、应用、撤回和作废锁序。新头无建单槽，按拆合记录查来源。有效叶排除 SUPERSEDED。技术、来源和现行政策按每条实际来源复核。审批应用先流再根、份额、头。旧决定不批准新修订。送审和应用通过 Assess 共用 ContentAuthors，沿 pr_lineage_edges 以前驱实际参与版本递归，核 pr_heads、pr_revisions、pr_changes、pr_movement_heads、pr_cancel_results 和 pr_application_receipts。各分支止于最近已应用的批准，未批准从建单起。并入建单、申请、提交、修订和拆合人员，后续原单的改动不倒灌。两处都核独立性，应用还要核冻结时的回避名单。|
|前滚与约束|Core 20270119100000，先查直接 ACL 交集，版本读者、纯成员和 PUBLIC 不直接获授原件。六张追加表的不可变触发器调用原 immutable()，无内层业务表。控制只授 consumed_by 更新。内置 clock_timestamp、JSON、聚合、array_position、类型转换和咨询锁按 pg_catalog 默认权限。精确触发器检查未扩宽，PO 白名单只针对 cp6_po_v1 及既有旧 PO 保护。|


|下一环节|另需权限和原件|
|---|---|
|授权责任与迁移边界|下列各身份由 Main 数据库管理员按业务 Owner 审核的读写组配置。20270119100000 对 pr_changes、pr_shares、pr_assignments、pr_outbox、operations 五表的直接共同 SELECT 或 INSERT 持有者分别授予七张新表的对应权限。仅 INSERT 交集另获 pr_preview_control.UPDATE(consumed_by)。直接同时持有 pr_heads、pr_slots、pr_shares、pr_assignments、pr_claims、pr_lines、pr_revisions、operations 八表 SELECT 的非内置组才由本次前滚补 cp6_pur_gr_v1.USAGE 与 committed_tuple(xid).EXECUTE。这个条件包含 pr_claims，不含 pr_roots。定义中排除对象所有者和超级用户，不按继承权限扩授。函数仅用 pg_current_xact_id_if_assigned、age、pg_xact_status，不读取业务表。|
|询价、订单、收货共同的 PR 历史读门|沿上表宿主、IAM、当前人员、字段、部门和站点门。每条 PR_OBSERVATION 均读 pr_installations、pr_heads、pr_slots、pr_revisions、pr_assignments、pr_lines、pr_shares、pr_roots。拆合新申请还须 SELECT pr_movement_heads，核第一版来源。单独的询价、订单、收货准入及发现读组若不在五表交集，由 Main 数据库管理员核准该组的 PR 历史披露范围后单独补授 pr_movement_heads 的 SELECT，不为取得此权限扩大命令原件读权。涉及已提交检查时另需上述函数与模式权限，八表交集以外由同一管理员按需单授。|
|询价经办与历史读取|询价原件、状态、关系和来源版本经 RFQ 自身读门，普通历史读经 pr_access_for 按原 PR 版和行定位，父份额已替代仍可读。新建和更改引用、选择、批准、保护均拒绝已替代份额。未选中的旧引用不参与新占用。|
|订单读取与随单参加者|沿 cp6_po_v1.orders、site_access、rates、events、tax_uses 和适用证据进入 ReadOrder → ReadGroup → RFQ 整图读门，再核共同的 PR 表和 pr_access_for。历史读无需重新批准或占用。P→E 保留随单事务，原保护 FOR SHARE OF c,s,h 对 pr_claims、pr_shares、pr_heads 需 UPDATE，执行另 INSERT pr_outbox。|
|收货准入|在收货外层 ReadCommitted 事务中，先锁订单、展开询价单据和组，再执行 pr_hold_receipt_head、pr_receipt_site_for(...,true)、pr_hold_receipt_grant。函数定义者对 pr_heads、pr_access、pr_shares 依次 FOR SHARE，需相应 SELECT、UPDATE 和 committed_tuple 执行权。调用者须有这三个函数的 EXECUTE、订单与询价披露读权和共同 PR 表的 SELECT。最终沿同图核已提交事实并以 pr_receipt_site_for(...,false) 复读。|
|收货发现|同一订单与询价图，站点经 pr_receipt_site_for(...,false) 读已提交 pr_access，调用者需 EXECUTE 及共同 PR 表读权与 committed_tuple，发现路径不取上述三道行锁，返回前复核各方权限。|
|计划 Claim、询价新占用|计划身份另需 pr_route_for、pr_credential_until，由定义者读 pr_planning_routes、crm_identity 服务登记，核原 PLAN 槽。核当前批准、份额版本、来源登记和技术，读 pr_claims、pr_outbox、pr_options_for、pr_registry_for，真实审批轮另读 pr_submissions、pr_decision_streams、pr_decision_inbox、pr_application_receipts、operations。要求 convert、can_claim 和 Source 写权，需 UPDATE pr_shares(state,version)、INSERT pr_claims，延迟触发器 pr_claim_deadline 调用 clock_timestamp。|

### 页面和恢复判定

PrView 保留原列表和详情入口，只有 sourcePrId 且无旧 prNo 时在 PrReadiness 内显示已登记操作。来源读和历史读同时开启才能看来源账，拆合与取消各自还需专权。拆分按份额填原单保留及新单数量，合并按其余申请单号或标识取原版，并逐行显示合入位置和分行原因。每次最多 500 张申请、500 条来源行。头部兼容后才可确认。页面现提供一次拆为两头及多单并到一个新头，后端可接受多个拆分目标。更多拆分可从新头继续。已取消行按纯行请求从修订接口办理，网页提供整单取消。审批作废、原轮查询与旧单仍沿原入口。

|比较对象|核对内容|缺字段处理|
|---|---|---|
|原始修订、拆合预览|原申请、租户与环境、版号、控制值、完整修订字节和摘要。预览核目标头、投影、逐根平衡、非执行许可、到期、摘要。|修订不完整不带入编辑区，预览不符不确认。|
|取消、拆合原命令|按身份和申请保存原号原文、源版本、目标键与身份。写前取页面锁后再读当前版，回包后原号复核。|主键或必需字段无自有属性、空值、非有限数、目标缺失均不清原号。|
|首答、原号查询和核对|确认后逐头核目标键、版本状态、申请号和标识，取消核本申请和版本。重入只查询，查到原结果才由只读 check 比对原文。|两边同时缺或单侧缺均拒绝。UNKNOWN、PENDING、NOT_OBSERVED 不当成功。|
|来源账|原申请、当前版、覆盖级别、各桶、叶身份、所属申请的标识、单号、版本，拆合前后头和原件引用。关联单不可读时整体隐藏。|缺证不补零，不能把 null 显示成空账。|

草稿变化入口为拆分、合并、取消、编辑数量、其他申请、原因和放弃。open、invalidate、clear 统一作废旧预览；仅在明确提交时生成新号。换单、版本或控制变化、换身份、撤权、卸载和标签页同步均作废在途响应。刷新、只读核对不依赖页面锁。存储、页面锁、查询不可用各自提示。按原号继续前须有明确重试入口。

|答复|首次办理|此前发送未明后再办|
|---|---|---|
|登记前 400、422，来源变化|清本次编号，按原因改稿|保留，查原号|
|409 异体、可能已登记|保留，查原号|保留，查原号|
|409 已执行|结束这次取消，交 PO 处置|保留原编号并查处置|
|503 TECHNICAL_RETRY|保留，同号同体重试|保留，同号同体重试|
|临时不可用、断线、权限变化|保留，恢复网络或权限再查|保留，恢复网络或权限再查|
|404|首次明确被拒绝，停止本次办理|保留，不证无效果|
|410 到期、412 换版|清新号，刷新后重预览|保留。本人选结束时，锁内两次未观察到登记，且原文核对确认失效才清除|
|202 待办或未知|保留。待办由服务端提供原号，有权人可续办或在无效果时撤回。未知只查|同左|
|取消稿未送达|原号未观察到时本人可选择结束，服务端按原号原文记录无效果，再查一致才清除|先查后封存，已有结果优先。断线保留，原号迟到只返回已登记结果|
|成功和完整无效果|比对原号结果后清除|比对原文和原号结果后清除|

### 余项和依赖边

直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13 及拆出的 WP02-13b、WP07-01、WP07-04、WP12-07、WP12-19 已交付。提供者以既有来源接入、当前权限、事务原件、OA 与采购单合同为准。丁段接 AC025–035、037–038、040 的 PO 侧、043 新组、045、048–050 的转换侧、055–056 和 N01 批准份额只转一次、重复投递不重转的真实联验。审批生产登记、真实 PO 和跨 Owner 屏障、计划返还确认及乙二未证运行门继续保留。没有在本段为实际生产注册放行实现。

|task-definitions.json 中依赖 WP07-02 的下游|后续验收|
|---|---|
|WP14-04|采购来料、供应商及质量链，含实际转换和到货。|
|WP14-06|财务原件、退货及正式处置。|
|WP14-08|跨域权限撤回、未明、迟到与恢复。|
|WP14-09|PostgreSQL 旧写者切换、存量迁移及回归。|


### 丙段上一轮隔离验证与复用记录

证据目录 `D:/CP6-test-artifacts/WP07-02/c-20261230T174752Z/`。各步命令、起止、锁和标准输出分别见同名 args、time、log 文件，数据库结果见组内 results/p001.trx。构建按 release.slnx 十项目 Release、/m:2、结束 shutdown。测试走 --no-build、--jobs 1，单组上限 900 秒，隔离 PostgreSQL 18 使用本席位端口 55952–55999。每步仅持一次 heavy-guard。未跑全量和线上环境。

|范围|最终采用的证据|结果或复用依据|
|---|---|---|
|前滚、旧合同、精确路由及读门|green-a、forward-acl、ledger-green、ledger-hidden|A1–A3 及路由。收紧 ACL 后重跑前滚和逐组权限。来源账追加历史引用后重跑普通角色及隐藏分支。|
|拆合与多头恢复|green-b|B1–B4。审批申请、份额和命令为真实服务，隔离审批和计划提供者。第二版批准后走真实询价保护并回滚，改回原审批号拒绝。重启以重新创建 Owner 验证，未重启生产服务器。|
|并发、精度、故障|green-c、ledger-green|C1–C4。双连接同号与异号、反序竞争、过期、换版、撤权、来源停用、二次拆合、40001 和未提交批准。只读账调整后再验 C3。|
|取消与待办|green-d、ledger-green、ledger-hidden|D1–D4。重验 D1–D3。D2 的 E60/U40 为隔离状态注入，不冒充真实 PO，缺原件返回 UNPROVEN。D3 的三路证明和接收人为测试替身，归还、解除和历史查询走真实 Owner。|
|目录及权限|directory-acl、reg-perm|两条 Core 身份目录检查、14 条采购权限和种子用例。最终收紧 ACL 后目录未扩大受信函数授权。|
|既有回归|reg-claim、reg-rfq-po、reg-PrReadiness-0、reg-PrDecision-0、reg-PrSourceRecovery-0、reg-PrRevision-0/4/8、reg-PrRevisionRenewal-0/4|各为 3、4、2、2、4、9、6 条。最后一次后端改动仅在 GET 来源账追加历史引用，其他业务路径、目录和权限无变，不重复运行。去重后以上共 62 条后端检查。|
|构建及失败记录|build-ledger-green，前序日志单独保留|最后十项目构建 0 错误。red、ui-red 是原基线缺表、路由和按钮。build-first 为测试中的同名 Manual 冲突，改用完整名称。catalog-gen 为环境外键缺目标列，修后 catalog-gen2 生成目录。red-staged 保存点内暂存批准被误认，修后 green-c 拒绝。reg-directory 提示内置组多得 EXECUTE，catalog-gen3 定位后改直授条件，directory-acl 复验。ledger-red 证明无效果收口的处置引用缺失，修后 ledger-green 通过。|

前滚权限调整只改变数据库角色授权，不修改服务行为。第一轮同组成功证据在服务或测试实质变化后由绿态记录取代，不叠加计数。真实生产的计划授权、OA 审批链、执行和后台联合屏障及真实 PO 正式处置均未在此环境联验。没有运行 GitHub Actions、部署、真实库迁移或发包。

页面使用已有隔离修订原件和模拟 HTTP 回包。第一次 ui-first 在四个文件通过 108 条；此后仅修改拆合与详情，ui-ledger-green 在 PrMovement.spec.ts 和 PrReadiness.spec.ts 通过 32 条，另两份未改的修订和审批用例复用首轮。ui-ledger-red 定向筛出原占用解除后页面漏显记录，1 条红态，其余 20 条被筛除，不计通过。修后显示历史占用和处置编号。types-green 的反例中 UUID 推断过窄，改为接口字符串声明。types-final、types-ledger 通过。browser-green 在本地 55997 端口隔离装载实际申请组件，使用 gstack 所带 Playwright 和临时 Chrome，1280 与 390 像素检查拆分输入、切换取消、清理原因、组件宽度及浏览器异常，截图见 movement-1280.png、movement-390.png。后续只新增账内历史占用编号，此分支以组件测试复验。浏览器未连接真实身份、服务端或业务库，未做生产端到端验收。

本次前滚只给直接持有既有业务原件的角色增量权限。目录先后验证中，reg-directory 暴露旧迁移为 pg_read_all_data 直授表读权的影响。最终按业务表和 operations 的直接共同权限过滤，排除内置角色。forward-acl 检查角色原件，directory-acl 对照目录和依赖。收紧权限后的服务算法、HTTP 合同和原业务角色未变化，green-b、green-c、green-d 中未涉及后续账页展示的通过项继续采用。账页补验在最后构建上执行，ledger-green 覆盖 A2、C3、D1、D3，ledger-hidden 覆盖 A3、D2。隔离组的真实批准、取消和执行模拟边界按上表认定。上一轮未接入时也登记待办的行为已由 R1 修正。现行规则见本段验收和操作出路表。

### 返工 R1 的操作与取证边界

本轮 DEV-3 从 `d76d7a422a7716569568ce573c7602952d06e289` 继续。改动不创建新的采购转换协议。沿用上轮未合并的前滚、既有不可变原件和身份目录，没有新增表、权限动作或迁移。证据根为 `D:/CP6-test-artifacts/WP07-02/d-20261230T214806Z/`。隔离 PostgreSQL 18 使用 55850–55896，独立浏览器端口 55897。每次构建和测试分别取重任务锁，十项目 Release 使用 /m:2，结束关闭编译服务，数据库测试 --no-build、--jobs 1、单组至多四条。

|问题|返工行为与验证|
|---|---|
|M1 历史和新效果|Q 即 RfqCommercialFlowPostgreSqlTests。Q 的 WP07_03_unselected_split_keeps_rfq_order_and_receipt_admission_readable 在真实询价组中加入未选中的另一申请。插入隔离订单头和版本，拆分后重读询价、订单披露、收货发现和准入，另建询价拒绝旧父。red-rfq 原先在旧询价 NOT_FOUND。订单头为隔离历史样本，真实建单和库存实收仍须按后续卡联验。|
|M2 批准、估价和占用|批准仍核原送审、决定、应用、来源、版本、技术和数量。现行价格或建议改变，已批准稿只提示；新版本送审仍要求有效选项。历史披露只取头与原份额，批量占用按申请一次读完整原件。U 即 PrMovementContinuityPostgreSqlTests。U 的 approved_price_change 分开验证供应商变化和价格变化。red-core 的旧逻辑因 ESTIMATE_STALE 拒绝。red-direct 在授权采购一张申请两份占用时测到两次整单核对。direct-final 使用 SQL 拦截器测到一次，同组实收与第二份失败回滚共 3 条通过。|
|M3 取消与原号|U 的 cancel_peer_resume、end_missing_cancel 和 PrRestructurePostgreSqlTests（T）的 D3 覆盖接手、撤回、无效果、证明到达竞争和迟到原请求。批准稿被占且无证明方时仍可按原保护转单。待办状态下服务端复用原文，撤回与证据办结在相同命令锁及控制版本下只产生一个结果。撤回不产生返还或释放引用。实际经办人写入结果和操作审计，原登记人仍能以原号核对。|
|M4、M5 合并及拒绝|U 的 requested_dates 和 multiple_materials 分别验证期望日期分行、两张各 30 行合到 30 行、两张各 110 行超限在预览拒绝。组件核对源份额到目标行，逐行显示分行依据。错误码走中文提示，冲突清单逐项列字段、占用人和编号。red-core 曾接受不同期望日期合行，red-probes 曾放行过大预览。|
|M6 关联导航|来源账列每份所在申请、原单与后继单，保留实际参与版本。T 的 A3 验按单号定位与隐藏，U 的 lineage_authors、requested_dates 验换人、多级拆合和合并原单的去向。按钮链接走 sourcePrId，原单只查历史。|
|M7 审批独立性|U 的 lineage_authors 经两次拆分，分别以建单人、修订人作审批候选，两次均拒。送审后再将实际办理人换成祖先修订人，应用被拒。无关人批准成功；批准后再拆，不把此次批准之前的祖先作者重复带入。|
|M8 权限|逐入口清单见上。green-perm 核 14 条采购权限及种子用例，green-directory 核目录和定义依赖两条。临时角色只在隔离库中使用，没有为生产办理人配置权限。|

本轮用自动化夹具建立隔离样本，审批来源、计划及三路取消证明仍为测试替身。上轮复用限定在未变输入，见同目录 c-20261230T174752Z 下的 reg-PrSourceRecovery-0 四条建单恢复、reg-claim 中旧来源建表及最小角色一条、reg-rfq-po 中模拟采购投影不可读时原组响应字节一条。它们检查原建单与计划接入、旧迁移和合成的无 PR 观察引用投影；这些分支的原始协议、投影和存储未改。其余上轮用例均按影响重验。没有运行全量回归、真实主体接入、生产数据迁移、外部 Actions 或部署。

#### R1 后端验证清单

按 TRX 的 Counters 和逐条 UnitTestResult 核对，成功组 75 次通过，按用例名去重为 69 条。本轮重验上轮 56 条，另有 13 条补验或扩展用例，复用的 6 条不计入实跑。每组测试名单见证据根 passed-tests.txt，同一项保留最后有效组名。

|范围|组名及通过数|适用输入|
|---|---|---|
|待办、调价与回避|green-core 4，green-d 4|U 的调价、接手、撤回竞争、结束原号和作者追溯，T 的 D1–D4。调价用例补充分开换供应商后按 chain-final 取证。|
|询价、来源、订单|green-rfq 3，green-claim 4|原询价权限、商业依据及同单其他申请，计划登记和保护、既有订单实收与处置。最终优化涉及的授权采购及历史原件读取分别用 direct-final、chain-final 补验。|
|拆合和读门|green-merge 4，green-a 5，green-c 4|多物料、期望日期、超限、回滚、单号、权限、重复、过期与暂存事实。green-a 含一条非数据库路由检查。|
|回归|reg-PrRevision-0 和 -4 各 4，reg-PrReadiness-0 为 2，reg-PrRevisionRenewal-0 和 -4 为 4、2，reg-history 4|修订与读取、当前估价、权限、送审和历史审批、前滚保护。|
|专项门|green-perm 14，green-directory 2|采购权限及种子完整类、Core 目录及定义依赖。|
|最后构建补验|direct-final 3，chain-final 4，approval-final 4|授权采购批量核对、实际订单处置、原询价与收货披露、批准后的建议及估价更新、旧父份额不可重用、未提交批准、独立经办、决定应用及双连接。三组中六项与前面重复，不重复计数。|

构建日志为 build-red、build-probes、build-green、build-direct-red、build-final。初始红态中的两条换人用例先被测试角色仅本人范围挡住，修正为授权同事后 red-probes 才在缺待办字段与未回避处失败。build-direct-red 仅追加读取计数探针。最后改动集中在授权采购复用每份的读结果、完整核对按申请批量执行、历史读取省略未用正文和已替代份额提示；其余成功组的事务语义、授权及校验输入没有改变。最后十项目编译 0 错误、316 条警告，未将警告记为已消除。

#### R1 页面与拒绝出路

首次 ui-red 定向选择 27 条，21 条失败，6 条通过，筛掉的 48 条不计入通过。ui-green 五份组件共 177 条，首次提交遇到 FIELD_INVALID 时先列字段再清预览，冲突清单被误清。改为清预览后再显示本次字段，并补上占用人、占用编号、未明后重试、待办信息缺失和调价提示。ui-movement-final 两份组件 81 条全过。ui-po-red 复现授权采购只给错误码，ui-po-final 22 条全过。ui-green 中未再改动的修订、审批和询价面板 121 条沿用，合计 224 条，重复组不叠加。

每个来源行按物料、单位、用途、技术依据、交期约束和日期、估价及建议供应商找完全匹配的目标行，数量独立累加。只按服务器投影确认，页面核逐份映射，不自行计算换算。取消登记前明确被拒绝时列出可见占用信息；收到暂时拒绝、断线或无法核实的结果保留本机原号。换人只能用服务端登记的待办，不能查看上一人的浏览器原文。动作与办理版本在取得页面锁后再次读取。证明先到时按办结结果显示，撤回先到时仍可按原号查撤回结果。

types-final 的定向 vue-tsc 检查包含拆合、申请、审批、询价和授权采购面板，退出码 0。browser-final 用隔离数据和本地浏览器装载实际申请组件。1280、390 像素宽度下拆合区的可见宽度与内容宽度分别同为 1210、320 像素，切换取消后原因已清除，浏览器无错误。截图为 movement-1280.png 和 movement-390.png。窄屏下原有份额明细表仍需在表内横向滚动。此项不代替真实身份、服务端或数据库的整链联验。

## 丁一 · WP07-02e 商业解析和转换预览

入口为登记申请的 PrView → PrReadiness → PrConversion。申请处于 APPROVED / APPLIED 时，采购员按当前行和完整 FREE 份额搜索、看详情、逐份选用，再核对分组。只保存核对原件，isExecutionPermit 固定为 false。不产生准备单、未来 creationKey、Claim、PO、实收或质检事实。旧列表和旧转单入口不采用新协议。

### 合同与签发边界

- 以 PUR-PR-01 第 227–241、346–348 行为输入输出合同。预览输入只接受原稿号、业务版本、八字节行版本和分配数组。每一项绑定行、Grant、量和单位，商业选择只收 commercialResolutionId、selectionRef。未知或重复字段为 400。Grant 按原份额 Ref 的版本 1 核对，申请批准版另取审批原件，不能互换。搜索每页 20 或 50 项，页面每页 20 项，单行过滤后超过 1000 项时要求缩小检索范围，一次预览最多 200 份。范围、行、量、候选或授权变动后重新搜索。
- 采购单侧已存在 cp6_po_v1.evidence、evidence_readers 和 site_access。申请复用采购单日常取数的菜单、动作、字段和站点授权，按主体读已提交的 PR_COMMERCIAL_SELECTION、对应 RFQ_QUOTE / PRICE_VERSION / AUTHORIZED_EXCEPTION 及供应资格、财务政策、技术用途、计量映射原件。每个精确引用取同一来源的现行代次比对原始版本和摘要，不能以更新版本替换。选择换版时只用原精确版本解释失效，未经签发、异体或误选其他份额拒绝。签发原件必须绑定本环境、租户、法人、站点、当前人、申请版、行、份额、量、申请政策和效期。四种证明各自绑定准确商业原件及摘要。普通采购申请没有这些证明的签发入口。
- 支持具有精确证据的逐分配定价和固定交付日。定价复用 RfqCommercialBasis 的整数换算、阶梯价和舍入。按源量八位校验原分数和原件，约分后两端不超 10^12。转采购单只能精确表示六位小数，金额 decimal(19,4)。无独立依据的费用分摊、合组累进、相对交期不猜测。分组按法人、供应商及版本、站点、目的地、买方、订单类别、币种与版本、付款、定价范围、税、舍入、交付、技术用途和限制。排序后固定每组份额、单位、量和完整原件，组身份不取临时运输编号。
- 预览输出和来源账、意图摘要采用 PUR-PR-JCS-1。商业载荷摘要排除自身 payloadHash。映射引用取含核验时刻的映射原字节摘要。组身份排除核验时刻。映射、原件、规范输入输出、授权主体和范围、准确审批应用、期限均入库。负结果以所选份额、原件及问题冻结未解析摘要，映射标 BLOCKED，目标载荷为空。缺项按 allocations[i] 定位，不删除问题行。任一组存在问题时同事务核对接口不交付可用商业包。
- 生产签发和生产采用未证。隔离用例在已有采购单证据登记中写外部签发样本，使用隔离 OA 的送审批次和决定。没有模拟申请的送审、决定应用、谱系、授权、搜索、选择、价格计算、分组、持久化或读回。没有新建生产供应资格、报价、财务和 PLM 登记，也不从估价、建议供应商、最新默认值或未来质检制造结论。

### 逐入口权限与锁序

调用角色为采购员。恢复身份、证据签发者、后续执行参加者权限互不替代。模式均需 USAGE，表读取列为 SELECT，函数为 EXECUTE。未加前缀的 pr_*、operations 和 immutable() 均在 cp6_main_owner_v1。

| 入口或身份 | 从宿主到最终披露 |
|---|---|
| 所有 HTTP，认证前 | PrivacyRestoreAdmissionMiddlewareV1 使用 pg_catalog.pg_database、current_database()、shobj_description(oid,text)。有恢复标记才用 cp6_privacy_disposition_v1.restore_admission、inet_server_addr()、inet_server_port()，独立恢复连接经 cp6_authentication_v1.acquire()、cp6_platform_admin_guard_v1.acquire() 持认证根，读 cp6_scope_authorization_v1.environment、cp6_privacy_disposition_v1.restore_epoch、restore_outcomes。恢复附加权限不交普通业务角色。准入失败 503。 |
| 所有 HTTP，登录及 IAM | public.Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，带网页会话族再读 Sys_BrowserSessions。cp6_authentication_v1.access_sessions、session_evidence、interactions、identity_admission_revisions。public.Sys_Roles、Sys_UserRole、Sys_Dept、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm。读路径对 cp6_platform_admin_guard_v1.root 取 FOR SHARE，需 SELECT 和 UPDATE(revision)。写预览经两层 acquire。两种路径均需认证和平台根模式 USAGE。POST 操作日志需 INSERT public.Sys_OperLogs。非 Space，不经强制 Space_AuditEvent、cp6_cp936_length_v1、job_inputs、空间 fences 或空间后台身份。 |
| 所有商业入口，采购员 | Serializable 事务。读 pr_installations，pr_access_for 取法人站点，再按菜单、部门数据范围、申请及字段核对。pur-pr 的 query、history.read、source.read、approval.read、commercial.read、convert.prepare 和 Request/Source/Result 读权，与 pur-po 的 query、source.read、commercial.read、Source/Commercial/Result 和 cp6_po_v1.site_access 交集。只登记新动作，无默认角色授权。pr_heads、pr_slots、pr_revisions、拆合新头的 pr_movement_heads。禁止仅凭旧 convert 动作或知道子键查询。不可见同体 404，响应 no-store。 |
| 批准与来源公共部分 | pr_submissions、pr_outbox、pr_decision_streams、pr_decision_inbox、pr_application_receipts、operations 验提交、连续决定、准确单元、应用和回执。pr_cancel_work、pr_cancel_results 排除未决。pr_assignments、pr_roots、pr_shares、pr_lines、pr_lineage_edges、pr_returns、pr_claims、pr_po_dispositions、cp6_po_v1.portions 及相连头普通读门。pr_access_for、pr_options_for、pr_registry_for 的定义者分别在 pr_access、pr_manual_options、pr_source_registry 取 FOR SHARE，定义者需 SELECT 和 UPDATE。cp6_pur_gr_v1.committed_tuple(xid) 内部只用 pg_catalog 的事务号、age、mod、pg_xact_status 等，无业务表或收货锁。 |
| POST commercial-resolutions/search | 公共只读围栏 → 对象和采购单读门 → 当前批准和来源 → 精确整叶 → cp6_po_v1.evidence、evidence_readers 的主体、原始版本和有效期 → 有界候选和受保护游标 → 当前人和数据库时点终检。无权项不进入分页。 |
| GET commercial-resolutions/{resolutionId} | 公共只读围栏 → 对象和采购单读门 → 授权子键 → 准确批准、整叶 → 同一商业证据读门和终检。返回准确依据和授权版本、可选状态及原因。该 GET 和三个 POST 全部按动词与模板登记在 PurPermissionAttributeTests。 |
| POST conversion-previews | 锁外解析封闭输入。公共写围栏 → 对象和采购单读门 → 原稿号事务锁和原件 → 审批流事务锁 → 按 root_id、grant_id 排序后取根、份额、头 FOR UPDATE，需各表 SELECT 及 UPDATE(root_id)、UPDATE(state,version)、UPDATE(control_version) → 复核修订、行、批准单元、占用、商业依据 → INSERT pr_conversion_previews 和 pr_conversion_control → 主体及数据库时点终检 → 一次提交。串行化冲突整笔重试。唯一键竞争重开只读事务查原件。锁内无网络或文件操作。 |
| POST conversion-previews/check | 公共只读围栏 → 对象和采购单读门 → 按环境、租户、主体、申请、原稿号读 pr_conversion_previews 和 pr_conversion_control → 原件、授权、原文、时效与来源核对 → 重算组、映射和完整输出。未登记时同路径试核，不插入、不消费、不取业务写锁。 |
| 同事务参加者 | ConversionOriginal 需要同一连接的 Serializable 事务，复核认证根、当前读权、已提交控制和意图，返回已核实证据。丁二在消费事务内另核执行权、资源与控制 CAS。本段不办理消费。 |
| 迁移和签发者 | Core 20270121100000 仅前滚。清除新表默认授权，按申请原件、审批链、业务操作和采购单证据的直接 SELECT 持有角色交集授权。直接持有 pr_previews 与 operations 的 INSERT 才获新表 INSERT 和控制状态列 UPDATE。快照用现有 immutable() 触发器，禁止修改、删除和截断。不新增函数，采购单原模式的触发器精确清单不变。外部签发者独立维护证据和读者，预览不向其授写权。 |
| 回避与取消接手 | 配置审批来源并存在后续修订、拆合新头或已送审轮次时，readiness、validation、approval-context、修订/送审及其 check、应用决定、拆合 preview/confirm 和确认 check 经 Review 或 Assess 读取 ContentAuthors。回溯 pr_heads、pr_revisions、pr_changes、pr_lineage_edges、pr_application_receipts、pr_movement_heads、pr_cancel_results 和 pr_outbox。取消行换版的登记人、实际接手人均回避。未换版的撤回、仅解除占用不产生新稿。取消待办显示登记人的 Sys_Users.NickName，缺少姓名提示联系采购负责人。 |

### 页面、状态和原编号出路

| 状态 | 谁办理、下一步和影响 |
|---|---|
| 未获批、批准未应用、断链、撤回中、取消中 | 申请人查看准确审批轮和取消待办，原负责人或有权接手人完成处置。拆合新头须按各自版本重新送审。已替代父叶仍可从历史来源账查看。 |
| 仅估价、没有授权候选或精确价格 | 采购员联系报价或价格负责人补正式依据。无候选时不编造选择编号。有选项但缺原件则预览保留行并返回 COMMERCIAL_BASIS_UNRESOLVED。 |
| 政策、技术、交期或单位不足 | 财务补币种、税、舍入版本，技术负责人补用途及有效证据，计划负责人核未知交期，计量人员补准确映射。超过六位小数的不可表示数量不能转单。随后按整份重新选择。 |
| 已选另一行、部分数量、占用、未明或当前头变动 | 不用旧选择重试。重新核对本行原件。部分量先拆分再批准。占用或未明由原组经办人核实原结果，别的申请照常办理。 |
| 预览可核对 | 各组列出供应商、站点、类别、份额、商业依据和缺项。预览不自动消费。原件有效期取十分钟与各项读权及依据期限的较早者。后续执行时仍需丁二另核。 |
| 依据改版、调价、隔日或人员变更 | 估价和建议供应商变动仍只提示。正式原件变化由采购员查原稿，确认失效后重新选择。恢复当前身份和范围后才可查看旧稿，不能改绑其他人员。 |

| 原编号状态 | 首次提交 | 未明后的重试、查回及操作员出路 |
|---|---|---|
| 发送前 | 浏览器锁内核当前 PR 和本地存档，先写入同身份、同 PR、原编号和原正文，再发请求。 | 另一窗口占锁不再发。查回不取页面锁，确认清除才取锁。浏览器不支持锁、存储异常、服务不可用分别提示。 |
| 确认登记 | 核完整回执和页面版本后清除。 | RECORDED 用同一验证函数。响应不符保留，按原稿重新核对。 |
| 未登记或登记前拒绝 | 明确的 400、404、412、422 可以清除。 | 既往未明时保留，404 不视为未登记。NOT_RECORDED 允许同稿重试，REJECTED 可结束旧稿。结束之前再核对一次。 |
| 已登记异体、暂时失败或未明 | 409、服务失败和断线先保留。已证明回滚可以同号重试。 | 核实原件和当前状态，不把临时故障写为终态。未查明时不换号重发，其他申请不受影响。 |
| 撤权、换身份、来源变化和到期 | 清当前显示和在途结果，已发送记录按身份隔离。 | 恢复权限后按原号查。已登记但过期、已消费或失效时提示具体原因，本人重新核实后可结束旧稿。 |

| 回执比较盘点 | 核对内容 | 缺字段处理 |
|---|---|---|
| 搜索和跨页 | 规范化申请、版本、当前份额、查询序号、快照、可选状态、商业引用和显示条款。下一页沿用 snapshotId，拒绝换快照和重复选项。 | 必需字段缺失、空值、无效日期、非有限数或格式错误时整页不展示。可空的游标、原因和有效期按合同处理。 |
| 详情与已选候选 | detail 去掉详情扩展字段后与整条候选逐字段比较，核依据 Owner、版本、选择权和不可执行标志。 | 双侧同缺、单侧缺或误选其他条目都不采用。 |
| 预览和原稿查回 | UUID 按值，重算规范原意图摘要，逐份比行、份额、量、单位、商业选择，逐组核映射、摘要和头部。已掌握详情时复核依据和交易方。原稿不存报价正文。 | 数组和每一层必需字段均检查存在性、类型和非空。漏行、重复行、两侧同缺、单侧缺、错误 Owner 一律拒绝。重取时仅原件以外的当前观察时间、查询游标和新的快照号可以改变。 |
| 页面清空和替换 | 换申请、版本、行版本、身份、权限及跨页存储事件统一重置。切换行或搜索词清候选及未选用的详情，改量撤下本行选择，移除或增加任何份额清旧预览。在途成功或失败均需当前序号、身份和对象仍匹配。 | 当前版本、存档、身份或读权无法核实时不新发。 |

### 本段验收和余项

| 原验收 | 本段承担与剩余出口 |
|---|---|
| AC025、032、048 | 整叶商业查询、详情、受权选择、注入拒绝、分组、可重算原件及页面。真实签发、生产部署及跨域联验未做。 |
| AC026、033、037 | 只核预览的缺依据、缺财务、精度和无未来质检。026 启动的 422 和执行侧所有拒绝由丁二承接。 |
| AC049、N01 | 拆合原例沿丙。100 拆为 60 和 40 后，保留申请第 2 版、新申请第 1 版各自重新获批，各得一组。没有沿用原第 1 版批准或把独立示例版本 3 写成 2。两组执行仍属丁二。 |
| 丁二 | AC027–031、034–035、038、040 的 PO 侧、043 新组、045、050、055–056，以及 026 启动、真实 PO、未明恢复、PR/RFQ 争量和重复投递只转一次。其余原 AC 保留甲乙丙出口。 |
| WP14-04 | 申请到货读权、来料检验、供给更新联验。 |
| WP14-06 | 原义务、取消、退货和财务处置联验。 |
| WP14-08 | 建单与转单的撤权、未明、迟到和原号恢复联验。 |
| WP14-09 | 分配账、谱系、前滚和旧写者切换联验。 |

九项直接前置及拆分余卡均按丙段余项表。未关闭整卡，未改台账。

### 丁一验证及复用

本轮隔离原件在 D:/CP6-test-artifacts/WP07-02/e-20261231T035727Z/。下表的每一步都有同名 args、time、log，后端有组内 results/p001.trx 和 summary.json。verified-cases.json 为去重核对表。构建为十项目 Release /m:2，未关共享编译或限核，同步关闭构建服务器。所有构建与测试逐步用 WP0702-E 标签通过 heavy-guard，PostgreSQL 18 隔离端口 55850–55896，浏览器 55897。

| 证据 | 结果和复用理由 |
|---|---|
| build-red、red、ui-red | 首批三个后端反例分别检出缺少路由、独立动作和前滚表。页面反例检出无商业查询入口。仅反例按预期失败。 |
| build-green、build-green-fix1、build-probe-red、build-final | 首次绿构建的测试命名参数和迁移命名空间三处编译错误，修正后重编一次。另为换代探针和最终产品变更分别构建。最终 0 错误、319 个警告。 |
| case-A、case-D | 复用 A1、A2、D1，分别为路由、独立动作和前滚原件逐份核对。后续调整不影响这些输入。 |
| case-A-final、case-B-final、case-C-final、case-D-final | 2、4、4、3 条通过。复验准确选择、原件和映射摘要、缺项、串行化冲突、权限、过期、重启、篡改、换头、两条谱系、普通角色和失答查回。D4 在快照写入后控制写入前注入 40001，断言每次尝试一次根锁且两表最终各一行。 |
| red-version、case-probes | 精确旧引用的探针先在 basisRef 失败。修正后四条通过，新增覆盖相同条款合组和授权撤回、接手人回避、真实整叶小数第七位和硬交期拒绝。未把过期原件替换为当前版本。 |
| reg-readiness、reg-policy、reg-decision、reg-leaf | 各 4 条通过。覆盖 PrReadinessPostgreSqlTests 两条、PrDecisionReturnPostgreSqlTests 七条以及丙段新头、父叶、重组和接手。后续只调整丁一商业解析、映射及显示，复用旧路径结果。 |
| reg-po、reg-permission | 采购单与询价原件读取 3 条通过。PurPermissionAttributeTests 全类与两条权限登记 8 条通过。普通订单读取继续调用同一商业门。 |
| reg-directory、catalog-gen、reg-catalog-final | 原身份依赖子项通过。逐对象子项首次发现缺少新表的 immutable 触发器登记。对照隔离导出只多此一条，补入目录后单项复验通过。导出步骤不计为验收用例。 |

后端及回归去重 49 条通过，无跳过。未做全量回归、生产数据或真实外部服务验收。真实库迁移、外部签发、部署和后续执行未在本段实施。

页面验证按用例去重共 111 条通过。ui-green 首次运行 89 条中 88 条通过，权限重装用例的模拟只在第一次返回批准稿，之后回落到草稿。修正夹具后 ui-permission 精确复测该条通过，沿用首次通过的 11 条申请读取和 70 条拆合用例。ui-red-display 另检出缺少分组原因和过期提示，修正后 ui-final 使用 case-A-final-sample.json 的真实服务端序列化样本运行转单组件 29 条，全部通过。过滤未选的项目不计为当次通过。

最初 types-green 检出 Axios 配置不符合类型，改为同时核对成功和失败响应的 no-store。types-final 对 PrView、相关组件、服务和测试执行 vue-tsc --noEmit 通过。首次浏览器隔离页未能加载表单，统一服务模块路径后通过。browser-final 在本机 55897 通过 gstack 的 Playwright 驱动全新无头 Chrome，宿主身份和 HTTP 边界使用隔离样本。实际操作改量、两行搜索、详情、选用和两组预览，1280 和 390 像素截图为 preview-final-1280.png、preview-final-390.png。两种宽度都显示付款或交付差异及已到期提示，无横向溢出和脚本异常。未接入真实浏览器登录或生产业务环境。

## 丁二 · WP07-02f 直接转单

### 承接范围及边界

本段接丁一候选 875f4a7c。500cc1f7 先修同身份续期、来源拒绝、换人存档清理和按行保留日期。登录周期变化时立即清除本机旧稿，已发送的业务命令可由原办理人在重新登录后凭编号查回。预览本身不产生采购效果，连续两次查回均因无读权失败后，允许本人只结束这份本机预览，不声称服务端没有登记。原预览和已建批的转单是两种不同对象。

实际业务入口使用 PrSourceController、PurchaseRequestSourceOwner 和 PurchaseOrderCommercialOwner。只有已登记申请、当前批准和完整整叶来源可以进入批次。单次 1 至 200 份，输入和每份 PO 运输正文上限 2 MiB。拆分继续按八位小数核对守恒，转单必须可精确表达为六位。要求日期、承诺日期随行，运费责任、交付方式、币种、付款条件、技术用途仍影响分组。坏候选跳过并计数，只读搜索不采用低代次替代。Core 20270122100000 前滚，不回写既有预览、审批、份额历史。按申请筛选商业选择并索引 PLAN 源分配，外来错误编码不使前滚失败。

### 入口、身份和锁

| 入口与身份 | 先后顺序和权限 |
|---|---|
| 所有 HTTP 的宿主与恢复身份 | Program.cs 3908 起，PrivacyRestoreAdmissionMiddlewareV1 先于认证。普通库需 pg_catalog USAGE，pg_database SELECT，current_database()、shobj_description(oid,text) EXECUTE。带恢复标记时独立恢复连接另查 cp6_privacy_disposition_v1.restore_admission、restore_epoch、restore_outcomes，执行 inet_server_addr()、inet_server_port()，取认证根，普通读 cp6_scope_authorization_v1.environment。恢复身份的额外权力不交业务读组，失败停在准入层。 |
| 登录者与浏览器 | public USAGE，Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens SELECT，网页会话族再读 Sys_BrowserSessions。cp6_authentication_v1 USAGE 和 access_sessions、session_evidence、interactions、identity_admission_revisions SELECT。登录通过后再查 Sys_Roles、Sys_UserRole、Sys_Dept、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm。操作日志 INSERT Sys_OperLogs。非 Space，未用 Space_AuditEvent、job_inputs 或其 cp6_cp936_length_v1 约束。 |
| 申请与 PO 共同门 | 认证及 cp6_platform_admin_guard_v1 USAGE。读事务对 root 取 FOR SHARE 需 SELECT、UPDATE(revision)，写事务调用两层 acquire()。按调用点读环境，涉及 WF_AUTH 的 fences 取 FOR UPDATE 需 SELECT 和 UPDATE，普通申请读不引入工作流写权。cp6_main_owner_v1、cp6_po_v1、cp6_pur_gr_v1 USAGE。pr_installations、pr_heads、pr_revisions、pr_slots、pr_movement_heads 与 site_access SELECT。pr_access_for、pr_options_for、pr_registry_for EXECUTE，定义者在 pr_access、pr_manual_options、pr_source_registry 的 FOR SHARE 需 SELECT、UPDATE。committed_tuple(xid) EXECUTE 只需目录事务可见性函数。 |
| 查看批次、查看组和按原编号查询的采购员 | 当前身份、菜单、范围与字段先于披露。pur-pr 的 query、history.read、source.read、approval.read、commercial.read 及 Request、Source、Result 读权，叠加 pur-po 的 query、source.read、commercial.read 与三字段读权。批次和组按同环境、法人、站点和当前对象范围披露，原经办命令仍限本人。批、组、版本、原件和 evidence、evidence_readers 普通 SELECT，原命令还读 pr_changes、operations。统一 no-store。恢复权限不授 GET，撤执行权后可凭现读权查原件。 |
| 执行者建批 | 认证根 → 原对象读门 → 命令自然键与既有原件 → convert.execute、来源写权、can_claim 和 PO 的 command.read、create.prepare、create.execute、Source/Commercial 写权 → 批准流 → 整版 Root 去重排序、Grant 排序、PR 头 FOR UPDATE → 修订及批准链、确切应用回执、无待取消、当前来源与商业依据、无活跃转换。根 UPDATE(root_id)、份额 UPDATE(state,version)、头 UPDATE(control_version) 和各表 SELECT。先对 pr_conversion_control 做 ACTIVE 条件更新，再 INSERT pr_changes、operations、pr_conversion_batches、pr_conversion_groups、pr_conversion_allocations、pr_conversion_transport、pr_conversion_versions。终检当前人和有效期后同提交。已登记原编号只查原资源。 |
| 原办理人或有权接手人恢复 | 读门、convert.recover 与当前执行权、组编号绑定的八字节版本、原组状态、恢复原键、命令登记。后续与执行相同。读权、执行权、恢复权独立。按身份、申请和组隔离存档。 |
| PO 准备和校验 | 释放 PR 锁后，PO 分两笔 Serializable。认证根、命令锁、原结果、已有准备锁、当前申请及完整授权原件、业务终检。INSERT preparations、commands、operations，读取 evidence、evidence_readers；po_deadline 的 check_deadline() 在提交时复核期限，原件不可变触发器用既有 immutable()。准备与校验的决定只认本次登记的运输键和准确正文。 |
| 绑定与保护 | PB 复核真实准备、版本、完整草稿、解析、授权、控制包、行和商业映射，再按批准流、根、份额、头、原件顺序复核后追加 BOUND 版本并以组版本 CAS。C 另笔重查，再按整组 F→P，INSERT pr_claims，组头 UPDATE(version,preparation_id,creation_key) 及版本追加同提交。未曾占量的确定拒绝才允许 UPDATE(active) 结束该组索引。 |
| 订单办理身份 | PO 事务按命令、准备、创建键、停止记录和原结果、供应商和财务、货币、产品、技术与税务资格、PR 完整计划、组版本、订单顺序。业务身份还须分别有伙伴查询、货币政策、产品查询及实际采用的财税参加权。读取专业 Owner 原件与 PO 证据。既有 AUTHORIZED_PURCHASE 创建路径使用同连接，写 orders、revisions、lines、tiers、schedules、portions、events、outbox、commands、operations、按需 rates、tax_lines、tax_uses，PR 执行写 pr_shares、pr_outbox。旧授权采购和 RFQ 不复用直接组的原键。 |
| 本地结果核对 | 在原 PO 结果返回或按原号重读后，查询已提交 commands、orders、events、lines、schedules、portions 和 PR 出站，核原字节、创建键、版本、量、行和 Claim。唯一 Inbox 及组版本一起提交。不把单纯缺档当作无效果。 |

上述权限是代码路径盘点。新增对象只按原件直接授权交集赋权，不给 PUBLIC 或仅继承的成员复制权限。完整普通角色、真实供应商和财税环境是否已跑见本段验证记录。
### 原编号与后续办理

| 情形 | 原编号首次发送 | 曾经未明或重试 | 谁来办以及出口 |
|---|---|---|---|
| 预览未登记、登记前拒绝 | 首次 400、404、412、422 清本机预览号并说明原因 | 保留，重新核登记 | 采购员重查，确认为未登记则同稿重试或再次核对后结束。 |
| 预览登记后过期、冲突或来源换代 | 已登记的编号不换正文 | 重新查回，过期或失配二次查清后结束预览 | 采购员重新选择，来源或政策问题转对应负责人。预览读权到期时只结束本机稿，不能据此结束已执行的转单。 |
| 建批或恢复发送前 | 校验当前版本、获取页面锁、重读目标和本地记录，同步写入原编号及正文 | 查回不取锁，写、清理要取锁 | 浏览器锁、存储或网络不可用分别处理。登录周期变化撤下旧界面，沿原身份清理机制处理本机记录。按申请重新发现当前可见批次，无须抄写原命令号。 |
| 批次或组已登记 | 原命令只回原资源，组条件更新用版本号 | 查询原命令后只取其指向的批次或组 | 采购员继续该组，已成功的组不再执行。原件比对不通过不得清记录或显示成功。 |
| DRAFT、REGISTERING、VALIDATING | 先固化三个不同的运输键，执行到哪一步才保存该步的准确正文 | SENT、UNKNOWN 先查原命令。经命令锁、原文、准备版本和当前权利核实后才可重入原步骤。后续步骤沿用组内原键 | 有权采购员核准备单、行号和签发。签发缺失请 PO 负责人按实际准备号补证。决定放弃时按未占用组结束条件核实。 |
| BOUND、CLAIMING、EXECUTING | 绑定后才准整组保护，已保护只能使用原 Claim | 发送过建单则核 PO 原命令和创建键。查回原订单或按核实后的原键原文继续 | 尚未占用可经封闭结束。有占用不可换份额或改走 RFQ，终止按双方证明办理。 |
| BLOCKED、确定回滚 | 保留原组及各步失败原因 | 先补齐签发、授权或事务参加者，再按原组、同键和原文处理 | 无在途或已执行效果的永久业务拒绝可以结束该组。已有保护或可能效果的组不因超时释放。 |
| UNKNOWN、断线、原查 404、撤权 | 先保留原编号，不声称没有登记 | 恢复读权后核原件，或由有现权的接手人从申请查组 | 已有准备单不另建。无法排除已有效果时不能重发或释放，联系采购订单负责人查原登记，必要时由双方补终止证明。 |
| SUCCEEDED 或 REJECTED_NO_EFFECT | 查已提交的原件 | 不重新执行 | 已建单由 PO 负责人依正式取消和来源处置办理，不改历史。确认无占用且无效果后才可重新选择。 |

| 页面回执比较 | 对照原件 | 缺字段处理 |
|---|---|---|
| 预览进入建批 | 当前申请、版本、有效期、全组可用、意图摘要和冻结头、完整行、映射、原始商业摘要 | 双侧或单侧缺少必需字段均拒绝。输入换行、换量、换依据、移除、申请换版时旧预览失效。 |
| 原命令查回 | 编号、申请、原文、结果种类、效果和查询地址、资源标识。本人重新登录后未持有原稿时只核格式和资源归属 | 未明、缺失、错对象或错误状态不清本机原编号。 |
| 组与刷新 | 当前请求序号、登录周期、组编号、组冻结摘要、原三步运输键、行、映射及原准备和创建键 | 缺少必须字段、错 Owner、空标识、非法版本或重复键不采用。当前状态、组版本、尝试次数和最后观察时间可按新结果变化。 |
| 订单 | 已提交组的 PO 编号、标识、行、份额映射、数量和单位，点击原单按当前 PO 读门再查 | 缺原结果或订单不匹配不显示确认。建单不表示批准、供应商确认、发货或收货。 |

### 原验收逐项出口

证据根为 D:/CP6-test-artifacts/WP07-02/f-20261231T062015Z/。表中 A1 至 D2 与 N01 均指 PrConversionBatchPostgreSqlTests.cs 的 WP07_02f 用例。D3 是 PrCommercialEvidencePostgreSqlTests.cs 的普通角色用例。隔离 PostgreSQL 18 上实际运行申请、审批应用、准备单和查询。身份、专业商业选择、审批签发来自隔离数据。没有用夹具签发直接采购授权包。以下“未验”均保留在 WP07-02 原卡，不作为下游已承接。

| AC-PUR-PR | 本轮实证与缺口 |
|---|---|
| 025、032、048 | 续期、撤权、错误提示及其他丁一复核项见 ui-red、ui-e-green。日期随行与运费责任拆分、坏选择隔离见 e-red、e-green。 |
| 026 | A1 缺当前权限或缺财税依据不消费预览。A3 错意图、错版本、缺同库 PO 参加者拒绝，无占用和订单。 |
| 027 | A2 实际创建原准备单，核两组各自的三步键及原件。缺少正式 PO 准备解析、授权包和控制签发，未验 PB 正向、错绑定键和完整 P→E。 |
| 028 | B1 不同草稿同叶两连接仅登记一次，B3 重投原批准后不产生第二批。未验已绑定后的并发建单。 |
| 029 | B2 准备提交失答只查原键，不重复准备。尚无实际校验和创建失答证据。 |
| 030 | 分组独立办理，恢复一组不覆盖其他组。N01 到重新批准及两张准备。E60+U40 和恢复 E100 未验。 |
| 031 | reg-cancel 核旧待取消、已执行与未明保护。直接采购成功后取消、迟到冲突和全路径无效果后重新分组未验。 |
| 033、037 | 复用丁一缺财税、缺技术、整叶精度和禁止未来依据。未经验证的估价不能建批。 |
| 034、055 | SC06 未验。产品仓可定位 IPrPlanningParticipant 接口和可选注入点，未定位能办理 WO100、PLAN-SC06-BUY-100 generation3 的真实调用链。未把单域样例当成制造供给守恒。 |
| 035 | 已登记转单拒越权和错误原文，既有审批、旧写者及撤销入口沿前段限制。旧写者全链重放未新增实证。 |
| 038 | B3 在第二个连接由 RFQ 先保护，直接转换不得抢回。两方同刻争已绑定叶和真实订单成功后的金额量纲守恒未验。 |
| 040 | O.PrConversion、S.ConversionBinding、O.Authorized、O.Create 是准备绑定和已有 Claim 参加路径。真实订单分交期用例只证明既有 AUTHORIZED_PURCHASE。未把旧样例计为本轮转单成功。 |
| 043 | C1、C2 验恢复不授读、撤权、随机子键和跨租户同体。C3 针对未登记命令再次核原预览，另一命令已消费时拒迟到提交。 |
| 045 | S.ConversionResult 校验同库订单、原命令、事件、出站、行与实际份额，在同事务写 Inbox 并推进。未有签发后的真实收件与事件重投竞态实证。未新增外部事件接收身份。 |
| 049 | N01 按留存第 2 版和新申请第 1 版各重新批准，实际准备量 60、40。原样例版本 3 不变，丙段旧结论范围不变。 |
| 050 | D1 建批提交回包丢失后只回原批，D2 保存点、第二组失败与整笔 40001 重试，D3 普通身份至准备。未验绑定后第二份额失败、提交前撤权或租约、正式建单提交失答。 |
| 056 | 原号查回、错组版本、跨租户和当前权复核见 B2、C1、C2。正式无效果终止与迟到处置的全流程仍待核。 |

原卡其他 AC 沿甲、乙、丙、丁一证据边界。乙二真实工作流签发与生产批准仍缺证。未找到独立承接直接采购授权提供方的已批准新卡。

| 直接下游 | 单独核对的出口 |
|---|---|
| WP14-04 | 拆合及真实转单到货读权、来料检验、供应更新。 |
| WP14-06 | 实际订单原义务、正式取消、退货与财务处置。 |
| WP14-08 | 建单和转单时的撤权、未明、迟到、恢复及终止。 |
| WP14-09 | 旧分配与拆合谱系前滚、旧写者切换及回退兼容。 |

### 复验范围和失败原件

- f-red 捕获缺入口，f-a、f-d 验启动、零写和建批失答。f-complete-b 的 B1 首次得到 503。该组隔离库 postgres.log 第 9–18 行为认证根两次 40001。改为在确认回滚后用新只读快照查原命令和实际占用；没有证据仍答技术重试。f-review-race 4 条通过，含 B1、B3、C2 及 N01。f-review-role 3 条通过，含 C3、D3 和原普通角色预览。f-review-flow 3 条通过，含真实准备、失答、保存点及第二组中止。
- catalog-gen 只生成身份目录，不算目录一致性通过。f-forward 两项实测已打包目录和依赖。reg-migration 4 条通过，覆盖旧审批与来源摘要、普通角色、重试和提交失答。reg-auth 的 6 条权限类、3 条入口相关回归通过。reg-owner 按 4+1 串行跑，5 条通过。reg-cancel、reg-preview、reg-read 各 4 条通过。旧授权采购用例为 WP07_02d_direct_authorized_purchase_reads_both_claims_in_one_review，旧 RFQ 权限用例为 WP07_04_R1_rfq_group_http_keeps_original_bytes_when_po_projection_is_unreadable。
- 本机只跑定向验证。使用登记号 WP0702-F、重任务守卫、十项目 Release /m:2、同一步关闭编译服务器。每组 PostgreSQL 18 使用 55850–55896，--no-build、--jobs 1，按最多四条分段。样本来自 f-complete-a 隔离库的控制器序列化结果。每步日志、失败原件、TRX 及去重清单均在证据根。
- reg-disposition 4 条通过，覆盖旧授权采购真实取消、迟到原件、第二来源失败和 PO/GR 锁及保存点。reg-index 在最终索引上重新核分行日期、异常选择、不同付款条件和同条件合组，4 条通过。53 条为分阶段按名称去重的最终通过数，覆盖 PostgreSQL 及权限反射。不是全量回归。observations.json 包含所有 .NET 观察，verified-cases.json 列出每条最后一次实际结果。f-complete-b 另外三项本来已通过，B1 修正后以 f-review-race 为准。
- ui-sample 首次在映射数组空洞和未等重试按钮启用两项失败，ui-probe 两条修正后通过。ui-final 合计 4 文件 128 条通过。types-final 以证据目录 tsconfig.json 对 PrView 及本轮相关组件、API、测试执行 vue-tsc --noEmit。未登录生产浏览器。build-reviewed 是最后十项目编译，321 条警告，0 错误。
- 本轮没有真实外部签发方。PO_PREPARATION_RESOLUTION、PO_AUTHORIZED_BUNDLE 和 PO_SOURCE_CONTROL 只消费当前正式原件。缺件时组可继续核对原准备号，不签发替代原件。启动缺同库参加者在消费前拒绝。无真实原件未实证校验成功、绑定、建单、创建失答、收件竞争、完整无效果释放、已执行直接组取消、迟到结果与 SC06。缺少终止证明的未明组仍须双方负责人补证。未连外部事件消费者。不能据此关闭 WP07-02。
- 实施中本地跟踪主线从 6adace83 前进至 0217889d，合入报价 20270123100000 和清理线。主总控集成时应按号保留 20270121100000、20270122100000、20270123100000 的迁移和各自的目录项，并据集成输入再验。未把其他席位变更引入本候选，未推送或发布。

## 丁二续做 R1

本节更新上次丁二的结论，早期记录保留作历史证据。基线为本机 DEV-3 的 fbdd4996171c4df0c7abd24d410af204952b69b4，证据在 D:/CP6-test-artifacts/WP07-02/f-20261231T080651Z/。下文 01 至 12 指 CP6.Tests/Pur/PrDirectOrderPostgreSqlTests.cs 中 WP07_02f_R1_ 同编号用例。每个数据库均为本轮隔离库，REAL 是测试库内专业履约要求的业务模式，未连接现场系统。

### 商业原件、建单和查回

- 隔离测试明确模拟采购授权人、技术方、财务方、供应商及工作流的外部签发。供应商和物料走真实主数据服务，币种走真实政策服务。测试使用外部免税依据，未用应税映射或真实财务签发替代。按真实准备单第一版原文、原预览逐份映射、申请版本、行、份额和有效价格推导授权包，独立校验控制摘要和 PO 返回的清单摘要。测试不写申请状态、占用、采购单、入站结果或处置。
- 生产接入由采购订单授权方登记 PO_PREPARATION_RESOLUTION、PO_AUTHORIZED_BUNDLE 和 PO_SOURCE_CONTROL。供应商、技术、币种、免税或税务映射、工作流各由对应专业方提供，并由该方授权访问。应税订单仍须同版 FIN 和 PO_TAX_MAPPING 及正式财务参加者。缺原件时保留原准备号，按原组补齐，服务不自签、不假定免税，也不换来源。本轮没有生产签发接入或现场批准证据。
- 首次签发探针在读取申请报价时误用 PO 的毫秒时间解析器（r1-red）。改为先按申请合同读，再按 PO 合同规范化。r1-direct 04 的建单栈到 RfqCommercialWire.cs 的 rows 排序，定位为直接采购来源行缺 manifestRowId。现在该值与授权包已核准的 draftLineId 相同，保留原申请行、批准应用单元、批准回执和原份额字节。其余续办用例补齐异步夹具的当前请求上下文，沿用正式授权读取。
- r1-effects 的 01 至 04 共四条通过、零跳过。01 以真实两组 60／40 走一次启动，授权补齐后各自续办。首组成功、第二组未签时为 PARTIAL。第二组提交后丢回包，批为 PENDING，第一组保持原单，第二组仍展示 40 件可能效果。数据库在建单提交时已经记入 E，不能因回包丢失再记一份 U。组核对中的 40 件只作为未明显示。创建键和命令原文核对后 COMPLETE，来源账实测 E100。以各行 xmin 核对同一事务的订单、行、交期、portion、已执行叶、来源使用出站、创建事件、PO 出站及命令。重投批准、整批原号重试仍为两份 Claim、两份收件和一份批准应用回执。
- 02 在校验提交后丢回包，错摘要、错创建键按绑定入口拒绝，查回后不再校验。03 让第二份占用失败，整组回滚到无 Claim 和两叶 FREE，重用原绑定成功。04 两连接竞争同一获批份额，询价先占时原组拒绝，其他组仍成功。

### SC06 证据边界

手册 PUR-PR-01.md 第 504 行要求真实制造供给和计划分配。生产调用链定位见 sc06.txt。CP6.WebApi/Program.cs 第 1120–1121 行把 IPlanToPrService 和 IPlanToWorkOrderService 绑定到两个 Stub。CP6.Core/Services/Plan/PlanConvertService.cs 第 46–47 行调用它们，两个 Contracts 接口文件第 15–19 行仅返回带 STUB 的单号。Program.cs 第 564 行注册了采购申请服务，未找到生产 IPrPlanningParticipant 实现或注册。PurchaseRequestSourceOwner.Commands.cs 第 89–93 行在缺失时返回 NOT_CONFIGURED，不能同库消费计划分配。需由计划方接入真实分配及 HoldAndConsumeAsync、制造方接入工单创建和原号查回。未用模拟 WO 或替代计划数据计通过。AC034、055 的 WO100、PLAN-SC06-BUY-100 第三代、逐版摘要、MRP 重放和未收到货增量仍未联验。


### 状态出口与逐入口补充

| 状态或入口 | 责任和处理 |
|---|---|
| 准备或校验未明 | 原经办人或有现权的接手人查对应运输命令。原命令锁内核实后可以同号同文继续。PO 命令负责人按同一原方法、路径和请求摘要封闭尚未执行的本地命令。只接受准确的 LOCAL_COMMAND_FENCED 原件。 |
| 已绑定，尚未占用 | 经办人按原组继续。第二份额失败整笔退回，已绑定凭据保留。来源被询价先占则核来源账，禁止另占。 |
| 建单回包未明 | 逐组显示原步骤、原号和仍受保护的每份数量、单位。经办人按原命令和创建键查回。查不到不能释放，关联申请的其他组、其他申请仍可独立处理。 |
| 终止 | 采购申请与订单负责人分别签发 PR_DIRECT_REVOKE、PO_DIRECT_REVOKE，按原组号登记。两方均须核准备号、创建键、清单摘要、代次、原创建命令及请求摘要、全部份额和完整创建路径。缺任一份、过期、路径不全、审批或占用已变时不得释放。经办人另需 pur-po:creation.revoke。两份原件齐全且没有订单时，产品在原命令、准备、创建键上建立终止决定，再按批准流、根、份额、申请、组顺序核齐并释放，全部同事务。历史原件和占用保留，新版才可分组，不写 RETURNED。 |
| 已执行或迟到 | 经办人按实际标识打开采购订单，已建单不代表收货。取消沿正式发行、确认和履约处置流程，原执行使用据实保留。重复的同一创建事件只确认原收件，异体事件不能覆盖原决定。 |
| 页面 | 原命令、登录周期、暂存和过期清理沿丁二表。已绑定后必须保留完整绑定，成功后须保持采购单身份、单号及全部行映射。两侧同缺或单侧缺失均不采用。原组只能显示通过当前读门的订单，链接在采购订单页按原标识执行只读查询，不自动发写命令。 |

本轮没有新增 HTTP 动词、路由或数据库对象。公共恢复准入、会话、浏览器、IAM、模式、围栏、读权和审计沿上表。申请经办人的 convert.execute、convert.recover 和 PO 当前读写权分别核查。PO 终止同时要求 creation.revoke，按当前可读的双方专业原件和有效期作最终核查。内部事件收件仅在已持有原经办人上下文及同库 PO 参加者时接收，核 PUR-PO 已提交事件、出站、创建键和完整原字节。没有给后台账号新增权限或开跨租户读取入口。

单份和批量保护共用 GoodsReceiptStoreV1.Hold 已有的事务登记，按根排序，回滚到保存点撤销相应登记。PO 建单、来源保护、收件和终止的参加者均不单独提交。供应商读取需 main_bp 模式访问，bases、base_grants、option_values、scopes、public."M_Base" 的行锁需要 UPDATE，物料和币种按已登记版本查主数据，币种 heads、versions 的 SHARE 表锁要求相应表权。单号服务读取 cp6_number_allocation_v1.scopes 并对 public."Pub_DocSequence" 加锁更新。PR 的 FOR SHARE OF c,s,h 涉及 pr_claims、pr_shares、pr_heads。专业签发身份在测试里单独登记原件，成员角色不直接获这些原件的签发权。

### R1 验收对照和登记建议

| AC-PUR-PR | 本轮结果和证据 |
|---|---|
| 025、032、048 | 沿用丁一续期、身份变化、日期随行、交付责任拆组和候选隔离证据。03 另验不同交期的同组两行真实建单。 |
| 026、033、037 | 启动前未证零写、估价与精度拒绝沿用 f_A1、A3 和丁一。01 的授权补齐前两个准备均未建单。 |
| 027、040 | 01、02、03、05 核原准备、校验、绑定、整组占用、订单、行、交期、portion、命令和出站。错摘要和错创建键拒绝。缺同库参加者沿用 f_A3。 |
| 028、029 | 01 的两组部分成功、建单提交失答及重放全批；02 的校验失答；f_B2 的准备失答。查回不再增加原步骤的发送次数。 |
| 030、038 | 04 的询价先取得同一有效叶，直接采购只拒该组，另一组可成单。03 的第二份额失败整组无写。06 的拆分两叶共同根在同一事务只锁一次，回退保存点重取。 |
| 031 | 09 的真实 60 件订单发行、供应确认、取消、正式 PoSourceDisposition 和迟到的同一执行结果。重放原处置和创建事件后只有一份处置，仍能查原执行。另由 r1-disposition 核实迟到实物冲突路径。未把同一回执重投登记成新的冲突。 |
| 034、055 | 未验。上文列明真实调用方缺口，手工申请的 60／40 不能抵扣 SC06。 |
| 035、056 | 05 从普通成员实际建单到撤组失权。12 在绑定提交之后、保护之前用另一连接撤销执行权，续办被拒，原组仍可读且无 Claim 和订单。恢复权限后沿原组建单。沿用 f_C1、C2、C3 的仅恢复权、跨租户和未登记原键同体。没有修改旧申请 DTO 或新增旧写入口。 |
| 043 | 08 的单方证明仍保护，两份完整证明才停止原创建并退回 FREE。迟到原命令只回终止结果。原清单不改、无 RETURNED，同一份额使用新意图重新分组并成功。11 的准备未观察到只在 PO 封闭原命令后结束。 |
| 045 | 07 的同库出站与原查并发，异体字节拒绝、同一事件重投 DUPLICATE，收件和组版本各只增加一份。外部消息中间件和独立后台身份未联验。 |
| 049 | 10 的 N01 先批准 100 件，实际拆分使旧批准过期，留存申请第 2 版和新申请第 1 版重批。子份额分别建单，40 件按原号恢复，原根 E100，另一申请保持原状。 |
| 050 | 01、02、03、06、07、08 和 11 验原子性、失答、第二份失败、保存点及恢复。f_D2、e_D4 核 40001 整笔重试。 |

本轮只处理 R1，无新建或删除台账卡。task-definitions.json 全量反查仍为 WP14-04 来料检验与供给、WP14-06 财务义务与纠正、WP14-08 撤权和恢复、WP14-09 前滚和旧写兼容，沿用原出口表。甲、乙、丙和丁一的未证生产门仍分别保留，现场工作流、专业签发、生产环境及远端采用不在本机验证内。建议本段交独立复核。整卡不得把 AC034、055 记为已通过，原验收仍有缺口，未取得明确拆分或登记裁定前不建议直接登记整卡 DONE。

### R1 实测与复用

| 证据目录或日志 | 结果及复用理由 |
|---|---|
| r1-red、r1-direct、r1-boundaries | 先保留失败，包含申请报价时间格式、异步夹具请求身份、清单排序和根锁计数。早期受前置失败阻断的后段不算已测。 |
| r1-effects、r1-guards、r1-cancel | 01–04 通过。06、07 通过。05 缺供应商基地行锁权限，08 未消费双证，09 缺收货范围登记。r1-guards 的 PostgreSQL 日志记录 bases 权限错误。 |
| r1-closure、r1-recovery、r1-binding | 05、08、09、10 通过。新增终止路径后，重新覆盖受影响的 01、02、07、11，均通过。12 单独通过。03、04 的原保护和正常发送分支及 06 的锁实现未再变化，分别保留 r1-effects、r1-guards 的成功原件。 |
| r1-owner、r1-disposition、r1-reg-cancel、r1-preview、r1-locks | 每组 4 条通过，合计 20 条，覆盖实际采购申请和原生份额、准备度、询价投影、旧授权采购分交期、PO/GR 处置与迟到、丙取消、丁一预览、审批缺口补链、准备失答、保存点和序列化重试。 |
| observations.json、verified-cases.json | .NET 47 次观测中包含红态 12 次和通过 35 次。按方法名保留最后一份证据，新增 12 条、回归 20 条共 32 条通过，零未执行。不同阶段均保留日志、TRX、各组摘要和守卫计时。 |
| r1-ui-red、r1-ui-states、r1-ui-green、r1-ui-bound | 换单、缺少真实链接、订单页未加载和错汇总先失败。修正后两文件 31 条通过。新取得只绑定未占用的样本后定向补测 1 条通过，同文件已通过的 8 条未重复运行。红态过滤未选中的用例不计通过。r1-types 和 r1-types-bound 两次定向 vue-tsc --noEmit 退出码均为 0。两份入仓样本与 r1-effects-sample.json、r1-binding-sample.json 的文件摘要分别相同。 |
| 上轮 f-20261231T062015Z | HTTP 路由、权限反射、迁移、身份目录、浏览器恢复存储和预览编辑逻辑未变。复用 reg-auth、reg-read、reg-migration、f-forward、f-review-race、f-review-role、f-review-flow 和 ui-final 对应的不变分支。未将历史计数并入本轮。 |

十项目 Release 五次构建均退出成功，警告按先后为 321、244、321、321、244，错误均为 0。分别用于第一组建单探针、原件解析修正与扩充反例、来源清单和并发修正、正式终止与普通成员及履约补证、独立绑定后撤权。均使用 /m:2 并在同一步执行 build-server shutdown。未运行全量、Actions、外部系统或生产浏览器。两条迁移及目录与起点一致，不在此接合报价迁移。

## WP07-02e 追加返工 R2

### 批次、组与经办人

以本节为当前办理口径。前段的红态、旧限制和复用说明保留为历史。建批仍冻结原买方、申请版本、批准、行、份额、数量、金额、政策和三步原键。换人不改变买方和来源。接手人用自己的身份、当前权限和原件读权办理，不能使用前任的私人命令记录。

| 状态 | 有权经办人的操作 | 服务端决定与下一步 |
|---|---|---|
| 刷新、换设备、重登 | 从申请查看可见转单组，逐份看数量、原批次、准备、建单行和需续办的步骤 | 按当前申请范围逐组披露，隐藏无读权的组，不以局部可见组推断全批完成。完整批次仍要求全部可读。出现 SOURCE_BUDGET_EXCEEDED 时按所选份额匹配可见批次，无匹配请询价及申请负责人核对。 |
| DRAFT、REGISTERING、VALIDATING | 有恢复权者继续原组，未签发或被拒请采购订单负责人核实原准备及授权 | 准备和校验只接受原运输键及原文。实际已登记则核回执，已封闭则认准确的封闭原件。签发方不接入时不能取得新效果，未占用组可按下行结束。 |
| BLOCKED、BOUND 且未占用 | 补证后继续。若放弃、授权过期或整组占用回滚，由有命令封闭权者点击“结束未占用组并封闭原命令” | 服务端核原组版本、授权、三步原件及未发送建单，确认暂无占用、无订单和来源使用。对未登记的准备或校验写入正式封闭。已登记准备或校验保留其原结果，组终态阻止迟到的新效果。只解除本组分组限制，不更新份额状态。 |
| CLAIMING、EXECUTING、UNKNOWN | 保留原 Claim。按原准备号、命令键、创建键和原文核实，不另行下单 | 已建单只收原结果。无原命令时需在 PO 锁内核实准备版本、未建单、未停止，重新核准现权及准确来源后才能走同一写入口。单方终止、冲突、读权不足、未知提交和缺证明不得释放。 |
| 受保护的组需要终止 | 申请和订单负责人分别签 PR_DIRECT_REVOKE、PO_DIRECT_REVOKE，由另有 creation.revoke 权限者按原组核对 | 双方证明须精确覆盖原准备、创建键、摘要、全部份额及唯一路径。核原批准、版本、占用号及原占用人、未执行后，同一事务封闭并释放。人工选项停用、计划登记时间届满只允许核原件退出，不授权新效果。缺任一原件仍保护，提请对应负责人恢复读权或补证，其他可见组独立办理。 |
| SUCCEEDED、REJECTED_NO_EFFECT | 查看实际采购单或原终止记录 | 已成功的组不再创建。已建单只能走正式取消及来源处置。确认无效果且需求仍有效时重新预览。保留所有历史命令、占用和批准。 |

### 原编号、页面与结果核对

| 答复或事件 | 首次发送 | 既往未明或重试 | 操作员出口 |
|---|---|---|---|
| 已登记、同号重复 | 核命令、原文及资源，取得当前结果才清本机项 | 保留原文，读回同一资源。已登记不再次推进同一办理命令 | 查看组的实际结果，尚需办理则在新状态上继续 |
| 登记前 400、412、422 或确定的来源、预算、预览等拒绝 | 按明确的拒绝码清本次本机记录，显示原因 | 保留未明原号，复查登记及原对象 | 改稿重取预览，或按原组实际版本办理 |
| 409 异体冲突、登记后争用、暂时失败 | 不用他组回执替代，不以暂时拒绝作无效果决定 | 保留原号和原文，不换键 | 采购负责人核对原编号、权限和商业依据 |
| TECHNICAL_RETRY、断线、页面离开 | 写入前已同步暂存原键、正文、目标和身份 | 刷新只查。点重试先取当前组和原号，版本仍一致且未观察到原登记才交同一键、同一路径、同一正文 | 有正式回执就读取原资源。旧版本在再次核对未登记后只可结束本机项 |
| 404、读权或动作变化、换人 | 不把隐藏当未发生。撤读权隐藏结果，撤执行权停写 | 仍不能凭 404 释放。新身份不展示或续用旧身份存档 | 恢复本人权限后核原件，或由有权同事从申请接手 |
| 过期、来源变化、另一人先办 | 失效预览不再执行。无占用由服务端核准后结束 | 先查已登记结果。组版本单向推进，旧版本命令在新版本提交后不能登记 | 清理旧稿需再次核对，不改变服务端占用。已有占用只走上述双证明路径 |

| 比较对象 | 依据 | 缺字段处理 |
|---|---|---|
| 可见批次 | 申请、批次、业务版、时间、组数组和每个完整组，标识按 UUID 值比较，批次及组不得重复 | 缺任一必需字段或出现空项，不采用该响应；无可见组返回空批次列表 |
| 原键、组和订单 | 原命令、办理种类、申请及目标、预期状态与版本、原因、组冻结内容、运输键、绑定及结果，沿用上表完整原件比较 | 两侧同缺、单侧缺、空引用、非有限数及错 Owner 均拒绝。可变项限服务端推进形成的新状态、时间、尝试数、版本和后续结果 |
| 草稿和在途请求 | 沿用申请、版本、身份和页面请求序号。换单、重登、存档事件、输入原号和卸载作废旧请求；预览消费撤下原选择 | 不完整的本机稿不能发出。锁、存储或查询失败分别提示，不在页面自行认定无效果。新操作只影响本申请、本组 |

### 入口权限、事务和锁序

所有入口先执行上文“入口、身份和锁”的恢复准入、登录、浏览器会话、认证根、IAM、模式和审计检查。本轮没有新增数据库对象、后台身份或 Space 写入。普通操作人不持有恢复身份或外部签发权限。

| 身份和入口 | 业务准入 | 事务内顺序及实际权限 |
|---|---|---|
| 经办人、接手人 GET requests/{prId}/conversion-batches、GET conversion-batches/{batchId}、GET conversion-groups/{groupId} | 当前申请、历史、来源、商业、审批及 PO 当前读门。无当前读范围、对象或子键不可读时同体 404，集合内不披露无权项。恢复权本身不能读 | Serializable 读围栏，按租户、环境、申请核当前修订与摘要，再核已提交的批、组、版本、清单、准备单及订单对象范围、商业原件读权和有效期。只读取，返回 no-store。 |
| 原命令登记者 GET commands/{commandId}?prId=… | 仅本人核原办理命令。接手人从申请的可见组进入，不借用前任的命令记录 | 读围栏、申请原件、pr_changes 和已提交 operations，核原办理人、对象、命令正文，按回执中的资源继续核对 |
| 当前经办人 POST conversion-groups/{groupId}/resume | 上述读门加 pur-pr:convert.execute、convert.recover、can_claim、Source 写权和 pur-po:command.read、create.prepare、create.execute、Commercial 与 Source 写权 | 写认证根、原组及命令锁、原文与组版本、组头 FOR UPDATE 后登记。步骤分别核原命令、准备单、创建键，重走批准流、按序来源根、份额、申请头和组版本。命令锁用 pg_advisory_xact_lock，组头行锁需要 SELECT 和 UPDATE，追加组版本及命令需要 INSERT。 |
| 当前经办人 POST conversion-groups/{groupId}/end-unclaimed | 上述恢复权加 pur-po:command.fence，原稿 operation 固定 END_UNCLAIMED | 认证根、原组、办理命令锁，按序锁定 PO 命令，核 journal、准备版本和创建键，无效果待封闭时写 commands 和 operations。再按序锁根及份额，核活动分组、未占用和无 portions，组版本条件更新，追加版本，撤本组 active，登记办理原文，同一事务提交。根、份额和组头行锁权限同上，分配只写 UPDATE(active)。 |
| PO 参加者和双方终止签发者 | 经办人终止占用另需 pur-po:creation.revoke。双方独立签发，须有当前原件读权。单方证明不产生释放或新效果 | 同一事务先按 PO 命令、准备单、创建键锁定并排除订单，核双方原件，写 group_stops、commands、operations。再按批准流、来源根、份额、申请头核实批准、版本、原占用号与原占用人、无执行事实，更新 pr_shares、组头及分组限制，保留 pr_claims。提交前核时限及当前身份。 |
| PO 原结果查回、申请收件 | 组内核对限定冻结的键、POST 路径和正文，普通 PO 私人原命令查询仍限本人 | 命令锁下核原件作者和已提交 journal。创建另核原创建键及实际订单。收件核 commands 实际发送人、订单原事件、行和份额，INSERT 唯一收件与版本更新同提交。事件投递生产入口未接入。 |

每次写入实际操作人由当前身份取得。历史组没有新记录的发送人或占用人字段时，按原合同使用建批人。新组在发送版本和保护版本分别保留实际人，原申请创建人、原买方、原占用人不随接手改写。提交途中取消仍按原协议上抛或记未知，不关闭请求超时。未登记只说明当前快照没有记录，不是释放依据。新效果仍要求现行来源、准确批准和商业原件。只在已占用且正式终止全部成立的同一事务中使用历史来源有效期规则。

读取已绑定组还须满足普通 PO 准备单的间接引用读权。准备单带订单号时走普通订单读取，复核技术签发方及版本引用、伙伴、物料、币种、事件、汇率和税务使用，要求 cp6_po_v1.preparations、orders、revisions、events、rates、tax_uses 及原件表 SELECT。对应原件撤权时直接读组与未知组同体，列表只遮住该组，不输出该组的金额、原件或状态。普通成员测试只在隔离身份清单中补足 rates 和 tax_uses 的读取，没有改变数据库的生产授权。

### 原验收与证据范围

证据目录为 D:/CP6-test-artifacts/WP07-02/f-r2-20261231T141641Z/。R2 编号对应 PrConversionRecoveryPostgreSqlTests.cs，R1 编号对应 PrDirectOrderPostgreSqlTests.cs。保留每组 TRX、分组、日志和退出码。界面用例选中数与跳过数分开，过滤外的用例不计入通过数。

- 复现。ui-red 的四个按钮反例、red1 和 red2 的八个数据库反例在原实现均失败。未占用无结束入口，失答查不到只能停住，接手人无法读取。第一版修订的 ui-check、green1、green2 对应通过。ui-stale-red 证明旧版本的未登记续办也需要可核实的本机退出。ui-green-full 中共享样本被原地替换和原命令按钮触发方式的问题，在 ui-green2 修正。ui-collision-red 先证缺少匹配批次提示，ui-final 通过。
- 复核后补测。scope-red 发现收回技术签发原件读权后，采购单已隐藏、直接组仍可读。改由同事务内普通准备单与订单读门复核。scope-green 通过 R2 13、R1 05、08、12，覆盖单组遮蔽、普通成员、撤权、完整双证明和不变原件。routes 执行采购权限清单整类六项通过，后续只调整调用方法体，动词、模板和权限登记不变。
- 范围。审批、采购解析、授权、控制、免税、供应商资格、技术及终止证明均为隔离测试明确模拟的外部原件。申请审批应用、批组、运输、绑定、占用、PO 建单、收件、停止与释放均走实际服务。Chrome 在隔离上下文加载实际组件，网络由本地响应样本接管，未执行真实登录或生产调用。没有全量、真实库迁移、应税直接采购联验或 200 份规模试验。

| 原验收 | 受影响的验证与边界 |
|---|---|
| 027、028、029 | R1 01、02 与 R2 01、03、04、08。实际两组 60／40，已成功一组保持原订单，建单回包丢失按原创建键核唯一收件。按申请发现可见结果，只有待办组能续办。 |
| 030、038 | R1 03、04、08 与 R2 05、07、10–12。整组回滚无孤儿，询价争量只认一方，未明不多计。签发不完整时保留占用，两方完整证明只释放原组。 |
| 031、043 | 已执行只能走 PO 正式取消和来源处置；未执行的终止不产生虚假退回。R1 08、09 与 R2 07、08、12。 |
| 032、049 | 拆单兼容维度未改，沿用丁一日期及运费责任、付款条件拆组证据。R1 03、10 核同组多行和跨代份额。 |
| 035、056 | R2 01、04、08、13、14 与 R1 05、12。撤授权、换人和不可读子键按当前对象判定，保留正式签发与经办痕迹。 |
| 050 | R2 09 逐步在发送意图提交后切断调用，三步键和请求摘要不变。R2 03、06、10 分别复验发送中断或取消。f_B2、R1 02、01 复验准备、校验、建单已提交失答。R2 14 验 PO 封闭人不是原经办人。 |
| 034、055 | 未验。WP06-11 真实 PR、WO、调拨生产者及 WP14-03 制造计划闭环仍缺，不能用本地原件模拟抵扣。计划登记原件过期的终止分支已按 SQL 和调用链核对，未做真实计划贯通。 |
| 其他原 AC 和直接后继 | 未改动的审批应用、撤回、拆合、估价、精度与历史合同证据沿用前段，旧限制保留。直接依赖 WP07-02 的仍为 WP14-04 来料与供给、WP14-06 财务、WP14-08 撤权与恢复、WP14-09 兼容与前滚，不改责任归属。 |

### 并发与迟到请求

主动恢复只为实际写入取得写围栏。先用读围栏与原命令锁查询 PO，已有执行时直接复核，不再进入无关的终止写事务。投递和查回仍共用原命令、原事件和唯一收件。若同一事件读取与续办登记先后触发已确认的 40001，允许在原有整笔事务重试之后再完整核对一次原事件。提交结果未明不走此分支。execution 留有首次并发失败，races 中 R1 07 已核实只有一次收件和一次组版本推进。

另一设备可以在建批提交后立即发现原组。races 中 R2 15 的双连接反例在第二台设备先办理后观察到同一步校验两次。建批只从第一个组版本开始，续办只从办理人提交的原版本开始。后续每一步只承接本次调用刚提交的版本。其他办理人先推进时停止本次推进，回读实际组，不用旧调用重试新状态。

### R2 最终复验

| 证据 | 实测和复用范围 |
|---|---|
| build-final、final-races | 十项目 Release 构建 0 错误，321 条警告。R2 09、15 和 R1 07、08 四项通过。迟到建批不再二次校验，事件与查询同时到达只增加一次收件、一个组版本。三步未送达和双方终止重新核过。 |
| final-effects、final-original | 各四项通过。R2 03、07、14，R1 01、02 和 f_A2、B2、C3，覆盖原文、三步提交失答、发送中断、换人、失效来源、封闭及未登记不能提前清除。 |
| scope-green、transfer、bound、orders、execution、status、compete、sources | 普通成员、撤权、绑定过期、接手、正式取消、重投、询价争量、保存点、原版本与旧采购入口。execution 的 R1 07 失败已由上述最终并发组复验，其余通过分支按变更影响复用。green1、green2、steps、proof 中未改变的具体断言按最后一次有效观测保留。 |
| observations.json、verified-cases.json | 本轮 .NET 共 76 次观测，含 13 次失败，未执行 0。按方法名取最后一次，40 个 PostgreSQL 用例和 6 个权限清单用例全部通过。历史复用不计入本轮次数。 |
| ui-final、ui-matrix、types-matrix、browser3 | 四文件 139 项组件测试通过，再单独运行新增的 22 项原号处置组合，合计 161 项。过滤外的 17 项未重复计数。定向类型检查和隔离 Chrome 按钮验证通过。浏览器使用本地真实响应样本，没有模拟生产签发接入成功。 |

本节只记录本地执行结果，不替代独立复核、远端采用及后续联验。
