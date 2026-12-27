# WP04-41 正式报价来源与封存

本交付限甲段。基线为 Main 的 8dd0409e7e102757ebc32a0e9bf8ab24b4ca8c72，DEV-4 在两笔台账登记后的 6133a0a03b70430f4aa1ce8222953a85e0b888b6 开工。登记、采用和席位处置归主总控。没有签发、发文、部署、真实库迁移或 Actions。证据根为 D:/CP6-test-artifacts/WP04-41/a-20261225T213544Z。

## 业务边界

正式工作区的来源选择要求明确 MANUAL 或 INTAKE。保存沿用商业、工程与估算合同，来源选择票保护同稿正文、客户、来源证明、持权人、水位、估算披露和期限。合法受理号按原文比较。认领按租户、法人、MAIN_INTAKE、交接根、要约号唯一。复制保留父版、调查和工程引用关系，重排新行标识，清除客户选择、价格、期限、评审、采用和决定。重新选价时仍须命中绑定的客户。没有可信创建原件的报价不自动登记。

原 QTN-STATE/1 继续记录稿、审批谱系、版本及 I03/I05。新命令另存 Main.Erp.QuoteOffer.v1，按租户、主体和原键寻址。封存业务按已应用的批准原件定位准确稿、评审、前驱和估算。查回原键或换键同业务不重验新写期限，不增加版本、占用、控制或消息。新业务须有现行批准、工程裁定、估算、水位和认领。原版仍为 SEALED，控制从修订 1 DRAFT 开始。缺前版控制、活动承诺或终结证据不足时不替代。

旧报价表、建改复制和发行 DTO、转单及 LegacyNo 观察入口没有改写。旧文件名、时间、历史接受字段不产生新控制。新协议登记后从原正式入口保存、复制或封存会被拒绝，审批仍走原正式流程。新增 create、copy、version.seal 仅登记动作，和 add、edit、confirm 及各项读权分别检查，不自动授给任何角色。

## 事务与权限

|入口|次序和复核|
|---|---|
|受理入站和决定|交接根先于事件和意图。决定在交接根下登记决定、受理原件、结果目录、代次、受理发件箱，再登记发布。保留既有次序。|
|外部结果登记|同地址尝试取得交接根，不持其他根等待。即使下游只登记单根，正常竞争也可能立即返回 `LOCK_PLAN_UNPROVEN`，调用方应整笔回滚后重试。锁已存在的租户目录代次行，再验受理、事件、流和前驱，按 Authority、Kind、Key 保护控制空位与现行行，持锁登记。保存点回滚撤销本次登记。|
|查询和认领|IAM 与范围租约，当前披露，适用原键，交接根及受理原件，受理冻结路由，BP 法人和映射，运营图，商业来源、汇率、EST，报价根和要约槽，再写绑定、反查、选择及原件。复制按根序重读父版和新根。|
|封存|先定位批准者，原键和稳定业务范围在来源门之前。适用交接与目录代次、消息流、控制空位预锁均不提前做业务写入。随后走伙伴、运营图、审批、工程、估算及报价根。核实际送审至应用谱系后才记采用、版本、控制、适用 H06 及原命令。最终再次验证来源、权限、已写原件和共同期限。|
|重放和撤销|消息保留可信路由、事件、序号、原 UTF-8、BodyHash、BusinessDigest 和 Trust。撤销先核权再取控制，不反取交接根。租约与确认只改投递状态。直报没有消息。|

普通组对新表的读写取自操作原件与模式的直接 ACL。新表不向 PUBLIC 和纯继承成员直接授权。下表列出已有业务权限之外的受理、映射与发布依赖。各角色需有对应模式的 USAGE，行锁除 SELECT 外还需要相应表至少一列的 UPDATE 权限。未向生产角色补权。

