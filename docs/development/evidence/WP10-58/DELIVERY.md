# WP10-58 正式作业库位类型的版本原件、撤销与当前复核

基线为 Main `831fc46dead784894c0e84212bd2ec8198766e83`，任务定义见 [WP10-58](../../task-plans/WP10.md#wp10-58)。本卡只交付 MASTER 原件及 SLOT 内部采用，不提供页面、公开 HTTP、批量启用、审批或搬运。

## 原件和采用

`LocationKindOwnerV1` 使用普通库位和仓库的当前 query、对象范围、字段读权及原 Site 权限。402 菜单的 `kind-register`、`kind-revoke` 只登记动作。历史遗留的角色动作没有定义时不自动启用。已提交原件的同体重放只要求当前读权和原主体。不可读、错租户、错环境、错沙箱、错仓、指定版和原编号缺失统一由内部异常 `404 OBJECT_NOT_FOUND` 表达。不存在新 HTTP 响应。

类型披露还要求库位条码、库位名称、仓库地址、仓库负责人、仓库备注和仓库名称六个字段全部可读。即使普通投影仍能显示仓和库位，单独遮蔽仓库备注也会阻止当前、历史、原键及正式预览披露类型。此边界待业务确认，R1 保留现有判定。

| 依据 | 来源及约束 | 缺失或变化 |
|---|---|---|
| 仓、站点和 L | 稳定 Guid、显式仓关系、PhysicalSiteIdentityReaderV1、原生行版本、层级策略与控制 | 旧仓无唯一显式 Site 或未证层级时 UNKNOWN。封锁、隔离、禁用不选。改名可改变 LocationRef，KindRef 保持原版 |
| 正式类型 | 同一连接持有批准决定和字典，核 Owner、Id、Version、Digest、原操作、范围、类型、前驱、有效窗及写事务。版本摘要覆盖整条原文 | 仅测试库有 SIMULATED 适配器。生产没有专业来源，登记关闭，当前无证为 UNKNOWN。禁止用 PIK、RES、可拣、库区、SPACE、READY_TYPED 或补货读本签发 |
| SLOT 两端 | `PreviewLocationKindsAsync` 通过既有 analyze 和各来源读门，按 L 匹配两端，沿用 `SlottingProposalV1.Freeze` 将准确 LocationRef、KindRef 记入草稿摘要 | 错版、撤销或当前失权不保留旧选择。旧隔离预览拒绝携带正式引用的草稿 |
| 条件和库存 | 两端各自的 ConditionRef、库存 Observation 和可用份额保持独立。目标容量仍匹配 TargetRef、观察、域、指标和单位 | 缺一项仍 UNKNOWN。隔离正例沿用既有 SLOT 上游输入验证冻结，不证明生产存在完整取数口 |

## 事务、回查和权限

使用外层 OperationsOwnerV1 的 READ COMMITTED、认证和业务图锁。先收齐目标，按稳定位置身份排序。作用域、Site、仓与位置草稿、层级、控制、类型头与版本、专业依据均在同连接内读取。类型表共享锁覆盖未登记的空头，写事务直接取 SHARE ROW EXCLUSIVE。表锁粒度与现有主数据写门相同，会串行化互不相干的写入。保存点回滚后重新取得已释放的锁。提交回调复读原件、审计所在原操作、当前头和专业批准，外层终检重算权限。任一失败随外层回滚。

登记、只读预检、当前解析和正式预览按根事务累计有效窗交集。逐项核对批准、字典、写事务和版本后，`OperationsAccessV1.Warehouse.cs` 内的 Owner 三参数终检先调用原四参数终检，等对象回调、权限重算和最后一次主体读取全部结束，再从同一连接只取一次 `clock_timestamp()`，核对最大起点 ≤ 数据库时点 < 最小终点。终检失败时登记整笔回滚，正式预览不交出草稿。撤销依据 `LocationKindContractV1` 的独立批准要求和原 `SourceFailure` 分支，核本次撤销批准的有效窗，不要求被撤销的旧登记仍有效。准确历史与已提交操作的回查不签发当前资格。

这次读钟是提交前最后一条业务查询。数据库取时之后仍有查询回传、应用判断、取消检查、调度、提交拦截和 COMMIT 往返，服务端还可能在延迟约束及持久化阶段等待。只能证明最终读钟时整批有效，无法保证提交完成或调用方收到结果时仍未过期。

迁移 `20261224000000_LocationKindEvidenceV1` 增加表、触发器及函数。版本不可改写，头只随连续追加推进，撤销为新版本。延迟外键绑定 Main 原操作。新对象清除 PUBLIC 和默认直授，仅按原库位和操作表直接读权的交集授权，写入还要求操作表直接 INSERT 权。纯组成员撤组后无直授权。

读写分别调用 `cp6_location_kind_v1.lock_read()` 和 `lock_write()`。两个无参数 SECURITY DEFINER 函数固定搜索路径为 `pg_catalog, pg_temp`，按 heads、versions 顺序取 SHARE 或 SHARE ROW EXCLUSIVE，覆盖空头。读组只获读函数和 SELECT，写组另获写函数、版本 INSERT 和头 INSERT/UPDATE。权限用例在新表查锁及取锁之前切换纯成员，类型表和原操作均按成员身份执行。旧业务表锁和专业来源另由夹具持有，旧表权限单列实测，不能据此断言原库仅有 SELECT 的用户能通过全部上游门。

`CheckAsync` 只读核对，已登记回原结果，未登记沿用同一套准入检查。明确回滚可按原编号原正文重试。结果不明时先用 `RecoverAsync` 按原位置、原编号查回，404 不能证明未登记。只有服务器确认事务已中止的序列化或死锁冲突才自动重试。历史版不授当前资格，任何版本均不授实物执行权。

## 原验收与依赖出口

| 任务定义中的边 | 本卡验收或保留出口 |
|---|---|
| S01-02、S01-07、S02-00 → WP10-58 | 固定内部命令、原生 Guid、可信租户及部署范围、同连接 PostgreSQL 事务 |
| WP02-03、WP02-10、WP02-13 及余卡 WP02-13b → WP10-58 | SLOT-14、MD-TC-009/011。当前权、批准原件、审计、失联查回和撤权回滚 |
| WP10-01、WP10-47 → WP10-58 | MD-TC-006/019/020。稳定 L、层级、手工及 SPACE 隔离、复用保原值。类型不提供容量及计量许可 |
| WP10-25、WP10-49 → WP10-58 | 仓和库区范围、唯一显式 Site 及准确运营锚。无须旧仓先做 SPACE 采用 |
| WP10-58 → WP10-28 | 唯一直接下游。SLOT-04、06 和 MD-TC-002 只覆盖类型、预览和并发。WP10-28 保留真实 OUT 发生与更正切点、正式条件及容量、持久 Proposal、保存提交批准前复核和 WP12 独立批准。WP10-29 保留转调拨、派发及停止。旧 Approved 与新类型都不表示 MOVED |

专业批准和字典的生产实例尚未接入，旧仓仅采用现有原生事实与已交付控制。本卡没有补做生命周期启用、定义正式类型名、回填已有行或切换任何执行写者。

## 首轮隔离验收记录

证据根为 `D:/CP6-test-artifacts/WP10-58/exec-20261224T045718Z/`。所有重步骤均经本机 heavy-guard，十项目 Release、/m:2。测试使用 run-cp6-tests.py，PostgreSQL 18，端口 55471–55479，--no-build --jobs 1 --timeout-seconds 900。按 TRX 用例名去重共 **54 项通过，0 失败，0 跳过**。只做本卡及受影响路径验证。

| 证据目录 | 输入和结果 |
|---|---|
| proof03 | build04，Kind58_ 共 14/14。含批准与字典持有、无权与不存在同体对照、首次并发与迟到重放、前驱、撤销竞争、同事务及保存点暂存、双序锁计数、最后失权、40001 和提交失联。SLOT 冻结两端，无预留或执行变化 |
| proof04 | build05 只改测试。Kind58_destination_warehouse_only 与 Kind58_forward_originals 共 2/2。真实第二仓及独立 Site 验证只看目的仓时不可读整批。迁移用例新增非空规则、选择器、版本，逐行比较旧原件摘要及类型写后原值，覆盖组成员实际写入和撤组。此结果替代 proof03 的同名迁移用例 |
| gates | build03，Reviewed_catalog_matches_packaged_migrations、Identity_dependencies_match_the_reviewed_definitions 和 WarehouseSpaceFence_* 共 5/5。覆盖 Core、SPACE 两种安装顺序与旧仓前滚 |
| legacy | build03，共 34/34。Slot28a_*、Slotting_owner_*、LocationInitialization、SpaceBinAdoption、LocationControl、LocationDraft、LocationHierarchy 和 RepBasis 的相关用例。后两次构建仅修改本卡测试，既有用例和被测产品未变 |
| 早期证据 | surface-red 到 surface-green 的 10 个入口断言由缺失到满足。build01 测试有 CS4007，拆分等待和断言后重编。proof01 目录生成通过，业务 2/13。proof02 的 13 项失败定位到夹具调用共享测试类的同名编码方法。指定 MainOwnerOperationJournalV1 编码后往返核对通过，保留全部早期日志 |

首轮 Core 身份目录只增加本迁移、四个触发器和一个函数。编入目录后通过真实目录门禁。末次构建 236 条警告、0 错误，未发现本卡文件警告。未跑全量、生产接入、外部批准、正式库存条件与容量取数、公开新接口联验或部署。首轮收尾只读核对的本地 origin/main 已到 `04960ae46498d7a4493bd8451c2d2d09203ca18b`，与派工基线相比本卡定义未变，无同路径改动。

## R1 复现与复验

证据根为 `D:/CP6-test-artifacts/WP10-58/r1-20261224T150121Z/`。原提交 `74c3a7309cf93a237ea798ac9049dc96c6cb6779` 增加复核用例后，`red` 三条均按原步骤失败。末端等待期间首端已过期，登记仍留下两版、两头和一条原操作，预览仍返回正式草稿。仅获迁移授予权限的读组成员在 heads 取锁时报 42501。R1 用例还覆盖最后一次持有之后核权期间的过期、首端已过期、两端持续有效、独立撤销批准、纯成员取锁及撤组失权。结果和上游锁的逐表记录见本轮执行回执。
