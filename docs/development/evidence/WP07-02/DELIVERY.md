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
