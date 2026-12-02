# WP05-33　REL 预约额度与原执行意图准入

Main 线 DEV-1，CP6-EXEC，L 卡，目标 PLM-REL-01。开工基线为 d62e9c1ee9cceca32d4be3a09c6d04d4160aab4a。直接前置 S01-02、S02-00、WP02-10、WP02-13、WP05-32、WP08-17 均为 DONE。递归计 64 项，含 WP02-05b、09b、13b、14b、16b。DEV-2 使用 Main:fin-fx-owner，本卡独占 Main:engineering-release。

## 实现前固定的不变量

1. 一份预约绑定 MES 原执行键、原字节摘要及固定根、REL 签署原件的身份／版／摘要、准确技术与 Site 和允许的制造用途。按服务端环境、租户和当前主体读取。CP22 PREPARE 没有 MES 原身份与签署原件，不能据此产生预约。
2. 每个限制以授权谱系、profile、对象范围、工序发生、边界及单位定位。现场签认主体和观测原件须可核实。按 MES 原半开区间取得主限制的最大暴露量，附加限制逐个声明最大暴露，不按主限制换算。计件和操作数为整数，数量按准确十进制。相同制造根的多个输出不产生额外份额。
3. 每个原根仅一份预约，按原字节比较，同体返回原结果，异体冲突。每项初始 Q=P，C=R=0；同谱系 C+P 之和不超过签署上限。任一限制不足则整笔回滚。换键也须重新供给真实 MES 原件并竞争同一额度。
4. 根事务先取得 WP02 租户与身份租约，再进入 MES，复用 WP05-32 控制同一委托的锁和 WP05-12 准确基线来源围栏。准入在持锁事务内核对 PENDING、原预约、未封闭、当前签署、窗口、范围和现场资格。序列化失败由事务根整笔重试；耗尽返回 503 TECHNICAL_RETRY。
5. 原键查询分别呈现 MES 头、REL 预约及 REL 封闭状态。封闭必须匹配已见的原根与预约版本；封闭原键阻止迟到准入并保留所有未结份额。Claim、执行或提交未知时按原键恢复。结清须由后续 Owner 取得完整证明。
6. 每次查询、登记、封闭及进程内参加均复核当前主体、租户、环境、数据范围、动作、字段与来源。新写需专门预约动作。历史重读不重新占额。操作输入、回执、份额及审计在同一 PostgreSQL 事务内提交。
7. 页面使用服务端要求的全部读权，身份或权限版本变化清空显示和在途响应。登记及封闭在浏览器锁内复核可写性后保存原键，页面恢复自动查询并在前置读取失败时退避。确定拒绝仅清匹配的原键，提交结果未知保留原键。
8. 前滚逐对象授予业务登录最小权限，PUBLIC 无权限。以仅有来源读权的登录核对迁移前后原件、两种新写及最终参加。运行时复用已交付的事务围栏，其余锁与写集局限本卡。

MES 原件只携一项准确区间。额外限制的最大暴露量、授权版与计量签认人由 REL 在独立成功的「固定请求」命令中保存原字节。固定请求的额度效果为零。占额命令必须匹配这份原件，拒绝或回滚占额后也不能用同一键调小附加请求量。原键查询同时返回可恢复的固定请求。封闭比较读取时的固定请求摘要和预约版本。

## 原范围与验收出口

本卡交付三类独立计量的预约、持久原结果和封闭状态、页面及同事务最终参加者。正验覆盖同键同体唯一、并发上限、多输出按准确制造根计一次。反验覆盖异体冲突、缺单位／基准／计量 Owner 拒绝、Claim 未知保留份额、CP22 PREPARE 零预约。WP08-03 承接真实建单与回绑，WP05-30 承接 DEV Claim，WP05-35 承接实际计量与安全结清，WP08-18 承接联合准入，WP05-42 承接正式用途专业后验。

## 合同、实现与出口

WP05-32（#1360）的 UseAuthorization 版本、用途、现场、技术范围、逐项现场签认、条件与时间窗仍由许可 Owner 裁决。沿用原 `Check` 的决定逻辑，在新参加者收到的同一连接与事务中执行。WP08-17（#1359）的 `ReadOriginalAsync`、`HoldPendingAsync` 直接消费准确 MES 身份、固定预留根和不可变载荷。WP08-17 继续独占意图、重叠区间和 MES 头；WP05-33 只写 REL 日志与份额。

| 出口 | 当前授权与决定 | 原命令或 CAS |
|---|---|---|
| GET `/api/release-reservations/owner-v1/original` | REL 查询、字段、申请人范围，MES 查询、数据范围及工程／Site 等原件的全部读权。读取服务器当前环境和租户。 | MES 执行键、预留根、原请求摘要必须同时匹配。返回固定请求、预约、REL 封闭、MES 头和当前许可。 |
| POST `check` | 新请求须为原发起主体，具备 MES 新增与 REL 预约／字段写权，通过当前许可、基线、计量与现场资格。 | 严格解析原字节，检查可写性与计量基准，返回原字节摘要。此时尚未固定请求或占用份额。 |
| POST `bind` | 新写沿用预检决定。在租户围栏内取得本卡原根锁、MES 原意图锁、原委托控制锁和来源围栏。 | 单独成功的命令先保存全部请求字节。任何余额判断均发生于固定之后。原主体用同体回放可查询既有结果，异体冲突。 |
| POST `reserve` | 原主体再次核对 MES PENDING、REL 签署、窗口、准确技术、计量 Owner、各项当前许可与来源。 | 固定字节必须完全相同。每项按授权 ID、计量基准和租户／环境累计，数值用 PostgreSQL `numeric`。日志与所有初始份额同事务；任一项不足整笔回滚。历史重放走当前读权，返回已有版本。 |
| POST `close` | 原主体、REL 预约动作与字段写权、MES 和 REL 当前可读来源。允许对已控制的许可封闭后续准入。 | 比较准确 MES 原身份、已见固定请求摘要、已见预约引用及版本。封闭留存原请求、回执和未结数量，重复封闭按原状态返回。 |
| `HoldForAdmissionAsync` 和 `ConfirmAsync` | 必须使用调用方真实 `CP6Context` 与租约。先以 MES 原主体锁住 PENDING，再参加同一委托的许可控制，在调用方最终决定点重验权限和窗口。 | 匹配原意图、预约版本、字节摘要和当前许可，拒绝已封闭预约。事务归调用方，底层 40001 须由调用方整笔重试。 |
| 工程基线页的“执行预约” | 按服务端返回的全部 REL 与 MES 来源读权显隐，原执行主体、站点环境、租户均核对。身份／权限变化清空在途结果。 | 在浏览器锁内重取可写性，再按作用域保存动作与原执行键。失联后自动按原键回读并退避。已固定的请求按服务器保存的原字符串继续，确定性拒绝只清本次记录。 |

POST 均受现有 CSRF 防护，页面与接口原件使用禁止缓存策略。HTTP 不暴露进程内最终参加者。来源合同保留其读权限与回放语义，真实 WO、DEV Claim、消费计量与结清分别交 WP08-03、WP05-30、WP05-35，联合生产决定交 WP08-18。

前向迁移 `20261201130000_ReleaseReservations` 新增 REL 自有持久份额、按计量谱系的额度索引及不可变约束。份额以日志外键关联本次原结果。授权检查既有业务角色对所需来源列、日志及既有 MES 锁函数的权限。新表逐对象授予 SELECT 或 INSERT，PUBLIC 已收回。应用能力 `plm-release-use:reserve` 出现在既有菜单中，角色须有显式动作授权。应用身份及数据库登录分别核验。共享改动为既有许可检查抽取同事务入口、Program 增加两个 scoped 注册、基线页接入预约区。MES 迁移回归显式前滚到它原先断言的 0700，继续逐项验证该版本；本卡另验 0700 → 1300。

