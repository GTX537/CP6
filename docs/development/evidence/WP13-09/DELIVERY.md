# WP13-09 甲段交付说明

## 交付边界

本次按 DEV-2 派工从 Main 的 `5c729c7c27e6765192e182dfa037e923113e1171` 开始。原任务定义见 `task-definitions.json` 第 34621–34696 行，设计见 `SPACE-PUB-01.md` 第 36、45、54、71–75、84–100 行。仅处理封存后的本地登记和查回。没有网络发送、授权签发、WMS 写入、运行态晋升或页面操作。未动旧发布、封存决定、WMS 接收端和 Program.cs。

| 原验收与本段出口 | 实现及后续责任 |
|---|---|
| 同一发布及 Canonical Target 只有一份，多个尝试使用同一内容 | 复用封存 outbox 的 delivery_id，固定同租户整目标的一份原字节、原长度、SHA-256、存放位置和 WMS 消费者定位。异键同意图增加本地登记尝试，不能增加目标或触发网络发送。同键同体只读回原尝试。 |
| 真实全目标 APPLIED、语义摘要和 writeSet，部分旧账 PARTIAL_LEGACY | 甲段从原信封和封存 Cut 调用 WMS 的 SpaceAdoptionWireV1.Semantic 取得待核 wms-intent-v1。任何 PlanHash 都不单独充当该值。乙段核实 WMS 原回执及完整写集，区分旧账。 |
| 不代签 WMS 结果 | 甲段一律 HOLD_OWNER_GATE，WmsAdoption 为 UNKNOWN。冻结票仅作历史证据。原 outbox 仍为 AWAITING_DELIVERY_AUTHORIZATION 且 sendable=false。 |
| 查无、无权、归档缺口不能证明无效果 | 查回只读已提交事实，查无与不可读同为 404。登记在而原件不符或丢失时返回 503，不从设计重建，不改写旧尝试。后续真实运输的 UNKNOWN 不得换键或创建后继，丙段负责页面保留和续办。 |

## 入口和保存内容

沿用 `/api/space/publications/v1`。新行为在既有 SpacePublicationFreezeService 的独立分部文件 SpacePublicationDeliveryService.cs 中，复用注册、站点和读门。服务通过 SpacePublicationParticipant 参加 Main 事务。真实封存、角色切换、事务注入及宿主夹具均在 CP6.Tests，因此业务测试位于 CP6.Tests/Erp，与任务定义的拟定新路径有差异。

| 入口 | 合同 |
|---|---|
| POST `publications/{id}/deliveries` | 单个 Idempotency-Key，与封存相同的 1–80 字符键。请求为 targetId、expectedPublicationDigest、contextRef、reason、adapterRef。摘要取该发布封存结果的 IntentDigest，上下文和适配器为本地意图引用，不构成批准。成功 200 表示登记并等待，不返回代表激活的 202。 |
| GET `operations/lookup` | operationKind 为 SOURCE_DELIVER，targetKey 为 `source-delivery:{publicationId}:{targetUnitId}`，operationKey 为原键。两个 UUID 按 D 形解析、按值匹配、规范输出小写。无须结果编号、原写权或在线批准。原 SOURCE_FREEZE 分支保持不变。 |
| GET `deliveries/{id}` | 用本租户已提交的交付槽、尝试或原 outbox 联接封存记录，只取归属并核站点。通过读门后核登记历史，再按 attemptRevision 倒序查最新一次。原键仍查原尝试。两种读取均核原字节和 Main 日志。 |

查键和取最新前按租户、发布、完整目标核对已提交的 Main 日志与可见尝试。写入在 Main 事务取得锁后再次核对，首次建槽要求两侧均无登记。逐笔核对参与对象、操作号、尝试号、序号和原键，要求末次序号等于登记数。缺尾行、整份归档丢失而日志仍在、同序号换了尝试号，都返回 503 `SPACE_DELIVERY_ORIGINAL_UNAVAILABLE`，禁止回退到旧尝试或补造。