|角色与路径|对象与所需权限|
|---|---|
|报价写者核对受理|在 `erp_integration` 下对 `ic_inbox_v1`、`ic_slot_v1`、`ic_handoff_v1`、`ic_request_v1`、`ic_decision_v1`、`ic_intake_v1`、`ic_result_v1`、`ic_command_v1`、`ic_execution_v1` 有 SELECT。|
|报价写者核对映射|除既有伙伴原件读权外，`main_bp` 下的 `mapping_slots`、`mapping_reverse_claims`、`mapping_use_guards`、`mapping_authorities` 需要 SELECT 和 FOR SHARE 行锁能力。|
|报价写者封存并推进目录|`erp_integration.ic_result_v1` 需要 SELECT、INSERT。`ic_generation_v1` 需要 SELECT、INSERT、UPDATE 和 FOR NO KEY UPDATE 行锁。即使租户行已存在，INSERT … ON CONFLICT DO UPDATE 也要求 INSERT。|
|报价写者登记发布|`erp_integration.ic_source_control_v1` 需要 SELECT、INSERT 和 FOR UPDATE 行锁能力。首次空位用事务咨询锁保护。`ic_source_publication_v1` 需要 INSERT、SELECT，冲突时读回原件核对，沿用同一组控制锁，不另取原件行锁，也不更新原件。|
|I13 原链服务读者|读取 `erp_integration` 的 `ic_handoff_v1`、`ic_inbox_v1`、`ic_slot_v1`、`ic_request_v1`、`ic_generation_v1`、`ic_result_v1` 需要 SELECT。切点和分页记录 `ic_read_v1` 需要 SELECT、INSERT。服务读取不需要写结果、推进代次或登记发布，报价写者也不因封存而需要读写游标。|

隔离用例 `WP0441_Ordinary_intake_writer_needs_generation_insert_and_not_reader_cursor_access` 在封存入口前切换到继承组权限的普通成员。仅缺代次 INSERT 时应拒绝且不留控制或消息，隔离组补齐该项后同号同体应成功。另核服务读者能读写游标但不能插入结果或推进代次。直报和撤组失权见 `WP0441_Ordinary_group_runs_seal_after_registration_and_loses_access_on_revoke`。

## 剩余出口

|依赖或责任卡|本段使用与剩余验收|
|---|---|
|WP02-03、10、13、13b|沿用当前授权、同库事务、原件和审计。丙段复验签发原键与历史、下载撤权。|
|WP02-14、14b|乙段 Q41、Q16 实际模板和字节，丙段 Q17、Q18 正式登记、清理竞争及下载。AC-QTN-056、138、139、140、135 仍待相应阶段。|
|WP02-22、WP04-13|甲段消费受理和原件目录。丙段复验 ISSUED、完整链、重投、缺证和一致金额，覆盖 054、066、068、111、112、117、165。|
|WP04-10、WP04-40|保留工程、EST、批准和已持门伙伴用途。丙段签发与 SALES_NEW_SOURCE 同提交，复验 060、061、063、064、132、152、167、168。|
|WP04-11|唯一直接后继，见 task-definitions.json 的 WP04-11 对 41 的绑定。复验 Q17、下载和 H06，承接客户决定、停止、更正、原接受历史、控制及 F08。客户证据、SALES_CONFIRM、接受时直报零消息由该卡验证。|
|WP04-42、WP04-12|42 由 11 直接依赖，续证不在 41 内，当前观察到期拒绝。12 经 11 负责 Q23/Q24、销售、H07 和数量分配。|

## 页面和原编号

原正式工作区保留原有浏览、送审、接收、应用和修订入口。新组件只挂在 REAL 正式报价。先选完整客户与商业行，再选择已受理来源或明确直接报价。复制先核实父版、目标据点、业务员和另一个要约号。来源票不跨稿复用。旧单没有来源证明仍走原操作，不能用历史文件名进入本流程。

|动作及原件|比对内容|缺字段处理|
|---|---|---|
|来源候选|同根强标签、客户、要约、显式类别、交接、原受理号、期限和上下文|缺必需项、跨对象或已过期均不选入，直报的交接和受理号须空|
|复制预览|新根、父版、要约号、目标据点和业务员与冻结请求整体一致|缺字段不允许确认，输入变化撤销预览|
|保存、复制、封存与查回|同身份和原号，实收标签、完整冻结请求、结果根和修订、控制对象与版号、金额格式、摘要及控制标签|两侧先分别核必需值，不能以两侧缺失为相同。异常保留原号，不显示成功。重发前查到不匹配的答复也停止本次发送|
|本次写请求的拒绝|当前身份、请求序号和本机存档仍一致。核对 4xx 或 5xx、独立的 `no-store` 指令、非空错误码、按 UUID 值匹配的 `commandKey` 以及布尔值 `noEffectProven: true`。隐藏拒绝使用数字 404 和 `RESOURCE_NOT_FOUND`|缺字段、标记不为真、原号不符或缺响应头均保留 UNKNOWN，可查回或按原编号人工重发|

