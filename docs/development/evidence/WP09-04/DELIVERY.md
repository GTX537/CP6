# WP09-04 来料检验独立决定与双交接

本机 DEV-4 在 CP6 的 `codex/wp09-04` 上实施。派工基线为 `origin/main@7a0aa37057d2a467075159fb6384085a7c79bef1`。范围和验收取自 [WP09-04 原卡](../../task-plans/WP09.md#wp09-04) 与 [任务定义](../../task-definitions.json)。开工时 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP02-13b、WP09-03 均为 DONE。独占资源为 QA-IQC-01、quality-current-guard、QcInspectionService.cs、QcInspectionController.cs、QcInspectionView.vue 和 WmsPhase5ServiceTests.cs。与派工中 WP12-12 及随后观察到的 WP13-01 登记集合无交集。BUG-1452-FENCE 的占用以主总控派工说明为据，基线任务定义没有同名条目。

## 实施范围和写者台账

| 入口 | 写者、采用范围及边界 |
| --- | --- |
| `/api/wms/qc-inspection/purchase/v1/tasks/{task}/disposition` | IQC 从真实已过账 GR 叶、IN 与 Stock 已提交原件、QAP 原目录和 WP09-03 完整快照取得准入。GET 按原检验任务、GR 历史及专业证据门披露。目标绑定的强标签包含任务、观察和处置版本。 |
| `POST packets` | 编制人按当前任务送审。全分区校验覆盖原坐标的全部有效段。DELTA 只替换声明段，未变段复用原分区，原测量引用、失败历史及当前复核一并受快照约束。没有获准推断时不从计数抽样或测点推广整段。 |
| `POST reviews` 与 `POST decisions` | 复核整份冻结包，禁止编制人和唯一采集者自批。审核拒绝只留下审核结果。执行时核对当前签发、授权、观察头、范围、已有使用和族目录。一个事务写入决定、分区、流前驱、证明、族头、两份独立消息、原命令和审计。完全撤回发出全待定后继。承接操作只转移义务，不签质量放行。 |
| `GET deliveries/{message}` 与 `GET decisions/{decision}/scope-proof` | 两腿各取原键、原字节。GR 包含准确行绑定，Stock 只含实收源、原叶和反算局部坐标。两个信封共用语义摘要和专业决定。可通过原流位置重建消息键。既有 IN 接收端按同一专业决定查原件，只写 RECEIVED。 |
| `GET operations/{key}` | 复用原命令日志和 actor 键域。先重核当前主体、任务范围、来源、专业记录和原处置证据，再返回原结果或判同键异文。确认回滚的 40001、40P01 整笔同键重试，未知提交只查原键。 |
| IQC 观察后继、取消和 GR VOID | 已用测量更正、复核变动、复测及裁决同事务撤销当前性并留下影响和唤醒原件。已有决定时禁止以取消执行代替撤回。GR 已验证纠错原件后只处理已登记且有效范围变化的原叶。未登记仍按既有 GR 合同，旧原件和历史消息保留。 |
| IF03、IF04 | 参加者只在同一个可信租户、连接、原生事务内工作。普通使用校验精确接受段和所有相交义务。质量应用校验完整范围及原语义摘要。原库存结果由登记消费者读取，QAP 解析、使用事实和 IQC 反查索引随外层事务提交或回滚。没有正式端口时拒绝。 |
| 旧 `POST /api/wms/qc-inspection/{no}/judge` | 保留旧 QcInspectionService 的自动收货与 Lot 行为。新入口不调用该写者，不创建 Movement、第二次收货、Lot、退货、NCR 或财务信用。不启用新生产写者，切换归 WP14-09。 |

## 共用文件及锁序

- `IqcInspectionOwnerV1.cs`、`IqcObservationContractV1.cs`、`IqcObservationStateV1.cs`、`IqcInspectionOwnerV1.Observations.cs` 共用普通读门、原命令、复测裁决和更正事务。原回执未涉及处置时省略新增字段。新增原件只读已提交事务，任务锁复用 `OwnerAdmissionLocksV1`。
- `QualityPolicyOwnerV1.PurchaseAdmission.cs` 在会改变资格的入口预取目录写锁。`QualityPolicyOwnerV1.Disclosure.cs` 和 `IqcQualityResultReaderV1.cs` 重用专业任务范围和原件授权。`QualityPolicyOwnerV1.Final.cs` 限制 R5 参与者及效果种类。已有 QAP 目录、解析、Use 和 Outbox 继续由 QAP 保存。
- IQC 正向路径依次经过现有 Scope、采购 GR／PO 与 IN 已过账准入、技术和专业依据、目录 36、QAP 40、IQC 任务根 41、原件与日志。最终复验沿用原准入。Stock 在已持原来源和 Scope 的外层事务进入，先读登记库存资格，再取同一专业门，真实结果形成后记录使用。GR 作废在其原 Serializable 事务、原采购根及纠错原件核实后，按叶有序获取全部相关目录，再进入 QAP 和任务根。
- `GoodsReceiptProviderV1.Scope.cs` 在已核实的有效范围变化点调用 IQC 失效逻辑。迁移只在 `cp6_wms_iqc_v1` 增加表、索引和只含原叶标识的登记视图。逐项清除默认 ACL，按业务原件与 schema 的直接权限授予读取和追加，保留 TenantId。无新触发器，无其他 Owner 表结构改动。
- HTTP 路由以动词和模板加入 `OwnerPermissionRoutes.cs`，沿用 QcInspectionController 的封闭 JSON 解析、请求键、大小限制、no-store 及同体错误。`Program.cs` 未改。前端沿用 IqcPurchaseWorkbench 的身份切换、恢复及编辑模型。既有 IQC 夹具只补充专业审批、Stock 结果和证据读取前置，无旧断言变更。

## 回执比较盘点

| 入口 | 比较 | 缺字段处理 |
| --- | --- | --- |
| 所有处置写入及查回 | 身份、请求序号、原请求键、任务、原收货和原叶 UUID 值、动作、快照摘要与安全整数版本 | 自有属性、非空字符串、非零 UUID 和合法数值都须成立。错误或迟到响应不清其他操作。 |
| 冻结 | 原快照、下一处置版、冻结包 ID 和摘要 | 缺任何一侧均保留查询，不用空值比较。 |
| 独立审核 | 双侧包 ID、摘要、原审核意图和落库结论 | 未给审核结论、单侧缺或两侧同缺均拒绝。 |
| 执行 | 双侧包 ID、摘要、版本、操作种类、决定 ID、正序号、不同的 GR 和 Stock 键 | 普通决定缺任一键均拒绝。转移只接受 TRANSFERRED 且不得夹带决定或两腿键。 |
| 处置投影（R1） | `currentDisposition` 与 `lastDecision.reference` 均须属于 `QA-IQC`，逐项比较 UUID、序号对应的版本和原摘要。两腿分别匹配原决定的 GR、Stock 键与当前服务提供的状态 | 双缺、单缺、空值、错 Owner、同键、伪应用或状态错位均清空旧投影。失效后的原件只供追溯。 |
| 转移审核（R1） | 原任务族、接收族、开放段、转出段和保留段。全待定展示分区覆盖原叶，转出和保留互斥且合计覆盖开放义务 | 缺声明、缺族、无保留字段、重叠、缺口或越界均不提供批准和执行。明确的空余段只允许全部转出。 |

恢复记录按 identityStamp 保存原键、强标签和原正文。UNKNOWN 时只查原件，确认回滚可重发同体。开始编辑、选槽、移除或追加分段、恢复全待定、返回来源、切换任务、换身份与确定成功后的重读都不沿用旧草稿键。未决请求锁定编辑，只有显式放弃确认回滚的原稿才可产生新意图。审核退回与写入前的拒绝分开显示。

## 原验收清单

下表按 [operations.json 第 22 项](../../assessments/20261011/catalogs/operations.json) 的零基下标及 [台账](../../roadmap.json) 逐项核对。定向证据只证明列出的实际运行范围，原数值、跨域组合及生产条件未完整复现的条目保持未证。前置证据见 [WP09-02](../WP09-02/DELIVERY.md) 与 [WP09-03](../WP09-03/DELIVERY.md)。

| 原件 | 断言 | 本次结论 | 证据或去向 |
| --- | --- | --- | --- |
| `AC-IQC-001` | 空白页有SiteA源读权无Task，I03/I04，返回真实GR源/范围/当前头，无Task/Stock写 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-002` | 不可见SiteB候选，I03，不泄露B源，无权Ref I04=404 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-003` | 原GR source与真实ReceiptSubject不符，IG01，拒绝SOURCE_MAPPING_CONFLICT，无Task成功 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-004` | 两个请求键同source/policy/population/cycle，并发I06，UQ仅一个T1，两原请求映射同Task | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-005` | QAP REQUIRED已登记且Task创建超时，读目录，OPEN REQUIRED_INSPECTION真实存在，Stock仍PENDING | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-006` | FamilyHook未注册，QAP解析，UNKNOWN/FAMILY_REGISTRY_NOT_READY，无临时Family或Task假成功 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-007` | IG01原成功响应丢失，IG02原键，原CREATED/taskRef，Task计数不增 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-008` | 同requestKey不同source，IG01，409，原请求正文/映射不覆盖 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-009` | IN采购Quality提示，映射原GR源，只读/唤醒原请求，不创建第二IQC入口 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-010` | Policy UNKNOWN，I06，PENDING或明确拒绝，无ExemptionRecord/PASS | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-011` | 分派人不具方法/Site资格，I08，403/422，TaskRevision/assignee不变 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-012` | 已分派A，B无执行委托，I09，403，不绕分派开始 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-013` | 两人同Task expected1更新，I08/I09，一赢家，另一409保输入 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-014` | 取消未决Task，I10，TaskCANCELLED而Family仍OPEN，不发Quality ACCEPTED | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-015` | 取消后原注册重放，IG01，回原注册receipt，I07仍CANCELLED，新执行需有据cycle | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-016` | 完整N100但只读20成员第一页，I13/I41，INCOMPLETE_POPULATION，不取第一页10冒完整抽样 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-017` | 同member重复取两次，I13，回原样本或409，样本计数不增 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-018` | 抽样集合外member，I13，拒绝，不因合格值可看就换样本 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-019` | FULL_COUNT100只录90，I15/I20，完整缺10清单，不能A100 | 局部验证 | 不完整快照拒绝签发。无专业推断时不推及未测量范围，见 incomplete_snapshot |
| `AC-IQC-020` | 批准COUNT_TABLE n10且全前提，I41，准确P100 inference，I22另独立批准后才A100 | 未验证 | COUNT_TABLE 批准推断及 P100 全链仍未证，专业签发与逐叶联验见 WP14-04 |
| `AC-IQC-021` | 样本10全好但缺同质/标准批准，I41/I22，SAMPLE_INFERENCE_UNPROVEN，无A100 | 局部验证 | 不完整快照拒绝签发。无专业推断时不推及未测量范围，见 incomplete_snapshot |
| `AC-IQC-022` | 连续测点均PASS，Plan POINTS_ONLY，I41，inferableRanges为空，禁止整段接受 | 局部验证 | 不完整快照拒绝签发。无专业推断时不推及未测量范围，见 incomplete_snapshot |
| `AC-IQC-023` | 同样本换Site/lot/purpose，I41，拒覆盖复用，旧样本历史不改 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-024` | C原P40后到D60，I05/IG01，C保P40/TaskC，D沿原Q28建P60/TaskD，禁止母P100替代逐叶人口 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-025` | C40/D60同母域但不同原InspectionSource，请求共享任务，422 MULTI_INSPECTION_SOURCE_UNSUPPORTED，已有两逐叶Task/Family/消费者身份不变 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-026` | 数字10.2用错误单位/无转换，I14，原值保留、评价UNKNOWN，不四舍五入或猜单位 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-027` | 离散范围0..1.5，I13，UNIT_NOT_EXACT，无半件样本 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-028` | 方法要求设备校准且证书过期，I16，RETURN/UNKNOWN，不能VERIFIED | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-029` | 方法要求环境温度但未录，I16，具体缺项，历史读可用 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-030` | 原照片Ref同id/version不同hash，I34，CONFLICT，不以新文件覆盖旧原件 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-031` | 测量v1被退回，补正v2，v1内容/observedAt保持，v2 previousRef=v1和reason必需 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-032` | 作者兼复核员试批自己唯一采集包，I16/I22，SEGREGATION_VIOLATION，无专业批准 | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-033` | 当前Decision已用槽measurement1，CORRECTION或获准复测激活保存，同commit测量后继与Family REOPEN/Impact，通知未到也阻新用 | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-034` | 仅系统evaluation PASS未有专业审批，查Stock，不得Quality ACCEPTED或库存放行 | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-035` | 分区A0..90/R90..100，I20，90/10且并集100，校验不写Decision | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-036` | A0..90/R85..100交叉，I22，RANGE_OVERLAP，全部专业写集回滚 | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-037` | A0..90/R95..100遗漏5，I22，RANGE_GAP，不把遗漏当PASS | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-038` | scope洞20..40，分区跨洞，I22，CROSSES_VOID，无Math.Min/压缩 | 规则验证 | H6_original_coordinates 在有洞的原百件坐标上验证合法分区和跨洞拒绝。新范围重评链未证 |
| `AC-IQC-039` | 范围101超过原100，I22，RANGE_OUTSIDE_SCOPE，不能截为100 | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-040` | 旧90更正5为拒绝，DELTA，新完整85/15，旧90/10不可变且不累加175 | 本卡定向 | H5_successor 与 IF03_IF04 用原分区、DELTA、全待定撤回及原键恢复。消费端另验 |
| `AC-IQC-041` | scope2第一次送DELTA，I22，NEW_SCOPE_REQUIRES_FULL_SNAPSHOT，不能沿旧scope | 部分覆盖 | 原坐标保留，旧范围禁止改签。专业范围重评和新周期需新授权原件，跨域联验见 WP14-04 |
| `AC-IQC-042` | 有权scope2 E80和完整新70/10，I22，新Decision/Proof/Binding同commit，旧原100/90/10保留 | 部分覆盖 | 原坐标保留，旧范围禁止改签。专业范围重评和新周期需新授权原件，跨域联验见 WP14-04 |
| `AC-IQC-043` | 送审后ResultSet更改，I22旧packet，RESULT_SET_CHANGED，旧签名不绑定新结果 | 部分覆盖 | H4_H6 复测专业撤权、旧包重提及已用槽更正。未单独重放在冻结与批准之间更改全部结果集的原轨迹 |
| `AC-IQC-044` | 专业授权预读后撤销先提交，I22，当前门403，无Decision和双Outbox | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-045` | 审核RETURN/REJECT，I22，仅审核记录/草稿门，无Stock REJECTED量 | 本卡定向 | rejected_review、H4_H6，过期审批或第二份交接异常无孤立决定 |
| `AC-IQC-046` | APPROVED事务中任一Proof写失败，整体rollback，无孤Decision/Head/Outbox/序号 | 本卡定向 | rejected_review、H4_H6，过期审批或第二份交接异常无孤立决定 |
| `AC-IQC-047` | 批准成功响应丢，I35原键，同Decision/FamilyCut/两Delivery，版本不再增加 | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-048` | WITHDRAW当前专业资格，I25，currentDisposition清/OPEN重开/有权PENDING后继/两Outbox同commit | 本卡定向 | H5_successor 与 IF03_IF04 用原分区、DELTA、全待定撤回及原键恢复。消费端另验 |
| `AC-IQC-049` | 旧OPEN存在后新EXEMPT政策，F03/F01，完整目录阻新skip，不因新policy或Task空表通过 | 局部验证 | WP09-02 同目录与存量义务。IF03_IF04 验当前专业门，未穷举目录竞争 |
| `AC-IQC-050` | 空目录无Legacy/Alias完整证明，I29，UNKNOWN，不能假COMPLETE零义务 | 局部验证 | WP09-02 同目录与存量义务。IF03_IF04 验当前专业门，未穷举目录竞争 |
| `AC-IQC-051` | TRANSFER旧40给新族，I31，旧TRANSFERRED和新OPEN40原子、成员都保留 | 局部验证 | H6_transfer 在完整目录内核对承接段与保留段，独立新政策签发未验 |
| `AC-IQC-052` | TRANSFER漏10或跨domain，I31，拒绝，旧OPEN完整保留 | 局部验证 | H6_transfer 在完整目录内核对承接段与保留段，独立新政策签发未验 |
| `AC-IQC-053` | REPLACE_FAMILY另新policy，I31，旧Family永留目录，不能删旧未决 | 局部验证 | H6_transfer 在完整目录内核对承接段与保留段，独立新政策签发未验 |
| `AC-IQC-054` | 新Family建立与FinalGuard竞争，同36/40，没有目录phantom，后者读完整新增头 | 局部验证 | WP09-02 同目录与存量义务。IF03_IF04 验当前专业门，未穷举目录竞争 |
| `AC-IQC-055` | 旧FamilyDisposition绑定head3、现head4，F01，STALE_FAMILY_PROOF/OPEN，旧current布尔无效 | 局部验证 | WP09-02 同目录与存量义务。IF03_IF04 验当前专业门，未穷举目录竞争 |
| `AC-IQC-056` | Hook成功丢回应，I32原key，同目录/头/receipt，不新obligationId | 部分覆盖 | H6_transfer 原键查回同一回执。真实提交丢回包注入在 H4_H6 的决定事务 |
| `AC-IQC-057` | D1专业已提交但GR只202，I27，显示RECEIVED，不标GR已Accepted90 | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `AC-IQC-058` | GR先应用D1、Stock待应用，I40，GR90/10，Available0或null，四轴分开 | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `AC-IQC-059` | Stock先应用D1、GR未应用，I40，Stock原观察90，GR仍待，恢复GR不重做Stock | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `AC-IQC-060` | 同Canonical通知换scopeBindings，GR ingest，Conflict，冻结绑定不可覆盖 | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `AC-IQC-061` | 旧scope消息晚到，GR reducer，历史保留、不移动新scope当前头 | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `AC-IQC-062` | 新scope消息先到但scope未实际建立，入站，PENDING_SCOPE，真实scope提交Wake后原槽续办 | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `AC-IQC-063` | Commercial80新scope但Quality未重评，I40，required/projected不同，不展示旧Accepted90为当前 | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `AC-IQC-064` | 相同Quality决定重发，GR reducer，原AcceptanceApplication，PO投影由GR原唯一键无第二累计 | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `AC-IQC-065` | 8位实际质量量不能表示为PO6位，GR原投影，保原质量事实，PO PRECISION_BLOCKED不舍掉量 | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `AC-IQC-066` | NONE与EXEMPT登记，IG01，原EXEMPT_RECORDED/真实依据，policy.mode保区别，无测量PASS | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-067` | Stock未找到Root，原入口，Ingress PENDING_SOURCE、applicationId=null，不造占位Root | 仅提供交接 | 真实库存应用、非当前段、其他限制及可用量归 WP10-46 |
| `AC-IQC-068` | Root真正提交，持久Wake/重启扫描，原Canonical应用一次，PhysicalDelta0 | 仅提供交接 | 真实库存应用、非当前段、其他限制及可用量归 WP10-46 |
| `AC-IQC-069` | 原100已发20、Hold0..25，Stock应用，current5/noncurrent20、APPLIED_WITH_NONCURRENT_SUBJECTS，无回库 | 仅提供交接 | 真实库存应用、非当前段、其他限制及可用量归 WP10-46 |
| `AC-IQC-070` | 质量A90而预留30，I40，Stock真实可用60，GR Accepted90保持 | 仅提供交接 | 真实库存应用、非当前段、其他限制及可用量归 WP10-46 |
| `AC-IQC-071` | 另召回/技术限制未解除，Stock应用质量，不清其它Owner限制，不承诺Available90 | 仅提供交接 | 真实库存应用、非当前段、其他限制及可用量归 WP10-46 |
| `AC-IQC-072` | IQC REOPEN先获共同门，Stock新SHIP，拒绝且无movement，即使消息未到 | 局部验证 | IF03_IF04 采用登记结果、范围和同事务回滚。Stock 实际效果及并发赢家归 WP10-46、WP14-08 |
| `AC-IQC-073` | Stock SHIP先真实commit，IQC随后REOPEN，保原出库/Use并生成影响，不抹历史 | 局部验证 | IF03_IF04 采用登记结果、范围和同事务回滚。Stock 实际效果及并发赢家归 WP10-46、WP14-08 |
| `AC-IQC-074` | Source correction先commit，旧专业packet/旧Stock当前应用，拒当前权限，旧事实留历史 | 部分覆盖 | 原坐标保留，旧范围禁止改签。专业范围重评和新周期需新授权原件，跨域联验见 WP14-04 |
| `AC-IQC-075` | 专业或Stock先commit，Source后纠正，已成receipt留历史，新scope重新OPEN并需新FULL | 部分覆盖 | 原坐标保留，旧范围禁止改签。专业范围重评和新周期需新授权原件，跨域联验见 WP14-04 |
| `AC-IQC-076` | 只有REST/TTL/Outbox无same-Uow采用，REAL新执行，OWNER_PROTOCOL_NOT_READY，不宣称即时屏障 | 局部验证 | IF03_IF04 采用登记结果、范围和同事务回滚。Stock 实际效果及并发赢家归 WP10-46、WP14-08 |
| `AC-IQC-077` | seq3 prev2而Applied1，入站，GAP持久/Observed3/Applied1，无application假id | 仅提供原件 | H5_successor 原序号链及原键，入站水位、租约和重启续办归 WP07-07、WP10-46 |
| `AC-IQC-078` | seq2真实应用并Wake，重启后，原seq3继续同Canonical，Applied3只一次 | 仅提供原件 | H5_successor 原序号链及原键，入站水位、租约和重启续办归 WP07-07、WP10-46 |
| `AC-IQC-079` | 旧lease1与接管lease2竞争，最终CAS，旧1不能覆盖新2，原业务键不换 | 仅提供原件 | H5_successor 原序号链及原键，入站水位、租约和重启续办归 WP07-07、WP10-46 |
| `AC-IQC-080` | 同序同键异文，入站，Conflict保原两份证据，无last-arrival覆盖 | 仅提供原件 | H5_successor 原序号链及原键，入站水位、租约和重启续办归 WP07-07、WP10-46 |
| `AC-IQC-081` | 提交后网络超时/lookup UNAVAILABLE，I28，UNKNOWN保原key，不重开新Decision/ID | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-082` | 跨租户同ID或DEMO进REAL，接收前认证，拒绝且生产Canonical/Head/Gap无写 | 局部验证 | Main HTTP 封闭请求、H2_http 逐字节拒绝和 WP09-03 读门，跨域恶意重放归 WP14-08 |
| `AC-IQC-083` | Producer应用权失效，恢复，BLOCKED_AUTH保原receipt，历史读按当前读权 | 局部验证 | IF03_IF04 采用登记结果、范围和同事务回滚。Stock 实际效果及并发赢家归 WP10-46、WP14-08 |
| `AC-IQC-084` | process内Wake丢失，启动及到期数据库扫描，等待事实仍可见，无无限仅回第一次等待 | 仅提供原件 | H5_successor 原序号链及原键，入站水位、租约和重启续办归 WP07-07、WP10-46 |
| `AC-IQC-085` | 旧默认PASS/自动收货writer仍活动，I37，BLOCKED且WriterEpoch/newWriterActivated不变 | 未切换 | 旧入口保持，真实迁移、演练与启用归 WP14-09 |
| `AC-IQC-086` | 旧数据无样本/授权/映射，导入只读，UNPROVEN，不补签名/新Lot/第二收货 | 未切换 | 旧入口保持，真实迁移、演练与启用归 WP14-09 |
| `AC-IQC-087` | 审查旧实体/Context，源码证据，承认Tenant过滤/盖章与RowVersion继承，不误称不存在 | 未切换 | 旧入口保持，真实迁移、演练与启用归 WP14-09 |
| `AC-IQC-088` | TechnicalNA合法但独立必检R-LABEL，解析，REQUIRED建Task，无伪Baseline，非NONE | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-089` | NA撤销/质量要求新头先变，最终门，旧计划资格拒，历史原件保持 | 局部验证 | Main HTTP 封闭请求、H2_http 逐字节拒绝和 WP09-03 读门，跨域恶意重放归 WP14-08 |
| `AC-IQC-090` | 原100仅豁免0..40，请求60..100同量，最终坐标核，拒绝，不当额度或改造domain | 局部验证 | IF03_IF04 采用登记结果、范围和同事务回滚。Stock 实际效果及并发赢家归 WP10-46、WP14-08 |
| `AC-IQC-091` | 局部D0..10映射canonical40..50，授权仅0..40，FinalGuard，COORDINATE_NOT_AUTHORIZED，无裁剪 | 局部验证 | IF03_IF04 采用登记结果、范围和同事务回滚。Stock 实际效果及并发赢家归 WP10-46、WP14-08 |
| `AC-IQC-092` | 请求body试改state/tenant/semanticDigest来源或多余字段，400/403，无用户自签权威记录 | 局部验证 | Main HTTP 封闭请求、H2_http 逐字节拒绝和 WP09-03 读门，跨域恶意重放归 WP14-08 |
| `AC-IQC-093` | 一次错误只关联某方法/源，有权历史查询，仍可读，禁止全局误BLOCK | 局部验证 | Main HTTP 封闭请求、H2_http 逐字节拒绝和 WP09-03 读门，跨域恶意重放归 WP14-08 |
| `AC-IQC-094` | 专业Rejected10，检查后置，无退货/报废/NCR主单/Finance信用由IQC自动创建 | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-095` | 本册静态Markdown/JSON/hash检查，观察状态，所有业务AC仍NOT_RUN、Executed0，不能记设计接受或生产PASS | 仅核对清单 | 静态接受不作生产证明 |
| `AC-IQC-096` | 同槽已有FAIL head后顺序第二INITIAL，含换measurementId/样本别名，I14，409 SLOT_ALREADY_OBSERVED，原Head/失败/目录不变 | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-097` | 同空槽两不同requestKey并发INITIAL，I14，恰一InitialClaim和一赢家，另一409，重启不清claim | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-098` | 原标准允许一次两观察复测，I43–I46/I50后实测复核，新增两获准槽且原FAIL保留，未经Ruling仍INCONCLUSIVE | 前置证据，未复跑全部原步骤 | WP09-03 检验任务与测量、WP09-02 抽样门。采购逐叶合验见 WP14-04 |
| `AC-IQC-099` | 旧Decision已用槽发生CORRECTION/episode/ruling，共同门，ResultSet+REOPEN/Impact同commit，Outbox未到也阻新用 | 本卡定向 | H4_H6 在四十件实收上验证分区、独立审核、原键与更正。未冒认百件场景或下游已生效 |
| `AC-IQC-100` | I30读旧F1 OPEN100和接收F2，准确内容批准TRANSFER40/RETAIN60，I31，旧转移40/仍OPEN60、新OPEN40同commit | 局部验证 | H6_transfer 在完整目录内核对承接段与保留段，独立新政策签发未验 |
| `AC-IQC-101` | 批准后篡改allocation或任一旧新Head，I31，CONTENT_APPROVAL_STALE，无目录/义务/Stock效果 | 局部验证 | H6_transfer 在完整目录内核对承接段与保留段，独立新政策签发未验 |
| `AC-IQC-102` | 原VOID20形成有洞P80，Q26/Q48与I43–I46逐80槽复用批准后I49，T1/100保历史、T2/80新建，70PASS/10FAIL均保 | 部分覆盖 | 原坐标保留，旧范围禁止改签。专业范围重评和新周期需新授权原件，跨域联验见 WP14-04 |
| `AC-IQC-103` | P80复用漏槽、方法/复核/Owner头变化或复用批准过时，I49/I15/I22，拒激活或拒新FULL，无旧PASS冒当前 | 部分覆盖 | 原坐标保留，旧范围禁止改签。专业范围重评和新周期需新授权原件，跨域联验见 WP14-04 |
| `AC-IQC-104` | SCHEMA_REGISTRY闭合且未知schema/DEMO复杂前驱输入，I34，拒绝，原Owner/IQC原件不被任意JSON替换 | 局部验证 | Main HTTP 封闭请求、H2_http 逐字节拒绝和 WP09-03 读门，跨域恶意重放归 WP14-08 |
| `AC-IQC-105` | IQC-EVIDENCE-1正向、对象键换序、数组换序及非NFC/JSON number/重复key/-0向量，静态实现，得到固定同/异digest或明确拒绝 | 规则验证 | iqc 组复跑原摘要、非 NFC、数字和重复键向量。new2 在数量入口验证负零拒绝。逐项见下表 |
| `AC-IQC-106` | C40/D60各自Q28、IG01、Task/Decision/GR/Stock且任一响应丢，按各原键查询重投，任务/seq/物理量不增 | 局部验证 | 本卡使用实收四十件。异叶、免检与跨仓完整演算归 WP14-04 |
| `AC-IQC-107` | D叶单独更正local20..30，C原scope/InspectionSource/Decision不变，D走独立Q26–I49新FULL，旧D消息仅历史 | 部分覆盖 | 原坐标保留，旧范围禁止改签。专业范围重评和新周期需新授权原件，跨域联验见 WP14-04 |
| `QA-IQC-01::SOURCE::06591f283f31da5a::/vectors/0` | NFC 和 Unicode 键序对应固定摘要 | 前置回归 | Wp0903_Iqc_evidence_matches_published_digest_vectors |
| `QA-IQC-01::SOURCE::06591f283f31da5a::/vectors/1` | 对象键换序摘要相同 | 前置回归 | Wp0903_Iqc_evidence_matches_published_digest_vectors |
| `QA-IQC-01::SOURCE::06591f283f31da5a::/vectors/2` | 数组 A、B 固定摘要 | 前置回归 | Wp0903_Iqc_evidence_matches_published_digest_vectors |
| `QA-IQC-01::SOURCE::06591f283f31da5a::/vectors/3` | 数组 B、A 不同摘要 | 前置回归 | Wp0903_Iqc_evidence_matches_published_digest_vectors |
| `QA-IQC-01::SOURCE::06591f283f31da5a::/vectors/4` | 拒绝非 NFC | 前置回归 | Wp0903_Iqc_evidence_rejects_published_invalid_json_vectors |
| `QA-IQC-01::SOURCE::06591f283f31da5a::/vectors/5` | 拒绝 JSON 数字 | 前置回归 | Wp0903_Iqc_evidence_rejects_published_invalid_json_vectors |
| `QA-IQC-01::SOURCE::06591f283f31da5a::/vectors/6` | 拒绝重复键 | 前置回归 | Wp0903_Iqc_evidence_rejects_published_invalid_json_vectors |
| `QA-IQC-01::SOURCE::06591f283f31da5a::/vectors/7` | 拒绝带符号的零 | 数量入口定向 | H6_original_coordinates 断言分区数量拒绝 -0，不外推到任意文本字段 |
| `QA-IQC-01::SOURCE::83d560aa8f7de662::/E03` | /E03 | 未验证 | COUNT_TABLE 批准推断及 P100 全链仍未证，专业签发与逐叶联验见 WP14-04 |
| `QA-IQC-01::SOURCE::83d560aa8f7de662::/E05` | /E05 | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `QA-IQC-01::SOURCE::83d560aa8f7de662::/E07` | /E07 | 仅提供交接 | 真实库存应用、非当前段、其他限制及可用量归 WP10-46 |
| `QA-IQC-01::SOURCE::709e1399a9e1b6c0::line-806` | ## 14 十类连续演算和持久断言 | 局部验证 | 本卡使用实收四十件。异叶、免检与跨仓完整演算归 WP14-04 |
| `QA-IQC-01::SOURCE::709e1399a9e1b6c0::line-810` | ### 14.1 E01 原SC10 收100与90接受10拒绝 | 仅提供交接 | GR 接收、实际应用及 PO 投影归 WP07-07，Stock 观察归 WP10-46 |
| `QA-IQC-01::SOURCE::709e1399a9e1b6c0::line-822` | ### 14.2 E02 必检预登记但Task服务失败 | 局部验证 | 本卡使用实收四十件。异叶、免检与跨仓完整演算归 WP14-04 |
| `QA-IQC-01::SOURCE::709e1399a9e1b6c0::line-828` | ### 14.3 E03 单一有权P100实测10与采购逐叶40加60 | 未验证 | COUNT_TABLE 批准推断及 P100 全链仍未证，专业签发与逐叶联验见 WP14-04 |
| `QA-IQC-01::SOURCE::709e1399a9e1b6c0::line-834` | ### 14.4 E04 NONE EXEMPT UNKNOWN与技术NA | 局部验证 | 本卡使用实收四十件。异叶、免检与跨仓完整演算归 WP14-04 |
| `QA-IQC-01::SOURCE::709e1399a9e1b6c0::line-848` | ### 14.6 E06 90变85 撤回与专业当前两赢家 | 本卡定向 | H5_successor 与 IF03_IF04 用原分区、DELTA、全待定撤回及原键恢复。消费端另验 |
| `QA-IQC-01::SOURCE::709e1399a9e1b6c0::line-856` | ### 14.7 E07 已发20后的Hold25 | 仅提供交接 | 真实库存应用、非当前段、其他限制及可用量归 WP10-46 |
| `QA-IQC-01::SOURCE::709e1399a9e1b6c0::line-864` | ### 14.8 E08 seq3缺2 重启 租约和响应未知 | 仅提供原件 | H5_successor 原序号链及原键，入站水位、租约和重启续办归 WP07-07、WP10-46 |
| `QA-IQC-01::SOURCE::709e1399a9e1b6c0::line-872` | ### 14.9 E09 正常录入 退回 补正和审核拒绝 | 本卡定向 | rejected_review、H4_H6，过期审批或第二份交接异常无孤立决定 |
| `QA-IQC-01::SOURCE::709e1399a9e1b6c0::line-886` | ## 15 旧代码准确差异与切换门 | 未切换 | 旧入口保持，真实迁移、演练与启用归 WP14-09 |

## 修订验收

| runtime_case_id | 本卡结论及后续 |
| --- | --- |
| `DR-OPS-IF-045::OPS-IF-045-POS` | 采用 WP09-03 的 40–100 单独专业计划，在已实收 40 叶逐槽送审。原四份 DEMO 解析文件的完整替换未复演。 |
| `DR-OPS-IF-045::OPS-IF-045-NEG` | 继承 WP09-02 的逐叶总体和量带门，每次处置核对政策、计划、抽样和测量程序。未扩大 100-only 原政策。 |
| `DR-OPS-IF-046::OPS-IF-046-POS` | 采用原槽、扫描、资格与测量原文的完整快照。旧 FAIL、历史后继及依赖摘要受复核约束。未逐条重放 213 版归档样本。 |
| `DR-OPS-IF-046::OPS-IF-046-NEG` | 已使用的测量发生更正时旧决定失效，原审批过期不能产生第二份接受。归档中 102 处错配全矩阵未执行。 |
| `DR-OPS-IF-047::OPS-IF-047-POS` | 四十件样本按完整 Slot、Head、Review 和 ObservationSnapshotRef 提交。整百批及复测的完整原演算未复跑。 |
| `DR-OPS-IF-047::OPS-IF-047-NEG` | 缺最后一槽、历史被省略或旧摘要不能生成决定。HTTP 拒绝自报权威字段。 |
| `DR-COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION::COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION-POS` | 原 GR 实收叶、原实物域、范围及映射生成 ScopeProof、Binding、Stock 载荷。非前缀 VOID 重开。实际 GR／PO 与库存复合应用归 WP07-07、WP10-46。 |
| `DR-COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION::COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION-NEG` | 旧范围不签新处置，重叠、缺口、越界和错主体拒绝。跨 Owner 全部并发排列仍待 WP14-04、WP14-08。 |
| `DR-OPS-IF-014::OPS-IF-014-POS` | 使用 R5 ORDINARY_STOCK_USE 的 RESERVE 位置和真实 PostgreSQL 结果日志参加 IF03、IF04。库存签发者为测试模拟，生产 Stock 消费未证。 |
| `DR-OPS-IF-014::OPS-IF-014-NEG` | 缺真实结果、非接受段、部分质量应用、错摘要、撤权及撤回后普通使用被拒。外层回滚无使用残留。 |

## 下游与剩余出口

按任务定义反查直接依赖 WP09-04 的全部八条边。下游状态均为派工基线的 PLANNED。下表不改变原卡或台账。

| 下游 | 合同和未覆盖范围 |
| --- | --- |
| [WP07-07](../../task-plans/WP07.md#wp07-07) | 用逐叶原范围证明和完整决定消费 GR 包。验收应用、PO 投影、迟到与冲突由采购 Owner 完成。 |
| [WP09-07](../../task-plans/WP09.md#wp09-07) | 用原决定及 R/H/P 范围建立真实 NCR，不从本卡自动开单。 |
| [WP10-17](../../task-plans/WP10.md#wp10-17) | 采用原叶坐标、已有使用与追溯影响，联验批次召回图。 |
| [WP10-46](../../task-plans/WP10.md#wp10-46) | 真实库存接收、应用、水位、可用量及其他限制由库存 Owner 提供。原结果端口要在同一库存 UoW 中实际接入，库存数量变化不得从本卡推定。 |
| [WP14-04](../../task-plans/WP14.md#wp14-04) | 采购、检验、收货和供给实链，C40／D60、100／80 量带与两端实际回执联验。 |
| [WP14-05](../../task-plans/WP14.md#wp14-05) | 制造补料、质量与实际领用联验。 |
| [WP14-08](../../task-plans/WP14.md#wp14-08) | 跨域撤权、未知提交、晚到消息、租约及读门时间侧信道联验。 |
| [WP14-09](../../task-plans/WP14.md#wp14-09) | 权威专业源注册、真实库前滚、旧写者兼容和受控切换。 |

WP09-03 的已用快照撤销、影响、部分分区更正、同快照未改段复用及义务转移在本卡核对。对已 VOID 的来源，现有 GR 准入拒用旧全叶。新的有洞总体、专业复用授权、逐槽 REUSE／EXCLUDE、新检验周期 I49、计数抽样专业推断没有生产原件和完整运行证明。不能据此宣称 AC-IQC-020、042、102、103、107 已完成。未找到单独覆盖新周期专业签发实现的直接下游卡，交主总控核实归属。旧来源的当前资格必须先失效，后续不得从既有 PASS 自动生成新决定。

## 执行和证据口径

- 原件目录为 `D:/CP6-test-artifacts/WP09-04/exec-20261216T002923Z`。每组 `logs/<步骤>.json` 保存实际命令参数、起止时间、退出码及程序集 SHA-256。对应 `logs/<步骤>.log` 为本机输出。脚本为 `step.ps1`，步骤级互斥证据在 `<步骤>.guard` 及本机 heavy.log。每组先对同程序集、同过滤条件运行带 `--list-tests` 的单独步骤，再执行。端口为本卡 55952–55999 子集，未使用默认 PG 或动态 HTTP 宿主。
- 运行入口为 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP09-04-<步骤> pwsh -NoProfile -File <原件目录>/step.ps1 <步骤> <类型> <筛选>`。构建是 `dotnet build CP6.Tests/CP6.Tests.csproj -c Release --artifacts-path <work>/build -m:1 --disable-build-servers -p:BuildInParallel=false -p:UseSharedCompilation=false -p:RestoreLockedMode=true -nodeReuse:false`。定向测试用 `dotnet test <程序集> --filter <筛选> --logger "trx;LogFileName=<步骤>.trx" --results-directory <原件目录>/trx -- RunConfiguration.MaxCpuCount=1 xUnit.ParallelizeTestCollections=false`。明确设置 DOTNET_ROOT，开发构建 dev 开头的步骤仅为定位，额外禁用分析器。
- 本机 PostgreSQL 18、实际 Main 登录与 Controller HTTP、真实浏览器及原生事务。合成来料、IAM 人员、专业设备与资质、控制文件和 Stock 结果签发者仅限测试。Kestrel 隔离宿主以两名已授权夹具人员分别送审与批准，挂载实际 WMS 来料工作台。另用 Main 原 Program 登录核对错误体。未向外部系统发送消息。
- 首轮 red 的目录前缀错误导致夹具未启动，修正为 permission-consumption 后才取得 red2 的业务红态。dev1 构建读取测试项目时新增的 Stock 夹具尚未列入输入，dev2 完整收齐后通过。flow2 缺 Scope 环境及 QAP 子段解析原件两项失败，修正后复测。added-red 暴露 GR 作废未清当前资格和 QUALITY_APPLY 被误拒两项，均由 check4 原场景复测。不同候选和不同轮次不累计。
- 前端 red-web 3 项中 1 失败，原决定回执不能识别。panel-red 2 项中 1 失败，任务切换解锁后没有刷新。transfer-red 5 项中 1 失败，转移意图错误接收普通决定。浏览器首轮截图位于 `browser/first/`，记录编制、冻结、自批拒绝、独立批准及双待应用。首轮还发现任务顶部状态仍显示待复核，已增加专业决定投影及取消绕过探针。

## 验收结论与探针

| 验收项 | 实证及边界 |
| --- | --- |
| 专业决定与两条独立交接 | 浏览器从实收来源进入，四十件原叶按 [0,39) 接受和 [39,40) 拒绝送审。编制人自批被拒，独立人员批准后另行执行。最终任务显示已记录专业决定，序号 1，采购与库存各自待应用，可用量未证。截图和操作记录见 `browser/00-source.png` 至 `browser/05-pending.png`、`browser/actions.log` 和 `browser/screenshots.sha256`。最后一张截图 SHA-256 为 `793428070e090357afa2a490936494d11be61f2660ce7b43213249a6fcef2d2f`。 |
| 不重复收货或新增 Lot | 决定事务没有正向收货写入。H5 以大写决定 ID 送入原 IN 端，再用规范 ID 重放。原 StockOperation、原叶数量与实物根不变，两次得到同一接收原件。 |
| 缺闭包、无当前独立批准 | incomplete_snapshot 有一个未完成槽。H4_H6 覆盖自批、缺批准和批准后专业资格撤销。rejected_review 覆盖拒绝和第二腿写失败。失败不产生孤立决定或交接。 |
| 现权、租户与恢复 | H2_http 对照正文，检查停用菜单、专业披露撤权和跨租户结果隔离。H4_H6 验证原键首查、授权、强标签、两次整笔重试及真实提交后丢应答。 |
| 当前性与影响 | IF03_IF04 校验接受、拒绝、范围、原摘要、登记使用和外层回滚。quality 结果缺失不能完成。source_void 以 [10,20) 作废实测，旧消息原字节保留。已判定测量更正后旧决定不再是当前。 |

| 自查 | 探针名片段 | 负向条件、红态及复测 |
| --- | --- | --- |
| H1 | H1_only_committed_packet | 同事务保存点内写批准，当前读仍为 FROZEN。另一连接持有的确认切点读不到后提交批准。首次在 flow2 通过。 |
| H2 | H2_Main_http、H2_http_original_delivery | 基线 red2 没有正式错误体，flow2 缺 Scope 配置。browser1、check4 复测，browser2 另核真实页面及不存在子键、撤权同体。 |
| H3 | H3_two_participants | 沿 WP09-03 的实际 advisory 根，不存在第二套 FOR UPDATE 根。拦截器按物理地址统计，同事务两次参加计一次，回滚保存点后重新获取。既有门首次在 flow2 通过。 |
| H4 | H4_H6_closed_partition | 其他任务 ID 的同版标签拒绝，正确标签可送审。首次在 flow2 通过。 |
| H5 | H5_successor_recovery | 3 先到缺 2，依次恢复 1、2 和原 3，GR 与 Stock 各按原键取得原字节，语义摘要、流和局部坐标一致。原接收端复验见 check4。 |
| H6 | H4_H6_closed_partition、H6_transfer、H6_original_coordinates、IF03_IF04、source_void | 重叠、未覆盖、跨洞拒绝。义务承接后仍合计四十，不重复累计。flow2 的子段外键失败及 added-red 的作废屏障与质量应用失败在 check4 转绿。 |
| H7 | 不适用 | 代码卡。 |

首轮整组 `new` 中，HTTP 探针在测试共享库停用了菜单，之后五个建立夹具的用例找不到可见叶。按 TRX 的执行顺序定位，已改为保存原值、finally 恢复并复查原字节。只改 `CP6.Tests/Erp/IqcDispositionHttpPostgreSqlTests.cs`，同时在该文件追加有洞坐标和精度探针。复验使用全新 PostgreSQL 根。

完整重建 `final-build` 使用 `--no-incremental`，318 个警告，0 错误。仅测试输入变化后 `verify-build` 增量构建有 242 个警告，0 错误。前后 `CP6.Tests.dll` 分别为 `2879dfa5419e4d4f0e8073c373956ffe5f6ffb583c9a71fca1dda4db2a791876` 与 `8816faf9d65cc98c2940e69a1f7db0e6058d6927f5cd79273b4ed0588268baec`。对比 `assembly-final.sha256` 与 `assembly-recheck.sha256`，其余 13 个 CP6 程序集逐个相等。复用 guards、qap、iqc 和 browser2 的产品与对应测试场景证据，变动的 HTTP 夹具清理和新增边界由新组全跑。产品输入见 `product-final.sha256` 和 `product-recheck.sha256`。Core 目录两次生成只新增本迁移编号，身份依赖目录不变。

按 [影响验证](../../verification-by-impact.md)，后端覆盖 WP09-04、WP09-03、质量目录与最终门、GR 实收／作废、Core 目录、权限反射和种子。采购预检原含 38 项，剔除无关的采购和财务并发组，实际只跑十二条原 GR／IN 路径。前端以 `node node_modules/vitest/vitest.mjs run --maxWorkers=2` 跑 IqcDispositionPanel、IqcPurchaseWorkbench、iqcPurchaseRecovery、iqcDispositionRecovery 四个 spec，共 12 项通过。`node node_modules/vue-tsc/bin/vue-tsc.js --build --force` 和隔离工作台 Vite 构建通过，分别见 web-final、tsc-final、site-final 日志。浏览器模拟登录人员与业务原件，真实执行 Main Controller、Vue 组件、PostgreSQL 和最终门。未执行全量、Actions、正式发布或真实库迁移。

## 结果原件和计数

最终核对得到 **236 个不同的后端用例通过，0 个未解决失败，0 个跳过**。权限和目录 154、QAP 30、原 IQC 28、修复后新增 13、采购 12。采购的 `GoodsReceipt_ProviderRoutes_HoldOriginalAuthorizationInOwner` 与权限组重复，扣除一次。真实浏览器伴随用例与新增组同名，另列场景，不再加一。

采购组 `purchase2` 实际为 11 通过、1 失败。旧用例 `GoodsReceipt_Purchase_source_40_60_grant_IN_adoption_unknown_quality_and_original_recovery` 在 `GoodsReceiptProviderInboundPostgreSqlTests.cs:98` 统计全库 receipts 行数，其他用例在此前已经建立五条，所以期望 1、观察 6。该断言在本卡变动的 VOID 调用前。沿用 [WP09-03](../WP09-03/DELIVERY.md) 的独立分组，在同一程序集另起全新 PG 根，原测试未改，`gr-original` 1/1 通过。没有把混跑失败记为通过。其他 11 条复用同一候选原结果。新增组在恢复菜单后重新整组运行，`new2` 的 13 项全部通过，先前五项仍在撤权用例之后执行。

表中列出各轮真实退出码和 TRX 的 SHA-256。路径相对于本次执行原件目录。预检与执行命令见对应的 `logs/<组>-list.json` 和 `logs/<组>.json`，全部已用同一原件复算哈希。最终采用名单见 `adopted-test-names.txt`。

| 文件 | 总数/通过/失败/未执行 | 退出码 | SHA-256 |
| --- | --- | --- | --- |
| `trx/red.trx` | 2/0/2/0 | 1 | `d01e309961b48660dc422fc0c7a34eb71545ef917fbc698185f1bec7535197a0` |
| `trx/red2.trx` | 2/0/2/0 | 1 | `20d74dc050b4df0a769c4de7d07e86056d4a5710ad5a76cbc11f16422de54f4c` |
| `trx/catalog2.trx` | 1/1/0/0 | 0 | `99d7a060230f000c9af60af300c1ec10d4c8bdc995ee9543f68c158f9f6ceacc` |
| `trx/flow2.trx` | 8/6/2/0 | 1 | `4cfcbcc6b0b85ffae8f26245d37b491e02144198a2cc6468d149f3032d574363` |
| `trx/added-red.trx` | 5/3/2/0 | 1 | `1d5a0a5390c4ec7f5a83ee2938ebb49920bdbfb075fc3d0f2fea8f446e8030b9` |
| `trx/browser1.trx` | 2/2/0/0 | 0 | `10571baf28c4e8392e5df326c82500e64d768059e9bf5635aab895cded853012` |
| `trx/catalog4.trx` | 1/1/0/0 | 0 | `5bcd9a5df3d73d11a8213da05d2e146ce8b84ad15b1216ed811a0c7263332331` |
| `trx/check4.trx` | 6/6/0/0 | 0 | `9e2c3f09505bfa11925f5917879f65d9ea7d82f5f4c041588748d742750becf0` |
| `trx/guards.trx` | 154/154/0/0 | 0 | `50095baf8cf8aa3b6b8696ba373ae7914905b8ba6e7287b99c52ea03cda609f0` |
| `trx/browser2.trx` | 1/1/0/0 | 0 | `88c98d906288b5326fc45aab5fc599800d7abe4facc360ff8cc18119756110e2` |
| `trx/new.trx` | 12/7/5/0 | 1 | `c85989c5a961241046e6dd1eb570354f0761324ee89bc0192955e7abc218f582` |
| `trx/qap.trx` | 30/30/0/0 | 0 | `9026a07def10704ee039d272e4b5611eed8567a087fd580ef2554273172d3622` |
| `trx/iqc.trx` | 28/28/0/0 | 0 | `257f52eae9eef0ebaacac8bbfdec025d9d3d3e870f1ce5c06acd60d06b132551` |
| `trx/new2.trx` | 13/13/0/0 | 0 | `26d056fa792f258f33e12fe09f5c815d4c8961d3bdcdb1558c49e7b0fcc6dbc2` |
| `trx/purchase2.trx` | 12/11/1/0 | 1 | `b145cfdd1eb0285665e8812966c0b2ca660c1761072fa9571158ad18e9e86cdf` |
| `trx/gr-original.trx` | 1/1/0/0 | 0 | `70566068b2207e15eea0418113e5b640a07f943f6e796d030f26d4011acca887` |

本卡仅提交本地候选，不更新台账、推送、开 PR、合并或释放席位。未核实远端采用及生产切换。最终 SHA、工作树状态、运行时长与主总控交接见派工目录 `RECEIPT.md`。

交付前复核 `origin/main@6746984739fad28174e7260e06d39641c8f06a0e`，相对派工基线只有 #1454 复核席位与工作区治理的 12 个文件变化，与本卡 37 个文件无交集，未更改产品、测试工程、工作流或锁定依赖。WP04-09 的独占资源与本卡也无交集。保留派工分支原基线，不在执行席合并上游或改写历史。

## R1 独立复核返工

首轮记录保留作历史证据。本轮从 `2b62d7f847b0b6403188af54e8589c0e65c5a5dd` 续接。按 R1 授权执行 `git fetch origin`，再以 `git -c user.name=CP6-EXEC -c user.email=cp6-exec@local merge --no-ff origin/main` 合入 `8420fb08828663a6928276842e0d46b16134755d`，合并提交 `d5a1b18120d3c68cca3f7df0b47984ed69a04f69`。没有冲突和新增迁移。目录无须重新生成。`guards` 实跑 `Reviewed_catalog_matches_packaged_migrations` 和 `Identity_dependencies_match_the_reviewed_definitions`，均通过。

### 问题与证据

| 项 | 修订、拒绝边界和探针 |
| --- | --- |
| 1 · 保存点回滚后丢失 IF04 两份 Use | 在 IF03 登记最终检查。`QualityPolicyOwnerV1.Final` 保留预期原件，提交前在原连接复核事务、guard、QAP 正文和摘要、原 Stock 登记结果。`IqcInspectionOwnerV1.Final` 复核当前决定、观察以及 IQC 索引。两份查询按租户、环境、业务键和各自原件定位，索引另核任务、决定和顶层事务号。普通历史 `Uses` 继续排除本事务。`Wp0904_IF04_final` 先写 Stock 再建保存点，红态 `ROLLBACK_USE`、`SECOND_FAILED`、`NO_QAP`、`NO_IQC` 全部漏过。修订后四种均由最终门拒绝，完整写入后外层回滚三处均空，释放保存点并提交时三处均可查。`green-if04` 4/4，另含 H1、H3、H6。 |
| 2 · 重试在途刷新丢键 | `IqcPurchaseWorkbench.finish` 在每次首发或重试前同步保存 UNKNOWN，保持原身份、键、JSON 和强标签。保存失败不发送。仅明确回滚允许修改，放弃前复核存储。已卸载实例的迟到响应无效。`IqcPurchaseWorkbench.spec.ts` 在 DECIDE 的 Promise 未完成时卸载并重挂，断言一次 POST、仅按原键 GET，查回后忽略旧回滚。暂时或不明 409 保留原键，明确缺审批可恢复，真实异体冲突单独处理。 |
| 3 · 不完整决定被展示成当前决定 | `iqcDispositionView.ts` 校验自有字段、非空、非零 UUID、版本和摘要、任务修订、当前状态、历史引用与两条交接腿。运输键按 Guid 比较。`IqcDispositionPanel.spec.ts` 对已有正常投影逐一注入 19 种异常，含单侧缺、双侧缺、空串、null、同错 PUR_GR、异版及错腿，均清投影和控件。大小写不同的有效 UUID 和重开后的历史追溯各有正例。 |
| 4 · 全待定分区掩盖真实承接范围 | `IqcPartitionV1.TransferScope` 从原族的开放义务计算保留段。冻结摘要包括原族、开放范围和保留段，复核与 QAP 执行时重算，转出和接收仍取 `DeclaredRanges`、`Successor`。非转移包省略新字段，旧转移包缺依据时须重新冻结。`H6_transfer` 冻结同一待定分区的 20 和 10 两份 DTO，核实真实族、余段、错摘要拒绝及执行后未结总量 40。组件分别验证送审和执行页面、全部转出、非连续开放段与八位小数，还覆盖资料不全时关闭操作。 |
| 采购组隔离 | 首轮 `purchase2` 为 11/12。`GoodsReceiptProviderInboundPostgreSqlTests.cs` 将 receipts 数量断言限定为本租户、到货和采购单，保留同体重放、换键仍命中同一 ResourceId 和仅一条收货的断言。未改 GR 产品查询。R1 原过滤串在同一隔离根跑完 12/12。 |

### R1 验证方法

原件根 `D:/CP6-test-artifacts/WP09-04/exec-20261216T075612Z`。按变更影响复跑处置、权限、目录、采购、原 IQC 与 QAP 最终门、前端四份规格及隔离浏览器。未跑全量。`run.ps1` 将每一步分别交给下列锁命令，预列也独立取锁。`step.ps1` 显式设置 DOTNET_ROOT、PG 55952/55953、HTTP 55958–55987、隔离目录和超时。浏览器控制端口 55997。构建保留分析器。每组先 `--list-tests`，名单非空、过滤器及组件哈希一致才实跑。各阶段实际参数、UTC、退出码在 `logs/<步骤>.json`，预列后缀为 `-list`。

```powershell
pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP09-04-r1-<步骤> pwsh -NoProfile -File "$r/step.ps1" <步骤> <类型> <过滤器>
dotnet build CP6.Tests/CP6.Tests.csproj -c Release --artifacts-path "$r/work/build" -m:1 --disable-build-servers -p:BuildInParallel=false -p:UseSharedCompilation=false -p:RestoreLockedMode=true -nodeReuse:false -clp:ErrorsOnly
dotnet test "$r/work/build/bin/CP6.Tests/release/CP6.Tests.dll" --filter $filter --list-tests
dotnet test "$r/work/build/bin/CP6.Tests/release/CP6.Tests.dll" --filter $filter --logger "trx;LogFileName=$name.trx" --results-directory "$r/trx" -- RunConfiguration.MaxCpuCount=1 xUnit.ParallelizeTestCollections=false
```

以上第二至四行是锁内展开的子命令。`green-build` 的 Release 测试程序集 SHA-256 为 `550c716637fd9610ab7c8b822dd3103075a2f84d42a5ce9b5a4da2f7051516f5`。`red-if04` 的旧实现仅筛 `FullyQualifiedName~Wp0904_IF04_final`。`green-if04` 另并入 `Wp0904_H6_transfer`、`Wp0904_H1_`、`Wp0904_H3_`。其他组沿用首轮同名过滤串，见各组 JSON。

前端锁内子命令为 `node node_modules/vitest/vitest.mjs run --maxWorkers=2` 加 `src/views/wms/` 下的规格文件。`red-web` 首跑 33 项有 29 项失败，包含共享模拟响应污染。每例重置模拟后，旧实现 `red-panel` 的 `IqcPurchaseWorkbench.spec.ts` 和 `IqcDispositionPanel.spec.ts` 仍有 27/33 失败，分别为在途 1、409 分类 3、错误投影 19、转移显示 2、缺字段 2。`web-green` 增加 `iqcPurchaseRecovery.spec.ts`、`iqcDispositionRecovery.spec.ts` 后 41/41。补充边界探针后 `web-final` 45/45。`tsc-final` 的 `node node_modules/vue-tsc/bin/vue-tsc.js --build --force` 和 `site-final` 的 `node "$r/browser-build.mjs"` 退出码均为 0。

### R1 后端原件

下表保留故障注入的失败原件。修复后 8 组共执行 249 次，按完整用例名去重为 237 项，全部通过，无跳过。`check4`、`green-if04`、`browser2` 与 `new2` 有重复，`guards` 与 `purchase2` 另共享 1 项。`verify.py` 核实各组预列、TRX 名单、程序集与哈希，`executions.tsv` 保留执行顺序，`adopted-test-names.txt` 列每个用例的全部组别。`red-green.tsv` 核对首轮 `red`、`red2`、`flow2`、`added-red`、`new`、`purchase2` 和本轮 `red-if04` 的每一个失败名，均有本轮绿态。`verified.log` 另核对 128 个验收编号、10 个运行项与 8 条下游边。

| 相对路径 | 总数/通过/失败/未执行 | 退出码 | SHA-256 |
| --- | --- | --- | --- |
| `trx/red-if04.trx` | 1/0/1/0 | 1 | `3d4e85e7cdef533230f8bfba11165c14ecee7c237214cdfdebcff63c50fa3aba` |
| `trx/green-if04.trx` | 4/4/0/0 | 0 | `711b7c97fa841b751cf058fd10cf81d76d06be92611c31e3dff028e4a41e159c` |
| `trx/purchase2.trx` | 12/12/0/0 | 0 | `b2af74c2f393177451b01146a1c29bbbc9423762b0041d827f8ff09d3ecbe8a5` |
| `trx/guards.trx` | 154/154/0/0 | 0 | `fadd11785913334e4dd5d6d791e5ccc22a1bf3a088fc2eea591efb43ae928be2` |
| `trx/new2.trx` | 14/14/0/0 | 0 | `debc7a8d99cade408250a59c7d800503785fe7a91bb1f708ea0b6677cf90a73e` |
| `trx/check4.trx` | 6/6/0/0 | 0 | `51eb0f4bb1a51bbbd2ee8d1a9dc7db0c7bc891d4ed387af9808270f3818840b2` |
| `trx/qap.trx` | 30/30/0/0 | 0 | `da90bc8363da502bc433d38f9d7a8ec4a7f8d2971e9844dbe07e7f773061c5e0` |
| `trx/iqc.trx` | 28/28/0/0 | 0 | `104997f73b11b765d0b2551afd5fcb2a9c2686a985a3549a169769af20f67052` |
| `trx/browser2.trx` | 1/1/0/0 | 0 | `b7488e18721c36b50cdc4491da43b9b5581a3e508e2540363757b3280266315c` |

### R1 真实浏览器与边界

`browser2` 在 `127.0.0.1:55958` 的隔离 Kestrel 宿主上使用 Main 控制器、PostgreSQL 和实际 Vue 工作台。身份为两位合成人员，隔离入口按角色选择已建权限的服务。首次由测试夹具冻结，第二次由 `transfer.ps1` 经同一任务的 HTTP 接口冻结。两份包的观察快照、原族、接收族以及 `[0,40)` 待定分区相同，包摘要不同。审核员在浏览器核对两组区间后逐份退回。`screen.ps1` 与 `browser/actions.log` 记录按钮操作，`browser/transfer10.json`、`browser/transfer20.json` 和 `browser/decided.json` 留存接口回读。全部七张截图摘要见 `browser/screenshots.sha256`。

| 浏览器证据 | 观察结果 | 截图 SHA-256 |
| --- | --- | --- |
| `browser/01-transfer10.png` | 原族、接收族、转出 `[0,10)`、保留 `[10,40)` 与 HTTP 一致 | `acfb1329d26994581925d9fb296fd121f1572951890db94eb6c28850ee247909` |
| `browser/02-transfer20.png` | 同一任务转出 `[0,20)`，保留 `[20,40)`，两腿均尚未交接 | `5326f9493be841376156a5824b512152d58ac02686e2818279ad18768df74004` |
| `browser/03-partition.png` 至 `06-approved.png` | 编制人送审 39 件接受、1 件拒绝，自批被拒。独立人员核实原分区后批准，尚待执行 | `05-self-denied.png` 为 `fdbde609e3f938205ef9d9bb1903232c07a141d83a634a43f71ddb6ea6fc8d17` |
| `browser/07-pending.png` | 执行后专业已决定，序号 1。两条 Guid 各自匹配原决定，GR 与 Stock 均待应用，普通可用量未证 | `daa319eee581a1e78d8aed14de946c3af2a6735eb264c08b36af5c2177bd2334` |

浏览器只审核并退回两份转移，实际转移与守恒由 `H6_transfer` 在 PostgreSQL 验证。交互结束后浏览器停止客户端报连接已断，复查 55952–55999 无监听。宿主继续完成隐藏子键、撤权和菜单复原校验，`browser2` 通过。

专业证据与库存原结果采用隔离端口，真实应用仍归 WP07-07 与 WP10-46。完整 I49 跨周期复用和 COUNT_TABLE 推断仍未证。复核另提的两处边界也保留。既有 IN 接收参加者在释放保存点后同事务重入可读自身暂存 RECEIVED，须等外层提交才能向外确认，H5 未覆盖该次序。DISCRETE 的 HOLD、PENDING 及转出端点未做逐成员整点核验，连续量小数测试不证明离散端点合法。原 AC 和下游表的未证项仍按原归属跟进。
