# WP06-01 版本化计划策略与正式解析

## 开工不变量与实施顺序

起点是 Main `efae43b9e05ffbe342d42b76d68ee485d6864899`。总控派发到 CP6 的 DEV-2，`CP6:WP06-01` 已登记，互斥资源为 `Main:PLAN-POL-01` 和四条卡定代码路径。MAIN-HEALTH-04 的模型约定修改与本卡分开。直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP05-02、WP05-03、WP10-47 均为 DONE，拆分余卡 WP02-13b 亦为 DONE。

- 控制前驱按可信租户、准确 Site、产品、技术配置、用途、活动及来源范围定位。草稿与冻结内容均追加，保存草稿不会改变有效区间。冻结时由持久事实推导区间全集，要求预期控制头和准确被替代版本。区间半开，保留未变更区间和原版本。
- 冻结和正式解析固定经营产品、Site、双 Owner 映射、技术修订、产品单位绑定和单位版本。Main PostgreSQL 事务先核对普通读权，再锁定准确租户的商品行及既有工程／单位来源围栏。缺失、冲突和未知单位关闭该效果。
- 原键、审计、冻结内容和解析原件一次提交。重读、同体重放和异体冲突共用普通读取门，当前不可读与未知键同形。未知提交保留原意图。
- 原 MRP 安全库存计算口径和历史记录保留。当前 MRP 供给读取仍为公司级汇总，非精确 Site 供给；不能给现有汇总附上 Site 标签冒充正式 Scope。POL 的准确版本、控制和原结果供后续 MRP/SUP 与 ATP 采用。
- 先验证准确区间、冻结竞争与原键，再接策略页面和恢复。以主线原测试断言核查既有入口，再对最终候选跑一次卡定受影响集。
## 范围和当前合同

| 原卡范围 | 候选出口 |
| --- | --- |
| 将原地 Upsert 改为草稿、冻结版、生效区间与控制版本 | 新写者按当前原件和预期控制头追加 `DRAFT` 或 `FROZEN`。冻结按持久区间全集检查重叠。半开区间在准确指定被替代版时允许局部替换，未覆盖段及既有冻结内容保留。 |
| 按准确 Scope 解析唯一当前策略，维护 SafetyStock 原语义 | Scope 固定经营产品、Site、技术修订及配置、用途、活动、来源、产品单位与目录版本。解析按时点读取准确冻结版和控制头。保存解析时重核这两项，按原键钉住 Run 的历史证据。旧 MRP 仍以安全量为减项，旧行、旧 Run 和数值列原样保留。 |
| 接策略页面及缺配置、冲突解释 | 页面选择准确的 Owner 版本与作用域，输入时间窗口和显式值。缺省字段保持空值。缺冻结配置、冲突、提前期缺失、单位不明、精度不合及来源漂移均有明确原因。 |

本卡正式解析由品目策略页面消费。解析的 `MATCH` 表示准确策略成员和已复核时点，可保存解析证据。既有 `MrpEngine` 的公司级净算继续是 P1 旧用途。其原有 `Buy`／零提前期缺配置行为记为 `UNPROVEN`，对应正式供给与责任展开采用由 WP06-04、WP06-07 接续。新合同输出保留原数值及单位，不改变旧公式或把历史安全量转成 FLOOR、DEMAND 或 NONE。生产／采购资格、专业批准、日历和实际发布归各自 Owner。

### 对外入口和写者台账

