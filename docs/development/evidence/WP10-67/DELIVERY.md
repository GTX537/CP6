# WP10-67 甲段　仓库确认未收与迟到原包

基线 `242bb11672d79ba72e8fe6df1e24964c4f5d40c3`。本段只交付仓库核实、出证、按操作号查证和迟到包拦截。无自动解封、实际重发、库存写入、采用代办或 Runtime 晋升。原 WP10-50 和 WP13-09 分别在 #1511、#1607 采用。前卡的生产批准和发送限制继续有效。

## 办理与恢复

仓库接口位于 `/api/wms/warehouse/{warehouse:guid}/space-adoptions-v1/non-receipts`。POST 出证，POST `/resolve` 只核对登记，GET `/{operation:guid}` 按出证操作号查回。两个 POST 使用同一封闭正文和一个与 OperationId 按 UUID 值相等的 Idempotency-Key。原消费号 ConsumerOperationId、DeliveryId、AttemptId、PrecheckId、Alias、RawSha 和 ByteLength 必须与源端原件逐项一致。操作号不得等于消费号。未收时无需 Canonical。

仓库先核当前全仓读权，再定位交付。复用源端的封存、交付槽、尝试和激活双向日志、事件链及 CLAIM 原日志。仓库重读原定义、完整成员、前检及其原键输入和结果，按同一业务槽核收件。证明保留原字节、长度和摘要、租户、环境、沙箱、站点、仓库、目标引用、成员及前检摘要、原消费定位、CLAIM 号与修订、事件摘要、独立批准引用及代次、经办人和版本。原定义、前检与原信封可按这些定位重核。时间、客户端标记、另一个别名均不能证明未收。签发时核的是历史认领依据，不用已到期的旧批准发放今天的发送权。

| 仓库答复 | 首次办理 | 已经发出且结果未明时重试 |
|---|---|---|
| CERTIFIED，Effective 为真 | 仓库保存证明号，原消费号和业务槽已封闭。源经办人只能查原交付 | 同号同体返回同一份，核对编号、原内容和代次后结束本次出证 |
| HISTORICAL，Effective 为假 | 原证明只供查核，旧包仍受阻。仓库及源负责人补档或核换版 | 保留原号，恢复可读性后重查。依据已换代时按原链处理，不复用旧证 |
| RECEIVED | 按返回的 CanonicalId 到原仓库前检查看收件、采用或封闭决定，无未收证明 | 先查原证明号和原收件号，以已提交原决定为准。不得再发原包 |
| NOT_REGISTERED 或登记前拒绝 | 仅核对接口可报未登记，未承诺可提交。明确前检已失效时核对新旧依据 | 继续保留原号，再核登记情况。无法确定时由仓库负责人复核原件，其他交付照常办理 |
| 400、同号异体或另一证明先胜的 409 | 核原号、原体、原 CLAIM。录入错误在确认未登记后更正。已封闭的代次查原证明 | 先查原键，异体不得覆盖。权限不足先恢复，不把冲突当成交付的终态 |
| 404、无权、跨仓或子键查无 | 核仓库、原号和读权，交由具权人员按原号查 | 原号保留，未查到不能清号或重发。撤写权不影响有读权的人查证 |
| 明确回滚、40001 | 40001 整笔重试。确定回滚才允许同号同体再办 | 先查历史尝试的原键，只有确认没有已提交结果才原号同体再试 |
| 503、来源缺档、超时、断线、提交失答 | 保留原号和正文。先查出证和消费两号，负责人恢复原件或权限后再核 | 同左，不换号绕过，查无不作未收。无法恢复时保留本交付待核并交两侧负责人核档 |

本段不提供页面。表中的编号处理是操作说明，浏览器持久化和多页签验证留乙段。查证使用当前读门和已提交日志，核对原 CLAIM、字节及当前前检后才报告有效。即使有效，RedispatchAllowed 仍为假。原包先收时只回当前可披露的 Canonical 定位，采用结果仍由原生入口核实。旧包被挡后源端现有 QUERY_ORIGINAL 仍可能显示 UNKNOWN，不会替仓库写决定。