首次登记和回读都从已核实的封存意图取批准绑定，与保存的批准和决定引用比对。用实际快照的摘要、清单摘要和当时的发布身份、前驱重算原批准意图摘要，不重新申请批准。已登记且可读的尝试与批准目标矛盾或缺原 outbox 时，按交付号、原键和同键重试均报原件不可用。未知交付编号、跨租户、站点不符或已撤读权限按同体 404 处理，先于历史核对。错误目标和同一目标未用过的原键答 404，前提是该目标的登记历史可核实。同一目标的登记历史对不上时，按任何原键查询都答 503，包括从未用过的键，因为此时无法证明它没有登记过。

已知限制，留给乙段处理。封存原件的归档缺了 `targets` 行，同时登记请求又填了另一个目标编号时，POST 答 503 `SPACE_DELIVERY_ORIGINAL_UNAVAILABLE`，同一错误目标的 GET 答 404。主总控 2026-12-30 裁定不挡甲段合入，依据是两个条件须同时出现、请求者已过本站点读写门、答复不含目标内容，也不新增登记。乙段改为两个入口一致答 404，并保持真实目标缺原件时答 503。

规范请求 `space-source-deliver-request-v1` 包括发布和完整请求，原键不参加摘要。业务意图另绑整份原件摘要、语义摘要、预检、仓库与原槽，排除说明。同键异体 409 REQUEST_CONTENT_CONFLICT，异键异意图 409 SOURCE_INTENT_CONFLICT，当前发布摘要不符 412。状态与字节均受当前读门保护。例外和拒绝不新增永久终态，查回不得解除未决。

乙段可从 PublicationDeliveryResult 取得 ConsumerLocator 的 WarehouseId、OperationId、PrecheckId、Alias 和 Raw、RawSha、ByteLength。StorageLocator 定位本租户的 deliveries 原行。消费者 OperationId 独立于交付编号、源命令键、尝试编号。网络层只可将同一 Raw 按顺序分段，全部段共享同一 ConsumerLocator，重组后验证完整字节。正式运输前须先另核以下事项。

1. 源负责人提供已提交且当前有效的 SOURCE_DELIVER 批准、分区证据及保护服务，明确 contextRef 和 adapterRef 的权威解析与有效期。在同一决定事务锁定原槽和前驱、末次等待后复核，才可新增可发送事实。不得改写或复用 SOURCE_FREEZE 批准。现有 outbox 的不可变约束仍有效，激活须由后续前滚设计承接。
2. WP10-50 接收路径仍读取旧 `s.Version`。逐位置修订与旧发布编号必须有可核对的映射，未证一致继续停发。依原 WMS OperationId 查回原尝试，复核全部成员、依赖、语义摘要、writeSet 及回执，不将 RECEIVED 当作 APPLIED。
3. 丙段按原 attemptId、expectedAttemptRevision、step、contextRef、reason、key 续办。只开放服务当前允许的 QUERY_ORIGINAL 或 REDISPATCH_SAME_CONTENT，过期重新选择，APPLIED 不重发。甲段无 resume 和前端存档。

## 事务与权限清单

表名省略模式时均属 public。下述模式分别要求 USAGE。入口共用认证、IAM 和封存原件读取，新登记再用写入项。只列本卡调用链，建样用的 WMS 历史写入和模拟批准不属于交付权限。

