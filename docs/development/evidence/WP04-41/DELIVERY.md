# WP04-41 正式报价来源、封存、预览与签发

甲段基线为 Main 的 8dd0409e7e102757ebc32a0e9bf8ab24b4ca8c72，DEV-4 在两笔台账登记后的 6133a0a03b70430f4aa1ce8222953a85e0b888b6 开工。登记、采用和席位处置归主总控。没有签发、发文、部署、真实库迁移或 Actions。甲段证据根为 D:/CP6-test-artifacts/WP04-41/a-20261225T213544Z。乙段的变更、验证和剩余出口见文末。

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

## 甲段交付时的剩余出口（最新对照见丙段）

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

## 乙段范围与原件

基线为 Main 的 2bad65ac586406dc6f40a1a1f1d15fc30f51fe4b。乙段证据位于 D:/CP6-test-artifacts/WP04-41/b2-20261228T134239Z。沿用 b-20261228T132745Z 的字体嵌入证明和组件红态。Q41 查询获准模板，Q16 仅生成一份 QUOTATION。页面显示“预览件，尚未签发”，不提供文件链接。请求 SUBMIT_ESTIMATE 返回 422，普通报价单不需要内部成本读权。

I16 由外部提供，生产未注册默认实现。目录按租户、环境、操作人、报价、版本、法人和客户查询，持锁时须保护适用的目录项、授权和空槽直至外层结束。当前支持 zh-CN，版式用点为单位。校验模板、版式、字段白名单和 TrueType 原件的摘要，字体按摘要寻址。复用锁文件已有的 SixLabors.Fonts 1.0.0 在本次请求的内存集合逐字查验，缺字形不接纳。进程在同一锁内按摘要去重，最多 8 份原件、合计 128 MiB。达到任一上限拒绝新原件并返回 QUOTE_FONT_CAPACITY_EXCEEDED，已接纳的原件仍可使用。隔离夹具显式提供字体字节，不随产品分发字体。PDFsharp 固定 [6.2.4]，Core 显式固定 System.Security.Cryptography.Pkcs [10.0.15]。17 份锁文件均解析为 10.0.15，PDFsharp 依赖项中的 8.0.1 是包声明的下界。构建前后均有 Microsoft.Bcl.Cryptography 10.0.2 的 NU1903，不在本次升级范围。

渲染按封存时点复算并核对全部行及金额。对客内容含报价与法人、客户、币种、有效期、税率、每行的数量、单位、单价和条款，以及原数量区间 HALF_EVEN 舍入规则。行级 PrintTotal 只控制该行净额、税额和含税额的显示，表头 PrintTotal 独立控制合计，所有行都参与合计。条件报价从封存的 Engineering.Basis.Conditions 按序逐条登记条件要求 Text 和履行节点 RequiredBefore，缺项或与裁定模式不符即拒绝。按行标识和条件序号逐项核销，逐个字符测宽，按模板行高换页。原件摘要、内部成本、计算备注、内部备忘和审批信息不进入 PDF。计划保存准确封存摘要、控制修订、标签、模板规格、加密的原请求与原头、版本化 HMAC、长度、SHA-256、到期时间。返回只含预览元数据和对客选择，不含字节。

### 事务、锁与期限

|入口|次序和最终条件|
|---|---|
|目录|沿用 IAM 写围栏和范围租约，核 query、issue、document.read、price.read、Amount、UnitPrice 和 Visible。读封版、控制和 I16，锁报价根核当前强标签，再读取当前主体的末计划。|
|生成与只读查回|预取在相同读门后取得主体原号锁，核已提交视图和旧命令。未命中时冻结准确封版和模板，结束事务后绘制。第二笔重取读门、主体原号和已提交视图，再取 I16 保护、报价根、末计划空槽或前序计划、暂存行。控制写者遵循同一根锁。登记前、最终授权复核中再读封版、头、控制、可见性和目录。最后一次等待后由 PartnerValidation 统一取数据库时刻。查回未登记时只作试算，不写计划。|
|写入和恢复|甲段写入、预览和签发共用 offer-command。甲段与签发在原号锁内排除本入口重放，再按其他入口原件的当前读权核对占号。预览按原环境、报价和版本复用 RequireDocumentAccess、DocumentVersion 及 Visible。可读立即返回冲突。不可见时，查回与空号同为 404，核对按空号试办并回滚。实际写入在登记前已判定的拒绝沿用空号答复，例如选源与稿件不符均为 412。仅在提交前终检发现的过期例外见文末。检查通过仍在登记前以 404 整笔回滚，甲段返回原号及未生效证明，签发沿用该入口统一的隐藏正文。提交结果未知时不作证明。|
|预览登记|按租户、主体和原号唯一，按主体每版的前序计划唯一，迟到的同一选择不能覆盖后来结果。登记后在原事务从 PostgreSQL 读回全部字节核长度和 SHA-256。40001 由外层整笔重试，提交回包丢失保留原号。|
|清理|显式维护 CleanExpiredPreviewsAsync 每次 1 至 500 行。期限取生成后 15 分钟、模板到期、报价到期三者最早值。按期限和计划号锁行，再核 STAGED 和到期条件，改为 CLEARED 并仅释放字节。REFERENCED 排除在清理外。丙段须持同一计划行锁、同事务登记真实引用并复核期限。乙段只以另一连接模拟该状态。|

主线 55e0b20d9d87868b3de8a85fa258d4abc16f18b0 的 20270102100000_IpqcResultSetV1 在前，本卡迁移 20270102110000_QuoteDocumentStagingV1 仅前滚，增加报价计划表和索引，同步 Core 身份目录。权限取业务操作原件和模式的直接持权者，读组只读，写组可插入和更新 state、payload。新增 document.read 仅登记动作目录。没有新增权限豁免、触发器、函数、文件上传或调度器。

### 页面核对与编号

