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