| 动词与路径 | 处理和权限 |
| --- | --- |
| `GET /api/plan/item-policy` | 旧公司级归档列表，沿用原筛选和返回结构。 |
| `GET /api/plan/item-policy/{itemCd}` | 旧归档详情，存在时沿用原结构，缺失时返回 `404 PLAN_POLICY_NOT_FOUND`。此项为原卡关闭向页面提供默认策略的行为变更。 |
| `POST /api/plan/item-policy`、`DELETE /api/plan/item-policy/{itemCd}` | 原组、原请求入口和原动作权限保留。合法请求返回 `410 PLAN_POLICY_WRITER_RETIRED`，旧策略原件保持，不通过原地写或软删产生新效果。 |
| `GET /api/plan/item-policy/owner-v1/choices/{productId}?version=…` | 提供准确经营版的已读、已证站点／技术／单位组合。每一组合包含其原生引用，用户明确选择。 |
| `POST /api/plan/item-policy/owner-v1/history`、`GET /api/plan/item-policy/owner-v1/versions/{id:guid}` | 普通读门读取准确 Scope 和历史版本，历史游标以可读版本定位。 |
| `POST /api/plan/item-policy/owner-v1/preview` | 普通读门，按准确时点解释 `MATCH/MISSING/CONFLICT/UNPROVEN`。 |
| `POST /api/plan/item-policy/owner-v1/drafts` | 同事务追加草稿及审计、回执。新效果要求 `plan-item-policy:add`；首建必须提交显式空控制，后继传确切控制 UUID。 |
| `POST /api/plan/item-policy/owner-v1/freezes` | 新效果要求独立 `plan-item-policy:freeze`。输入为草稿、准确控制和可空的被替代冻结版。时间线读取完整持久集合。 |
| `POST /api/plan/item-policy/owner-v1/runs` | 新效果要求 `plan-mrp:run`，固定 `point`、`expectedVersion`、`expectedControl`，结果 Run 以原操作 UUID 关联不可变版本和控制。 |
| `GET /api/plan/item-policy/owner-v1/operations/{id:guid}` | 用可信租户、原主体及原键定位。任一引用不可披露时统一返回和未命中相同的 404。 |

草稿、冻结、正式解析共用 PostgreSQL 的 Main 授权事务和 Main Owner 原结果日志，由原结果保留审计、输入摘要及结果引用。冻结结果保留准确影响区间，供下游依据控制头采用。消息运输、原批准应用及外部发布由后续接续。

### 原键回读门

| 入口 | 原件 | 普通读门和冲突顺序 |
| --- | --- | --- |
| GET 原键 | 草稿版、冻结版及关联草稿，Run 的冻结版和控制版 | `ItemPlanningPolicyOwnerV1.Execute` 前置菜单、字段及来源动作门，`Disclose → Visible → CanRead → Sources.Read`。 |
| 同键同体重放 | 同上 | 同一 `Disclose` 投影，按当前读权取得一次原结果。 |
| 同键异体／已封闭键 | 同上 | 先由 `Disclose` 核对原引用及当前读权，随后才显示占用键或封闭状态。无可读原件统一 404。 |
| 普通列表、详情与预览 | 版本、控制、经营产品、工程映射、技术修订、站点、单位及单位绑定原件 | 同一来源动作门和 `Sources.Read`。详情与预览的命中候选调用 `Visible`；列表通过 `CanRead` 读取可展示版本。 |

页面清空会作废旧草稿和请求代次。入口包括清空按钮、复制历史版、查询或更换商品、切换 Site／技术版本、修改活动或来源、身份变化，以及草稿／冻结取得确定回执。确认回滚后的改稿入口清除相应原键，继续同体重试则保留。`policyRecovery` 管理原键和原正文，未知请求锁住改稿入口。页面测试走清空和保存按钮、身份切换事件及迟到预览，恢复单元测试覆盖历史记录无法清除当前键。

| 回执 | 比较字段 | 缺字段处理 |
| --- | --- | --- |
| 保存草稿 | 操作键、类型、结果版本及控制 | 意图和结果都核自有属性。UUID 要求有效且非零，返回版本等于返回控制。 |
| 冻结 | 操作键、类型、原草稿、冻结版及控制 | 原草稿两端均须有效且匹配，冻结版和控制均须非空且相等。 |
| 保存解析 | 操作键、类型、准确冻结版、控制及解析时点 | 两端的版本、控制及时点字段均须存在。UUID 按值匹配，时点只比较可转为有限值的时间文本。 |

### 原 AC 及 R1 边界