| 入口及次序 | 表、函数、锁和条件 |
|---|---|
| 三个入口开始及只读结束 | Space Serializable，拒绝外部主体、空身份、跨租户和借用未完成事务。HTTP 会话调用 cp6_authentication_v1.acquire()，内层 cp6_platform_admin_guard_v1.acquire()，两层要 EXECUTE，后者在 cp6_platform_admin_guard_v1.root 上 SELECT、UPDATE revision。会话和租户有效性检查读取 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens、cp6_authentication_v1 的 access_sessions、session_evidence、interactions。会话黑名单走既有缓存，关联浏览器族时另读 Sys_BrowserSessions，非 Web 设备另读 T_ClientDevice、T_WmsFeatureFlag、device_versions、device_policy_versions，共享快切另读 shared_windows。 |
| 三个入口当前权限 | PostgreSqlPermissionReader 读取 Sys_Users、Sys_Dept 健康部门树、Sys_Roles、Sys_UserRole、Sys_RoleMenus、Sys_Menus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm，RequireAsync 另联 Sys_MenuAction，要求用户、角色、菜单启用且动作真实登记。按当前 space:model:read 查，不要求仍有写权。按租户读取 Space_ModelVersion 和 Space_Model，验证未删除和 DesignV1 站点配置，原键或交付状态在站点核验后读取。结束前重核动作和会话。 |
| POST 新登记和同键重试的强制审计 | SpaceAuditActionFilter 在控制器前写 Started，动作结束后再写结果。SpaceAuditWriter 使用当前租户和执行主体，SpaceAuditDbContextFactory 按 Core 运行身份另开上下文，独立于登记事务。该数据库身份须有 public 模式 USAGE、public."Space_AuditEvent" 的 INSERT，以及约束所用函数的有效 EXECUTE，含 public.cp6_cp936_length_v1(text) 和约束调用的 pg_catalog 函数。即使只回放原结果也须具备这些权限。 |
| GET operations/lookup、GET deliveries/{id} | 两个普通 GET 均未标记 AuditRead，不写上述开始和结束事件。外部主体在控制面授权过滤器处被拒绝时，按原规则尽力记录拒绝事件，审计失败仍拒绝。 |
| 原件和历史读取 | SELECT cp6_space_publication_v1 的 seals、targets、outbox、source_refs、commands、deliveries、delivery_attempts，cp6_space_gate_v1.bindings、cp6_main_owner_v1.operations。封存写集同一 recorded_xact，已提交过滤排除本事务。回读命令及日志时比原请求、摘要、合同、参与对象、决定和精确结果，原件比消费者定位、长度、SHA、完整字节、来源及业务摘要。 |
| POST 新键 | 预读无原结果时复核 900 的 source:publish、model:publish。Main Owner 开 ReadCommitted，认证根 → PhysicalSite 业务表 SHARE ROW EXCLUSIVE → 主数据表 SHARE → 当前身份、space-site/query 全范围 5 和两项写权 → Space_Model、Space_ModelVersion 顺序 FOR SHARE → 已提交封存 → 原交付槽 → 追加尝试 → Main 日志。图表锁用 SELECT、UPDATE，行锁用 SELECT、UPDATE。角色、目录、字段、组织及绑定版本另读 cp6_authentication_v1.identity_admission_revisions。末检核实际写入、当前动作、身份和范围后仅外层提交。 |
| POST 原件写入 | 对 deliveries、delivery_attempts 仅授非默认、非生成列 INSERT。cp6_main_owner_v1.operations 需 INSERT，原 authority_gate 调 cp6_authentication_v1.before_change() 和上述两层 acquire。新表 permanent 触发器复用 cp6_space_gate_v1.immutable()，complete_delivery 延迟触发器调用 cp6_space_publication_v1.require_delivery() 核原 outbox、targets 和第一条尝试。触发器函数由安装者挂接，无业务角色直接调用授权。既有日志触发器按原 Owner 条件执行，不产生别的 Owner 决定。 |

开始审计失败时，POST 返回 503 `SPACE_AUDIT_UNAVAILABLE`，本次未进入登记。若动作成功而结束审计失败，返回 503 `SPACE_OPERATION_OUTCOME_UNKNOWN`。登记可能已提交，须保留原键与原请求，按原键查回，不得换键重造。此前有未明请求时，新的开始审计失败也不能证明此前未登记。

通用 OperLogFilter 另有尽力记录的操作日志。未投递 Kafka 时会尝试写入 public."Sys_OperLogs"，默认跳过 GET。缺少这项旁路写权会记录降级错误，不改变上述答复，也不能代替 Space 强制审计。

PhysicalSite 公共图由 OperationsOwnerV1.GraphTableNames 的实际 EF 映射分别去重排序，业务表含 T_Order、T_OrderDetail、T_OrderProcess、T_OrderMaterial、T_OrderProcessNote、T_WorkOrder、T_WorkOrderProcess、T_WorkOrderMaterial、T_OutboundOrder、T_OutboundOrderDetail、T_Stock、T_StockTransaction、T_WmsSequence、T_MesSequence、T_ShippingPackage、T_MaterialShortage、T_ProductionResult、T_InboundOrder、T_InboundOrderDetail、T_InboundReceipt、T_InboundReceiptDetail、T_StockTake、T_StockTakeDetail、T_DefectRecord、T_QualityInspection、T_QualityInspectionItem、T_QcInspection、T_QcInspectionItem、M_Machine、T_MachineDowntime、T_OeeDaily、T_PlateMoldStock、T_WebBusinessPartner、T_PlateMold。主数据表含 T_WmsRoleScope、T_Location、T_Warehouse、T_OutboundRoutingRule、T_ProductProcess、T_ProductMaterial、T_ProductMaster、M_GenericCode、M_DefectCategory、M_InspectionTemplate。