## 原 AC 及两份上游交付

工程、ITER、VER 原工作簿分别解析了 38、37、41 个工作表。工程工作簿 SHA-256 为 `2b437f06188f83b105cd293a8c1c5fb92ffec2c0977529b9b240d8069509ba10`。工程 OA 目录中 PLM-REL-01 对应 122 条，另有 29 个修订、CP22 和证据细项。以下逐行保留原场景和剩余出口。独立旧 REL 的 48 项工作簿仍待取得，建议 Main 在未完成的 WP05-41 下补充原册核回卡；不得以当前 REL 主册代填原断言。

| 上游点名的出口 | 本卡实际覆盖与下一接手方 |
|---|---|
| AC-ENG-REV-01-022、TC-ENG-REV-01-043 | 原 MES 身份与签署引用载入本次试制预约，回执保留现场、冻结基线、技术摘要、签认、单位、范围及份额。真实 WO 对原执行回执的回绑仍由 WP08-03 完成。 |
| TC-ENG-REV-01-044 | 在预约合同上改变 Site、用途、技术基线／摘要时拒绝。本卡核对签署文件和真实 MES 原件。MES 建立后的准确原执行回执由 WP08-03 验收。 |
| WO-AC-008、AC-PLM-LR03-013 | 已取得的 REL 原件、未知回执恢复与未结份额可查。DEV Claim 未知的真实来源由 WP05-30 接入，WAITING 和联合建立由 WP08-03、WP08-18 联验。 |
| CP22-13 | 缺少真实 MES 固定根的 PREPARE 无占额效果。本卡只出具 REL 原件；正式 post-root 消费与五方接收交 WP08-03、WP08-18，专业后验交 WP05-42。 |

## 原目录 122 条断言