新组件在修改来源类型、交接标识、要约号、目标据点、业务员或正文，刷新或切换报价、切换身份、卸载时作废在途读取。已发送且未确认的存档按身份与原根分别保留。首次提交和 RETRY 重试前在页面锁内复读存档、当前对象与强标签，先写本机记录再发送。另一页单独查回无需等待提交锁，只有清除记录时才需取锁。可切到其他报价。新控制仅作封存管理，不表示签发或客户接受。

### 甲段回滚证明与按原编号重发

来源保存、另号复制和封存共用一次判定。每次事务尝试从空状态开始，取得原号锁、核实已提交视图并查无原件后，才记下本次编号。写事务边界先完成回滚，报价模块再处理可识别的拒绝。进入提交或回滚失败由事务边界报告 `OPERATIONS_OUTCOME_UNKNOWN`，不产生证明。序列化冲突整笔重试时，重新取锁和查原件。最终尝试的业务拒绝、提交前终检失败及数据库拒绝都受同一规则约束。

取锁前拒绝、命中原件后的异体冲突、未捕获异常、丢提交确认、回滚失败、选源、预览、查回和核对均不给出写入证明。旧正式报价入口保持原合同。核对时，持原号锁查空且试办被拒并确认回滚，返回 `REJECTED` 和原因，隐藏类拒绝（401、403、404）的原因统一为 `RESOURCE_NOT_FOUND`。成功试办回滚为 `NOT_OBSERVED`，两者的 `noEffectProven` 均为 false。取锁前和查回时的权限隐藏仍返回 404。核对不能排除早先未知请求稍后到达。

封存仍在原号锁前核对批准原件的可见性和审批人资格。遇到范围不可见、审批人停用或失去确认权等业务拒绝，先保留原异常。取得原号锁并核实已提交视图后，命中原件按当前披露权和完整请求重放，查空才抛出该拒绝。回滚成功的隐藏拒绝带原号与证明，权限恢复后可重试。入口读权、原件完整性或事务本身未能核实，仍不出具证明。

UNKNOWN 的“按原编号重发”仅由本人点击触发。页面锁内先查一次原号，查到答复就比对原件并停止发送。查回 404 或查询失败不能证明从未提交。此时重新核实身份、请求序号、报价和存档，仍一致才发送原编号、原正文和原强标签。页面不以当前报价头替换或拦截原请求。重挂、刷新、普通查回和后台均不触发写入。

原号锁覆盖查原件、办理和登记。同号同体最多产生一份效果。重发被拒也不能排除早先请求迟到。保存和新封存持根锁复核强标签，封存还按批准业务原件去重。复制保持父版和目标新根，持锁重读，已有目标根即拒绝。有来源复制还受同一交接的要约号唯一约束，直报依靠固定目标根防重。

|本次答复|首次发送、原号重试和人工重发后的操作|
|---|---|
|证明完整，业务内容无效、前提过期或明确业务冲突|显示原因并结束本次操作。重新选源或改稿后另用新号。|
|证明完整，来源或权限暂不可用、锁竞争、未识别的 409 或服务端拒绝|保留同号、同体和原标签，可重试。也可核对后结束，只有 RETRY 可用此入口。|
|未证明、断线、答复不匹配|保留 UNKNOWN，可查回或按原编号人工重发。不能核对结束或直接清号。|
|查回 404、核对失败或 UNKNOWN|保留原状态。仅 RETRY 核对得到 NOT_OBSERVED 或带原因的 REJECTED 可以结束。查到原件仍须通过完整回执比对。|

