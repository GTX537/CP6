# WP13-07 导入队列到实际提交的原子应用

## 甲段交付边界

本段登记号 WP13-07c，分支 `codex/wp13-07c`，基线 `3c1006c77e222beabcdab18a47de5e2addd8e3d2`。依据 [任务定义](../../task-definitions.json#L34443) 的 “Unknown 查询原 job/key”、[导入合同](../../../design-handbook/modules/SPACE-IMPORT-01.md) 和前卡 [WP13-06](../WP13-06/DELIVERY.md)。

设计员确认过一次导入后，后台可能已经提交了货架和来源，却在写作业步骤前断线。本段让原确认链接 `GET versions/{versionId}/excel-cad-matches/{matchJobId}/confirmations/{applyJobId}` 直接核对已提交的原件并返回那一次的结果。查不清时保留作业进度，结果留空，不表示已经回滚。

本段只读。排队、审核、冻结、续租、旧确认、后台写入和补偿的行为不变，没有新增路由、公开字段、权限动作、迁移或数据库对象，也没有改页面。不回填检查点，不修改作业状态或来源。整卡尚未完成，后续各段见“剩余出口”。

## 查回规则

实现在 `CP6.Space.Infrastructure/SpaceExcelCadApplyReadback.cs`。按序核对：

1. 沿用导入预览的读权和会话门，另开 Serializable 事务。调用方已有事务或未保存改动时答 409，避免把未提交的自写当成结果。
2. 按版本、来源、模型和作业类型定位原应用作业，核模型模式和站点。网址里的匹配号不属于这次应用时，等同没有这个子资源。
3. 核原载荷字节与输入摘要，按匹配号和制品摘要重算批次号。
4. 取该作业全部已成功或复用的应用步骤和该批次。每个检查点核封存摘要，全部记录逐字段相同才合为一份，不按时间取最新。
5. 核原结果、批次、申请人、申请与应用时间、前后楼层版和内容版、计划摘要、有序历史、来源关联，再重读原匹配作业和匹配制品，核文件摘要、内容摘要和三项条数。
6. 提交前再核一次会话，然后返回。

计划摘要要重新解析工作簿和映射才能重算，本段不重算，只核批次的请求摘要、变更摘要与结果中的计划摘要三者相等。查回不读取映射、模板或当前匹配预览。

| 已授权后的原件 | 处置 |
|---|---|
| 检查点与批次齐全且一致 | 返回原结果。 |
| 没有检查点，批次、响应、历史和来源一致 | 返回原结果，作业状态照实显示 Running、DeadLetter 等。后台进度与业务结果可以不同。 |
| 两样都没有 | 保留作业状态和错误，结果为空。 |
| 批次属于同一匹配的后一次应用作业 | 第一次作业失败后可以重新确认，批次号由匹配和制品决定，因此两次作业共用。完整核实批次确属后一作业后，前一作业仍答自己的失败状态和空结果，不借用后一作业的结果。核实不了则 422。 |
| 新版检查点没有批次 | 422 `SPACE_EXCEL_CAD_APPLY_ARTIFACT_INVALID`。新版协议先提交批次再写检查点，只剩检查点说明缺原件，不能推定成功。 |
| 不是 JSON、摘要不符、缺必需字段、重复字段、空值或任一项错配 | 同上 422。错误只说明哪类原件不可用，不带原始内容和存储路径。 |
| 来源已不指向原批次 | 找到同一作业、同一历史摘要的撤销批次时仍返回原结果，否则 422。撤销不否定“当时写入了什么”。 |

### 三代记录所需字段

| 载荷 / 结果 | 批次要求 | 结果要求 |
|---|---|---|
| 1 / 1，首版应用 | 客户端号等于匹配作业号，租约、原内容版、变更摘要均为空。请求摘要等于计划摘要。 | 不得带历史摘要和条数。只剩检查点时仍可读，因为旧协议没有封存历史。 |
| 2 / 1，加入编辑租约之后、封存历史之前（960257cf2） | 同上。 | 同上。 |
| 2 / 2，当前协议（f782e2653 起） | 客户端号、租约、原内容版与载荷一致，变更摘要与请求摘要均等于计划摘要。 | 历史摘要和条数必填，并与 `ComputeHistorySha256` 重算结果一致。 |

载荷 1 配结果 2、新版批次配旧版响应、旧版结果带历史字段都会拒绝。

### 共用比较

`SpaceExcelCadApplyProof` 只比字段，不读库。后台 `ReadBatchReplayAsync` 和 `ValidateResult`、补偿的 `ValidateResult` 改用同一组比较，原有条件一项未减，也没有把查回的放宽条件带进写入端。后台仍只接受当前协议，仍要求来源当前指向该批次。

### 可见差异

原 GET 在无动作权限时答 403 问题详情，在匹配号不符时答 422，在菜单停用后仍答业务内容。现与同控制器的审核查回一致：无权、撤权、停用、异租户、异站点、不存在的版本、匹配号和应用号都答相同的 404 正文与 no-store。动作过滤器拒绝时不再写 `space.permission.check` 审计，这是现有 `HideDeniedResource` 入口的共同行为。进入动作后的读审计保留。

读取现在要取得认证根，会等待正在提交的后台应用，并在冲突时最多重试三次，仍冲突答 409，可按原编号重查。

## 逐入口权限清单

唯一入口是上述 GET。表名省略模式时属于 public，各模式需要 USAGE。

| 次序 | 表、函数、锁和条件 |
|---|---|
| 认证之前的恢复准入 | Program.cs:3910 的 `PrivacyRestoreAdmissionMiddlewareV1`。普通库需要 pg_catalog 的 USAGE、pg_database 的 SELECT、current_database() 和 shobj_description(oid,text) 的 EXECUTE。不可核时答 503、no-store。 |
| 带恢复标记时 | 另读 cp6_privacy_disposition_v1 的 restore_admission、restore_epoch、restore_outcomes 和 cp6_scope_authorization_v1.environment，并用 inet_server_addr()、inet_server_port()。只给指定的恢复身份，不授普通业务角色。本段未接触恢复库。 |
| 登录与会话 | Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，cp6_authentication_v1 的 access_sessions、session_evidence、interactions。关联浏览器族时另读 Sys_BrowserSessions。设备分支沿用原条件，本段未改。 |
| 动作过滤 | 登记动作 `space:model:read`，见 SpacePermissionAttributeTests 的只读清单。 |
| 读审计 | `AuditRead = true`，动作结束后向 Space_AuditEvent 追加一条。需要 public 的 USAGE、该表 INSERT、约束函数 public.cp6_cp936_length_v1(text) 的 EXECUTE，走独立审计上下文。写入失败不改变读取答复。POST、PUT、DELETE 的强制开始审计不适用于本入口。 |
| 认证根 | 事务内 cp6_authentication_v1.acquire()，内层 cp6_platform_admin_guard_v1.acquire()，两者 EXECUTE，cp6_platform_admin_guard_v1.root 的 SELECT、UPDATE。这是现有普通读门的锁，不是业务写锁。 |
| 当前权限 | Sys_Users、Sys_Tenants、Sys_Dept、Sys_Roles、Sys_UserRole、Sys_RoleMenus、Sys_Menus、Sys_MenuAction、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm 的 SELECT，按 EF 元数据解析实际表名。菜单须启用且动作已登记。 |
| 原件 | Space_Model、Space_ModelVersion、Space_ModelSource、Space_Job、Space_JobAttempt、Space_JobStep、Space_ElementCommandBatch、Space_ElementCommandRecord、Space_Artifact、Space_File 的 SELECT，加私有文件存储的读取。不取行锁，不写任何表。 |
| 当前性与内层函数 | 不适用。本入口不查预览当前性和冻结状态，不需要 cp6_space_gate_v1 的 heads 或 job_inputs，也不触发业务触发器。 |
| 结束 | 复核当前会话后提交只读事务。会话失效答 401。 |

锁次序：认证根 → 原件快照读取 → 会话复核 → 提交。没有楼层锁、编辑租约锁、作业行锁或冻结写门。

## 验收对照

用例都在 `CP6.Tests/Erp/SpaceImportCommitPostgreSqlTests.cs`，复用 Main 的隔离 PostgreSQL、真实宿主、真实后台作业和认证夹具。该夹具只在 CP6.Tests，任务定义里拟定的 IntegrationTests 路径没有 Main 宿主，因此放在这里。

| 要求 | 用例与结果 |
|---|---|
| 提交后、检查点前中断，换连接查回两次一致，补记后仍一致，无二次写 | `SpaceImportCommit_lost_ack_reads_one_committed_batch_before_checkpoint`。真实 COMMIT 后丢回包，作业 Running 时两次 GET 相同。比较场景、历史、批次、来源、步骤、作业和租约，续租时间除外。 |
| 模板和映射升级、永久冻结后不变 | 同上。提交后新增两版模板和一份映射，再封存冻结，结果相同。样本工作簿没有引用模板代码。 |
| 提交前和回滚后不得返回成功 | `SpaceImportCommit_uncommitted_or_rolled_back_batch_is_never_disclosed`。后台停在批次 INSERT 时第二连接读到空结果，租约到期使后台回滚后仍为空，借用已有事务答 409。 |
| 无两证、有效检查点、仅批次、坏 JSON、两证冲突、异作业、异申请人、错租约、错摘要、错版本、错来源、旧版缺字段 | `SpaceImportCommit_every_record_is_reconciled_and_undo_keeps_original`。48 处单点改动或缺件全部拒绝，3 种旧版组合可读，两证皆无时结果为空。另含撤销和重做后结果不变，原制品文件损坏时拒绝且不泄漏路径。 |
| 前后两次确认各答各的 | `SpaceImportCommit_failed_job_never_borrows_the_batch_of_a_later_confirmation`。租约过期使第一次失败，同一匹配重新确认后成功，前一作业的答复不变。后一批次损坏，或前一作业另有成功检查点时拒绝。 |
| 切换身份、撤权、跨站、无权与随机号同体 | `SpaceImportCommit_hidden_objects_answer_alike_before_any_evidence_check`。逐字节比较状态、正文、内容类型和 no-store，并在原件已损坏时验证先隐藏。大写编号按值匹配。 |
| 普通成员、撤组 | `SpaceImportCommit_ordinary_group_member_reads_with_listed_grants_only`。在取锁前切换为仅继承组权限的角色，逐张撤去“原件”一行十张空间表的 SELECT 都会失败，撤组后失权。 |

XI01–XI08 本段不逐项宣称通过。与本段有关的是 XI05、XI08 中“冻结或来源变化后原记录仍可读”的部分，其余由后续各段对账。

## 验证

证据在 `D:/CP6-test-artifacts/WP13-07/a-20261230T055129Z/`，各步骤经 heavy-guard 排队，Release、/m:2，测试 --no-build、--jobs 1，隔离 PostgreSQL 18，端口 55952–55999。

| 步骤 | 结果 |
|---|---|
| build-red、red-lookup | 仅加新用例。5 项全部失败，原因依次为：断线后结果为空，借用未提交事务未拒绝，只留批次时结果为空，权限清单不成立，隐藏答复不一致（匹配号不符和菜单停用时答 422，撤权时答 403）。 |
| build-green、green-lookup | 56 项通过：新用例 5，控制器 6，权限清单整类 45。 |
| build-reconfirm-red、reconfirm-red | 自查发现重新确认会让前一作业误答 422，补用例后 1 项失败，得到复现。 |
| build-final、green-final | 最终代码 60 项通过，无失败和跳过：新用例 6，指定的后台应用两个方法共 3 例，控制器 6，权限清单整类 45。 |

逐项拒绝的用例在红态停在“只留批次”的首个断言，48 处改动没有各自的红态记录。

模拟与真实的界线：CAD 解析结果、站点、工作簿、扫描和提供方许可是测试夹具。后台应用作业、数据库提交、丢回包、回滚、撤销和 HTTP 登录是真实执行。普通角色用例在服务层运行，主体固定，会话确认由夹具代替。HTTP 数据库身份没有做最小授权实测。

未测：全量回归、SQL Server、真实历史库中的旧版记录、大批量历史的查回耗时、真实 CAD 与许可、浏览器页面、发布和远端流水线。旧版记录由当前记录按旧协议改写得到。

## 剩余出口

| 段或任务 | 承接内容 |
|---|---|
| 乙一 | 固定 proposal、审核后继、来源、受保护绑定、模板版本、原字节与摘要。样本未覆盖引用模板代码的导入，由本段补。 |
| 乙二 | 审核后的预览再确认，排队与实际提交双门、冻结竞争和原子性。目前审核后的后继和原预览都不能确认，由乙二接通。 |
| 丙一 | 旧 CAD 人审、补偿与重试收束到同一永久冻结门，排队后冻结、旧号原查和同键恢复。原键过期后提示换键的旧写侧行为也在这里解决，结果未知时不得换键。 |
| 丙二 | 页面显示“后台未完成但已写入”和查回错误，原号恢复，OpenAPI 与 SDK，XI01–XI08 对账。查回的 422 沿用原合同的 `rebuild-match-artifact` 提示，页面不应据此引导重新导入。现页面只按作业状态触发完成事件，本段没有改。 |
| WP14-07 | 真实 CAD、许可和 OA 决定下的采用闭环。 |
| WP14-08 | 跨域撤权、未知和迟到恢复专项。 |
| WP14-09 | 兼容迁移和旧写者切换演练。 |

乙一、乙二可直接使用的接点：`SpaceExcelCadApplyProof` 的三个比较函数，以及 `ReadCommittedAsync` 的独立快照读门。新增结果版本时要同时补“三代记录所需字段”和对应反例。

## 乙一交付边界

本段登记号 WP13-07e，基线 `e099bebccbd158ebc5c577f475a6530133b9232c`。承接上表乙一的原提案、版本与摘要固定。沿用 WP13-06 的资格和审核规则，含审核的后继及已有审核后继的原预览仍不开放新确认。未新增路由、权限动作、数据库对象、迁移或页面，未写库存。甲段的“当前协议”指当时版本，以下补充新旧组合。

### 入口、权限与锁

以下为现有运行路径及本段增加的取证读集。表名省略模式时属于 public，所涉及模式需要 USAGE。隔离测试的建库、迁移、故障注入权限不属于普通角色。

| 入口 | 顺序及权限 |
|---|---|
| HTTP 共用前置 | Program.cs:3910–3911 在认证前走 PrivacyRestoreAdmissionMiddlewareV1。普通库需 pg_catalog 的 USAGE、pg_database 的 SELECT、current_database() 和 shobj_description(oid,text) 的 EXECUTE。带恢复标记时另需 cp6_privacy_disposition_v1 的 restore_admission、restore_epoch、restore_outcomes 和 cp6_scope_authorization_v1.environment 读权，inet_server_addr()、inet_server_port() 执行权，只给恢复身份。不可核答 503。 |
| 会话与身份 | 沿用甲段登录表、会话表、浏览器族和当前权限逐表清单。事务内 cp6_authentication_v1.acquire() 调用 cp6_platform_admin_guard_v1.acquire()，需两者 EXECUTE 及后者 root 的 SELECT、UPDATE。SpaceDesignWriteAuthority.cs:84–115 在同一事务核验当前主体、动作，提交之前再核会话。 |
| POST confirmations | SpaceExcelCadMatchController.cs:131–157 要求 space:model:edit，站点须可编辑，非外部主体。SpaceAuditActionFilter.cs:51–73、121–150 独立写开始与结果审计，需要 public 的 USAGE、Space_AuditEvent 的 INSERT 和 public.cp6_cp936_length_v1(text) 的 EXECUTE。开始失败答 503 SPACE_AUDIT_UNAVAILABLE，不进入动作。成功后审计失败答 503 SPACE_OPERATION_OUTCOME_UNKNOWN，保留请求，原键同体恢复应用号再查。 |
| 排队事务 | 先读并验匹配原件，Serializable 编辑授权 → pg_catalog.pg_try_advisory_xact_lock 楼层锁 → 锁内重读原件与冻结状态（冻结时只准有读权的原键重放）→ Space_EditLease 及楼层、内容前驱 → Space_IdempotencyRecord 与已有 Space_Job → 新受理取证 → 作业、原键记录同事务 INSERT。两表容量约束要求写入角色有 public 的 USAGE 和 public.cp6_cp936_length_v1(text) 的 EXECUTE。延迟触发器 frozen_queue 在提交时经 cp6_space_gate_v1.queue_guard()、job_version()、hold() 固定门修订与输入。定义者权限写 job_inputs，不向业务成员授内部表写权。 |
| GET confirmations/{applyJobId} | SpaceExcelCadMatchController.cs:160–180 的 space:model:read、隐藏资源、no-store、读审计及上文甲段全部权限和锁序保留。只核原件，不要求当前模板、解析器、映射、绑定仍然可用，也不要求编辑权。无新增或改动的控制器动作。 |
| 后台应用 | 不经 HTTP 登录、恢复中间件或控制器审计。领取与步骤结束读写 Space_Job、Space_JobAttempt、Space_JobStep，容量约束要求后台角色有 public 的 USAGE 和 public.cp6_cp936_length_v1(text) 的 EXECUTE。写设计前先核封存输入与已提交批次。Serializable 事务内 Main 认证根及 Sys_Tenants → 作业 FOR SHARE、领取与租约 → 楼层事务锁 → 复查原批次 → 原申请人 space:model:edit 和启用菜单 → cp6_space_gate_v1.heads 的 UPDATE(lock_xact)、job_inputs 的 SELECT → Space_EditLease FOR SHARE（需 SELECT 及表或至少一列的 UPDATE）→ 匹配制品文件及来源文件、来源行 → 设计、历史、批次和来源同笔保存。SpaceArtifactWriteTransaction.cs:118–155、165–185 沿用来源加锁前重核及提交前版本锁、申请人、租户、作业租约和编辑租约终检。当前时点使用 clock_timestamp()。 |
| 设计写集 | Space_FloorRevision、Space_ModelVersion、Space_ModelSource 读写，Space_ZoneRevision 读，Space_RackRevision、Space_RackLevelRevision、Space_LocationRevision、Space_LocationExternalBinding、Space_DesignAttribute 按工作表读及新增或更新。Space_ElementCommandBatch 和 Space_ElementCommandRecord 读及新增，批次登记结果。写批次、模型版本和来源等表时，后台角色同样需要 public.cp6_cp936_length_v1(text) 的 EXECUTE。实体行版本需要 cp6_storage_space.rowversion_v1 序列 USAGE。frozen_design 触发器调用 design_guard()、hold()，在已持版本门的同一事务内推进修订。 |
| 两道门共同读集 | 读 Space_Model、Space_ModelVersion、Space_ModelSource、Space_FloorRevision、Space_File、Space_Artifact、Space_Job、Space_JobAttempt、Space_ModelIssue，读取私有存储。系统标准 Excel 映射用固定内置版，租户版读 Space_ExcelMappingProfile、Space_ExcelMappingProfileVersion。读 cp6_space_gate_v1.heads、job_inputs。引用模板时读 Space_Asset、Space_AssetVersion，准确版本与所属模板 FOR SHARE 还需两表相应 UPDATE 权限。读 Space_LocationRevision、Space_LocationExternalBinding、Space_WmsAdoption；有绑定行时原解析器按站点读 Space_Site，使用宿主配置的适配器。后台文件锁与来源锁沿用 Space_File 和 Space_ModelSource 的 SELECT、UPDATE。 |

### 输入与兼容

| 输入及场景 | 处理和理由 |
|---|---|
| 新确认 | 以请求中的匹配号、制品号和内容摘要定位原预览。原预览的模板字段只有代码，准确版本在首次有效确认时确定。沿用租户模板优先、无租户模板才选系统模板的规则。模板发布发生在首次确认之前时，按确认事务看到的目录选版。 |
| 载荷 3、结果 2 | 固定匹配作业输入、匹配制品文件及摘要、提案、工作簿投影、编辑快照、双源文件和解析尝试、映射版本及定义摘要、CAD 预览制品及摘要、绑定证据和模板清单。逐模板保存归属、编号、版本号、版本标识、内容摘要，以及参数定义、格式和制品引用的独立摘要。计划摘要从带版本前缀的作业原输入摘要导出，查回无需查询今天的目录。结果、补偿、批次号和 HTTP 入参外形不变。 |
| 绑定 | 匹配制品中的货架逻辑编号、目标楼层和本版库位共同确定位置。正式绑定只允许原码、原货架、原外部身份重导，能改尺寸和格位。省略绑定行或重列原绑定时保留其来源。草稿中未正式采纳的外部编号可在同一批次内更正。排队和执行使用相同判断，只读空间侧采纳记录，不签发 WMS 决定。 |
| 旧预览和旧作业 | 缺版本化来源证据要求重新匹配，未落稿的旧作业不允许按现目录补证。原键已登记则仍返回原确认。甲段载荷 1/结果 1、载荷 2/结果 1 和 2 的历史查回保留，旧原件不改写。 |

三代载荷使用有确定字段和顺序的服务端序列化。读取时核原字节、输入摘要、必填字段和批次身份。丢失、空置、重复、追加字段或改写后再算摘要都不能借用旧结果。原预览承担完整成员、坐标、审核链和行内容的保存，作业以制品号、文件摘要、内容摘要和提案摘要绑定它。作业 JSON 超过现有 65,536 字符上限时，登记前拒绝，提示分批匹配。

确认发生 PostgreSQL 40001 或死锁时，从授权和原键开始重做整笔事务，最多三次。已经选定的模板清单不再按代码选择。后台沿用原作业输入和提交未明恢复，提交前的可重试冲突也从头核验。输入或租约问题与暂时竞争分开处理，原键过期时的旧提示仍留给丙一。

### 本段验收证据

证据根目录 `D:/CP6-test-artifacts/WP13-07/b1-20261230T094657Z/`。十项目 Release、/m:2、离线锁定依赖，每次构建和测试均经 heavy-guard。测试为 PostgreSQL 18 隔离库，端口 55471–55479，--no-build、--jobs 1，每组至多 4 个数据库用例。命令、等锁及返回码见 steps.txt、timing.txt，分组计数见各组 summary.json，逐例见 results 下的 TRX。

| 场景与用例 | 实测 |
|---|---|
| 固定模板，SpaceImportPinnedApplyPostgreSqlTests.cs:19–130 | red-template 四项失败。升版错写、同摘要修改参数内容仍写、旧作业无证仍写、撤回原因未说清。green-template 4/4。真实货架的 TemplateVersionId 仍是首版，层和位置各一次，批次和原号一致。改写固定版本、来源、绑定等六种损坏样本，即使重算作业摘要也不能匹配已提交结果。 |
| 来源和受保护绑定，同文件:132–190 | red-input 的实际来源修订已能拒绝，原 CAD 字节或映射变化漏拦。绑定首次造数把行版本触发器一并停掉，23502 属夹具错误。改为正常建位置后只模拟门修订相同，red-binding 单例复现同码覆盖。green-input 4/4，来源、版本、楼层、位置、批次和历史均核无改稿。 |
| 排队与门，同文件:192–347 | red-gate 已通过冻结和撤权，缺模板未阻止受理。pin-probe 验证升版和损坏通过，确认事务在末次会话核验注入 40001 时向外抛出。green-gate 4/4，含缺模板、无来源证据的旧制品、换 CAD 字节、保存后提交前失败、双连接不同编辑人竞争、40001 整笔重试和真实提交后丢应答，查回仍是一个作业、一份原键记录。冻结或撤权先胜时保留制品，原号分别查到 SOURCE_VERSION_FROZEN、SPACE_DESIGN_ACCESS_REVOKED。甲段未提交与外层回滚也未被当成结果。 |
| 甲段查回与权限，SpaceImportCommitPostgreSqlTests.cs:20、129、177、387 | green-lookup 49/49。原结果先于检查点查回、前后两次确认分离、历史记录与补偿、原号大小写及隐藏分支各 1 条。载荷一、二代样本显式移除三代证据，二代还单独核了配封存历史结果的组合。SpacePermissionAttributeTests 整类 45 条。 |
| 旧后台和资格 | green-worker 4/4。SpaceExcelCadApplyWorkerWriteAuthorityPostgreSqlTests.cs:21、25 的 Main 先胜和后台先胜、终检编辑租约，以及 SpaceImportPreviewPostgreSqlTests.cs:49 的资格未证拒绝。 |

最终 build-green 返回 0，242 个警告、0 个错误。最终候选总计 65/65，其中隔离 PostgreSQL 20 条、权限清单 45 条，无失败、无跳过。早期红态和同一测试的中间结果均未重复计数。确认事务、双连接、应用作业、文件字节、检查点、批次、历史和 PostgreSQL 提交均为实测。来源文件、CAD 上游解析作业与尝试、扫描和提供方许可由夹具提供。双人竞争在服务层核实际权限，主体与会话回调由夹具提供。40001 由 PostgreSQL 主动抛出，丢应答在真实 COMMIT 完成后注入。旧作业、映射漂移和同码绑定反例在隔离库构造，未取得真实历史库或外部采用回执。

未覆盖全量、SQL Server、生产 CAD/许可、真实 WMS、浏览器、最小授权角色写全链、大规模模板和耗时上限。未实测站点适配器变更、租户自定义映射原定义被修改、模板系统与租户同码、发布恰好与确认取锁并发、后台单独注入 40001。无真实部署、迁移、Actions 或远端发布。

### 乙一返工 WP13-07f

确认和后台均以本版库位编码定位候选，按逻辑编号核对采纳归属，再按匹配原件的 EditorLogicalId 核对货架。已绑定库位可改尺寸和格位，不能换码、改挂、停用或占用其他库位的正式外部编号。遇到冲突，按提示修正对应库位后重新匹配。两个仅在草稿中写反的主编号可整批互换。事务内先释放原主绑定，再写新归属，查回时历史包含中途已保存的货架命令。

绑定摘要保留版本、站点、适用的仓库和适配器，以及下列身份字段。三代载荷的其他字段和旧载荷协议不变。已提交结果仍按原批次查回，未执行的旧摘要与新规则不符时需重新匹配。

| 对象 | 保留字段与原因 |
|---|---|
| 草稿库位 | 逻辑编号、楼层、货架和编码确定导入目标。ExternalBindingState 区分受保护和未绑定库位，决定能否更正草稿编号。 |
| 外部绑定 | 行编号标识执行器和补偿引用的原行。逻辑编号、适配器、仓库、外部编号和主从关系确定谁持有哪个编号。来源行和来源文件不表示归属。 |
| 本次涉及的正式采纳 | 站点内的适配器、WMS 逻辑编号和外部编号确定外部对象，LocationLogicalId 和 BoundLocationCode 确定采纳时的位置。当前目录编码、状态、外部版本和状态哈希是观察值。其他库位的采纳仍参与编码和外部编号冲突检查。 |

本轮证据在 `D:/CP6-test-artifacts/WP13-07/f-20261230T133559Z/`。十项目 Release 构建通过，242 个警告、0 个错误。两个独立测试项目另行构建。按 TRX 逐例核对共 45 条通过，无失败、无跳过，未把上述乙一旧结果重复计入。命令及等锁记录见 steps.txt、timing.txt，分组计数和逐例清单见 verified-results.json。

| 场景 | 修复前与修复后 |
|---|---|
| 发布版克隆后重导、写回原编号、草稿互换、刷新目录 | SpaceImportBindingPostgreSqlTests.cs:16–29、113–163、178–282。red-reimport 四条均在确认时失败。green-reimport 4/4，实跑 PostgreSQL 快照克隆、匹配、确认、执行和查回，核对尺寸、逻辑归属、绑定和批次历史。 |
| 同码异位、改挂货架、占用他人正式编号、排队后外部身份变化 | 同文件:32–45、98–134、165–172。red-conflict 三条提示缺少库位，一条提前误拒。green-conflict 4/4，前三条拒绝排队，最后一条拒绝落稿，均未产生设计批次。 |
| 原有固定输入和最终门 | SpaceImportPinnedApplyPostgreSqlTests.cs:19–347。green-template 4/4、green-input 4/4、green-gate 3/3，确认后另插同码库位仍拒绝。 |
| 映射夹具和领域单测 | SpaceExcelCadMatchServiceTests.cs:1189–1427 改用系统标准映射和实际定义摘要。match-baseline 九条均因映射版本不存在失败，green-match 全类 16/16。green-unit 的 SpaceLocationRevisionTests 和 SpaceExcelDesignMetadataTests 共 10/10。 |

新用例的正式采纳记录和绑定仓库由隔离夹具提供，匹配服务全类沿用内存库。权限清单按约束和锁语句静态核对。本轮未运行全量、真实 WMS、最小角色全链或大文件持锁压测。

### 本段后续出口

| 段或直接依赖 | 原验收剩余范围 |
|---|---|
| WP13-07 乙二 | 接通审核后继再确认，核父子唯一性、审核竞争、最终写门和多项写入失败全退。当前证据不表示已接通校正后继。 |
| WP13-07 丙一 | 旧 CAD 人审、补偿与重试的完整永久门、原键过期和结果未知恢复。实测确认和后台应用持锁期间读取大文件的耗时及对并发编辑的影响。 |
| WP13-07 丙二 | 页面、原号恢复、OpenAPI、SDK 和 XI01–XI08 逐项对账。 |
| WP14-07（任务定义第 36654 行） | 实际 CAD、许可和采用闭环。 |
| WP14-08（第 37084 行） | 跨域撤权、迟到、重复和未知恢复。 |
| WP14-09（第 37521 行） | 兼容迁移和旧写者切换演练。 |

本次不登记整卡完成，不改变外部 Owner 的采纳职责。

## WP13-07g 乙二 · 审核后继的确认与应用

本段基线为 096fd137f414df639e31e4a82980c34ba5174fe3。上文的限制按各段交付时点保留。乙二接通逐行审核后的确认和应用，未改 WP13-06 的审核选项、原件字节和审核原号算法。未增加路由、请求字段、迁移、权限豁免、页面或 WMS 写入。

### 审核和确认的边界

- 原匹配没有人工审核时仍走乙一。根预览和中间预览一旦有在途或成功的审核后继，就不能据此发起新应用。保留原作业及其查回。审核作业在本行需要模板时记录当时的具体版本。原行缺证仍能审核或拒绝，确认不能拿现行版本代填当时的空缺。
- 逐行核对工作簿与原始提案，每行都须有决定。同一行多次审核取最后一次决定，保留此前的校正和全部理由。只写接受或校正且重新匹配后没有阻断的货架。拒绝时一并排除其层、库位、绑定、属性和模板，不以历史同码推断归属。全部拒绝、保留货架缺层、库位没有对应层、遗漏本次目标内的已绑定库位都整份停下。其他货架已有的绑定不要求重新导入。
- WP13-06 保存的审核后继内部确认位始终为假。GET 的可确认性另行核实，沿每次审核的父作业号、父制品摘要和行证据回到同一根的 CAD 资格。核对唯一成功的后继、原输入与文件、站点、楼层、工作簿和编辑快照，并复核参与审核的人员。GET 不代替排队和实际应用的写门。
- 审核后确认使用四代应用载荷。固定第三代的所有依据，另在 pinned.reviews 按原顺序保存每次的父作业、父制品摘要、行号标识、行证据、决定、理由、审核人、UTC 时间和前后值。输入摘要覆盖整个载荷，原批次算法和结果二代不变。未审核仍写三代，旧载荷不加空字段、不改写。模板在审核与确认间换版须重审。确认后新增版本不替换原版本，撤回或改写原内容仍会阻断。
- 后台先核原工作簿投影，再按原表和行号重放校正，毫米值不重复换算。整份校正投影与后继一致才筛行。货架写入、层级同步、绑定、元数据、来源、楼层和版本、命令历史及批次响应同事务提交。GET confirmations/{applyJobId} 对四代作业增加 reviews，保留原申请和应用结果。核对提交计数时排除拒绝行。历史结果不要求审核人现在仍可写。

### 入口、权限与锁序补充

甲段第 56–69 行和乙一第 124–137 行的已有清单继续适用。下列 HTTP 请求共用认证前恢复门、登录、当前主体、菜单、站点和会话终检。普通库需 pg_catalog 的 USAGE、pg_database 的 SELECT、current_database() 和 shobj_description(oid,text) 的 EXECUTE。带恢复标记的额外表、函数只给指定恢复身份，见甲段第 61 行。登录读 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，网页会话族另读 Sys_BrowserSessions。cp6_authentication_v1 下读 access_sessions、session_evidence、interactions。认证根与 IAM 需 cp6_authentication_v1、cp6_platform_admin_guard_v1 的 USAGE、两模式 acquire() 的 EXECUTE 和后者 root 的 SELECT、UPDATE。当前权限读集见甲段第 66 行。此链按既有 DesignV1 站点配置核准，无独立跨 Owner 范围申请或 fences 行锁。带恢复标记的 environment 只读。所有 Space POST 强制开始和结果审计，public 的 USAGE、Space_AuditEvent 的 INSERT、约束函数 cp6_cp936_length_v1(text) 的 EXECUTE。开始失败不进入动作，结果审计失败按原号查回。GET 沿用读审计和 no-store。

| 身份及入口 | 事务次序、读取和变更 |
|---|---|
| 审核人 POST excel-cad-matches | 既有读和编辑授权、站点 → 原键 → 未冻结草稿、来源、预检与解析 → 原父及后继 → 当前行模板 → 匹配作业和原键 → 会话终检。新增按需 SELECT Space_Asset、Space_AssetVersion，不取模板写锁。审核后继业务键与审核人无关。 |
| 设计读者 GET excel-cad-matches/{jobId} | 读权和站点 → 指定原件 → 当前来源、cp6_space_gate_v1.heads、job_inputs 和后继 → 仅对有资格的审核后继核父链、审核人、模板与绑定。涉及乙一两道门的原件和绑定 SELECT，以及私有文件读取，不取模板 FOR SHARE。资格消失时仍可查原记录。 |
| 审核人 GET review-operations/{operationId}、设计读者 GET files/{fileId} | 保持 WP13-06 的读门，原号只查本人记录，文件只读原件内规定的四种文件。无新锁或写入。 |
| 确认人 POST confirmations | 沿用乙一排队顺序。新受理在原键及已有作业核对后验父链、审核人当前读和编辑动作、模板、受保护绑定。模板和版本 FOR SHARE 需两表 SELECT、UPDATE。原键和作业同笔写入，容量约束与延迟触发器权限见乙一第 133 行。 |
| 后台应用 | 无 HTTP 登录和审计。乙一第 135、137 行顺序不变，Space_Job、Space_EditLease、Space_File、Space_ModelSource 和确切模板、版本的行锁需各表 SELECT、UPDATE。Main 认证根内同事务读取审核人的 IAM 与菜单，不再取得一遍认证根。按原 job_inputs 和 heads 核最终门，持有编辑和作业租约直到提交。 |
| 设计读者 GET confirmations/{applyJobId} | 甲段查回门与原件权限不变。先读权、站点和版本，再核原作业、载荷、结果、历史和原匹配，不申请编辑权，不查最新模板。 |

### 交给丙二的提示与操作出口

| 状态 | 第一次操作 | 此前发过且结果未明时 |
|---|---|---|
| 仍有未审行或阻断项、全部拒绝、缺层、漏绑定 | 提示工作表、行号或编码，继续逐行审核，必要时补齐后重新匹配。明确未受理的本次确认号可结束。 | 保留原号，先按原申请核对。不能用刷新后的内容重发原号。 |
| 已有审核后继 | 查看最新后继。后继失败时核旧作业状态，刷新后再审或重新匹配。 | 用原审核号查回审核作业，用原确认号同体恢复应用号。 |
| 审核人撤权、模板或来源变更、草稿修订变化 | 由仍有权限的设计员刷新草稿和来源、核对模板并重新匹配、审核。冻结版本改用可编辑草稿。 | 保留原号查旧作业。只有确定未写入才基于新预览另办。 |
| 租约丢失、暂时冲突、权限服务暂不可用 | 当前编辑者重取租约或服务恢复后重试。正文改变用新号。 | 保留原号、原正文，先查作业。失去读权的 404 不代表未登记，恢复权限后再查。 |
| 已受理、丢应答、结果审计失败 | 保留审核操作号和确认请求原号。已有应用号直接 GET，未取得时按原键同体恢复。 | 只按原号核对。原键异体或过期不能证明未写入，查历史作业与批次，不能盲目换号重发。 |
| 原批次已提交或作业已确定失败 | 查回原审核轨迹和批次，已提交不再执行。明确失败且没有批次时按错误原因处理。 | 同左。仅有空结果不能推断已回滚。 |

### 乙二验收证据

证据目录为 D:/CP6-test-artifacts/WP13-07/g-20261230T183620Z/。每次单独经 heavy-guard，十项目 Release /m:2，使用已锁定的离线依赖，编译结束释放服务。最终 build-green 242 个警告、0 个错误。隔离 PostgreSQL 18 用端口 55471–55479，--no-build、--jobs 1，每组最多四个数据库用例。命令、锁等待和返回码见 steps.txt、timing.txt，原件和摘要见各组 summary.json、results/p001.trx 和 verified-results.json。

| 验收 | 实测与证据 |
|---|---|
| 接受、校正、拒绝，重复确认及查回 | SpaceImportReviewedApplyPostgreSqlTests.cs:18–31、157–214、256–296。red-reviewed 的四条中三条在完整审核后仍不能确认，一条只有笼统错误。green-Apply 4/4。一套工作簿首次新增 R-001，保留 R-002 逻辑号、校正为 (2750, 30) 毫米。未匹配的 R-003 被拒，其无效模板不阻塞其他行，无货架、层、库位或历史记录。检查待执行和完成后的逐行审核，以及替换审核理由并重算作业摘要的反例。 |
| 竞争、原号和整批回滚 | 同文件:162–183、232–254、305–334。两个有编辑权的身份用不同连接竞争，非租约持有人被拒。确认真实事务第一次在提交前抛 40001，重试实际提交后丢应答，同键同体只恢复一个作业和批次。审核操作重放及查询指向同一后继。第二条命令用超长类型触发写入失败，原货架坐标、来源和空批次、层、库位、历史均已核。排队后再审导致旧作业拒绝执行，改 CAD 解析信息后新预览也不能确认。 |
| 失效、撤权、冻结和不完整 | 同文件:34–47、98–156、222–231。旧父、中间后继、未审的阻断行、审核人停用、审核后模板升版、草稿被改、永久冻结均未新建应用。保留货架缺层指明 R-002，拒绝导致遗漏绑定指明 L-002。probe-Guard 首次 3/4，停用账号被报成申请人暂时无法确认。改为在当前权限快照区分失效账号和暂时故障后，green-Guard 4/4，后台拒绝码 SPACE_DESIGN_ACCESS_REVOKED。 |
| 甲段查回及 HTTP 原权限 | green-lookup 4/4、green-hidden 47/47。SpaceImportCommitPostgreSqlTests 六条含真实提交后丢应答、未提交与回滚、失败后再次确认、旧载荷和撤销、隐藏对象及普通成员读权。SpacePermissionAttributeTests 整类 45 条。 |
| 乙一固定输入、原绑定及后台 | green-gate 3/3、green-template 4/4、green-input 4/4、green-reimport 4/4、green-conflict 4/4。含未审核模板确认后升版、撤回和内容变更，旧队列不补证，已绑定库位重导、身份冲突和排队后漂移。green-worker 4/4 含 PGT017 两种先后次序、终检编辑租约和 SpaceImportR1_reviewer_minimal_grants。 |
| 原预览和校正 | green-preview 4/4、green-correction 4/4、green-coords 2/2。含许可未知、普通成员、历史分页与撤权、并发审核、冻结、许可失效、米和英寸映射、默认值和空单元格、无单位图纸的人工毫米或米确认。 |

最终候选按 TRX testId 逐项核对共 92/92，数据库 47 条，权限清单 45 条，失败和跳过均为 0。SpacePermissionAttributeTests.cs:377–385 的三种路由在显示名中截成相同前缀，已核三个不同编号。红态和中间探针不重复计入。构建时的 13 个源码文件摘要记录在 green-inputs.txt。统计原件见 final-verification.txt。

新增用例实跑隔离库、工作簿、匹配和审核服务、原文件和制品、确认、执行器、申请人及审核人当前 IAM、来源、批次和查回。登录会话、站点访问、扫描、上游 CAD 文件与解析尝试、许可和冻结前的发布输入由夹具提供。并发确认用两个服务端连接，持有租约者获准，另一人不能借用租约。异常注入限定在隔离用例。未单独实测新审核链的浏览器与端到端 HTTP、真实 CAD 或 WMS、生产库、最小授权写角色全链、大文件长审核链压测、真实网络断线和后台独立 40001。未跑全量、SQL Server、部署、发包或 Actions。

### 乙二后的剩余出口

| 责任段或直接依赖 | 仍需覆盖的原验收 |
|---|---|
| WP13-07 丙一 | 旧 CAD 人审、补偿与重试，永久冻结和原号恢复，编号互换后撤销、已申请移除的绑定库位。核实大文件和长审核链在确认、应用持锁时的耗时。 |
| WP13-07 丙二 | 面板提示、原号恢复、OpenAPI 和 SDK 的可选 reviews 字段、XI01–08 及页面断线查回实测。 |
| WP14-07，任务定义第 36654 行 | 真实 CAD、许可和外部采用闭环。 |
| WP14-08，第 37093 行 | 跨域撤权、迟到、重复和结果未知恢复。 |
| WP14-09，第 37539 行 | PostgreSQL 兼容迁移和旧写者切换演练。 |

本次仅交乙二，不登记 WP13-07 整卡完成。

## WP13-07h 乙二返工 R1

开工提交为 `cb108d8b9bedf35b58801d9bb05c1310ba0dd04d`。本节修正上段的四代载荷、拒绝行裁定和父制品读取时机。未增加迁移、路由、请求字段或浏览器行为。

### 审核容量与行归属

- 尚未合入的四代应用作业沿用第三代固定依据和末份制品的编号、文件摘要、内容摘要。审核只增加 `pinned.reviewCount` 和 `pinned.reviewsSha256`，后者覆盖按原顺序以 Web JSON 序列化的全部决定。执行和查回核对原作业、制品、条数和审核集摘要，再从原制品取出明细。待执行和完成后的查回仍返回原顺序的 `reviews`。未审核三代不写这两个字段。
- 查看和受理审核时按正式 JSON 计长，已开始审核的工作簿按每个未审行至少再决定一次计算计数位。超出 65,536 字符时，预览关闭确认，并通过原有 `LastErrorCode`、`LastErrorSummary` 提示容量和分批办法。超限时可继续拒绝不应用的行，接受或校正后的选集仍超限则在入队前拒绝。缺失模板不代填版本，最终确认仍核实际序列化长度。
- 只以接受或校正后选中的现有货架逻辑号核遗漏。遗漏已绑定库位时整份停止，指出表、行、货架和库位。拒绝的货架及其层、库位、绑定、属性不写入，也不触发遗漏检查。层属性按业务键最后一个斜杠区分层号。两行争用同一目标时，拒绝其中一行不会消除匹配冲突，须改工作簿编码并重新匹配。模板换版时只需重新接受使用该模板的行。

### 权限、锁与恢复

HTTP 从认证前恢复准入开始，按第 56–69、129–137、218–227 行的登录、浏览器会话、认证根、IAM、站点及强制审计清单执行。普通库和恢复身份的权限仍分开。无新增范围围栏或业务表授权。以下列出本轮差异。

| 入口和身份 | 核对顺序与出路 |
|---|---|
| 设计读者查看匹配 | 第一次完整读门核原件、当前性和容量。对已逐行审完的当前末份，在两次读事务之间核父文件。第二次重新核读权、站点、末份文件、当前性、后继、模板、审核人和绑定。未通过资格检查不得新确认。 |
| 设计员提交审核 | 先查原键，按当前行决定后的选集检查容量。查看和审核有模板时读 Space_Asset、Space_AssetVersion，有绑定行时核站点绑定依据。仅容量落在楼层修订位数的边界时再读 Space_FloorRevision。上述表用 SELECT，无新增写锁。 |
| 确认人排队 | 原匹配和站点核对后，预查本人原键以免回放时重读父文件。新确认在进入写事务之前读父制品。事务内以实际原键、冻结状态、编辑租约、前驱和已有作业为准。新受理复核父链和审核人，再按原顺序取确切模板版本的 FOR SHARE 并同笔写入作业与原键。 |
| 后台执行 | 已提交批次仍按原输入恢复。新写入在后台事务之前核末份、投影和父文件。进入事务后按原锁序核认证根、作业、楼层、冻结、租约、来源和审核链，提交前终检。原有行锁需要 SELECT 和 UPDATE，不新增锁权限，不经 HTTP。 |
| 设计读者查回应用 | 原读门和原件权限不变。结果未形成时也核末份制品。已提交结果不以当前模板或审核人仍可写为条件。首次拒绝、未知结果重试及失权按第 229–238 行处理，未决时保留原编号。 |

父文件核验按摘要逐份读取，核前序决定、行证据、原投影和根图纸资格。事务内批量读 Space_Job、Space_Artifact、Space_File 和 cp6_space_gate_v1.job_inputs，核每份文件与作业的对应关系、摘要、唯一后继、申请人、时间和受理记录，再核不同审核人的当前权限。沿用 heads 和 job_inputs 的 SELECT，不向业务角色开放内部表写入。父文件核验不在认证根内进行，既有的 Excel、CAD 及预览来源核对仍保留。

### 300 行实测

隔离 PostgreSQL 18。真实工作簿含 300 个货架、300 层、300 个库位。第一行走审核服务，其余 299 行使用相同投影逐份生成接受决定、作业和制品，每个理由 500 个汉字。查看、确认、执行和查回走实际服务。用例 `SpaceReviewedScale_three_hundred_full_reasons_confirm_execute_and_read_back` 核对待执行及完成后的审核轨迹和每行坐标、尺寸、层及库位归属。末份制品 1,913,844 字节，四代载荷 3,115 字符。

| 操作 | 从认证根 acquire 返回到同一事务提交完成 | 持锁期间读取父制品 |
|---|---:|---:|
| 修复前查看 | 10,004.60 毫秒 | 300 份 |
| 修复后查看 | 两笔合计 254.41 毫秒，最长 149.85 毫秒 | 0 份 |
| 修复后确认 | 198.21 毫秒 | 0 份 |
| 修复后执行 | 1,086.46 毫秒 | 0 份 |

证据根目录为 `D:/CP6-test-artifacts/WP13-07/h-20261230T203757Z/`。原件见 red2-Scale、green-Scale 的 results/p001.trx。三阶段合计核 900 份父文件。修复前确认超限，未产生可执行作业。以上是单次事务持锁观测，不表示全程响应时间或生产并发吞吐量。

### 回归与剩余出口

十项目 Release 构建使用 /m:2，编译后关闭服务，最终 245 个警告、0 个错误。每个步骤单独经 heavy-guard，测试使用 --no-build、--jobs 1，端口 55952–55999。首次红态夹具漏配空间迁移程序集，恢复原有建库上下文后重编一次。有效红态是 red2-Scale、red2-Race、red2-Cases，10 项复现，接受货架漏列已绑定库位的对照项原本就通过。

最终 15 组共 100 项通过，其中 PostgreSQL 55 项、权限清单 45 项，无失败或跳过。按 TRX 摘要和 testId 核对，原 92 项中 91 项同编号。原 `SpaceReviewedGuard_rejected_rack_cannot_omit_bound_location` 按 M2 改名为 `SpaceReviewedGuard_rejected_rack_preserves_bound_location_and_allows_others`，断言其余行成功并逐项比较原货架、层、库位和外部绑定。四代载荷断言改为不含明细、条数及审核集摘要相符，并逐项改动后验证查回拒绝。模板换版补验只重新接受相关行。核对清单见 verified-results.json、green-inputs.txt 和 final-verification.txt。

| 新增用例组 | 逐项结果 |
|---|---|
| green-Scale 4/4 | 300 行满理由确认、执行及查回，过大模板集在查看及首次接受前提示，接受货架漏列绑定整份停下并指明行，拒绝 A 时保留 A/1 的层属性。 |
| green-Race 4/4 | 同一图纸货架冲突提示。确认或执行开始事务前，另一连接分别增加后继、替换父文件摘要、撤销审核人权限，均停止且无设计写入。 |

原剩余出口仍按第 257–267 行。丙一已有本轮 300 行持锁单次观测，仍需覆盖大文件、并发影响、旧人审、补偿、重试与永久门。丙二仍负责页面、原号恢复、OpenAPI、SDK 和 XI01–08。WP14-07、WP14-08、WP14-09 的责任不变。未实测 200 MiB 制品极限、真实 CAD 或 WMS、新审核全链浏览器及 HTTP、最小写角色全链、真实断网或生产环境。未运行全量、Actions、发布、部署或真实库迁移。本轮仅交乙二 R1。
