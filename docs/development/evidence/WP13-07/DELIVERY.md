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
