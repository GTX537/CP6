# WP10-05 库存完整切点、源事实读取与 SUP／分析提供者

Main 线 DEV-2，执行方 CP6-EXEC，任务分支 `codex/wp10-05`。2026-12-08 09:35:56 UTC 领取席位，以远端 `2a6f4cd66adc7577b3d50a6881ca4c6d90d22df0` 开工。前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP10-04 及拆分余卡 WP02-13b 均为 DONE。WP07-06 的 #1399 合并后，任务分支快进到 `2ca4ef4956fffd54ad778e6b46ad85569151fc88`，据此生成 Core 审查目录。两次核对的 DEV-1 卡分别为 WP07-06、WP10-14，互斥资源与本卡库存资源无交叠。

## 原范围与验收结果

| 原卡项 | 实现与核对方式 |
| --- | --- |
| 同一 cut 的数量、Claim、限制、原来源头及完整分页 | `StockCommittedCutV1` 在同一 PostgreSQL 语句取全部受权池的账面、快照和旧写者缺口。WP10-04 的原区间恢复逻辑计算可用量。Root、Slice、Movement、Claim 及限制以实际原生账为依据冻结。原 PoolSequence 和专业来源头随同 cut 保存。 |
| SUP、MAT、Analytics 按 RequestedUse 读取当前与历史 | 请求绑定 action、purposeRef、demandRef、technicalRequirementRef，当前捕获和历史原件共享同一服务端口。按已保存原向量回读，当前事实变化只创建新原件。普通账本窗口使用显式空用途。未来和有效日重述缺证场景保存 UNKNOWN。 |
| 原生 frontier、schema、摘要域及字段遮罩 | 专业覆盖按同一对象切点、同一用途和原 native ref 校核。各来源保留自己的 schema、digestDomain 和 frontier。价格权限在 SQL 投影、事实摘要和分页封存之前判定。 |
| 同一切点复演和后继历史 | 验证 P100／R30／Q25，交 10 得 55。历史查询用原切点、原页及后继关系复演，原页保持原摘要。 |
| 缺页、隐藏范围与跨切点不可完整，UNKNOWN 不转零 | `IsComplete` 核对目标、原 manifest、全部页顺序、游标和事实摘要。交错源证据和旧写者未解释时，缺口阻止完整结论。不可披露采用与不存在一致的 404。缺资格和未来求值保留空数值。 |
| 跨租户、撤权、原结果与 UNKNOWN 原键 | 同租户同操作人定位冻结原件，普通库存门、原对象、字段和专业读权每次重核。40001、40P01 按原键重试，未知提交先查原键。捕获只追加只读证据，库存写者继续维护原业务回执。 |

[原 AC 与修订逐项映射](AC.md) · [全部 22 个原始来源](SOURCES.md) · [23 条采用边及剩余出口](ADOPTION.md) · [入口与旧写者台账](WRITERS.md) · [A–H 自查](SELFCHECK.md)

## 共用文件

- `StockCommittedCutV1.cs` 和 `StockAvailabilityV1.cs` 提取批量捕获与可复用的数量／限制区间读取。单池可用量旧 DTO、旧目的和原数学口径保持，由原可用量与 Claim 回归核对。
- `StockOperationsService.cs` 改为分部类以挂载新切点服务。旧库存搜索、流水、历史和租户路由仍按各自入口执行。
- `StockController.cs`、`StockReadTenancyConfiguration.cs`、`OwnerPermissionRoutes.cs` 仅追加版本化切点读取、导出和 DI 入口。原权限反射断言与普通历史用例继续用于验证。
- `StockQueryView.vue` 从当前行打开独立窗口，旧可用量弹窗、库存历史和库存命令继续使用原接口。定向前端组同时覆盖新旧调用方。
- Core 迁移只在库存 Owner 的 schema 新建不可变切点账。原表结构保留。范围证据来自真实 PostgreSQL 库存、原 Claim 和原移动；专业限制来源仅由明确标记的隔离模拟提供。

## 验证证据

原件在 `D:/CP6-test-artifacts/WP10-05/exec-20261208T093556Z`。每个后端组先执行 `--list-tests` 预检筛选器，再用相同程序集执行。显式设置 `DOTNET_ROOT`，禁用构建服务器，夹具使用 DEV-2 范围内的 PostgreSQL 与受控 HTTP 端口。前端五份相关 spec 共 29 项通过，`vue-tsc --build --force` 退出 0。Node 安装清单预检退出 0。