|原件或入口|核对范围|缺字段处理|
|---|---|---|
|模板目录|报价 UUID、版本、头强标签和控制标签目标，模板标识、版本、语言、摘要及组合唯一性，最新计划和前序计划的一致性|缺必需字段或重复即舍弃整份。没有前序、没有可用预览分别允许 null 或省略。|
|直接返回、查回与过期|身份、对象、版本、请求序号、本地存档、原编号、标签和原正文。计划号、文档类型、正整数长度、摘要、UTC 时间按合同核对。只有到期时间已过才接受过期结论。|意图和结果独立校验自有属性。模板字段两侧同缺和单侧缺均不通过，保留原号。没有可用于对照的 PDF 字节，页面不自行计算摘要。|
|未观察、拒绝、异体|核对命令副本的对象、编号、版本、控制标签、完整模板、前序计划和附件选择。冲突必须是 COMMAND_KEY_REUSED。|缺副本、原因与状态不符、无 no-store 或网络失败均不清号。只读查回不取页面锁，清除和提交必须取锁。|
|改选、换单、刷新、其他标签页、身份变化|预览没有独立可编辑报价稿。仅在持锁重查目录、标签、前序计划和本机记录后创建新号，写之前同步保存 UNKNOWN、身份、原正文与标签。身份戳、请求序号、报价或版号变化使在途结果失效。|存储不可用或身份字段不足时不发写请求。本人重挂只提供查回，当前封存版经核对后可重试或结束。确定结果不保存正文，只在会话中记住应重查目录的报价标签。|

首次收到有明确业务错误码和 no-store 的 400、412、422、模板变更或过期等明确拒绝可重新选择。404、暂时失败、断线、未知提交及此前结果未知的重试拒绝保留编号。不同编号在同一前序计划上竞争最多产生一个后继。甲段和乙段共用 quoteOwner，按已核权报价回包中的租户、环境、当前主体及代办身份分开保存，直接办理用 SELF。UUID 按值规范化。重新登录须重读报价，再按原编号查回并由服务端复核当下读权。后继草稿沿用上一版号，新封存版另起版号，均列出本人同一报价的旧版未决项。旧版只向原版本发送查回请求，使用原控制标签、原号和原正文。已登记或已过期在核对并取得页面锁后清号，查无登记或冲突须再次核对后才能结束，拒读或未知保留。甲段 v1 旧地址仅在会话戳、已核权身份、原报价、原标签和原请求一致且新槽无冲突时，持新旧页面锁原样迁移编号、标签与正文。无法核实的记录不导入、不展示明细、不代删。核对前禁止另起新号，由本人确认已查清后结束本次核对。

### 乙段验证和剩余出口

|验收|运行结果和证据|
|---|---|
|AC-QTN-138|pg-hidden 的 Required_content_templates_and_hidden_rejections。缺客户、有效期、空行集均拒绝。pg-final 的 Pagination_parallel_fonts_and_missing_glyphs 还覆盖删除任一行、两字体并发、28 行长文本、多页逐字核对。缺目录、错模板或摘要、错版、错语言、越界字段、缺字形、缺估算渲染器均拒绝。|
|AC-QTN-135、168 的预览部分|pg-final 的 Real_seal_pdf_readback_and_ordinary_writer 由普通继承成员在撤成本读权后生成并重取，外部 pdfjs-dist 禁用系统字体解析，撤组后失权。pg-hidden 验证缺版、跨目标强标签、模板撤换、控制变化、报价不可见、最终撤权和同体隐藏。|
|AC-QTN-056、139、140 的暂存部分|pg-final 的 Serialization_lost_commit_concurrent_replay_and_integrity、Expired_cleanup_and_use_take_same_row_in_both_orders 覆盖读回篡改、版本与控制不推进、未过期不清、到期不可用以及双方争行。只有文件名无法代替计划。真实签发失败仍 DRAFT、正式件保留与下载由丙段验。|
|AC-QTN-167 的乙段门|pg-new 的 Root_and_staged_rows_follow_savepoint_and_outer_commit 沿用未改的事务登记，正反两序根锁各一次，回退重取，未提交行不向另一连接披露。丙段仍需核签发整组参加者、锁顺序和漏门拒绝。|
|回归|pg-seal 18 项，含甲段迁移和封存组，排除独立旧发行、目录预锁和忙交接发布三项。pg-gates 21 项，含 Core 身份目录 5 项和 ERP 动作目录、权限反射 16 项。Migrations 通过 7 表 21 行逐条摘要比对。|

三次十项目 Release /m:2 均成功。build1 后 pg-new 两项在接收中文 JSON 时失败，改为 ASCII 转义传输后 pg-pdf 多页通过，普通成员读回通过但撤组后模式名不可解析。改为成员核模式、所有者核成员表权限。build2 加强七表、内容登记、序列化和授权探针。pg-final 的撤权探针暴露最终租约变化未映射为 404。build3 仅补文档路径的范围错误映射，pg-hidden 定向复验通过。其余验证复用不受该修正影响的结果。按 coverage.json 的每个用例末次结果核对，共 46 项后端及目录检查通过，零跳过。

browser1 用隔离 Edge、Vite 和实际组件，基于隔离接口序列化样本模拟 HTTP，查询三次、写入一次，选择、生成和刷新证据见 choice.png、preview.png、reload.png。Vite 扫描整站入口时未找到虚拟模拟模块，跳过预打包，实际隔离入口加载并通过回放。未联调生产目录或真实账号。没有运行全量、旧报价和受理长链、生产迁移、部署或 Actions。

乙段首轮复核发现六项必改，本轮修订范围和复验记录见下节，仍待独立复核。上方依赖表中的 WP02-14、14b 已由报价自有暂存及显式清理消费。HoldUsable 仅证明行锁、期限及字节一致，丙段须在同一事务核实原件绑定、已提交事实和授权。丙段仍需 Q17/Q18、正式登记与清理实争、Manifest、真实伙伴用途、ISSUED、签发原编号与历史、下载和 H06。AC-QTN-054、060、061、063、064、066、068、111、112、117、132、152、165、167、168 仍按上表及原合同复验。WP04-11 和经其衔接的 WP04-12 责任不变，整卡和目标均未关闭。