增量证据在 `D:/CP6-test-artifacts/WP04-41/ar2-20261226T103428Z/`。隔离探针覆盖映射停用及恢复、受限成员缺代次插入权、终检拒绝、二次尝试在锁前失败、提交丢确认和回滚失败。外部来源及浏览器响应继续使用隔离样本。

R2 以开工树的两条 PostgreSQL 复核实测和原控制器答复核对后端缺口，前端定向红态有 86 项失败。修改后十项目 Release 构建一次通过，0 错误、318 条警告。甲段 PostgreSQL 四组 18 项、前端报价目录 5 文件 285 项全部通过，类型检查和隔离 Edge 回放通过。旧正式报价共用路径未改，复用 R1 的 34 项成功记录。见 `red.log`、`steps.log`、`backend-counts.json`、`ui-component.log`、`ui-browser.log` 和 `old-quote-reuse.txt`。

R3 证据在 `D:/CP6-test-artifacts/WP04-41/ar3-20261226T121352Z/`。开工版静态对照见 `red-static.txt`，前端定向红态有 175 项失败。修改后十项目 Release 一次通过，0 错误、318 条警告。PostgreSQL 四组 20 项全部通过，含原 18 项、审批人停用和失去确认权两项。两项均经控制器比对缺审批号、范围不可见和资格失效的 404 正文，拒绝无控制、出箱或目录原件，恢复后原号封存成功，再停用仍返回同一原件。路由恢复用例另验保存、封存和复制的迟到请求。见 `backend-check.json` 和 `backend/results/`。

R3 前端报价目录 5 文件 372 项和类型检查通过。隔离 Edge 回放验证断线后查回 404、刷新不自动写入、点击后先查再按原样发送一次、带证明的 404 转入 RETRY。见 `steps.log`、`ui-component.log`、`ui-browser.log`、`unknown.png` 和 `retry.png`。旧正式报价后端共用代码未改，复用清单见 `old-quote-reuse.txt`。

R4 实测见 `D:/CP6-test-artifacts/WP04-41/ar4-20261226T151455Z/`。十项目 Release 构建一次通过，0 错误、318 条警告。PostgreSQL 四组 21 项（含受限角色 2 项）、前端报价目录 5 文件 373 项和类型检查全部通过。审批人持续停用时，改稿前后均能核对原号，隐藏拒绝同体，迟到重发无新增效果，页面核对结束后可重新选源。

## 隔离边界

使用 PostgreSQL 18、本卡端口 55952–55999，Release 十项目、/m:2，测试 --no-build、--jobs 1，每组上限 900 秒。入口、命令、权限租约、受理决定及目录、BP 当前映射、审批任务与应用、工程和估算采用均为产品代码。隔离夹具模拟外部商业和组织来源、账户机构、受理签发和该次冻结的 MAIN_QUOTE 路由，浏览器回放使用隔离响应。没有给生产注册默认来源、默认签发者或默认路由；部署接入、真实消息传输及 CRM 消费端未验证。
## 验收对照