## 决定点与持久化

- 新出证沿 OperationsOwnerV1 的 ReadCommitted 取得认证根、Location 业务及主数据图、全仓权限、Scope 围栏和租户 Target Hold。等锁后先查同号，再核独立办理权和源读权，复核已提交原件、收件号、业务槽、屏障和当前前检。证明行同时是旧包屏障，与 Main 原键及审计一次提交。提交前核行、日志、权限和围栏。回滚不留屏障。
- 收件先解码，沿同一写锁顺序至 Target Hold。已收原号走原表、原字节和定位的披露回放。新到达按消费号或业务槽核屏障，再核原有同槽、定义和前检、space-receive、绑定及批准。仅新收件开 EI，写入原件和日志，最后复查授权。相同内容换块、换号或别名都不改变槽。槽由租户、源系统及命名空间、站点、发布引用及版本、目标组成，不按仓库或库位整批封闭。
- 查证 GET 走 Location 读图和原披露门，只读已提交证明及日志、精确目标和当前原件。核对 POST 用同一读图再取 Target Hold，经原号回放或核未登记条件。两者均不写证明或 EI，也不倒取源端模型、交付头或批准写锁。现有 Target 事务内登记随保存点回滚，锁等待后用新的语句快照。
- Core 前滚 `20270126100000_SpaceNonReceiptV1` 紧随 `20270125100000`，仅加 non_receipts、索引、指向 Main 日志的延迟外键和原 immutable 触发器。租户加操作号唯一，租户加交付及认领号唯一。旧收件不回填。源端事件的独立批准代次与 CLAIM 修订分列。乙段必须在外层重新核对新授权及其对应的有效原证，不能改写业务信封或让旧代复活。
- 沿用 2 MiB 信封及 2,000 成员上限，两个 POST 只传定位和摘要，宿主上限 16 KiB。仓库在数据库内按原号及槽的索引核对，成员按整份定义和前检比较，不逐个外呼。原日志恢复仍随该交付的尝试和观察数增长。没有新增跨交付扫描或持锁文件读取。

## 逐入口权限

每项涉及的模式都要 USAGE，实际读取表需 SELECT，执行函数需 EXECUTE。表锁 SHARE、SHARE ROW EXCLUSIVE 另需 UPDATE，行锁 FOR SHARE、FOR UPDATE 需 SELECT 和至少一列 UPDATE。只锁不读的图表不因本卡加授 SELECT。