### 页面实测与基线

ui1 为 317 项通过、1 项在重挂更新前读按钮失败，等待 Vue 更新后 ui2 共 324 项通过。沿用一次隔离浏览器成功回放。随后核对身份模块时，发现禁用浏览器存储会在挂载时读取身份失败。ui-storage-red 只选新例，复现 SecurityError。父子组件现就地提示恢复存储并刷新，撤下旧身份界面，保留编号。ui3 的 325 项全过，type3 通过。此次变动只保护存储异常，未重跑隔离浏览器。

收尾时本机 origin/main 为 81d4d775f8c9045cc234af4fa4a7f7f7ec419450。相对指定开工头前移 15 个文件，与本次 36 个文件没有交集。共用的 identity.ts 仅增 Space 冻结恢复处理，identityStamp 和 AUTH_EVENT 定义未改。按指定开工头交本地提交，未合入新主线。合并前仍由总控核最新目标。

### 乙段第一轮返工

本轮从 385ca6d94efc12874f95977d529afd5a206a1922 开始，以普通合并提交 15d7c9475009232d4326b045e3469983284913ff 接合指定 WP09-05 候选。以下证据在 D:/CP6-test-artifacts/WP04-41/br1-20261228T151251Z/。上节的浏览器和初版测试是返工前记录。

|修订和验收|证据及边界|
|---|---|
|工程条件、行小计、合计|pg-red 复现漏印、空条件误受理和多印。pg-green 中 Conditional_seal 两例走真实的报价送审、审批、封存和暂存。隔离工程方提供两条条件或空集，未联调生产工程裁定。解析暂存 PDF 核对每对要求和履行节点，缺项拒绝且无计划。Line_subtotals 基于封存样本构造两行不同单价、不同开关和两种表头状态，在各行区间核对价格与条款，再核合计。普通成员和多页双字体解析也通过。|
|字体接纳|pg-font-red 证实缺字失败仍留下原件。pg-green 的 Font_rotation 验缺字字体未接纳，独立实例并发竞争八个名额、缩小字节上限验证边界及原件复用。未把修改字体尾部产生的库异常算作容量证明。|
|稳定身份及旧版未决|pg-font-red 先证实旧回包没有稳定身份，pg-green 验证直接、代办和无效声明。ui-red 四例失败，ui-green 面板 336 项通过，type-green 通过。组件用隔离存储和模拟 HTTP 回放甲、乙、甲，核撤权、迟返、跨租户、跨环境、代办隔离以及后继草稿和新版的只读查回。未重复浏览器回放或使用实际账号。|
|迁移及身份目录|pg-catalog 通过原生成器输出，目录相对指定候选只增加本卡迁移。pg-green 的身份目录五项和本卡迁移一项通过，零跳过。|
|跨入口原号|pg-red 复现不可读时提前披露冲突，pg-green 进一步发现核对空号会试办回滚，仅返回 404 仍有差异。pg-final 的 Offer_collision 同时覆盖可读冲突、范围不可见、跨环境和撤权。真实后继草稿可查回上一版已登记预览，甲段核对对照同入口的空号响应字节，试办后草稿标签未变。甲段 Revoked_read 和 Commit_loss 两例同时通过。|

最终十项目 Release 构建 0 错误，318 条警告，原有 NU1903 未变。本轮没有包或锁文件改动。pg-green 通过 14 项，唯一失败的跨入口核对由 pg-final 定向复验，另核甲段两项。按每例末次计 17 项通过、零跳过。最终修订限甲段命中预览时的可见性判断及其反例，其他输入未变，复用前次结果。生成目录的专用运行单列，不重复计入。未运行全量、生产迁移、真实登录或 Actions。

## 乙段第二轮返工与丙段签发

乙段增量 9bb8c45ed8520ce5153acb954a8dce6a8e5b417a。D:/CP6-test-artifacts/WP04-41/br2-20261228T162517Z/ 中 pg/results/p001.trx 四项均通过，含同一 PUT 切换占号对照、撤权、制表符条件及行条款解析。面板旧存档两例先失败，修订后 338 项通过，类型检查通过。丙段承接该提交，以下与早期阶段展望不一致时以本节为准。

### 操作和正式原件

在封存版选定模板并生成预览后，核对计划、模板和有效期，点击“签发报价单”。系统沿用同一计划的 PDF。签发不表示客户接受。只读历史按报价版查询，下载重新核验本人资格。遇到断线先点“查回签发结果”。即使连续查空也须保留原编号和原请求，可再次核对，当前版还可按原编号重试。只有服务端确认计划过期已满一分钟，或控制修订已推进、原版已被取代，才可点“再次核对并结束签发请求”。再次核对仍须确认原请求已失效。查回和核对不自动重发。文档暂不可用时重取原文件，不另签、不退回草稿。