| 原编号 | 原场景及来源行 | 观察、未覆盖原因与接续 |
|---|---|---|
| AC-PLM-FB01-001 | 计划已建但无试制许可（67） | 未完成。须由 VER 实际建计划并查询 H42 两段状态。接续 WP05-22、WP05-23、WP08-03。 |
| AC-PLM-FB01-002 | 变化通知不是复用决定（79） | 未完成。缺变化后逐项复用评估及 H53 结果。接续 WP05-24、WP05-42。 |
| AC-PLM-FB01-003 | 正常各段独立交接（91） | 未完成。缺 H42／43／44／46 从原工单到验证结果的联验。接续 WP05-23、WP08-03。 |
| AC-PLM-FB01-013 | 新规则不改旧Baseline（351） | 未完成。缺 CFG C2 发布后新活动独立解析。接续 WP05-39、WP05-42。 |
| AC-PLM-FB01-014 | MATCH无REL许可（363） | 未完成。缺准确许可时 REL 拒绝新用。CFG MATCH 与许可缺项同屏及实际建单拒绝仍待联验。接续 WP08-03。 |
| AC-PLM-FB01-015 | 历史采用与当前受阻并存（375） | 未完成。缺历史真实采用与新活动并列的目标工作台。接续 WP05-36。 |
| AC-PLM-FB01-016 | 获准试制产生最终证据（422） | 未完成。本卡签发限定试制，取样、强度评价和正式生产资格须接续。接续 WP05-23、WP05-24、WP05-42。 |
| AC-PLM-FB01-017 | 强制前置不能后移（434） | 未完成。REL 采用当前签署及 RequiredFenced，材料和质量原件的完整交接仍待正式用途验收。接续 WP05-42。 |
| AC-PLM-FB01-018 | 试制失败不污染历史（446） | 未完成。缺试制失败实绩、实际结算及生产裁决。接续 WP05-24、WP05-35、WP05-42。 |
| AC-PLM-FB01-019 | 事后让步不倒签（493） | 未完成。缺事后让步、原违规时间及 WMS 实物发运回执。接续 WP05-31、WP05-36。 |
| AC-PLM-FB01-020 | 样品交付缺客户条件（505） | 未完成。尚缺客户同意与出库门。接续 WP05-36、WP05-42。 |
| AC-PLM-FB01-021 | 普通库存发运不再造制造（517） | 未完成。须由实际库存和发运 Owner 办理原出库。接续 WP05-36。 |
| AC-PLM-FB01-022 | ECO使用已出具结果（564） | 未完成。缺 QMS 原结论及 ECO 独立关闭。接续 WP05-28、WP05-38。 |
| AC-PLM-FB01-023 | 无暴露不能证明改善（576） | 未完成。缺实际暴露群体及效果观察裁决。接续 WP05-37、WP05-38。 |
| AC-PLM-FB01-024 | 失败活动正常终结（588） | 未完成。缺迭代失败分支和外部义务终结。接续 WP05-21、WP05-38。 |
| AC-PLM-FB01-025 | 采购成品的有据例外（635） | 采购成品按已批准策略保留技术不适用依据的部分复用 WP05-11，并由本轮工程来源回归核对。整条未完成，同一采购成品后续活动的独立用途决定未联验。正式用途接续 WP05-42。建议新补充卡「Main 采购成品后续非制造活动联验」，暂挂 WP05-42，补充卡立卡后改挂。 |
| AC-PLM-FB01-026 | 自制工艺缺失不是例外（647） | 未完成。自制缺工艺的来源检查已覆盖。尚缺对该缺项勾选不适用后实际请求冻结、返回责任与确认无新工艺的同一场景。建议新补充卡「Main 自制缺工艺冻结拒绝联验」，暂挂 WP05-21，与大原件出口分别追踪，补充卡立卡后改挂。 |
| AC-PLM-FB01-027 | 工具规格与实例分开（659） | 未完成。缺双工序完整送审及实物工具现场资格。建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，补充卡立卡后改挂。实物工具资格和正式后验分别接续 WP10-36、WP05-42。 |
| AC-PLM-FB02-001 | 100kg中80真实加工（291） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-002 | 领料并不等于投入（303） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-003 | 同运行内部回流不双计（315） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-004 | 面积不能直接换长度（327） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-005 | 表计复位不制造负量（339） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-006 | 不确定量不多放额度（351） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-007 | 6次里2次失败仍消费6（416） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-008 | 按钮重试不重复实际（428） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-009 | 未启动的拒绝操作（440） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-010 | 多腔一次与四件（452） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-011 | 计件已得但操作额度不足（464） | 未完成。本卡验证任一限制不足整笔回滚，操作发生与计件分别保留。已得份额的实际结清及原场景后续处理仍缺。接续 WP05-35。 |
| AC-PLM-FB02-012 | 换计量配置不清历史（476） | 未完成。缺实际计量、预约或逐限制结清原件；须用原场景的数量与事件联验。接续 WP05-35。 |
| AC-PLM-FB02-013 | 少量销售补货仍可为生产（541） | 未完成。须按真实订单供给目的核正式用途与小数量无关。接续 WP05-42、WP08-18。 |
| AC-PLM-FB02-014 | PILOT不能遮掩缺设计证据（553） | 未完成。本卡验证缺设计依据的 PILOT 拒签，真实 VER 设计证据和产线启动待联验。接续 WP05-24、WP05-42。 |
| AC-PLM-FB02-015 | 生产许可不授权试验更改（565） | 未完成。尚无已获当前正式生产许可的完整后验场景。接续 WP05-42、WP08-18。 |
| AC-PLM-FB02-016 | 非实物分析不造许可（577） | 未完成。需 VER 实际建立无实物分析工作。接续 WP05-22、WP05-23。 |
| AC-PLM-FB02-017 | 多目标同一次试制不双计（589） | 未完成。本卡按一个制造根和独立限制计一次。两个 VER 目标及一次真实消费仍待联验。接续 WP05-23、WP05-35。 |
| AC-PLM-FB02-018 | 旧Engineering字样未明（601） | 未完成。需旧自由文本来源及明确人工映射。接续 WP05-34、WP05-42。 |
| AC-PLM-FB02-019 | TRIAL样件拟售出（666） | 未完成。缺客户约定、样件及销售交付门。接续 WP05-36、WP05-42。 |
| AC-PLM-FB02-020 | 合法后续使用不再制造（678） | 未完成。缺既有实物、后续决定与真实出库。接续 WP05-36、WP05-42。 |
| AC-PLM-FB02-021 | 服务备件新制与现货（690） | 未完成。实际新制造与现货发运两条业务链仍待目标采用与工单消费。接续 WP05-36、WP08-03。 |
| AC-PLM-FB02-022 | 返工不是补造（702） | 未完成。缺原物件返工与新物件补造的实际份额。接续 WP05-35。 |
| AC-PLM-FB02-023 | 一个批次混入新物件（714） | 未完成。缺批次新增两件的实物谱系。接续 WP05-35。 |
| AC-PLM-FB02-024 | 通知更正不改用途（726） | 未完成。须联验 ECN 标题更正和真实供给呈现。接续 WP05-27、WP05-36。 |
| AC-PLM-FB02-043 | v2草案不自动停所有v1（1166） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-044 | 新版准则不能复制旧PASS（1178） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-045 | 新证据不必新Plan（1190） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-046 | 旧执行键不能改挂（1202） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-047 | 关键原证据撤回（1214） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-048 | 旧样件有限复用（1226） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-049 | 缺必需试验不能条件确认（1291） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-050 | 明确限定已证明环境（1303） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-051 | 缩范围不能删失败要求（1315） | 未完成。需 VER 对准确计划、证据或判据作原场景所述的逐项专业决定。接续 WP05-22、WP05-24、WP05-42。 |
| AC-PLM-FB02-052 | 工具实例前置可以独立（1327） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-42、WP10-36。 |
| AC-PLM-FB02-053 | 原试验仪器有效性不能后置（1339） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-24、WP05-42。 |
| AC-PLM-FB02-054 | 监测不能替必需观察（1351） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-24、WP05-42。 |
| AC-PLM-FB02-055 | 消费者不认识条件（1418） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-24、WP05-42。 |
| AC-PLM-FB02-056 | 一次校验不代表全部实例（1430） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-42、WP10-36。 |
| AC-PLM-FB02-057 | 条件完成不覆写确认（1442） | 未完成。缺相应专业条件原件、消费者执行能力及原条件的履行记录。接续 WP05-24、WP05-42。 |
| AC-PLM-FB02-058 | 限定DEV试制不循环（1454） | 未完成。缺原 DEV 有界决定、真实暴露和执行中的条件复核。接续 WP05-30、WP05-31、WP05-42、WP08-18。 |
| AC-PLM-FB02-059 | DEV硬前置不可后置（1466） | 未完成。缺原 DEV 有界决定、真实暴露和执行中的条件复核。接续 WP05-30、WP05-31、WP05-42、WP08-18。 |
| AC-PLM-FB02-060 | 观察触发后有旧在制（1478） | 未完成。缺原 DEV 有界决定、真实暴露和执行中的条件复核。接续 WP05-30、WP05-31、WP05-42、WP08-18。 |
| AC-PLM-LR03-001 | 只有ACK（244） | 未完成。已取得准确 MES 原键，保留预约未结。原场景所需的工单建立／迟到回执、实际投产和可停止性由执行及计量 Owner 提供。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-002 | 真实建单但未投产（256） | 未完成。已取得准确 MES 原键，保留预约未结。原场景所需的工单建立／迟到回执、实际投产和可停止性由执行及计量 Owner 提供。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-003 | 普通草稿工单不冒授权执行（268） | 未完成。已取得准确 MES 原键，保留预约未结。原场景所需的工单建立／迟到回执、实际投产和可停止性由执行及计量 Owner 提供。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-004 | 投产回执先于建单回执（280） | 未完成。已取得准确 MES 原键，保留预约未结。原场景所需的工单建立／迟到回执、实际投产和可停止性由执行及计量 Owner 提供。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-005 | 投产与可停止性不同（292） | 未完成。已取得准确 MES 原键，保留预约未结。原场景所需的工单建立／迟到回执、实际投产和可停止性由执行及计量 Owner 提供。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-006 | 6投入只有4良品（347） | 未完成。缺原数量基准下的真实投产、补造或开工事实。接续 WP05-35。 |
| AC-PLM-LR03-007 | 6预约只开工4（359） | 未完成。缺原数量基准下的真实投产、补造或开工事实。接续 WP05-35。 |
| AC-PLM-LR03-008 | 整批投入不是逐个良品计量（371） | 未完成。缺原数量基准下的真实投产、补造或开工事实。接续 WP05-35。 |
| AC-PLM-LR03-009 | 同单位返工与新替补（383） | 未完成。缺原数量基准下的真实投产、补造或开工事实。接续 WP05-35。 |
| AC-PLM-LR03-010 | kg量不能套计件（395） | 未完成。缺原数量基准下的真实投产、补造或开工事实。接续 WP05-35。 |
| AC-PLM-LR03-011 | 建单响应遗失（450） | 未完成。原 MES 意图与 REL 预约已能失联回读。原 WO-1 建立及全部 Claim 的独立回执仍待联验。接续 WP08-03、WP05-30、WP08-18。 |
| AC-PLM-LR03-012 | 原6改8（462） | 未完成。本卡覆盖同键改量冲突与原预约保留。原 6 改 8 的后继新量批准及真实工单回执由执行方联验。接续 WP08-03、WP08-18。 |
| AC-PLM-LR03-013 | 预约成功Claim未知（474） | 未完成。已占 REL 份额在等待、失联和封闭后保留。原 DEV Claim 的查询和联合建立决定仍待消费。接续 WP05-30、WP08-18。 |
| AC-PLM-LR03-014 | 撤销后重放成功查询（486） | 未完成。暂停后回放原预约可见，当前 REL 参加重新拒绝。原历史工单及禁止新开工由 MES 验收。接续 WP08-03、WP08-18。 |
| AC-PLM-LR03-015 | 取消后真要重做（498） | 未完成。已封闭的原预约保留，其他键仍受同谱系上限约束。实际取消后的后继意图、结清证明及业务重做仍待联验。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-016 | 建单6只开工3后到期（553） | 未完成。REL 的最终参加与控制串行，历史占用保留。本行所需实际建单、已开工与未开工份额及其控制后果仍缺。接续 WP08-03、WP08-18、WP05-35。 |
| AC-PLM-LR03-017 | 停止先于最后准入（565） | 未完成。本卡用例核对控制先于 REL 最终参加时的拒绝。实际工单未建的完整证明和安全释放仍待联验。接续 WP08-03、WP05-35、WP08-18。 |
| AC-PLM-LR03-018 | 建立先于停止不等已制造（577） | 未完成。REL 的最终参加与控制串行，历史占用保留。本行所需实际建单、已开工与未开工份额及其控制后果仍缺。接续 WP08-03、WP08-18、WP05-35。 |
| AC-PLM-LR03-019 | 工序中不能瞬时停止（589） | 未完成。REL 的最终参加与控制串行，历史占用保留。本行所需实际建单、已开工与未开工份额及其控制后果仍缺。接续 WP08-03、WP08-18、WP05-35。 |
| AC-PLM-LR03-020 | 先后未知且有迟到事实（601） | 未完成。REL 的最终参加与控制串行，历史占用保留。本行所需实际建单、已开工与未开工份额及其控制后果仍缺。接续 WP08-03、WP08-18、WP05-35。 |
| AC-PLM-LR03-021 | 正常6最终只投产4（656） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP05-35。 |
| AC-PLM-LR03-022 | 累计2后4（668） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP05-35。 |
| AC-PLM-LR03-023 | 父累计与子明细（680） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP05-35。 |
| AC-PLM-LR03-024 | 库存入库失败（692） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP05-35。 |
| AC-PLM-LR03-025 | 余额可用不等许可有效（704） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP05-35。 |
| AC-PLM-LR03-026 | NOT_FOUND但在途（759） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-027 | 确证从未发生（771） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-028 | 部分投产取消（783） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP05-35。 |
| AC-PLM-LR03-029 | 根Cancelled子项未明（795） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-030 | 取消与创建竞争（807） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-031 | 6预约8实际（862） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP05-35。 |
| AC-PLM-LR03-032 | 同键身份内容冲突（874） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP08-03、WP05-35。 |
| AC-PLM-LR03-033 | 在制累计更正4到3（886） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP05-35。 |
| AC-PLM-LR03-034 | 结清后更正（898） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP05-35。 |
| AC-PLM-LR03-035 | 退回不等事件更正（910） | 未完成。预约原件可回读，封闭不返额。原场景所需的消费、更正、子执行或安全终结原件应按该行原断言联验。接续 WP05-35。 |
| AC-PLM-LR03-036 | 切换点旧WO仍未开工（965） | 未完成。缺原场景的目标切换、执行、DEV 暴露或效果观察原件。接续 WP05-36。 |
| AC-PLM-LR03-037 | 正常试制无循环（977） | 未完成。缺原场景的目标切换、执行、DEV 暴露或效果观察原件。接续 WP05-23、WP05-35。 |
| AC-PLM-LR03-038 | REL4与DEV2（989） | 未完成。缺原场景的目标切换、执行、DEV 暴露或效果观察原件。接续 WP05-31、WP05-35。 |
| AC-PLM-LR03-039 | 采用已完成入库未完成（1001） | 未完成。缺原场景的目标切换、执行、DEV 暴露或效果观察原件。接续 WP05-35、WP05-36。 |
| AC-PLM-LR03-040 | 效果观察不能等总Closed（1013） | 未完成。缺原场景的目标切换、执行、DEV 暴露或效果观察原件。接续 WP05-37、WP05-38。 |
| AC-PLM-PG05-X003 | 安全释放20kg与库存未完：两层独立成立（70） | 未完成。缺余量安全终结和独立库存后果。接续 WP05-35、WP05-40。 |
| AC-PLM-PG05-X004 | 根单Closed但子执行未知：未结20不得释放（103） | 未完成。缺根单与全部子执行的终结证明。接续 WP05-35。 |
| AC-PLM-PG05-X008 | 两个租户同号ExecutionKey：不能用他租户回执恢复本租户（229） | 本卡按原 EXEC-001 验证各租户的 REL 预约／MES 原意图、未结份额及他租户原件不可见。用误带的他租户真实 WO 回执走完整恢复链的原场景仍为 NOT_RUN，由 WP08-03 接续。 |
| AC-PLM-PG05-X009 | 确认送审后有关键新事实：不能凭旧Readiness签字（259） | 未完成。缺 VER 送审后新事实与最终专业决定。接续 WP05-24、WP05-42。 |
| AC-PLM-PG05-X011 | 新版Release不继承旧ACK和旧目标全覆盖（322） | 未完成。缺两个发布版及逐目标真实回执。接续 WP05-34、WP05-36。 |
| AC-PLM-PG05-X012 | 多产出B缺报：各账按自己的事件，整组不假关闭（353） | 未完成。缺多输出实际报告、REL 与 DEV 两账及质量后果。接续 WP05-31、WP05-35、WP05-36。 |
| AC-PLM-LR02-017 | 一发布多目标分许可（162） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-018 | 同版补发不新造发布（173） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-019 | 内容变化需后继（184） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-020 | 试制发布不等终验（195） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-021 | 全部ECN已读但无接受（246） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-27、WP05-36。 |
| AC-PLM-LR02-022 | 接受后缺工艺（257） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-023 | 就绪后许可撤销（268） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-024 | 不匹配许可不可拼（279） | 未完成。REL 新用门拒绝两许可拼接；发布目标 READY 的范围缺口仍须联验。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-025 | A采用B拒绝（330） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-026 | 应用回执先到（341） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-027 | 实际用了错误基线（352） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-028 | 工单采用不是完工（363） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-029 | 新版新增义务（414） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-030 | 移除未知目标（425） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-031 | 授权自然到期（436） | 未完成。REL 当前门及到期事件单独验证，尚缺既有接收、READY 与阶段影响。接续 WP05-34、WP05-36。 |
| AC-PLM-LR02-032 | 仅撤回ECN（447） | 未完成。缺准确技术发布版、相关 Target 原义务及对应阶段回执。接续 WP05-27、WP05-36。 |