| 身份和入口 | 顺序及权限 |
|---|---|
| 全部 HTTP 的宿主准入 | PrivacyRestoreAdmissionMiddlewareV1 在认证前使用 pg_catalog.pg_database、current_database()、shobj_description(oid,text)。恢复标记存在时，目标另读 cp6_privacy_disposition_v1.restore_admission，源控制库持认证根到序列化结束，读 cp6_scope_authorization_v1.environment、cp6_privacy_disposition_v1.restore_epoch、restore_outcomes，两库用 inet_server_addr()、inet_server_port()。条件权限仅给恢复身份。恢复门故障 503，先恢复再查号。 |
| 登录、会话及 IAM | 读 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，浏览器会话族另读 Sys_BrowserSessions，cp6_authentication_v1 的 access_sessions、session_evidence、interactions、identity_admission_revisions。非浏览器设备按原门另读 T_ClientDevice、T_WmsFeatureFlag、device_versions、device_policy_versions，共享快切另读 shared_windows。执行 cp6_authentication_v1.acquire() 及内层 cp6_platform_admin_guard_v1.acquire()，后者模式需 USAGE，root 需 SELECT、UPDATE(revision)。读 Sys_Dept、Sys_Roles、Sys_UserRole、Sys_RoleMenus、Sys_Menus、Sys_MenuAction、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm。 |
| 仓库查证 GET | 宿主、认证根、Location 图 SHARE、Location/query 与 Warehouse/query 全仓范围、按仓库和证明号读 non_receipts、Main 日志、精确定义、站点及锚点、源档、仓库原件和当前前检，最后复核会话和权限。无需仍持出证动作或源端发送权。 |
| 仓库核对 POST /resolve | 同 GET 的读门，先取 Target Hold。已登记同体走同一查证。未登记时另验 space-certify-missing、仓库层级控制和 space:model:read，核对原件和可见收件。不持写围栏，不承诺下次提交成功。 |
| 出证人 POST | 宿主、认证根、Location 两图 SHARE ROW EXCLUSIVE、全仓范围、Scope、Target Hold。原号已有结果先按读门核对。新增效果必须有 wms-warehouse/space-certify-missing 和仓库层级控制、space:model:read，复核原件与前检。追加 non_receipts 业务列和 cp6_main_owner_v1.operations，后者沿原认证触发器。提交前复核原记录、权限和 Scope。动作在 WmsPermissionSeed.OwnerActions 单独登记，不给角色默认授权。 |
| 收件程序 | 内部 ReceiveAsync 无新增 HTTP 权限。写锁、全仓门及 Scope 同上，已收回放保持原路径。新到达额外 SELECT non_receipts，旧代直接拒绝。未封闭者沿 WP10-50、WP13-09 原 space-receive、批准及撤销持锁、EI 读写、intakes、deliveries 和 Main 日志写权。EI 涉及 cp6_execution_v1.intents、aliases、bindings、actions、observations 和 intents 行锁。未收出证不需要 EI 写权或外部保护。 |
| 源端 | 甲未新增源端 HTTP、发送服务或后台身份，原查询仍按 WP13-09 的原始读门和交付结果语义运行。仓库三入口均在 Controllers/Wms，未走 SpaceAuditActionFilter，不需为本段额外授 Space_AuditEvent 的 INSERT 或 cp6_cp936_length_v1(text) 的 EXECUTE。原 Space HTTP 写入口继续要求 public.USAGE、这两项及开始和结束审计，结束失答按源原键查。 |

### 锁与函数的内层依赖

