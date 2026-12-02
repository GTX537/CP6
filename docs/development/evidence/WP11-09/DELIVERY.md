# WP11-09 汇率资料发布与独立恢复批准

Main · DEV-2 · FIN-FX-01 · M。开工基线为 `708e01a6e3cec069b1d670bcbb3b522b20c51fc3`。远端同卡分支和 PR 均为空。直接前置 WP02-10、WP02-13、WP11-01 及其依赖和拆分余卡共 12 张，台账状态均为 DONE。DEV-1 的 WP05-32 独占工程发布，与本卡汇率 Owner 和三个登记文件无交集。

## 开工不变量

| 入口 | 决定点及验收 |
| --- | --- |
| 首建与修订 | 真实账套五元、主体、专业政策及自然键构成观察范围。ABSENT 按完整币对、类型、提供方复核，编码在账套内另行唯一。首建无期间依赖。Rate、Proposal、Timeline、Control 的每一历史版本只追加。 |
| 送审与发布 | 提案内容及状态头独立。复核员独立于实际制作人。批准固定来源、用途、区间和首发启用意图。预览和执行核对同一 Root、完整时间线及各自的头。暂停期间发布后继仍暂停。 |
| 恢复 | 申请、独立决定和执行各用专权。主体固定业务日、政策、控制、完整时间线、全部当前和未来段、原制作者及专业依据。申请与决定只推进自身状态。任何已批准主体漂移都拒绝执行，退休终态不可恢复。 |
| 选率 | 用途、币对、类型、来源优先级、日期规则和 maxAge 共同选择唯一直接率。原样保留 decimal(28,12) 文本。同币须有真实政策。缺率、陈旧、歧义、来源失证及不支持路径有各自结果。 |
| 事务与原键 | 按当前租户、主体、账套、路由及原命令键恢复。同体返回原件，异体 409。未知结果只查原键。原结果、审计、Outbox 与业务变更同事务。业务拒绝回滚，40001 整笔重试，耗尽 503 TECHNICAL_RETRY。 |
| 对外披露 | 每次操作核对当前身份、成员、对象、动作及字段。对外原件、恢复队列、选率各有读门。页面在身份或权限版本变化时清缓存，登记键前核可写。加载时自动查原键，前驱失败退避，确定性拒绝只清匹配键。 |
| 数据库 | 运行锁限本域对象或准确行。新库对象向实际业务角色逐项最小授权，收回 PUBLIC。以最小来源读角色前滚验证。仅使用回环 PostgreSQL 18 与 SIMULATED 数据。 |

## 原验收出口

原卡的两条正验收分别为暂停后继及准确首发启用、增加未来段后旧恢复批准失效。两条反验收分别为缺率及不支持方向、同级歧义。原始 S2 R1 主文 F01–F07、F25 对应本卡资料发布和选率，F08–F12、F26 接 WP11-10，F13–F18、F21–F23、F27 接 WP11-46，F19–F20、F24、F28 接 WP11-47。环境切换、真实库迁移和 PrimaryWriter 由 WP14 独立授权。

## 卡定义、前置和证据来源