## 修订验收、细项与补充材料

| 原编号 | 原场景及来源行 | 观察、未覆盖原因与接续 |
|---|---|---|
| DR-PE-HANDOFF-NAMESPACE::PE-HANDOFF-NAMESPACE-POS | 准确来源解析到相应规范合同 | 未完成。需按采购和工程各自来源、合同和版本走真实接收；建议新补充卡「Main 跨域 H31／H41 命名空间联验」，工程使用接续 WP08-03。 |
| DR-PE-HANDOFF-NAMESPACE::PE-HANDOFF-NAMESPACE-NEG | 孤立H31/H41不得跨文档拼接 | 未完成。需按采购和工程各自来源、合同和版本走真实接收；建议新补充卡「Main 跨域 H31／H41 命名空间联验」，工程使用接续 WP08-03。 |
| DR-PE-ENG-MULTI-OUTPUT-MANIFEST::PE-ENG-MULTI-OUTPUT-MANIFEST-POS | 相同产品两个生成工序保两Occurrence，输入/操作/配置及双digest完整 | 未完成。本卡使用已有冻结绑定；该原冻结／多输出原场景接续建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，发布消费接续 WP05-34。 |
| DR-PE-ENG-MULTI-OUTPUT-MANIFEST::PE-ENG-MULTI-OUTPUT-MANIFEST-NEG | 缺输入/操作/配置、旧消费者只读PRODUCT或修改历史Baseline拒绝 | 未完成。本卡使用已有冻结绑定；该原冻结／多输出原场景接续建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，发布消费接续 WP05-34。 |
| DR-PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME::PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-POS | 精确role15子合同范围可进入后续编码清单 | 未完成。CP22 role15 的技术设计与生产采用分开；真实五方、PREPARE／CHECK／SNAPSHOT／CREATE 。接续 WP05-42、WP08-03、WP08-18。 |
| DR-PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME::PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-NEG | 不得宣称18角色或运行已采用 | 未完成。CP22 role15 的技术设计与生产采用分开；真实五方、PREPARE／CHECK／SNAPSHOT／CREATE 。接续 WP05-42、WP08-03、WP08-18。 |
| ENG-MULTI | 相同产品的两个发生位置 | 未完成。本卡使用已有冻结绑定；该原冻结／多输出原场景接续建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，发布消费接续 WP05-34。 |
| ENG-ORPHAN | 输出引用缺失工序或输入 | 未完成。本卡使用已有冻结绑定；该原冻结／多输出原场景接续建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，发布消费接续 WP05-34。 |
| ENG-OLD-BASELINE | 对旧基线后补关系 | 未完成。本卡使用已有冻结绑定；该原冻结／多输出原场景接续建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21，发布消费接续 WP05-34。 |
| ENG-UNKNOWN-COMMIT | 原冻结响应丢失 | 冻结组复核 WP05-12 原命令恢复与后继关系，结果见冻结组 TRX。 |
| WP05-01-REVIEW/CP22-01 | CP22 registry与真实前驱链 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-02 | 前置capture集合及preparation绑定 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-03 | 原issuer与authenticated SDK tuple | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-04 | current capture head及RequiredFenced | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-05 | PLM PurposePolicy依赖精确匹配 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-42、WP08-18。 |
| WP05-01-REVIEW/CP22-06 | CFG完整解析依赖 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-39、WP08-03。 |
| WP05-01-REVIEW/CP22-07 | ENG released内容与DAG依赖 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-34、WP08-03。 |
| WP05-01-REVIEW/CP22-08 | 单位和量义映射依赖 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-09 | ENG前置与五member manifest | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-34、WP08-03。 |
| WP05-01-REVIEW/CP22-10 | native EngineeringCheck和Snapshot链 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-11 | DEV仅当前有界正常路径 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-30、WP08-18。 |
| WP05-01-REVIEW/CP22-12 | REL用途授权全body及当前效力 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP05-42、WP08-18。 |
| WP05-01-REVIEW/CP22-13 | post-root预约独立事实 | 未完成。本卡持久保存 REL 所有的准确预约引用，PREPARE 输入没有预约效果。正式 CP22 post-root 接收仍须按真实根引用由 MES 观测。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-14 | Owner receipt流与历史真实链 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/CP22-15 | 历史批准与实际采用分轴 | 未完成。需 MES 真实 CP22 接收并记录此项原件；本卡的初次试制未执行该正式采用合同。接续 WP08-03、WP08-18。 |
| WP05-01-REVIEW/R1-07 | 多输出输入/配置与合法无输入依据 | 未完成。大候选与多输出原字节、双摘要或失联恢复须同批联验；建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；消费接续 WP05-34。 |
| WP05-01-REVIEW/R1-08 | RelationSet/Binding/原PRODUCT交叉身份 | 未完成。大候选与多输出原字节、双摘要或失联恢复须同批联验；建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；消费接续 WP05-34。 |
| WP05-01-REVIEW/R1-09 | 多输出摘要canonical及原字节 | 未完成。大候选与多输出原字节、双摘要或失联恢复须同批联验；建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；消费接续 WP05-34。 |
| WP05-01-REVIEW/R1-10 | 冻结写集/错误/未知及消费者采用 | 未完成。大候选与多输出原字节、双摘要或失联恢复须同批联验；建议新补充卡「Main ITER/OA 大原件准确引用与分包」，暂挂 WP05-21；消费接续 WP05-34。 |