- Location 图由 OperationsOwnerV1.GraphTableNames 按 EF 映射排序。业务表为 T_Order、T_OrderDetail、T_OrderProcess、T_OrderMaterial、T_OrderProcessNote、T_WorkOrder、T_WorkOrderProcess、T_WorkOrderMaterial、T_OutboundOrder、T_OutboundOrderDetail、T_Stock、T_StockTransaction、T_WmsSequence、T_MesSequence、T_ShippingPackage、T_MaterialShortage、T_ProductionResult、T_InboundOrder、T_InboundOrderDetail、T_InboundReceipt、T_InboundReceiptDetail、T_StockTake、T_StockTakeDetail、T_DefectRecord、T_QualityInspection、T_QualityInspectionItem、T_QcInspection、T_QcInspectionItem、M_Machine、T_MachineDowntime、T_OeeDaily。主数据表为 T_WmsRoleScope、T_Location、T_Warehouse、T_OutboundRoutingRule、T_ProductProcess、T_ProductMaterial、T_ProductMaster、M_GenericCode、M_DefectCategory、M_InspectionTemplate。
- 全仓门读 T_WmsRoleScope、T_Warehouse、T_Location、cp6_warehouse_draft_v1.warehouses。部门范围 2–4 另查 cp6_operations_owner_v1.department_mappings 及 Sys_Dept 健康树。站点要 space-site/query 范围 5，Space_Site、cp6_physical_site_identity_v1.heads 和 versions 需读及 SHARE 锁权、payload(jsonb) 和触发器目录。旧仓按唯一明确的站点关系定位。
- Scope 只读 cp6_scope_authorization_v1.environment，fences 的 WF_AUTH 行 FOR UPDATE。writers_ready() 查 pg_trigger、to_regclass、current_setting 和 before_authority_change 的登记。Target Hold 用 current_setting、hashtextextended、pg_advisory_xact_lock、set_config。原件核验涉及 pg_current_xact_id_if_assigned、pg_current_xact_id、sha256、encode、convert_from 及 JSON、数组函数。
- 读 cp6_space_gate_v1.bindings，cp6_space_publication_v1 的 seals、targets、outbox、source_refs、commands、deliveries、delivery_attempts、delivery_activations、delivery_observations、delivery_events，cp6_main_owner_v1.operations，cp6_wms_space_target_v1 的 definitions、prechecks，cp6_wms_adoption_v1 的 intakes、deliveries、non_receipts。使用封存原件，无需当前设计投影和 job_inputs。源端真正发送前仍须按 WP13-09 执行独立当前性、job_inputs、批准及撤销检查。
- 当前前检按原路径读及 SHARE 锁 Space_Floor、Space_Location、T_WmsBin、cp6_location_draft_v1.locations、cp6_location_control_v1.controls，查 pg_stat_xact_user_tables、pg_locks，解析 cp6_location_hierarchy_v1。含 CREATE 时另核 Location/add、创建范围和层级控制，按原路径锁仓库和库位草稿、层级 heads、versions，读 consumer_fences，用 cp6_location_draft_v1.ready() 及内层 cp6_location_hierarchy_v1.ready()，查 information_schema.columns、tables 及 pg_class、pg_attribute、pg_index、pg_trigger。登记消费表及 T_InkLot、T_BarcodeAlias、T_InboundOrderDetail、T_InboundReceiptDetail、T_RmaDetail 需 SHARE 锁权，reserve_code 读 T_Location 和这些表。只读查证不获实际创建权。
- 迁移按 deliveries 的直接 ACL 给读组 SELECT，同时有 INSERT 的组才可追加证明业务列。recorded_xact 由数据库写入，owner 为固定生成列。普通成员只通过组继承，PUBLIC 不授。复用 cp6_main_owner_v1.immutable()，不新增函数。已按 pg_trigger、pg_proc、FULL JOIN、CATALOG_UNPROVEN、prosrc 核对，SpaceAdoptionStoreV1.RequireCoverage 精确核三项既有触发器，不枚举新表。Core 目录只新增一个触发器和迁移号，依赖投影无变化。

## 原验收与剩余出口

| 原验收及依赖 | 甲段覆盖 | 剩余工作及归属 |
|---|---|---|
| 正向一，证明查回、同内容重发和最多一次收件 | 证明按独立操作号查回；已提交决定禁止原代再到。测试覆盖换分块、别名、换号、同槽和并发。 | WP10-67 乙核有效原证、独立外层新代授权、原字节不变的 REDISPATCH_SAME_CONTENT 及其与旧包的最终竞争。 |
| 正向二，已收或采用优先和失答恢复 | 先收后出证返回原 Canonical，已采用情况依旧按原决定查。未收证明失答按出证号恢复。 | 乙接源端续办的原号恢复、跨身份页面查回和断线处理。 |
| 反向一，查无、无权、超时、缺档、暂写、错配不放行 | 查无和撤权同体，原号、原文和认领日志必核，暂写不可消费。甲所有答复均无重发许可。 | 乙在发送最终决定点重新核查，补发送超时、撤销及页面联验。 |
| 反向二，改号、改内容、失效或采用后不重发 | 同号异体拒绝，失效证明保留历史，旧包继续被挡，已收原号可回放。 | 乙验证新代只用一次及已采用后不得重新发送或应用。 |
| 前置 WP10-50、WP13-09 | 已采用原生仓库收件、采用及固定交付链。未改已采用迁移、原消费号和信封。 | 原有未证的生产发送、真实外部保护、公开续批和停止、容量、掉电等限制保持。 |
| 生产条件 WP13-18 | 无生产签发或发送服务。 | 独立 SOURCE_DELIVER 签发、撤销、执行保护和正式宿主装配。 |
| 直接下游 WP14-08 | 仅本仓隔离 PostgreSQL。 | 跨域撤权、Unknown、迟到、原结果和恢复链实证。 |