原目录保有 R01 44、R02 52、R03 40 项。下表记录本卡证据涉及的原编号及其覆盖范围，其他原场景保留原验收状态。[原验收目录](../../assessments/20261011/catalogs/operations.json#L8301) · [模块设计](../../../design-handbook/modules/PLAN-POL-01.md) · [R1 验收](../../../design-handbook/remediation/08-acceptance-catalog.json#L4359)

| 原验收 | 本卡证据及余项 |
| --- | --- |
| PS-R01-AC-001、002、003 | 显式 BUY 参数、准确版本和重叠失败的策略部分。真实供方资格、外购来源与采购回执由 WP14-04 核对。 |
| PS-R01-AC-006、017、018、020、026 | 提前期缺值、局部后继、同点冲突、跨租户／撤权、同键异体的政策部分。真实参数实例继续随 WP06-07 及发布场景核验。 |
| PS-R01-AC-009～016、PS-R02-TC-038、045、PS-R03-TC-003 | 旧安全量、旧结果和精确数量保留。FLOOR、DEMAND、NONE、跨桶与组合批量原算例由后续运算及业务采用核验。 |
| PS-R02-TC-001、002、011、012、PS-R03-TC-001 | 草稿和控制头、准确时点选择、冲突诊断的本卡部分。专业日历、批量/日历共存及原审批分支保持未验。 |
| PS-R02-TC-003～010、PS-R03-TC-002、004 | 原预检组合规则、独立审批、应用批准和按范围停止属于剩余专业出口。无直接实现卡的部分请总控登记 POL 专项补充卡。 |
| PLAN-IF-002-POS／NEG | 本卡交付准确控制及版本读合同。ATP R11 实例、schema pin、连续供给和全部写者的最终门由 WP06-06 采用并由 WP14-03／WP14-08 核验，当前按原 R1 保留 FENCED。 |

### 剩余出口和直接下游

| 依赖边 | 待采用的准确责任 |
| --- | --- |
| WP06-01 → WP06-04 | 固定过账供给来源、水位和互斥代表。按策略准确 Scope 与 Site 取供给，替换公司级汇总作为正式消费。 |
| WP06-01 → WP06-06 | ATP R11 端口、完整来源向量、允许用途及策略采用握手。PS-R01-AC-004、007、035、036 的 ATP 适用部分及 PLAN-IF-002。 |
| WP06-01 → WP06-07 | 正式 MRP 按需求份额、技术发生和准确日期，消费冻结版、控制与单位。覆盖 PS-R01-AC-005、008～016、032～034、039、043，PS-R02-TC-037、038、045、047、049、050、052 和 PS-R03-TC-003、007、012、016、021～023 的计算部分。 |
| WP06-01 → WP14-03 | 销售 Demand、ATP 评估与真实订单回执归属。原候选来源和真实 Scope 生效验证。 |
| WP06-01 → WP14-04 | 采购合格来源、准确数量指向和收货替代。PS-R01-AC-021、022、025～028 与 PS-R03-TC-009～011、025～027 的采购闭环。 |
| WP06-01 → WP14-05 | 正式 Make 的工程／制造许可、物料、在制和质量产出。PS-R01-AC-023、024、041、042、044 与 PS-R03-TC-012～016、028、033～035、038、040 的制造适用部分。 |
| WP06-01 → WP14-08 | 环境、迁移、权限、精度、原键、真实版本采用与全链回归。对应全部原场景在目标关闭时的实跑证据。 |
| WP06-01 → WP14-09 | 版本变化、故障、恢复、环境与生产候选采用的内控证明。固定旧版本、新效果和当前披露。 |
| 无直接实现边 | OA 原批准应用、正式停止及日历等专业参数真实前置仍缺完整采用。建议在 PLAN-POL-01 下补记明确责任卡，覆盖 PS-R02-TC-003～010、PS-R03-TC-002、004 等完整原场景。 |

WP06-04、WP06-06、WP06-07 之外的原供给、保护、发布和修复场景仍由对应 SUP/MRP 责任卡运行。历史目录、计划和真实上下游采用状态保持独立记录。

## 共用文件

| 文件 | 必要性与核对范围 |
| --- | --- |
| `CP6.WebApi/Program.cs` | 登记策略 Owner 及资源、字段目录，无共用行为变更。权限反射、种子及实际 HTTP 启动验证覆盖。 |
| `CP6.WebApi/Seed/PlanPubPermissionSeed.cs` | 向原计划策略菜单追加冻结专权。既有 11 个动作继续使用原菜单和赋权。 |
| `CP6.Tests/PlanPubPermissionAttributeTests.cs` | 仅追加本卡路由模板和 HTTP 动词登记。既有断言、归类、基线条目保留。 |
| `CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.cs` | 前滚迁移变更完整 Core 清单。新指纹从隔离库实算，排除本卡迁移和两个触发器后复得 Main 批准值。IdentityDirectory 组进入受影响集。 |

## 验证和交付状态

本机验证使用隔离 PostgreSQL 18，经营产品、技术配置、Site、单位与业务场景均用明确标记的模拟原件，经已交付 Owner 取得准确原生引用。定向红测证明原 HTTP 写通过，随后该回归与 Plan/Pub 反射共 8 项通过。首次隔离库验证发现模拟单位编码长度和技术访问目录缺项，修正限于本卡夹具。[执行原件](<D:/CP6-test-artifacts/WP06-01/exec-20261206T111859Z>) · [A–G 自查（含 E6）](<D:/CP6-test-artifacts/WP06-01/exec-20261206T111859Z/SELFCHECK.md>)

### 逐项验收

| 派工验收 | 可复查的结论 |
| --- | --- |
| 同时点命中准确策略版 | 原生 PostgreSQL 用例使用准确 WP05 产品／技术／Site 与 WP10-47 单位。替换活动得到 `MISSING`，单位绑定摘要错误得到 `UNPROVEN`。成功解析保留准确版本、控制和区间。 |
| 后继仅影响对应生效段，旧 Run 仍指原版 | 局部替换前、起点和终点分别读取。后继区间外返回旧版本，已提交 Run、旧策略行及旧 Run 原件保留，新 Run 固定自己的版本和控制。 |
| 缺配置、重叠策略和未知单位阻正式动作 | PostgreSQL 实跑覆盖缺冻结配置、缺显式提前期、持久时间线重叠、失效前驱和未知单位。页面展示对应原因，表单保留空值。正例保留 8 位小数，另以代码核对超单位精度的拒绝路径。 |
| 跨租户或当前无权的新效果被拒 | 真实 HTTP 使用原身份、另一租户和撤权／恢复场景，消费普通读门和分动作写权限，未授权尝试不落原件。 |
| 保留已提交原件，当前披露权重新核定 | 旧入口写回归、不可变触发器和迁移探针验证历史保留。对原键、详情及同体／异体重放以当前读权逐项核验，拒绝时与缺键返回同一正文。 |
| UNKNOWN 保持原键和原意图 | PostgreSQL 双连接竞争及提交后丢应答验证同一原键可恢复；换键替换已消费控制被拒。页面将原键和原正文与身份戳绑定，以原键查询和复核回执。 |

计划消费者筛选为 `MrpEngineTests`、`MrpControllerTests`、`PGT017_mrp_mutation`、`PlanConvertServiceTests`、`SupplyServiceTests` 和 `LowLevelCodeServiceTests`。未发现 MPS 直接读取旧计划策略的入口。WP05 核验 `Wp0502_r1_qualification_uses_only_the_selected_site_legal_scope`，WP10-47 核验 `Operational_catalogue_approved_native_ratio_can_be_pinned`。

`IdentityDirectoryConfiguredHttpMatrixTests`、`IdentityDirectoryConfiguredHttpPostgresTests`、`IdentityDirectoryHttpPostgresTests` 未运行，原因是席位并行且这些宿主使用动态端口。另有披露耗时统计、真实业务原件以及生产发布验收留待对应验收流程。

前滚探针逐份复核旧策略与旧 Run，验证 PUBLIC 与纯成员无直接授权、撤组后返回 `42501`。新增函数为 0，PUBLIC EXECUTE 和具名非 Owner 函数直授均为 0。新 Core 指纹为 `38a79496ef3a1c7e519315b554dcb8b7537db1941fdb3261ceec0e0c8b1a4bc4`，投影排除本卡新增对象后重得 `1142d357c7fcb5202ae812741dca98c10fb7b8fac52bec4ae617c933fa0d6fdc`。[指纹与权限探针](<D:/CP6-test-artifacts/WP06-01/exec-20261206T111859Z/core-fingerprint-final.json>)

### 后端受影响集与定向复验

| 组 | 通过／运行 | TRX SHA-256 |
| --- | ---: | --- |
| 计划策略、迁移及现有消费者 | 43／43 | `b69d637ce50d68f22effa83e766566632c5abc77209c3801a873b040a292ebbb` |
| 权限反射、种子联锁、配置及迁移归属 | 109／109 | `e6943de1fe7b84f455486786b1e7ff9f0014fc8fb0835741e3661a893682081c` |
| 身份目录 PostgreSQL 与租户读取 | 14／14 | `c061a0432f88b9fc5b3baa368c436f081067cd66f0e282f0a2494eb6c099fb2d` |
| 身份目录当前授权 | 6／6 | `2a689dabba5b09a04f9d0c631ae2d0bc679353064ea5ad1c93976251947ca0d2` |
| 身份目录安装及真实 CLI 检查（补齐 CLI 复验） | 1／1 | `fc8483afb82056ea237b05c2b3383a7fe22be0ee8f2186f342f0c0bf64c43236` |
| 身份目录安装恢复 | 1／1 | `0363383d432cfcec2b0147bcd26fb65d3904198325b3b801d660a89f5bfae550` |
| 身份目录业务函数 | 2／2 | `04bd18b5e496edecd9a99a285bd3e1d27cd5ee90bea6b61e1329689196d74f87` |
| CRM 原生身份目录 | 11／11 | `3eac7ba02eca8ef54d4189c78f5a4bf3f7d6b6671a4e6198bab73dc1b5da218d` |
| 三项新策略 Owner PostgreSQL 用例（收窄商品行锁复验，包含在首行） | 3／3 | `3fd60bd16551d8e69d38af392d8eb428d7c7a6d5c8da391de3c08cd55ec086d8` |

最终受影响集首轮为 2026-12-06 11:53:55 至 12:09:19 UTC，索引树 `5071d6ddd3d92c0d321ae3176ed67a74e225182a`。收窄商品锁和修正 Axios 配置后的受测产品树为 `f34e3e0cbfc9a24b5b77df781604b09c15c8c3d9`。其余后端组沿用首轮相同输入的结果。精确筛选器、完成时间和各次结果见原件。成功的后端受影响集共 187 个不同用例，另计的三项为复验。[首轮摘要](<D:/CP6-test-artifacts/WP06-01/exec-20261206T111859Z/FINAL.done.json>) · [策略复验](<D:/CP6-test-artifacts/WP06-01/exec-20261206T111859Z/repair-policy-row-corrected.done.json>) · [CLI 复验](<D:/CP6-test-artifacts/WP06-01/exec-20261206T111859Z/repair-identity-installation.done.json>)

### 问题与 Main 对照

| 观察 | 判定与证据 |
| --- | --- |
| 旧策略 HTTP 写红测 | 卡定行为差异。旧入口执行原地写，关闭旧写者后，历史保留和错误码用例通过。 |
| 身份目录安装首轮 1 项失败 | 验证环境遗漏 `CP6_DIRECTORY_CLI` apphost 路径。用锁定依赖构建本卡的实际 CLI 后，同一用例通过。 |
| 集中复核收窄商品行锁 | 精确商品行加 `FOR SHARE`，原工程与单位围栏继续持至提交。定向 PostgreSQL 复验 3／3，覆盖真实 HTTP、竞争与原键恢复。 |
| 前端首轮类型和构建失败 | 新 API 的 3 条 Axios 类型报错已修复。候选和 Main 的初始快照各产生相同的 181 条诊断。补齐共享 SDK、合同和派工原件后，候选类型与构建均退出 0。 |
| 远端 Main 在执行期间推进到 `4b6c63beb99bcd90885ea751e0a34efb9305d442` | MAIN-HEALTH-04 修改 Npgsql 隐式主键生成约定及对应测试。两卡路径无交集，前滚迁移历史和共享前端源码树相同。候选测试使用派工基线，另核对相对当前 Main 的候选差异。 |

完整前端快照使用 Node `20.19.0` 与锁文件依赖。`ItemPolicyView.spec.ts` 通过 5／5，Vitest JSON 的 SHA-256 为 `cfd9babd0e3410650af52178e9b306133ca53dfc363ee694c68740366fa44e0a`。`vue-tsc --build --force` 与 `vite build` 均通过，于 2026-12-06 12:14:31 UTC 完成。四个前端文件的源码摘要与交付索引逐个核对一致。[前端摘要](<D:/CP6-test-artifacts/WP06-01/exec-20261206T111859Z/COMPLETE-UI.done.json>)

DEV-2 开工登记时间为 2026-12-06 11:17:14 UTC，3 小时停模线为 14:17:14 UTC。产品候选 `codex/wp06-01@25dedf904245f0c485518c3be76d4247f56efe32` 已推送；总控已创建 Draft [PR #1384](https://github.com/GTX537/CP6/pull/1384) 并登记。台账提交仍待总控推送；PR 合并、远端采用核验、实际业务迁移、合并后冒烟与席位释放属于后续流程。后端 187 项是分轮复验后按不同用例汇总的受影响集，前端 5 项为本地受影响集。[开工核对](<D:/CP6-test-artifacts/WP06-01/exec-20261206T111859Z/preflight.json>)

本卡隔离 PG、测试宿主和编译器进程已退出。清理后 55471–55479 无监听，`work` 已删除，TRX、摘要和日志保留。[清理摘要](<D:/CP6-test-artifacts/WP06-01/exec-20261206T111859Z/CLEANUP.done.json>)

## 独立复核、定向重跑与台账生效

- 总控独立复核 [原回执](<D:/CP6-test-artifacts/WP06-01/coord-verify-20261206T122008Z/RECEIPT.md>) 判定 **FAIL**：合并树后端 186 通过、1 失败；失败为 MRP convert 行登录超时，另有 VSTest 控制监听超出复核卡定端口。复核原件保留实际失败与未运行的动态宿主。
- [定向重跑原回执](<D:/CP6-test-artifacts/WP06-01/rerun-20261206T130301Z/RECEIPT.md>) 中，合并树三轮各六行共 18/18 通过，convert 登录超时 0/3 复现。该回执整体仍为 **BLOCKED**：自动策略审查拒绝递归删除重跑 work 目录，且首轮部分监听归属未记录；测试结果不能代替这些限制。
- [总控裁定原件](<D:/CP6-test-artifacts/WP06-01/COORD-RULING-VERIFY.md>) 综合裁定 **PASS_WITH_NITS**：控制监听为总控复核卡的端口约束，登录超时按环境间歇转 MAIN-HEALTH-06。保留首轮 FAIL、重跑回执限制和裁定依据，不将原始失败改记为通过。
- 台账登记的产品 `source_sha` 为 `25dedf904245f0c485518c3be76d4247f56efe32`，`remote_main_sha` 暂存为待主线包含的产品候选祖先，并非已确认的远端合并提交。仅在 [PR #1384](https://github.com/GTX537/CP6/pull/1384) 合并，且总控核实远端同时包含产品候选和本台账提交后，本卡 DONE 登记方生效。`PLAN-POL-01` 目标保持 PLANNED，原 AC、必需修订及各后继实际采用均按剩余出口继续核验。

### 有效时间与迁移登记

- 唯一执行轮按 [launch.ps1](<D:/CP6-test-artifacts/WP06-01/dispatch-20261206/launch.ps1>) 最后写入 UTC `2026-12-06T11:13:24.7051724Z` 至 [run.done](<D:/CP6-test-artifacts/WP06-01/dispatch-20261206/run.done>) 完成 UTC `2026-12-06T12:18:39.2760126Z` 相减，得 **3,914.571 秒**（按毫秒登记）；不计总控复核、等待和台账工作。M 卡预算 14,400 秒，未使用缓冲，无新增拆卡。
- 新增前滚迁移 `20261206120000_ItemPlanningPolicyVersionsV1`，路径 `CP6.Persistence.PostgreSql/Migrations/Core/20261206120000_ItemPlanningPolicyVersionsV1.cs`。隔离 PostgreSQL 验证旧原件和直接授权，未迁移真实业务库。[迁移与 Core 指纹原件](<D:/CP6-test-artifacts/WP06-01/exec-20261206T111859Z/core-fingerprint-final.json>)。同时按身份目录 Core 指纹过渡规则更新 `CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.cs`。

## 改动文件

| 范围 | 文件 |
| --- | --- |
| 策略核心 | `CP6.Core/Services/Plan/ItemPlanningPolicyContractV1.cs`、`ItemPlanningPolicyOwnerV1.cs`、`ItemPlanningPolicySourcesV1.cs`、`ItemPlanningPolicyStoreV1.cs` |
| PostgreSQL | `CP6.Persistence.PostgreSql/Migrations/Core/20261206120000_ItemPlanningPolicyVersionsV1.cs`、`CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.cs` |
| HTTP、权限和注册 | `CP6.WebApi/Controllers/Plan/ItemPlanningPolicyController.cs`、`ItemPlanningPolicyOwnerControllerV1.cs`、`CP6.WebApi/Program.cs`、`CP6.WebApi/Seed/PlanPubPermissionSeed.cs` |
| 后端用例 | `CP6.Tests/Erp/ItemPlanningPolicyOwnerPostgreSqlTests.cs`、`CP6.Tests/ItemPlanningPolicyEntryTests.cs`、`CP6.Tests/ItemPlanningPolicyMigrationPostgreSqlTests.cs`、`CP6.Tests/PlanPubPermissionAttributeTests.cs` |
| 前端 | `cp6.web/src/api/plan/itemPolicyOwner.ts`、`cp6.web/src/auth/itemPolicyRecovery.ts`、`cp6.web/src/views/plan/ItemPolicyView.vue`、`ItemPolicyView.spec.ts` |
| 交付 | `docs/development/evidence/WP06-01/DELIVERY.md` |