## 正反验收与不变量的用例对应

下表的“通过”以候选 reservation 组和受影响组件的原始执行结果为准。后端四个方法均在 `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests`。

| 组合用例 | 观察与范围 |
|---|---|
| `Wp0533_forward_minimal_login_originals_competing_limits_control_unknown_and_whole_retry` | 在有真实签署和四个 MES 原件的 0700 库以前滚后的最小登录运行。比较迁移前后 MES 原请求字节和签署版。两连接竞争同一原键，三条份额原子写入，故障、重放及封闭都再次读回原件。 |
| `Wp0533_two_output_occurrences_share_one_manufacturing_range_and_independent_meter_bases` | 两个真实输出发生位置对应同一实际工序。此样本在签署与 MES 合同边界提供明确标记的模拟输入，执行真实 REL 计量与持久化，提交后按原根核实三条份额。完整 ITER/OA 双输出送审仍受上游 262144 B 限制。 |
| `Wp0533_tenants_with_identical_execution_keys_cannot_use_each_others_original` | 同库两个租户在各自工程链上建立 EXEC-001、施行有效签署并实际占额。第一租户的五个真实 Program 接口由既有来源列只读的业务登录承接。互换根／摘要时返回 412。 |
| `Wp0533_prepare_without_original_intent_never_reserves_and_HTTP_requires_current_read` | 实际 Program 拒绝 PREPARE 及缺 CSRF 的写请求；撤销当前读权后拒绝查询，数据库份额数为零。 |
| `ReleaseReservationView.spec.ts` | 验证来源读权、写前复核、失联退避、固定请求逐字节恢复、权限变更丢弃在途响应、登记与封闭两条路径的确定拒绝和跨标签恢复。 |

| 卡中验收 | 对应方法与结果 |
|---|---|
| 正例 · 同键同体只有一个 Reservation | 前滚组合通过。并发首次固定、首次占额与丢提交回执重叠，恢复和回放取得同一预约引用。 |
| 正例 · 并发不超过当前合法上限 | 前滚组合通过。两个不同原根竞争最后可用份额，仅一个成功。第三项不足时已写的前两项和预约日志一起回滚；固定请求保留，换小申请被拒。 |
| 正例 · 多输出同根，按制造计量占一次 | 双输出组合通过。真实账本恢复得到获准／未结份额 6 件、80.125 kg、1 次，各自的已核与已释放均为零。 |
| 反例 · 同键改量冲突 | 前滚组合通过。尾随空白或调整数量均触发 409；三项中的最后一项超额导致整笔预约回滚后，仍按固定原字节拒绝同键改小。 |
| 反例 · 缺单位、基准或计量 Owner 不能占额 | 双输出及前滚组合通过。缺单位／边界／发生位置／对象范围、签认人或现场观测，以及离散区间小数起点、混用 profile 均拒绝。 |
| 反例 · Claim 未知不盲退 REL | 前滚组合通过。提交回执丢失、REL 封闭、暂停、MES 原键关闭后，原预约仍按原授权及各自准确单位保存全部未结。当前样本没有 DEV Claim 结果；其真实 Owner 接续 WP05-30。 |
| 反例 · CP22 PREPARE 不自产 post-root 预约 | PREPARE HTTP 及前滚组合通过。缺 MES 原身份的输入拒绝，伪根无法固定，预约和 WO／库存效果为零。 |
| 新准入与控制、到期、封闭竞争 | 前滚组合通过。已持有的实际根事务与真实 SUSPEND 命令互等，控制先成立时拒绝；同事务内后添封闭或越过窗口也由最终检查拒绝。 |
| 40001、未知提交、主体／字段与版本 | 前滚组合通过。三个本卡写入口沿用根级重试，耗尽为 503 TECHNICAL_RETRY；调用方根事务也重跑全部参加者。普通失联只按原键恢复，最后撤字段权即拒绝历史读取。双租户及页面用例补足主体隔离和权限变化。 |

## 源码与执行环境

实现前已保存初始不变量，固定请求的独立提交和后续额度判断另有写码前补充记录。[初始不变量原件](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/invariants-before-code.md>) · [原键固定补充](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/invariants-binding-before-code.md>)。

验证候选提交 `1b64965e0b34cbb7becce6211dc90f35640035bf`，源码树 `deadd13366368458a24133c2ea2b4b539da70b2d`。派工与失败对照基线 `d62e9c1ee9cceca32d4be3a09c6d04d4160aab4a`，树 `a6a998848236567c861e14a12f1e9da452bec633`。两个快照分别从 Git 对象导出，包含仓根 Directory.Build.props，按文件路径与 blob 核实。[候选清单](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/candidate-source.json>) · [基线清单](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/baseline-source.json>)。

运行工具为 .NET SDK 10.0.404 Release、PostgreSQL 18 和 Node.js 20.19.0。所有数据库位于本轮 C 盘独立目录，只监听回环。后端结束后才启动前端。最终候选按派工范围执行一次，基线仅运行候选失败项和相关前端文件。[选择器与实际用例](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/coverage-results.json>)。

## 候选验证结果

本轮使用 .NET SDK 10.0.404 Release、独立回环 PostgreSQL 18、SIMULATED 数据（业务合同 DEMO）。restore、build、test 的 artifacts-path 一致，源码快照含仓根 Directory.Build.props。每个后端组独用一个新库实例。

