# WP07-05 原验收与修订对照

依据 [原验收目录](../../assessments/20261011/catalogs/operations.json) 的 /targets/9，原件摘要为 15edbc1dfe25be7ff9450c0c15de39a16e3141801194824bda54a35970289216。每一行的链接定位到前卡对照中的同一原文。交付报告列明本轮实际运行结果。表中分项只表示所列断言，原配方未逐字重放。

A 为 40／60、原许可封闭、提交应答丢失、撤权及迟到到货。B 为已收先行、延期和未来交期变更。C 为单据回执与组件恢复。D 为迁移和授权。E 为取消后迟报实收，F 为部分取消后剩余额度收货，G 为收货与取消的毫秒边界。各用例全名及原件见 [交付记录](DELIVERY.md)。

## 124 条原 AC

| 原编号与原文行 | 原断言或配方 | 本卡覆盖及出口 |
|---|---|---|
| [PO-AC01](../WP07-04/AC-MAPPING.md#L7) L10566 | E02完整RFQ组，全部Claim/同库守卫真实模拟满足，一个PO头/全行/逐源映射，E03带真实生成ID，文书DRAFT，未Supplier确认、无合格Supply | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC02](../WP07-04/AC-MAPPING.md#L8) L10567 | E02同CanonicalGroup/同manifest换运输Key并发两实例，至多一个创建，第二回原Receipt或PENDING后原结果，无第二SourceUse/编号/PO | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC03](../WP07-04/AC-MAPPING.md#L9) L10568 | E03成功后同业务组改Currency/Quantity再execute，409 PO_CREATION_CONTENT_CONFLICT，原单原价/原hash不变 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC04](../WP07-04/AC-MAPPING.md#L10) L10569 | ATOMIC_MANIFEST两行，其中一行技术/来源非法，全组不建，不能创建第一行再称部分PO成功 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC05](../WP07-04/AC-MAPPING.md#L11) L10570 | 创建事务在最后Receipt或Audit写入异常，订单/行/Source最终使用同事务回滚，commit无法确认按原Key查，不直接新建 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC06](../WP07-04/AC-MAPPING.md#L12) L10571 | 数据库commit成功后丢HTTP响应，原query回E03，RFQ补链不调用第二次Source Claim/创建 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC07](../WP07-04/AC-MAPPING.md#L13) L10572 | 两组各80使用同源100，或同Grant进入不同RFQ/nonRFQ入口，Source父预算/份额裁决不允许消费160，本地拒冲突不能只靠读R100 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC08](../WP07-04/AC-MAPPING.md#L14) L10573 | Source只部分Claim成功，另一来源未决，不进入正式创建，UNKNOWN保护保留，封原组后才能逐份额清理 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC09](../WP07-04/AC-MAPPING.md#L15) L10574 | 120CUA＋30CUB原费用，目标只支持单币裸decimal，A21 supported=false，无PO，不把270比较币当CUA金额或丢费用 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC10](../WP07-04/AC-MAPPING.md#L16) L10575 | 明确0价vsnull，旧消费者会非正价回退价表，受控0必须原样可承接才创建，null不补0，不能静默改为另一价格 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC11](../WP07-04/AC-MAPPING.md#L17) L10576 | PROGRESSIVE前100×12后20×10与ALL_UNITS120×10，分别1400与1200，记录原mode/分段，不用平均价假等价 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC12](../WP07-04/AC-MAPPING.md#L18) L10577 | 原TargetLine相对确认后5日，创建尚无确认，DeliverySnapshot.anchorDate/resolvedDate为null，回执hash等于原快照，无今天默认日期 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC13](../WP07-04/AC-MAPPING.md#L19) L10578 | 创建后查原Receipt与deliveryEvidenceRef，返回原商业/DeliverySnapshot，当前默认Supplier/Calendar变动不改初始hash | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC14](../WP07-04/AC-MAPPING.md#L20) L10579 | 上游fence先于execute，完整原manifest/路径均可核，持久CANCELLED_NO_EFFECT，迟到execute不建，Source释放另取其Owner凭证 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC15](../WP07-04/AC-MAPPING.md#L21) L10580 | 上游fence在E03真实PO之后，A22 TOO_LATE_EXECUTED，原创建仍SUCCEEDED，取消PO须正式§8流程 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC16](../WP07-04/AC-MAPPING.md#L22) L10581 | group未观察且原manifest/路径证据取不到，UNKNOWN/NOT_OBSERVED，无空份额fence，不授新组采购许可 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC17](../WP07-04/AC-MAPPING.md#L23) L10582 | A01无RFQ准备，SourceRef真实授权20，可保存，解析来源与商业齐后按Source规范身份建单，不伪造RFQ ID | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC18](../WP07-04/AC-MAPPING.md#L24) L10583 | A01仅manual标签/无Source授权，尝试create-order，草稿可存、正式创建BLOCKED，无PO/Grant/Claim被发明 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC19](../WP07-04/AC-MAPPING.md#L25) L10584 | preparation验证后改Supplier/Qty或先前version过时，清旧校验指针或409，旧ValidatedHash不能继续建立 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC20](../WP07-04/AC-MAPPING.md#L26) L10585 | 同实际Source授权/Grant换PreparationId再建，注册/源守卫识别同业务，不因另一准备ID二次采购 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC21](../WP07-04/AC-MAPPING.md#L27) L10586 | D01 RFQ同源一家，另有合法PR不同行多Supplier，RFQ范围严格保留，不把RFQ限制扩大成禁止所有PR合法分组 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC22](../WP07-04/AC-MAPPING.md#L28) L10587 | E05送审后PoRevision状态token变、内容不变，SubjectBusinessRevision/Hash仍匹配，回调不因rowversion变化误判内容被修改 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC23](../WP07-04/AC-MAPPING.md#L29) L10588 | 同内容/Policy换命令ID重送审批，返回同ApprovalSubmission，不重复OA实例，同Idempotency-Key异body409 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC24](../WP07-04/AC-MAPPING.md#L30) L10589 | 无审批规则或多个冲突规则/金额币种未可比，BLOCKED/PO_APPROVAL_POLICY_MISSING，不是NOT_REQUIRED/虚假固定阈值 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC25](../WP07-04/AC-MAPPING.md#L31) L10590 | 原PO_RELEASE批准后商业内容/生效scope已被合法新修订替代，原OA事实保留，release/apply拒旧证明，不能解锁新内容 | B 保留原发行和拆分后的待确认修订。替代版本再发行及完整反报价场景无责任卡。 |
| [PO-AC26](../WP07-04/AC-MAPPING.md#L32) L10591 | E07合法OA通过，只存审批事实，未调用Supplier发送/confirmation、未自动Source返额 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC27](../WP07-04/AC-MAPPING.md#L33) L10592 | E10发出时某附件缺disclose权，403/具体Gate，整个新外发不执行，attachment.read不代disclose | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC28](../WP07-04/AC-MAPPING.md#L34) L10593 | 正式文书已提交，外部发送响应未知且渠道不安全幂等，UNKNOWN，不无限自动retry，不换dispatchKey假消除未知 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC29](../WP07-04/AC-MAPPING.md#L35) L10594 | Supplier回应指旧Revision或不同ContentHash，原事实可存异常，不能确认当前版，当前读权仍检查 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC30](../WP07-04/AC-MAPPING.md#L36) L10595 | 单Schedule100，Supplier接受60且另40未说明，保留COUNTEROFFER/范围异常，不自动拆60/40已确认，需正式分交期变更 | B 保留原发行和拆分后的待确认修订。替代版本再发行及完整反报价场景无责任卡。 |
| [PO-AC31](../WP07-04/AC-MAPPING.md#L37) L10596 | 已有合法Schedule60/40，仅完整接受60，只确认60，Order PARTIAL，40未确认部分不进合格Supply | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC32](../WP07-04/AC-MAPPING.md#L38) L10597 | E15真实接受当地9/29、原日历Oct1/2闭日、5工作日，E17得到10/8，确认AppliedAt不同不改真实锚点 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC33](../WP07-04/AC-MAPPING.md#L39) L10598 | 日历更新v2或其今天规则不同，原确认按冻结v1，原DeliverySnapshotHash保持，不读latest替代 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC34](../WP07-04/AC-MAPPING.md#L40) L10599 | 日历覆盖不够/计日规则未知/两种例外冲突，BLOCKED，原Supplier回复保留，不能猜周末/补今天 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC35](../WP07-04/AC-MAPPING.md#L41) L10600 | FIXED_DATE与相对日期两项不一致，或HARD要求无法证明满足，Confirmation.BLOCKED/PO_DELIVERY_CONFLICT，未确认，不能以REQUESTED警示替硬门 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC36](../WP07-04/AC-MAPPING.md#L42) L10601 | 原REQUESTED日早于明确承诺但真实政策允许带理由，显示LATE_REQUESTED及差异，保留真实策略，不是自动豁免HARD | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-AC37](../WP07-04/AC-MAPPING.md#L43) L10602 | 新Change草稿/WHAT_IF未申请真实替代，原ACTIVE和已有承诺不被停止，RFQ原依据不重写 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [PO-AC38](../WP07-04/AC-MAPPING.md#L44) L10603 | 已收40，A04把剩60同供方同源分成30/30，原40/原事实ID不迁移，转出60/转入30+30抵消，不新Claim100/60 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [PO-AC39](../WP07-04/AC-MAPPING.md#L45) L10604 | 分交期以数组位置替换已有ScheduleId或来源份额不守恒，拒绝，原分配不变，缺UOM转换/余数规则不能静默凑齐 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [PO-AC40](../WP07-04/AC-MAPPING.md#L46) L10605 | 只对尚未履约60改价，旧40已开票，新商业行/版本只作用未来范围，原40价格和原payloadHash不变 | 封闭输入不接受额外增量、换料或改价。新增商业授权、追加 Claim 与未来改价无明确实现责任卡。 |
| [PO-AC41](../WP07-04/AC-MAPPING.md#L47) L10606 | 增加20没有额外SourceGrant或只改futureQuantity，拒绝新量，additionalLines必须准确授权/Claim后同事务加入 | 封闭输入不接受额外增量、换料或改价。新增商业授权、追加 Claim 与未来改价无明确实现责任卡。 |
| [PO-AC42](../WP07-04/AC-MAPPING.md#L48) L10607 | 评估Change后又有10受理/收货，apply检测Guard/Fulfillment变化，重新评估或拒绝，不按旧余量移动已履约 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [PO-AC43](../WP07-04/AC-MAPPING.md#L49) L10608 | 新技术X→Y替代，仅ECO标题无用途/Source/商业证据，不修改旧行，反馈/缺项可留，实际Change BLOCKED | 封闭输入不接受额外增量、换料或改价。新增商业授权、追加 Claim 与未来改价无明确实现责任卡。 |
| [PO-AC44](../WP07-04/AC-MAPPING.md#L50) L10609 | 变化提交成功但回应丢失重放，一次新Revision/一次PortionTransfer，不再次加量/重复分期 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [PO-AC45](../WP07-04/AC-MAPPING.md#L51) L10610 | C01～C18正常100/已收40/取消60，取消后有效40、实收/验收/开票各原值，Source自身处置后才CONFIRMED | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [PO-AC46](../WP07-04/AC-MAPPING.md#L52) L10611 | 两取消分别60和20共享只剩60，Hold/预算分片互斥，不能累计取消80，未通过那份不隐式缩量 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [PO-AC47](../WP07-04/AC-MAPPING.md#L53) L10612 | C11待取消Hold已安装，新接收同份额10，拒发新Permit，不影响独立其他SourcePortion可收范围 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [PO-AC48](../WP07-04/AC-MAPPING.md#L54) L10613 | R01另10先有Permit但消息未到PO投影，I10持续保护，不能按Received40取消60，待原结果 | A 监视已登记的未决许可，等待正式无效果原件，阻断新许可。未覆盖全部软排空及技术停止组合。 |
| [PO-AC49](../WP07-04/AC-MAPPING.md#L55) L10614 | R01真收到10后原申请60，R02最大50，原60REJECTED，不沿用批准自动取消50，显示实收50 | B 实收先到后拒绝原量，不自动缩量。 |
| [PO-AC50](../WP07-04/AC-MAPPING.md#L56) L10615 | 取消完整截止先完成，R04申请新Permit10，R05拒新接收，没有新的合法WMS效果应由该路径产生 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [PO-AC51](../WP07-04/AC-MAPPING.md#L57) L10616 | R06真实漏报10反证截止完整性，R07 received50/Q40/overExecution10，原Cancel60留存，Source差异处理而不是截断实际量 | E 核有权 GR、WMS 原件与实际分片，上一毫秒实收 10 计入后实收 50、有效 40、超执行 10、原处置 60。未重发许可。G 核同毫秒无法证明先后及更晚均拒绝。F 验部分取消 20 后再收 10，余 30。外部取证和全链重演留验。 |
| [PO-AC52](../WP07-04/AC-MAPPING.md#L58) L10617 | Cancel已应用、Source处置请求超时，商业APPLIED/SourcePENDING，同OperationKey查询不返两次，PO不直接改PR | A 同连接 PR 消费后处置和原键回读。独立远程来源超时没有当前实现责任卡。 |
| [PO-AC53](../WP07-04/AC-MAPPING.md#L59) L10618 | Source处置已确认60后收到晚10事实，R08精确SourceConflict通知，不自行加回/扣除源R，影响范围新用受阻 | E 核同毫秒及更晚拒绝时不写差异、不新增出站。上一毫秒的 PO_SOURCE_CONFLICT 指向原取消、处置、截止及迟报分片 10。重放不增量，争议份额停止新准入，PR 原处置仍为 60。未模拟来源最终决定。 |
| [PO-AC54](../WP07-04/AC-MAPPING.md#L60) L10619 | 从共享PO只取消Source-A剩余10，Source-B/其他PO/其他Schedule量和供给不变，不能整单Cancel | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [PO-AC55](../WP07-04/AC-MAPPING.md#L61) L10620 | 取消遇未决接收Lease到期或删除Outbox，不以TTL/删除证明无在途，Hold/Permit仍保全，需真实所有路径证明 | A 监视已登记的未决许可，等待正式无效果原件，阻断新许可。未覆盖全部软排空及技术停止组合。 |
| [PO-AC56](../WP07-04/AC-MAPPING.md#L62) L10621 | 申请withdraw-unapplied但Supplier取消已成立、本地未知，不直接解除Hold，保持UNKNOWN并核原Owner效力 | 未应用撤回保持清理屏障，缺少完整无效果证据不释放。外部撤回异步联验未运行。 |
| [PO-AC57](../WP07-04/AC-MAPPING.md#L63) L10622 | RECEIVING close而Source/质量/会计还有各自待办，只满足其明确门可关闭相应对象，不能宣称全链财务结案 | A 收货关闭与采购执行、财务结清分开。跨账簿关闭不在本卡。 |
| [PO-AC58](../WP07-04/AC-MAPPING.md#L64) L10623 | 曾关闭后新事实更正/迟到产生异常，原Close凭证保留，新异常显示，不自动再给收货许可或删原Closed历史 | A 核收货关闭后仍保存到货通知与关闭记录。E 单独核取消后的实收差异。未联验关闭后各类更正。 |
| [PO-AC59](../WP07-04/AC-MAPPING.md#L65) L10624 | E24重复两次或WMS/PUR同一Receipt重复报告，Received仍40，按指定Producer/ReceiptSlice不双加为80 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-AC60](../WP07-04/AC-MAPPING.md#L66) L10625 | E24→E27→E30依次接入，E26/E29/E32分别40/0/0、40/40/0、40/40/40，保护量始终40 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [PO-AC61](../WP07-04/AC-MAPPING.md#L67) L10626 | 独立Fixture：GR40、有效验收30、AP Posted20，三量准确40/30/20，不自动拉齐、不合计90履约，展示阶段差异 | 财务／质量独立核销留 WP14-06 联验。缺失实现无责任卡。 |
| [PO-AC62](../WP07-04/AC-MAPPING.md#L68) L10627 | 缺QA结果或免检凭证的Acceptance，不PASS，保留待核，不能用PostingBasis自动验收 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [PO-AC63](../WP07-04/AC-MAPPING.md#L69) L10628 | AP草稿/已匹配但未POSTED vs 合法Posted，前者不进入invoicedPosted，后者按账套/行/分配一次计量 | 财务／质量独立核销留 WP14-06 联验。缺失实现无责任卡。 |
| [PO-AC64](../WP07-04/AC-MAPPING.md#L70) L10629 | AP/验收先于关联Receipt到达，保存真实证据为待关联，指标partial/异常，不造Receipt消除空引用 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [PO-AC65](../WP07-04/AC-MAPPING.md#L71) L10630 | Receipt同identity更正40→30，再重复更正，当前显示30非70，旧40和证据保留，未处理物理依赖不自动释放10预算 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [PO-AC66](../WP07-04/AC-MAPPING.md#L72) L10631 | Fact v3先到、缺v2，或同v2不同内容，缺链隔离补原版本，同版异内容Conflict，不能最后收到者覆盖 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-AC67](../WP07-04/AC-MAPPING.md#L73) L10632 | 多allocationKey指同原单据行但分量重叠/缺完整清单，不能标完整累积/取消许可，待Owner行分配manifest，不按新增Key再计 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-AC68](../WP07-04/AC-MAPPING.md#L74) L10633 | 同invoiceNo出现在两个账套/不同分配，正确分域，两真事实不误去重，同一账套/identity重放不重复 | 财务／质量独立核销留 WP14-06 联验。缺失实现无责任卡。 |
| [PO-AC69](../WP07-04/AC-MAPPING.md#L75) L10634 | 真实收100退20，AP信用10，三种原事实分开，物理净80/票据净各自有据，不自动开放再收20或取消已履约 | 财务／质量独立核销留 WP14-06 联验。缺失实现无责任卡。 |
| [PO-AC70](../WP07-04/AC-MAPPING.md#L76) L10635 | 原票据VOID_WITH_EVIDENCE但真实货仍在且有后继使用，文书显示更正，P保护不能被无证归零，继续Owner处置 | 财务／质量独立核销留 WP14-06 联验。缺失实现无责任卡。 |
| [PO-AC71](../WP07-04/AC-MAPPING.md#L77) L10636 | RECEIPT来自无权Producer、跨Tenant或伪造poLineId，403/404，无非法投影，已知无效对象不自动生成PO | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-AC72](../WP07-04/AC-MAPPING.md#L78) L10637 | Qty原单位BOX换EA，或不同物料均EA，有据转换后分portion计，不同物料/责任不串余额，超scale拒静默舍入 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [PO-AC73](../WP07-04/AC-MAPPING.md#L79) L10638 | 新系统未拉齐历史且没有任何消息，UNKNOWN/null，不以0宣告可取消全量或已结清 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-AC74](../WP07-04/AC-MAPPING.md#L80) L10639 | 对账重建期间新的事实版本同时提交，用FulfillmentCursor CAS重算，不覆盖新事实，不调用WMS/AP执行 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [PO-AC75](../WP07-04/AC-MAPPING.md#L81) L10640 | Draft/仅OA Approved的PO给Planning，qualified=false，确认后相应Schedule才true，Lineage未知不伪造 | 采购侧提供后继通知。实际供给采用及重算由 WP06-05 接续。 |
| [PO-AC76](../WP07-04/AC-MAPPING.md#L82) L10641 | PO100收40后SupplyOutbox重复、乱序，当前剩60且对应Receipt覆盖，不能原计划100＋PO100＋Receipt40，旧revision不回退 | A、B 提供来源份额、后继和退役事实。WP06-05 核当前供给采用。 |
| [PO-AC77](../WP07-04/AC-MAPPING.md#L83) L10642 | Schedule退役/取消消息后消费者漏过中间版，完整集合含退役键，最终不残留旧供给，其他Source份额独立 | A、B 提供来源份额、后继和退役事实。WP06-05 核当前供给采用。 |
| [PO-AC78](../WP07-04/AC-MAPPING.md#L84) L10643 | A23新基线Release到达，A24只RECEIVED/接受或就绪，旧PO技术不漂移，APPLIED须真实采用Ref | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [PO-AC79](../WP07-04/AC-MAPPING.md#L85) L10644 | 同Release一个Site采用另一Site缺证，回执按target/scope分开，一个成功不覆盖另一个缺项 | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [PO-AC80](../WP07-04/AC-MAPPING.md#L86) L10645 | 原物料停供反馈/替代建议，重复同SourceFact版，同反馈Key复用，来源不同版有后继，收到反馈不宣称已改善或取消PO | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [PO-AC81](../WP07-04/AC-MAPPING.md#L87) L10646 | ECO评估水位后新建/改技术PO，原Impact标STALE/Delta，最终动作核当前范围，不能一次where-used永远完整 | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [PO-AC82](../WP07-04/AC-MAPPING.md#L88) L10647 | 有权ECO HOLD_NEW_USE与接收/创建竞争，共Scope最终锁决定先后，先发生真实结果保留，不把通知视为全域原子撤回 | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [PO-AC83](../WP07-04/AC-MAPPING.md#L89) L10648 | ECO继续旧版但缺用途/数量/到期许可，拒实际应用，不长期豁免Quality或更改PLM主数据 | A、C 仅核本次对象、原键读权和恢复。其余沿前卡逐项判断，未实现功能无责任卡。 |
| [PO-AC84](../WP07-04/AC-MAPPING.md#L90) L10649 | ECO Change/Cancel只创建请求而未实际完成，回PENDING/BLOCKED而非APPLIED，原ExecutionKey恢复不新建另一动作 | A、C 仅核本次对象、原键读权和恢复。其余沿前卡逐项判断，未实现功能无责任卡。 |
| [PO-AC85](../WP07-04/AC-MAPPING.md#L91) L10650 | 不同PO的ECO项部分成功，每项原结果保留，不全包回滚已收/已建PO，未决逐项处置 | A、C 仅核本次对象、原键读权和恢复。其余沿前卡逐项判断，未实现功能无责任卡。 |
| [PO-AC86](../WP07-04/AC-MAPPING.md#L92) L10651 | 用户失权后合法AP/GR机器结果到达，事实接收、用户敏感读/下载拒绝，机器权不转授用户 | 撤权、迟到及恢复留 WP14-08 联验。缺失实现无责任卡。 |
| [PO-AC87](../WP07-04/AC-MAPPING.md#L93) L10652 | History不同资源都有ResourceSeq1，晚事件原时间更早，按本PO TimelineSeq稳定排序/分页，不跨资源比较1，不漏真实晚事件 | 撤权、迟到及恢复留 WP14-08 联验。缺失实现无责任卡。 |
| [PO-AC88](../WP07-04/AC-MAPPING.md#L94) L10653 | 导出授权结果超过10000或生成期间撤权，超限拒完整导出、失权不发旧范围文件，原数据不变，不输出半文件 | 撤权、迟到及恢复留 WP14-08 联验。缺失实现无责任卡。 |
| [PO-AC89](../WP07-04/AC-MAPPING.md#L95) L10654 | 注入未知DTO成员、跨Tenant从表、任意sort/URL，400/403/404及数据库复合边界，参数化/固定白名单，不泄SQL | A、C 仅核本次对象、原键读权和恢复。其余沿前卡逐项判断，未实现功能无责任卡。 |
| [PO-AC90](../WP07-04/AC-MAPPING.md#L96) L10655 | 显示旧Qty21,8无法无损进入19,6或旧Confirmed=2，LEGACY原语义读取，新写适配被挡，不截精度、不自动SupplierConfirmed | A、C 仅核本次对象、原键读权和恢复。其余沿前卡逐项判断，未实现功能无责任卡。 |
| [PO-AC91](../WP07-04/AC-MAPPING.md#L97) L10656 | 本地命令未观察与fence并发，同锁先者裁决，原执行成功不被取消墓碑抹去，不取消远端工作 | A、C 仅核本次对象、原键读权和恢复。其余沿前卡逐项判断，未实现功能无责任卡。 |
| [PO-AC92](../WP07-04/AC-MAPPING.md#L98) L10657 | 真实生产注册DEMO或Owner非同库无等价协议，真实新效果NOT_READY/BLOCKED，本地只读/草稿可用，不能把mock当生产 | A、C 仅核本次对象、原键读权和恢复。其余沿前卡逐项判断，未实现功能无责任卡。 |
| [PO-REV1-AC01](../WP07-04/AC-MAPPING.md#L99) L10669 | 同Supplier接受ResponseRef/seq1重复运输，换HTTP键，同Ack/Response业务结果，HeadRevision不重复推进，无第二Confirmation | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-REV1-AC02](../WP07-04/AC-MAPPING.md#L100) L10670 | V01接受后V02同流seq2 COUNTEROFFER，再用原Ack确认，409 PO_ACK_SUPERSEDED，当前头seq2，旧ACCEPTED历史保留 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-REV1-AC03](../WP07-04/AC-MAPPING.md#L101) L10671 | 接受后精确REJECTED或WITHDRAWN后继，新确认拒绝，不按旧Ack.verified=true放行，不自动取消整PO | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-REV1-AC04](../WP07-04/AC-MAPPING.md#L102) L10672 | 两个合法60/40 Schedule，只有60后继拒绝，两个Head独立，40合法接受仍可确认，60不能借40头放行 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-REV1-AC05](../WP07-04/AC-MAPPING.md#L103) L10673 | seq2先到，seq1晚到，另测同前驱两seq2，缺链先阻新确认，补齐正确链不回退，分叉CONFLICT不按RecordedAt取胜 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-REV1-AC06](../WP07-04/AC-MAPPING.md#L104) L10674 | 确认事务和后继COUNTEROFFER争同Head锁，后继先则拒旧确认，确认先则原Confirmation/confirmedAt保留并追加SUPPLIER_COMMITMENT_CHANGED | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-REV1-AC07](../WP07-04/AC-MAPPING.md#L105) L10675 | 证据Owner只给旧当前声明/无前驱链，或跨Supplier伪Head，未证当前性422/503或403/404，不能自己按收件时间补链 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [PO-REV1-AC08](../WP07-04/AC-MAPPING.md#L106) L10676 | HELD_NOT_STARTED许可先取得，技术Hold后到，再start，BLOCKED/409，everStarted=false、无GR/WMS新效果，I直到合法无效果证明才释放 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-REV1-AC09](../WP07-04/AC-MAPPING.md#L107) L10677 | 技术Hold先提交，再申请Permit，拒发新许可，无新BudgetSegment占用，原历史仍读 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-REV1-AC10](../WP07-04/AC-MAPPING.md#L108) L10678 | E21a/start成功IN_FLIGHT，然后技术Hold先于commit，REVOKE_PENDING，新GR commit拒绝，原可能效果仅query/收证，不拿start免硬停 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-REV1-AC11](../WP07-04/AC-MAPPING.md#L109) L10679 | GR最终事务先提交USED，技术Hold后到，原Receipt/PermitConsumption保留，同原回放返回历史，不再执行WMS | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-REV1-AC12](../WP07-04/AC-MAPPING.md#L110) L10680 | Cancel REQUESTED与未开始Permit争锁，屏障先则旧start拒，Permit仅HELD不获排空权，无效果证明后片转CancelHold且不双计I/H | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-REV1-AC13](../WP07-04/AC-MAPPING.md#L111) L10681 | 原Receipt已start后Cancel/Change软屏障到达，仅登记在drainPermitIds的原量可完成，实际10完成后原取消60拒绝，不自动改50 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-REV1-AC14](../WP07-04/AC-MAPPING.md#L112) L10682 | 已批准Receiving Close apply遇HELD/IN_FLIGHT，200 BLOCKED＋barrierRef，未开始禁start、已开始按软排空，全部结清且其他门齐后同Closure重apply才CLOSED | A 监视已登记的未决许可，等待正式无效果原件，阻断新许可。未覆盖全部软排空及技术停止组合。 |
| [PO-REV1-AC15](../WP07-04/AC-MAPPING.md#L113) L10683 | Permit过期、租约过期或本地删除队列，无Owner no-effect，状态BLOCKED/UNKNOWN、I保留，不重新分配旧片 | A 监视已登记的未决许可，等待正式无效果原件，阻断新许可。未覆盖全部软排空及技术停止组合。 |
| [PO-REV1-AC16](../WP07-04/AC-MAPPING.md#L114) L10684 | 多片有真实部分USED，其余未知后取得完整无效果证据，先UNKNOWN、仅已用片P，最终SETTLED_PARTIAL，不谎称全量USED，总片量与Permit一致 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [PO-REV1-AC17](../WP07-04/AC-MAPPING.md#L115) L10685 | Change评估后新10 Permit出现，apply60，有在途则202同Work监视/排空，确认10使可转仅50时拒原60，无新的Revision/Transfer | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [PO-REV1-AC18](../WP07-04/AC-MAPPING.md#L116) L10686 | W02 Change202后进程重启，GET原Work仍存在/同id、holds、依赖，resume同Work，不另创建Change/Source请求 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [PO-REV1-AC19](../WP07-04/AC-MAPPING.md#L117) L10687 | 新增量SourceClaim准备成功但回传丢失，UNKNOWN后按原operationKey query得原Claim，不申请第二份Grant/Claim | 封闭输入不接受额外增量、换料或改价。新增商业授权、追加 Claim 与未来改价无明确实现责任卡。 |
| [PO-REV1-AC20](../WP07-04/AC-MAPPING.md#L118) L10688 | 两worker leaseEpoch1/2，旧实例晚回来，真实Owner结果可入Inbox，epoch1不能提交，只有有效epoch2一次ChangeApplication | 显式续办按原工作版本和原锁裁决，已提交阶段才可继续。后台租约及远程查询调度无责任卡。 |
| [PO-REV1-AC21](../WP07-04/AC-MAPPING.md#L119) L10689 | Change final commit成功但响应丢失，apply/resume再来，原Application/newRevision/TransferIds不变，SourceUse仅一次 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [PO-REV1-AC22](../WP07-04/AC-MAPPING.md#L120) L10690 | Change Work存在，用户abandon先赢，Source效果尚UNKNOWN，finalApplicationFenced=true，202/CLEANUP_PENDING，不再新增Revision，不无证解Hold | 未应用撤回保持清理屏障，缺少完整无效果证据不释放。外部撤回异步联验未运行。 |
| [PO-REV1-AC23](../WP07-04/AC-MAPPING.md#L121) L10691 | final apply先赢随后abandon，409 PO_CHANGE_ALREADY_APPLIED，旧新修订及历史不回滚 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [PO-REV1-AC24](../WP07-04/AC-MAPPING.md#L122) L10692 | 同ChangeId的另一次apply改approval或scope/body，或旧Work token恢复，409 Apply内容冲突/WorkVersion冲突，原Work参数不变，不重基新意图 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [PO-REV1-AC25](../WP07-04/AC-MAPPING.md#L123) L10693 | supplierAgreementRef=null且真实策略要求，已批准取消，可DRAFT/审批/202 DRAINING，无当前同意无Application/QuantityEntry，不伪零费用 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [PO-REV1-AC26](../WP07-04/AC-MAPPING.md#L124) L10694 | 上例批准后才收到绑定原hash/scope的同意D02，Seed和InputJson/hash不变，新增DependencyResult/Head满足该门，其余门齐才能提交 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [PO-REV1-AC27](../WP07-04/AC-MAPPING.md#L125) L10695 | 同意后D03 WITHDRAWN或同前驱冲突，最后事务未提交，Head不SATISFIED，取消未APPLIED，不继续引用旧同意 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [PO-REV1-AC28](../WP07-04/AC-MAPPING.md#L126) L10696 | 动态同意新增违约费或把60改50，PO_CANCEL_TERMS_CHANGED，不是满足原批准，必须新提案/审批 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [PO-REV1-AC29](../WP07-04/AC-MAPPING.md#L127) L10697 | C14商业取消已应用但Source网络未知，Application稳定、取消60真实、SourcePENDING，同Key只查原处置，不能第二次返60 | A 同连接 PR 消费后处置和原键回读。独立远程来源超时没有当前实现责任卡。 |
| [PO-REV1-AC30](../WP07-04/AC-MAPPING.md#L128) L10698 | C14/C18重复读取及R08晚10差异，appliedCancellationRef、Source请求、Supply因果、晚事实全部指同一Application，Ref可查不可变正文 | E 核原取消命令字节、工作版本、应用事件、SUP 后继、PR 处置及迟报引用一致，重复接证只返回原操作。跨库原件查阅留验。 |
| [PO-REV1-AC31](../WP07-04/AC-MAPPING.md#L129) L10699 | AP Producer伪Source/Supplier证据，或异work/hash的GR cutoff，类型/身份拒绝，原Head/Application不变，不靠字段相似放权 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [PO-REV1-AC32](../WP07-04/AC-MAPPING.md#L130) L10700 | 最终取消前证据集头变化、后续Supplier撤回或Source拒绝，提交前CAS阻，提交后保留Application并另建差异/源待办，不能抹真实取消或自动恢复接收 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |

## 118 个补充场景

| 原编号与原文行 | 原断言或配方 | 本卡覆盖及出口 |
|---|---|---|
| [line-1693](../WP07-04/AC-MAPPING.md#L131) L1693–1712 | 14.1 夹具与执行前提 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [line-1715](../WP07-04/AC-MAPPING.md#L132) L1715–1754 | E01 · `PoOptions` · GET /options，当前用户B1 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-1755](../WP07-04/AC-MAPPING.md#L133) L1755–2007 | E02 · `PoExecuteRequest` · RFQ Worker POST /internal/pur/po/v1/rfq-groups/execute | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-2008](../WP07-04/AC-MAPPING.md#L134) L2008–2083 | E03 · `AdapterResult<ExecutionEvidenceBody>` · E02的200真实创建结果夹具 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-2084](../WP07-04/AC-MAPPING.md#L135) L2084–2586 | E04 · `PoOrderView` · GET /orders/{E03.data.poLines[0].poId}，初始未批准未确认 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-2587](../WP07-04/AC-MAPPING.md#L136) L2587–2603 | E05 · `PoApprovalSubmit` · POST /approvals，新的Idempotency-Key | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-2604](../WP07-04/AC-MAPPING.md#L137) L2604–2627 | E06 · `PoApprovalView` · E05的202，模拟OA已创建实例后的查询形状 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-2628](../WP07-04/AC-MAPPING.md#L138) L2628–2656 | E07 · `PoApprovalEvent` · POST /internal/pur/po/v1/approval-results | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-2657](../WP07-04/AC-MAPPING.md#L139) L2657–2673 | E08 · `PoFactAck` · E07的200，不是履约事实 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-2674](../WP07-04/AC-MAPPING.md#L140) L2674–3176 | E09 · `PoOrderView` · 重新GET订单/修订，OA回调没有发单 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-3177](../WP07-04/AC-MAPPING.md#L141) L3177–3192 | E10 · `PoRelease` · POST /orders/a0000000-0000-4000-8000-000000000001/revisions/a0000000-0000-4000-8000-000000000002/release | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-3193](../WP07-04/AC-MAPPING.md#L142) L3193–3212 | E11 · `PoCommandResult` · E10的200，只成立发出文书/投递任务 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-3213](../WP07-04/AC-MAPPING.md#L143) L3213–3715 | E12 · `PoOrderView` · 重新GET当前ACTIVE版，仍未商业确认 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-3716](../WP07-04/AC-MAPPING.md#L144) L3716–3742 | E13 · `PoPage<PoDispatchView>` · 查询dispatches，夹具已按原发送键完成实际模拟投递 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-3743](../WP07-04/AC-MAPPING.md#L145) L3743–3767 | E14 · `PoAckInput` · POST /orders/a0000000-0000-4000-8000-000000000001/acknowledgements | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-3768](../WP07-04/AC-MAPPING.md#L146) L3768–3826 | E15 · `PoAckView` · 201真实Supplier证据已核（模拟数据），尚未本域应用 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-3827](../WP07-04/AC-MAPPING.md#L147) L3827–3870 | E15a · `PoSupplierCurrentDeclaration` · 确认前按原Schedule向证据Owner读取的当前完整声明 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-3871](../WP07-04/AC-MAPPING.md#L148) L3871–3901 | E16 · `PoConfirm` · POST /orders/a0000000-0000-4000-8000-000000000001/confirmations | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-3902](../WP07-04/AC-MAPPING.md#L149) L3902–3958 | E17 · `PoConfirmationView` · E16的201，真实接受日期为锚点，原DeliverySnapshot仍PENDING原态 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-3959](../WP07-04/AC-MAPPING.md#L150) L3959–4461 | E18 · `PoOrderView` · GET当前订单，确认与源处置仍分轴 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-4462](../WP07-04/AC-MAPPING.md#L151) L4462–4512 | E19 · `PoSupplyProjection` · 提交后给Planning的完整本PO供给集合 | 采购侧提供后继通知。实际供给采用及重算由 WP06-05 接续。 |
| [line-4513](../WP07-04/AC-MAPPING.md#L152) L4513–4536 | E20 · `PoReceivingRequest` · 模拟时钟前进到2026-10-08，GR取得精确40许可 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-4537](../WP07-04/AC-MAPPING.md#L153) L4537–4601 | E21 · `PoReceivingPermit` · 201 HELD_NOT_STARTED，只占接收预算，不产生实物 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-4602](../WP07-04/AC-MAPPING.md#L154) L4602–4636 | E21a · `PoReceivingStart` · GR已在同事务准备原ReceiptIntent后调用 /receiving-permits/{E21.id}/start | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-4637](../WP07-04/AC-MAPPING.md#L155) L4637–4709 | E21b · `PoReceivingPermit` · E21a成功返回，开始不等实收 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-4710](../WP07-04/AC-MAPPING.md#L156) L4710–4764 | E22 · `PoReceivingCommitInput` · GR/WMS本地参与式真实模拟提交前调用PO守卫，不是新公开收货API | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-4765](../WP07-04/AC-MAPPING.md#L157) L4765–4856 | E23 · `PoReceivingPermit` · GR同事务完成后许可状态，不直接修改Quality或AP | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-4857](../WP07-04/AC-MAPPING.md#L158) L4857–4911 | E24 · `PoFulfillmentFact` · POST /internal/pur/po/v1/facts/receipt，真实模拟实收40 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-4912](../WP07-04/AC-MAPPING.md#L159) L4912–4928 | E25 · `PoFactAck` · E24的200，履约版本1 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-4929](../WP07-04/AC-MAPPING.md#L160) L4929–5001 | E26 · `PoFulfillmentView` · GET /orders/a0000000-0000-4000-8000-000000000001/fulfillment：40/0/0而非三项都40 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-5002](../WP07-04/AC-MAPPING.md#L161) L5002–5062 | E27 · `PoFulfillmentFact` · POST /facts/acceptance：实际Quality/PUR验收40 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [line-5063](../WP07-04/AC-MAPPING.md#L162) L5063–5079 | E28 · `PoFactAck` · E27的200，履约版本2 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [line-5080](../WP07-04/AC-MAPPING.md#L163) L5080–5158 | E29 · `PoFulfillmentView` · 查询结果40/40/0 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [line-5159](../WP07-04/AC-MAPPING.md#L164) L5159–5225 | E30 · `PoFulfillmentFact` · POST /facts/invoice：实际AP已POSTED的40分配，不是AP草稿 | 财务／质量独立核销留 WP14-06 联验。缺失实现无责任卡。 |
| [line-5226](../WP07-04/AC-MAPPING.md#L165) L5226–5242 | E31 · `PoFactAck` · E30的200，履约版本3 | 财务／质量独立核销留 WP14-06 联验。缺失实现无责任卡。 |
| [line-5243](../WP07-04/AC-MAPPING.md#L166) L5243–5327 | E32 · `PoFulfillmentView` · 查询结果40/40/40，保护量40不为120 | 财务／质量独立核销留 WP14-06 联验。缺失实现无责任卡。 |
| [line-5328](../WP07-04/AC-MAPPING.md#L167) L5328–5384 | E33 · `PoSupplyProjection` · 同一谱系SupplyRevision2，预计剩余60而非PO100＋Receipt40 | 财务／质量独立核销留 WP14-06 联验。缺失实现无责任卡。 |
| [line-5385](../WP07-04/AC-MAPPING.md#L168) L5385–5392 | 14.3 完整配方二：已收40，取消剩60及两种竞争 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [line-5393](../WP07-04/AC-MAPPING.md#L169) L5393–5427 | C01 · `PoCancelInput` · POST /orders/a0000000-0000-4000-8000-000000000001/cancellations：不覆盖E32任何三量 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-5428](../WP07-04/AC-MAPPING.md#L170) L5428–5479 | C02 · `PoCancellationView` · 201取消草稿：内容60固定，未改变订单 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-5480](../WP07-04/AC-MAPPING.md#L171) L5480–5487 | C03 · `PoMutation` · POST /cancellations/a0000000-0000-4000-8000-000000000011/assess | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-5488](../WP07-04/AC-MAPPING.md#L172) L5488–5523 | C04 · `PoScopeAssessment` · 200评估60可取消，但不是量锁 | 使用隔离模拟审批输入，实际核提案、原量和当前证明。完整 OA 来回未运行，采购专属接线无责任卡。 |
| [line-5524](../WP07-04/AC-MAPPING.md#L173) L5524–5579 | C05 · `PoCancellationView` · 再次GET取得当前Cancel token | 使用隔离模拟审批输入，实际核提案、原量和当前证明。完整 OA 来回未运行，采购专属接线无责任卡。 |
| [line-5580](../WP07-04/AC-MAPPING.md#L174) L5580–5596 | C06 · `PoApprovalSubmit` · POST /approvals，PO_CANCEL有自己明确审批 | 使用隔离模拟审批输入，实际核提案、原量和当前证明。完整 OA 来回未运行，采购专属接线无责任卡。 |
| [line-5597](../WP07-04/AC-MAPPING.md#L175) L5597–5620 | C07 · `PoApprovalView` · 202取消审批实例 | 使用隔离模拟审批输入，实际核提案、原量和当前证明。完整 OA 来回未运行，采购专属接线无责任卡。 |
| [line-5621](../WP07-04/AC-MAPPING.md#L176) L5621–5649 | C08 · `PoApprovalEvent` · 内部可信OA结果，不自动取消 | 使用隔离模拟审批输入，实际核提案、原量和当前证明。完整 OA 来回未运行，采购专属接线无责任卡。 |
| [line-5650](../WP07-04/AC-MAPPING.md#L177) L5650–5705 | C09 · `PoCancellationView` · GET取消，审批已由对应Submission查询可见，原提案内容不变 | 使用隔离模拟审批输入，实际核提案、原量和当前证明。完整 OA 来回未运行，采购专属接线无责任卡。 |
| [line-5706](../WP07-04/AC-MAPPING.md#L178) L5706–5719 | C10 · `PoCancellationApply` · POST /cancellations/a0000000-0000-4000-8000-000000000011/apply | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-5720](../WP07-04/AC-MAPPING.md#L179) L5720–5775 | C11 · `PoCancellationView` · 202：本地Hold60，尚未商业取消/源返额 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-5776](../WP07-04/AC-MAPPING.md#L180) L5776–6134 | C11a · `PoCancellationWorkView` · GET /cancellations/{C11.id}/work：六项依赖均已登记，未回覆不是通过 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [line-6135](../WP07-04/AC-MAPPING.md#L181) L6135–6160 | C12 · `PoCutoffRequest` · Worker→GR /purchase-receipt-cutoffs，guard3是Hold提交的真实工作输出 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-6161](../WP07-04/AC-MAPPING.md#L182) L6161–6189 | C13 · `PoCutoffResult` · GR完整截止，Permit40已完成，无未决Permit | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-6190](../WP07-04/AC-MAPPING.md#L183) L6190–6271 | C13a · `PoDependencyEvidenceSet` · 本例六项原条件证明齐后保存的固定选择集 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [line-6272](../WP07-04/AC-MAPPING.md#L184) L6272–6929 | C13b · `PoCancellationWorkView` · GET工作当前READY，含六项明确结果，不是已经取消 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [line-6930](../WP07-04/AC-MAPPING.md#L185) L6930–6997 | C14 · `PoCancellationView` · 最终锁下仍40、无在途，GET显示商业取消60已成立，源处置仍待证 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-6998](../WP07-04/AC-MAPPING.md#L186) L6998–7059 | C14a · `PoCancellationApplication` · GET /cancellation-applications/{C14.appliedCancellationRef.id}：唯一最终事实 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-7060](../WP07-04/AC-MAPPING.md#L187) L7060–7118 | C14b · `PoSupplyProjection` · 同取消事务写出的Supply，因果指C14a而非提案 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-7119](../WP07-04/AC-MAPPING.md#L188) L7119–7203 | C15 · `PoFulfillmentView` · 有效订量40，原实收/验收/开票仍40 | A 按真实份额、收货、许可及同事务原处置核销。原表其他跨域断言留验，未实施部分无责任卡。 |
| [line-7204](../WP07-04/AC-MAPPING.md#L189) L7204–7237 | C16 · `PoSourceDispositionRequest` · Worker→Source，已执行PO消费的精确处置，不是软Claim释放 | A 同连接 PR 消费后处置和原键回读。独立远程来源超时没有当前实现责任卡。 |
| [line-7238](../WP07-04/AC-MAPPING.md#L190) L7238–7264 | C17 · `PoSourceDispositionResult` · Source按真实政策已处理，PO只保存回执 | A 同连接 PR 消费后处置和原键回读。独立远程来源超时没有当前实现责任卡。 |
| [line-7265](../WP07-04/AC-MAPPING.md#L191) L7265–7332 | C18 · `PoCancellationView` · GET最终取消回执，未宣称Finance/全订单结案 | A 同连接 PR 消费后处置和原键回读。独立远程来源超时没有当前实现责任卡。 |
| [line-7333](../WP07-04/AC-MAPPING.md#L192) L7333–7391 | R01 · `PoFulfillmentFact` · 竞争A：在Hold/截止前已取得独立Permit的10，合法真实结果晚到 | A 监视已登记的未决许可，等待正式无效果原件，阻断新许可。未覆盖全部软排空及技术停止组合。 |
| [line-7392](../WP07-04/AC-MAPPING.md#L193) L7392–7442 | R02 · `PoScopeAssessment` · 竞争A：原60不自动改50，原申请被拒/待新明确意图 | B 实收先到后拒绝原量，不自动缩量。 |
| [line-7443](../WP07-04/AC-MAPPING.md#L194) L7443–7498 | R03 · `PoCancellationView` · 竞争A终态：未发生商业取消，不返额 | B 实收先到后拒绝原量，不自动缩量。 |
| [line-7499](../WP07-04/AC-MAPPING.md#L195) L7499–7522 | R04 · `PoReceivingRequest` · 竞争B：C14取消先成立，新10申请许可 | E 对已取消且迟报冲突的份额尝试新登记。F 对照部分取消后合法剩余量。 |
| [line-7523](../WP07-04/AC-MAPPING.md#L196) L7523–7539 | R05 · `PoProblem` · 竞争B：拒新Permit，不制造库存事实 | E 新登记在份额门遭拒，不签发新许可。F 进入正常收货，超剩余额度 1 被拒。 |
| [line-7540](../WP07-04/AC-MAPPING.md#L197) L7540–7596 | R06 · `PoFulfillmentFact` · 竞争B异常支路：已发生但漏报的真实10，缺permit需保留异常证据 | E 只模拟已签发且有读权的 GR 与 WMS 原件，PO 服务核摘要、截止、应用和分片。G 核同毫秒内稍早、同刻、稍晚均报 PO_RECEIPT_TIME_AMBIGUOUS，C 核页面提示及改稿。WP14-08 留跨域重演，旧外库实际取证未实施。 |
| [line-7597](../WP07-04/AC-MAPPING.md#L198) L7597–7684 | R07 · `PoFulfillmentView` · 异常晚到后真实实收50/有效订量40，超执行10，其他两量未变 | E 核拒绝后履约版本及各项数量不变。上一毫秒接证后实收 50、有效 40、超执行 10、在途 0，原取消 60 未改。F 的到货通知本身不计实收。未验证验收和开票台账。 |
| [line-7685](../WP07-04/AC-MAPPING.md#L199) L7685–7722 | R08 · `PoDispositionConflict` · Source已处置后收到真实差异，向Source申请其权威保护/差异处置 | E 核同毫秒及下一毫秒均无差异、出站总数不变。接受后按真实取消应用与原 PR 处置逐片写差异，关联原事实版本、截止、物理根和差量。原键及同事实别名不重复出站。 |
| [line-7723](../WP07-04/AC-MAPPING.md#L200) L7723–7739 | R09 · `PoDispositionConflictResult` · Source尚未能确认最终处置，不能本地直接改R | E 本地差异状态 PENDING，保留原来源处置并停止争议份额新用。未取得远端来源回执，未验证来源最终处置。 |
| [line-7740](../WP07-04/AC-MAPPING.md#L201) L7740–7743 | 14.4 其他页面的完整请求形状 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [line-7744](../WP07-04/AC-MAPPING.md#L202) L7744–7804 | A01 · `PoPreparationInput` · POST /preparations，独立Source授权，不假造RFQ来源 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-7805](../WP07-04/AC-MAPPING.md#L203) L7805–7876 | A02 · `PoPreparationView` · 准备GET完整输入和真实生成draftLineId，原授权待解析 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-7877](../WP07-04/AC-MAPPING.md#L204) L7877–7885 | A03 · `PoPreparationPatch` · PATCH准备只改备注，输入缺省与null有区别 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-7886](../WP07-04/AC-MAPPING.md#L205) L7886–7981 | A04 · `PoChangeInput` · POST changes，重置到E32未取消，已履约40留原Schedule | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [line-7982](../WP07-04/AC-MAPPING.md#L206) L7982–8001 | A05 · `PoApplyChange` · 在A04已评估且已批准的独立Fixture里apply | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [line-8002](../WP07-04/AC-MAPPING.md#L207) L8002–8028 | A06 · `PoCloseInput` · 独立Fixture：C18及必要Owner证据齐才建立close，不是财务close | A 收货关闭与采购执行、财务结清分开。跨账簿关闭不在本卡。 |
| [line-8029](../WP07-04/AC-MAPPING.md#L208) L8029–8058 | A07 · `PoFeedbackInput` · POST engineering-feedback：供应商停供只记来源反馈 | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [line-8059](../WP07-04/AC-MAPPING.md#L209) L8059–8098 | A08 · `PoImpactRequest` · POST engineering/impact-requests，独立工程Fixture | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [line-8099](../WP07-04/AC-MAPPING.md#L210) L8099–8128 | A09 · `PoImpactEvaluation` · 准确对象版本和水位，不是永久完整where-used | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [line-8129](../WP07-04/AC-MAPPING.md#L211) L8129–8173 | A10 · `PoImpactAction` · POST engineering-impacts/{id}/execute，批准ECO准确范围 | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [line-8174](../WP07-04/AC-MAPPING.md#L212) L8174–8194 | A11 · `PoSearch` · POST orders/search，默认有权OPEN范围 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-8195](../WP07-04/AC-MAPPING.md#L213) L8195–8219 | A12 · `PoExportInput` · POST exports，导出筛选全部有权结果而非当前页 | 撤权、迟到及恢复留 WP14-08 联验。缺失实现无责任卡。 |
| [line-8220](../WP07-04/AC-MAPPING.md#L214) L8220–8233 | A13 · `PoDownloadInput` · POST download-tickets，原凭证可读不等可对外披露 | 撤权、迟到及恢复留 WP14-08 联验。缺失实现无责任卡。 |
| [line-8234](../WP07-04/AC-MAPPING.md#L215) L8234–8243 | A14 · `PoCommandFence` · 刷新丢原保存正文后仅封未执行本地命令，不用于PO创建/取消远端 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-8244](../WP07-04/AC-MAPPING.md#L216) L8244–8272 | A15 · `PoPage<PoListRow>` · 列表完整响应，状态各轴独立 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-8273](../WP07-04/AC-MAPPING.md#L217) L8273–8380 | A16 · `PoChangeView` · A04成功后服务端生成Change ID，尚未应用 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [line-8381](../WP07-04/AC-MAPPING.md#L218) L8381–8414 | A17 · `PoCloseView` · 关闭提案待取证，不默认CLOSED | A 收货关闭与采购执行、财务结清分开。跨账簿关闭不在本卡。 |
| [line-8415](../WP07-04/AC-MAPPING.md#L219) L8415–8427 | A18 · `PoExportView` · 导出已排队：无文件hash时不显示已下载 | 撤权、迟到及恢复留 WP14-08 联验。缺失实现无责任卡。 |
| [line-8428](../WP07-04/AC-MAPPING.md#L220) L8428–8441 | A19 · `PoOperationView` · 工程反馈本地登记，等待PLM回执 | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [line-8442](../WP07-04/AC-MAPPING.md#L221) L8442–8453 | A20 · `PoCommandObservation` · 查询未观察到本地命令，不证明原事务没有执行 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-8454](../WP07-04/AC-MAPPING.md#L222) L8454–8502 | A21 · `AdapterResult<CommercialCheckResult>` · 原币费用不能承接的能力检查，零PO副作用 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-8503](../WP07-04/AC-MAPPING.md#L223) L8503–8519 | A22 · `RevokeResultBody` · 上游RFQ fence在E03后只能TOO_LATE，不能抹去已建PO | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-8520](../WP07-04/AC-MAPPING.md#L224) L8520–8552 | A23 · `PoTechnicalRelease` · 技术发布接收完整输入，不是自动改旧PO | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [line-8553](../WP07-04/AC-MAPPING.md#L225) L8553–8573 | A24 · `PoEngineeringReceipt` · 接收阶段只能RECEIVED，尚无AppliedReference | 工程影响扫描由 WP05-25 接续。工程采用及后果由 WP05-27、WP05-36 接续。 |
| [line-8574](../WP07-04/AC-MAPPING.md#L226) L8574–8638 | A25 · `PoFulfillmentFact` · 原实收记录的有据后继更正：最新30不是40+30 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-8639](../WP07-04/AC-MAPPING.md#L227) L8639–8699 | A26 · `PoFulfillmentFact` · 独立真实退回10，不是信用票据，收到后不自动重开10采购 | 沿用采购到货及 WP10-14 实收原件。质量商业采用由 WP07-07 接续，其余未实施入口无新增责任卡。 |
| [line-8700](../WP07-04/AC-MAPPING.md#L228) L8700–8705 | 14.4.1 REV1受影响链的追加完整例（不重编号E/C/R/A原例） | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |
| [line-8706](../WP07-04/AC-MAPPING.md#L229) L8706–8731 | V01 · `PoSupplierResponseStatement` · 受信Owner对E14返回的精确接受链成员 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-8732](../WP07-04/AC-MAPPING.md#L230) L8732–8761 | V02 · `PoSupplierResponseStatement` · 同Schedule后继COUNTEROFFER，精确指向V01 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-8762](../WP07-04/AC-MAPPING.md#L231) L8762–8792 | V03 · `PoSupplierResponseHead` · 记录V02后GET supplier-response-heads当前头 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-8793](../WP07-04/AC-MAPPING.md#L232) L8793–8809 | V04 · `PoProblem` · 再用E16旧头执行新confirmation时409 | 沿用建单、商业发行和供应回应证据。原卡未测的独立商业功能无新增责任卡。 |
| [line-8810](../WP07-04/AC-MAPPING.md#L233) L8810–8900 | P01 · `PoReceivingPermit` · 独立分支：E21b开始后技术Hold，GET原Permit | A 监视已登记的未决许可，等待正式无效果原件，阻断新许可。未覆盖全部软排空及技术停止组合。 |
| [line-8901](../WP07-04/AC-MAPPING.md#L234) L8901–8917 | P02 · `PoProblem` · 原量新commit被硬停拒绝，历史真实结果另接证 | A 监视已登记的未决许可，等待正式无效果原件，阻断新许可。未覆盖全部软排空及技术停止组合。 |
| [line-8918](../WP07-04/AC-MAPPING.md#L235) L8918–8940 | P03 · `PoNoReceiptProof` · GR查询原开始操作确实无效果后，才可close-no-effect | A 监视已登记的未决许可，等待正式无效果原件，阻断新许可。未覆盖全部软排空及技术停止组合。 |
| [line-8941](../WP07-04/AC-MAPPING.md#L236) L8941–8960 | W01 · `PoCommandResult` · A05 apply的202受理，此时NewRevision未生成 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [line-8961](../WP07-04/AC-MAPPING.md#L237) L8961–9270 | W02 · `PoChangeWorkView` · GET W01.resultUrl，重启前后同一个工作记录 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [line-9271](../WP07-04/AC-MAPPING.md#L238) L9271–9279 | W03 · `PoWorkResume` · POST /changes/{W02.changeId}/resume，原申请不改 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [line-9280](../WP07-04/AC-MAPPING.md#L239) L9280–9331 | W04 · `PoDependencyResultInput` · GR原operationKey查询结果送内部dependency-results | 显式续办按原工作版本和原锁裁决，已提交阶段才可继续。后台租约及远程查询调度无责任卡。 |
| [line-9332](../WP07-04/AC-MAPPING.md#L240) L9332–9383 | W04a · `PoDependencyEvidenceSet` · READY保存的精确证据集，3项当前头 | 显式续办按原工作版本和原锁裁决，已提交阶段才可继续。后台租约及远程查询调度无责任卡。 |
| [line-9384](../WP07-04/AC-MAPPING.md#L241) L9384–9750 | W05 · `PoChangeWorkView` · 同Work当前READY，仍待唯一最后事务 | 显式续办按原工作版本和原锁裁决，已提交阶段才可继续。后台租约及远程查询调度无责任卡。 |
| [line-9751](../WP07-04/AC-MAPPING.md#L242) L9751–9787 | W06 · `PoChangeApplication` · 最后事务生成唯一新Revision和两个Transfer的不可变结果 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [line-9788](../WP07-04/AC-MAPPING.md#L243) L9788–10160 | W07 · `PoChangeWorkView` · GET work返回APPLIED，再resume也不会再转移 | B 只转未履约数量，保留原件及原键，核对转移守恒。完整独立审批和全部竞争向量留验。 |
| [line-10161](../WP07-04/AC-MAPPING.md#L244) L10161–10209 | D01 · `PoDependencyRequest` · 持久Supplier协议请求，原提案种子为空 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [line-10210](../WP07-04/AC-MAPPING.md#L245) L10210–10256 | D02 · `PoDependencyResultInput` · 批准后才到的原条件同意 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [line-10257](../WP07-04/AC-MAPPING.md#L246) L10257–10307 | D03 · `PoDependencyResultInput` · 同意的有权后继撤回，不是删除D02 | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [line-10308](../WP07-04/AC-MAPPING.md#L247) L10308–10462 | D04 · `PoCancellationWorkView` · 查询同Work，当前WITHDRAWN，不存在Application | A 核原条件、专业证明、版本、未满足时保留工作。外部动态结果全配方和提交后撤回联验未运行。 |
| [line-10463](../WP07-04/AC-MAPPING.md#L248) L10463–10559 | 14.5 已声明的跨步骤字段绑定 | 跨域完整配方留 WP14-04 联验。缺失实现无责任卡。 |

## 9 项修订

| 修订编号 | 类别 | 实测边界及出口 |
|---|---|---|
| `DR-COM-PR-N01-AUTHORITY-VERSION::AC-W5-COM-01-P` | HISTORICAL_STATIC | 保留 N01 修订的历史静态结论，不计入本轮执行。 |
| `DR-COM-PR-N01-AUTHORITY-VERSION::AC-W5-COM-01-N` | HISTORICAL_STATIC | 保留 N01 修订的历史静态结论，不计入本轮执行。 |
| `DR-COM-PR-N01-AUTHORITY-VERSION::AC-W5-COM-01-R` | RUNTIME | A 核原 Grant 版本与 PR 执行原件。WP07-02 接续生产审批应用。 |
| `DR-COM-SUB-COST-RECEIPT-VS-ACCEPTANCE::COM-SUB-COST-RECEIPT-VS-ACCEPTANCE-POS` | RUNTIME | 未改变成本、验收基数与财务凭据。委外责任由 WP07-12 接续，财务组合留 WP14-06 联验。 |
| `DR-COM-SUB-COST-RECEIPT-VS-ACCEPTANCE::COM-SUB-COST-RECEIPT-VS-ACCEPTANCE-NEG` | RUNTIME | 未改变成本、验收基数与财务凭据。委外责任由 WP07-12 接续，财务组合留 WP14-06 联验。 |
| `DR-COM-RFQ-PR-SOURCE-STATE-ADAPTER::COM-RFQ-PR-SOURCE-STATE-ADAPTER-POS` | RUNTIME | 保留原 EXECUTED 与 RFQ 独立结果，不以取消代 Claim 释放。WP07-02 接续完整来源账。 |
| `DR-COM-RFQ-PR-SOURCE-STATE-ADAPTER::COM-RFQ-PR-SOURCE-STATE-ADAPTER-NEG` | RUNTIME | 保留原 EXECUTED 与 RFQ 独立结果，不以取消代 Claim 释放。WP07-02 接续完整来源账。 |
| `DR-COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION::COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION-POS` | RUNTIME | A 采用原 GR 逐叶范围、IN 及库存原件。非前缀 VOID 仍保护原量，WP07-07 接续质量应用。 |
| `DR-COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION::COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION-NEG` | RUNTIME | A 采用原 GR 逐叶范围、IN 及库存原件。非前缀 VOID 仍保护原量，WP07-07 接续质量应用。 |