`red-contract/Build.log` 保留原主线缺源读取合同的红态。`green-probes/tests.trx` 保留使用默认字段权限时遮罩探针的红态，库存原门的字段权限取显式隐藏策略。`green-probes-latest/tests.trx` 保留负账数量输出 `-5` 的红态，输出边界统一为八位小数。两条复验均通过最终切点组。Core 目录生成器 `core-generator-latest/tests.trx` 通过。目录相对已合并采购的基线仅追加库存切点的迁移登记和不可变触发器。依赖目录的规范化 Git 对象仍为 `052222c587e9b08a181b1af805e5ae4207798b27`。

受验证源码树为 `8df7ed2d569e9cf27f4db716342adaadb1b2aeb4`。四个后端候选程序集的 SHA-256 保存在 `candidate-assemblies.json`。终版提交仅补充验证与处置记录。

| 分组 | 通过 | 失败 | TRX SHA-256 |
| --- | ---: | ---: | --- |
| 切点及前滚 ACL 新用例 | 7 | 0 | `556797ddd2762d2cefb368bac3f73291a77dc0bcfc2f1479c94ee50fcc25a541` |
| 权限反射与种子 | 145 | 0 | `aad3dde62b384cf6ccd390515f90d49325814faa67b879bc7f71d9e8f5f7a6f6` |
| 库存主回归 | 270 | 10 | `1d8f5d7a20c2f021018b262f2e3377cc7d83abb81edb2db6846b15abb2710dd9` |
| 租户库存合并分组 | 1 | 3 | `1298144a329d0d0eb3ab470dc91dd890e452bf0f2c817475a23940fbef1f6392` |
| 核心目录与旧库存迁移合并分组 | 5 | 1 | `ed8be5ad2469179b203f2db22843d5e4abae03c81e4424ee7cdcf465a4253755` |

后端原始 442 项，428 通过、14 失败、0 跳过。以下隔离复验均为 1/1 通过。按原用例归并后 436 通过，剩余 6 条为主线同指纹失败。原始和隔离运行的统计及指纹收录于 `final-validation.json`。

| 隔离复验 | TRX SHA-256 |
| --- | --- |
| WebSocket 通知接收 | `297165888b0e90598695c5b5cce2955a407ee82dc09804d1cc340408b274e7` |
| 库存 Outbox 恢复 | `d2bbd091a547cad794e53912c7c34418bb8e76144fc8ecbd1a18883900fd31e6` |
| StockProfile 当前权限 | `8ee3d75de21bab5e6c9dc495c20ad779238730d409977b32cc99461ce0c9e975` |
| 库存原件账 | `49a06e7a36c4a765d7ce3be017affa348b57911b7d6585437003754051c91095` |
| 租户库存登录与 Outbox | `da0197ee7c5f34a6a6404757282adc9b6474d1a171d634a42ee52b745e36869b` |
| 租户库存安装回执 | `f65702ae6ab539cbb259c4113b08b3013308ed7ebc8720ffead822f3969556a6` |
| 租户库存原生移动 | `03aa86888203ea037b8006548594019dc45bc6fc11ffdd68fcc74d80444b1ef0` |
| 原库存前滚迁移 | `d2111c085ff3a1f997467b68aeb8384bf1c2711f2ec70242a63042664c8f0144` |

### 主线对照与隔离复验