## 前滚与兼容

新增 Space 迁移 `20270110110000_SpacePublicationDeliveryV1`。封存和 outbox 由同库的 SpacePublicationSealV1 建立，复合外键直接指向它们。SpaceContext.cs:11 使用 `__EFMigrationsHistory_Space`，WorkSlotClaimGates 和 SpacePublicationFreezePostgreSqlTests 的已知链从六项追加至七项。IdentityDirectoryCoreCatalogV1.cs:137–140 读取独立的 Core 历史 `__EFMigrationsHistory`。身份目录的基线比较只适用于纯 Core 首装，Space 对象不纳入该基线。目录查询本身仍会枚举非系统模式的函数和触发器。核查 pg_trigger、pg_proc、FULL JOIN、CATALOG_UNPROVEN、prosrc 未发现对 cp6_space_publication_v1 另有精确清单。其他模式未知对象拒绝逻辑不变。

迁移撤销新对象的默认直授。角色需直接拥有本模式 USAGE 及 commands、seals、targets、outbox 四表 SELECT，写入另须直接持有 commands 全部必写列 INSERT。按 relacl、attacl 逐项判定，无成员展开。旧数据不回填。两表禁改、删、截断，尝试有唯一原键、唯一编号及连续前驱外键。提交后丢应答只按原键查回。只有提交前已确认回滚的 40001、40P01 才整笔有限重试。

R1 只修订未合入的 `20270110110000`。缺少末次尝试时无法取得原操作号，Main 日志主键也不能按发布定位。已有 Core 日志表的安装由具备该表建索引权限的迁移身份创建局部索引 `cp6_main_owner_v1.space_delivery_history`，仅收录 `Main.Space.SourceDeliver.v1`，键为租户、object_ids[4] 发布、object_ids[5] 目标。尝试侧按租户、操作类型、规范目标键使用主键前缀。单独安装 Space 且尚无 Core 日志表时跳过索引，不具备交付运行条件。先装 Space 后装 Core 时，本迁移不会自动重跑，索引和按当时日志表权限派生的授权都要另行补建，部署前由迁移负责人核安装次序和建索引窗口。没有该索引时查询结果不变，只会按日志主键前缀过滤，长历史下可能变慢，尚未测量。

## 剩余出口

直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP10-50、WP13-08 均已在派工基线登记 DONE。以下逐条对应 task-definitions.json 的直接下游。本次不关闭整卡和原目标。

| 责任卡 | 尚需验证 |
|---|---|
| WP13-09 乙、丙段 | PUB09–14、19–23 的运输、消费与续办部分，以及 K06、K12、K-R2-04。源授权与版本映射未证时仍保持等待。 |
| WP13-10 | 全目标真实 APPLIED，Runtime 双流、观察和唯一 current 晋升。 |
| WP13-11 | 原完整目标的停止后继、未选项 KEEP、未知未封闭时阻断，配合 WP10-51 的停复用。 |
| WP14-07 | 工程许可、OA 决定、SPACE 实际采用闭环。 |
| WP14-08 | 跨域撤权、未知、迟到与恢复。 |
| WP14-09 | 前滚、旧写者切换和应用兼容回退演练。 |

## 甲段 R1 定向验证

DEV-3 从 `5dc133a32e86f396b8a86b85852356e30b2fec99` 开始。证据根为 `D:/CP6-test-artifacts/WP13-09/r1-20261230T013430Z/`。两次十项目 Release /m:2 构建各 0 错误、316 条警告。逐步经 heavy-guard，测试用 --no-build、--jobs 1，隔离 PostgreSQL 18，端口 55850–55859。

