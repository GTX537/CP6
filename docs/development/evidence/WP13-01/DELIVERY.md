# WP13-01 空间源身份与正式 WMS 映射目录

## 实现不变量

- 可信上下文确定租户。站点由物理 Site 原件证明，位置按同租户 Floor.SiteId 与 Location.FloorId 定位。仓库旧空值只在旧语义下回退。法人、正式仓库和作业锚均不按编码推断。
- 位置标识、源修订、版本原值、非法原文、并发标记、旧发布号均分开。源修订按正 int64 十进制字符串交换，缺少原件时留空。精确旧修订不能跟随新头。克隆未改内容沿用原修订，最大值允许读取，拒绝再增。
- WMS 决定只读。保存和查回原件均核对真实身份与当前披露范围。当前决定失效不改写历史，也不给发布、采纳、建位或库存效果。
- 持久化使用同一个 PostgreSQL 事务保存原键、原输入、原结果、审计与检索索引。提交结果未知时以原键恢复。目录只采用已提交原件。
- 普通站点页面可显示历史字段、未知和冲突，不以未知扩大查询范围。前端按身份、请求序号和标识校验返回值。

## 范围与开工核对

本机主总控派发 DEV-2，分支 `codex/wp13-01`。起点与远端 `GTX537/CP6` 的 `main` 均为 `7a0aa37057d2a467075159fb6384085a7c79bef1`，初始工作树干净，远端无同名分支和打开的 PR。登记文件已切换 DEV-2 到 Windows。S01-02、S01-05、S01-07、S02-00、WP02-10、WP02-13、拆分余卡 WP02-13b 和 WP10-49 均为 DONE。