| 后端选择组 | 总数 | 通过 | 失败 | 未执行 | TRX 与 SHA-256 |
|---|---:|---:|---:|---:|---|
| reservation | 4 | 4 | 0 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-reservation/results.trx>) · `1dc884d996429236a76a2831002472064c5d35159f2e580cd074aafadecbcde9` |
| use | 7 | 7 | 0 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-use/results.trx>) · `fd259ddcebb7d484b98ea4a7ec7f151378689988c6749950c3977f8d0586f70d` |
| intent | 3 | 3 | 0 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-intent/results.trx>) · `c4d9c547b3dc7392c0adae7712e1e64bb914f9d3b7105146d35b23edc3fc4887` |
| freeze-http | 4 | 3 | 1 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-freeze-http/results.trx>) · `49d858756c1f2743554b34b7ede76f84ecbe01086c9def7de8a235a5bf434345` |
| freeze | 43 | 42 | 1 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-freeze/results.trx>) · `ba90271a7b33cf438b68bb086d4e1c5c7069c0fbbfa0f762ece1ef35d6672f2a` |
| mes-owner | 88 | 82 | 6 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-mes-owner/results.trx>) · `1bc12674423f642e2f80257b3a51d3b0eb4c62813adc40853bf20da88f41d7b5` |
| mes | 97 | 94 | 3 | 0 | [results.trx](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-mes/results.trx>) · `939de5745d292d60838c90c70d53caa752b433c455e0ad24c8e598947474365f` |

相同断言的主线独立对照，树 `a6a998848236567c861e14a12f1e9da452bec633`。[主线 TRX](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/base-backend/results.trx>) · `8a20f0611ec358556043de41bf8c209791d14644723e85d4539412e6284824d7`。

| 候选失败的用例 | 候选观察 | 主线同例观察 | 判定 |
|---|---|---|---|
| `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringRebase_TC018_two_engineers_recover_an_occurrence_conflict_and_adopt_the_newer_frozen_baseline` | Timeout of 15 seconds | Failed Timeout of 15 seconds | PRE_EXISTING |
| `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits` | Assert.True() Failure Expected: True Actual: False | Failed Assert.True() Failure Expected: True Actual: False | PRE_EXISTING |
| `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.W687_completion_finance_needs_both_finance_actions(missing: "collect")` | ---- Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | Failed ---- Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | PRE_EXISTING |
| `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.W687_completion_finance_third_gl_leg_rolls_back_and_finance_can_recover_manually` | ---- Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | Failed ---- Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | PRE_EXISTING |
| `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.W687_completion_finance_needs_both_finance_actions(missing: "settle")` | ---- Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | Failed ---- Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | PRE_EXISTING |
| `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Operations_actual_Program_login_csrf_current_owner_and_transport_contracts` | LOCATION_CONTROL_UNAVAILABLE | Failed LOCATION_CONTROL_UNAVAILABLE | PRE_EXISTING |
| `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.W687_completion_finance_zero_keeps_the_collected_sheet_without_a_journal` | ---- Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | Failed ---- Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | PRE_EXISTING |
| `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.W687_completion_finance_actual_HTTP_collects_and_settles_after_backflush` | ---- Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | Failed ---- Npgsql.PostgresException : 23505: duplicate key value violates unique constraint "PK_Sys_Menus" | PRE_EXISTING |
| `CP6.Tests.MesPermissionAttributeTests.EveryNonGetAction_IsGuarded_WithConventionalKey` | MachineController.CreateOperation requires its own action | Failed MachineController.CreateOperation requires its own action | PRE_EXISTING |
| `CP6.Tests.MesPermissionAttributeTests.AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged` | Assert.Equal() Failure: Values differ Expected: Tuple ("mes-machine", "query") Actual: Tuple ("mes-machine", "add") | Failed Assert.Equal() Failure: Values differ Expected: Tuple ("mes-machine", "query") Actual: Tuple ("mes-machine", "add") | PRE_EXISTING |
| `CP6.Tests.MesPermissionAttributeTests.MesControllers_AreDiscovered` | Assert.Equal() Failure: Values differ Expected: 11 Actual: 18 | Failed Assert.Equal() Failure: Values differ Expected: 11 Actual: 18 | PRE_EXISTING |

### 前端