| 证据 | 实测与模拟边界 |
|---|---|
| red/results/p001.trx | 只跑新增四例。三个归档反例失败，分别复现退回旧尝试、错误预检号获准登记和可读原件矛盾误报 404。普通角色审计用例通过，原问题是权限清单缺项。 |
| green/results/p001.trx | 修订后的 13 个 SpaceDelivery_ 用例全部通过，无跳过。隔离库用视图隐藏归档行，另改末次编号、快照及配套摘要、批准绑定。实测三入口、同体 404、无新增、保存点内暂存日志、双连接、提交故障和迁移索引有效性。 |
| SpaceDelivery_http_audit_uses_listed_role_for_first_post_retry_and_outcome_recovery | 真实宿主登录建样后，交付全程按清单切普通角色，用约束核实审计身份。缺审计 INSERT 时首次及回放均被拒绝，恢复权限后新登记和回放各写两条审计。普通 GET 无此写入。用约束拒绝结束事件，实测成功动作改答 503，按原键查回第 2 次登记。 |

本轮未跑全量、真实运输、生产迁移或生产数据量下的查询计划。以下保留甲段初版的历史证据，R1 结果单独计数。

## 甲段初版验证与复用

证据根为 `D:/CP6-test-artifacts/WP13-09/a-20261229T234717Z/`。每一步由 heavy-guard 独立加锁。release.slnx 收十项目，run.ps1 用 Release、/m:2，测试以 --no-build、--jobs 1、端口 55471–55479、单组 900 秒执行。隔离 PostgreSQL 18。红态和产品候选构建各 316 条警告，新增探针增量构建 239 条，最终错误码修订增量构建 241 条，四次均零编译错误，无测试写错导致的重编。最终按用例去重 **24 通过，0 失败，0 跳过**，各次历史失败仍保留。

| 原件 | 观察 |
|---|---|
| red/results/p001.trx | 只跑新增两例，实测入口尚为 404、历史末项仍是旧封存迁移。 |
| green/results/p001.trx | 12/12。精确路由、读权限集合、变更权限和九个外部主体拒绝检查。 |
| green/results/p002.trx | 9/9。七个新 PostgreSQL 用例与两条原有 SpacePubRecovery 回归。真实 HTTP 双用户竞争、双连接同键、普通角色、原件损坏、保存点回滚、撤权和旧行摘要。 |
| probes/results/p001.trx | 新增两例。提交拒绝通过。无效交付键返回封存错误码，失败原件保留。 |
| final/results/p001.trx | 2/2。交付非法编号返回 SOURCE_DELIVER_INVALID，80 个补充平面字符可按原键恢复，原封存非法编号和过期条件回归通过。 |

green 之后仅增加两条探针，产品改动只给共用编号校验增加可选报错函数，原入口默认不变，交付入口指定自己的错误码。成功键及其余产品路径、迁移、权限和旧用例输入未改。复用 green 的 21 例和 probes 的提交拒绝，缺陷仅按影响复测。没有将历史失败计入最终通过数。

| 核查 | 实测与模拟边界 |
|---|---|
| 写入和恢复 | 真实 PostgreSQL 事务、复合约束、永久触发器及 Main 日志。用测试钩子在提交前注入失败和 40001，提交后通过拦截器模拟已提交却收不到回包。另装隔离库延迟触发器使 COMMIT 真正失败，以非事务序列证明恰好一次，三类表均零残留。 |
| 原件与权限 | 隔离库模拟历史源、批准、角色、站点和归档介质。改动字节同时重算 SHA、隐藏原行、逐字段改动批准引用共 16 个反例，均未采用损坏原件。真实宿主验证跨租户和无读权等 404 字节同体。普通数据库成员从取锁前切换，实跑服务并撤组，HTTP 会话试验与角色试验分开。 |
| 未测 | 没有物理断网、重启进程故障注入、真实交付批准、网络发送、WMS 新采纳、浏览器、生产迁移或全量回归。未单跑 Space.IntegrationTests 和 RuntimeProbe 宿主，清单变更静态核对，实际前滚和完整安装后的原有写入由 CP6.Tests 覆盖。未执行远端采用、Actions 或部署。 |