|甲段原验收|PostgreSQL 实测|
|---|---|
|AC-QTN-131|Racing_copies_take_one_slot_and_leave_no_partial_root 用两个真实连接争用同一新槽。一份新报价成功，另一份 SOURCE_OFFER_CONFLICT，失败根不可读，只有父与获胜者两条认领。|
|AC-QTN-132|Rejects_missing_claim_and_wrong_tag 在已受理、已批准但从未认领的稿上直接请求封存，得 SOURCE_OFFER_CLAIM_REQUIRED。Q17 归丙。|
|AC-QTN-152|Manual_seal_creates_control_without_messages 验证直报封存 DRAFT 控制与零消息。|
|AC-QTN-182|Commit_loss_serialization_and_changed_key_restore_exact_control、Proof_two_real_seals_cover_gap_and_changed_key_keeps_original_stream 在根推进后换键、换理由重放。保留自身 NO_CHANGE、原版和原控制，I03、H06 数量不增。错误目标标签不能借换键恢复。|
|AC-QTN-068、117|Real_intake_claim_approval_seal_and_first_original 走真实受理、确认映射、送审、审批人投票、应用、估算、工程和封存。原净额按四位小数，税及含税额为 null，模拟投递失败重取同一事件、字节、序号和 Trust。|
|AC-QTN-054、112|Directory_prelocks_handoff_before_publication_and_rejects_same_version_changed_net 在同事务尝试同事件异体和新事件同版异净额，拒绝并保留原件。|
|AC-QTN-111、165|Proof_two_real_seals_cover_gap_and_changed_key_keeps_original_stream 对第二版受理真实封存两版，逐序核前驱摘要，I13 按切点读取并终检。未证第三条时 INCOMPLETE。另有既有 101 原件分页回归。|
|AC-QTN-167、168|Proof_busy_handoff_rejects_registration_without_preemptive_publication 在另一连接占交接根时验证 LOCK_PLAN_UNPROVEN 和回滚重取。Bound_old_writers_cannot_bypass_and_withdrawal_rolls_back 覆盖末次商业复核变动、无发布权、缺路由、路由变代及受理原件不唯一。|
|事务、权限与登记|Proof_directory_refusal_and_inspection_leave_no_partial_use 在隔离库令结果写入失败，核对封存、采用、命令和消息均不落账。Revoked_read_matches_missing_command_and_stale_ticket_cannot_claim 对比原键撤权及不存在，测试错客户、法人和要约。Ordinary_group_runs_seal_after_registration_and_loses_access_on_revoke 从普通角色入口封存后撤组。|
|旧单和旧契约|Legacy_create_update_copy_and_issue_stay_separate、FormalQuote_legacy_capture、WP04-02 与 WP04-03 的实际 C03 入口。Migration_preserves_originals_and_direct_grantees 检查仅前滚、逐条摘要和继承撤权。|

## 验证复用与限制

初始 build-red 后 red 的 5 个失败有两类。旧路径没有新迁移、首版控制或 CRM 消息，同事件不同体先命中控制冲突。另有旧发行测试默认选中三类文件，改为显式只选报价。旧产品代码未动。前端 ui-red 未找到 Node，ui-red2 记录组件尚未建立，随后用本机绝对路径运行。隔离回放首次启动前脚本转义错误，见 ui-browser1.log。

build-green 后 green 的 11 项、catalog 的 29 项、old-ic 的 12 项通过。补充构建 build-proof 追加两版原链、目录失败和忙根测试，核对强标签目标、改用事务内交接及代次登记，并增加切点遍历。proof 的 8 项含 3 项新探针和 5 项受影响复验，旧报价相关 old-quote 的 36 项通过。其余未受影响部分复用首次成功结果。构建均 0 错误、318 条警告，未修本卡外警告。测试、分区、实际 TRX、退出码和哈希对照分别见各组目录、steps.log、coverage.ps1 和 coverage-methods.txt。

两次定向 Vitest 增补分别选中来源保存和复制两个按钮用例、原编号再次发送后八种拒绝用例。未选中的 23 项及 17 项不计通过，首轮完整的 5 文件 118 项和增补合计 128 个不同用例，类型检查通过。没有运行全量。未逐一变异全部服务端序列化叶字段，未测真实用户浏览器、生产数据库权限或 CRM 消费。未独立启动主线 HTTP 实例比对，旧入口由基线产品回放和候选 PostgreSQL 回归佐证。

old-use 中伙伴用途、原键、同事务自写、回滚与行锁等 11 项通过。核对 6 组共 107 项执行，5 项因受影响复验重合，去重为 102 项，含本卡 14 项，均通过，后端无跳过。未因末尾空行整理重编。初版 ui-browser2 以隔离 Edge、Vite 和真实组件核对直接报价选择、另号复制预览、封存提交未回包时刷新保留原号且不自动发送，证据为 replay.mjs、lookup.png、copy.png、replay.png。该回放的外部响应为隔离样本，不代表与生产网络联调。

本机跟踪目标已推进到 58076cd52f9565f298f67607dd8ef1dd29d481cd，与 6133a0a03 的树均为 5bbc25732aa458b85dafb0db423d7e56135106e3。只做普通本地提交，未推送、登记或变更席位。本段不关闭整卡。
