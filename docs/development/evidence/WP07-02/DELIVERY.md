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
