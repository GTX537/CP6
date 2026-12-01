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
| F26 | 本次覆盖已登记币种的旧资料守卫。同经济键旧业务 writer 和新 FxUse 的竞争要在业务接入及切换时运行 | WP11-10 · PLANNED，实际切换归 WP14 |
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
| `/api/erp/fx-rate` 的 GET、GET resolve、POST、PUT、DELETE | 旧列表/查询和 add/edit/del 分别校验当前权及字段。登记过的币种由 Owner 守卫阻断。数据库覆盖旧／新两端币种和 TRUNCATE。未登记的历史查询标记 legacy，仅返回真实历史值。沿用旧 CRUD 合同。未知结果按原入口核对。 |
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