| 命令 | 结果 | JSON 或构建日志与 SHA-256 |
|---|---|---|
| final-web-affected | 71 项，71 通过，0 失败 | [vitest.json](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-web-affected/vitest.json>) · `a06cd0f94605bde53ddeba8827836f694c54cfb4d73d29cc2a9ebc0c5965a919` |
| final-web | 3817 项，3814 通过，3 失败，另有 1 个文件收集失败 | [vitest.json](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-web/vitest.json>) · `23097c98dcb0bc60401a76e544cf83c682c877da37f035890ca216ffad9bfb91` |
| final-type | 成功 | [output.log](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-type/output.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| final-vite | 成功 | [output.log](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-vite/output.log>) · `b38d799a1989babd4c56b7373dba2271f728935466a35e183258c8410696f28f` |
| base-web | 11 项，8 通过，3 失败，另有 1 个文件收集失败 | [vitest.json](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/base-web/vitest.json>) · `8551031497555280ff8ed8264b9ad1107c5b905630ecdb6acad7e93d9ce2e870` |

| 前端失败用例或收集项 | 候选观察 | 同一文件在主线的观察 | 判定 |
|---|---|---|---|
| `src/main.spec.ts` permission preload at application startup does not issue protected requests from login with a stale authenticated marker | AssertionError: expected "vi.fn()" to be called at least once | AssertionError: expected "vi.fn()" to be called at least once | PRE_EXISTING |
| `src/main.spec.ts` permission preload at application startup retains preload on an authenticated workspace | AssertionError: expected "vi.fn()" to be called once, but got 0 times | AssertionError: expected "vi.fn()" to be called once, but got 0 times | PRE_EXISTING |
| `src/views/wms/StockQcOwner.spec.ts` 文件收集 | [vitest] No "createI18n" export is defined on the "vue-i18n" mock. | [vitest] No "createI18n" export is defined on the "vue-i18n" mock. | PRE_EXISTING |
| `src/views/space/__tests__/SpaceHomeView.spec.ts` Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存 | AssertionError: expected 'space.home.siteCount' to be '旧サイト数' // Object.is equality | AssertionError: expected 'space.home.siteCount' to be '旧サイト数' // Object.is equality | PRE_EXISTING |

### 失败归因与收尾复验

后端 246 项中 235 项通过、11 项失败、0 项跳过。候选失败的每项在派工基线一次对照中均重现，错误和项目内调用位置逐项相同。TC018 为 15 秒 HTTP 超时，WP05-12 旧升级在同一来源只读断言失败（同文件第 405 行），MES 工单组有 5 个菜单主键 23505 和 1 个 LOCATION_CONTROL_UNAVAILABLE，另有 3 个 MES 权限反射断言。以上 11 项均归为 PRE_EXISTING。

全量 Vitest 的 411 个测试文件有 3817 个已收集断言，3814 个通过。main.spec.ts 的 2 个断言、SpaceHomeView.spec.ts 的 1 个断言及 StockQcOwner.spec.ts 缺少 createI18n 的收集失败，在主线对应文件均以相同错误重现，逐项归为 PRE_EXISTING。受影响四个组件的 71 项、vue-tsc --build --force 和 Vite build 全部通过。 [逐项原始错误与栈位置](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/comparison-observations.json>)。

WP08-17 原组的 3 个断言全部通过，测试进程在夹具等待停库的第 45 秒返回失败。PostgreSQL 日志显示定时检查点同步了 22678 个文件，自快速停库请求起约 74 秒后正常退出。pg_ctl status 返回 3，pg_controldata 确认 shut down。随后独立核实 PID 文件、监听、实例进程均已清理。 [原始停库日志](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-intent/postgresql-lifecycle.log>) · [实例离线核验](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-intent/verified-stop.json>)。

相同三项在派工主线一次同组执行，3/3 通过，进程退出 0。 [同组主线 TRX](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/base-intent-stop/results.trx>) · `496827dd2e74a0aeed81a0797e34ea26767dfb7cee3fd12aeb61b70e2e2c0deb`。

本地运行按每个受影响用例分配一个新实例，以缩小最后一次检查点的文件集。三个用例逐一复验一次。使用同一候选源码和构建产物，每例保留完整前滚或事务步骤，三次均由原夹具正常停机，进程退出 0。

| 受影响用例 | 结果 | 候选复验 TRX 与 SHA-256 |
|---|---|---|
| `Wp0817_R1_read_only_work_order_login_registers_replays_holds_and_closes_after_upgrade` | 1/1 通过，正常退出 | [results.trx](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/recheck-intent-1/results.trx>) · `7fbf6063e7ce744ab97a39e4b05ba6aba85adcde8ce6f31175898a5d1fa289d5` |
| `Wp0817_main_upgrade_minimal_source_login_and_HTTP_preserve_original_bytes_and_check_current_access` | 1/1 通过，正常退出 | [results.trx](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/recheck-intent-2/results.trx>) · `a8aab6e6ffd20cfae32ef07e8f38fdccab3bd4b098d162d340d75a64aa929e9c` |
| `Wp0817_original_replay_conflict_unknown_close_and_participant_serialize_with_whole_transaction_retry` | 1/1 通过，正常退出 | [results.trx](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/recheck-intent-3/results.trx>) · `1079c4ed441d9dd9debf12a0463ff82d6cfba1ed86c1d1599e00b6b227afd153` |

[原组、同组对照与定向复验汇总](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/intent-validation.json>)。

### 最小业务登录、持久原件与权限

真实 HTTP 入口 check、bind、reserve、original、close 在仅具所需来源列读权的业务登录下均返回 200。本轮隔离环境依次耗时 104.3、95.4、97.7、36.2、33.5 秒。预约页面只对这五个跨 Owner 请求设 8 分钟时限，服务只在以默认时限取得共同租约时等待最多 5 分钟。前滚前后的签署授权版本、MES 原请求字节一致，读角色和缺少来源列的角色均按所需对象区分授权。[五个 HTTP 回执及耗时](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-reservation/originals/rel-reservation-http.jsonl>) · `c3c03ed4bc4a631b6c593784ab13abaf50df6093bfda158e65f3f64ef63d752e`。

重算固定请求原字节的 SHA-256，与 REL 固定记录和预约引用一致。请求中的 MES 摘要和预留根与 MES 原意图相符。MES 为 CLOSED、许可为 SUSPENDED、REL 已封闭时，两个实际成功根的未结量／上限依序为 4 / 6 件、4.250 / 5.25 kg、3 / 3 次。每项获准量等于未结量，已核消费、已释放均为零。[原预约与封闭链](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-reservation/originals/rel-reservation-chain.json>) · `9f0a2ec469797cecece881dd7743b605a53ca5428a85149be9d8341295fb95cf`。[独立复算](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-reservation-receipt-verification.json>)。

## 本地交接

本卡 3 条正验、4 条反验均在候选执行。原目录与补项共 151 条，双租户同号隔离和冻结失联恢复各有直接证据，其余 149 条的未跑部分已逐条给出原因和接续。各具名接续卡在交付核对时均为 PLANNED。真实 WO 与原回执由 WP08-03 接手，DEV Claim 由 WP05-30 接手，实际计量、结清由 WP05-35 接手，联合准入由 WP08-18 接手。[逐条出口核对](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/ac-exits-verified.json>)。

远端 main 已到 `d94f0a5b47d5ad3dfebd2fd7f40a57cad9e1f31e`。与派工基线之间新增 WP11-09 财务卡，唯一同文件改动在 Program.cs。财务注册在原第 502、660 行附近，REL 在原第 1062 行。两份前滚编号分别为 20261201110000 和 20261201130000。前置仍全部 DONE。交付核对覆盖两侧工作流、过滤、实际变更路径、SQL 写集与敏感信息。[远端变动与共同文件](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/remote-baseline-review.json>) · [集中审查](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/final-code-review.json>) · [交接工作流核对](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/handoff-workflows.json>)。

截至 2026-12-01 18:26:31 UTC 写报告，从 DEV-1 登记起算 19542 秒，从派工起算 19732 秒。席位 CP6:WP05-33 仍为 active，Owner 为 CP6-EXEC，分支为 codex/wp05-33。实际提交后的有效秒数、最终提交及源码树以交接原件为准。[席位快照](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/seat.json>) · [提交后交接原件](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/handoff.json>)。

交付前按席位登记复核了其他在途卡的互斥资源和文件范围。DEV-2 CP6:WP07-01 与本卡无重叠。[互斥资源核对](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/active-resource-review.json>)。

本轮已核对 20 个自有临时实例的停机证据和数据目录。自有监听、相关进程均为零。已回收临时编译输出、源码快照与 PostgreSQL 数据目录，D 盘保存原件。[回收与进程检查](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/cleanup.json>)。

初次交接的报告提交只涉及本文件。相对产品候选的路径差异、`git status --porcelain` 输出（空）、本地分支和远端引用见提交后核对。初次交接时尚未创建远端任务分支及 PR，DEV-1 保留给总控复核。[工作区原始输出](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/status-porcelain.txt>)。

### git diff --stat origin/main...HEAD

```text
.../Services/Plm/ReleaseReservationContract.cs     |  96 ++++
 CP6.Core/Services/Plm/ReleaseReservationService.cs | 241 ++++++++++
 CP6.Core/Services/Plm/ReleaseReservationStore.cs   | 105 +++++
 .../ReleaseUseAuthorizationService.Reservations.cs |  52 +++
 .../Services/Plm/ReleaseUseAuthorizationService.cs |  10 +-
 CP6.Entity/DomainModels/Plm/ReleaseReservation.cs  |  15 +
 .../Core/20261201130000_ReleaseReservations.cs     |  53 +++
 CP6.Tests/Mes/ExecutionIntentPostgreSqlTests.cs    |   7 +-
 CP6.Tests/Plm/ReleaseReservationTests.cs           | 518 +++++++++++++++++++++
 .../Plm/ReleaseReservationController.cs            |  41 ++
 CP6.WebApi/Program.cs                              |   2 +
 cp6.web/src/api/plm/releaseReservations.ts         |  37 ++
 cp6.web/src/views/plm/EngineeringBaselinesView.vue |   2 +
 .../src/views/plm/ReleaseReservationView.spec.ts   | 127 +++++
 cp6.web/src/views/plm/ReleaseReservationView.vue   | 227 +++++++++
 docs/development/evidence/WP05-33/DELIVERY.md      | 355 ++++++++++++++
 16 files changed, 1884 insertions(+), 4 deletions(-)
```

[提交后完整 diffstat 原件](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/handoff-stat.txt>)。

WP05-33 READY-FOR-REVIEW

## R1 总控复核返工

初次交付的 GET original 将未观察到的执行意图返回 409。总控用双租户真实 HTTP 复现后要求在该 GET 边界统一为 404。R1 修改控制器，继续消费 WP08-17 的已交付合同。同租户原件仍返回 200，摘要过期仍返回 412，四个写入口缺意图仍返回 409。 [总控复核回执](<D:/CP6-test-artifacts/WP05-33/coord-verify-20261201T183211Z/RECEIPT.md>)。

| 范围 | 文件与行 | 变动 |
|---|---|---|
| GET original | [ReleaseReservationController.cs](<D:/CP6-worktrees/wave17-dispatch-20261018/CP6.WebApi/Controllers/Plm/ReleaseReservationController.cs:18>) | 仅将 409 EXECUTION_INTENT_NOT_OBSERVED 映射为 404，沿用 Owner 的错误响应格式。 |
| PostgreSQL 定向 | [ReleaseReservationTests.cs](<D:/CP6-worktrees/wave17-dispatch-20261018/CP6.Tests/Plm/ReleaseReservationTests.cs:426>) | 在已有双租户用例中增加 A 查 B 独有键、查不存在键、查自己的原件和以旧摘要查询。两份 404 JSON 逐字段相同。预检、固定、占额、封闭缺意图各保留 409。 |
| 页面 | [ReleaseReservationView.vue](<D:/CP6-worktrees/wave17-dispatch-20261018/cp6.web/src/views/plm/ReleaseReservationView.vue:119>) | 查询返回确定性 404 时复核当前身份，再凭请求开始时的键和动作清理匹配记录。 |
| 页面定向 | [ReleaseReservationView.spec.ts](<D:/CP6-worktrees/wave17-dispatch-20261018/cp6.web/src/views/plm/ReleaseReservationView.spec.ts:87>) | 覆盖匹配键清理、迟到 404 保留另一标签页的键、503 保留、断网保留。 |

产品候选提交 `a0ad53372604dea4c2dcfbb5eb65ef445fb24ff4`，源码树 `e62ae87a79fb9288cf9185dafb2c7d3168e8cad3`。验证使用自 Git 导出的候选快照及仓根 Directory.Build.props，.NET SDK 10.0.404 Release、PostgreSQL 18 回环端口 55441 和模拟数据。restore、build、test 共用 artifacts-path。后端停机后运行前端。R1 仅执行约定的定向组。 [候选源码清单与摘要](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/candidate-source.json>)。

| 定向验证 | 结果 | 原件及 SHA-256 |
|---|---|---|
| WP05-33 PG | 4/4 | [TRX](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/r1-pg/results.trx>) · `b7474336e01f995feb743c63319b40b957ea828eab381c139ba66b19c58659e6` |
| 真 HTTP | 200／404／404／412，四个写入口 409 | [HTTP 状态及错误体](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/r1-pg/originals/r1-read-status.json>) · `9b2b97e4f261268eedc8284c54fc4e852b3726ee89ed552129b44a53cdce3b03` |
| ReleaseReservationView.spec.ts | 14/14 | [Vitest JSON](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/r1-web/vitest.json>) · `e689c54cd401692784d304741202d443d5ccafa2baa402a606a3ea0a76a94760` |
| vue-tsc --build --force | 退出 0 | [日志](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/r1-type/output.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| Vite build | 退出 0 | [日志](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/r1-vite/output.log>) · `6161a61a2eb1984d46f5559a8dc2c9563f3f24f6b5f69d1e0a7d24674a5286ab` |

修复前双租户 HTTP 定向用例的两个未观察结果均为 409，按预期在 404 断言失败。页面四个定向用例在修复前有且仅有匹配键清理失败。 [修复前 PG TRX](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/dev-red-pg/results.trx>) · [修复前 Vitest JSON](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/red-web/vitest.json>)。

远端 main 核对为 `d94f0a5b47d5ad3dfebd2fd7f40a57cad9e1f31e`，DEV-1 的 CP6:WP05-33 保持 active。2 套自有 PostgreSQL 实例已停机并回收，本轮端口无监听，临时编译与源码目录已回收。报告提交后的本地 HEAD、源码树、远端引用和空 porcelain 已保存在交接原件。 [回收核对](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/cleanup.json>) · [提交后交接](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/handoff-r1.json>)。

WP05-33 R1 READY-FOR-REVIEW

## 总控首轮独立复核

`coord-verify-20261201T183211Z` 结论为 **FAIL**。候选 `68c1b5575477d05602bbd13adf8ac13b29625b31` 的树为 `fd462e5bae8e830b28eebc58e1121c53681af28e`。租户 A 查询租户 B 独有且已有预约的执行键，GET original 返回 409，验收要求为 404。响应未披露 B 的数据。候选定向 PostgreSQL 4/4、预约页 10/10，业务拒绝回滚单例复验 1/1。实跑合体树 `e912739bcc046b23f53c42693a8372316dd9e448` 上定向和四迁移 5/5，依次验证 0600、0700、1100、1300，最小业务登录和份额独立复算通过。[首轮回执](<D:/CP6-test-artifacts/WP05-33/coord-verify-20261201T183211Z/RECEIPT.md>) · SHA-256 `0383b9475d26f7278676c0e4de9ba61265da273abed9b8ebebb1bf23eafaab81`。

## 总控 R2 窄复核

`coord-verify-r2-20261201T225549Z` 结论为 **PASS**。实跑候选为 `4d0f98eb7c99eab3e562bd4ecfa391ed9006f709`，树为 `241129e64c99b719dd23a0bf0989e1ca6cf25fdd`。R1 产品为 `a0ad53372604dea4c2dcfbb5eb65ef445fb24ff4`，树为 `e62ae87a79fb9288cf9185dafb2c7d3168e8cad3`。定向 PostgreSQL 4/4、同构读状态探针 1/1、预约页 14/14，各组一次，退出 0、跳过 0。不存在的键与他租户独有键均返回同体 404，本租户原件 200、旧观察 412、四个写入口缺意图 409。预约页只清理匹配键和动作，保留结果未知时的恢复记录。WP08-17 原合同继续适用。[窄复核回执](<D:/CP6-test-artifacts/WP05-33/coord-verify-r2-20261201T225549Z/RECEIPT.md>) · SHA-256 `6c31bc4791d16addc8377a1d7cf49607750a0ac1d5b475ffa8c11bca624d2c17`。

本地先用 `85586d8272869401d7087cfe37e0a06630bbe55a` 无冲突合入 `origin/main@d94f0a5b47d5ad3dfebd2fd7f40a57cad9e1f31e`，树 `52b34c0d530d9fe5140ff27ace4023b3592c8e83` 与窄复核的静态合并树一致。相对首轮实跑合体树，差异仅为 R1 复验覆盖的四个源码／测试文件和 DELIVERY。唯一一次全量仍以初版记录为准，本次登记只运行台账与工作流静态检查。[窄复核合并树](<D:/CP6-test-artifacts/WP05-33/coord-verify-r2-20261201T225549Z/merge-tree.json>)。

## 有效时间与预算

初版取 `handoff.json` 的 `elapsedSeconds` 19,623 秒。R1 从席位 `resume` 原始回执的 `updated_at` `2026-12-01T20:52:57.866103+00:00` 起，至 `handoff-r1.json` 的 `time` `2026-12-01T22:52:28.882430+00:00` 止，共 7,171.016327 秒，沿用初版按整秒记为 7,171 秒。卡级累计 26,794 秒，L 预算 28,800 秒，余 2,006 秒，新增拆卡 0。[初版交接](<D:/CP6-test-artifacts/WP05-33/exec-20261201T130313Z/handoff.json>) · [R1 席位接续原件第 20 行](<D:/CP6-test-artifacts/WP05-33/rework-r1-dispatch-20261201/codex-run.jsonl#L20>) · [R1 交接](<D:/CP6-test-artifacts/WP05-33/exec-20261201T205328Z-r1/handoff-r1.json>)。

## 同 PR 台账生效

总控已推送候选 `4d0f98eb7c99eab3e562bd4ecfa391ed9006f709`，已登记 Draft [PR #1362](https://github.com/GTX537/CP6/pull/1362)。台账的卡级 DONE 在同一 PR 合入受保护 main，并核对远端同时包含交付候选与台账提交后生效。实际远端合并 SHA 以总控 PR 回执为准。PLM-REL-01 保持 PLANNED，122 项原 AC 和 6 项必需修订仍待完整联验。旧 REL 原册 48 项维持 NOT_INVENTORIED。

PLM-REL-01 的 20 组缺口保留原 AC、必需修订和 22 项开放补项的接续关系，旧原册仍暂挂 WP05-41，补充卡立卡后改挂。ENG-REV-01、ENG-BOM-01、ENG-ROU-01 原挂 WP05-33 的缺口由 WP08-03 接续实际建单和原回执回绑。PLM-ITER-01 的真实试制接续 WP05-23，MES-WO-01 的真实工单联验接续 WP08-03、WP05-30、WP08-18。[台账](../../roadmap.json)。
