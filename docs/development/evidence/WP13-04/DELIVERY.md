# WP13-04 三维仓库门户的成员授权与字段映射

基线 `959771915de0ea41763aaa3f66a5eb843fab78ff`，登记名 WP13-04x。任务范围见[卡定义](../../task-definitions.json)和[WP13 计划](../../task-plans/WP13.md#wp13-04)。合同采用[共享消费者映射第 2 节](../../../design-handbook/remediation/07-shared-consumer-mappings.md)及其 1.0.0 字段表与原件结构。未修改台账、设计冻结材料或历史客户端。

## 读取、持久化和复核

1. 保留 `SpaceExternalPortalController` 的五条 GET。组织选择沿用可不带组织的既有入口。站点能力、场景、库存、任务在 PostgreSQL 上使用服务端绑定。对外不接收绑定、字段投影或角色列表，普通读取不产生业务命令键。
2. `SpaceS5CurrentAuthority` 在 Space 持有的原生 ReadCommitted 事务中接入同一连接的 Core 上下文。先取认证根与 Scope 租约，复核当前登录原件和唯一外部身份，再锁组织集合根及按种类、ID 排序的授权和策略根。读取按组织、本人、有效期及资源复用 `SpaceAccessEvaluator`。指定策略不可用时原范围拒绝，未指定时保留 null、字符串 0、null，且无可用字段。
3. Main 在线源为 `CurrentFieldPermissionSourceReaderV1`，当前投影用 `PostgreSqlPermissionReader` 在同一事务重新读取。核对完整封存字段、有效角色及每条实际聚合结果。投影版本取 Main 原权限摘要，源版本含用户、角色修订和原行。字段决定用 Main 原算法，真实存行先取 MIN，完整域全缺才补 1。原外部门户动作由只读请求、有效外部成员及相同资源的匹配条款决定。站点摘要不能作为行导出权限。任何字段都不授外部写。
4. `SpaceS5AuthorizationV1` 仅前滚。九张 Space 权威表的增删改推进独立集合版本。组织根覆盖成员及授权集合的变化，授权根覆盖四类范围子项，策略根覆盖共享策略及字段。保留删除后的根。原件保存组织和成员的独立版本、完整有序授权与策略向量、对应条款、集合引用和权限原件。所有长版本用十进制字符串，行版本为八字节 Base64。原生引用包含合同及结构摘要、原始字节、字节数和摘要。附件只对业务原表的直接授权角色按权限开放。
5. 原件号兼作本地核查引用。外部取数在锁外，服务返回候选前和 MVC 执行响应时分别用短事务重验。有效期取会话、租户、成员、授权期限和下次生效时点的最早值。原件失效丢弃候选，源不可用返回 503。只对已确认回滚的 40001、40P01 整笔有限重试。提交回包丢失后按实际命中的内部号查已提交原件并重验。
6. `SpaceS5FieldMap` 从指定文件读取固定摘要的批准映射，在宿主封存前登记。按实际 JSON 成员递归核对结构允许列表、复合叶子及可空省略条件。场景 35 项对应 50 条路径，库存 11 项对应 11 条，任务 15 项对应 17 条。派生搜索、排序、聚合和导出共用逐项相同的路径表。先裁去 Access 3 的字段规则，再按匹配行使用原有遮罩。仅门户范围拒绝的 404 将问题正文的 instance 固定为门户根，保留原追踪字段。

## R1 输出顺序、最终复核和保留边界

本轮从 `405190fcf70625983ec9176d61d85c2b7de9927f` 返工。五个 GET 的路由、请求和响应 DTO 不变。组织选择仍可在未选组织时使用，空站点列表没有可披露的资源。其余四条读取的变化如下。

- 场景先完成行筛选、字段省略和遮罩，再按公开的逻辑标识排列楼层、区域、巷道、货架、层、库位和元素。库存、任务按公开库位标识分组。标识相同的行只按裁剪后 DTO 的 Web JSON 做序数比较。相同可见正文无需区分先后。隐藏编码、任务号、批次和来源顺序均不参与比较。
- 请求内保留候选对象及其全部原件号、站点、资源和发布版。读审计记录候选读取结果，证据状态为 `PendingDisclosure`，不能据此推断客户已收到数据。每个审计事件和全部原件引用在同一事务落库。需要引用的候选若原件、审计或关联写入失败则返回 503。没有这类引用的普通读仍沿用原审计失败策略。
- `SpaceAuditActionFilter.PortalResult` 在动作过滤器全部返回后执行。重新取得 Main 认证根和授权租约，再锁一次组织、授权和策略全集，逐项重算并全文核对原件。按站点共享锁定当前模型及 Published 版，再验租约、当前登录和最早期限。提交及异步释放后再核期限。任一项失效丢弃整份候选，范围拒绝与不存在使用相同 404。成功后直接交给原 MVC 输出器。场景及 WMS 取数、审计写库和网络发送都在授权锁外，已开始发送的字节不提供中途撤回。

### 原件复用和到期维护

本卡未合入的 `20261223090000_SpaceS5AuthorizationV1` 直接纳入以下规则，仅前滚。Core 与 Space 两组迁移可按任一顺序安装。没有新增门户写接口、清理定时任务或真实库操作。

1. 仅将生成的原件号与首次观察时间替换为固定占位值，其他内容全部参与摘要，包括作用域、用途、完整版本与条款、权限来源和准确期限。租户及摘要唯一。冲突时按实际编号和原观察时点重建全文，只复用已提交且逐字节一致的原件。任何不一致均拒绝。复用不延长有效期，每次请求仍做当前核查。
2. `cp6_space_s5_v1.binding_references` 以租户、原件号、引用号记录保留要求。门户审计引用号为 `Space_AuditEvent.Id`，与事件一起提交，不受证据 JSON 长度限制。审计事件按次保留，引用仅存标识。保留引用不授予读权。引用存在期间即使授权到期也保留全文，由外键阻止删除。长期保留的审计、引用及对应原件会随实际事件和不同授权版本增长。
3. 表所有者可在获准的维护窗口按租户调用 `SELECT cp6_space_s5_v1.prune(:tenant_id, :batch_size)`。批量为 1 至 100，返回本次删除数。按到期时间和编号选取已到数据库语句时点、无任何保留引用的行，跳过正在占用的行。每批独立提交，后续批次再处理跳过的行。返回 0 也可能有锁占用。清理不改根、业务记录、审计或引用。
4. 只有在关联审计已按其保留制度处置且没有其他保留要求后，维护方才可经单独授权解除对应引用。本卡不自动解除，不按授权到期推定审计到期。原表直接读写角色仅按本卡 ACL 追加原件及引用，未授删除、清空、修改或执行清理的权限。共享锁入口还要求直接持有模型及版本读权。

## 原验收及剩余出口

[基础目录](../../assessments/20261011/catalogs/foundation.json)中 SPACE-EXT-01 保留六项原分母。[运营目录](../../assessments/20261011/catalogs/operations.json)无同名目标。

| 原项 | 本卡核对 | 剩余出口 |
| --- | --- | --- |
| XE01 | 按真实租户、主体、组织、有效成员确定身份，无显示名回退 | WP13-05 负责邀请、接受、合作方管理及全出口 |
| XE02 | 场景发布不改变站点及同条款导出许可 | WP13-05、08、10 联验新发布后全部出口 |
| XE03 | 仅当前 Published 版，核场景身份，裁剪后按公开标识和可见内容排序 | WP13-08、10 核完整正式来源和晋升 |
| XE04 | 场景、库存、任务版本不符拒绝，输出前锁定当前发布指针及版本 | WP13-05、10、14 核真实运营范围和来源 |
| XE05 | 新站点、其他授权的资源或导出位不能拼接 | WP13-08、10 联验更宽 Target 及真实采纳 |
| XE06 | 集合增删、策略、成员和字段变化废弃旧绑定，审计后再验全部候选和最早期限 | WP13-05 负责分页、缓存、导出执行和下载时重核 |

| 定义中的直接后继 | 需要继续验证的范围 |
| --- | --- |
| WP13-05 | 门户全出口、邀请管理、游标、缓存、导出执行、下载撤权 |
| WP13-08 | Publication 封存与独立源授权 |
| WP13-10 | Runtime 实际观察、目标采纳与 current 晋升 |
| WP13-14 | 运营输出的完整范围、版本和量纲 |
| WP13-16 | AI 获准来源、输入权限和脱敏 |
| WP14-07 | 工程许可、OA 和 Space 实际采用的跨仓闭环 |
| WP14-08 | 跨域撤权、未知提交、迟到和恢复联验 |
| WP14-09 | 旧写者切换及兼容回退演练 |

SYS-IAM-01 第一个缺口责任卡仍为 WP13-04。对应必需修订的本卡证据仅覆盖实际成员和条款求交、字段登记、当前重核。全出口撤权、SPACE-REVOKE 及 SPACE-CURSOR 仍待 WP13-05，目标及缺口归属由总控裁定。

## 首轮验证记录

证据根为 `D:/CP6-test-artifacts/WP13-04/exec-20261223T084215Z/`。所有构建和测试逐次由 `heavy-guard.ps1 WP1304-<步骤>` 执行。十项目清单为 `WP1304.slnx`，使用 .NET SDK 10.0.404、Release、`--no-restore --disable-build-servers /m:2 -p:UseSharedCompilation=false`。最终 `candidate-3.log` 为零错误、258 条警告，警告日志未命中新增的 S5 文件。前两次候选分别在更正映射字节校验、增加按号复核和原件号绑定前构建。仅更改输入后再构建。

| 证据目录 | 采用结果 | 覆盖及复用依据 |
| --- | ---: | --- |
| space-regression | 22 | SpaceAccessEvaluatorTests、SpaceExternalPortalServiceTests 的全部原入口用例及新增失效策略用例。后续修改的映射和绑定在这些原内存夹具中未调用。 |
| mapping-green | 1 | 全字段与可序列化路径。映射原文按 Git 的 -text 保存，初次校验先换行转换，导致 space-regression 中这一项失败。改为直接对嵌入字节取摘要后通过。 |
| portal-1 | 1 | 缺失登记直接拒绝且无原件。初次共五项通过，本项在原件构造前返回，后续未改其输入。 |
| portal-2 | 22 | 五项当前原件、恢复、三类实际读取及撤权探针，另有 17 项问题正文、外部身份及只读入口回归。含四项受原件号与派生路径变更影响的复验，替代之前同名结果。 |
| forward-1 | 1 | 在上一 Space 版本装入九表模拟行，前滚后逐份比对摘要及 ACL、继承撤销。迁移输入未再改。 |
| space-first | 1 | 隔离库按 Space、Core 顺序前滚并重验，反向顺序在门户夹具按 Core、Space 实装。 |
| catalog | 2 | Reviewed_catalog_matches_packaged_migrations、Identity_dependencies_match_the_reviewed_definitions。未改 Core 目录和原迁移。 |

按 `adopted-results.json` 去重后采用 50 项，失败 0，跳过 0。原缺策略问题的修改前失败见 `policy-red/result.trx`，修正结果见 `space-regression/result.trx`。早期基线探针第一次选到仅有 8.0 的宿主，第二次日志开关经 PowerShell 拆分，均未执行测试。改用机器上的固定 10.0.404 并修正参数后完成探针。各次起止及退出码见 `steps.tsv`，端口复查见 `ports-final.json`。

### 验收与证据对应

- `SpaceS5_actual_MIN_complete_registry_and_composite_omission_on_portal_GET` 在主附角色真实存行上核对 A 缺 B3、A 缺 B2、A2 B3 和完整域全缺，验证无外部写、部分遮罩不复活隐藏字段、复合位置整组省略、未登记路径和跨租户行拒绝、主权限变化后旧绑定失效。
- `SpaceS5_three_resources_require_the_same_clause_and_recheck_export_and_current_source` 覆盖三个资源及站点、组织选择，按同一货主与条款判导出，拒绝借用其他站点或用途的许可。数量及任务锚点从 JSON 省略，非法 Access 和角色修订缺失关闭输出。
- `SpaceS5_exact_original_shared_policy_null_policy_grant_insert_delete_and_ABA` 核对共享三元组、空策略、完整有序集合、Int64 最大值、原件异号、双连接增删及恢复原值、策略子项变动。原件摘要、长度及版本引用均由服务端重建，原号查回全体比较。
- `SpaceS5_mid_read_revoke_is_identical_to_not_found_and_savepoint_cannot_issue` 在取数中撤销成员，和不存在站点逐字节比对固定追踪条件下的 404。已有事务含保存点不能签发，外层回滚不污染读权。`SpaceS5_serialization_retry_and_unknown_commit_recover_only_one_original` 覆盖整笔回滚及丢回包。`SpaceS5_missing_registry_is_unavailable_without_default_or_original` 覆盖登记缺失的 503。
- 模拟租户、用户、主附角色、外部组织、授权、已发布场景、库存及任务数据。测试使用受控夹具签发真实本地会话原件，按外部身份输入调用原控制器、服务、问题中间件和 JSON 序列化。使用真实 PostgreSQL 18、Scope、当前字段读源、主权限投影及原件事务。专业取数仅用测试类，生产未注册模拟适配器。

未运行全量、真实外部服务、浏览器登录或独立部署的 HTTP 链，未改页面、前端请求、生成客户端或 Web 合同。未运行单独 RuntimeProbe 工具，迁移清单按精确前缀静态核对，实际前滚由上述夹具执行。未操作远端、Actions、生产库、部署或发包。当前只交本地候选，独立复核、远端采用及席位释放由总控处理。

## R1 验证记录

证据根为 `D:/CP6-test-artifacts/WP13-04/r1-20261223T112749Z/`。开工头和只读本地跟踪基线见 `baseline.json`。每个重步骤独立经 `heavy-guard.ps1 WP1304-R1-<步骤>`。十项目两次构建均为 Release、`--no-restore --disable-build-servers /m:2 -p:UseSharedCompilation=false`，各 333 条警告、零错误。定稿日志未命中本轮改动文件。修改前只跑八个新增探针，定稿后依 `verify.ps1` 分组复用定稿构建，单并发、每组上限 900 秒。起止和退出码见 `steps.tsv`。

| 复核项 | 修改前 red/results/p001.trx | 定稿 portal/results/p001.trx |
| --- | --- | --- |
| 可见顺序 | 真实发布两次，隐藏区域编码换位导致 A、B 变成 B、A。反转嵌套集合与同库位多行也改变输出 | HiddenZoneCodeDoesNotOrderPublishedObjects 和 NestedCollectionsAndSameLocationRowsIgnoreHiddenOrder 均通过。六类嵌套集合、库存和任务各比较两行的裁剪后 JSON |
| 审计等待 | 真实审计 INSERT 被表锁阻塞，撤销成员、跨过期限或更改发布指针后仍分别返回 200 | RevokeWhileAuditWaits、ExpiredWhileAuditWaits、PublishChangeWhileAuditWaits 均为 404。固定追踪头后与不存在的正文逐字节相等 |
| 原件增长 | 四次刷新累计为 3、6、9、12 份，第四次共 233,683 字节。重复取任务原件号变化 | SiteRefreshFootprintAndUnavailableStorage 每次均为 3 份、58,421 字节。RetentionProtectsAuditedOriginalAndBoundsExpiredCleanup 证明两个审计事件引用同一任务原件，到期后分批只清理其余两份，超上限拒绝。字节数为原件文本长度，未计索引、审计、引用和物理页 |
| 已有保护 | GrantChildrenRevertedAndExpiryDuringRead 通过，八项中共七项失败 | 八项均通过。另测每次站点读取三份关联且整组每事务只锁一次组织全集、关联写入故障整笔回滚、原件写失败未调用场景来源、新建和复用时提交回包丢失均按实际编号恢复 |

审计等待用例在进程内使用原控制器、动作过滤器、真实 SpaceAuditWriter、MVC 结果执行器、问题中间件和 PostgreSQL 双连接，查到审计写入被本次表锁阻塞且响应流为空后才注入变化。真实区域发布使用原场景读取器。其余场景和 WMS 采用有站点、版本及空间标识的测试数据。权限原行、登录原件、授权事务、实际投影和审计均走真实实现。未部署独立 HTTP 宿主，未访问生产环境或外部 WMS，未修改页面。

| 定稿证据 | 通过数 | 范围 |
| --- | ---: | --- |
| portal/results/p001.trx | 16 | 复核探针、原件、权限、实际审计等待、回滚和恢复 |
| audit/results/p001.trx | 56 | 25 项审计过滤器、22 项审计写入器、9 项门户身份和控制面 |
| space/result.trx | 23 | 访问范围、门户服务和完整字段映射 |
| forward/result.trx | 1 | 九表原件逐份摘要、直接持有与继承权限、撤组、拒绝删除和清理 |
| spaceFirst/result.trx、coreFirst/result.trx | 2 | 两个独立空库分别按两种顺序安装并重复核对 |
| catalog/results/p001.trx | 2 | 迁移目录及身份依赖定义 |

定稿共 100 项通过，零失败、零跳过，明细见 `adopted-results.json`。修改前结果与首轮历史结果均未计入。隔离 PG18 的 55471–55479 端口已核对释放，见 `ports-final.json`。没有运行全量、Actions、真实库迁移或远端操作。后续独立复核、采用和席位处置由总控负责。

## R2 审计期间的变化与最终输出

本轮从 `d7e9f2abbb5c13d811e2e9745137757d5f40f9c8` 返工。下表覆盖站点清单和三种资源。站点动作是 `space.external.organization.select`，其余三个动作都是 `space.external.portal.view`。四列分别给出响应码，正文和审计列适用于该行的四个入口。

R2 取代 R1 对候选审计结果及每次引用数量的说明。授权原件的生成、复用、清理和普通读写审计保持原规则。

1. `SpaceExternalPortalService.cs:359–391` 仍在服务返回前重核，在审计成功后才进行最终重核。仅后者遇到 `401 / SPACE_AUTHENTICATION_REQUIRED` 时调用与站点不存在相同的 `ScopeNotFound()`。已包装为数据库或超时内部异常的暂时故障按不可用处理。初始认证失败和审计前失效仍返回 401。
2. `SpaceAuditActionFilter.cs:202–236` 仅对带引用的候选写入 `Started`，证据为 `PendingDisclosure`，授权结论和输出数为空。该事务失败仍返回 503，绝不开始输出。组织选择、空清单和无绑定的普通读取保留原策略。
3. `SpaceAuditActionFilter.cs:239–297` 在最终确认和调用 MVC 输出器之间只同步检查取消。仅在 GET 输出器完成、未取消、状态为 200 且有输出迹象时记成功。可定位的流检查写入位置推进，网络流检查响应已开始，并排除明确零长度。记录的是服务端输出结果，不能证明客户端收齐。拒绝、不可用、取消、输出异常和空输出均不计成功。取消沿原链路传播，事后审计独立于请求取消。
4. 每个阶段复用 `SpaceAuditWriter.cs:52–70`，该事件和全部原件引用在一笔独立事务内一起提交或回滚。一次完整查看新增两条事件，每条关联同一组原件。单站三类均可读时共六条引用，单资源共两条。失败时已提交的开始事件保留，事后追加失败不改变原响应、不补记成功。进程中断、审计库不可写或未知提交可能导致只有开始事件可查，不能从它推定本次结果。事件与引用的存储量随请求增加，既有原件保留要求继续适用。

| 等待期间的变化 | 站点 | 场景 | 库存 | 任务 | 正文 | 最终 Outcome / AuthorizationResult | 时间线 | 统计增量（开始、成功、拒绝、失败） | 用例行 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 账号停用 | 404 | 404 | 404 | 404 | 同缺失 | Denied / Denied | Started → Denied | 1、0、1、0 | 72–75 |
| 会话撤销 | 404 | 404 | 404 | 404 | 同缺失 | Denied / Denied | Started → Denied | 1、0、1、0 | 76–80 |
| 组织停用 | 404 | 404 | 404 | 404 | 同缺失 | Denied / Denied | Started → Denied | 1、0、1、0 | 81–84 |
| 成员撤销 | 404 | 404 | 404 | 404 | 同缺失 | Denied / Denied | Started → Denied | 1、0、1、0 | 85–88 |
| 授权到期 | 404 | 404 | 404 | 404 | 同缺失 | Denied / Denied | Started → Denied | 1、0、1、0 | 54–57、89–93 |
| 字段改隐藏 | 404 | 404 | 404 | 404 | 同缺失 | Denied / Denied | Started → Denied | 1、0、1、0 | 94–104、156–163 |
| 站点换发布版 | 404 | 404 | 404 | 404 | 同缺失 | Denied / Denied | Started → Denied | 1、0、1、0 | 105–107、231–247 |
| 最终查库超时 | 503 | 503 | 503 | 503 | SPACE_AUTHORITY_UNAVAILABLE，可重试 | Failed / Failed | Started → Failed | 1、0、0、1 | 108–110、140–148、217–229 |
| 客户端取消 | 无 | 无 | 无 | 无 | 无正文，传播取消 | Failed / Failed | Started → Failed | 1、0、0、1 | 111–113、123–128 |
| 正常输出 | 200 | 200 | 200 | 200 | 对应站点的裁剪后 JSON | Succeeded / Allowed | Started → Succeeded | 1、1、0、0 | 114–115、132–139 |

用例行均属于 `CP6.Tests/Erp/SpaceS5PortalAuditPostgreSqlTests.cs` 的 `Review1304R2_DuringAudit` 及其辅助方法。第 20–36 行组合参数，第 39–41、151–152 行比较固定追踪条件下不存在站点与拒绝的 HTTP 状态及完整正文原始字节，第 167–215 行逐项比较主字段、时间线、按成功筛选的分页、各结果计数差及两次引用集合。场景和站点撤回 floor.code，库存撤回 physicalQuantity，任务撤回 anchor。字段变化还验证旧绑定失效、新绑定换号。数据库超时在最终查询组织根时用命令拦截器注入，审计库仍可写。取消没有人工构造 HTTP 状态码。

同目录 `SpaceS5PortalDisclosurePostgreSqlTests.cs` 第 296–382 行在独立连接对实际审计表加锁，确认本次 INSERT 正在等待、输出为空且已无授权事务，变化提交后才继续。使用真实 PostgreSQL 18、认证会话、权限原行、门户服务、MVC 执行器、审计写入器和两个实际查询服务。人员、组织、发布内容及外部来源沿用本卡测试数据，未访问生产或独立 HTTP 宿主。

### R2 验证与复用

证据目录为 `D:/CP6-test-artifacts/WP13-04/r2-20261223T135119Z/`。每步用 `step.ps1` 设置 HEAVY_WAIT=14400 后独立经 `heavy-guard.ps1 WP1304-R2-<步骤>`。清单 `WP1304.slnx` 含十项目，修改前及定稿各构建一次 Release，均为 `--no-restore --disable-build-servers /m:2 -p:UseSharedCompilation=false`。修改前 333 条警告，定稿 258 条警告，均为零错误。定稿未命中四份增量源码，输入见 `build-blobs.txt`。各测试组只用相应构建和 `--no-build --jobs 1 --timeout-seconds 900`，隔离 PG18 端口限定 55471–55479。

- 修改前 `red/results/p001.trx:820` 仅跑新增探针，42 项均失败。账号停用及会话撤销共八项得到 401。二十项明确拒绝、四项取消、一次输出异常和四项正常输出均只记了单条 Succeeded。四项查询超时被包装后落入 500，未走不可用分支。只拒绝最终引用写入的探针在旧实现的首次写入就返回 503。
- 定稿 `portal/results/p001.trx:400` 共 61 项全通过。复核原场景的账号停用、字段隐藏分别见红态第 588、68 行和定稿第 23、39 行。42 项失败逐项对应同名通过，另测入口未认证、审计前停用和空输出。用例文件 `SpaceS5PortalAuditPostgreSqlTests.cs:249–301` 覆盖前两种 401、空输出和执行器抛错。原 16 项覆盖 R1 的裁剪后排序、最终复核、同根计数、原件复用、失效、清理和恢复。R1 原件复用的两次成功查看现在对应四条事件，关联同一组原件。
- `SpaceS5PortalDisclosurePostgreSqlTests.cs:384–427` 通过触发器分别拒绝开始或事后引用。前者返回 503，不输出候选，无事件或引用。后者保留 200 和已输出的任务，仅查到开始事件及其一条引用，未出现孤立的成功事件。
- 本轮未改迁移、授权或安装顺序。已核开工头与工作区的迁移及两份夹具对象一致，见 `reuse-inputs.json`。沿用 `D:/CP6-test-artifacts/WP13-04/r1-20261223T112749Z/` 下 `forward/result.trx:50`、`spaceFirst/result.trx:55`、`coreFirst/result.trx:42`，每项均为一次通过。本轮不再执行这三项，也不计入定稿总数。
- 定稿回归 `audit/results/p001.trx:354` 通过 56 项，含过滤器 25、写入器 22、门户身份和控制面 9。`queries/results/p001.trx:120` 通过 17 项，含查询 14、指标 3。`catalog/results/p001.trx:30` 通过 2 项，核对迁移目录和身份依赖。
- 定稿四组共 136 项通过，失败 0，跳过 0。汇总见 `counts.json`，40 个参数组合及 42 项同名复验见 `matrix-cases.json`、`red-to-green.json`，九个端口均可重新绑定，见 `ports-final.json`。测试含排队约 1,878 秒，超过总时长三分之一的目标，扣除测试排队后约 569 秒。每组均在 900 秒内，未重复构建同一输入，未运行全量、Actions 或真实库迁移。

## R2 复核后续项

客户端需等终态审计写完才能收齐响应。一次正常查看产生开始和终态两条审计事件，看板应统计成功数，直接取事件总数会重复计数。进程中断或审计库不可写时可能只留下开始事件，不能推断查看结果。清点办法需与保留制度一并确定，目前没有事件与引用增长的容量实测数据。

通用操作日志在最终复核前记录 HTTP 状态，等待期间撤权而被拦下的查看仍可能记为 200。该记录仅表示 `HTTP_OBSERVED`，不计入空间审计成功数。由 WP13-05 在核对全部出口时处理。审计开始前的数据库故障若被执行策略包装，当前仍返回 500，这一路径仅作代码核对，尚未实测。
