# WP10-57 隔离目录库位写入合同

DEV-2 从 `codex/wp10-57` 的 `984f003f8e3ae31d885813f1252133837ddf3b23` 开始。工作范围以[任务定义](../../task-definitions.json)及[单卡计划](../../task-plans/WP10.md#wp10-57)为准。

## 与采用 Owner 的交接

仅允许原仓的隔离目录。B 表示 `T_WmsBin`，S 表示 `Space_Location`，L 表示 `T_Location`。新版能力为 `Main.Wms.SpaceBin.DraftWarehouse.v1`，沿用 L 的旧隔离能力。B 不提供容量、库存、移动任务或拣选资格。没有新增 HTTP、页面、部署或模拟服务注册。

| 依据 | 参加者核对内容 | 缺字段处理 |
|---|---|---|
| 原执行 | `SpaceBinExecutionV1` 的租户、原主体、独立执行 ID、Canonical、代次、Site、仓码、Publication 命名空间、ID、版本及语义摘要 | 空标识、空串、失效引用或用目标代替执行均拒绝 |
| 保护 | WriterBinding 的 Owner 为 `WMS-MASTER-01`，Protection 的 Owner 为 `SPACE-PUB-01`。逐一核 ID、版、摘要，验证原仓、Epoch、有效窗和最新代次 | 无已提交原件、错 Owner、范围变化、过期或代次落后均拒绝 |
| 目标 | 完整 `SpaceTargetPrecheckV1` 保留前检操作、TargetId、WarehouseId、定义四元组、ADOPT、READY、CutDigest、全员及顺序。复用 WP10-49 实际 Pin | 不取可见子集，不按决定 ID 反推原执行 |
| 成员 | S.Id 等于 B.Id，独立 L 由原映射决定。保留源版本、父级、L 业务与控制前驱、映射四元组、操作号和真实参加结果。初始化返回的 CanonicalId 仍按旧合同等于 TargetId | CREATE 必须有计划，REUSE_EXISTING 必须有前驱。映射 Owner 固定为 `Main.Wms.SpaceTargetMapping.v1` |
| B 整行 | `Before` 是带行版本的 PostgreSQL 原行，`Next` 含全部业务与审计列。行版本由原生触发器生成。无差分只验，有差分保留创建信息、锚和准确前驱 | 仅新建允许空前驱。可空审计字段保留原值和空值语义，实际写集按完整行核对 |

外层只向 `BindOwnedAsync` 交付已经核准的证据投影。投影和 Main Owner 原件账同笔落库，数据库仅向受信原件方保留签发权。普通消费角色不能写入来源、保护、授权或逐员结果。该边界不提供自行建立发布原执行、Canonical 或签发批准的外部接口。

原执行在同一 `CP6Context`、连接和原生事务内调用 `EnlistOwnedAsync`。外层 `OperationsOwnerV1` 先取认证门、业务表与主数据锁。参加者固定来源、保护、仓库功能与在途控制，复用目标租户锁和已提交的定义、前检。随后沿用 Site、楼层、源位置、B、初始化和控制表、仓库消费者及层级锁。按前检顺序调用 `EnlistSpaceAsync`，只接受隔离新建或准确复用。由受限数据库函数按原件写 B。提交回调重核当前授权、原仓、功能、保护、代次及实际写集。数据库另以延迟约束核对原件和实际成员。只有外层决定提交。

首轮独立复核发现，外层事务留有未释放的保存点时，首次创建作业库位 L 会触发主线既有的初始化保护（`23514 / LOCATION_INITIALIZATION_REQUIRED`），整笔采用被拒绝。外层回滚后，B、L、批次、成员、许可和初始化原件均无新增。本卡未改动这项保护。WP10-50 须由外层事务直接调用参加者。若确需嵌套保存点，须先另行验证首次初始化的事务归属和回滚行为。

## 迁移与旧入口

迁移采用 `20261222190000_SpaceBinAdoptionFenceV1`，避开预登记的 `20261222163000` 与在途 WP04-10 的冲突。只前滚。保留历史 Core 与 Space 安装脚本，基于既有固定迁移中的两段函数更新 `reserve_code` 和 `ready`。只重绑 B 的 `warehouse_draft_use`，不修改其他消费者共用的 `use_guard`。不回填历史 B，不改既有唯一约束与行版本机制。

受管身份和仓码由独立锚表登记。旧发布、重试、停用和另一适配器在版本幂等判断前识别受管锚。墓碑清理遇到隔离目录拒绝整次清理。漂移扫描只排除有原件、实际 B 和源版本匹配的隔离项。未登记旧仓保留原有授权和请求合同，旧写入不会新增 CREATE 能力。

## 依赖及验收出口

| 依赖方向 | 覆盖与保留出口 |
|---|---|
| S01-02、S01-07、S02-00 → 本卡 | 沿用可信租户、封闭原生引用、同连接事务，内部类型用 Guid 比较，不增加外部正文 |
| WP02-03、WP02-10、WP02-13 及 WP02-13b → 本卡 | 原主体、动作权限、范围、终检、审计和原操作账 |
| WP10-01 → 本卡 | 真实隔离初始化、父子 L 和复用原锚。MD-TC-016、019、020 仅覆盖参加者 |
| WP10-25 → 本卡 | 复核原仓范围、功能配置及在途控制。未获得任何作业许可 |
| WP10-49 → 本卡 | 完整目标与已提交前检。MD-TC-018、021 覆盖错仓与第二成员失败 |
| 本卡 → WP10-50 | 唯一直接下游。具名接收、原执行建立、全保护与单写者切换、原 Publication、映射和基准、整组 writeSet、回执、确认及页面仍待联验。AC-013、AC-014、TC-040、041、042 和整组原键恢复不在本卡核销 |
| WP10-50 → WP13-09 | 按原卡备注保留真实来源交付联验。未执行真实交付、启用或切换 |

## 本机验收

证据目录为 `D:/CP6-test-artifacts/WP10-57/exec-20261222T231305Z/`。十项目 Release 使用 /m:2。每次构建和测试均经 heavy-guard，测试按输入复用构建，PG18 隔离端口限 55471–55479。仅以标注 SIMULATED 的发布和保护输入替代外部来源。使用真实 Main Owner、权限、前检、数据库事务与原件恢复。

| 验收 | 复现入口及证据 |
|---|---|
| 父子、混合、复用、隔离及旧写者 | `SpaceBinAdoptionPostgreSqlTests.cs` 的 parent_child、mixed_reuse、old_generation，分别核独立连接的落地原件、旧 L 全行与 B 版本、跨仓及旧仓合法路径 |
| 反例与恢复 | 同文件的 exact_input、second_failure、savepoint、rollback_after_actual、serialization、final_check。保留 new01 的迁移列歧义、new02 的测试楼层重码和 extra01 的混包失败。最后一项证明仅按登记成员核对仍会遗漏额外写入，已加本事务 B 实际增删改计数 |
| 前滚与就绪 | forward 用例逐份核原件并验证权限。orders 的三个用例覆盖两种安装顺序、逐项破坏及旧仓兼容。catalog01 生成 Core 目录，依赖投影无变化。gates-legacy 验证两项目录门禁、旧消费和普通库存 |
| 已有回归 | targets 验证目标定义、只读范围、事务锁、初始化与历史权限。未运行全量、真实库、Actions 或部署 |

按用例名去重共 90 个通过，无跳过。10 个新增用例中，catalog01 复验受提交计数及授权调整影响的 7 个，new02 复用 exact_input 与 savepoint，extra01 复用 old_generation。两种安装顺序及旧仓前滚 3 个沿用 orders 的结果，随后未改安装顺序、就绪判定或历史原件。最终目录编入后，gates-legacy 通过 59 个，targets 通过 18 个。完整命令、各轮失败记录及计时见本机派工回执。