- Q17 采用 POST /api/main/v1/quotations/{id}/versions/{versionNo}/issues。原请求含计划号、模板四项、长度和字节摘要。原控制强标签和原编号分头接收。命令含租户、主体、环境、方法、规范路由、前提和正文，以版本化 HMAC 核对，实际头与正文受保护保存。GET /commands/{key} 按原类型返回，POST /issues/check 在对应版本下核对，正常查空走完整路径并回滚。签发、预览、甲段来源写入三类编号互斥。签发还核对独立伙伴原号，只有原件可读才披露冲突。独立伙伴入口与甲段、预览之间尚无双向占号检查。
- Q18 增加 GET /api/main/v1/quotations/{id}/versions/{versionNo}/document。完整页和摘要页均可输入已知版号，点“查询正式文件”后再点“下载正式报价单”。允许查询已封旧版，不依赖原号存档或审计历史。按版查询只返回已有公开视图，无下载凭据。文档读取及下载仅需普通可见性和 document.read，按租户、环境、主体、文档号、报价、摘要和两分钟期限验证受保护的下载凭据。凭据在请求体内传递。历史另核 audit.read。仅公开报价号、版号、文档号、签发时刻、报价要约号、币种、净额、文件长度及文件摘要。内部封存摘要、成本和备注不在对客合同内。预览号和未登记标识不给下载。已签发控制缺登记报 DOCUMENT_NOT_REGISTERED，字节丢失或损坏报 UNAVAILABLE。
- 本次仅支持 zh-CN 模板。标准及附条件报价、工程条件的投产前与确认订单前、税型、就近舍入且中点取偶、分批累计差额和尾差均使用中文。有效期按 UTC 显示到分钟，例如“2026年12月31日 23:59（UTC）”。秒及更小单位直接舍去，不延后到期时间。实际校验仍使用封存的精确时刻。未知模式、节点、税型或语言不签出预览。商业数值和封存正文不变。

### 锁次序与提交

1. 报价外层持一条 PostgreSQL 连接和一个 READ COMMITTED 事务，IAM、租约、当前披露、审批人策略，依次取 offer-command、partner-command 和 offer-business。主体原号锁内先核终态，原件重放仅复核当前读权。核对未命中时，在原号锁内只读当前控制、报价头和本人该版计划的固定期限，不提前获取计划行锁。清理保留原期限。明确终局拒绝前再核权限和租约。范围缺失、停用、环境不符和租约变化时，签发、核对、查回、甲段和普通文档读取统一隐藏为 404，响应禁止缓存。独立伙伴路径不取前者或业务范围，甲乙路径不反取伙伴命令。
2. 来自受理的报价先取 ic-handoff 根及冻结路由，再取租户目录代次、ic-quote-stream、事件及发布控制含空位。外部登记遇已占交接门只尝试，不反向等待。撤销不回取交接根。直接报价跳过该组。伙伴按法人、使用守卫、映射槽、反查、伙伴角色和财务准入，随后运营图、商业、汇率、审批、工程、估算及模板。原有已提交事实与漏锁、反序拒绝仍在首次业务写入前运行。
3. 报价根下重读谱系、认领、控制、模板和最新计划。计划和清理同取租户、计划号的行锁。清理只取到期 STAGED 行，不再取报价根。正式签发验证原预览受保护命令、版本和控制、计划与模板、实际长度和 SHA-256，随后在同事务写伙伴用途与消费原件、ISSUED 控制修订、文件及清单、命令审计、REFERENCED 状态、适用结果目录及 Outbox。重复持根沿用 OwnerAdmissionLocksV1，保存点回退需重取。
4. 完成实际写集读回、来源和权限终检后按同一个数据库时刻核伙伴、映射、财务、工程、报价、模板、暂存和适用发布期限。失败整笔回滚，40001 整笔重试，提交回包丢失按原编号查回。CRM 的 ISSUED 承接同版 DRAFT 的流、序号及前驱摘要，固定净额，税额与含税额均为空。直接报价不产生 H06。

### 回执比较与编号去留

|入口|对照依据|缺字段处理|
|---|---|---|
|原号发出前|已核权租户、环境、本人和代办分槽。持页面锁重读头标签、控制、最新计划、模板、字节摘要、长度、有效期及本机存档。|任一必需字段不完整或存储、页面锁不可用均不发。同步保存 UNKNOWN、sent、原键、原体及控制标签。|
|首次签发、重试、原号查回|当前请求序号和会话、原编号、报价、版本、原控制、完整签发请求，结果须为 ISSUED 和修订 2。文档号与签发时刻为服务端新值，核 UUID 及 UTC 格式。|双方独立核自有属性、正整数、摘要及有效标识。单侧或两侧同时缺任一必需字段均不清号。首发明确回滚须有原编号和 noEffectProven。未明后重试即使本次回滚也不能代替首发结果。|
|核对、结束|查空、冲突、拒绝均核原请求副本及原因。NOT_OBSERVED 不排除迟到首发。只接受 REJECTED 且原因是 QUOTE_ISSUE_SUPERSEDED 或 QUOTE_ISSUE_PLAN_EXPIRED，持页面锁二次核对仍满足才结束。预览最长 15 分钟，过期余量按数据库时刻计算，未满 60 秒不开放。|缺原请求、缺原因的拒绝、撤权、无 no-store、断线或回包不符均保留。仅再次查空才按原号重试。普通 QUOTE_STALE、QUOTE_PREVIEW_EXPIRED、模板改变或冲突都不能结束。|
|按版查询、正式件|按当前会话、序号、报价、版号核公开视图的全部必需字段。切换版号撤下旧结果。下载前再核文档号、签发时间、长度、摘要和短期凭据，收到 PDF 再核实际字节。|不完整、换人、迟返、字节不符均不保存文件。只在内存中使用短期凭据。|
|换稿、换单、版本变化、刷新、切换身份及跨页存档变化|签发只使用不可编辑的准确预览。改选须重新生成，原编号不转给另一份计划。切换对象作废在途请求，旧版只查回和核对结束。|无稳定身份不读取存档，换人撤下原页面。原号继续按主体保留，不能因另一项操作而清除。|

### 整卡验收对照与剩余出口

甲乙段未触及的结果沿用本页对应阶段的用例和证据。丙段使用 D:/CP6-test-artifacts/WP04-41/c-20261228T162517Z/ 下的步骤和 TRX。下表中的新用例位于 QuoteIssuePostgreSqlTests.Issuance.cs，前缀为 WP0441C_。

