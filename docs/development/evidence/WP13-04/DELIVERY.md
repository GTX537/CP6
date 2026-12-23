# WP13-04 三维仓库门户的成员授权与字段映射

基线 `959771915de0ea41763aaa3f66a5eb843fab78ff`，登记名 WP13-04x。任务范围见[卡定义](../../task-definitions.json)和[WP13 计划](../../task-plans/WP13.md#wp13-04)。合同采用[共享消费者映射第 2 节](../../../design-handbook/remediation/07-shared-consumer-mappings.md)及其 1.0.0 字段表与原件结构。未修改台账、设计冻结材料或历史客户端。

## 读取、持久化和复核

1. 保留 `SpaceExternalPortalController` 的五条 GET。组织选择沿用可不带组织的既有入口。站点能力、场景、库存、任务在 PostgreSQL 上使用服务端绑定。对外不接收绑定、字段投影或角色列表，普通读取不产生业务命令键。
2. `SpaceS5CurrentAuthority` 在 Space 持有的原生 ReadCommitted 事务中接入同一连接的 Core 上下文。先取认证根与 Scope 租约，复核当前登录原件和唯一外部身份，再锁组织集合根及按种类、ID 排序的授权和策略根。读取按组织、本人、有效期及资源复用 `SpaceAccessEvaluator`。指定策略不可用时原范围拒绝，未指定时保留 null、字符串 0、null，且无可用字段。
3. Main 在线源为 `CurrentFieldPermissionSourceReaderV1`，当前投影用 `PostgreSqlPermissionReader` 在同一事务重新读取。核对完整封存字段、有效角色及每条实际聚合结果。投影版本取 Main 原权限摘要，源版本含用户、角色修订和原行。字段决定用 Main 原算法，真实存行先取 MIN，完整域全缺才补 1。原外部门户动作由只读请求、有效外部成员及相同资源的匹配条款决定。站点摘要不能作为行导出权限。任何字段都不授外部写。
4. `SpaceS5AuthorizationV1` 仅前滚。九张 Space 权威表的增删改推进独立集合版本。组织根覆盖成员及授权集合的变化，授权根覆盖四类范围子项，策略根覆盖共享策略及字段。保留删除后的根。原件保存组织和成员的独立版本、完整有序授权与策略向量、对应条款、集合引用和权限原件。所有长版本用十进制字符串，行版本为八字节 Base64。原生引用包含合同及结构摘要、原始字节、字节数和摘要。附件只对业务原表的直接授权角色按权限开放。
5. 原件号兼作本地核查引用。外部取数在锁外，响应前核实当前发布版，另开短事务通过当前读门，再核已提交原件并逐字节比较重算结果。有效期取会话、租户、成员、授权期限和下次生效时点的最早值。原件失效丢弃候选，源不可用返回 503。只对已确认回滚的 40001、40P01 整笔有限重试。提交回包丢失后按同一内部号查原件并重验，不另发新号。
6. `SpaceS5FieldMap` 从指定文件读取固定摘要的批准映射，在宿主封存前登记。按实际 JSON 成员递归核对结构允许列表、复合叶子及可空省略条件。场景 35 项对应 50 条路径，库存 11 项对应 11 条，任务 15 项对应 17 条。派生搜索、排序、聚合和导出共用逐项相同的路径表。场景楼层按标识稳定排序，免用隐藏楼层值。先裁去 Access 3 的字段规则，再按匹配行使用原有遮罩。仅门户范围拒绝的 404 将问题正文的 instance 固定为门户根，保留原追踪字段。

## 原验收及剩余出口

[基础目录](../../assessments/20261011/catalogs/foundation.json)中 SPACE-EXT-01 保留六项原分母。[运营目录](../../assessments/20261011/catalogs/operations.json)无同名目标。

| 原项 | 本卡核对 | 剩余出口 |
| --- | --- | --- |
| XE01 | 按真实租户、主体、组织、有效成员确定身份，无显示名回退 | WP13-05 负责邀请、接受、合作方管理及全出口 |
| XE02 | 场景发布不改变站点及同条款导出许可 | WP13-05、08、10 联验新发布后全部出口 |
| XE03 | 仅当前 Published 版，核场景身份，白名单排除内部决定 | WP13-08、10 核完整正式来源和晋升 |
| XE04 | 保留场景、库存、任务版本不符拒绝路径 | WP13-05、10、14 核真实运营范围和来源 |
| XE05 | 新站点、其他授权的资源或导出位不能拼接 | WP13-08、10 联验更宽 Target 及真实采纳 |
| XE06 | 集合增删、策略、成员和字段变化废弃旧绑定 | WP13-05 负责分页、缓存、导出执行和下载时重核 |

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

## 验证记录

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
