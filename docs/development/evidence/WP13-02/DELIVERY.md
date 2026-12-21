# WP13-02 设计版本永久冻结门

执行席 DEV-2。起点为本地已核实的 `origin/main` 与 `codex/wp13-02` 共同提交 `9ba10337757293a756b01412148d1b9ad606278b`。初始工作树干净。直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP02-21、WP13-01 及余卡 WP02-13b、WP02-21b 均已 DONE。互斥为 `Main:space-design-writers`、`SpaceDesignV1Service.cs` 与 `Cp6SpaceRuntimeMaterializer.cs`。台账、远端和席位由总控处理。

## 核对依据

[原卡](../../task-plans/WP13.md#wp13-02)、[任务定义](../../task-definitions.json) 第 29766–29846 行（R1 接合后）、[设计](../../../design-handbook/modules/SPACE-DES-01.md)、[发布册](../../../design-handbook/modules/SPACE-PUB-01.md) 第 33、96 行、[原验收清单](../../assessments/20261011/catalogs/foundation.json) 的 /targets/21 和 /targets/20 XM08、[上一卡交接](../WP13-01/DELIVERY.md) 第 70、165–169 行。

| 获准的原件 | 实际 SHA256，与清单一致 | 采用范围 |
| --- | --- | --- |
| X6 完整设计 | `6f8585ca3b85c6aaafb2a8eaf2dfda7ce8a3b1ae590987b3bcf19b1e3d5f4290` | 31–35、91–131 行。原权限、Draft/Ready 和租约条件继续有效。 |
| AC-NOT-RUN-INDEX | `ee408792ed8a7f0dc4e43503718a8b78753d353779685524ef9db5d9ac12ce19` | 406–536 行，XM08 与 XD01–09。 |
| R2-AC-REFINEMENTS | `428444e8694aefa73e0a674997a02b56be1da20bf26b50c407bdcd598875c867` | /cases/1 是 R01。/cases/7 和 /cases/8 是 R03 的冻结后写入与在途分支，均不增加原 AC 分母。 |

## 合同、事务和恢复

- 冻结服务放在 `CP6.Core/Services/Space/SpaceFrozenWriteGateService.cs`，与 [WP13-01](../WP13-01/DELIVERY.md) 共用 Main 原生内部合同。使用 WP02-10 的 `OperationsOwnerV1`、原事务、认证完成门和 `MainOwnerOperationJournalV1`。物理站点按当前租户和完整站点范围核实。原件和重放要求原主体与当前 model:read，新决定另核当前 model:publish。提交前再次核对权限、实际绑定、原键及当前指针。冻结原件保存原输入和审计，沿用 WP02-13/13b 的原审计边界。没有新增 HTTP 发布入口。
- `FreezeOwnedAsync` 参加已有写事务，不自行提交。输入固定 Site、Model、Version、内容前驱、规则、能力、门修订、预留发布身份与目标摘要。仅接受 Production Ready、相同 ContentHash/ValidatedHash 和已启用的 DesignV1 模型。仅清空恰指向该版本的草稿槽。原状态、内容、验证及 current 不推进。封存不生成 WMS 决定、库存或晋升。完整来源批准、manifest 全量生成与独立发布动作由 WP13-08 负责。
- `20261220162000_SpaceFrozenWriteGateV1.cs` 的 heads 以租户和版本为键。原件行变更、子表实际 DML 及封存争用同一行。顶层事务号标记实锁和内容写入，保存点回滚一并撤销。第一次内容写推进 revision，同事务后续行共享该次推进。封存以独立不可变 bindings 和门行的 binding_id 永久挡写。用原件 recorded_xact 区分暂存与真正提交，不以墙钟或子事务 xmin 推导提交。暂存与未知返回 CONTENT_MUTATION_UNRESOLVED，可按原键查回。原提交同体返回原结果，异体在披露门后报 ORIGINAL_OPERATION_INPUT_CONFLICT。
- [WP02-21](../WP02-21/DELIVERY.md) 与 [WP02-21b](../WP02-21b/DELIVERY.md) 的作业权威留在各 Owner。实际采用 Space_Job、Space_JobAttempt 和 Space_JobStep，沿用 `EfSpaceJobLeaseStore` 的 AttemptId、AttemptNo、WorkerId、LeaseRevision、过期时钟和取消检查。队列在事务末固定 job_inputs，含原租户、申请人、对象、输入摘要和版本门修订。合法排队和尚无决定的领取不会单独阻止封存。实际写阶段锁定作业和版本，核原申请人当前动作、租户及租约到期。已提交批次只读回。未完成批次、无原批次的 AI 未知决定、实作业及历史尝试的提交未知均阻止封存，接管、死信和手工重试不能将其解释为确定无效果。
- 两条 PostgreSQL 迁移链均只前滚。Space 先到时由 `20261220162000_SpaceLegacyFrozenGateV1.cs` 在 Core 就绪后补齐旧表写门。原表直接权限决定新表权限，版本读者不能读取绑定原文或作业意图。函数限制搜索路径，撤销 PUBLIC 及额外默认授权，内部触发器不向普通调用方授权。Core 审查目录只追加迁移名。RuntimeProbe 的 Space 迁移链显式核对三项，保留旧链校验。

## 实际写入清单

下表中基础设施文件位于 `CP6.Space.Infrastructure/`，旧服务位于 `CP6.Core/Services/Space/`。版本前置检查产生明确拒绝原因，最终由同事务的数据库写门约束，不能靠改状态或 API 选择绕过。读、独立模板、纯文件与诊断保留原合同。

| 写入路径 | 决定点及边界 | 验证入口或静态依据 |
| --- | --- | --- |
| 旧站点、楼层、分区、巷道、货架与位置 | SpaceMasterService.cs:57–535、SpaceMasterService.TopologyWrites.cs:132、SpaceMasterService.TopologyDeactivation.cs:9–27、LocationGeometryService.cs:47。旧表原/新归属分别按租户与物理父级找站点，锁活动或已冻结的生产版本。未放置且无父级的独立位置不臆配站点。 | legacy_guard、one_root_for_legacy_and_design_then_relock_after_savepoint |
| 旧场景、导入、连接器和编码 | SceneService.cs:352,448，SceneIoService.cs:176,212，ConnectorService.cs:50–96，CodeEngineService.cs:211,217,364 和 CurrentWrites.cs:69–79。实际落在 Site/Floor/Zone/Aisle/Rack/Location/Marker/Connector/ConnectorStop。TemplateService.cs:44–92 和独立 CodeRule 资产不取版本权。 | 同一 legacy_guard，静态核对各 SaveChanges 和批量 SQL。 |
| 旧发布和物化 | LocationPublishService.cs:139,249,302,361,528 保留原逐项成功边界。SpacePublishOrchestrator.cs 在重放后、外部适配前核目标。Cp6SpaceRuntimeMaterializer.cs:110 在实际写 runtime 及版本前核同一门。 | 旧表及 ModelVersion 触发器。不签发新采纳。 |
| 楼层、图元、布局、编码、模板 | SpaceDesignV1Service.cs 的 CreateFloorAttempt、ApplyElementCommandsCore、ApplyLayoutCommandsCore、ApplyLocationCodes 和 ApplyWarehouseTemplateFloor。模板按原版预览并进入布局批次。编辑批次核原 Actor、版本、楼层、键和请求摘要后只读重放，未命中再拒冻结。独立 CreateAsset、CreateTenantWarehouseTemplate 和只读预览保持可用。 | ready_command、existing_routes、edit_and_freeze。 |
| 来源、底图、历史、租约 | SpaceDesignV1Service.cs 的 CreateSource、RemoveSource，SpaceSourceUploadWriteTransaction.cs 的 SaveSource，SpaceUnderlayV1Service.cs 的 Upload/Attach/Calibrate，SpaceUnderlayHistory.cs 的 Compensate，SpaceEditLeaseService.cs:410。重获租约不能覆盖冻结。 | underlay_history、ready_command。 |
| CAD 与 Excel | SpaceCadPreparationService.cs 的 LoadVersion，SpaceCadParseService.cs 的 Start、RetryOnce、ReadCadApplyReplayWithFence 和 ApplyReviewChanges，SpaceExcelPreflightService.cs 的 Start，SpaceExcelCadMatchService.cs 的 Start，SpaceExcelCadApplyService.cs 的 Confirm，SpaceExcelCadCompensation.cs 的补偿。原始文件扫描与解析制品独立，回写 ModelSource/场景走门。 | CAD 变更集最终进入原图元批次。队列由 frozen_queue 在实际提交时固定输入。 |
| 通用 Import | SpaceInfrastructureRegistration.cs:189–190 绑定 UnavailableSpaceImportJobStepExecutor。SpaceImportBuildSceneProcessors.cs:276–278,313–325 只声明 ModelSource 入口，当前无可用通用提交器。 | 保持不可用，不计入实际导入成功。 |
| 实际后台写 | SpaceCadParseJobStepExecutor.cs:187–202、SpaceExcelPreflightJobStepExecutor.cs:102–111,168–176 经 SpaceArtifactWriteTransaction.LockMetadataSource。SpaceExcelCadMatchJobStepExecutor 和 SpaceExcelCadApplyJobStepExecutor 均经 RequireDesign，后者先查原批次，再核当前租约、源与版本。 | queued_apply、unknown_attempt。 |
| AI 生成、修改、应用和重试 | SpaceAiGenerationRunService、SpaceAiLockedFactService、SpaceAiProposalDecisionService、SpaceAiAtomicApplyService、SpaceAiRunRecoveryService。SpaceBuildSceneJobStepExecutor 的 Persist 与 SpaceGenerationApplyStepExecutor 的 CommitDraft 重取真实作业权威，最终核定原动作和租约。阶段表、提案、决定、Run 与引用按同一版本挡写。 | reviewed_ai_apply。 |
| 反向 bind、批量 bind、place | SpaceWmsAdoptionService.cs:323,431,482,561 先核当前对象，再核版本。绑定与位置变更在同事务。独立未绑定目录与历史读取保留。 | existing_routes，比较采纳、位置及 WMS 原表。 |
| 验证、克隆、历史重发 | SpaceValidationInfrastructure.cs:173,253,368,596–689 的版本变化受门约束。EfSpaceVersionClone.cs、SpaceHistoricalRepublishService.cs 只向新版本写的部分按新版本检查，原版本内容和状态仍受永久门约束。 | 原路径静态核对，未运行完整重发链。 |

## 原验收覆盖和出口

| 原 AC | 本卡观察范围 | 尚未运行的完整场景与责任 |
| --- | --- | --- |
| AC-XD01 | 双连接验证编辑先、封存先均不混版。R03 覆盖冻结后实际写、排队竞争和未知。 | R01 最大值及 r7/r8 沿 WP13-01 的源证据，真实编辑和完整发布 manifest 由 WP13-03、08 联验。 |
| AC-XD02 | 冻结后的设计补偿不得触动旧源。 | WP13-09、12 实际采纳后撤销与合法后继。 |
| AC-XD03 | 独立模板预览与套用目标分别核对。 | WP13-12 完整模板创建、来源和版本兼容。 |
| AC-XD04 | 不改旧 Published/current，不生成 WMS 成功。 | WP13-10、WP14-09 完整晋升与存量迁移。 |
| AC-XD05 | 冻结限 Production，保留原场景用途枚举。 | WP13-08、13 全部新旧发布入口。 |
| AC-XD06 | 不改写历史。R1 核验已冻结版本的原键只在当前站点仍可读时返回原结果。 | WP13-08、09 历史重发全链及新身份。 |
| AC-XD07 | R03 底图附加、校准和历史补偿的版本门。 | WP13-12 原版几何、撤销与重做完整往返。 |
| AC-XD08 | R03 迟到作业不能改写来源。R1 核验 Excel、CAD 和 AI 的既有受理结果仍受当前站点限制。 | WP13-06、07、08 固定文件、解析及完整发布 lineage。 |
| AC-XD09 | R03 受控来源移除、替换保护。 | WP13-12、FILE 完整保留及受限读取。 |
| AC-XM08 | R03 接 WP13-01 的冻结后编码、重建写保护。 | WP13-03 受保护位置和旧预览失效，WP13-08 的 R01 准确封存。 |

| 直接下游 | task-definitions.json 行号 | 本卡不代办的交接内容 |
| --- | --- | --- |
| WP13-03 | 29865 | 编码、拖拽、重建的完整预览与受保护位置。 |
| WP13-07 | 30214 | 导入从原提案到原子应用的全部效果及恢复。 |
| WP13-08 | 30301 | 完整 Target、正式源批准、发布信封和 outbox。 |
| WP13-12 | 30669 | 后继草稿、模板来源与底图原版兼容。 |
| WP13-16 | 31058 | 真实 AI 生成、预算与来源证明。 |
| WP13-17 | 31146 | 提案全量审阅与应用。 |
| WP14-07 | 32330 | 工程、OA 和 SPACE 的实际采用。 |
| WP14-08 | 32750 | 跨域撤权、未知与迟到恢复。 |
| WP14-09 | 33160 | 存量迁移、旧写者与兼容演练。 |

WP10-06 是条件消费，完整 Owner 集涉及 SPACE 时仍需 WP10-51。R03 关联 XI05、XI08、XA04、XA06、XA07 仅联验本门。没有将其余卡或整目标标为通过。

## 验证、缺口和复用

证据根为 `D:/CP6-test-artifacts/WP13-02/exec-20261220T161606Z/`。构建和各测试命令在步骤级使用 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP1302-<步骤>`。原参数、起止和退出状态见 steps.txt。候选使用 `dotnet build CP6.Tests/CP6.Tests.csproj -c Release --no-restore --disable-build-servers /m:2 -p:UseSharedCompilation=false`，独立项目使用同一 Release 依赖、离线缓存与 --no-dependencies。受影响测试由 eng/development/run-cp6-tests.py 启动，参数 --no-build --jobs 1 --timeout-seconds 900 --ports 55471-55479。各组保留 partitions.json、summary.json、results 下 TRX 和 logs。独立 Space 夹具用 spacepg.py 在本卡空目录初始化 PG18，每次单独启动、核对所有权、执行一例并停机。

| 观察 | 证据及修订 |
| --- | --- |
| 基线原件缺失 | red 一项失败。原 HTTP 图元写已提交，Ready 后没有独立绑定表。first 两项通过，涵盖提交后回放和保存点。 |
| 真实作业与冻结 | probes 共七项，六项通过。唯一失败源于夹具把排队时 Draft 和正式验证后的 Ready 作相等比较。保留排队时的原内容修订断言，改以冻结完成、放行工作进程前为不可变比较起点。 |
| AI 失败状态写回 | gate 16 项中 15 项通过。原实现把作业失败和对冻结 Run 的 MarkFailed 一起保存，作业错误码也随之回滚。EfSpaceJobLedger.cs:640 起保留作业诊断，不写冻结 Run，未知不投影为设计失败。SpaceFrozenWriteGateAiPostgreSqlTests.cs:88–107 断言作业失败、原 Run 不变、无场景批次、原键返回，新的应用及重试拒绝。 |
| 实际重试与恢复 | recovery 七项全部通过。与 gate 取相同方法和参数的最新结果，不累加轮次。源与产物摘要按 gate、recovery、match 分别保留。 |
| 旧匹配夹具与独立制品 | workers 25 项中 20 项通过。四项在 Excel/CAD 夹具准备阶段缺真实作业授权服务，一项在独立预览制品阶段错误要求原申请人继续具有编辑权。旧夹具将已有 SpaceArtifactWriteAuthority 前移，供匹配和应用两步共用，原业务断言未改。匹配只保留隔离制品，仍核租户、原作业、版本门和当前领取，不向设计写回。来源或场景写入另核申请人的当前权限。 |
| 模拟边界 | 模拟站点、上游目标预留和摘要、图形、已审阅 AI 提案、文件与表格内容。受控设备故障用于制造撤权、争用和确认丢失。应用作业使用真实 HTTP、SpaceProcessingJobWorker、PG 作业表和实际执行器。未知探针用真实 SpaceJob 和 SpaceJobAttempt 的领域方法持久记录原提交未知，再由实际封存服务核验。未模拟冻结成功、JOB 服务、写者或 WMS 采纳。 |

新探针位于 CP6.Tests/Erp/SpaceFrozenWriteGate*PostgreSqlTests.cs，复用现有 Main 站点、权限、WebApi 和 worker 夹具。各探针对应实际步骤见派工目录 RECEIPT.md。无页面、前端请求合同或交互改动，未运行前端组件、类型及浏览器回放。未运行全量、真实存量库、SQL Server、生产外部专业服务、远端、Actions、发布或部署。独立复核及后续移交留总控。

### 首轮结果

按 TRX 完整用例名和参数取最后一次受影响的结果，`final-methods.tsv` 共 **118 项通过、0 失败、0 跳过**。最终一次 CP6.Tests Release 构建见 build-match.log，238 个警告、0 个错误。Space 集成、单元和 RuntimeProbe 构建分别有 21、0、1 个警告，无错误。最后一轮只改匹配制品授权边界及其测试准备，未动程序集合同、两条迁移、Core 决定和其他原服务。复用依据为 scope.txt 与 gate-inputs、recovery-inputs、match-inputs 三份逐文件 SHA256 清单。

| 最终覆盖 | 通过数 | 来源与复用边界 |
| --- | ---: | --- |
| 新增 PG18 冻结及对抗探针 | 16 | gate 保留 9 项，recovery 保留 5 项，match 保留 2 项。覆盖相反锁序、真实作业、未知、原键、晚撤权和迁移。 |
| Core 目录、身份依赖、旧用仓保护 | 5 | catalog，两条迁移顺序、存量摘要和漂移拒绝。 |
| Space 独立迁移与 AI 取消竞争 | 3 | spaceFirst、spaceScript、spaceAI 各 1 项。 |
| 业务键、领取续租、接管和作业步骤合同 | 4 | contracts.trx。 |
| 匹配、应用、来源元数据和隔离制品 | 25 | workers 保留 16 项。match 的 9 项旧用例覆盖修复后的匹配制品及确认/补偿，另 2 项为上面的新探针。 |
| 原场景、编码、绑定和放置 | 17 | editor。 |
| 底图、来源和租约 | 21 | underlay。 |
| CAD/Excel 上传、准备、启动与重试 | 14 | source。 |
| 验证、发布、重试和运行时物化 | 13 | release，仅隔离测试。 |

每个测试组限 900 秒，重步骤累计排锁 1,828 秒（与代码、核查和文档工作有重叠）。受首次红态、夹具修复、权限与终态回归和共享重锁排队影响，含排锁的测试耗时超过目标占比三分之一。没有用重复运行补计通过数。已核对隔离进程清退和端口释放，见 cleanup.json。未运行本次未涉及的旧分支和夜间全量。

## R1 冻结后按当前站点回读

首轮复核在 `38888271304582b61500a4e4ed52dd951ba5a463` 发现，Excel 预检、CAD 解析和 AI 创建可在核实当前站点前返回原键结果。该结论来自 `WP13-02-VERIFY/replay-evidence.txt` 的代码对照，旧版没有站点切换的 HTTP 实测。R1 从该原头普通合并已核本地主线 `58f5857feaa481aa50c2698bc943c0fa55763a68`，合并提交为 `ce2963907e59df8505ea204602b4482480bb33a8`。Core 目录保留主线全部触发器和函数，按时间顺序保留工序执行、预留处置及冻结迁移。两条冻结迁移的实现未改。

`SpaceFrozenWriteGate.ReadFrozenAsync` 在原披露事务中先核当前主体和读取动作，调用各入口的读取逻辑，再确认会话。沿用原操作、主体、键、请求摘要和有效期，不要求重新取得编辑租约或回到 Draft。入口使用原租户及未删除过滤，不新增权限、路由或写入。

| 入口 | 查键与冲突判定之前 | 命中后 |
| --- | --- | --- |
| Excel 预检 | 按 Excel 来源关联版本、模型，复用 `EnsureReadable` 核模式、切换状态和站点。 | 由 `LoadReadablePreflightAsync` 核对原作业归属与载荷。 |
| CAD 启动和重试 | 启动按 DWG/DXF 来源查版本、模型并调用 `EnsureReadable`。重试先用 `LoadReadableAsync` 核原作业及其来源。 | 两者都以返回的作业调用普通查询的 `LoadReadableAsync`。 |
| AI 创建与基于旧 Run 的恢复 | 由来源、版本和模型找到当前站点。指定旧 Run 时，按版本、来源、站点限定原 Run。恢复服务也先核旧 Run 的版本和站点。 | 与普通查询共用 `SpaceAiAtomicApplyService.LoadRunAsync`，只读核实实际 Run。恢复服务核原 Run 与替代 Run 的关系。 |

证据根为 `D:/CP6-test-artifacts/WP13-02/r1-20261221T033413Z/`。一次 Release 构建有 314 个警告、0 个错误。隔离 PG18 的 `site` 组通过 `SpaceFrozen_replay_requires_current_design_site` 五个参数，覆盖 Excel、CAD 启动、CAD 重试、AI 首次创建及基于旧 Run 创建。模拟站点、文件、扫描、图形输入及原 Run 失败状态，实际执行 HTTP、权限检查、业务受理、持久化和封存。无编辑租约的冻结版本普通查询返回 200，原键返回 202，除重放标记外原结果相同。新键返回冻结拒绝，有正文的同键异体返回幂等冲突。

同一主体动作不变，仅把模拟站点切回 `Legacy/LegacyOpen`。普通查询与回放均为 404，业务码、标题、详情及恢复指引相同。同一路径固定诊断字段后，原键、未命中键以及有正文时的异体拒绝正文逐字节相同。前后快照核对版本、来源、制品、作业、回执和 Run 等未变。GET 和 POST 的路径与诊断字段可不同，未比较跨路径原始字节及网络耗时。基于旧 Run 的外层命中由 HTTP 覆盖，未单独调用恢复服务内部的冻结命中分支。

`source` 组复验 `PGT017_space_source_processing_and_pause_share_current_authority` 的 excel、start、retry，各两个先后顺序，6 项均通过。R1 共实跑 11 项，失败、跳过均为 0。两组分别用时 161.8 和 139.1 秒，命令、编译输入、逐组原件和清退结果见 `steps.txt`、`build-inputs.txt`、各组 `summary.json`、`results/p001.trx` 和 `cleanup.json`。

首轮 118 项中，上述 6 项按本轮结果替换，另 112 项见 `other-history.tsv`。未受影响的写入、并发、作业、合同和迁移行为沿用首轮证据。共用目录已随主线变化，`merge-audit.txt` 核对了双方内容和顺序，本轮夹具实际安装合并后的迁移，未重跑独立目录和双序前滚用例。旧结果不计入 R1 实跑数，原失败和其余未覆盖项保持首轮记录。

验证后本地目标前移到 `4c9eb50d6a2616e4a860961e8438a553866bc1fc`。普通合并 `47ce653e42138d00bb6f2dbab7e08fec7e4e28b0` 只纳入主线的库存登记和对应测试。逐文件核对本轮业务与测试输入无变化，沿用上述结果，未在第二次合并后重复构建或执行测试。