依据 [原卡](../../task-plans/WP13.md#wp13-01)、[定义](../../task-definitions.json)、[台账](../../roadmap.json)、[原验收目录](../../assessments/20261011/catalogs/foundation.json)、[实施评估](../../assessments/20261011/implementation-assessment.json)、[主数据设计](../../../design-handbook/modules/SPACE-MASTER-01.md)、[发布设计](../../../design-handbook/modules/SPACE-PUB-01.md)、[PostgreSQL 基线](../../08-postgresql-baseline.md) 和 [WP10-49 采用边界](../WP10-49/DELIVERY.md#合同与采用界面)。

## 旧原件与合同

| 原字段与入口 | 使用边界 |
| --- | --- |
| `CP6Context.CurrentTenantId`、`Space_Site.Id` | 使用原 `space-site:query`、完整 Scope 5 和 `PhysicalSiteIdentityReaderV1`。WP10-49 及旧站点都没有法人原件，返回 `UNPROVEN`，不从 TenantId 补法人。 |
| `Space_Site.WarehouseCd`、`SiteCode` | `LocationPublishService.cs:532–540` 的 null 或空串回退只作旧值说明，保留原字段。旧发布超过 10 字符的拒绝仍在原处。 |
| `Space_Floor.SiteId`、`Space_Location.FloorId` | 沿用同租户原挂接关系，未挂楼层不拼入任何站点。保留原未放置查询。楼层、位置编码和 CodeOrigin 为来源信息，不作为匹配键。 |
| `Space_Location.Id/RowVersion/Version` | 依次表示 S、原并发标记、逐位发布号。原 Status 与位置内容参与摘要。DesignV1 的 ModelVersionId、LogicalId、SourceId/SourceRef 与 legacy Id 没有无条件等价关系。`SpacePublishOrchestrator.cs:1091` 的旧 NextExternalVersion 回退只保留在旧发布。 |
| `SpaceNativeOriginalV1` | SPACE 内部原件参加入口，核租户、站点、位置、楼层、并发标记、内容摘要和前驱。隔离测试使用标记为 SIMULATED 的历史原件。没有受信来源就只显示旧数据，不从普通 DTO 或 URL 接收新修订、法人和映射批准。 |
| `Main.Wms.SpaceTargetMapping.v1` | WP10-49 交付候选 `1230cba53b18cbb379cfd8e6b9f808024845b9a6` 的合同、证据服务和 `ILocationAdoptionDecisionsV1` 与本卡基线逐文件一致。按 Owner、UUID、版本和摘要精确回读，当前性在相同外层事务内复核。CREATE 是计划，REUSE_EXISTING 是已有 L，均不代表采纳。 |

实现位于 `CP6.Core/Services/Space`，可直接参加 Main 原生事务并复用内部 Mapping Owner 合同。测试在 `CP6.Tests/Erp` 复用已有真实 Program、授权、WMS 及 PostgreSQL 夹具。原 `SpaceMasterController.cs` 仅改为 partial，新增分文件用已注册的服务，保持既有构造、46 个控制器和权限豁免边界。原 `siteApi` 增加两个只读调用，`SpaceSiteView.vue` 增加只读抽屉和刷新清理。原 CRUD、旧客户端发布、部分成功和历史 SQL Server 证据不变。

## 持久化和读取

1. `RecordAsync` 只接受 SPACE 内部已核实的准确原件，不暴露给浏览器。参加者 `RecordOwnedAsync` 不提交。Main Owner 外层以可信租户、原主体和 PostgreSQL ReadCommitted 事务锁定授权和原件。新登记另核站点编辑权，原结果按原主体、Site 与 S 恢复。
2. `cp6_space_source_v1.observations` 保存租户、Site、S、观察次序、原生版本、非法原文、源修订和原操作索引。原正文、字段来源、上个修订的摘要及 WMS 决定引用在不可变 `cp6_main_owner_v1.operations`，同事务写审计。只有两边完整匹配、已提交的记录可检索。既有 Owner 无表结构改动，未加函数或触发器。
3. `GET /api/space/site/{site}/source-identities-v1` 按站点分页，每页 20 项。精确修订用相对路径 `/{source}/revisions/{revision}`，原结果用 `/{source}/operations/{operation}`。历史披露与当前性分开。未登记不请求 WMS，已登记须按原 Owner 权限重新读取。旧 S 与 B 同值由 WP10-49 在批准时强制，L 严格来自原决定。
4. 存在 WMS 引用时先取原决定再执行当前性复核，复用该路径已持有的 Site、Floor、Location 锁。缺少映射时只取源锁。保存点回滚通过物理持锁和原事务局部登记判断。登记前及外层提交前均排除当前事务写入的源表。切换站点、关窗、刷新或换身份时丢弃在途结果。

| 原 scope 和验收 | 证据 |
| --- | --- |
| 租户、法人、Site、楼层、源与正式映射 | `HTTP_exact_revision_and_original_hide_missing_children_partial_scope_and_revocation` 使用两个同码租户，核对真实 WMS 决定、历史修订和原键。 |
| 原生版本、非法 lineage、位置修订分别可追溯 | `invalid_native_lineage_never_becomes_a_revision_and_max_does_not_wrap` 覆盖缺失、空串、零、符号、前导零、空白、指数、小数、越界与最大值。 |
| 普通查看、映射冲突与发布资格分开 | `SpaceSourceCatalogue.spec.ts` 在真实站点组件点击入口、切换站点和身份、拒绝错位结果，目录从不授予发布。 |
| 旧空字段可查，未知显式呈现 | `HTTP_legacy_empty_warehouse_keeps_long_code_without_expanding_scope` 校验旧空值、回退来源、版本分离和未证状态。 |
| 同源准确修订与正式位置 | `approved_reuse_of_real_B_and_L_keeps_long_S_and_existing_controls`、`r7_never_follows_r8_and_unchanged_clone_keeps_revision` 分别验证 REUSE_EXISTING 和 CREATE。 |
| 31 字符不截断、不散列造码 | 真实原编码与原 B、L 三个值同时核对。原 L 的占用量及封锁状态保留，CREATE 计划不建位。 |
| 未知不扩仓、跨租户同码不合并 | `missing_mapping_never_queries_wms_and_unplaced_has_no_inferred_site` 以 SQL 拦截器检查查询，HTTP 两租户对比未命中和拒绝正文。 |

## 比较与缺字段处理

| 对象 | 比较条件 | 缺字段处理 |
| --- | --- | --- |
| 目录响应 | 站点、页号、源 UUID、返回租户一致性、唯一成员和请求序号 | 标识、摘要、状态或版本形状不完整时不显示决定。明确未证允许无映射。 |
| 原件复核 | 双侧 Site、Tenant、Floor、S、B、L、Target、仓库、源修订、内容摘要、模式及决定身份和版本 | 双侧各自校验必需字段、非空 UUID、摘要及正 int64 字符串，任一缺失就清空，不能以同缺匹配。 |
| 写入回执 | 无浏览器写请求。内部原键按 Actor、合同、Site、S、原输入摘要与完整字节比较。 | 无原件或不可读同体隐藏。原件可读后才报告同键异体。 |

## 原验收与剩余出口

根台账 `SPACE-MASTER-01` 的原 AC 分母为 8。以下沿用 `foundation.json#/targets/20/cases/0..7`，不提升整项验收状态。原 `runtime_case_ids`、`revision_outputs` 均为空，未绑定的 R1 场景没有可报告的运行编号。R2 两个细化场景留在 XM08 下。

| 原 AC | 本卡覆盖 | 未运行的完整场景与责任 |
| --- | --- | --- |
| AC-XM01 | 旧 WarehouseCd 空值回退可查看，映射未证且不授予发布。 | WP13-08 的真实新发布缺证阻断。 |
| AC-XM02 | 目录读写不触达库存效果。 | WP13-03 分区移动与引用保护，WP13-08 冻结快照，WP14-07 联验。 |
| AC-XM03 | 缺少 WMS 决定时不造 L 或正式通路。 | WP13-03 无巷道草稿写入，WP13-08 全目标父子校验。 |
| AC-XM04 | 可按准确修订回查变化前的原件与映射。 | WP13-03 已关联货架的实际变更，WP14-07 库存联验。 |
| AC-XM05 | 31 字符源编码原文保留，未截断、未散列造码，未建正式位置。 | WP13-03 编码提案，WP13-08 正式发布准入。 |
| AC-XM06 | NOT_RUN。目录没有 proposal 写入口。 | WP13-03 同提案重复应用和规则失效。 |
| AC-XM07 | 读取真实 WMS 批准，目录留痕后 WMS 作业位置与 B 未增加。 | WP13-03 编码预检及 Apply 全链。 |
| AC-XM08 | 只检验旧原件准确回读和源修订变化。 | WP13-03 预览失效、受保护位置与重建。 |
| XM08 R01，/cases/1 | r7、r8 分别读取，未改克隆复用，最大值可读、拒绝回绕。 | WP13-08 封存固定 r7，WP13-03 真实编辑。 |
| XM08 R03，/cases/7 | NOT_RUN。本卡未改任何设计写者。 | WP13-02 Ready 且持久冻结时的全部写门。 |

| task-definitions.json 直接下游 | 接续点 |
| --- | --- |
| [WP13-02](../../task-plans/WP13.md#wp13-02) | 在全部真实写入口接入永久冻结门。 |
| [WP13-03](../../task-plans/WP13.md#wp13-03) | 原命令、完整差异、内容变化、保护与合法源后继。 |
| [WP13-06](../../task-plans/WP13.md#wp13-06) | CAD/Excel 原始来源、逻辑位置与冲突预览。 |
| [WP13-08](../../task-plans/WP13.md#wp13-08) | 封存完整 Target、准确位置修订与独立发布权限。 |
| [WP14-07](../../task-plans/WP14.md#wp14-07) | 工程、OA 和 SPACE 实际采用闭环。 |
| [WP14-08](../../task-plans/WP14.md#wp14-08) | 跨域撤权、未知与迟到恢复。 |
| [WP14-09](../../task-plans/WP14.md#wp14-09) | PostgreSQL 存量原件、旧写者与兼容回退演练。 |

WMS 实际采用和停止分别由 WP10-50、WP10-51 接续。存量来源证明、真实法人映射、生产采纳与根台账未绑定场景均未证。未做真实库迁移、部署或 Actions。

## PostgreSQL 对抗探针

下列方法均在 `CP6.Tests/Erp/SpaceSourceIdentity*PostgreSqlTests.cs`，省略共同前缀 `SpaceSourceIdentity_`。

| 探针 | 观察与处置 |
| --- | --- |
| H1 `no_self_written_source` | 红态同事务无值变化的楼层 UPDATE 被接纳。加入本事务写统计及排他锁核查，登记和外层提交都检查。复验返回 SPACE_SOURCE_UNCOMMITTED。 |
| H1、H3 `committed_only_and_one_site_lock_after_savepoint_rollback` | 保存点内取两次相同根，Site/Floor 各 1 次，回滚后各累计 2 次。新观察在本事务精确读取和第二连接都不可见，外层回滚后原键不存在。 |
| H2 `HTTP_exact_revision_and_original_hide_missing_children_partial_scope_and_revocation` | 旧版、错误子键、跨租户、部分 WMS 范围与撤权的 404 正文逐字节相同。 |
| H3 `one_native_lock_with_approved_WMS` | 红态 Site/Floor 请求为 1/2。先复核 WMS，再按本连接真实持锁补齐，登记后为 1/1，另起精确读事务累计 2/2。 |
| H4 `native_tag_replay_on_another_source_and_late_revocation_leave_no_journal` | 同发布号的另一位置拒绝错误来源。写索引时注入编辑权撤销，最终复核回滚，不留原结果。无 HTTP 强标签写入口。 |
| H5 `r7_never_follows_r8_and_unchanged_clone_keeps_revision` | r7 已登记，先报 r9 时拒绝缺口，补 r8 后可登记 r9。旧 r7 仍按原 Mapping 决定回查。未涉及 WMS 入站采纳的补链。 |
| F2 `concurrent_same_operation_retries_40001_and_recovers_lost_commit_once` | 第一次 INSERT 注入 40001，第二次丢失 COMMIT 回包，原键恢复。同体并发只存一份，异体冲突。 |
| H6、H7 | 无跨桶计量，无设计卡文档验收。REUSE 单独验证既有数量和状态未变。 |

## 验证方法与原件

证据根目录为 `D:/CP6-test-artifacts/WP13-01/exec-20261216T003109Z/`。构建目标为 CP6.Tests、Release、.NET 10。PostgreSQL 18 隔离库使用 55471，真实 HTTP 由现有夹具按 55474–55479 分配。浏览器回放服务和 gstack 分别使用 55478、55479。测试脚本显式设置 DOTNET_ROOT、隔离目录并禁用构建服务器。每条构建、发现和运行命令分别持有 `heavy-guard.ps1 WP13-01-<组>-<步骤>` 锁，先验方法清单再跑。完整参数、时间、退出状态及文件哈希见 `steps.tsv`、每组 `list.json`、`methods.txt`、`test.json` 和 `TRX-SHA256.tsv`。

```powershell
# 在 DEV-2 已核实的仓根调用证据脚本。使用新的组名和隔离目录重放。
$b = 'D:/CP6-test-artifacts/WP13-01/exec-20261216T003109Z'
python -X utf8 "$b/step.py" candidate build
pwsh -NoProfile -File "$b/group.ps1" source-recheck 'FullyQualifiedName~.SpaceSourceIdentity_' '\.SpaceSourceIdentity_'
```

- `red3` 对主线产品加两条新测试，实际 HTTP 返回 NotFound，前滚目录无预期直接授权。修正后同一测试在 `confirm` 通过。`probes` 是上述 H1 和 H3 两项真实失败。
- `red` 的首次构建被参数拆分阻断，改为 /m:1 后构建成功。`red2` 两项在夹具路径前缀检查时失败，使用新的 permission-consumption-* 路径复验。这两次不作为业务红态。
- `generate` 运行 MAIN-HEALTH-05 的 Reviewed_catalog_matches_packaged_migrations，产生的 Core 目录差异只有本卡迁移。最后重新构建并关闭输出开关复验。未用生成结果替换身份依赖目录。
- `redWeb` 旧页面没有映射入口，三项失败。`devWeb` 测试命中隐藏列模板，改从实际数据行点击。`verifyRed` 复核响应原地修改了原对象，改为完整核对后替换并丢弃错位响应。`finalWeb` 曾因直接引入 HTTP 客户端使旧页测试套件加载失败，已移至原 siteApi，不改旧测试。
- 浏览器使用本机 gstack Chromium 和 Vite 挂载真实 SpaceSiteView、Element Plus、列表及抽屉。用 `devOnly` 的实际 Main HTTP 模拟业务响应回放，已与 `confirm` 逐项核对字段结构和关键语义。浏览器未直连登录会话，撤权限用 404 回放。真实权限拒绝另由 Main HTTP 测试覆盖。旧站点长码、已登记原决定、撤权清空分别见 `legacy.png`、`approved.png`、`revoked.png`。保留 `browser-hashes.json`、`browser-requests.txt`、`browser-schema.json` 及重放脚本。页面挂载夹具没有真实路由注入，未验楼层导航。

## 定向结果

候选产品与测试树 `ddb8b6975b2a54b9b11d7d3d3499947084b76488`，逐文件对应 `candidate-SHA256.txt`。最终 .NET 构建退出 0，315 个警告、0 错误，未在本卡源文件发现编译警告。前六组计入最终结果，合计 **285 通过，0 失败，0 跳过**。生成、探索和红态均另列。TRX 相对于上文证据根目录。

| 组 | 通过/失败/跳过 | TRX | SHA-256 |
| --- | --- | --- | --- |
| 候选源身份、HTTP、迁移及探针 | 13/0/0 | `confirm/tests.trx` | `e5f323d10bd1c393495cee7027c407effb86cac72c01e7d3c4cfd115ec7f88e6` |
| WP10-49 与旧发布 | 16/0/0 | `final-wms/tests.trx` | `fbd24c5f4ad821f007a4c40180e605f11a198a67c38a2f8ea1bb501399f225ae` |
| 旧主数据、发布与 B 消费 | 84/0/0 | `final-legacy/tests.trx` | `6a7a9ebbcfd3725eb89a823175194b78edc516b606d46253f6449d8f57c106d5` |
| Core 目录 | 5/0/0 | `final-catalog/tests.trx` | `8535c8982974f730eaf3a7446eba2ccbc3ce34ae72c34b8c88c680247d1c2b91` |
| 权限反射含 Space | 76/0/0 | `final-reflection/tests.trx` | `8f9e313a624a796c517fd508402e4161d6f94da14bae80ea59a3a32e0802a5dd` |
| 权限种子 | 91/0/0 | `final-seed/tests.trx` | `14b1f704fe330870971d5c6565a51ff53957b43e4ad9735a6ff88e1ef54f16fb` |
| 目录生成器 | 1/0/0 | `generate/tests.trx` | `9fece9eee67789a8cf874ae7a4e0a1364b33ca46ec1524c15530fb7038731ae9` |
| H1/H3 功能红态 | 0/2/0 | `probes/tests.trx` | `f2da974a413447cea67b2467137a2bd24ec5ee53f045506191ad5e0ac6d41a07` |
| 夹具前缀错误 | 0/2/0 | `red2/tests.trx` | `d8e83caf9615dc68f178391331f2bd4025d29f691922a2f125a4ce163c904520` |
| 基线 HTTP 与迁移红态 | 0/2/0 | `red3/tests.trx` | `0a1dbcaa3f2ba04136d85fd63f8dfca41aafb1feb49aa4cb6cc072588bb0947f` |
| 中间候选定向 | 8/0/0 | `devOnly/tests.trx` | `5bcfdf869813514fc03f61904d2a4d300cca3cb7a5fa1005ad89ea5ad649758a` |

按 [按变更影响验证](../../verification-by-impact.md) 选择新服务和直接调用链、WP10-49、旧主数据及发布、原 B 消费、Core 目录、授权反射和种子。旧页面与调用方均保留原断言。未执行全量、生产发包、真实迁移、发布和远端采用。

### 前端红绿与受影响范围

在 `cp6.web` 通过证据目录的 `step.py` 调用独占锁。红态聚焦 SpaceSourceCatalogue.spec.ts，最终加跑既有站点和 WMS 目录组件。

```powershell
python -X utf8 "$b/step.py" webCandidate vitest node node_modules/vitest/vitest.mjs run src/views/space/master/__tests__/SpaceSourceCatalogue.spec.ts src/views/space/master/__tests__/SpaceSiteView.spec.ts src/views/wms/LocationListView.spaceTargets.spec.ts --maxWorkers=1
python -X utf8 "$b/step.py" webCandidate tsc node node_modules/vue-tsc/bin/vue-tsc.js --build --force
```

| 运行 | 结果 | 日志 SHA-256 |
| --- | --- | --- |
| `redWeb/vitest.log` | 0 通过、3 失败，旧页缺入口 | `b837318d7a2461e47d8895868d706fad0efffa958acfbe908313b2367539a66c` |
| `verifyRed/vitest.log` | 3 通过、1 失败，复核修改原对象 | `06f5332d200713f6933e38368deac92dfcaa652129ebbec7675937b9b867d94d` |
| `webCandidate/vitest.log` | 3 份规格、10 通过、0 失败、0 跳过 | `b84bf78e0c41a78fdfabe3fce3b82d2651ad75b12206fc87504d022af5d5cd1f` |

最终 `webCandidate/tsc.json` 记录 `vue-tsc --build --force` 退出 0，日志 SHA-256 为 `1eabc77f59182cd58c80ca566f6a366677e8199fd2d6b2201ed531bc5cd46811`。未运行完整前端打包。定向检查不代替夜间全量或独立复核。

## 交接

16 个产品及测试文件以外只加入本报告。未触碰并行卡的 WarehouseDraftV1、fence 扫描、Program.cs、审批派发或台账文件。工作区及分支保持登记，待主总控交接。提交、工作流双侧检查、清理和计时原件见本卡外置回执。