甲独立复核通过且远端采用后才可派乙。乙预估需 8,400–9,900 有效秒，其中源端与新代约 4,500–5,200 秒，页面、原号恢复和联验约 3,900–4,700 秒。仍按整卡实际工时余额由主总控重核，本次不延时、不关整卡。

## 本机验证

证据根 `D:/CP6-test-artifacts/WP10-67/a-20270101T031749Z/`。times.txt 记录每步排队、取得锁后的开始和退出，run.ps1、release.slnx 记录入口及十项目。每步经 heavy-guard，HEAVY_WAIT=14400，Release /m:2，已有资产 --no-restore，默认编译服务并在同一步 shutdown。数据库按组隔离在 PostgreSQL 18，端口 55850–55859，--no-build --jobs 1，单组限时 900 秒。TRX 均在各组 results/p001.trx。final-code.txt 记录最终代码的 Git 对象，verified-cases.json 按用例去重。

- red-build、red-fixture-build、catalog-build、green-build、final-build 均零错误，警告依次为 321、244、321、321、321。首次构建后发现测试用的发布对象未装认领来源，改用已有 PeerPublisher 再编译，测试夹具原因重编一次。其余构建分别用于迁移目录生成、目录嵌入与首轮完整探针、仓库过滤及补充探针。未关闭编译服务或限核。
- red 只跑 WP1067_B_HTTP，真实封存和认领后首次出证预期 200、基线实际 404。first 的 HTTP 和并发同体两项转绿。catalog-out 运行生成器，目录只增触发器和迁移号，身份依赖投影与基线相同。生成目录 catalog 已存在，批处理在执行比对前停止，后用独立 catalog-check 目录执行实际比对。
- 初版 cd、a、b 各通过 4、3、3 项。最终按仓库在 SQL 过滤证明，跨仓屏障返回隐藏结果，保存点释放测试改在写入之前建立内层保存点。受影响的路径在最终候选复验。迁移、授权 SQL 和迁移用例均无变化，沿用 cd 的 WP1067_D_forward_migration 一项。

| 证据组 | 实测覆盖 | 通过数 |
|---|---|---:|
| a-final | 双连接实际锁等待，收件先胜、证明先胜、同体竞争、异体竞争。核原生采用、换号、别名、分块和回放。 | 4 |
| b-final | 真实 HTTP 与 no-store、跨仓和撤权、跨租户隔离、错前检或成员、错原文、缺认领及归档故障、批准引用逐项错配。 | 4 |
| tail-final | 第二写失败、40001、丢提交回包、两连接保存点、同根双序、普通组读写及撤组、无关发布及换版。 | 4 |
| cd 复用 | 上一 Core 版本迁入后旧原件逐行摘要相等、直接授权、PUBLIC 和纯成员无直授、撤组失权。 | 1 |
| catalog-check | Reviewed_catalog_matches_packaged_migrations、Identity_dependencies_match_the_reviewed_definitions。 | 2 |
| permissions | WmsPermissionAttributeTests 整类，含按动词和模板登记的读写入口。 | 3 |
| race | SpaceTargetAdoptionRacePostgreSqlTests.cs 第 76、166 行，两人不同前检收敛、登记后拒绝与登记前失效。 | 2 |
| intake | SpaceTargetAdoptionIntakePostgreSqlTests.cs 第 15、52 行及 SpaceTargetAdoptionHttpPostgreSqlTests.cs 第 13 行，原收件、同槽别名、原号和不可见子键同体。 | 3 |

合计按用例去重 23 通过，0 失败，0 跳过。新增 13 条、目录 2 条、权限 3 条、直接回归 5 条。生成模式和首轮重复覆盖不计入。

**验证边界。** 隔离库使用真实 Core 和 Space 迁移、原操作日志、双连接事务、WMS 收件及采用、真实宿主请求。独立签发、撤销、保护应答由既有测试来源模拟。原件缺损、第二写异常、40001、提交回包丢失均为受控注入。未验证真实断电断网、实际外部签发、真实库升级、跨域部署、页面和全量回归。未执行 Actions、推送、开 PR、合并、部署、发包。分支留给本机主总控独立复核，尚未远端采用。