|AC-QTN|对照与边界|
|---|---|
|060、066、152|Manual_issue、Real_intake 和 Two_operators。直报一份正式件、一份用途、无消息。CRM 为同版连续 DRAFT、ISSUED，保留净额，税和含税为空。两名经办人各用本人预览竞争，只有一个效果。|
|061、063、064、132、168|Estimate_and_engineering 两次独立撤回，Claim_and_source_revocation 的不可见、缺版、缺计划及缺认领，Issue_checks 的模板失效、末次时刻到期、漏登记、字节破坏和 Real_intake 的目录拒绝。整笔回滚，保留原先 DRAFT。伙伴原有来源期限与应用权限另见 pg-partner 的 Source_account_deadline、Race_final_clock 等用例。|
|056、135|Manual_issue 在撤去签发、金额、来源、成本、命令及审计动作后按文档权取原件。预览号与未知号同体隐藏，票据与文档、本人绑定，撤权拒绝，字节损坏报 UNAVAILABLE。Issue_checks 模拟正式件登记被抑制，报 DOCUMENT_NOT_REGISTERED。旧发行文件名不作为新登记。|
|139、140、167|Cleanup_before_issue 双连接按两种先后顺序实跑，到期清理不损正式原件。Issue_checks 以最后数据库时刻测试等于截止点，核跨根强标签。pg-partner 中 Locks_native 验证同连接、隔离级别、缺门、反序、根锁计数和保存点退回。|
|068、111、117、165|Real_intake 加甲段 Real_intake_claim 和 Proof_two_real_seals。真实目录按序查回、重投原字节和验证前驱。缺序探针按消费方要求第三序而权威只有前两序，不能删除或改写已登记原件。|
|054、112|pg-partner 的 Directory_prelocks 按实际交接及发布控制防同事件异体、同版异净额。|
|131、182|甲段 Racing_copies、Commit_loss 和本次复验的 Proof_two_real_seals。认领互斥、原号及同业务封存重放不增消息。签发另以 Manual_issue 覆盖 40001、丢提交确认、同号查回及异体拒绝。|
|138|乙段缺项、分页和字形测试见前文。丙段 Customer_language 与 Manual_issue 解析附条件、标准正式报价和两种履行节点，保留行金额和尾差规则。|

|依赖或责任卡|已消费的合同与剩余事项|
|---|---|
|WP02-03、WP02-10、WP02-13、WP02-13b|当前身份、范围、动作、原始请求、审计及提交后查回。签发与文档披露分开。|
|WP02-14、WP02-14b|报价所有的暂存、原件、受限读取与清理。只前滚 20270102120000_QuoteDocumentIssueV1，按操作原件的直接 ACL 增加正式表读和插入，未授权更新或删除正式件。|
|WP02-22、WP04-13|实际受理、路由、消息原链、目录、同事务登记和投递重试。运输、外部权威、跨仓消费和生产装配未实联。|
|WP04-10、WP04-40|原封版、审批、估算及伙伴用途同提交。直报、受理与含财务依赖查回的普通组要求见下表。仅核对清单和隔离组证据，未替生产角色补权。|
|WP04-11|直接后继。开工条件为在独立伙伴入口首个调用方接入前，先补其与预览、甲段之间的双向占号检查，并覆盖各自先办和后办两种顺序，以及未占号原路径。目前该入口无对外或产品内调用方。本卡不改该入口。复验签发下载，承接客户接受或拒绝、停止、更正、后续控制、SALES_CONFIRM、适用 H06、原接受历史和 F08。|
|WP04-42|由 WP04-11 依赖，负责同一映射关系独立续证。本卡沿用现有十分钟证明，到期拒绝，不自动续期。|
|WP04-12|经 WP04-11 续接转单、数量分配及 H07。签发没有产生客户接受或销售订单。|

### 丙段普通角色权限清单

以下列出 Q17、原号查回和 Q18 在现有 IAM、审批、工程、估算、汇率及商业来源合同之上的用表要求。同一行列出多个对象时，每个对象均需该行标明的能力。各模式需 USAGE。表锁单列，不能按 SELECT 推断已具备 SHARE 或 SHARE ROW EXCLUSIVE。FOR SHARE、FOR UPDATE 和 FOR NO KEY UPDATE 除 SELECT 外还需表中至少一列的 UPDATE 权限，行锁本身不改数据。下列 UPDATE 数据列与行锁所需的列权限分开核对。这里只列能力，不生成 GRANT，也不把隔离夹具的大范围授权当成生产最小授权。

#### 直报签发与空号试办

|对象|读写|锁和执行要求|
|---|---|---|
|cp6_platform_admin_guard_v1.root|SELECT、UPDATE(revision)|共享读门可取 FOR SHARE。范围租约和操作原件触发的 acquire() 实际递增 revision，不能只给行锁权限|
|cp6_authentication_v1.identity_admission_revisions、cp6_scope_authorization_v1.environment|SELECT|沿用身份门|
|cp6_scope_authorization_v1.fences|SELECT|WF_AUTH 行 FOR UPDATE，终检再次核租约|
|cp6_authentication_v1.acquire()、cp6_platform_admin_guard_v1.acquire()、cp6_scope_authorization_v1.writers_ready()|前两者沿调用链更新上述根|各需 EXECUTE，查回、预览、下载也经范围租约|
|cp6_main_owner_v1.operations|SELECT、INSERT|读取报价、来源与命令，登记伙伴消费和签发命令及其审计|
|cp6_quote_v1.bindings、cp6_quote_v1.claims|SELECT|读取已认领来源，签发不新建认领|
|cp6_quote_v1.controls|SELECT、INSERT|按修订追加 ISSUED，不更新原控制|
|cp6_quote_v1.document_plans|SELECT、UPDATE(state)|计划行 FOR UPDATE，核对过期余量只读。清理另需 UPDATE(payload)，签发不改文件字节|
|cp6_quote_v1.issued_documents|SELECT、INSERT|登记并复核原件、清单和字节，不更新|
|public."T_WebBusinessPartner"|SELECT|SHARE 表锁|
|main_bp.scopes|SELECT|FOR SHARE，隔离组以 UPDATE(revision) 支持行锁|
|main_bp.use_writer_scopes|SELECT|FOR SHARE，隔离组以 UPDATE(primary_writer) 支持行锁|
|main_bp.bases、main_bp.base_grants|SELECT|FOR SHARE，隔离组以 UPDATE(base_cd) 支持行锁|
|public."M_Base"|SELECT|据点权限和用途校验均取 FOR SHARE|
|public."M_Staff"|SELECT|按员工标识和行版本复核，不更新|
|main_bp.option_values|SELECT|FOR SHARE，隔离组以 UPDATE(code) 支持行锁|
|main_bp.heads、main_bp.profile_revisions、main_bp.relations|SELECT|伙伴及依赖角色原件在法人门下读取|
|cp6_business_partner_identity_v1.heads、cp6_business_partner_identity_v1.versions|SELECT|各取 SHARE 表锁|
|main_bp.use_receipts|SELECT、INSERT|ROW EXCLUSIVE 表锁，核用途、效果与版本，试办整笔回滚|
|main_bp.lock_use_scope(uuid,text,boolean)、main_bp.use_scope_held(uuid,text,boolean)、main_bp.use_scope_key(uuid,text)、main_bp.use_guards_ready()|无表写入要求|各需 EXECUTE。每次签发取法人共享门，检查持锁和计算锁键，复核写入口覆盖|
|cp6_business_partner_identity_v1.payload(jsonb)|无表写入要求|每次签发及空号试办均需 EXECUTE。核客户及依赖角色当前身份，终检重读|