| 签名 | 结论 |
| --- | --- |
| `StockMovementGlPostingTests` 两项 | 期望 100、300，实得 0。与 [WP10-04 主线同组证据](../WP10-04/DELIVERY.md#主线对照) 同指纹。 |
| `StockTakeAdjustGlTests` 四项 | 期望 32、25、100、21，实得 0。与 WP10-04 主线同指纹。 |
| WebSocket Outbox 旧用例 | 同组在接收通知时超时，独立复验通过。原件 `isolated-stock-websocket/tests.trx`。 |
| Outbox 恢复及 StockProfile 安装 | 同组分别为 `PRIVACY_RESTORE_DATABASE_METADATA_MISMATCH` 和 `ConfigurationRejected`，与 WP10-04 主线共用夹具同指纹。 |
| 库存原件账、三条租户库存、旧迁移 | 共用分组在夹具初始化阶段拒绝复用数据库目录。原测试断言保留，按准确方法使用新目录隔离复验。 |

首次端口网络预检将同号外连误计为回环监听占用。执行脚本改为实际固定回环绑定探测，一次仍使用 DEV-2 范围。三条以分部测试文件名构造的预检没有发现用例，正式执行前被空清单门拦截。相应用例已包含在库存主回归。后继复验按准确方法名分组。

首次席位状态命令返回的长台账超过单次 20KB 回读上限。后续席位复核先提取三席位必要字段再输出。来源正文、变更正文及测试日志按原指定脚本回读。

## 端口与交付边界

`Stock_V1_adjustment_uses_current_authority`、`W620_lost_producer_and_FIN_commit`、`W636_lost_stock_and_finance_commit` 以及需要动态宿主的 `IdentityDirectoryConfiguredHttp` 与 `IdentityDirectoryHttpPostgres` 用例未跑，原因：席位并行。全部适用定向证据只在本地。正式限制、有效日重述、旧写者历史接纳和真实环境采用的责任见 [采用边](ADOPTION.md)。生产启用、发布和迁移仍按 WP14 授权执行。

2026-12-08 11:13 UTC 完成隔离复验，11:16 UTC 核对本卡编译与 PostgreSQL 工作目录已清理。原始 TRX、清单、汇总、目录审查原件保存在执行证据目录。本地任务分支与 DEV-2 登记交总控独立复核。

## R1 返工

R1 复核基线为 `origin/main@2ca4ef4956fffd54ad778e6b46ad85569151fc88`，返工父提交为 `68e28691ce8cf4ab81d883fd79af11cd4f971cf3`。红态原件保存在 `D:/CP6-test-artifacts/WP10-05/rework-r1-20261208T130151Z`，重开后的构建、清单与终版原件保存在 `D:/CP6-test-artifacts/WP10-05/rework-r1b-20261208T133720Z`。DEV-2 按原登记续做，沿用已暂存的六个源码文件。

| 返工项 | 原验收与采用出口 |
| --- | --- |
| 同切点已提交的兼容实物和占用量 | 对应 STK-TC-012、063、065–066 和 STK-REV1-TC-033–040。沿用 `StockCommittedCutV1` 的同语句 PostgreSQL 快照。暂改数量缺少可用的原生冲回和核对证据时，两项账面量及可用量留空，缺口码为 `STOCK_BOOK_PENDING_UNPROVEN`。提交后只能由新切点采纳更新量。WP10-44、WP14-06、WP14-08 继续负责真实复合报表、悬账与跨源复演。 |
| 指定用途撤权后重核当前披露 | 对应 STK-TC-067、073、075、STK-REV1-TC-005–007 和 STK-COR-AC-03。专业端口核对当前调用人、请求池和完整 `RequestedUse`。新捕获、历史页、精确向量、下载与原键重放复用同体 404。WP06-05、WP08-05、WP10-44、WP13-05、WP14-07、WP14-08 按原采用边接入真实专业证据及外部披露。 |
| 完整性和原账历史 | 原源头、Claim、根区间、分页摘要与跨切点校验继续按既有合同复演。原捕获和暂改切点各保存自身结果。剩余业务场景仍按 [原 AC](AC.md) 与 [23 条采用边](ADOPTION.md) 逐一验收。 |

`StockCommittedCutV1.cs` 扩展 WP10-05 当前切点的行版本核验和原生冲回状态，WP10-04 单池入口继续采用既有结果口径。`StockAvailabilityV1.cs` 为 WP10-05 自有的专业切点端口增加用途授权方法，WP10-04 使用的原限制端口和投影保留原方法。专业用途撤权仅由明确标记的隔离提供者模拟。正式用途以专业 Owner 的当前授权为准。

带用途的请求须经专业端口确认当前授权，以同一个隐藏响应处理用途失权及无法确认用途授权的请求。用途授权确认后，证据缺口仍按既有 UNKNOWN 合同处理。真实专业接线、有效日重述和跨源联验继续由 [采用边](ADOPTION.md) 中的责任卡验收。

### R1 红态

切点实现仍为返工父提交时，三条正式用例均按目标断言失败。顶层事务和保存点用例都读回 `17.00000000`，用途撤权用例仍返回历史页。原件为 `red/Test.log` 与 `red/tests.trx`，TRX SHA-256 为 `783bd8fb0cc5b2adafc59c40ed15d4af54f431c5669d055d12bc6690f5d74b1c`。隔离 SQL 探针另核对顶层、保存点释放、提交后可见及同事务内另一个已提交行，见 `xid-probe-direct.log`。

### R1 终版验证

本轮以源码树 `25ea9e2f9113f2aa4ef0419fb4c8c530f6786656` 重新构建测试程序集和辅助 CLI，显式设置 `DOTNET_ROOT` 并禁用构建服务器。十二个分组的 `--list-tests` 清单与总控已核对的端口范围相符，保留在 `final-list-audit.json`。终版程序集 SHA-256 为 `42360d70016e0723edd5a4cc017f83e056c9ca120e5d1c3ac6ea1a24979aafe9`。

三条 R1 探针均转绿。外层事务暂改为 17 时，切点实物量、占用量和可用量留空，`STOCK_BOOK_PENDING_UNPROVEN` 阻止完整结论。回滚后原账及原切点均为 8。保存点内暂改并在外层提交后，新切点采纳 17，两个历史切点保留各自摘要。指定用途撤权时，同源的另一用途仍可读，受限用途的新捕获、原键重放、历史页、精确向量和导出与缺失响应逐字节同体。

终版于 2026-12-08 13:46:36 至 14:22:01 UTC 执行一轮。PostgreSQL 使用 DEV-2 的固定回环端口，夹具配置、实际分组端口和返回码见各组 `test.done`。动态 HTTP 宿主、端口 0 及已知固定端口冲突用例未跑，原因是席位并行。R1 未改迁移、Core 审查目录或前端，沿用总控在父提交上的前滚、Core 目录 5/5、前端 29/29 和类型检查证据。

| 分组和 TRX 目录 | 通过／总数 | 失败 | TRX SHA-256 |
| --- | ---: | ---: | --- |
| 切点（`source`） | 9/9 | 0 | `e8efe7503e007a33b63c71ac8013d063471501389a5fae48a2571fe9c5370dfc` |
| WP10-04 已提交切点、可用量与 Claim（`wp10-04`） | 11/11 | 0 | `d1a01e1f0a0f38612c9ecd34ba33b968f1404d56e725fd92710f3a04529df004` |
| 权限反射与种子（`permissions`） | 145/145 | 0 | `0c85b5a4e14d4602212edf2aa17590e34c077684dd057b3b1f72d70ffcc9d5c4` |
| 库存主回归（`stock`） | 279/285 | 6 | `2d875985e0dd633ca5281bb5dbe058d77bf04ac3c2692c2e3b5a46041b748adc` |
| 库存 Profile（`stock-profile`） | 1/1 | 0 | `1077195b8c0e052fa666e29023b277392db39751a66e0dc3744409043840d996` |
| 库存 Outbox 恢复（`stock-outbox-restores`） | 1/1 | 0 | `67149d0338cad3973c620da0e58e8d608fe1e8991609ee43c788e16f479cfed3` |
| 库存原件账（`stock-journal`） | 1/1 | 0 | `9fdbdc451541a9f29fa505770cf5f7c7cf82689513b5bdc9da25b2e077842d11` |
| 库存写栅栏（`stock-write-fence`） | 1/1 | 0 | `146e646ec3182fe3a6ff2412a4eea3330c78a0fa5c628f1e71bfa788ccfc2fa5` |
| 租户暂停（`stock-tenant-pause`） | 1/1 | 0 | `a442c99f080a303d9b75e2ed4d9e56c3a88bac5653fdde771a0e5d1230b20edd` |
| 租户库存 Outbox（`stock-tenant-outbox`） | 1/1 | 0 | `e36dfdff195667fa9f7c5c2aa52051297c063b666d4f37494861a63c2c120853` |
| 租户安装回执（`stock-tenant-install`） | 1/1 | 0 | `5b7d3b6ddd221df928ba37955ad04b839200277d410115a6cd4d7e177693b1f1` |
| 租户库存原生移动（`stock-tenant-movement`） | 1/1 | 0 | `3d9a92f99ae5bccaa5e54b2cb45fa7d14bc643c585bb1f887e1fcdb88d7c1301` |

合计 458 项，452 通过、6 失败、0 跳过。六条失败来自 `StockMovementGlPostingTests` 两条和 `StockTakeAdjustGlTests` 四条，逐项与总控主线 TRX 指纹一致。另两条已知主线同指纹失败属于本轮未重新执行的迁移组。完整计数、指纹与对照原件索引见本轮 `test-evidence.json` 和总控 `coord-verify-20261208T113650Z/raw/failure-comparison.json`。

### R1 分支和工作区

R1 返工结束时，本地任务分支 `codex/wp10-05` 提交供总控独立复核；当时远端任务分支仍是原候选 `68e28691`，DEV-2 继续登记 `CP6:WP10-05`。互斥资源与在途 WP10-14 核对无交叠。验证结束后，本卡可识别的编译、测试及 PostgreSQL 进程和本席位端口监听均为零。

执行环境的自动审批以 `blocked by policy` 拒绝递归删除两轮 `work/`。待总控清理目录为 `D:/CP6-test-artifacts/WP10-05/rework-r1-20261208T130151Z/work/` 和 `D:/CP6-test-artifacts/WP10-05/rework-r1b-20261208T133720Z/work/`。保留的 TRX、清单和摘要均在这两个 `work/` 目录之外。

[R1 A–H 自查](SELFCHECK.md#r1-自查)


## 总控复核与 PR 生效条件

- 首轮独立复核因 OpenAI 内容审核中断，无结论。原件：`D:/CP6-test-artifacts/WP10-05/coord-verify-20261208T112118Z/INTERRUPTED.md`。
- 按原卡和补记重跑（Sol xhigh）判定 **FAIL**：同事务未提交的兼容账面数量进入切点，指定 `RequestedUse` 用途失权缺证。候选后端 484 项中 476 通过、8 失败，8 项与主线同指纹；前端 29/29。原件：`D:/CP6-test-artifacts/WP10-05/coord-verify-20261208T113650Z/REVIEW.md`。
- R1 返工首轮因 OpenAI 内容审核中断，已留三条红态，终版测试当时未运行；原件：`D:/CP6-test-artifacts/WP10-05/rework-r1-20261208T130151Z/INTERRUPTED.md` 和同目录 `red/`。按补记续做后提交 `8081a40de1d58a63bdcf0792e8a4a4b91b99dab2`，三条红态转绿；定向 458 项中 452 通过、6 失败，六项与主线同指纹。原件：`D:/CP6-test-artifacts/WP10-05/rework-r1b-20261208T133720Z/test-evidence.json`。
- R1 独立窄复核（Sol xhigh）**PASS**：定向 452/458，6 项失败与主线同指纹；有效独立探针 2/2、WP10-04 回归 11/11、权限及种子 145/145。独立迁移和前端组复用重跑证据；动态 HTTP 等按并行限制未运行。原件：`D:/CP6-test-artifacts/WP10-05/r1-verify-20261208T143522Z/REVIEW.md`。

本卡登记在 [PR #1400](https://github.com/GTX537/CP6/pull/1400)。产品候选为 `8081a40de1d58a63bdcf0792e8a4a4b91b99dab2`；台账中的 `remote_main_sha` 暂存待核包含的候选祖先，不表示远端已经合并。PR 合入受保护的 `main`，且总控核实远端同时包含该候选和本台账提交后，卡级 DONE 登记方生效。`WMS-STOCK-01` 仍为 PLANNED／OPEN_GAPS，原 AC、修订验收及真实专业来源和消费者的剩余出口继续按 [AC](AC.md) 和 [采用边](ADOPTION.md) 验收。

## 有效时间与生效条件

以秒为单位按三轮 `codex-run.jsonl` 创建时间至对应 `run.done` 计算：原执行 09:33:14Z–11:18:18Z 为 6,304 秒；R1 首轮 13:01:09Z–13:34:13Z 为 1,984 秒；R1 续做 13:35:25Z–14:24:54Z 为 2,969 秒；合计 **11,257 秒**。原件依次在 `D:/CP6-test-artifacts/WP10-05/dispatch-20261208/`、`rework-r1-dispatch-20261208/`、`rework-r1-rerun-dispatch-20261208/`。复核时长和本次台账登记不计入。M 卡预算为 14,400 秒，强制拆卡点为 21,600 秒，未用缓冲。

严格前置为 S01-02、S01-05、S02-00、WP02-10、WP02-13、其余卡 WP02-13b、WP10-04，均为 DONE；对应台账记录的远端提交均是本次已核实 `origin/main@2ca4ef4956fffd54ad778e6b46ad85569151fc88` 的祖先。核对原件：`D:/CP6-test-artifacts/WP10-05/ledger-20261208T1556Z/41-prerequisites.json` 与 `43-ancestry.json`。
