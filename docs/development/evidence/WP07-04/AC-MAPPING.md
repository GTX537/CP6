# 原验收及前置交接逐项对照

采购原件 SHA-256 为 `15EDBC1DFE25BE7FF9450C0C15DE39A16E3141801194824BDA54A35970289216`。按 operations.json 的 124 个具名原例及 118 个必需补充场景分别核对。外部 original-cases.json 保留原编号、位置和原文。相邻探针只计其实际断言，原例整条通过须覆盖原数据、步骤和全部结果。

| 原编号、行 | 原输入与期望 | 实测或剩余项 | 责任 |
|---|---|---|---|
| `PO-AC01`（L10566） | E02完整RFQ组，全部Claim/同库守卫真实模拟满足；一个PO头/全行/逐源映射，E03带真实生成ID；文书DRAFT，未Supplier确认、无合格Supply | 开发探针已到真实两行订单及未确认态。E03 的全部字段和后继供给仍待逐项比对。 | WP07-04 |
| `PO-AC02`（L10567） | E02同CanonicalGroup/同manifest换运输Key并发两实例；至多一个创建；第二回原Receipt或PENDING后原结果；无第二SourceUse/编号/PO | 两条 PostgreSQL 连接和两个不同运输键同时争同组，各自回 201／200 且返回同一 PO；两原键可分别重读，只有一个订单、两份已执行。见 atomic-supplement.trx。 | WP07-04 |
| `PO-AC03`（L10568） | E03成功后同业务组改Currency/Quantity再execute；409 PO_CREATION_CONTENT_CONFLICT；原单原价/原hash不变 | 已建组改 manifestHash 得到 PO_CREATION_CONTENT_CONFLICT，原订单继续可读。未按原例分别更改货币及数量。 | WP07-04 |
| `PO-AC04`（L10569） | ATOMIC_MANIFEST两行，其中一行技术/来源非法；全组不建；不能创建第一行再称部分PO成功 | 真实 PostgreSQL 第二份额写入失败，零订单、原两份额仍受保护。原例中的不同技术失效路径保留。 | WP07-04 |
| `PO-AC05`（L10570） | 创建事务在最后Receipt或Audit写入异常；订单/行/Source最终使用同事务回滚；commit无法确认按原Key查，不直接新建 | 在来源及订单写入后给最终命令回执插入注入异常。订单、修订、份额映射、回执四表均为零，两个原生份额仍受保护。随后的两连接原组竞争只生成一单。见 atomic-supplement.trx。 | WP07-04 |
| `PO-AC06`（L10571） | 数据库commit成功后丢HTTP响应；原query回E03；RFQ补链不调用第二次Source Claim/创建 | 真实初次建单日记提交后模拟应答丢失。最终 PG 候选按原键实得 201、两行和原字节，库中唯一订单，两份来源均已执行。 | WP07-04 |
| `PO-AC07`（L10572） | 两组各80使用同源100；或同Grant进入不同RFQ/nonRFQ入口；Source父预算/份额裁决不允许消费160；本地拒冲突不能只靠读R100 | 真实组竞争复用原生 Grant，原 RFQ 竞争组被拒。两组各 80 争同一父额度 100 的指定输入留给 PR 预算与来源联合复测（WP07-02）。 | WP07-04 |
| `PO-AC08`（L10573） | Source只部分Claim成功，另一来源未决；不进入正式创建；UNKNOWN保护保留，封原组后才能逐份额清理 | 两份额最后一步失败后仍同为 PROTECTED。组级停止已测；逐份额释放须由来源 Owner 给完整处置证明（WP07-02）。 | WP07-04 |
| `PO-AC09`（L10574） | 120CUA＋30CUB原费用，目标只支持单币裸decimal；A21 supported=false，无PO；不把270比较币当CUA金额或丢费用 | F09 探针实际冻结原币与十二位汇率。只支持单币的受限消费者和 120 CUA＋30 CUB 的原向量仍须核对。 | WP07-04 |
| `PO-AC10`（L10575） | 明确0价vsnull，旧消费者会非正价回退价表；受控0必须原样可承接才创建；null不补0；不能静默改为另一价格 | 商业记录保留来源逐阶单价；零价证据与缺价在 RFQ 边界分别判断。未用原例的旧价表回填消费者运行价格为零及 null 的组合。 | WP07-04 |
| `PO-AC11`（L10576） | PROGRESSIVE前100×12后20×10与ALL_UNITS120×10；分别1400与1200；记录原mode/分段，不用平均价假等价 | RfqCommercialBasisTests 验证累进和整档定价，PO 原件保留逐段数量、准确单价和货款。两种原始 120 单位输入在实际 PO 的联合复测保留。 | WP07-04 |
| `PO-AC12`（L10577） | 原TargetLine相对确认后5日，创建尚无确认；DeliverySnapshot.anchorDate/resolvedDate为null；回执hash等于原快照，无今天默认日期 | 冻结交期与应用日期分开存储，日期计算已有定向测试。相对条款未确认时两个 null 的完整 E03 字段须按原文逐个对照。 | WP07-04 |
| `PO-AC13`（L10578） | 创建后查原Receipt与deliveryEvidenceRef；返回原商业/DeliverySnapshot，当前默认Supplier/Calendar变动不改初始hash | 实际按原键读取最初商业内容及交期，税率后继不改原件。改变默认供应商和日历后仍能读旧交期的组合保留。 | WP07-04 |
| `PO-AC14`（L10579） | 上游fence先于execute，完整原manifest/路径均可核；持久CANCELLED_NO_EFFECT；迟到execute不建；Source释放另取其Owner凭证 | 组级停止先取得准确原清单、路径和全部 Grant；迟到创建回持久无效果凭证，来源维持受保护。见组级停止 PG 探针。 | WP07-04 |
| `PO-AC15`（L10580） | 上游fence在E03真实PO之后；A22 TOO_LATE_EXECUTED；原创建仍SUCCEEDED；取消PO须正式§8流程 | 已建单后上游请求取得 TOO_LATE_EXECUTED 和准确原件引用，原创建继续为 SUCCEEDED。见真实组生命周期探针。 | WP07-04 |
| `PO-AC16`（L10581） | group未观察且原manifest/路径证据取不到；UNKNOWN/NOT_OBSERVED，无空份额fence；不授新组采购许可 | 实测缺一份 Grant 的停止依据遭拒。未知组无原清单时不能形成空份额证明；来源 Owner 另裁决释放。 | WP07-04 |
| `PO-AC17`（L10582） | A01无RFQ准备，SourceRef真实授权20；可保存；解析来源与商业齐后按Source规范身份建单，不伪造RFQ ID | 直接应税采购定向探针使用正式批准状态和 12＋8 两份原生授权，按已校验的准备单建立 20 的非 RFQ 订单，冻结 240.0000 货款。另用 100 检查 60／40 分交期。 | WP07-04 |
| `PO-AC18`（L10583） | A01仅manual标签/无Source授权，尝试create-order；草稿可存、正式创建BLOCKED；无PO/Grant/Claim被发明 | 20 的采购草稿在尚无来源解析和校验时按建单命令返回 PO_PREPARATION_NOT_VALIDATED。没有产生新订单。纯 manual 标签的完整原例仍保留。 | WP07-04 |
| `PO-AC19`（L10584） | preparation验证后改Supplier/Qty或先前version过时；清旧校验指针或409；旧ValidatedHash不能继续建立 | 准备单取得校验快照后，以校验前旧版本再次建单得到 PO_REVISION_CONFLICT。替换供应商和数量的全矩阵保留。 | WP07-04 |
| `PO-AC20`（L10585） | 同实际Source授权/Grant换PreparationId再建；注册/源守卫识别同业务，不因另一准备ID二次采购 | 两运输键并发同一业务组已证一单；第二张独立准备单用同一 Grant 的原步骤留给准备单与 PR 的联合复测（WP07-02）。 | WP07-04 |
| `PO-AC21`（L10586） | D01 RFQ同源一家；另有合法PR不同行多Supplier；RFQ范围严格保留；不把RFQ限制扩大成禁止所有PR合法分组 | 分别建立了真实 RFQ 组订单和获批 PR 订单。多个供应商的合法 PR 分组规则须由来源 Owner 明示并与 WP07-02 联验。 | WP07-04 |
| `PO-AC22`（L10587） | E05送审后PoRevision状态token变、内容不变；SubjectBusinessRevision/Hash仍匹配；回调不因rowversion变化误判内容被修改 | 实测送审后商单版本更新，原修订／摘要有效，发行成功；异步 OA 跨服务回调未联调。 | WP07-04 |
| `PO-AC23`（L10588） | 同内容/Policy换命令ID重送审批；返回同ApprovalSubmission，不重复OA实例；同Idempotency-Key异body409 | 同一内容和政策复用已登记送审；同键异体 409 的 HTTP 用例以建单为输入。多实例 OA 尚待联验。 | WP07-04 |
| `PO-AC24`（L10589） | 无审批规则或多个冲突规则/金额币种未可比；BLOCKED/PO_APPROVAL_POLICY_MISSING；不是NOT_REQUIRED/虚假固定阈值 | 已用模拟权威放行事实走通审批与发行。缺规则、规则冲突、币种不可比三个审批向量尚待逐个断言。 | WP07-04 |
| `PO-AC25`（L10590） | 原PO_RELEASE批准后商业内容/生效scope已被合法新修订替代；原OA事实保留，release/apply拒旧证明；不能解锁新内容 | 发行绑定已批准修订及内容摘要，原申请版未获得后继版发行权。正式替代修订后再重放旧批准，随 WP07-05 订单变更联验。 | WP07-04 |
| `PO-AC26`（L10591） | E07合法OA通过；只存审批事实；未调用Supplier发送/confirmation、未自动Source返额 | 审批、发行、供应商回应及确认于独立命令落地，批准未直接确认供应。正式 OA 回调接入见下游。 | WP07-04 |
| `PO-AC27`（L10592） | E10发出时某附件缺disclose权；403/具体Gate，整个新外发不执行；attachment.read不代disclose | 最终 PG 组撤去 attachment.disclose 后发行返回 404，订单维持 DRAFT；恢复该独立权限后按原发行依据成功。逐附件逐收件人的全部原向量仍待联验。 | WP07-04 |
| `PO-AC28`（L10593） | 正式文书已提交，外部发送响应未知且渠道不安全幂等；UNKNOWN；不无限自动retry，不换dispatchKey假消除未知 | 发行写入文书和投递出站记录。外部渠道应答未知时对原调度键的重查和次数上限尚待渠道接入联验。 | WP07-04 |
| `PO-AC29`（L10594） | Supplier回应指旧Revision或不同ContentHash；原事实可存异常；不能确认当前版；当前读权仍检查 | 回应体绑定订单、修订、商业摘要及供应商。异常回应的存证和当前版本禁止确认须按原异常输入复测。 | WP07-04 |
| `PO-AC30`（L10595） | 单Schedule100，Supplier接受60且另40未说明；保留COUNTEROFFER/范围异常；不自动拆60/40已确认；需正式分交期变更 | 两条既有 60／40 交期只确认 60 已测。仅有 100 的单交期收到 60 的反提议，以及正式拆分，需与 WP07-05 联验。 | WP07-04 |
| `PO-AC31`（L10596） | 已有合法Schedule60/40，仅完整接受60；只确认60，Order PARTIAL；40未确认部分不进合格Supply | 实际已批准 PR 的 100 分为两份 60／40；仅完整接受 60 后，确认事件仅含该交期且订单 PARTIAL。见隔离 PG 完整流程。 | WP07-04 |
| `PO-AC32`（L10597） | E15真实接受当地9/29、原日历Oct1/2闭日、5工作日；E17得到10/8；确认AppliedAt不同不改真实锚点 | September_acceptance_uses_original_calendar_and_exposes_hard_date_conflicts 的 9/29、5 工作日、10/1 和 10/2 闭日得到 10/8。 | WP07-04 |
| `PO-AC33`（L10598） | 日历更新v2或其今天规则不同；原确认按冻结v1；原DeliverySnapshotHash保持，不读latest替代 | 只按冻结日历引用取证，原快照保留。原日历发布下一版后的 HTTP 全链仍待验证。 | WP07-04 |
| `PO-AC34`（L10599） | 日历覆盖不够/计日规则未知/两种例外冲突；BLOCKED，原Supplier回复保留；不能猜周末/补今天 | 实际计算用例覆盖日历不足、开闭例外冲突。最终 PG 流程中，第二交期取得供应商完整回应后，权威时区无法解析，回执如实为 REJECTED／PO_DELIVERY_UNRESOLVED，可按原键读回，已确认的交期仍仅一份。 | WP07-04 |
| `PO-AC35`（L10600） | FIXED_DATE与相对日期两项不一致；或HARD要求无法证明满足；Confirmation.BLOCKED/PO_DELIVERY_CONFLICT，未确认；不能以REQUESTED警示替硬门 | 实际计算覆盖固定日和相对日冲突、HARD 逾期、允许的 REQUESTED 逾期，完整审批与供应投影组合保留。 | WP07-04 |
| `PO-AC36`（L10601） | 原REQUESTED日早于明确承诺但真实政策允许带理由；显示LATE_REQUESTED及差异，保留真实策略；不是自动豁免HARD | 日期计算定向用例覆盖可接受的 REQUESTED 逾期、HARD 拒绝。差异的界面显示与外部政策理由未按原文逐字段验收。 | WP07-04 |
| `PO-AC37`（L10602） | 新Change草稿/WHAT_IF未申请真实替代；原ACTIVE和已有承诺不被停止，RFQ原依据不重写 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC38`（L10603） | 已收40，A04把剩60同供方同源分成30/30；原40/原事实ID不迁移；转出60/转入30+30抵消，不新Claim100/60 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC39`（L10604） | 分交期以数组位置替换已有ScheduleId或来源份额不守恒；拒绝，原分配不变；缺UOM转换/余数规则不能静默凑齐 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC40`（L10605） | 只对尚未履约60改价，旧40已开票；新商业行/版本只作用未来范围；原40价格和原payloadHash不变 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC41`（L10606） | 增加20没有额外SourceGrant或只改futureQuantity；拒绝新量；additionalLines必须准确授权/Claim后同事务加入 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC42`（L10607） | 评估Change后又有10受理/收货；apply检测Guard/Fulfillment变化，重新评估或拒绝；不按旧余量移动已履约 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC43`（L10608） | 新技术X→Y替代，仅ECO标题无用途/Source/商业证据；不修改旧行；反馈/缺项可留，实际Change BLOCKED | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC44`（L10609） | 变化提交成功但回应丢失重放；一次新Revision/一次PortionTransfer；不再次加量/重复分期 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC45`（L10610） | C01～C18正常100/已收40/取消60；取消后有效40、实收/验收/开票各原值；Source自身处置后才CONFIRMED | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC46`（L10611） | 两取消分别60和20共享只剩60；Hold/预算分片互斥，不能累计取消80；未通过那份不隐式缩量 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC47`（L10612） | C11待取消Hold已安装，新接收同份额10；拒发新Permit；不影响独立其他SourcePortion可收范围 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC48`（L10613） | R01另10先有Permit但消息未到PO投影；I10持续保护，不能按Received40取消60；待原结果 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC49`（L10614） | R01真收到10后原申请60；R02最大50，原60REJECTED；不沿用批准自动取消50；显示实收50 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC50`（L10615） | 取消完整截止先完成，R04申请新Permit10；R05拒新接收；没有新的合法WMS效果应由该路径产生 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC51`（L10616） | R06真实漏报10反证截止完整性；R07 received50/Q40/overExecution10；原Cancel60留存；Source差异处理而不是截断实际量 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC52`（L10617） | Cancel已应用、Source处置请求超时；商业APPLIED/SourcePENDING；同OperationKey查询不返两次，PO不直接改PR | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC53`（L10618） | Source处置已确认60后收到晚10事实；R08精确SourceConflict通知，不自行加回/扣除源R；影响范围新用受阻 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC54`（L10619） | 从共享PO只取消Source-A剩余10；Source-B/其他PO/其他Schedule量和供给不变；不能整单Cancel | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC55`（L10620） | 取消遇未决接收Lease到期或删除Outbox；不以TTL/删除证明无在途；Hold/Permit仍保全，需真实所有路径证明 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC56`（L10621） | 申请withdraw-unapplied但Supplier取消已成立、本地未知；不直接解除Hold；保持UNKNOWN并核原Owner效力 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC57`（L10622） | RECEIVING close而Source/质量/会计还有各自待办；只满足其明确门可关闭相应对象；不能宣称全链财务结案 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC58`（L10623） | 曾关闭后新事实更正/迟到产生异常；原Close凭证保留，新异常显示；不自动再给收货许可或删原Closed历史 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-AC59`（L10624） | E24重复两次或WMS/PUR同一Receipt重复报告；Received仍40；按指定Producer/ReceiptSlice不双加为80 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-AC60`（L10625） | E24→E27→E30依次接入；E26/E29/E32分别40/0/0、40/40/0、40/40/40；保护量始终40 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `PO-AC61`（L10626） | 独立Fixture：GR40、有效验收30、AP Posted20；三量准确40/30/20，不自动拉齐、不合计90履约；展示阶段差异 | 本卡未运行该完整场景。真实应付义务和财务纠正时复测。 | WP14-06 |
| `PO-AC62`（L10627） | 缺QA结果或免检凭证的Acceptance；不PASS；保留待核，不能用PostingBasis自动验收 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `PO-AC63`（L10628） | AP草稿/已匹配但未POSTED vs 合法Posted；前者不进入invoicedPosted；后者按账套/行/分配一次计量 | 本卡未运行该完整场景。真实应付义务和财务纠正时复测。 | WP14-06 |
| `PO-AC64`（L10629） | AP/验收先于关联Receipt到达；保存真实证据为待关联，指标partial/异常；不造Receipt消除空引用 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `PO-AC65`（L10630） | Receipt同identity更正40→30，再重复更正；当前显示30非70；旧40和证据保留；未处理物理依赖不自动释放10预算 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `PO-AC66`（L10631） | Fact v3先到、缺v2，或同v2不同内容；缺链隔离补原版本；同版异内容Conflict；不能最后收到者覆盖 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-AC67`（L10632） | 多allocationKey指同原单据行但分量重叠/缺完整清单；不能标完整累积/取消许可；待Owner行分配manifest，不按新增Key再计 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-AC68`（L10633） | 同invoiceNo出现在两个账套/不同分配；正确分域，两真事实不误去重；同一账套/identity重放不重复 | 本卡未运行该完整场景。真实应付义务和财务纠正时复测。 | WP14-06 |
| `PO-AC69`（L10634） | 真实收100退20，AP信用10；三种原事实分开，物理净80/票据净各自有据；不自动开放再收20或取消已履约 | 本卡未运行该完整场景。真实应付义务和财务纠正时复测。 | WP14-06 |
| `PO-AC70`（L10635） | 原票据VOID_WITH_EVIDENCE但真实货仍在且有后继使用；文书显示更正，P保护不能被无证归零；继续Owner处置 | 本卡未运行该完整场景。真实应付义务和财务纠正时复测。 | WP14-06 |
| `PO-AC71`（L10636） | RECEIPT来自无权Producer、跨Tenant或伪造poLineId；403/404，无非法投影；已知无效对象不自动生成PO | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-AC72`（L10637） | Qty原单位BOX换EA，或不同物料均EA；有据转换后分portion计；不同物料/责任不串余额；超scale拒静默舍入 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `PO-AC73`（L10638） | 新系统未拉齐历史且没有任何消息；UNKNOWN/null，不以0宣告可取消全量或已结清 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-AC74`（L10639） | 对账重建期间新的事实版本同时提交；用FulfillmentCursor CAS重算，不覆盖新事实；不调用WMS/AP执行 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `PO-AC75`（L10640） | Draft/仅OA Approved的PO给Planning；qualified=false；确认后相应Schedule才true；Lineage未知不伪造 | 本卡未运行该完整场景。按当前事实产生可用供给时复测。 | WP06-05 |
| `PO-AC76`（L10641） | PO100收40后SupplyOutbox重复、乱序；当前剩60且对应Receipt覆盖；不能原计划100＋PO100＋Receipt40；旧revision不回退 | 本卡未运行该完整场景。按当前事实产生可用供给时复测。 | WP06-05 |
| `PO-AC77`（L10642） | Schedule退役/取消消息后消费者漏过中间版；完整集合含退役键，最终不残留旧供给；其他Source份额独立 | 本卡未运行该完整场景。按当前事实产生可用供给时复测。 | WP06-05 |
| `PO-AC78`（L10643） | A23新基线Release到达；A24只RECEIVED/接受或就绪，旧PO技术不漂移；APPLIED须真实采用Ref | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `PO-AC79`（L10644） | 同Release一个Site采用另一Site缺证；回执按target/scope分开，一个成功不覆盖另一个缺项 | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `PO-AC80`（L10645） | 原物料停供反馈/替代建议，重复同SourceFact版；同反馈Key复用；来源不同版有后继；收到反馈不宣称已改善或取消PO | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `PO-AC81`（L10646） | ECO评估水位后新建/改技术PO；原Impact标STALE/Delta；最终动作核当前范围，不能一次where-used永远完整 | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `PO-AC82`（L10647） | 有权ECO HOLD_NEW_USE与接收/创建竞争；共Scope最终锁决定先后，先发生真实结果保留；不把通知视为全域原子撤回 | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `PO-AC83`（L10648） | ECO继续旧版但缺用途/数量/到期许可；拒实际应用；不长期豁免Quality或更改PLM主数据 | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `PO-AC84`（L10649） | ECO Change/Cancel只创建请求而未实际完成；回PENDING/BLOCKED而非APPLIED；原ExecutionKey恢复不新建另一动作 | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `PO-AC85`（L10650） | 不同PO的ECO项部分成功；每项原结果保留；不全包回滚已收/已建PO；未决逐项处置 | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `PO-AC86`（L10651） | 用户失权后合法AP/GR机器结果到达；事实接收、用户敏感读/下载拒绝；机器权不转授用户 | 本卡未运行该完整场景。跨 Owner 撤权、乱序及未知结果恢复时复测。 | WP14-08 |
| `PO-AC87`（L10652） | History不同资源都有ResourceSeq1，晚事件原时间更早；按本PO TimelineSeq稳定排序/分页；不跨资源比较1，不漏真实晚事件 | 本卡未运行该完整场景。跨 Owner 撤权、乱序及未知结果恢复时复测。 | WP14-08 |
| `PO-AC88`（L10653） | 导出授权结果超过10000或生成期间撤权；超限拒完整导出、失权不发旧范围文件；原数据不变，不输出半文件 | 本卡未运行该完整场景。跨 Owner 撤权、乱序及未知结果恢复时复测。 | WP14-08 |
| `PO-AC89`（L10654） | 注入未知DTO成员、跨Tenant从表、任意sort/URL；400/403/404及数据库复合边界，参数化/固定白名单；不泄SQL | 真实 HTTP 已测未命中、撤权、404/409 顺序和原字节；未知 DTO、跨租户从表及非法搜索参数的全部请求向量仍需独立断言。 | WP07-04 |
| `PO-AC90`（L10655） | 显示旧Qty21,8无法无损进入19,6或旧Confirmed=2；LEGACY原语义读取；新写适配被挡，不截精度、不自动SupplierConfirmed | 迁移探针验证旧表头、旧行哈希不变和 1.12345678 八位原量。旧页面显示仍待对照。 | WP07-04 |
| `PO-AC91`（L10656） | 本地命令未观察与fence并发；同锁先者裁决，原执行成功不被取消墓碑抹去；不取消远端工作 | 本地原命令封闭、封闭后原键读权及占用 409 已测。并发停止实际跑的是 RFQ 业务组，另保留本地运输键双连接互抢的原例。 | WP07-04 |
| `PO-AC92`（L10657） | 真实生产注册DEMO或Owner非同库无等价协议；真实新效果NOT_READY/BLOCKED；本地只读/草稿可用，不能把mock当生产 | 本机 PostgreSQL 已验证完整来源与同事务，目录异常或财务依据缺失阻断新效果。真实环境注册及应用回退演练归 WP14-09。 | WP07-04 |
| `PO-REV1-AC01`（L10669） | 同Supplier接受ResponseRef/seq1重复运输，换HTTP键；同Ack/Response业务结果，HeadRevision不重复推进，无第二Confirmation；NOT_RUN | 已测原命令重放与分交期头序列。不同 HTTP 键递交同一供应商 seq1 后不增加 HeadRevision 的完整断言保留。 | WP07-04 |
| `PO-REV1-AC02`（L10670） | V01接受后V02同流seq2 COUNTEROFFER，再用原Ack确认；409 PO_ACK_SUPERSEDED；当前头seq2，旧ACCEPTED历史保留；NOT_RUN | 定向比较头投影保留后继；真实组登记过已确认后的撤回。指定 COUNTEROFFER 后用旧 Ack 发起确认的 409 正文仍待核对。 | WP07-04 |
| `PO-REV1-AC03`（L10671） | 接受后精确REJECTED或WITHDRAWN后继；新确认拒绝，不按旧Ack.verified=true放行；不自动取消整PO；NOT_RUN | 真实登记 WITHDRAWN 后承诺进入 DISPUTED，原确认仍在。分别用旧 Ack 对 REJECTED、WITHDRAWN 再确认的完整负例保留。 | WP07-04 |
| `PO-REV1-AC04`（L10672） | 两个合法60/40 Schedule，只有60后继拒绝；两个Head独立；40合法接受仍可确认，60不能借40头放行；NOT_RUN | 真实 60／40 分别登记回应和当前证据；只有 60 形成过确认。投影单测验证两个 Schedule 的头独立。原例撤回 60 后成功确认 40 的顺序留验。 | WP07-04 |
| `PO-REV1-AC05`（L10673） | seq2先到，seq1晚到；另测同前驱两seq2；缺链先阻新确认；补齐正确链不回退；分叉CONFLICT不按RecordedAt取胜；NOT_RUN | Reordered_statements_fill_gaps_and_forks_quarantine_only_the_affected_schedule 实测 seq2 先到、补 seq1、同前驱分叉及另一交期不受影响。跨请求逐字节回执留验。 | WP07-04 |
| `PO-REV1-AC06`（L10674） | 确认事务和后继COUNTEROFFER争同Head锁；后继先则拒旧确认；确认先则原Confirmation/confirmedAt保留并追加SUPPLIER_COMMITMENT_CHANGED；NOT_RUN | 最终 PG 候选先确认再记录供应商后继撤回，原确认事件仍在，新增供应承诺变化并进入 DISPUTED。并发次序的另一方向保留。 | WP07-04 |
| `PO-REV1-AC07`（L10675） | 证据Owner只给旧当前声明/无前驱链，或跨Supplier伪Head；未证当前性422/503或403/404；不能自己按收件时间补链；NOT_RUN | 确认读取受信供应商原函、当前声明、有效期与准确前驱；原函失权已实测。跨供应商伪 Head 及截断前驱链的原输入留验。 | WP07-04 |
| `PO-REV1-AC08`（L10676） | HELD_NOT_STARTED许可先取得，技术Hold后到，再start；BLOCKED/409；everStarted=false、无GR/WMS新效果，I直到合法无效果证明才释放；NOT_RUN | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-REV1-AC09`（L10677） | 技术Hold先提交，再申请Permit；拒发新许可；无新BudgetSegment占用，原历史仍读；NOT_RUN | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-REV1-AC10`（L10678） | E21a/start成功IN_FLIGHT，然后技术Hold先于commit；REVOKE_PENDING；新GR commit拒绝；原可能效果仅query/收证，不拿start免硬停；NOT_RUN | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-REV1-AC11`（L10679） | GR最终事务先提交USED，技术Hold后到；原Receipt/PermitConsumption保留；同原回放返回历史，不再执行WMS；NOT_RUN | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-REV1-AC12`（L10680） | Cancel REQUESTED与未开始Permit争锁；屏障先则旧start拒；Permit仅HELD不获排空权；无效果证明后片转CancelHold且不双计I/H；NOT_RUN | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-REV1-AC13`（L10681） | 原Receipt已start后Cancel/Change软屏障到达；仅登记在drainPermitIds的原量可完成；实际10完成后原取消60拒绝，不自动改50；NOT_RUN | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-REV1-AC14`（L10682） | 已批准Receiving Close apply遇HELD/IN_FLIGHT；200 BLOCKED＋barrierRef；未开始禁start、已开始按软排空；全部结清且其他门齐后同Closure重apply才CLOSED；NOT_RUN | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-REV1-AC15`（L10683） | Permit过期、租约过期或本地删除队列，无Owner no-effect；状态BLOCKED/UNKNOWN、I保留；不重新分配旧片；NOT_RUN | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-REV1-AC16`（L10684） | 多片有真实部分USED，其余未知后取得完整无效果证据；先UNKNOWN、仅已用片P；最终SETTLED_PARTIAL，不谎称全量USED；总片量与Permit一致；NOT_RUN | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `PO-REV1-AC17`（L10685） | Change评估后新10 Permit出现，apply60；有在途则202同Work监视/排空；确认10使可转仅50时拒原60；无新的Revision/Transfer；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC18`（L10686） | W02 Change202后进程重启；GET原Work仍存在/同id、holds、依赖；resume同Work，不另创建Change/Source请求；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC19`（L10687） | 新增量SourceClaim准备成功但回传丢失；UNKNOWN后按原operationKey query得原Claim；不申请第二份Grant/Claim；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC20`（L10688） | 两worker leaseEpoch1/2，旧实例晚回来；真实Owner结果可入Inbox；epoch1不能提交，只有有效epoch2一次ChangeApplication；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC21`（L10689） | Change final commit成功但响应丢失，apply/resume再来；原Application/newRevision/TransferIds不变；SourceUse仅一次；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC22`（L10690） | Change Work存在，用户abandon先赢；Source效果尚UNKNOWN；finalApplicationFenced=true，202/CLEANUP_PENDING；不再新增Revision，不无证解Hold；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC23`（L10691） | final apply先赢随后abandon；409 PO_CHANGE_ALREADY_APPLIED，旧新修订及历史不回滚；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC24`（L10692） | 同ChangeId的另一次apply改approval或scope/body；或旧Work token恢复；409 Apply内容冲突/WorkVersion冲突；原Work参数不变，不重基新意图；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC25`（L10693） | supplierAgreementRef=null且真实策略要求，已批准取消；可DRAFT/审批/202 DRAINING；无当前同意无Application/QuantityEntry，不伪零费用；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC26`（L10694） | 上例批准后才收到绑定原hash/scope的同意D02；Seed和InputJson/hash不变；新增DependencyResult/Head满足该门；其余门齐才能提交；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC27`（L10695） | 同意后D03 WITHDRAWN或同前驱冲突，最后事务未提交；Head不SATISFIED，取消未APPLIED；不继续引用旧同意；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC28`（L10696） | 动态同意新增违约费或把60改50；PO_CANCEL_TERMS_CHANGED；不是满足原批准，必须新提案/审批；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC29`（L10697） | C14商业取消已应用但Source网络未知；Application稳定、取消60真实、SourcePENDING；同Key只查原处置，不能第二次返60；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC30`（L10698） | C14/C18重复读取及R08晚10差异；appliedCancellationRef、Source请求、Supply因果、晚事实全部指同一Application；Ref可查不可变正文；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC31`（L10699） | AP Producer伪Source/Supplier证据；或异work/hash的GR cutoff；类型/身份拒绝，原Head/Application不变；不靠字段相似放权；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `PO-REV1-AC32`（L10700） | 最终取消前证据集头变化、后续Supplier撤回或Source拒绝；提交前CAS阻；提交后保留Application并另建差异/源待办，不能抹真实取消或自动恢复接收；NOT_RUN | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-1693`（L1693） | 14.1 夹具与执行前提 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `line-1715`（L1715） | E01 · `PoOptions` · GET /options，当前用户B1 | 按实际权限取 PO 选项，采购页面使用 capabilities 决定可写动作。原 E01 的全部 UI 字段保留。 | WP07-04 |
| `line-1755`（L1755） | E02 · `PoExecuteRequest` · RFQ Worker POST /internal/pur/po/v1/rfq-groups/execute | RFQ 真实组、原生 Claim 和清单进入产品建单路由，两连接同组只建一单。原内部 Worker 部署接入保留。 | WP07-04 |
| `line-2008`（L2008） | E03 · `AdapterResult<ExecutionEvidenceBody>` · E02的200真实创建结果夹具 | 建单结果及 RFQ 组的正常 GET 返回真实 PO 行，首次提交丢应答仍按原键读回。E03 原报文的每个字段仍可按原件复核。 | WP07-04 |
| `line-2084`（L2084） | E04 · `PoOrderView` · GET /orders/{E03.data.poLines[0].poId}，初始未批准未确认 | 建单后读取实际订单、初始修订及冻结商业快照；后续审批与确认由独立命令产生。 | WP07-04 |
| `line-2587`（L2587） | E05 · `PoApprovalSubmit` · POST /approvals，新的Idempotency-Key | 实际提交带原修订版本和用途证据的放行申请，回读返回的批准引用。与正式 OA 异步服务的联调保留。 | WP07-04 |
| `line-2604`（L2604） | E06 · `PoApprovalView` · E05的202；模拟OA已创建实例后的查询形状 | 本机以明确标记的模拟审批决定走通 PO 发行。外部 OA 创建实例及其查询响应尚待接入。 | WP07-04 |
| `line-2628`（L2628） | E07 · `PoApprovalEvent` · POST /internal/pur/po/v1/approval-results | PO 校验受信批准决定、修订及摘要。外部 OA 回调的指定 URL、事件号和重投协议未联调。 | WP07-04 |
| `line-2657`（L2657） | E08 · `PoFactAck` · E07的200；不是履约事实 | 独立批准后再明确触发发行及确认。原回调的 FactAck 字段须在 OA 接入时对照。 | WP07-04 |
| `line-2674`（L2674） | E09 · `PoOrderView` · 重新GET订单/修订，OA回调没有发单 | 缺附件披露权时，批准后的订单在读回中仍为 DRAFT；授权恢复后才放行。 | WP07-04 |
| `line-3177`（L3177） | E10 · `PoRelease` · POST /orders/a0000000-0000-4000-8000-000000000001/revisions/a0000000-0000-4000-8000-000000000002/release | 实际在指定修订执行 release。撤去单独披露动作被拒，恢复后按原依据成功。 | WP07-04 |
| `line-3193`（L3193） | E11 · `PoCommandResult` · E10的200，只成立发出文书/投递任务 | 实际 release 回 200，产生发行记录和投递出站。外部已投递状态留给投递端原键回报。 | WP07-04 |
| `line-3213`（L3213） | E12 · `PoOrderView` · 重新GET当前ACTIVE版，仍未商业确认 | 实际读回 ACTIVE 的订单和冻结交期，再另行由供应商回应决定确认。 | WP07-04 |
| `line-3716`（L3716） | E13 · `PoPage<PoDispatchView>` · 查询dispatches；夹具已按原发送键完成实际模拟投递 | 产品生成 PO_DISPATCH 记录；外部收件与 dispatches 查询分页正文未按原步骤联验。 | WP07-04 |
| `line-3743`（L3743） | E14 · `PoAckInput` · POST /orders/a0000000-0000-4000-8000-000000000001/acknowledgements | 实际使用可信原函及行级回应登记 acknowledgements。多来源供应商通道由正式接收方接入。 | WP07-04 |
| `line-3768`（L3768） | E15 · `PoAckView` · 201真实Supplier证据已核（模拟数据），尚未本域应用 | PO 将记录回应与应用确认分别落账，完整接受量按指定 Schedule 保存。 | WP07-04 |
| `line-3827`（L3827） | E15a · `PoSupplierCurrentDeclaration` · 确认前按原Schedule向证据Owner读取的当前完整声明 | 在实际确认前读取按供应商、修订和交期签发的 CurrentDeclaration，原件随后可按当前权限读回。 | WP07-04 |
| `line-3871`（L3871） | E16 · `PoConfirm` · POST /orders/a0000000-0000-4000-8000-000000000001/confirmations | 实际按冻结修订、Ack 及当前头确认。独立核查 60／40 和未知时区的负向决定。 | WP07-04 |
| `line-3902`（L3902） | E17 · `PoConfirmationView` · E16的201；真实接受日期为锚点，原DeliverySnapshot仍PENDING原态 | 实际返回成功确认，确认事实保留原交期。9/29 到 10/8 的工作日向量另有精确计算用例。 | WP07-04 |
| `line-3959`（L3959） | E18 · `PoOrderView` · GET当前订单；确认与源处置仍分轴 | 重新 GET 得到 PARTIAL；供应商撤回后得 DISPUTED，原确认事实仍在。完整来源处置须与 WP07-02 联验。 | WP07-04 |
| `line-4462`（L4462） | E19 · `PoSupplyProjection` · 提交后给Planning的完整本PO供给集合 | 本卡未运行该完整场景。按当前事实产生可用供给时复测。 | WP06-05 |
| `line-4513`（L4513） | E20 · `PoReceivingRequest` · 模拟时钟前进到2026-10-08；GR取得精确40许可 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-4537`（L4537） | E21 · `PoReceivingPermit` · 201 HELD_NOT_STARTED，只占接收预算，不产生实物 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-4602`（L4602） | E21a · `PoReceivingStart` · GR已在同事务准备原ReceiptIntent后调用 /receiving-permits/{E21.id}/start | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-4637`（L4637） | E21b · `PoReceivingPermit` · E21a成功返回；开始不等实收 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-4710`（L4710） | E22 · `PoReceivingCommitInput` · GR/WMS本地参与式真实模拟提交前调用PO守卫；不是新公开收货API | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-4765`（L4765） | E23 · `PoReceivingPermit` · GR同事务完成后许可状态；不直接修改Quality或AP | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-4857`（L4857） | E24 · `PoFulfillmentFact` · POST /internal/pur/po/v1/facts/receipt，真实模拟实收40 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-4912`（L4912） | E25 · `PoFactAck` · E24的200，履约版本1 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-4929`（L4929） | E26 · `PoFulfillmentView` · GET /orders/a0000000-0000-4000-8000-000000000001/fulfillment：40/0/0而非三项都40 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-5002`（L5002） | E27 · `PoFulfillmentFact` · POST /facts/acceptance：实际Quality/PUR验收40 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `line-5063`（L5063） | E28 · `PoFactAck` · E27的200，履约版本2 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `line-5080`（L5080） | E29 · `PoFulfillmentView` · 查询结果40/40/0 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `line-5159`（L5159） | E30 · `PoFulfillmentFact` · POST /facts/invoice：实际AP已POSTED的40分配，不是AP草稿 | 本卡未运行该完整场景。真实应付义务和财务纠正时复测。 | WP14-06 |
| `line-5226`（L5226） | E31 · `PoFactAck` · E30的200，履约版本3 | 本卡未运行该完整场景。真实应付义务和财务纠正时复测。 | WP14-06 |
| `line-5243`（L5243） | E32 · `PoFulfillmentView` · 查询结果40/40/40，保护量40不为120 | 本卡未运行该完整场景。真实应付义务和财务纠正时复测。 | WP14-06 |
| `line-5328`（L5328） | E33 · `PoSupplyProjection` · 同一谱系SupplyRevision2，预计剩余60而非PO100＋Receipt40 | 本卡未运行该完整场景。真实应付义务和财务纠正时复测。 | WP14-06 |
| `line-5385`（L5385） | 14.3 完整配方二：已收40，取消剩60及两种竞争 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `line-5393`（L5393） | C01 · `PoCancelInput` · POST /orders/a0000000-0000-4000-8000-000000000001/cancellations：不覆盖E32任何三量 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5428`（L5428） | C02 · `PoCancellationView` · 201取消草稿：内容60固定；未改变订单 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5480`（L5480） | C03 · `PoMutation` · POST /cancellations/a0000000-0000-4000-8000-000000000011/assess | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5488`（L5488） | C04 · `PoScopeAssessment` · 200评估60可取消，但不是量锁 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5524`（L5524） | C05 · `PoCancellationView` · 再次GET取得当前Cancel token | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5580`（L5580） | C06 · `PoApprovalSubmit` · POST /approvals，PO_CANCEL有自己明确审批 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5597`（L5597） | C07 · `PoApprovalView` · 202取消审批实例 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5621`（L5621） | C08 · `PoApprovalEvent` · 内部可信OA结果；不自动取消 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5650`（L5650） | C09 · `PoCancellationView` · GET取消，审批已由对应Submission查询可见；原提案内容不变 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5706`（L5706） | C10 · `PoCancellationApply` · POST /cancellations/a0000000-0000-4000-8000-000000000011/apply | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5720`（L5720） | C11 · `PoCancellationView` · 202：本地Hold60，尚未商业取消/源返额 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-5776`（L5776） | C11a · `PoCancellationWorkView` · GET /cancellations/{C11.id}/work：六项依赖均已登记，未回覆不是通过 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-6135`（L6135） | C12 · `PoCutoffRequest` · Worker→GR /purchase-receipt-cutoffs；guard3是Hold提交的真实工作输出 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-6161`（L6161） | C13 · `PoCutoffResult` · GR完整截止，Permit40已完成，无未决Permit | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-6190`（L6190） | C13a · `PoDependencyEvidenceSet` · 本例六项原条件证明齐后保存的固定选择集 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-6272`（L6272） | C13b · `PoCancellationWorkView` · GET工作当前READY，含六项明确结果；不是已经取消 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-6930`（L6930） | C14 · `PoCancellationView` · 最终锁下仍40、无在途；GET显示商业取消60已成立，源处置仍待证 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-6998`（L6998） | C14a · `PoCancellationApplication` · GET /cancellation-applications/{C14.appliedCancellationRef.id}：唯一最终事实 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7060`（L7060） | C14b · `PoSupplyProjection` · 同取消事务写出的Supply；因果指C14a而非提案 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7119`（L7119） | C15 · `PoFulfillmentView` · 有效订量40，原实收/验收/开票仍40 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7204`（L7204） | C16 · `PoSourceDispositionRequest` · Worker→Source，已执行PO消费的精确处置，不是软Claim释放 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7238`（L7238） | C17 · `PoSourceDispositionResult` · Source按真实政策已处理，PO只保存回执 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7265`（L7265） | C18 · `PoCancellationView` · GET最终取消回执；未宣称Finance/全订单结案 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7333`（L7333） | R01 · `PoFulfillmentFact` · 竞争A：在Hold/截止前已取得独立Permit的10，合法真实结果晚到 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-7392`（L7392） | R02 · `PoScopeAssessment` · 竞争A：原60不自动改50；原申请被拒/待新明确意图 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7443`（L7443） | R03 · `PoCancellationView` · 竞争A终态：未发生商业取消，不返额 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7499`（L7499） | R04 · `PoReceivingRequest` · 竞争B：C14取消先成立，新10申请许可 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-7523`（L7523） | R05 · `PoProblem` · 竞争B：拒新Permit，不制造库存事实 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-7540`（L7540） | R06 · `PoFulfillmentFact` · 竞争B异常支路：已发生但漏报的真实10，缺permit需保留异常证据 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-7597`（L7597） | R07 · `PoFulfillmentView` · 异常晚到后真实实收50/有效订量40，超执行10；其他两量未变 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7685`（L7685） | R08 · `PoDispositionConflict` · Source已处置后收到真实差异，向Source申请其权威保护/差异處置 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7723`（L7723） | R09 · `PoDispositionConflictResult` · Source尚未能确认最终处置，不能本地直接改R | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7740`（L7740） | 14.4 其他页面的完整请求形状 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `line-7744`（L7744） | A01 · `PoPreparationInput` · POST /preparations；独立Source授权，不假造RFQ来源 | 直接由已批准 PR 的两个原生份额形成 20 的准备单，无 RFQ 来源；正式用途由测试财务方明确登记。 | WP07-04 |
| `line-7805`（L7805） | A02 · `PoPreparationView` · 准备GET完整输入和真实生成draftLineId；原授权待解析 | 读取实际准备单，取得服务端 draftLineId 和版本，再校验同一来源并建单。 | WP07-04 |
| `line-7877`（L7877） | A03 · `PoPreparationPatch` · PATCH准备只改备注，输入缺省与null有区别 | 服务端有准备单修改和重新校验门。保留 A03 的缺省、显式 null 和仅改备注的逐字段回归。 | WP07-04 |
| `line-7886`（L7886） | A04 · `PoChangeInput` · POST changes；重置到E32未取消，已履约40留原Schedule | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-7982`（L7982） | A05 · `PoApplyChange` · 在A04已评估且已批准的独立Fixture里apply | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-8002`（L8002） | A06 · `PoCloseInput` · 独立Fixture：C18及必要Owner证据齐才建立close；不是财务close | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-8029`（L8029） | A07 · `PoFeedbackInput` · POST engineering-feedback：供应商停供只记来源反馈 | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `line-8059`（L8059） | A08 · `PoImpactRequest` · POST engineering/impact-requests，独立工程Fixture | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `line-8099`（L8099） | A09 · `PoImpactEvaluation` · 准确对象版本和水位，不是永久完整where-used | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `line-8129`（L8129） | A10 · `PoImpactAction` · POST engineering-impacts/{id}/execute，批准ECO准确范围 | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `line-8174`（L8174） | A11 · `PoSearch` · POST orders/search，默认有权OPEN范围 | 既有采购订单列表的 HTTP 字节已对照。A11 的新高级搜索及全部过滤条件没有按原数据复测。 | WP07-04 |
| `line-8195`（L8195） | A12 · `PoExportInput` · POST exports，导出筛选全部有权结果而非当前页 | 本卡未运行该完整场景。跨 Owner 撤权、乱序及未知结果恢复时复测。 | WP14-08 |
| `line-8220`（L8220） | A13 · `PoDownloadInput` · POST download-tickets，原凭证可读不等可对外披露 | 本卡未运行该完整场景。跨 Owner 撤权、乱序及未知结果恢复时复测。 | WP14-08 |
| `line-8234`（L8234） | A14 · `PoCommandFence` · 刷新丢原保存正文后仅封未执行本地命令；不用于PO创建/取消远端 | 已实测本地封闭命令、读门收窄／恢复及占用键 409；业务组撤销另有独立路径及证明。 | WP07-04 |
| `line-8244`（L8244） | A15 · `PoPage<PoListRow>` · 列表完整响应；状态各轴独立 | 订单单据、修订、回应与确认均可查询。A15 的新列表分页正文与全部状态轴保留逐项验收。 | WP07-04 |
| `line-8273`（L8273） | A16 · `PoChangeView` · A04成功后服务端生成Change ID；尚未应用 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-8381`（L8381） | A17 · `PoCloseView` · 关闭提案待取证，不默认CLOSED | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-8415`（L8415） | A18 · `PoExportView` · 导出已排队：无文件hash时不显示已下载 | 本卡未运行该完整场景。跨 Owner 撤权、乱序及未知结果恢复时复测。 | WP14-08 |
| `line-8428`（L8428） | A19 · `PoOperationView` · 工程反馈本地登记，等待PLM回执 | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `line-8442`（L8442） | A20 · `PoCommandObservation` · 查询未观察到本地命令；不证明原事务没有执行 | 按原键查询未命中与无权回完全相同的 404，未知提交用原键恢复。未观察不能作为来源释放依据。 | WP07-04 |
| `line-8454`（L8454） | A21 · `AdapterResult<CommercialCheckResult>` · 原币费用不能承接的能力检查，零PO副作用 | 价格与原币种随真实来源冻结；目标能力不足的 A21 独立请求与指定多币费用组合仍需复测。 | WP07-04 |
| `line-8503`（L8503） | A22 · `RevokeResultBody` · 上游RFQ fence在E03后只能TOO_LATE，不能抹去已建PO | 已建单后撤销组得到 TOO_LATE_EXECUTED，真实创建结果保留 SUCCEEDED 且可读。 | WP07-04 |
| `line-8520`（L8520） | A23 · `PoTechnicalRelease` · 技术发布接收完整输入；不是自动改旧PO | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `line-8553`（L8553） | A24 · `PoEngineeringReceipt` · 接收阶段只能RECEIVED，尚无AppliedReference | 本卡未运行该完整场景。工程影响及授权处置时复测。 | WP05-25 |
| `line-8574`（L8574） | A25 · `PoFulfillmentFact` · 原实收记录的有据后继更正：最新30不是40+30 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-8639`（L8639） | A26 · `PoFulfillmentFact` · 独立真实退回10；不是信用票据，收到后不自动重开10采购 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-8700`（L8700） | 14.4.1 REV1受影响链的追加完整例（不重编号E/C/R/A原例） | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |
| `line-8706`（L8706） | V01 · `PoSupplierResponseStatement` · 受信Owner对E14返回的精确接受链成员 | 可信供应商函件、接受序号及来源授权在同一确认链中核对，实际正例已执行。 | WP07-04 |
| `line-8732`（L8732） | V02 · `PoSupplierResponseStatement` · 同Schedule后继COUNTEROFFER，精确指向V01 | 定向响应头投影验证后继与分叉；真实订单测过后继撤回。原 COUNTEROFFER 数据另留验。 | WP07-04 |
| `line-8762`（L8762） | V03 · `PoSupplierResponseHead` · 记录V02后GET supplier-response-heads当前头 | 实际订单视图包含 responseHeads，分交期的缺口、重排和分叉另经单测。独立 Head API 的原响应留验。 | WP07-04 |
| `line-8793`（L8793） | V04 · `PoProblem` · 再用E16旧头执行新confirmation时409 | 当前头参与正式确认。原 V04 以旧头再提交的具体错误体、码和引用另留验。 | WP07-04 |
| `line-8810`（L8810） | P01 · `PoReceivingPermit` · 独立分支：E21b开始后技术Hold，GET原Permit | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-8901`（L8901） | P02 · `PoProblem` · 原量新commit被硬停拒绝；历史真实结果另接证 | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-8918`（L8918） | P03 · `PoNoReceiptProof` · GR查询原开始操作确实无效果后，才可close-no-effect | 本卡未运行该完整场景。采购到货和真实接收许可时复测。 | WP07-06 |
| `line-8941`（L8941） | W01 · `PoCommandResult` · A05 apply的202受理；此时NewRevision未生成 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-8961`（L8961） | W02 · `PoChangeWorkView` · GET W01.resultUrl，重启前后同一个工作记录 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-9271`（L9271） | W03 · `PoWorkResume` · POST /changes/{W02.changeId}/resume；原申请不改 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-9280`（L9280） | W04 · `PoDependencyResultInput` · GR原operationKey查询结果送内部dependency-results | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-9332`（L9332） | W04a · `PoDependencyEvidenceSet` · READY保存的精确证据集，3项当前头 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-9384`（L9384） | W05 · `PoChangeWorkView` · 同Work当前READY；仍待唯一最后事务 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-9751`（L9751） | W06 · `PoChangeApplication` · 最后事务生成唯一新Revision和两个Transfer的不可变结果 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-9788`（L9788） | W07 · `PoChangeWorkView` · GET work返回APPLIED；再resume也不会再转移 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-10161`（L10161） | D01 · `PoDependencyRequest` · 持久Supplier协议请求；原提案种子为空 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-10210`（L10210） | D02 · `PoDependencyResultInput` · 批准后才到的原条件同意 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-10257`（L10257） | D03 · `PoDependencyResultInput` · 同意的有权后继撤回；不是删除D02 | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-10308`（L10308） | D04 · `PoCancellationWorkView` · 查询同Work，当前WITHDRAWN，不存在Application | 本卡未运行该完整场景。订单变更、取消、截止与供应延期工作时复测。 | WP07-05 |
| `line-10463`（L10463） | 14.5 已声明的跨步骤字段绑定 | 本卡未运行该完整场景。跨仓来料、验收、库存与供给闭环时复测。 | WP14-04 |

## 必需修订

| 修订原编号 | 实际责任及剩余出口 |
|---|---|
| `DR-COM-PR-N01-AUTHORITY-VERSION::AC-W5-COM-01-P` | WP07-02。准备单用真实已批准 PR 的准确原版本和 Grant 建单；生产审批事实与转单在 WP07-02 接入。 |
| `DR-COM-PR-N01-AUTHORITY-VERSION::AC-W5-COM-01-N` | WP07-02。站点、买方、份额版本和数量在最终门核对；未授权及陈旧 N01 全向量由双方合验。 |
| `DR-COM-PR-N01-AUTHORITY-VERSION::AC-W5-COM-01-R` | WP07-02。已执行份额保留历史。原键恢复、来源撤权及其恢复已分项测，原 N01 跨 Owner 组合留验。 |
| `DR-COM-SUB-COST-RECEIPT-VS-ACCEPTANCE::COM-SUB-COST-RECEIPT-VS-ACCEPTANCE-POS` | WP07-12。PO 提供原订单、分交期及已执行份额。委外成本按真实接收与验收两种事实区分，联合入口由 WP07-12 验收。 |
| `DR-COM-SUB-COST-RECEIPT-VS-ACCEPTANCE::COM-SUB-COST-RECEIPT-VS-ACCEPTANCE-NEG` | WP07-12。PO 提供原订单、分交期及已执行份额。委外成本按真实接收与验收两种事实区分，联合入口由 WP07-12 验收。 |
| `DR-COM-RFQ-PR-SOURCE-STATE-ADAPTER::COM-RFQ-PR-SOURCE-STATE-ADAPTER-POS` | WP07-04、WP14-08。RFQ 实际组读取已建 PO 行及终态；PR 份额在同事务转为 EXECUTED。完整来源覆盖须由 PR Owner 取得，待 WP07-02／WP14-08 合验。 |
| `DR-COM-RFQ-PR-SOURCE-STATE-ADAPTER::COM-RFQ-PR-SOURCE-STATE-ADAPTER-NEG` | WP07-04、WP14-08。第二份额失败后仍 PROTECTED；试图用缺份额的停止凭证被拒。原 PR 处置和跨域迟到矢量继续留验。 |
| `DR-COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION::COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION-POS` | WP07-06。PO 侧保留原商业版本与分交期。GR 复合采用的原始来源范围、回退及负向越界由 WP07-06 收口。 |
| `DR-COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION::COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION-NEG` | WP07-06。PO 侧保留原商业版本与分交期。GR 复合采用的原始来源范围、回退及负向越界由 WP07-06 收口。 |

## RFQ 前卡接续

台账列出 58 条接续；WP07-03 的 case-audit.json 另按编号暂挂 71 条治理积压。治理积压保留前次卡的补卡主题和原断言。

| 类别 | 原编号 | 前卡原文及原表行 | 本卡实测及剩余出口 |
|---|---|---|---|
| 接续 | `MD-AC41` | 同Grant放入不同组；两个各80争100（前卡映射 51） | 实测准确 Grant、两份额回滚、60／40 和原组唯一消费。两个 80 争 100 等指定输入按原编号保留。 |
| 接续 | `MD-AC42` | 两来源准备第一成功第二拒绝（前卡映射 52） | 实测准确 Grant、两份额回滚、60／40 和原组唯一消费。两个 80 争 100 等指定输入按原编号保留。 |
| 接续 | `MD-AC43` | 目标不支持零价/累进/费用币种但其他字段合法（前卡映射 53） | 实际冻结原货款、费用、价格分段、采购税和汇率。该行的原数据、能力变化及负向组合仍需完整比对。 |
| 接续 | `MD-AC50` | 原组终态拒绝后同键重放，再完整fence+新授权后继（前卡映射 60） | 保留原订单和稳定原键。上游封闭、合法后继、正式变更／取消及其来源处置按原用例留验。 |
| 接续 | `MD-AC52` | 停止先赢Owner效果锁 vs 创建先赢（前卡映射 62） | 保留原订单和稳定原键。上游封闭、合法后继、正式变更／取消及其来源处置按原用例留验。 |
| 接续 | `REV1-AC13` | 只有供应商固定promisedDate=2026-10-08、leadDays=null；需求日2026-10-15为REQUESTED（前卡映射 88） | 实测真实接受时点／冻结版本、工作日和日期冲突。原例完整 RFQ 至供给回读的对应断言保留。 |
| 接续 | `REV1-AC14` | 来源“PO确认后5个工作日”，尚无PO确认；目标支持相对未定锚点（前卡映射 89） | 实测真实接受时点／冻结版本、工作日和日期冲突。原例完整 RFQ 至供给回读的对应断言保留。 |
| 接续 | `REV1-AC15` | 同上但目标只支持必填固定日期或丢失freightResponsibility/calendarRef（前卡映射 90） | 实测真实接受时点／冻结版本、工作日和日期冲突。原例完整 RFQ 至供给回读的对应断言保留。 |
| 接续 | `REV1-AC16` | 日历夹具v1和指定锚点09-29，5工作日；随后系统有另一“当前v2”日历（前卡映射 91） | 实测真实接受时点／冻结版本、工作日和日期冲突。原例完整 RFQ 至供给回读的对应断言保留。 |
| 接续 | `REV1-AC17` | 固定日10-09且相对条款按已知锚点算10-08，source jointInterpretation=SAME_DATE（前卡映射 92） | 实测真实接受时点／冻结版本、工作日和日期冲突。原例完整 RFQ 至供给回读的对应断言保留。 |
| 接续 | `REV1-AC18` | 需求HARD10-07，承诺10-08；另测HARD但未来PO锚点未定；再测REQUESTED10-07（前卡映射 93） | 实测真实接受时点／冻结版本、工作日和日期冲突。原例完整 RFQ 至供给回读的对应断言保留。 |
| 接续 | `REV1-AC19` | 目标PO真实已建，执行回执缺deliverySnapshotHash或提供不同hash（前卡映射 94） | 实测真实接受时点／冻结版本、工作日和日期冲突。原例完整 RFQ 至供给回读的对应断言保留。 |
| 接续 | `REV1-AC24` | 按§14.2执行E01～E46，所有bindings取实际前响应并做DTO校验（前卡映射 99） | RFQ 原组与实际订单已联验。逐响应绑定、DTO 校验及采购到货与供给的完整联验暂挂 WP14-04，撤权、迟到及未知结果向量暂挂 WP14-08。 |
| 接续 | `REV1-AC26` | J37来源asOf14:00、外层响应查询asOf；J42规划时尚未消费，授权量100（前卡映射 101） | RFQ 原组与真实订单、可读原回执已有联验；本条其他独立期望继续保留至对应领域联验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-TC101` | 前置：授权PR-X v1 L1，100EA，技术版R1，合法Supplier；操作：ACT101/102/103；预期：RFQ修订与全部源份额固定，邀请逐家回执；PR消费量未因询价增加（前卡映射 107） | RFQ 原组与真实订单、可读原回执已有联验；本条其他独立期望继续保留至对应领域联验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-TC406` | 前置：旧价已被PO冻结，新价发布或旧价停止未来使用；操作：ACT403/404/ACT003；预期：历史PO价不变化；现时解析反映新资格，历史解析按原快照（前卡映射 136） | 保留原订单和稳定原键。上游封闭、合法后继、正式变更／取消及其来源处置按原用例留验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-TC501` | 前置：当前合法源、报价、选择应用、技术、商业条件与Owner合同齐，100EA授权；操作：ACT501/502；预期：冻结依据和稳定组Key；显示Owner实际PO/行回执后才为SUCCEEDED，不能声称PO已确认（前卡映射 139） | 实际冻结原货款、费用、价格分段、采购税和汇率。该行的原数据、能力变化及负向组合仍需完整比对。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-TC502` | 前置：选择后报价到期或源v1变v2，旧依据未提交；操作：ACT502；预期：ERR501阻断新提交；已发生结果仍可按原键查询（前卡映射 140） | RFQ 原组与真实订单、可读原回执已有联验；本条其他独立期望继续保留至对应领域联验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-TC503` | 前置：同供应商两行币种不同或报价币种不同于Supplier默认币种；操作：ACT501/502；预期：按Owner已批策略拆组/拒绝；原币种不丢，不把原单价按默认币种解释（前卡映射 141） | 实际冻结原货款、费用、价格分段、采购税和汇率。该行的原数据、能力变化及负向组合仍需完整比对。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-TC504` | 前置：两并发依据各拟消费80EA，总授权100EA；操作：ACT502并发夹具；预期：Owner原子裁定不累计消费160；失败方ERR502或明确未决，非页面计算保证（前卡映射 142） | 实测准确 Grant、两份额回滚、60／40 和原组唯一消费。两个 80 争 100 等指定输入按原编号保留。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-TC505` | 前置：两供应商组：G1已建PO-A，G2业务拒绝（继承H14/SC06场景）；操作：ACT502/504；预期：PARTIAL_SUCCESS；G1只返回原PO-A，G2按合法依据处理，整批不重建（前卡映射 143） | RFQ 原组与真实订单、可读原回执已有联验；本条其他独立期望继续保留至对应领域联验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC001` | 前置：G-XY原子清单X100EA/Y200KG、两条源责任与明确PO行映射，Owner全部创建成功；操作：OP038、OP045收完整成功；预期：按X100EA/Y200KG分别记录贡献；组头仅SUCCEEDED和清单身份，不写consumed300（前卡映射 152） | RFQ 原组与真实订单、可读原回执已有联验；本条其他独立期望继续保留至对应领域联验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC002` | 前置：同组两个不同Item均用EA，各授权X100/Y200；操作：OP034展示并尝试以Y余量补X超量；预期：分别检查源责任，禁止因单位同名合为300可互换量；超X返回ERR05（前卡映射 153） | RFQ 原组与真实订单、可读原回执已有联验；本条其他独立期望继续保留至对应领域联验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC005` | 前置：G-XY选择ATOMIC_MANIFEST，Owner在提交前发现Y不合法且明确整组终态拒绝/fence；操作：OP038；预期：X/Y均无新消费，组REJECTED_TERMINAL；不得在失败后拆X另用旧Key执行（前卡映射 156） | 保留原订单和稳定原键。上游封闭、合法后继、正式变更／取消及其来源处置按原用例留验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC006` | 前置：成功回执声称G-XY成功但仅有X行，Y遗漏；操作：OP045；预期：CONTRACT_VIOLATION/ERR10；保存线索、不标组成功、不释放Y未决、不重建（前卡映射 157） | RFQ 原组与真实订单、可读原回执已有联验；本条其他独立期望继续保留至对应领域联验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC009` | 前置：两意图各拟买80EA、共享源可用100；仅有只读余额，Owner原子受理合同未具备；操作：OP034后OP038；预期：预检不是预留；OP038因合同缺证阻断，不宣称两个观察100保证并发（前卡映射 160） | RFQ 原组与真实订单、可读原回执已有联验；本条其他独立期望继续保留至对应领域联验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC022` | 前置：零价条款和允许政策夹具齐，但旧PO适配器将UnitPrice0回退价表；操作：OP038适配预检；预期：兼容门硬阻断该路径，不静默用其它价；历史0作为明确值保留（前卡映射 173） | 实际冻结原货款、费用、价格分段、采购税和汇率。该行的原数据、能力变化及负向组合仍需完整比对。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC037` | 前置：原组REJECTED_TERMINAL且fence有效，调用同键同内容；操作：OP041；预期：仅回原拒绝，不进入“重试直到成功”；提供合法后继入口说明（前卡映射 188） | 保留原订单和稳定原键。上游封闭、合法后继、正式变更／取消及其来源处置按原用例留验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC038` | 前置：原终态拒绝/fence和相关份额再授权齐，新依据可复验；操作：OP042；预期：新意图有PredecessorGroupKey/证据/新Key，状态DRAFT并重走后续门；旧拒绝不改写（前卡映射 189） | 保留原订单和稳定原键。上游封闭、合法后继、正式变更／取消及其来源处置按原用例留验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC045` | 前置：Owner先串行受理撤销并生成NO_EFFECT终态/fence，旧提交稍后到达；操作：OP043/044后OP038原键；预期：旧提交返回同取消结论；只有Owner量处置快照可反映返额，不执行新PO（前卡映射 196） | 保留原订单和稳定原键。上游封闭、合法后继、正式变更／取消及其来源处置按原用例留验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC046` | 前置：Owner先提交PO，随后收到撤销申请；操作：OP043/044；预期：原SUCCEEDED保持，撤销TOO_LATE_EXECUTED；不减C，真实PO取消另行处理（前卡映射 197） | 保留原订单和稳定原键。上游封闭、合法后继、正式变更／取消及其来源处置按原用例留验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC062` | 前置：候选依据尚缺真实Owner原子清单合同；草稿内容可保存；操作：OP034/035再OP037；预期：预检无占用；草稿可留缺口；释放阻断，不能把冻结/预检当释放成功（前卡映射 213） | 实际冻结原货款、费用、价格分段、采购税和汇率。该行的原数据、能力变化及负向组合仍需完整比对。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC081` | 前置：PO依据已经Frozen=true，客户端改group成员/币种再用原hash/Key提交；操作：OP036/038；预期：ERR03/05/07；清单不可变，需合法后继内容；旧未知不准新键绕过（前卡映射 232） | 保留原订单和稳定原键。上游封闭、合法后继、正式变更／取消及其来源处置按原用例留验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC010` | 前置：CanonicalGroupIntent G已登记同manifest，首次请求结果未知；操作：客户端以另一个OperationKey提交相同G/内容；预期：有权别名解析到原G，查询/续作同一效果；不新增Claim/PO；同G异内容则冲突（前卡映射 247） | RFQ 原组与真实订单、可读原回执已有联验；本条其他独立期望继续保留至对应领域联验。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC011` | 前置：同SourceShareGrant S60出现在G1/G2两份manifest；操作：两组并发请求保护；预期：SourceOwner同份额竞争至多一份有效Claim；另一组拒绝/返回占用引用，不因新GroupKey消费两次（前卡映射 248） | 实测准确 Grant、两份额回滚、60／40 和原组唯一消费。两个 80 争 100 等指定输入按原编号保留。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC012` | 前置：同源A100，有权不交叠S60与S40，均同一供应商且合法分批范围；操作：G60/G40各走N3～N6；预期：两笔可成立且合计100；不按同PR一刀切去重，不把此例当同行多供应商D01获批（前卡映射 249） | 实测准确 Grant、两份额回滚、60／40 和原组唯一消费。两个 80 争 100 等指定输入按原编号保留。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC013` | 前置：两份各80的新授权申请竞争同源实际R100，客户端均读到R100；操作：并发N4来源受理；预期：不允许有效保护/消费160；SourceOwner裁定失败/未决一方，本地观察非锁量（前卡映射 250） | 实测准确 Grant、两份额回滚、60／40 和原组唯一消费。两个 80 争 100 等指定输入按原编号保留。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC014` | 前置：一个ATOMIC_MANIFEST含两来源；第一Owner准备Claim成功，第二Owner拒绝；操作：N4部分成功，尝试N5，随后恢复；预期：N5禁入，不创建部分PO；先封原组全部执行路径，逐项清理准备Claim；清理未知保持对应P（前卡映射 251） | 实测准确 Grant、两份额回滚、60／40 和原组唯一消费。两个 80 争 100 等指定输入按原编号保留。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC023` | 前置：商品120CU_A，比较币CU_B且FX2，费用30CU_B；目标只支持CU_A货款，费用承接未确认；操作：OP036/038商业映射检查；预期：270CU_B只作比较，不作为270CU_A采购价；目标费用能力缺失阻断新效果，不用Supplier默认币或丢费用（前卡映射 260） | 实际冻结原货款、费用、价格分段、采购税和汇率。该行的原数据、能力变化及负向组合仍需完整比对。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC024` | 前置：已批准选择为PROGRESSIVE前100×12+20×10；目标仅decimal单价，无明确等价适配合同；操作：形成目标商业payload；预期：BLOCKED，不偷偷用整量1200或平均价凑1400；原条款/选择可读，待Owner能力而非试写PO（前卡映射 261） | 实际冻结原货款、费用、价格分段、采购税和汇率。该行的原数据、能力变化及负向组合仍需完整比对。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC025` | 前置：D02允许零价仅为POLICY_FIXTURE；一行明确0，另一行null；旧消费者非正值回退价表；操作：最晚商业承接预检；预期：0有证也是独立值但该适配器不能启用；null仍缺价，均不通过另取价默改原条件（前卡映射 262） | 实际冻结原货款、费用、价格分段、采购税和汇率。该行的原数据、能力变化及负向组合仍需完整比对。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC040` | 前置：预检时适配版本A能保留商业条款；冻结后目标换成能力不足的B，原价未变；操作：OP038新效果前核AdapterVersion/TargetPayloadHash；预期：阻断新执行而非使用旧预检；原未知组仍查原Key不改负载，已成功历史不重新解释（前卡映射 277） | 实际冻结原货款、费用、价格分段、采购税和汇率。该行的原数据、能力变化及负向组合仍需完整比对。 |
| 接续 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC041` | 前置：两决定ScopeId文本不同但实际SourceShare/范围有交集，均基于旧绑定；缺有权不交叠映射；操作：OP026/038试图并行生效/消费；预期：不以名字不同证明独立；交叠原子范围串行裁决或缺证阻断；既有审批历史保留，不开第二份矛盾绑定或预算（前卡映射 278） | RFQ 原组与真实订单、可读原回执已有联验；本条其他独立期望继续保留至对应领域联验。 |
| 接续 | `line-1799` | 14.2 E2E-01：逐响应绑定的连续请求及预期事实（v1.1）（前卡映射 284） | 已运行 RFQ 到 PO 原件链。E01～E46 按 REV1-AC24 分别暂挂 WP14-04 和 WP14-08。 |
| 接续 | `line-1992` | E23 · 请求来源Owner给分配授权身份（前卡映射 307） | 真实 PR 授权由 PR Owner 裁决；批准事实为模拟。 |
| 接续 | `line-1998` | E24 · 读取准确Grant与未占量观察（前卡映射 308） | 原生明细、Grant、数量、版本经当前读门。 |
| 接续 | `line-2040` | E31 · 按返回分配ID生成依据草稿（前卡映射 315） | 按真实分配行保存 RFQ 依据草稿。 |
| 接续 | `line-2046` | E32 · 读取依据草稿（前卡映射 316） | 读回真实依据草稿。 |
| 接续 | `line-2052` | E33 · 冻结所有商业和交付条款（前卡映射 317） | 冻结两行价格、费用及交付快照。 |
| 接续 | `line-2058` | E34 · 读取冻结内容及完整manifest/hash（前卡映射 318） | 核对组原清单、数量、102.0000 商业合计和摘要。 |
| 接续 | `line-2064` | E35 · 释放依据使用资格（前卡映射 319） | 释放原依据后再提交来源组。 |
| 接续 | `line-2070` | E36 · 读回释放后basis token（前卡映射 320） | 后续提交使用放行后的 basis 版本。 |
| 接续 | `line-2076` | E37 · 读取真实组token，不把basis token代入group（前卡映射 321） | 组版本取自真实读回，不使用 basis 版本。 |
| 接续 | `line-2082` | E38 · 提交原组登记执行意图（前卡映射 322） | 在 RFQ 登记实际执行意图。 |
| 接续 | `line-2088` | E39 · Worker取得全份额来源保护（适配器契约）（前卡映射 323） | PR 两份同时保护，第二份失败实测整组回滚。正式来源保护的转单接入暂挂 WP07-02。 |
| 接续 | `line-2094` | E40 · Worker调用PO Owner；夹具在commit后丢弃响应（前卡映射 324） | 实际 PO 创建后丢失应答经原键恢复。后台投递遇提交未知的联验暂挂 WP14-08，投递器实施待立补充卡。 |
| 接续 | `line-2100` | E41 · 原组查询恢复已提交结果，不重建（前卡映射 325） | 真实 HTTP RFQ 组查询读回两行已建 PO；不再占用来源。 |
| 接续 | `line-2130` | E46 · 最终查询原组六轴（前卡映射 330） | 真实 PO 执行结果已回填；来源完整处置、取消和最终关系仍保留。 |
| 治理暂挂 | `MD-AC02` | 新增JSON夹带tenantId/status，或同名属性两次（前卡映射 12） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC03` | requestedQty用数值100或科学计数文本1e2，超scale6（前卡映射 13） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC04` | Rfq草稿仅标题/空行，随后发行（前卡映射 14） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC05` | 两人同version修改不同草稿字段（前卡映射 15） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC06` | 草稿改变Site/Buyer但没rootExpectedVersion（前卡映射 16） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC09` | 创建事务写SourceLink失败（前卡映射 19） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC14` | v1有效，创建/弃置v2草稿（前卡映射 24） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC15` | 只替代X scope的正式v2，Y不相关（前卡映射 25） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC17` | 未邀供方或错误Revision/Line报价（前卡映射 27） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC18` | 被邀方真实报价有NULL价/UNKNOWN费用；与明确0价对照（前卡映射 28） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC19` | 真实报价v2收录，v1明确未撤回（前卡映射 29） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC20` | NO_END有明示/政策与缺日期两组（前卡映射 30） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC26` | MARKET无PR但评价量120，随后试release（前卡映射 36） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC27` | 一source行分两Supplier，或复制RFQ行分开选（前卡映射 37） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC29` | v1审批待应用，v2只有DRAFT未替代（前卡映射 39） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `MD-AC53` | 追溯Stop晚到且只含X（前卡映射 63） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `REV1-AC01` | 创建两份supplierQuoteNo=null、replacementVoucherRef=null草稿，Idempotency-Key不同（前卡映射 76） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `REV1-AC02` | UNBOUND草稿先填QA-001，再PATCH QA-002并正式record（前卡映射 77） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `REV1-AC03` | 两个Family草稿用相同Tenant/Rfq/Supplier/编号并发record（前卡映射 78） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `REV1-AC04` | 同voucherId分别来自FILES-A和FILES-B；另测FILES-A同id的新version（前卡映射 79） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `REV1-AC05` | 已绑定QA-001族的后继DRAFT改成QA-002；原RECORDED也尝试PATCH（前卡映射 80） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `REV1-AC06` | QuoteSuccessor缺respondsToRevisionId，再传null，再传另一RFQ修订（前卡映射 81） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `REV1-AC25` | 同RFQ两个不同资源各局部AuditSeq=1，并发写审计后查history；再加迟到源事件（前卡映射 100） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC102` | 前置：市场议价草稿，无正式源授权；操作：ACT101后尝试ACT501；预期：草稿可存；转PO依据释放ERR101，不制造PR（前卡映射 108） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC104` | 前置：已发RFQ v1；请求改数量100→120；操作：ACT102/104；预期：原版不可覆盖；新DRAFT v2保留差异；仅新草稿不使旧比较/选择失效。真正替代按准确范围、前驱与生效政策另行控制，无关范围保留。（前卡映射 110） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC107` | 前置：RFQ已发，有历史报价与一组未决转换；操作：ACT105再ACT106；预期：撤回修订和终止目的分开；禁新使用，保留报价/未决查询，不自行取消PO（前卡映射 113） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC108` | 前置：截止时点已过，或旧技术版被源Owner改版；操作：ACT103；预期：ERR102或ERR103；草稿保留，要求新证据/修订，不静默延长截止（前卡映射 114） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC201` | 前置：被邀V-A报价号Q1 v1，RFQ修订一致，部分行NO_BID；操作：ACT202；预期：收录完整原文/代录身份；缺报行不是0；有效性逐行展示（前卡映射 115） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC202` | 前置：Q1 v1已被比较引用；新单价形成Q1 v2；操作：ACT203；预期：两版并存且链接；旧比较仍指v1，不能静默用v2改过去选择（前卡映射 116） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC203` | 前置：报价来自未邀V-X或行L99不属于RFQ；操作：ACT202；预期：ERR201；不成为可选报价；不得以名称相似自动映射（前卡映射 117） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC204` | 前置：priceBasisQty=0、负价或阶梯重叠；操作：ACT202；预期：ERR202；暂存可标缺项，正式有效报价不产生（前卡映射 118） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC205` | 前置：供应商替代料I-B，工程适用证据缺失；操作：ACT202后ACT302；预期：原始报价可存；ERR203阻断选择，不用采购理由替技术批准（前卡映射 119） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC207` | 前置：建议区间[from,to)，评估时点=to；操作：ACT301/302；预期：EXPIRED、ERR204，不参与有效候选；日期边界Owner未批则BLOCKED而非猜测（前卡映射 121） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC303` | 前置：两个候选金额交期均同，策略无额外优先项；操作：ACT301/302；预期：并列而非SupplierId决定；人工选择需理由，不自动选第一（前卡映射 125） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC304` | 前置：同一行100EA拟分A60+B40；本基线已选择一行一家，同行多供方扩展不启用。；操作：ACT302；预期：ERR304；已有一行一家能力不被解释为同行多家授权（前卡映射 126） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC305` | 前置：已批准同行多家夹具；分配后B MOQ50EA但分40；操作：ACT302；预期：ERR302；要求重分配/重新询价，不静默加购10；档位按每家实际量重算（前卡映射 127） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-TC308` | 前置：低价候选已过期；用户试图强选；另一有效非最低有正当理由；操作：ACT302/303；预期：过期硬拒绝；有效非最低按审批政策及理由可送审，不能例外绕技术门槛（前卡映射 130） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC021` | 前置：上例市场推荐仍无正式来源/采购选择；操作：OP037；预期：ERR04；canReleasePo=false，不创建PR，不将评价量升为采购额度（前卡映射 172） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC024` | 前置：v1发行、选择/依据仍合法，新建v2草稿改量100→120；操作：OP012/007；预期：v2只影响CandidateDiff；v1不STALE、不停止可用性（前卡映射 175） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC025` | 前置：上例v2从未发行，v1仍无真实失效；操作：OP046弃稿；预期：v2ABANDONED，v1与此前同效力，不制造“恢复批准”（前卡映射 176） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC026` | 前置：有效选择引用比较S1；用户对同报价另试数量并保存S2；操作：OP021/022；预期：S2显示试算或新快照，不修改ActiveDecisionBinding/S1（前卡映射 177） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC027` | 前置：在不改冻结商业字段的附加注释中更正内部拼写；操作：有权附加注释后OP004；预期：商业价/交期/数量及原审批效力不变；注释有独立审计；不可用备注名义偷改价（前卡映射 178） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC028` | 前置：POLICY_FIXTURE允许逐范围替代；v2只替代v1行X，Y独立未变化；操作：OP009发行合法manifest；预期：X未来使用按新范围控制，Y旧选择不误停；原v1原文仍在；缺manifest时v2发出拒绝（前卡映射 179） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC029` | 前置：正式收录报价v2，但供应商明确v1在原范围仍有效，未撤回；操作：OP018/017；预期：旧选择仍固定v1；提示新报价但不自动换价/停v1（前卡映射 180） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC030` | 前置：有权供应商撤回v1行X即刻生效，另有未批准v2草稿；操作：OP019后新OP024/036；预期：X新使用立即阻断，不等v2批准；旧X报价/PO历史可读（前卡映射 181） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC032` | 前置：某技术用途/Site资格已真实撤销且有可信时点；操作：OP036；预期：相应新冻结被阻断，即使RFQ修订仍草稿；不推全部RFQ失效（前卡映射 183） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC059` | 前置：已应用选择有一成功组和一未决组；操作：OP027撤回选择；预期：停止该范围新使用，旧决定/PO保留，未决组仍可查，不能删除或返量（前卡映射 210） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC063` | 前置：已邀供应商真实响应可核，有商业缺项，尚未发生任何收货；操作：OP015/017；预期：可保存/收录原报价事实并标不可用缺项；不要求未来QC结果，不填PASS（前卡映射 214） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC064` | 前置：v1审批待应用，新v2仅DRAFT，未存在正式ReplacementIntent；v1当前所有门仍满足；操作：OP026应用v1可信批准；预期：v1可按原意图应用，不因最大草稿版本是v2就STALE；不创建PO（前卡映射 215） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC070` | 前置：普通询价活动适用技术/披露条件齐，没有尚未发生的未来收货QC；操作：OP009；预期：DP07不成为要求未来QC先存在的循环前提；只发行询价，不自动免检或PASS（前卡映射 221） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC072` | 前置：限定Site S-A的技术偏离到期，S-B另一合法依据不相关；操作：OP036；预期：S-A相应新动作拒绝，不扩展到S-B；不自行解除/生成Quality结果（前卡映射 223） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R02-TC079` | 前置：报价暂存v1 token已被他人修改，代录者提交旧token的新内容；操作：OP016；预期：ERR02；不覆盖最新草稿，不借正式收录跳过并发检查（前卡映射 230） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC031` | 前置：原v1合法待应用或已有效，新v2只有DRAFT/WHAT_IF且无替代意图；操作：保存/弃置候选，查询/合法应用原v1；预期：不改原ActiveBinding/前驱，不以最高草稿版判旧审批失效；继承R02对TC104/306的准确解释（前卡映射 268） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `PD01-B-RFQ-PUR-RFQ-01-R03-TC032` | 前置：POLICY_FIXTURE允许逐范围替代，X/Y合法独立scope，新manifest只替X；操作：正式发行/应用新X并继续查看Y；预期：只更新X控制和绑定；Y仍按旧有权依据；同源预算另经CT04，不能据scope不同免核量（前卡映射 269） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1860` | E01 · 读取当前选项，确认站点与真实/模拟接入状态（前卡映射 285） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1866` | E02 · 新建询价草稿（前卡映射 286） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1872` | E03 · 从创建响应读回修订并取得根/行身份（前卡映射 287） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1890` | E06 · 发行前重新读当前草稿token（前卡映射 290） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1896` | E07 · 独立发行预检（前卡映射 291） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1902` | E08 · 正式发行（前卡映射 292） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1926` | E12 · 创建报价A独立未绑定草稿（前卡映射 296） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1932` | E13 · 读回报价A草稿的Family/行/token（前卡映射 297） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1938` | E14 · 首次正式收录报价A并原子绑定族（前卡映射 298） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1944` | E15 · 读回已录报价A，保留来源版本（前卡映射 299） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1950` | E16 · 创建报价B独立未绑定草稿（前卡映射 300） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1956` | E17 · 读回报价B草稿的Family/行/token（前卡映射 301） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1962` | E18 · 首次正式收录报价B并原子绑定族（前卡映射 302） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-1968` | E19 · 读回已录报价B，保留来源版本（前卡映射 303） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-2004` | E25 · 保存采购选择草稿（前卡映射 309） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-2010` | E26 · 读回可供下一步使用的SavedAllocation ID（前卡映射 310） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
| 治理暂挂 | `line-2034` | E30 · 读取实际应用结果与新资源token（前卡映射 314） | 按原询价域补卡暂挂，保留 WP07-04 治理跟踪。 |