运营图按 OperationsOwnerV1.Quote.cs 的 LockQuotePartnerGraphAsync 及 OperationsOwnerV1.cs 的 GraphTableNames 展开。以下均在 public。表锁不表示本次要向这些表写入。Q18 普通读取走读图，两组均为 SHARE。本人原号命中在进入新交易的运营图之前返回。

|对象|签发时表锁|
|---|---|
|T_Order、T_OrderDetail、T_OrderProcess、T_OrderMaterial、T_OrderProcessNote、T_WorkOrder、T_WorkOrderProcess、T_WorkOrderMaterial|SHARE ROW EXCLUSIVE|
|T_OutboundOrder、T_OutboundOrderDetail、T_Stock、T_StockTransaction、T_WmsSequence、T_MesSequence、T_ShippingPackage、T_MaterialShortage、T_ProductionResult|SHARE ROW EXCLUSIVE|
|T_InboundOrder、T_InboundOrderDetail、T_InboundReceipt、T_InboundReceiptDetail、T_StockTake、T_StockTakeDetail|SHARE ROW EXCLUSIVE|
|T_DefectRecord、T_QualityInspection、T_QualityInspectionItem、T_QcInspection、T_QcInspectionItem、M_Machine、T_MachineDowntime、T_OeeDaily|SHARE ROW EXCLUSIVE|
|T_WmsRoleScope、T_Location、T_Warehouse、T_OutboundRoutingRule、T_ProductProcess、T_ProductMaterial、T_ProductMaster、M_GenericCode、M_DefectCategory、M_InspectionTemplate|SHARE|

若签发的客户或角色还引用财务资料，BusinessPartnerFinanceReferenceReader.EnlistAsync 另按实际链接核验。public."T_WebBusinessPartner"、public."Fin_BankAccount"、cp6_fin_mfg_v1.ledgers、members、contexts 和 cp6_bp_finance_ref_v1.scopes、links、versions、frontiers、guards 需要 SELECT 及 SHARE 表锁（NOWAIT）。财务身份与适用账本根另读 cp6_business_partner_identity_v1.heads、versions 及 cp6_fin_gl_v1.roots。未引用财务资料时不进入该分支。

旧银行资料另需 `cp6_bp_finance_ref_v1.bank_proof(jsonb,uuid)` 和它调用的 `cp6_bp_finance_ref_v1.bank_material(jsonb)` 的 EXECUTE。客户或依赖角色引用旧银行资料时，前者用现行行与原随机值核对承诺，后者提取约定字段。仅核历史引用摘要时不调用两者。

#### 受理签发的增量

沿用直报签发的报价、伙伴、财务及运营图要求，另核下表。交接根和消息流的事务咨询锁沿用上述函数 EXECUTE。原链分页和运输投递按页首各自角色办理。

|对象|读写|锁和执行要求|
|---|---|---|
|erp_integration.ic_inbox_v1、ic_slot_v1、ic_handoff_v1、ic_request_v1、ic_decision_v1、ic_intake_v1、ic_command_v1、ic_execution_v1|SELECT|受理原件、冻结路由与命令核对|
|main_bp.mapping_slots、main_bp.mapping_reverse_claims、main_bp.mapping_use_guards、main_bp.mapping_authorities|SELECT|各取 FOR SHARE，前两者及使用守卫共同固定当前映射|
|main_bp.mapping_revisions、main_bp.mapping_account_observations、main_bp.mapping_account_identities、main_bp.mapping_owner_decisions、main_bp.mapping_events|SELECT|核版本、账户、决定和原事件，不推进映射|
|erp_integration.ic_generation_v1|SELECT、INSERT、UPDATE|FOR NO KEY UPDATE，含已有代次的冲突更新|
|erp_integration.ic_result_v1、ic_source_publication_v1|SELECT、INSERT|结果与发布原件只追加|
|erp_integration.ic_source_control_v1|SELECT、INSERT|FOR UPDATE，空位先取咨询锁|
|cp6_quote_v1.outbox|SELECT、INSERT|校验同版 DRAFT 前驱，登记 ISSUED|
|cp6_quote_v1.deliveries|INSERT|签发只建待投递行，投递者另需查改租约|

#### 含财务依赖的原号查回

