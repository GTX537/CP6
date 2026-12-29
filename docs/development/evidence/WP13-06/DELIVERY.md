# WP13-06 CAD 与 Excel 来源解析、映射和完整预览

## 交付边界

Main 本地分支 `codex/wp13-06` 从 `db4df64a8768a9d5cc97b3a13918a5a98f9b5bb3` 开始。依据 [任务定义](../../task-definitions.json#L34354)、[导入合同](../../../design-handbook/modules/SPACE-IMPORT-01.md)、[来源](../WP13-01/DELIVERY.md) 和 [冻结门](../WP13-02/DELIVERY.md)。八项直接前置及 WP02-13b、14b、21b 已在基线登记完成。

本卡交付预览。审核在原始导入记录上追加后继，保留前版的文件、作业、匹配行和理由。审核不会创建正式库位、转移库存、签发映射或发布证明。未新增权限动作、数据库对象、迁移、生产许可配置或外部服务。实际应用事务与重试仍由 WP13-07 负责。

## 原件与入口

1. Excel、CAD 仍从设计版上传，按租户、来源类型及真实摘要复用。匹配 POST 保留原字段，新增可选 `review`。不提交审核时省略该属性，保持原请求摘要。受理后记录两份文件号及摘要、预检和解析输入摘要、确切 CAD 制品号与摘要、楼层和设计修订。新审核必须指向上版作业、原件摘要、行号标识与行证据，不接受客户端给出的审核人或前值。
2. `SpaceExcelCadMatchJobStepExecutor` 核对干净状态、实际字节、成功尝试、解析器和映射定义，从确切 CAD PreviewSet 和原工作簿构造预览。工作簿全部规范成员保留目标表、来源表、原始行号、字段值、原列和变换摘要。坐标元数据包含原图及确认单位、比例、原点、旋转、楼层轴向、矩阵和边界。毫米列由固定 Excel 映射定义解释，不把原图单位再乘到 Excel 毫米值上。
3. 匹配制品封套仍使用原序列化及摘要算法，新增可空的 `import` 子文档，子文档独立标版。保存原始工作簿投影、成员、问题、编辑器快照、CAD 原制品对应文件及生产作业、审核前后值。旧制品省略空扩展，原字节不改写。未证实的旧制品可读，不允许凭现行配置补证或校正。原作业及预览制品通过 `Space_Artifact` 关联，完成匹配后两侧来源均受移除检查保护。原文件按来源引用、生成文件按制品引用保留。
4. 按版本和匹配作业 GET 原结果。筛选和翻页只改变当前行与该筛选的计数。原件摘要、全量统计、全部审核以及下载文件独立于页。当前性另核版本内容、冻结门、来源元数据和 CAD 制品。新下载子资源 `files/{fileId}` 只接受本作业记录的 Excel、CAD、CAD PreviewSet、匹配原件四个文件号，返回前核对原长度和摘要。挂接在原作业之下的 `review-operations/{operationId}` 供操作者只读查回审核。两者复用普通匹配读取及站点门。
5. 人工接受、拒绝、校正均仅产生后继预览。校正限有明确原列的 X、Y 整数毫米值，校验楼层边界，保留其他字段和原始工作簿。按原列在副本应用完整校正历史，再运行原校验、匹配和重复候选冲突算法。已确认原件的摘要和旧作业不变化。并发以原作业生成唯一后继业务键，与审核人无关。受理、作业与幂等记录在同一事务保存。提交结果未明时按原编号查回。
6. 站点资格需要由宿主的 `ISpaceImportQualification` 提供。生产没有已核实的来源，默认 `UNKNOWN`。能力或许可未知、来源变化、审核已有后继、冻结或历史证据缺失时，匹配成功不提供新的写入资格。旧确认入口在新受理前复查资格、来源和后继，已受理的命令保留原恢复规则。隔离测试仅对固定图形模拟提供方、版本与许可。没有据此认定任何真实 CAD 引擎可用。

## 入口权限和锁

以下是本卡路径的核对清单。普通成员测试使用独立 NOLOGIN 组与仅继承该组的角色，在上传前切换角色，经过完整匹配与审核后撤组。测试用 `ImportAuthority` 在同一 PostgreSQL 事务内调用实际认证门和权限聚合器，用固定主体替代 HTTP 会话。HTTP 另以隔离 Main 主机核对访问及撤权。运行期的 ACL 与测试夹具的建库、模拟扫描、建角色权限分开。

| 入口 | 条件、权限及顺序 |
|---|---|
| 共同前提 | 模式 public、cp6_authentication_v1、cp6_platform_admin_guard_v1、cp6_space_gate_v1、cp6_storage_space 的 USAGE。Space 实体写入需要序列 cp6_storage_space.rowversion_v1 的 USAGE。当前租户及内部主体必须有效，模型及站点配置必须均为已核实的 DesignV1。 |
| 身份与授权 | 同事务执行 cp6_authentication_v1.acquire()，内调 cp6_platform_admin_guard_v1.acquire()，对 cp6_platform_admin_guard_v1.root 取 SELECT、UPDATE。两个函数均需 EXECUTE。主体及角色权限聚合读取 public 模式中的 Sys_Tenants、Sys_Users、Sys_Roles、Sys_UserRole、Sys_RoleMenus、Sys_Menus、Sys_MenuAction、Sys_RoleAction、Sys_Dept、Sys_RoleDataScope、Sys_RoleFieldPerm，按 EF 元数据解析模式和表名。菜单有效、当前角色具有对应动作才披露。HTTP 提交前另核当前主体会话。 |
| HTTP 会话与审计 | Web 会话由原过滤器和 SpaceDesignWriteAuthority.cs:96–115 核主体、会话及当前动作。需要读取 public.Sys_TenantSsoConfigs、会话刷新记录（CP6Context.Sys_RefreshTokens 对应表），以及 cp6_authentication_v1 的 access_sessions、session_evidence、interactions。见 AuthenticationInteractionStoreV1.cs:135–146。Web 路径不走设备分支。原 SpaceAuditActionFilter 和 SpaceAuditWriter.cs:48–69 通过独立审计上下文向 public.Space_AuditEvent 追加记录。普通组测试没有模拟 HTTP 会话表写权。 |
| 上传 | 原 source:upload、model:edit 与可信站点。读 Space_Model、Space_ModelVersion、Space_File、Space_ModelSource、Space_Job、版本头。文件目录写 Space_File、扫描作业写 Space_Job。登记时按文件、已有扫描中来源顺序 FOR UPDATE，新增来源写 Space_ModelSource，修订写 Space_ModelVersion。 |
| 预览与校正 | 读取要求 model:read，提交匹配或人工审核另需 model:edit。读上述表及 Space_ModelIssue、Space_Artifact、Space_IdempotencyRecord。事务内新增 Space_Job 和 Space_IdempotencyRecord，重放不再写。只允许 Draft、当前版本、原干净来源、匹配的成功预检和解析、无阻断前检。人工校正另核原件和前驱。 |
| 后台匹配 | 读取 Space_JobAttempt、Space_FloorRevision、Space_ZoneRevision、Space_RackRevision。系统标准映射从内置固定版取，租户配置还要读 Space_ExcelMappingProfile 和 Space_ExcelMappingProfileVersion。领取与结束涉及 Space_Job、Space_JobAttempt 的读写。制品事务先核租户和到期时间，作业 FOR SHARE 核租约，再 UPDATE(lock_xact) 取得版本头，读 heads、job_inputs 核冻结与原输入，新增 Space_File、Space_Artifact。提交前再核版本锁、租约、到期。租约时点使用 clock_timestamp()。实际标准作业调度器的步骤登记另用 Space_JobStep。 |
| 版本门 | 原 frozen_design 触发器调用 design_guard() 和 hold()。作业受理在延迟触发器 frozen_queue 调用 queue_guard()、job_version()、hold()，先按当前事务号判断是否已持锁，再绑定 job_inputs。函数在 cp6_space_gate_v1 模式下通过已有定义者权限执行，不给成员另授函数或内部表写权。 |
| 回读、下载、查回 | 复用模型、版本、来源、作业、制品、文件和冻结头的读权，查回另读当前主体的原编号记录。下载只流出已验证文件，不传存储键。查询和下载不需要新增编辑权限。原件不存在、子键不存在与撤权均按隐藏资源处理。 |
| 旧确认拦截 | 延续原 model:edit、楼层编辑事务锁 pg_catalog.pg_try_advisory_xact_lock、Space_EditLease、前驱和原受理查询，新受理再核原件与资格。无权、无证、冻结或已有后继时不得借预览新写入。旧提交、补偿和历史回放的完整写集属于 WP13-07。 |

## 剩余出口

| 依赖本卡的任务 | 由该卡接续的范围 |
|---|---|
| WP13-07 | 固定 proposal、版本与摘要，排队及实际提交重验租约、冻结门、主体和受保护绑定，原子写回与未知结果恢复。 |
| WP14-07 | 真实工程许可、OA 决定与 SPACE 采用闭环。当前没有真实站点 CAD 许可提供方，不将模拟结果当成真实采用。 |
| WP14-08 | 跨域撤权、未知、迟到以及原结果恢复专项。 |
| WP14-09 | 独占副本前滚、旧写者切换和兼容回退演练。 |

## 任务验收与原场景

以下缩写对应 `CP6.Tests/Erp/SpaceImportPreviewPostgreSqlTests.cs` 中的隔离实测。来源为 `SpaceImportPreview_unproven_provider_keeps_original_and_denies_confirmation`，成员为 `SpaceImportPreview_member_upload_pages_history_and_revocation`，并发为 `SpaceImportPreview_review_race_rollback_lost_ack_and_frozen_worker`，多表为 `SpaceImportPreview_whole_workbook_expired_license_and_review_successors`。新增测试放在 Main 原 PostgreSQL 联合夹具中，以便复用认证、真实主机、冻结服务及一套隔离库。单独的 Space 集成项目没有 Main HTTP 夹具。

| 任务定义 | 结果与边界 |
|---|---|
| 同一输入和准确版本可追，逐行单位和坐标依据 | 来源下载两份原文件验摘要，成员逐行核对坐标变换摘要，多表从库位追到工作表、行和货架。并发在同一修订上交换两个原件标签得到 409。 |
| 筛选不改变冲突与成员 | 成员用三个货架行和一页一行，两个不同键指向同一 CAD 候选产生两条冲突。过滤至未匹配行后制品摘要和统计相同。校正后冲突仍在。 |
| 同名或最新版本不能替换原件 | 成员重传相同内容复用原文件，同名异版另存。解析器变更后旧结果仍指向原版本，重新审核被拒。多表固定映射号，仅变版本仍不能替换。 |
| 不补单位比例，未知资格不产生正式应用资格 | 坐标组覆盖缺失、未知、错轴向及摘要变化。来源组实证生产默认缺资格时拒绝确认，多表模拟许可收回，旧摘要保留且确认被拒。 |

| 原场景 | 实测及其余出口 |
|---|---|
| XI01 | 成员实测两种上传、同内容重试和未扫描时不能开始匹配，原上传仅建文件、来源、扫描作业。扫描完成用隔离夹具模拟。真实扫描及现场隔离仍需部署环境独立验收。 |
| XI02 | 坐标用例拒绝缺单位、比例及错误轴向，旧预检校验覆盖字段与问题定位。完整预览保存全部规范行及其字段列，阻断前检不得进入匹配。 |
| XI03 | 来源、多表实测能力和许可不明时的只读与拒绝。图纸、转换器、预检上游响应及有效许可均为隔离模拟，未运行外部 CAD 引擎。 |
| XI04 | 多表用同一映射标识切换版本，原件仍指向旧映射。原始输入分别固定 Excel、CAD 的映射和定义摘要。没有 WMS 映射批准。 |
| XI05 | 并发先受理后冻结，迟到 worker 被拒，制品数和上版摘要不变。实际应用排队和提交交 WP13-07。 |
| XI06 | 成员核两个匹配键冲突，多表不创建正式位置、不写 WMS 回执。实际应用时同码异 ID 的正式绑定保护由 WP13-07 接续。 |
| XI07 | 多表实际执行接受、拒绝的两个后继，未产生应用作业、元素命令或 WMS 回执。 |
| XI08 | 成员、多表证明校正后改来源或映射保留历史，失去当前性，不准借旧决定重新受理。实际 Apply 和后台并发提交由 WP13-07 接续。 |

## 界面和审核恢复

`DesignExcelCadMatchPanel.vue` 展示完整统计、来源、候选、逐行差异和坐标。切换作业、切换版本、设计修订变化、重新筛选、查看审核后继、返回原件、换身份及卸载都会使旧响应失效。跨页请求另按序号丢弃迟到响应。撤权后读取失败会撤下上一页。选择校正行、改坐标或理由只影响未发送的表单，发送后按身份和原作业独立保留原编号、原正文与原行值。刷新、换页或关窗都不自动重发。浏览器锁仅用于发送、结束和清除已核对的记录，查回无需等锁。

| 核对对象 | 核对内容 | 缺字段处理 |
|---|---|---|
| 匹配页 | 当前身份、请求序号、模型版本与作业号。成功页还要有制品号、摘要、修订，以及与返回条数相符的行数组。 | 不采用，清除旧页。没有版本化来源的历史页不能重新审核。 |
| 审核前 | 锁内重读身份、本机记录与当前作业。核对两个来源及两个解析作业、楼层、内容修订、原作业与制品摘要。每份来源核身份、尝试、映射、文件摘要和大小，坐标核原图摘要、单位确认、正比例、楼层、轴向及变换摘要。 | 关键值缺失、空值、非有限数或过时均不发送。 |
| 审核受理与恢复 | POST 直接返回不作为成功依据。只读查回核原编号、父作业、原摘要、行标识、行证据、决定、理由、审核人、时间、后继作业及前后全部货架字段。角度和坐标由服务端计算或核定。 | 对必需值检查自有属性与非空，校正 X、Y 还要为有限数。可空字段按合同允许 null 与省略等价。查回不符保留原编号。 |
| 旧应用操作 | 保留已有入口，异步返回核当前代次、身份和匹配作业，状态另核应用作业号。 | 缺少作业号不得发出应用成功事件。旧应用业务与恢复协议留 WP13-07。 |

| 服务端或网络情况 | 首次提交 | 原编号重试 |
|---|---|---|
| 已登记 | 按原编号查到相符记录再清本机记录，查看后继预览。 | 同一处理，重试不再登记第二个后继。 |
| 登记前拒绝、回滚、暂时失败 | 先查回。未登记时可按原编号重试，或本人再次核实后结束，修改表单再申请。 | 同前。不会把暂时冲突固化为终态。 |
| 后继冲突或来源过期 | 保留记录核实，原件可继续阅读。未登记且已有后继或来源已变，核实结束后查看后继或重新预览。 | 同前，不能仅凭冲突响应清除编号。 |
| 断线、404、失权、无法核实 | 仍保留原编号。可查看其他作业，网络或访问权恢复后重查。换身份撤下旧界面。 | 同前，无自动重发。 |
| 本机锁忙、存储不可用 | 不发送，提示等待另一窗口或恢复浏览器存储。 | 不清除编号，查回不要求取得写锁。 |

## 本轮验证

证据根目录为 `D:/CP6-test-artifacts/WP13-06/exec-20261229T181357Z/`。每步分别设置 HEAVY_WAIT 为 14400，通过 heavy-guard.ps1 的 WP1306 标签执行。构建使用 Release、/m:2、--no-restore、--disable-build-servers 和 UseSharedCompilation=false。CP6.Tests 依赖图共九个项目，另构建测试驱动使用的 CP6.TenantStorage，两个独立 Space 测试项目以 --no-dependencies 复用已构建依赖。PostgreSQL 18 通过 eng/development/run-cp6-tests.py 隔离运行，--ports 55471-55479、--no-build、--jobs 1、--timeout-seconds 900。步骤记录、TRX 摘要和按测试全名去重的结果分别在 steps.tsv、trx-hashes.tsv、final-methods.tsv。

**最终采用 72 项后端和 27 项前端测试，合计 99 项通过，无失败或跳过。** 通过结果按最后一次受影响输入计数。早期红态与诊断保留在原目录，不作为额外通过项。

| 证据 | 结论 |
|---|---|
| red-pg、red-ui.log、unit-red.trx | 旧版在资格不明时仍允许确认，切换页面后旧请求会覆盖结果，缺来源及坐标展示，缺原图比例未拒绝。分别由 confirm-http、confirm-panel、unit 覆盖。 |
| source、race、whole、confirm-http | 4 项 PostgreSQL 新场景。source 两项中来源按 confirm-http 替换。成员测试自原通过后只调整夹具角色名的 SQL 引用方式，执行的角色、授权和业务调用不变。race 的模型、事务、恢复代码未变。whole 直接构造模拟许可，不走 HTTP。 |
| headers、confirm-http | 首次响应头探针发现统一错误中间件清空了 422 的 no-store。改为匹配控制器发送前设置，确认 400、404、409、422、成功读取、下载、受理与核对响应。组件的 importPreview.fixture.json 来自 headers 阶段真实隔离主机返回的合成记录，后续只修改响应头。 |
| unit.trx、integration.trx | 匹配算法、制品和坐标 24 项；旧匹配服务与预检校验 21 项。独立项目使用原算法及内存夹具，PostgreSQL 权限和并发另见上行。 |
| foreground、old-apply | 5 项控制器、6 项旧前台 PostgreSQL 权限及 3 项旧后台应用 PostgreSQL 回归。实际应用只在旧回归的隔离数据库中执行。 |
| artifact、artifact-fix | 原制品并发回归 9 项。首次 7 通过、2 失败。夹具已加读取动作，旧断言仍要求恰好两项。将断言改为逐项匹配完整动作名，随后仍撤去全部动作。仅重新编译测试项目并以 DisplayName~artifact-first 复验这两项，全部通过。 |
| panel.log、confirm-panel.log、confirm-types.log | 初次 18 项中复用未改的 API 5 项及向导 3 项。面板最终 19 项，包括真实合同样本、缺字段、切换、挂起重载、撤权和首次或重试的响应矩阵。类型检查初次因测试对 get 的结果调用 exists 失败，改为 find 后 vue-tsc --build 通过。 |
| 构建记录 | red-build 为新增红态，green-build 为首次候选，probe-build 只补编响应头和多表探针，confirm-build 复编响应头改动后 241 个警告、0 错误。artifact-fix-build 是一次测试夹具断言修正，239 个警告、0 错误。cli-build 1 个警告，独立 unit-build 与 integration-build 分别 0 和 21 个警告，均无错误。 |

未运行全量、真实文件安全引擎、生产许可提供方、真实业务库迁移、完整浏览器端到端、生产发布、远端 Actions 或跨仓采用。不能从这些隔离测试推断现场已能应用。未合并主线；本机跟踪的 origin/main 在执行中已前移，交付前核对与本卡路径无交集。仅提交派工分支，接合、独立复核和席位处置由总控安排。