原卡交付三项内容：Series 自然键首建和四类不可变原件，送审至发布和恢复的三步独立批准，按用途与日期选率的 Vue 版本页和恢复页。对应交付物是专业用例、原生 API 与持久化、Owner 适配、页面原结果查询、十进制与竞争恢复原件。登记的互斥资源为 `Main:fin-fx-owner`、`FxRevaluationService.cs`、`FxRateView.vue`、`FxRateController.cs`。本卡旧资料入口与版本页承担适配，期末重估服务继续由接续卡承接。[卡定义](../../task-plans/WP11.md#wp11-09) · [单卡实施计划](../../planning/20261117-card-execution.md)

首次领取于 2026-12-01 10:51:32 UTC。总控在不变量草稿阶段将速度调整为 Fast。续跑复核同一席位、分支、草稿和原件目录后执行 `resume`，沿用首次计时。远端 Main 与本地跟踪基线一致。按主线台账递归读出 S01-01、S01-02、S01-09、S02-00、WP02-01、WP02-02、WP02-03、WP02-07、WP02-10、WP02-13、WP02-13b、WP11-01，12 项均为 DONE。WP11-01 的账套、授权与 GL 恢复是接入基础。WP11-02/03 的专业资格、最后身份复核、当前权限回收和业务拒绝回滚用于检查本卡的 FX 实现。[台账](../../roadmap.json) · [WP11-01](../WP11-01/DELIVERY.md) · [WP11-02](../WP11-02/DELIVERY.md) · [WP11-03](../WP11-03/DELIVERY.md)

S2 R1 的 F01–F28 原验收在原始成果 Markdown 第 886–913 行，SHA-256 为 `cde1c179336198ea89e7f95ea073bb6ded0d9880bd172f3695c0b6c50f140aaf`。目录逐项与原件核对。下表的 F 编号是原验收行。接口清单中的 F 编号是同文的 API 编号。[原始验收表](<D:/CP6/docs/CP6_完整成果归档_20261009/完整成果/docs/originals/cd/cde1c179336198ea__CP6_S2_财务共享_完整详设与开发拆分_R1_20261007.md:886>) · [商业财务目录](../../assessments/20261011/catalogs/commercial-finance.json) · [FIN-FX-01 设计](../../../design-handbook/modules/FIN-FX-01.md) · [资金纠偏合同](../../../design-handbook/remediation/04-finance-correction-contracts.md) · [恢复 schema](../../../design-handbook/remediation/assets/finance-recovery/contracts.schema.json) · [Owner 采用](../../../design-handbook/remediation/assets/finance-recovery/owner-adoption.json) · [共享消费者映射](../../../design-handbook/remediation/07-shared-consumer-mappings.md)

| 原 AC | 本次覆盖或未运行的具体原因 | 验证或未完成出口 |
| --- | --- | --- |
| F01 | 缺政策失败。无期间可读到真实政策及两项 ABSENT 并首建。一并验证最低权限登录 | 选率、前滚 |
| F02 | 真实同币返回精确 1，空币拒绝 | 选率 |
| F03 | 原制作人自审、发布换意图或决定被拒，恢复只接受独立 FX_RESTORE 决定 | 首建竞争、恢复 |
| F04 | 同优先级同值日的两个直接来源返回 AMBIGUOUS_RATE | 选率 |
| F05 | 验证 maxAge 边界和未来值日 | 选率 |
| F06 | 缺率、源失证、零率、逆向和三角路径逐项拒绝 | 选率、前滚 |
| F07 | 旧选率观察无写权。暂停中发布未来段、旧批准失效，重新独立批准后执行 | 选率、恢复、竞争恢复 |
| F08 | 报价与交易是不同业务用途，冻结由实际业务消费者持有 | WP11-10 · PLANNED |
| F09 | 消费者的 Use、业务结果和独立 Binding 需要相同原生业务事务 | WP11-10 · PLANNED |
| F10 | 假 UoW 句柄和未登记用途由真实消费入口验收 | WP11-10 · PLANNED |
| F11 | 同经济效果跨键重试和换率冲突需要消费账本 | WP11-10 · PLANNED |
| F12 | 已冻结交易的历史精确引用依赖 Use 原件 | WP11-10 · PLANNED |
| F13 | 跨月付款与新增发票的期末敞口需要按 cut 重建 | WP11-46 · PLANNED |
| F14 | 带符号 AP 的目标账面与损益分录属于重估会计应用 | WP11-46 · PLANNED |
| F15 | AR 损失和 AP 贷项处理需要有符号敞口和 GL 分录 | WP11-46 · PLANNED |
| F16 | 结算及前次调整后的 carrying 需要实际应收应付来源 | WP11-46 · PLANNED |
| F17 | 缺任一汇率或必需来源时的全计划屏障需要重估 Plan | WP11-46 · PLANNED |
| F18 | 无敞口、零差额、残差三种结果需要完整估值行 | WP11-46 · PLANNED |
| F19 | 原 P1 和锁期 M1 的独立恢复需要准确的次期镜像 | WP11-47 · PLANNED |
| F20 | 按策略证明未到期或已履行需要 GL、义务和镜像三轴 | WP11-47 · PLANNED |
| F21 | 来源变化后重批与已过账更正需要旧 Journal 与修正链 | WP11-46 · PLANNED |
| F22 | 同单号异状态、异范围的 GL 事件核对需要准确会计腿 | WP11-46 · PLANNED |
| F23 | GL 回包丢失后按原键重建需要 FX 会计应用记录 | WP11-46 · PLANNED |
| F24 | 镜像履行与错期、普通纠错的区分依赖原期报表与镜像事实 | WP11-47 · PLANNED |
| F25 | 盗用他人上下文、撤回发布权、伪造 Owner 及隐藏字段均拒绝 | 首建竞争 |
| F26 | 本次覆盖已登记币种的旧资料守卫。同经济键旧业务 writer 和新 FxUse 的竞争要在业务接入及切换时运行 | WP11-10 · PLANNED，迁移回退与切换演练接 WP14-09 · PLANNED |
| F27 | 必需银行货币敞口缺来源时阻断全计划需完整 provider 清单 | WP11-46 · PLANNED |
| F28 | 跨 cycle 防重和禁止混用反转策略需要次期义务 | WP11-47 · PLANNED |

## 实现和对外出口

HTTP 入口共用当前登录主体、可信租户与已授权账套。专业资料及原文须有 `erp-fx-rate:read`、`source-read` 与六类字段可读。字段级别 1 可写、2 只读、隐藏时整份专业资料拒绝披露。服务器签发的观察绑定主体、账套、对象、期限和期望头。专业操作按来源权、业务日、制作人与证据准备人复核。以下短路径以 `/api/fin/fx/v1` 为前缀。

| 接口 | 权限、对象与最后决定 |
| --- | --- |
| F01 `GET /options` | 枚举当前主体的真实账套、业务日、可用政策、来源、依据、动作和字段，签发账套上下文。缺政策返回可识别的未证状态。 |
| F02 `GET /rates`、`GET /rates/{id}` | 读取本账套系列和准确投影。清单按系列编码分页。资料观察不授予执行权。 |
| F18 `POST /rate-creation-contexts` | draft。查完整自然键与编码、真实 Scope/Policy，返回 EXISTING 或带 ABSENT 的创建上下文。 |
| F17 `GET /rates/{id}/workflow-context` | CONTENT 读内容与独立的头，REVISION 核 draft 和新政策，RESTORE 另核 restore-request 并计算当前及未来全集。 |
| F03 `POST /rates/drafts`、`POST /rates/{id}/revisions` | draft、可写字段。首建再次比较自然键和编码，修订比较当前根及 proposal/control。以新版本原样保留十进制文本。 |
| F04 `POST /proposals/{id}/submit` | submit。只接受准确 DRAFT，对该 proposal 的内容和当时的观察执行状态 CAS。 |
| F05 `POST /proposals/{id}/decisions` | review、当期专业资格和独立制作者。绑定送审主体与依据，推进 proposal 的 rowVersion。 |
| F06 `POST /rates/{id}/release-preview`、`POST /rates/{id}/release` | release、当期资格、准确批准与来源。预览保存完整 before/after，执行复核根、全部头、批准号、原因及期限。仅准确首发启用可写 Control。 |
| F07 `POST /rates/{id}/control` | 分别核 suspend、retire 或 restore-execute、控制字段可写。恢复复核 F20 决定及成员，追加控制，原申请投影转 APPLIED。 |
| F19 `POST /rates/{id}/restore-requests` | restore-request。按完整时间线、业务日、专业依据、所有原制作人与申请人冻结主体，独立创建待审原件。 |
| F20 `GET /restore-requests`、`GET /restore-requests/{id}/review-context`、`POST /restore-requests/{id}/decisions` | 恢复队列与公开详情核 restore-review 或执行专权，纯执行人只取得已批准申请。决定只凭独立复核专权和资格形成，requestRef 与 subjectRef 完全一致。 |
| F08 `POST /resolutions` | resolve。查政策、用途、业务日、方向、日期规则、优先级与 maxAge。返回同币或唯一直接率及原件标识，观察不产生业务 Use。 |
| F15 `GET /commands/{id}`、`GET /rates/{id}/versions` | history。同一租户、主体、账套、原路由及键恢复终态或 NOT_OBSERVED，版本历史按准确根读。 |
| `/api/erp/fx-rate` 的 GET、GET resolve、POST、PUT、DELETE | R1 按本租户登记范围分流。未登记币种沿用原登录、add/edit/del 权限、旧服务和响应。已登记币种及包含它的全币种清单由专业 Owner 守卫阻断。数据库覆盖旧／新两端币种和 TRUNCATE。未知结果按原入口核对。 |
| Vue `/erp/fx-rate`、`/fin/fx/rates`、`/fin/fx/restore` | 公共列表与专业操作共享当前权限快照。页面只在主体、权限、字段、观察期限和前驱状态均成立时登记键。身份／权限版本变更撤回缓存，迟到结果失效。恢复按原路由和键退避查询，业务正文仅在内存中保存。 |

所有新业务写命令用账套、主体、原路由和 commandId 查重，同体取原件、异体 409。业务 400/409/412/422 回滚保存点，再写拒绝原件。权限拒绝由当前授权边界终止。采用 WP02 现有原生 UoW 实现 PostgreSQL 40001 整笔重试，含提交阶段，三次耗尽返回 503 TECHNICAL_RETRY。提交结果未知由原键读取。原结果和审计与业务同事务，发布及控制变动另附相同事务的通知 Outbox。

新增 `20261201110000_FxRatePublicationV1` 前滚迁移。FX 专属表保存政策、登记来源、资格、Series、追加原件和观察。锁覆盖本租户 FX 门、旧资料登记行和准确的账套／成员／上下文行。SECURITY DEFINER 函数固定搜索路径，逐对象撤回 PUBLIC，只向实际来源可读角色授予所需函数执行权。纯读角色无 INSERT，专业来源维护权由配置主体持有。基础菜单种子只增 FX 动作目录，角色授权沿用原集合。种子测试同时补齐基线已登记的 `erp-business-partner:finance-reference-read` 目录预期。DI 与前端路由均只增加汇率入口。

## 定向用例索引

| 文中简称 | PostgreSQL / HTTP 自动化用例 |
| --- | --- |
| 前滚 | `Fx_publication_forward_minimal_source_login_retries_original_and_rolls_back_rejected_first_root` |
| 首建竞争 | `Fx_publication_absence_race_wrong_root_independence_and_current_authority` |
| 恢复 | `Fx_publication_paused_successor_invalidates_independent_restore_and_preserves_original` |
| 选率 | `Fx_publication_only_unique_direct_rate_uses_policy_date_purpose_and_exact_decimal` |
| 竞争恢复 | `Fx_publication_competing_restore_and_release_retry_full_commit_and_recover_lost_reply_by_original_key` |

SIMULATED 合成来源与标准会话走真实 HTTP 和 PostgreSQL。竞争恢复在真正的提交点注入 40001，并丢弃并发请求的两份回包，再凭双方原键取证。前滚组在旧库种入原件，核迁移后值与 ACL，以非 Owner 业务登录运行完整决策。在先写根后遇无效汇率时查证回滚，三次提交已知中止后以同键成功。

## 提交、验证与交付

首次全量提交为 <code>376a04f6ef0db3a96a7df8647393afbe1771ae88</code>，树 <code>1bb706c829f37bf5d93e9d4524aeb8431d9da9a9</code>。复验产品提交为 <code>a77e0f92325d831a7453f2181f3ad396408fe8fb</code>，树 <code>064ea897a3ca81306a4e0954e761aa016cb64c04</code>。派工主线对照为 <code>708e01a6e3cec069b1d670bcbb3b522b20c51fc3</code>，树 <code>c73735de338dbde2e4ddc04ce82d205963109ab4</code>。各快照逐个校验 Git blob，均含根 Directory.Build.props，SHA-256 为 <code>646e5649625cfc386fbac2a9cbf6617d05319cb49002c4e152ae639a851bdd6e</code>。报告提交仅补入本页证据。最终提交号、整树和工作区状态登记在交接原件。[全量源码树](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/candidate-source.json>) · [复验源码树](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/corrected-source.json>) · [主线源码树](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/main-source.json>) · [最终交接](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/handoff.json>)

全量在第一个提交上执行一次。Release 使用 .NET SDK 10.0.404 和 PostgreSQL 18.6。本轮数据、资格与专业来源全部为 SIMULATED。各组新建回环实例，restore、build 和 test 共用各自源码的 artifacts-path。前端用 Node 20.19.0，426 个安装包的版本和完整性与锁文件相符。独立 .NET 组执行完毕后才开前端。已有内存型调用方回归沿用其原测试环境。开发中发现的前滚夹具 IAM／会话授权、原键 URL 表达和旧资料测试均在定向阶段修正。[环境与依赖](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/environment.json>) · [回归选择器](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/regression-source.json>) · [开发轮次及原件摘要](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/development-index.json>)

| 源码 | 门禁 | 通过 / 失败 / 跳过 | 运行原件 | SHA-256 |
| --- | --- | --- | --- | --- |
| 全量 | FX 专项及前滚 | 5 / 0 / 0 | [final-owner/results.trx](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/final-owner/results.trx>) | `39caea30965adcce6f501a045d83fb6c7f378101c65e4a2b3f83eed4a36d2b17` |
| 全量 | 财务与汇率回归 | 106 / 1 / 0 | [final-finance/results.trx](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/final-finance/results.trx>) | `e55822f717c643c63ae6460aaef66b73416c1c544fd4fb9dcacf6c39fb23f077` |
| 全量 | 共享直接调用方 | 29 / 0 / 0 | [final-callers/results.trx](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/final-callers/results.trx>) | `c8bcfb63a0f195cbae3864a1e26fd23b6a1ecd195714f7c91db9a1b0be751a1c` |
| 全量 | FX 页面及路由定向 | 36 / 0 / 0（2 个文件） | [final-web-target/vitest.json](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/final-web-target/vitest.json>) | `80766c640252c7dc009db3cdfc24bc1bf7240538d7a5f245251adca89b68b199` |
| 全量 | 完整 Vitest | 3809 / 3 / 0（410 个文件） | [final-web-full/vitest.json](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/final-web-full/vitest.json>) | `137741dde289319ec8354cb5ac9396636b11ca559f58d26432a34c7cb1b24e98` |
| 全量 | vue-tsc --build --force | 退出码 0 | [final-web-types/output.log](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/final-web-types/output.log>) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| 全量 | Vite 构建 | 退出码 0 | [final-web-build/output.log](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/final-web-build/output.log>) | `22aebba1da6970aaba4ee98cbc1967d4bed1180154c2c8aaa2c48a9a53a37c33` |
| 派工主线 | 币种政策失败对照 | 0 / 1 / 0 | [baseline-dotnet/results.trx](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/baseline-dotnet/results.trx>) | `65cb60ee1d9ef184d7f8fe39b2fa17a83400a246626d2018d5eb4e0a059c7fd4` |
| 派工主线 | 三个失败文件对照 | 8 / 3 / 0（3 个文件） | [baseline-web-failures/vitest.json](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/baseline-web-failures/vitest.json>) | `05c64c60960c20c035784343be01c964695bfea11f67096ba6a85a401e6c58a5` |
| 修正复验 | 全部 FX 专项及前滚 | 5 / 0 / 0 | [fix-owner/results.trx](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/fix-owner/results.trx>) | `d7d6542bfb86cd6cea40b98b24dbf0c08f53663f5c7528840d8a0899a4f84e2a` |
| 修正复验 | FX 页面及路由定向 | 36 / 0 / 0（2 个文件） | [fix-web-target/vitest.json](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/fix-web-target/vitest.json>) | `a92ca88620ebe12bdc66b2900514bf3261e09199aaaa7f2c34e445d735dc62d1` |

两个产品树与主线对照的 Release 还原及编译均成功。构建、类型检查、bundle、TRX、Vitest JSON 的日志及哈希统一登记在验证索引。完整 Vitest 有 410 个文件，407 个通过。剩余 3 个文件包括 3 个失败断言与 1 个加载错误。财务组有 1 个失败。主线仅执行一次同方法和同失败文件对照。[验证索引](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/validation-index.json>) · [失败详情对照](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/comparison-details.json>) · [主线对照选择](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/controls.json>)

| 失败出口 | 候选与派工主线的相同实际结果 | 结论 |
| --- | --- | --- |
| CurrencyPolicy_forward_migration_preserves_existing_codes_max_menu_ID_and_requires_explicit_grants | 两侧均在 Sys_FieldAuditLogs 写入遇到 PostgreSQL 42703，缺 AuditAtUtc | PRE_EXISTING |
| main.spec.ts，登录入口保留过时标记 | 初始化监听期望至少一次，实际零次 | PRE_EXISTING |
| main.spec.ts，已认证工作区启动 | 权限预加载期望一次，实际零次 | PRE_EXISTING |
| StockQcOwner.spec.ts，文件加载 | vue-i18n 的测试替身缺少 createI18n 导出 | PRE_EXISTING |
| SpaceHomeView.spec.ts，词条缓存刷新 | 期望旧的日文站点数词条，实际得到 space.home.siteCount | PRE_EXISTING |

集中复核原表发现 F25 的伪 Owner 在首轮被模型绑定拒为 400。修正后服务端拒绝自报 Owner／TenantId 并返回 403，真实第二账套借用第一账套的观察返回 404，同一主体的过期观察保留 412。付诸发布时尝试替换已批准内容返回 412 APPROVAL_STALE，无授权账套的 F01 返回 UNPROVEN。修正有 4 个 FX 产品文件、2 个本卡测试文件。一次复验覆盖全部 5 个 FX 组合用例和 36 个页面／路由用例。其余调用方、前端类型、Vite 与全量结果按未变产品输入复用。[修正范围与复验选择](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/repair-scope.json>) · [修正复验原件](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/repair.json>)

| 原卡正反验收 | 实际证据与结果 |
| --- | --- |
| 暂停中发布后继，只有正确根可首次启用 | 恢复、首建竞争通过。首发错误根拒绝，正确根首次启用，暂停中发布后继保持 SUSPENDED。 |
| 已批准恢复后增加未来段 | 恢复、竞争恢复通过。旧主体投影 STALE 并拒绝执行，重新独立批准包含两段的全集后成功。 |
| 缺率、逆向与三角 | 选率通过。缺率返回 MISSING_RATE，两类路径返回 UNSUPPORTED_RATE_PATH，同币证据才给精确 1。 |
| 同级候选歧义 | 选率通过。同日同级有效双源返回 409 AMBIGUOUS_RATE。 |

原表 F01–F07、F25 在本次本地模拟环境通过。其余 20 项按上表留给未完成的业务冻结、重估和镜像卡。数据库迁移在隔离库前滚。环境切换及 PrimaryWriter 采用仍按 WP14 单独授权。

### 远端、范围与席位

验证期间远端 Main 合入 WP05-32（#1360），交付前核实为 <code>d62e9c1ee9cceca32d4be3a09c6d04d4160aab4a</code>。该卡与本卡唯一共同路径为 Program.cs，两处 PLM 注册与 FX 注册分别位于不同代码段。新的 PLM 迁移、OperationsOwner 中的 PLM 专用分支均与 FX 存储独立。Git 树级合并无冲突。本卡测试认领派工基线和上列两个产品树，未在合并树执行测试。两侧工作流共 26 条，事件和路径静态审查通过。实际分支保留派工基线。[远端采用与路径比较](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/latest-main.json>) · [集中范围与敏感信息审查](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/scope-committed.json>) · [两侧工作流](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/latest-workflows.json>)

截至 2026-12-01 13:11:52 UTC，首次开工累计 **8419 秒**，包括中断续跑与验证。DEV-2 登记 CP6:WP11-09 / CP6-EXEC，分支 codex/wp11-09 保留本地，状态 active。交付核对时 DEV-1 为 CP6:WP05-33，互斥资源无交集。远端同卡分支及 PR 为空。10 个本轮隔离实例均有停机原件，55471–55479 监听为 0，本卡残留运行进程为 0。C 盘本轮源码快照、编译输出与隔离库已回收，D 盘保留验证原件。提交后的 git status --porcelain 输出 0 字节。[席位登记](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/seat-delivery.json>) · [实例原件与校验](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/fixtures.json>) · [清理原件](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/cleanup.json>) · [最终状态](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/handoff.json>)

以下为相对 origin/main 的三点差异统计。合并基点为 <code>708e01a6e3cec069b1d670bcbb3b522b20c51fc3</code>。[最终 git diff --stat origin/main...HEAD](<D:/CP6-test-artifacts/WP11-09/exec-20261201T105132Z/final-diff-stat.txt>)

~~~text
CP6.Core/Services/Fin/FxPublicationContractsV1.cs  |  127 +++
 .../Services/Fin/FxPublicationOwnerV1.Commands.cs  |  316 ++++++
 .../Services/Fin/FxPublicationOwnerV1.Legacy.cs    |   31 +
 .../Fin/FxPublicationOwnerV1.Resolution.cs         |   84 ++
 CP6.Core/Services/Fin/FxPublicationOwnerV1.cs      |  395 +++++++
 CP6.Core/Services/Fin/FxPublicationStoreV1.cs      |  132 +++
 .../Core/20261201110000_FxRatePublicationV1.cs     |  246 ++++
 CP6.Tests/Erp/FxPublicationPostgreSqlTests.cs      |  276 +++++
 .../Erp/FxPublicationRecoveryPostgreSqlTests.cs    |  226 ++++
 CP6.Tests/ErpPermissionSeedTests.cs                |    6 +-
 .../Controllers/Erp/FxPublicationControllerV1.cs   |   83 ++
 CP6.WebApi/Controllers/Erp/FxRateController.cs     |   98 +-
 CP6.WebApi/Program.cs                              |    3 +
 CP6.WebApi/Seed/ErpPermissionSeed.cs               |    7 +-
 cp6.web/src/api/fin/fxPublication.ts               |  162 +++
 cp6.web/src/router/index.ts                        |    6 +-
 cp6.web/src/views/erp/FxRateView.spec.ts           |  310 ++++++
 cp6.web/src/views/erp/FxRateView.vue               | 1169 +++++++++++++++++---
 docs/development/evidence/WP11-09/DELIVERY.md      |  170 +++
 19 files changed, 3630 insertions(+), 217 deletions(-)
~~~

原轮提交 `a224b64fc` 已交总控复核，结论与修正见下节。

## R1 总控退回复验

总控在原提交 `a224b64fc` 复现两项阻塞。原权限对未登记 EUR 的四个动作均返回 403，旧 JPY 的 HTTP 原值从 `1` 变为 `null`。ERP 写入口反射断言也从基线 19 项增至 30 项。R1 接续同一席位和分支，沿用原轮累计 8,471 秒。[总控复核原件](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/RECEIPT.md>)

### 返工前登记的不变量

- 旧入口在当前租户的汇率锁内判定登记范围。按币种查询用请求币种，按 ID 删除用库内币种，更新同时检查库内和目标币种。全币种清单覆盖任一已登记 Series。判定与未登记币种的历史读写共用事务，登记竞争须保留同一先后顺序。
- 未登记币种沿用原登录和 `add`、`edit`、`del` 权限、历史服务取值与原 HTTP 正反响应。旧 JPY 查值为数值 `1`。旧写入业务拒绝返回原完整消息并回滚。已登记币种按原卡 F26 交给版本 Owner，旧资料入口继续拒绝绕行，权限不足时拒绝披露。
- 专业控制器的 11 个 POST 逐项登记到既有 Owner 清单。原反射断言以及基线列出的 19 项均保留，复验逐名比较。专业行为继续由 FX 的 HTTP 与 PostgreSQL 用例验证。
- 本轮定向覆盖本卡 FX PostgreSQL、总控旧入口正反例、ERP 权限反射全组与旧汇率调用方。复验原件按源码树登记，沿用原轮已执行的全量。

### 修正和逐文件复验

| 变更文件与决定点 | 对应复验和结果 |
| --- | --- |
| [FxPublicationOwnerV1.Legacy.cs 第 17 行](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Legacy.cs#L17) | 第 23 行按当前租户、请求币种和库内币种判断 Series。未登记时持有同一把汇率锁执行原服务并提交。第 50 行仅对已登记范围取专业权限。新增旧入口 PG 用例覆盖 USD 原行改 EUR、删除原 USD 行、EUR 改 USD 和提交时 40001。原首建竞争用例继续覆盖全币种清单及 SQL 写入守卫。两例均通过。 |
| [FxRateController.cs 第 17 行](../../../../CP6.WebApi/Controllers/Erp/FxRateController.cs#L17) | 第 37、42、49、56、64 行的五个历史 HTTP 入口沿用原登录、写动作属性及 `IFxRateService`。Resolve 走 `ResolveRateAsync`，创建接受原实体，业务 400 返回原完整消息。新用例验证返回字段和值、原权限撤回和跨租户新增拒绝。历史取率与订单冻结 5/5、重估 8/8、汇率变更审计 1/1 通过。 |
| [FxPublicationLegacyPostgreSqlTests.cs 第 10 行](../../../../CP6.Tests/Erp/FxPublicationLegacyPostgreSqlTests.cs#L10) | 固化总控 CoordLegacy 与 BaselineLegacy 的同一 HTTP 场景。登记 USD 后，具备专业权限的主体查询 JPY 得到数值 1，未登记的无历史行 CAD 得到 null。仅保留原 add/edit/del 后，EUR 的 GET、POST、PUT、DELETE 均返回 200。用例还验证旧响应字段、零值和找不到记录的完整错误、撤回 add 后的 403。模拟提交连续中止三次返回 503、资料零残留，按同一资料键再次提交并经历一次已知中止后成功。该用例通过。 |
| [ErpPermissionAttributeTests.cs 第 86 行](../../../../CP6.Tests/ErpPermissionAttributeTests.cs#L86) | 逐个登记 Creation、Preview、Resolve、Draft、Revise、Submit、Review、Release、Control、RequestRestore、ReviewRestore。在候选源码中移除这 11 个登记项后，整个文件与派工基线相同。第 129 行原断言照常执行，反射组 8/9，唯一失败的 19 个入口、原因和顺序与基线相同。专业 Owner 的权限、字段和拒绝行为由本卡 6/6 PG 用例验证。 |
| DELIVERY 本节 | 原出口表同步更正旧 HTTP 合同。复算基线和候选原件的 SHA-256，检查本轮五个路径、代码行及候选差异，`git diff --check` 通过。 |

原卡 F26 要求已登记 Series 经版本 Owner 维护。具备相应专业权限时，旧入口返回 409 `FX_OWNER_REQUIRED`，缺专业读权时返回 403。查询全部币种会覆盖受管资料，更新则会同时触及原币种和目标币种。旧入口按这两种实际范围判断，数据库触发器继续保护历史资料。FIN-FX-01 的专业选率、业务消费者冻结和环境切换沿用本报告前文的验收分工。[原卡 F26 映射](#原验收出口) · [总控两份旧入口探针与源码核对](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/source-audit.json>)

### 复验原件与交接

实测候选为 `8accc54177a533e8176f119e7a6dda5ec87a41bc`，树 `28f6ec6ade0252e4cfd75c5c72ea37320bc05603`。按 Git blob 还原 18,329 个文件，包含根 Directory.Build.props。锁定还原与 Release 构建成功，使用 .NET SDK 10.0.404 和同一 artifacts-path。全部 29 项只执行一次，其中 28 项通过，1 项为 PRE_EXISTING，跳过 0。FX 的 6 项使用 SIMULATED 数据和回环 PostgreSQL 18.6。TRX 的 SHA-256 为 `ad9aea315664d23bb8bbadb7122ab8f76d89a07e4ac9628b2812268a4a349074`。[候选源码](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/candidate-source.json>) · [定向 TRX](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/targeted-pg/results.trx>) · [逐例结果及 19 项明细](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/verification-index.json>)

基线树 `c73735de338dbde2e4ddc04ce82d205963109ab4` 的总控对照 TRX 摘要为 `458f0fd27b3849811ec97ac56e11243f17422c520a3e4560a4e8acb3b98e9ee7`。同一断言从基线 19 项、返工前 30 项回到 19 项，完整失败消息逐行相等。前轮全量及总控复核已覆盖既有财务、迁移和页面。R1 的差异集中在旧 HTTP 分流及反射登记，两处均由此次定向覆盖。前端、迁移和共享汇率服务的源码与返工前相同。前端沿用总控树 `065d5c4d2dc6b234718eb8e9dbd0a6ace05bc8a7` 的 37/37 定向结果，Vitest 原件摘要为 `0b443aeb58051412279dcc11bf4cb5b7cc8958c1ea08d89612c836d56802eb17`。[基线 TRX](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/baseline-control/results.trx>) · [返工前反射 TRX](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/candidate-erp-guard/results.trx>) · [既有 Vitest 原件](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/candidate-web/vitest.json>)

R1 从 2026-12-01 13:49:23 UTC 派工接续，叠加原轮已记 8,471 秒。DEV-2 保留给 CP6:WP11-09 / CP6-EXEC，本地分支为 `codex/wp11-09`。DEV-1 的 WP05-33 使用工程发布资源。实测提交之后仅补交本报告，最终提交、树、累计秒数及空工作区由提交后回读登记。[接续登记](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/resume.json>) · [隔离实例停机原件](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/fixtures.json>) · [临时目录回收](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/cleanup.json>) · [最终差异统计](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/final-diff-stat.txt>) · [最终回执](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/handoff.json>)

WP11-09 READY-FOR-REVIEW

## 总控独立复核

`coord-verify-20261201T131808Z` 首轮对 `a224b64fc2fd08093fb9a8e7dd6066483bd18cd0` 判定 FAIL。使用旧权限访问未登记 EUR 的四项动作均返回 403，原 JPY 响应从数值 `1` 变为 `null`。ERP 权限反射断言的失败清单从基线 19 项增至 30 项，新增 11 项为本卡的专业 POST。执行侧仅在 `376a04f6e` 做过一次全量。与开工主线逐项比对后，.NET 140/141、Vitest 3809/3812 及另 1 个文件加载错误的 5 个失败点均归为 PRE_EXISTING。修正后只定向复验，FX PostgreSQL 5/5，前端页面和路由 36/36。vue-tsc 和 Vite 的退出码均为 0，按相同前端输入复用。[首轮回执](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/RECEIPT.md>) · [五项基线对照](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/evidence-audit.json>)

`coord-verify-r2-20261201T142218Z` 对 `2ae482a2186eb3ab0288c4ab29c305749f8fbfe0` 判定 PASS。原旧入口探针复跑 1/1，未登记 EUR 的 GET、POST、PUT、DELETE 均返回 200，旧 JPY 响应恢复为数值 `1` 及原字段。R2 共通过 9/10，R1 执行侧定向共通过 28/29。两次各有同一项既有反射断言失败，完整清单与基线原 19 项逐行一致。总控核对了 11 个 POST 在服务内的动作授权、R1 原件及产品树 `28f6ec6ade0252e4cfd75c5c72ea37320bc05603`。复核环境为隔离 PostgreSQL 18.6 和模拟业务数据。[R2 回执](<D:/CP6-test-artifacts/WP11-09/coord-verify-r2-20261201T142218Z/RECEIPT.md>) · [R2 逐项复核](<D:/CP6-test-artifacts/WP11-09/coord-verify-r2-20261201T142218Z/verification-index.json>)

总控在首轮合体树 `e799cc7ec1135646266b090192ed06af458c2d3e` 跑通 6/6 项 PostgreSQL 定向，其中前滚见证 1/1。已含 0600 REL 与 0700 MES 的隔离库前滚 1100 FX 后，最小业务登录走完 19 个专业路由，核实三项迁移共存、PUBLIC 撤权、业务回滚及原键恢复。当前本地合并树 `eab01fa32d6b4f317d9aafc1c02365e681243fcc` 与首轮实测合体树的 Git blob 差异逐项等于 R1 的四处产品或测试变更及 DELIVERY 更新。三项迁移和 `Program.cs` 的 blob 一致，合体迁移证据据此复用，R1 变更采用上列定向复验证据。[首轮合体源码](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/combined-source.json>) · [首轮合体运行](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/combined-pg/results.trx>)

| 原件 | 结论或用途 | SHA-256 |
| --- | --- | --- |
| [总控首轮回执](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/RECEIPT.md>) | FAIL | `5bae2b9135da31580464e5c566711226c9ea2b63e19b01b9aedc9f602e245c20` |
| [首轮候选 PostgreSQL TRX](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/candidate-pg/results.trx>) | 原用例 5/5，旧入口探针 0/1 | `309d1351b2316d91ca5e9e44130df40f6b5925c7b89a2ebb233982928735c629` |
| [首轮候选权限反射 TRX](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/candidate-erp-guard/results.trx>) | 8/9，唯一失败列 30 项 | `ccdae62c90a1da89d24c1f8d0e99f01c2edf3e024f5b345476de71f6dbf69034` |
| [基线对照 TRX](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/baseline-control/results.trx>) | 1/2，反射失败列原 19 项 | `458f0fd27b3849811ec97ac56e11243f17422c520a3e4560a4e8acb3b98e9ee7` |
| [首轮合体 PostgreSQL TRX](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/combined-pg/results.trx>) | 6/6，含前滚见证 | `d92296e3a3b11faa92643ca6bcdced84359e502e3ce6ffc9f7b0abffcfccc6d2` |
| [原 AC 对表](<D:/CP6-test-artifacts/WP11-09/coord-verify-20261201T131808Z/acceptance-audit.json>) | 28 项，核实 20 项接续归属 | `52e36b5c1d27fd73bb82610b223b9ff0e7700a06cb1fe006b48c4d020e7e1303` |
| [R1 定向 TRX](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/targeted-pg/results.trx>) | 28/29，原 19 项逐行一致 | `ad9aea315664d23bb8bbadb7122ab8f76d89a07e4ac9628b2812268a4a349074` |
| [总控 R2 回执](<D:/CP6-test-artifacts/WP11-09/coord-verify-r2-20261201T142218Z/RECEIPT.md>) | PASS | `89dbca973cfdf18120be74e9a674b0975482c91daa3b01fa53cc1f319a2fff6f` |
| [R2 独立复跑 TRX](<D:/CP6-test-artifacts/WP11-09/coord-verify-r2-20261201T142218Z/targeted/results.trx>) | 9/10，旧入口探针 1/1 | `ca00c8605e479500d19b60e086824bad6a79f9192334db4095db61c190b35fbc` |

## 卡级登记

Main 线 DEV-2 由 CP6-EXEC 在同一 PR 登记 WP11-09 卡级 `DONE`，交付候选为 `2ae482a2186eb3ab0288c4ab29c305749f8fbfe0`。fetch 后核实 `origin/main` 为 `d62e9c1ee9cceca32d4be3a09c6d04d4160aab4a`，在任务分支无冲突合入该基线，合并提交为 `fe856fac3febe90536772bbf3be0958b7afeb97a`。新增 PostgreSQL 前滚迁移 `20261201110000_FxRatePublicationV1`。登记在 PR #1361 合入受保护 `main` 且核实远端同时包含产品候选与台账提交后生效。实际远端合并 SHA 以总控回执为准。[PR #1361](https://github.com/GTX537/CP6/pull/1361)

FIN-FX-01 目标为 `PLANNED`。原 AC 共 28 项，F01–F07、F25 的 8 项按 R1 实测登记 `PASS`，其余 20 项为 `NOT_RUN`。WP11-10 接 F08–F12、F26 共 6 项，WP11-46 接 F13–F18、F21–F23、F27 共 10 项，WP11-47 接 F19–F20、F24、F28 共 4 项。4 项必需修订场景为 `NOT_RUN`。真实库迁移与环境采用由 WP14 接续。[原验收出口](#原验收出口) · [状态台账](../../roadmap.json)

## 有效时间与预算

按 R1 交接原件 `totalEffectiveSeconds` 登记 **10,177 秒**。首轮 8,471 秒含开头约 9 分钟的 default 运行及同线程 Fast 续跑，R1 另计 1,706 秒。M 预算 14,400 秒，结余 4,223 秒，新增拆分 0。计划累计 703,755.051 秒，登记关闭卡 97 张。计时原件的 SHA-256 为 `eb4986735b5600c857af0ef529f0cef21c70ed062de2fc79f4225437dca51980`。[计时原件](<D:/CP6-test-artifacts/WP11-09/exec-20261201T134923Z-r1/handoff.json>)