本人原号查回继续核当前身份、范围和披露权。读取 cp6_main_owner_v1.operations、cp6_quote_v1.issued_documents、main_bp.use_receipts、public."T_WebBusinessPartner"、main_bp.heads、main_bp.profile_revisions 均需 SELECT。main_bp.bases、main_bp.base_grants、public."M_Base" 均需 SELECT 和 FOR SHARE，main_bp.scopes 需 SELECT。受理来源还核受理和映射读权。ScopeAsync 先查切换状态，需 main_bp.use_writer_scopes 的 SELECT。已切换时需 main_bp.lock_use_scope(uuid,text,boolean)、main_bp.use_scope_held(uuid,text,boolean)、main_bp.use_scope_key(uuid,text) 各自的 EXECUTE，并对 main_bp.scopes 取 FOR SHARE。查回不登记新用途、不写目录或消息。

|对象|读写|锁和执行要求|
|---|---|---|
|cp6_fin_mfg_v1.ledgers|SELECT|SHARE 表锁 NOWAIT，核账本和法人|
|cp6_fin_mfg_v1.members|SELECT|SHARE 表锁 NOWAIT，核成员资格|
|cp6_fin_mfg_v1.contexts|SELECT|SHARE 表锁 NOWAIT，核上下文及最终期限|

依据为 BpUseParticipant.Quote.cs、BusinessPartnerWorkspaceV1.Use.cs 的 QuoteProfile、ReadQuoteFinance、QuoteDependencies、CurrentUseBaseAsync 和 BusinessPartnerWorkspaceV1.Store.cs 的 BasesAsync、ReadOptions。含财务依赖的查回按历史档案核可读字段与引用摘要，不重新执行签发财务准入。Q18 按版或按文档号读取另走普通读门，只对报价原件、控制和正式文件执行 SELECT，不要求伙伴用途查回或 audit.read。

#### 五条路径的函数、视图和间接调用

部署前逐项核对模式 USAGE、普通函数 EXECUTE 和视图 SELECT。以下应用函数及触发函数除明确标出的 DEFINER 外均为 SECURITY INVOKER，包括省略安全属性的定义。调用者须能执行内层普通函数。已装触发器由数据库自动调用，不向业务组另授触发函数的直接执行权。表中内置函数均属 pg_catalog，沿用内置执行权。

|路径|核对顺序与增量|
|---|---|
|五条路径共用|FormalQuoteOwnerV1 的 OfferRun 或 Run 取得并复验范围租约。ScopeAuthorizationFenceV1.Root 调用 cp6_authentication_v1.acquire() → cp6_platform_admin_guard_v1.acquire()，再查 cp6_scope_authorization_v1.writers_ready()。读 pg_trigger，使用 current_setting(text)、unnest(anyarray)、format(text,VARIADIC "any")、to_regclass(text)。报价原件从 operations 的 audit_json 取字段。|
|直报签发|OfferRun、原号查回和预览经 RequireCommitted，需 SELECT 系统视图 pg_locks、pg_stat_xact_all_tables，调用 pg_current_snapshot()、pg_backend_pid() 和 current_setting(text)。命令原件排除自写用 pg_current_xact_id_if_assigned()。登记与复用锁用 current_setting(text,boolean)、set_config(text,text,boolean)、hashtextextended(text,bigint)、pg_advisory_xact_lock(bigint)。期限用 clock_timestamp()。法人门另用 pg_advisory_xact_lock_shared(bigint)、current_database() 和 pg_database 的 SELECT。身份、据点与守卫还用 to_jsonb(anyelement)、jsonb_build_object(VARIADIC "any")、rtrim(text)、count(*)。|
|受理签发|叠加直报全部要求。交接根、消息流、控制空位复用上述咨询锁和事务设置。HoldDirectory 已传 held=true，不走独立登记者的 pg_try_advisory_xact_lock(bigint)。读取 ic_slot_v1 已存的 candidate_state，不重算其 CASE 生成表达式。代次冲突更新、结果和发布插入不调用额外业务函数。|
|财务依赖查回|DiscloseIssue → PartnerSession 命中历史，复用原号锁、已提交检查、据点和数据库时钟。受理来源按上节核法人门。旧银行证明只在签发准入时另用 jsonb_build_array(VARIADIC "any")、convert_to(text,name)、sha256(bytea)、encode(bytea,text)。|
|预览|DocumentVersion 读 operations、controls，模板由 IQuoteTemplateSourceV1 提供。document_plans 需 SELECT、INSERT 和 FOR UPDATE 的列权限。绘制前后复用原号锁、报价根锁、已提交检查和时钟。异入口占号若命中签发或甲段原件，按 DiscloseIssue 或 DiscloseOffer 追加对应查回权限。正常暂存不登记用途或消息。|
|下载|VersionDocument、Document 和 Download 走 Run 的普通读图与共用范围门。按版查缺时还查 controls。签票和取件终检用 clock_timestamp()，读取 issued_documents 的清单和字节，不读暂存、不走伙伴签发门。|

签发复核已批准原件时，ApprovalDecisionSourceV2.Read 读 cp6_approval_decision_v2.decisions 和 cp6_approval_intake_v2.submissions。按调用顺序核 EXECUTE，依次为 cp6_approval_decision_v2.ready()、cp6_approval_decision_v2.ready_before_recovery()、cp6_approval_tasks_v2.ready()、cp6_approval_start_v2.ready()、cp6_approval_start_v2.ready_before_subflows()、cp6_approval_intake_v2.ready()、cp6_approval_binding_v2.ready()、cp6_workflow_authoring_v2.activation_ready()、cp6_workflow_authoring_v2.publication_ready()、cp6_workflow_authoring_v2.ready()。覆盖检查还用 to_regprocedure(text)。此处不查审批任务视图 cp6_approval_runtime_v2.instances。涉及汇率准入时，FxPublicationOwnerV1.OpenAdmissionFrame 另核 cp6_fin_fx_v1.gate(uuid) 和 SECURITY DEFINER 的 cp6_fin_fx_v1.pin_context(uuid,uuid,uuid,uuid) 的 EXECUTE。已提交汇率历史另用 mod(numeric,numeric)、pg_snapshot_xmax(pg_snapshot)、pg_xact_status(xid8)。

|写入或检查|数据库间接路径|
|---|---|
|operations 插入|默认时间用 clock_timestamp()。authority_gate 触发 cp6_authentication_v1.before_change() 并进入上述两层 acquire()。提交时三个延迟约束触发函数为 cp6_location_rule_review_control_v1.command_complete()、cp6_controlled_document_v1.availability_complete()、cp6_requirement_impact_v1.complete()。按 Owner 分流，最后一个先用 convert_from(bytea,name) 解析结果。无需给报价组开放其他 Owner 的私表。|
|用途、暂存和正式件|main_bp.use_receipts 的 history_sequence 是数据库自增标识，非业务生成函数。指纹、原件、文件约束用 octet_length(bytea)、jsonb_typeof(jsonb)。deliveries.due_at 默认用 clock_timestamp()。外键由 PostgreSQL 内部 RI_FKey_check_ins()、RI_FKey_check_upd() 按操作检查，涵盖档案、封存、控制、前一计划、正式件关联计划、发件箱与受理决定。|
|只核对触发器|pg_trigger、pg_database 是系统目录。守卫核对 main_bp.guard_use_business_partner()、main_bp.guard_use_scope_catalogue()、main_bp.guard_existing_root()、main_bp.protect_history()、cp6_business_partner_identity_v1.record_change()、cp6_business_partner_identity_v1.immutable()、cp6_bp_finance_ref_v1.record_legacy()、cp6_bp_finance_ref_v1.immutable() 的登记或启用状态。读取或加锁不触发这些写保护。结果及发布表的 erp_integration.ic_immutable_v1()、erp_integration.ic_preserve_original_v1() 只拦更新或删除。|

**部署放行条件**：按清单建立最小权限组，用仅继承该组权限的普通成员在隔离库实跑一次直报签发，确认提交后能按原号查回、下载原件且无 H06，再放行。既有隔离组曾整模式授予函数执行权，不能替代这次验证。本轮未授权、未实跑。

### 丙段验证记录

- ui-red 复现缺少签发入口。pg-red 两例分别缺签发迁移和附条件中文。pg-green 中迁移、身份目录及对客文字均通过，另有 3 项权限门禁与 1 项目录用例失败。按动词和路由登记五个权限预期并核动作种子，没有增加豁免。原缺序注入被 IC_ORIGINAL_IMMUTABLE 拒绝，改用真实两序面对第三序下界。pg-gates 的四项权限及一项目录复验均通过。pg-partner 的 15 项伙伴参加者和 3 项甲段消息回归全部通过。
- 首次类型检查发现组件测试用 get 后再调用 exists，改用 find。ui-final 面板 374 项和 type-final 均通过。服务端原样序列化签发结果用于逐字段核对。丙段首次隔离 Edge 回放使用真实签发样本和 PDF，模拟 HTTP 及断线，1 次签发、1 次查回、1 次下载，42,455 字节逐字节相同，无页面错误。Vite 开始预扫描时未能按物理路径加载两个模拟模块，实际回放按需加载完成，见 browser.log 第 2–31 行。
- 旧伙伴独立原号命中时也须完整核实原版、来源、伙伴和用途读权，再按冲突处理。核对接口返回 CONFLICT，写入口不把已占用编号当作查空后拒绝。对应 Partner_only_key_requires_original_read_before_conflict。未改独立伙伴操作、旧报价 DTO 或删除相关权限门禁。
- 按影响验证，不重复运行未触及的甲乙段、旧发行和全量。未用真实账户、真实来源或生产库，没有部署、发包、跨仓推送或 Actions。外部商业、组织、账户证明、模板、冻结路由、受理签发机构及运输按前述隔离边界模拟。未验证生产接线，未登记完成或关闭整卡。

### 丙段第三轮增量验证

证据目录为 D:/CP6-test-artifacts/WP04-41/c3-20261228T183823Z/。以下只列本轮变化。

- 面板新增及改写的 9 例在旧实现上失败。首发迟到用例补齐重挂等待后，面板共 382 项通过，类型检查通过。新例覆盖两次查空、再次核对改答、确定过期、刷新清号、后继草稿和新版、摘要读者、旧版迟返与撤权。
- 隔离 Edge 只回放一次签发成功、清号、刷新、按版查询并再次取件。复用 C2 隔离签发样本，HTTP 和身份为模拟。签发、按版查询、下载各一次，42,770 字节与原件一致，本地和会话存储均为空，无页面错误。见 browser.mjs、browser.log。
- 十项目 Release 构建一次通过。pg/results/p001.trx 的 4 项权限路由和种子门禁全部通过，新增 GET 按动词和模板限定 document.read，未增加豁免。p002.trx 中 Only_terminal_check 通过，两次试办回滚、过期 59 秒与 60 秒边界、后继草稿均已核对。
- 首次隔离库另两例失败。Version_document 的类型化公开对象一致，二次序列化转义时间偏移符号导致字节比较失败，改为比较完整 JSON 值。Disabled_restored 首次以事务内写入模拟租约变化，得到 409，改为只替换首次租约快照的行版本，由终检读真实行。未改隐藏答复的逐字节断言。首次失败不计通过。

### C4 接合复验与后续项

复用 `D:/CP6-test-artifacts/WP04-41/c4-20261228T190343Z/`。十项目 Release 构建 0 错误、318 警告。目录再生单独通过。隔离 PostgreSQL 的 pg/results/p001.trx 目录 5/5、p002.trx 迁移 2/2、p003.trx 3/3，其中 Version_document、Disabled_restored 修正后均通过，另含 WP09-05 接合冒烟。合计 10/10，无跳过。C5 仅核文档。

- 预览刚过期的头 60 秒还不能结束原号，由 WP04-11 顺带把页面提示改为“请稍后再次核对”。
- 保存时选源凭据恰好过期，空号在提交前终检返回 412，隐藏占号在登记前已返回 404。两者均不写入，差异只涉及本人用过的编号，留待后续统一。
