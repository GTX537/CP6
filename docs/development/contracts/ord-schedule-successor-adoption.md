# WP04-19 订单剩余份额后继组启用协议

版本 `ord-schedule-successor-adoption/1`。本文件定义 Sales 对 `ORD-DEM-SOURCE/1` 与 Planning `DEM-ACTIVATION/1` 的采用约束，沿用 [商业物理合同 §2、§4.2–4.4](../../design-handbook/remediation/02-commercial-physical-contracts.md) 和[封闭 OpenAPI](../../design-handbook/remediation/assets/commercial/commercial-wire-1.0.0.openapi.json)。新增业务原件留在其 Owner 端，经准确 `OwnerRef` 解析。运行状态为 `UNPROVEN`，本卡验收为设计评审。

## 1. 效力边界与术语

采用 **Planning 单一权威成员事务**。组的原剩余退出、全部后继进入、Sales 来源退休及后继有效记录、成员版本、原决定、审计和通知，在同一 PostgreSQL 数据库、同一物理连接、同一原生 `SERIALIZABLE` 事务提交。Planning 成员头是当期正式计划输入的唯一效力目录。Sales 显示、CRM 贡献投影、消息送达及确认时间各有独立水位。影响资格的原 Owner 状态须在最终门下可核验并保护至提交。当前运行档只接受同一原生事务内可核验和可围栏的事实。异库调用、Outbox、分步回调、`ACK`、TTL 或补偿均不能充当共同提交证据。缺少这个能力时保持 `ACTIVATION_CAPABILITY_UNPROVEN`，整组零启用。任何跨库协调方案需要单独版本和证据。

| 术语 | 本合同的含义 |
| --- | --- |
| 剩余份额 | 原有效商业责任下，按原谱系数量坐标扣除有据、互斥的已履行及已终结区段后，且实际执行 Owner 已证明可交接的准确剩余范围。它可含多个不相交区段。未核在途仍须受控。 |
| 转出／转入 | 同一原商业责任及数量坐标上的双向映射。`retire` 退休原 Demand 输入版本的剩余区段。`activate` 启用承接这些区段的全部后继输入版本。 |
| 准备／效力 | 准备保留身份、完整原件和 Owner 回执。`PREPARED_NOT_EFFECTIVE` 从正式 MRP 与执行准入集合排除。当前控制可在切换之前暂停原输入的使用，仍保留其原成员和历史。 |
| 成员范围／修订 | Planning 从可信租户、计划范围和完整源目录解析 `MembershipScope`。每组须落在同一权威成员分区，允许包含分区内多个 Site。Wire 的 `membershipRevision` 是该分区 CAS 后的版本。原决定记录受影响 Site 的完整前后范围。无法证明单一分区覆盖全部成员时，v1 保持不可启用。 |
| 来源与业务键 | 订单、稳定行、Schedule、ReleaseLineage、Demand 与原商业责任分别有自己的稳定身份。有类型 UUID 按值比较，原 wire 的 opaque 键按其准确原值比较。各 Owner 的版本仅在其租户、Owner、对象及 epoch 中有意义。 |

## 2. 原件、组清单和摘要

### 2.1 冻结顺序和原件边界

客户端或调用方提交原键、准确 `ChangeId` 与批准绑定、候选原范围／目的份额、各原件定位和适用预条件。服务端从可信 `TenantId`、当前主体／Producer、法人、Site、用途和已有 Owner 目录解析全集。申请人声明的成员、量和字段只用于比对。Sales 先按原准备键持久确定新 Schedule、谱系、转移区段和源键，Planning 按组及成员坐标保留稳定 Demand ID 与首个准备版本 `1`，此保留无正式效力。可靠重放复用同一保留记录。实际准备之前冻结清单。保留记录和新 Sales 份额版本此时只属于待用原件，Sales 当前有效指针仍指向旧版。

| 交付原件 | Owner 与必需的准确内容 |
| --- | --- |
| 原商业责任及交期 | Sales 的 `TenantId`、`OrderId`、稳定 `LineId`／`ScheduleId`、有效 `OrderVersion`、确认及交期原件、各自摘要、旧原件修订及摘要（适用时）、准确原生头、有效价格／币种与计价政策、客户及法人、原责任及区段。`ORD1` 强 ETag 绑定原命令与订单头，服务端仍逐项核有效商业版本。 |
| 当前释放与计划前驱 | Sales `SalesReleaseId`／`SalesReleaseLineId`、`ReleaseLineageId`、原 `OperationKey`、`previousIssuedSourceVersion`、Planning 真正接受的 `expectedAcceptedSourceVersion`、源摘要、已发行未接受版的权威终局覆盖、原 H10／H32 及其业务回执。Planning 固定原 Demand ID／版本、实际目标、控制头、预计成员修订和源绑定。缺接受前驱或未知中间版时禁用。 |
| `TransferOutInMap` 与商业批准 | Sales 固定 `ChangeId`／版、完整原责任键、原区段及后继区段、数量和 UOM 原件、精确价格分摊、旧新技术及适用范围。每条有稳定转移身份和不可变 `OwnerRef`。OA 的批准或明确采用的 Sales 审批原件须绑定审批前的不可变候选、差分、影响包和作用范围。该候选摘要不包含随后产生的批准引用，批准原件由最终转移摘要和组摘要绑定。OA 回调本身无启用权。 |
| 技术及执行门 | PLM／UOM 专业 Owner 提供准确 Product、技术基线／修订、规格、用途、单位换算及数量范围。实际 WMS／生产／采购等执行 Owner 提供受影响范围、Control 原件及版本、完整在途集合、已执行不可逆量、后续执行阻断、对应原动作与水位。空集合也需 Owner 的完整覆盖证明。Sales 本地回写与 `CURRENT` 观察不足以证明物理事实已核清。 |
| `PrepareMemberResult` | 每个后继的实际 Owner 原结果须包含组身份／版／摘要、上述稳定身份、源键／版及摘要、准备版、准确量／UOM／技术、有效前置、控制水位及 `PREPARED_NOT_EFFECTIVE`。用来作最后核对的全量回执索引以组成员键持久保存。任一缺失、重复、异版或无法解释的状态都阻整组。 |
| 信用计量原件 | 涉及的 Sales 从原交期及原责任给出完整前后集合和责任映射。Finance 给出同账套、伙伴、币种、准确信用目录版本与 AR Cut，绑定未开票本金、预留原件及增量的唯一归属，或提供同范围无适用预留的完整证据。 |

`ActivationManifest` 仅含 OpenAPI 的 `schemaVersion/groupId/groupVersion/retire/activate/transfers/executionGateProofs/approvalBindings/manifestDigest`。`retire` 和 `activate` 采用 `ActivationMember` 的 `releaseLineageId/demandId/expectedDemandVersion/quantity/source`。旧成员的 `source` 定位已固定的原 Sales 供给事实。新成员的 `source` 定位清单前已固定的后继 Sales 交期／来源原件，它具有真实稳定身份和证据版本。`transfers` 定位全量转移原件。`executionGateProofs` 固定准备前可持久取得的围栏原件，切换重新比较它们覆盖的当前条件。批准是本场景的业务必需项，即使 OpenAPI 允许空数组也须拒绝未提供批准。

`PREPARE_SUCCESSOR` 的 `activationManifest` 按 [OwnerRef](../../design-handbook/remediation/assets/commercial/commercial-wire-1.0.0.openapi.json#L6467) 引用已冻结清单。清单不引用回指该清单的 Prepare 正文或回执，避免摘要循环。逐成员准备回执在清单之后产生，按稳定身份、准备命令和清单摘要回接。冻结后若成员、量、目标或任一受绑定原件改变，旧清单仍可查。新清单只在准确证明旧意图已闭合，或原已生效事实有获准的下一次业务变更时生成。

### 2.2 版本和字节域

- `manifestDigest = H('DEM-ACTIVATION-1', 清单排除 manifestDigest)`。这是本采用版本固定的域。`H` 沿用 `COM-C14N/1` 的域前缀、换行、规范 UTF-8 JSON 与 SHA-256。两成员列表按 `releaseLineageId/demandId` 的 UTF-8 字节序排序，各 `OwnerRef` 集合按完整六元组的 UTF-8 字节序排序。所有集合先拒绝重复业务身份及同身份异版，再成序。转移原件中有业务含义的分段顺序按原坐标保存。绑定比较和摘要使用同一排序。严格字段、规模及小数串沿用 R1 上限，不截断或宽容解析。
- `transfers` 每项使用 `owner=Main.Sales`、`contractId=ORD-SCHEDULE-TRANSFER`、`contractVersion=1`，`evidenceId/evidenceVersion` 为转移 ID／版。`contentDigest=H('ORD-SCHEDULE-TRANSFER-1', 原件)`。封闭原件的必需项为 `schemaVersion=ORD-SCHEDULE-TRANSFER/1`、`tenantId`、`transferId`、`transferVersion`、`changeRef`、`approvalRefs`、`from`、`to`、`priceAllocation`、`technicalMapping`、`coverageRefs`、`factWatermarks`。`from` 和 `to` 分别固定原及新坐标，每个坐标含订单／版、行／交期／谱系、原商业责任键、各不相交半开区段的起止／单位及原件引用。价格和技术项固定 §3.1 的原责任、准确值、政策版本及相关 Owner 原件。组清单引用采用 `owner=Main.Planning`、`contractId=DEM-ACTIVATION`、`contractVersion=1`、`evidenceId=groupId`、`evidenceVersion=groupVersion`、`contentDigest=manifestDigest`。这两个绑定由 WP04-20／WP06-02 登记并证明可解析。未知类型、版本、作用租户、域或缺任一必填字段一律拒绝。其它执行、审批和技术原件使用各自已登记的精确合同、原算法与原字节。
- `sourceDigest` 沿用 `ORD-DEM-SOURCE-1`，覆盖源正文除自身。传输 `BodyHash` 与 `EnvelopeSha256` 分别覆盖实际原字节。原命令同体比较用规范业务正文、原前置、目标、动作、原主体及路由绑定，再核原件。意图、准备及结果各自的必需身份、版本和摘要须存在非空，单侧缺失及双侧同缺都拒绝。原命令键从持久命令槽及组决定关系比较，保持 `ActivationResult` 字段封闭。字节运输别名只定位原操作。组决定及报告引用保留原 `ActivationResult` 字节和摘要，重放不重新计算历史成员、时间或版本。

## 3. 守恒与读边界

### 3.1 数量、价格及技术量

1. 按原租户／Sales Authority／原商业责任／原始行和稳定份额坐标，把已履行、已合法终结、在途不可转部分、获准可转区段分别核对成明确的集合。已发与在途同一物理事实按 Owner 原标识去重。`retire` 每条只覆盖原输入的准确剩余资格，绝不把历史 Demand 目标总量直接作为转出量。移走完整旧有效份额的部分区段时，整个被替换成员的有效坐标必须闭合。明确未转的剩余区段作为同组承继成员，或者作为未被替换的独立成员继续有效。不得隐性漏掉或多计。已执行记录和原生产／发运技术原样保留。
2. 对每一原坐标，转出区段与全部转入区段经 Owner 提供的准确映射后一一覆盖，互不重叠，无缺口。数量式为 `Σ转入（换回原 UOM） = 转出`，逐原坐标、量纲求等；跨来源时分别证明。使用 PostgreSQL `numeric(24,6)` 边界及原 UOM 允许的精度、包装和原有理换算。换算中间量用精确整数／有理数，结果若超界、违反原包装准则或不可精确表示就拒绝，禁止浮点和静默舍入。发运从 30 变为 40 时，原 70 清单失效，新的同源可用量最多为 60，须重核其他区段与控制。
3. 同一商业责任及币种／计价政策上，`Σ转入净额 = 转出净额`、`Σ转入税额 = 转出税额`，另核折扣、附加费和已明确分摊的舍入调整。先保留原单价、原行额、原价款依据及原舍入策略，再用其原坐标分摊。引用 QTN 的分段按原 `F(b)−F(a)`、`G(b)−G(a)` 处理；无准确原分摊政策时阻断，不能套 QTN 或重新按平均价计费。转移本身不产生销售增额、取消、开票、贷项、收款或汇兑动作。已发和已开票的原责任独立留存，CRM 贡献用原责任映射消费一次。
4. 逐段固化产品和旧／新技术基线、生产／采购／发运用途、地点、日历、商业量及技术量与各自单位，核对每一后继的合法换算与用量上限。技术相同可直接按同量纲做等量核对。改型依 PLM 批准映射在同源基准量归一后证相等，并分别核每个后继的批准技术量；互不相同的物料、BOM 总量或量纲不能直接求和。未知用途、无当前技术资格、无法守恒或已开始执行且无法准确限定可转范围时，整组保持未启用。

### 3.2 有效供给及信用的可见性

- 对任一受影响原坐标 `x`，当前有效成员同时满足该坐标的唯一成员分配、其 `membershipRevision`、精确源版和当前动作控制。准备事务未动成员头。启用事务在一个 MVCC 提交前移除所有旧分配并置入覆盖相同坐标的互斥新分配。提交前的新快照只见旧集合，提交后的新快照只见新集合。跨提交保留的旧快照在执行最终门重比版本，不能继续作为当前。存在停止原因或证据缺口时可见可执行集合允许为空，交接中绝无两个读为当前的版本。控制事务、旧入口、MRP 快照、发布与真执行必须采用同一门才能获得这个保证。
- MRP 从成员范围的一致快照读取，保存源前驱和成员修订向量。发布、投产、采购承诺、出库或其他可产生实际效果的入口在同一实际执行持锁窗口重比成员和自身资格。旧 Run 可以保留为历史。迟到回报按原发生时点与原件入账，禁止通过旧 Run、旧 H10、已退休谱系或预备行重开资格。已开工、已发、已占库存和共享 Pegging 由相应 Owner 保留与处置。
- 信用保持 WP11-06 的互斥计量。准备阶段只认旧交期的有据 `ORDER_UNBILLED` 本金及其唯一可计正预留增量。已吸收为 `AR_OPEN` 的原区段继续由原应收义务计量。启用后，Finance 只有在同一可信 Cut 中证明原转移区段退出旧计量并映射到新有效区段时，才在新归属合计同样的未开票本金。有效 `RESERVED` 的增量仅为原政策确认的目标减已计本金之正差，同一原责任区段最多计一次。原预留不得复制、重开或用准备成员占新额度。已有可计预留只有在 WP11-07 的原 Owner 原子归属／消费决定下才能参与本组合，否则保持不可启用。有原停用或证明确实无适用预留时保留原结果。旧历史 Cut 原样可读；组已切换但新 Credit 双方原件或当前完整 Cut 尚未签发、出现重复归属、断链或不一致时，当前敞口为 `UNKNOWN`，不把旧值加新值，也不补零。该状态不能被信用最终动作当作已证明额度。
- WP11-06 检查同一信用谱系的前驱与当前表达使用同一个 Schedule（`CreditExposureDirectoryV1.cs:108–112`）。新 Schedule 使用按原商业责任映射明确关联的独立信用头与前后覆盖证明。不能原位改旧头的 Schedule，也不能将新旧头同时放入可计集合。设计样例中，原未发 70 的未开票本金为 700、经信用 Owner 证明无可计预留时，准备仍计旧 700。切换后若同 Cut 逐份证明新归属 400＋300，合计仍为 700，已发或已入 AR 的原金额继续按其原凭据处理。

## 4. Owner、持久化与锁序

| Owner／版本边界 | 持久职责 | 当前依据与采用范围 |
| --- | --- | --- |
| Sales `ORD-DRAFT/1`、`ORD-DEM-SOURCE/1` | 稳定商业身份、原件、转出／转入和原原因，准确源头、退休和后继版本及原回执。 | `SalesOrderDraftOwnerV1.cs:17–44` 的编辑／有效版和强 ETag，`OrderSourceReader.cs:92–123` 的精确交期和原结果，`OrderSourceParticipant.cs:139–211,232–257` 的当前源、原版本和持久消息。原 H10/H32 不因此具备组切换能力。 |
| Planning `DEM-ACTIVATION/1` | 有效 `Demand`、源绑定、`MembershipHead`、不可变 Manifest／准备回执、全组决定、原回执、永久 Fence。 | `DemandSourceIntake.cs:82–145,178–191` 只实现初始 H10 和部分 H32；组的 PREPARE、成员视图、当前／结果端口由 WP06-02 接线。 |
| 实际执行／技术／审批 Owner 的原合同 | 签发完整能力、范围和当前控制，保留实际发生和技术依据。Owner 独立的原因只能由其自身准确解除。 | [商业 Owner 登记 `ORD-CON012`](../../design-handbook/remediation/assets/commercial/commercial-owner-bindings-1.0.0.json#L118) 与 WP04-32 `DELIVERY.md:123–134`。历史来源和控制底座不能代替真发运、真执行的联合窗口。 |
| Finance 原信用与 AR 合同 | 完整旧新交期归属、预留及 AR Cut。Sales 提供原责任映射，Finance 作原计量和预留决定。 | `CreditExposureDirectoryV1.cs:98–165`、`CreditExposureOwnerV1.cs:152–176`，WP11-06 `DELIVERY.md:7–17,47–54`。 |
| Main IAM、审计和 Outbox | 可信租户和当前权限、最终 fence、原账与安全字段审计、持久消息。 | WP02-10 [核销记录](../evidence/WP02-10/card-closure/DELIVERY.md#L9) 与 WP02-13 [核销记录](../evidence/WP02-13/card-closure/DELIVERY.md#L11)／[WP02-13b](../evidence/WP02-13b/DELIVERY.md)。 |

### 4.1 持久约束

- 保留原业务键和原件。组槽以 `(TenantId, GroupId, GroupVersion)` 唯一且绑定一个清单正文及摘要，`(TenantId, GroupId)` 仅有一个待决定的当前组版。原命令槽按 `(TenantId, Operation, CommandKey)` 唯一并绑定完整原上下文。组有且仅有一个终局，同一决定可由原组与原命令定位。`(TenantId, GroupId, GroupVersion, MemberIdentity)` 约束准备并保精确原结果。已接受源槽、`(TenantId, Producer, OperationKey)` 防重和 `(TenantId, SalesAuthority, ReleaseLineageId, SourceVersion)` 各自保留，传输身份不得取代业务身份。
- 当前成员分配以完整原责任坐标和范围建立索引。对同原坐标的有效数量半开区间实施 PostgreSQL 非重叠约束并持有完整坐标的 X 门；当前行必须引用同租户准确的成员头和 Demand 版本。候选和历史以独立记录保存。按当前版本 CAS，逐项核对写影响行数及退出、进入全集，并做提交前全量守恒校验。不存在的组、成员、源、责任及空范围也有可锁的唯一槽。第二批约束失败则撤销整个决定和临时写集。仅使用存在状态的普通行锁或应用层 `SELECT` 检查不足以防插入竞争。
- 提交保存业务变更、原审批／控制／守恒依据的不可变索引、审计、原结果账和必要 Outbox。同一原生快照读当前头和版本，禁止把历史结果联回旧有效成员。存储由可信租户映射选库与 schema，保留 `TenantId`、旧账和 Owner。采用原表直接 ACL 及原 schema `USAGE` 的交集、分对象授权，运行角色与迁移角色分离，`PUBLIC` 和纯成员登录零新增直授。S02-00 规定布局边界；任何实际迁移和 PrimaryWriter 切换由独立卡和授权处理。

### 4.2 同事务资源矩阵

外层 Main UoW 从原目录预收整个读写闭包并折叠物理别名，先选最强锁模式，持锁到 COMMIT。标识排序使用数据库及合同一致的稳定比较方式。下表固定组路径的顺序，包含现有原入口的局部约束。资源集在锁后扩大、发现反向边或无法证明实际调用路径采用时整笔退出重收，禁止补拿早阶锁。

| 顺序 | 资源、锁和校验 |
| --- | --- |
| 1 | 可信租户、IAM／Producer 与会话完成门；先核当前动作、对象、字段、法人、Site、用途。组操作和每个参与者使用同一业务授权根。在可能披露原命令／组命中之前复用普通读取判定。 |
| 2 | 涉及履约目录时按原 F−1 全部 Site 目录（转移为 X）、再全部 F0 Movement／解释门，随后进入 Owner 头。若需已有组合资源的 Canonical／Scope，沿原全序位置预收。空 Site 同门。已锁后不得从迟到事实发现新 Site 再反取 F−1。 |
| 3 | 计划侧原命令槽与组槽，再取全部 Planning 源谱系缺行槽，共同覆盖原／新成员。保留 WP06-13 的 Planning `operation → lineage → Sales` 局部顺序。重复准备、激活和终止在同组缺行门上互斥。 |
| 4 | 涉及信用 Cut 时，先取得 §4.3 所列 BP 财务原件及伙伴身份表门，再按稳定 `OrderId` 顺序进入 `OrderSourceFacts.LockNative`。每单先原根 `FOR UPDATE` 再原明细 ID 序。根取得后登记 `(TenantId, OrderId)` 到 PostgreSQL 事务局部设置。参加者复用根登记，保存点回滚后按真实持锁状态重新取得。工程基线的复用分支仅在原基线 Fence 已涵盖同一物理图时用。根明细后沿原 Sales 局部顺序取得其发布操作槽、源谱系及原确认／控制头。不得用第二把逻辑锁替代原订单根。 |
| 5 | 预收图中的 `ControlSet → DemandRoot/Version` 分别按谱系与 Demand ID 排序。Finance 按 §4.3 的后段顺序取得信用账套／成员行门、信用账套策略门、信用伙伴门，再读 AR 原件与信用目录。技术和执行 Owner 的最终门纳入已登记资源的局部全序。存在反向边、未覆盖图或持有后段锁才需取得前段资源时，未证运行门保持关闭。 |
| 6 | 最后取得当前成员分区及其覆盖坐标门，核预期修订与完整原／新成员，复核当前业务资格、原件、控制／在途、已发量、批准及授权。执行唯一写集及 COMMIT。参与者使用外层 `DbTransaction`，无内部提交、跨库 RPC 或锁内消息投递。已证明持有的前段资源只复用。 |

Sales 触发组启用须由能先收齐 Planning 槽的外层执行器协调，不能从已持后段 Sales 锁的旧入口再调用 Planning。只有持前段门到提交的最终授权复核才有效。与普通已登记写者逐入口验证相同锁序，包含管理、导入、旧订单编辑／取消／欠交拆分、发布 Worker、迟到执行和 Finance 预留。未登记对象继续使用原路径。登记范围内任何可绕开共同门的写者都阻断组，即使该卡已能写出组清单。依据 [共同事务补充](../../design-handbook/remediation/03-transactions-and-recovery.md#L9)、`OrderSourceFacts.cs:40–84` 和 `DemandSourceIntake.cs:178–191`。

### 4.3 主线 C04 信用读取与同序采用

下表记录当前允许完整读取的主线路径。两路均在 Main 的 `SERIALIZABLE` 事务中先核可信主体、信用读权及账套上下文。伙伴金额不可披露时，伙伴入口提前返回脱敏结果。 [CreditExposureOwnerV1.cs:69–81、202–223](../../../CP6.Core/Services/Fin/CreditExposureOwnerV1.cs#L69)

| 顺序 | 伙伴入口 `PartnerAsync` | 订单入口 `OrderAsync` |
| --- | --- | --- |
| 1 | `ReadPartner` 先核伙伴及字段读权，取下述 BP 财务原件和伙伴身份表门。 [CreditExposureOwnerV1.cs:69–79、130–149](../../../CP6.Core/Services/Fin/CreditExposureOwnerV1.cs#L69) | `sales.Order` 先核目标单普通读权，再对目标单取原根及按明细 ID 排序的 `FOR UPDATE`。 [CreditExposureOwnerV1.cs:94–99](../../../CP6.Core/Services/Fin/CreditExposureOwnerV1.cs#L94)、[CreditSalesExposureV1.cs:54–72](../../../CP6.Core/Services/Fin/CreditSalesExposureV1.cs#L54)、[OrderSourceFacts.cs:50–84](../../../CP6.Core/Services/Erp/OrderSourceFacts.cs#L50) |
| 2 | `sales.Inventory` 盘点全部可读候选，按 `OrderId` 取各订单原根及明细锁。 [CreditExposureOwnerV1.cs:79](../../../CP6.Core/Services/Fin/CreditExposureOwnerV1.cs#L79)、[CreditSalesExposureV1.cs:31–49、67–72](../../../CP6.Core/Services/Fin/CreditSalesExposureV1.cs#L31) | 从目标单客户调用 `ReadPartner`，取相同 BP 财务原件及伙伴身份表门。 [CreditExposureOwnerV1.cs:98–101、130–149](../../../CP6.Core/Services/Fin/CreditExposureOwnerV1.cs#L98) |
| 3 | 无新增 Sales 锁步骤。 | `sales.Inventory` 按 `OrderId` 取其余订单的原根及明细锁，复用已读目标单。目标单可先于 ID 更小的候选根被锁。 [CreditExposureOwnerV1.cs:101](../../../CP6.Core/Services/Fin/CreditExposureOwnerV1.cs#L101)、[CreditSalesExposureV1.cs:31–49、67–72](../../../CP6.Core/Services/Fin/CreditSalesExposureV1.cs#L31) |
| 4 | Sales 盘点后读取有效策略，再取下述信用 Cut。 [CreditExposureOwnerV1.cs:79–81](../../../CP6.Core/Services/Fin/CreditExposureOwnerV1.cs#L79) | Sales 盘点后读取有效策略，再取相同信用 Cut。 [CreditExposureOwnerV1.cs:101–104](../../../CP6.Core/Services/Fin/CreditExposureOwnerV1.cs#L101) |

- **BP 财务原件和伙伴身份表门。** `ReadProfileReferenceAsync` 验读权后，`FenceAsync` 按 SQL 列表对 `T_WebBusinessPartner`、`Fin_BankAccount`、`cp6_fin_mfg_v1` 的 `ledgers → members → contexts`、`cp6_bp_finance_ref_v1` 的 `scopes → links → versions → frontiers → guards` 取 `SHARE NOWAIT` 表锁。锁不可用时回滚保存点并返回未证。成功后读取伙伴身份，沿原 Owner 取得或复用 `T_WebBusinessPartner` 以及 `cp6_business_partner_identity_v1.heads → versions` 的 `SHARE` 表锁。 [BusinessPartnerFinanceReferenceReader.cs:172–195、337–377](../../../CP6.Core/Services/Fin/BusinessPartnerFinanceReferenceReader.cs#L172)、[BusinessPartnerIdentityOwnerV1.cs:53–59、75–84、95–108](../../../CP6.Core/Services/Erp/BusinessPartnerIdentityOwnerV1.cs#L53)
- **信用策略与 Cut。** `EffectiveInUowAsync` 先用 `read_ledger` 取账套及成员行 `FOR SHARE`，再取共享账套事务咨询锁及原 `scope_roots` 行锁后读策略。`ReadCut` 再经 `read_ledger` 取得同账套行门，取得信用伙伴事务咨询锁，再读 AR 原件与信用目录。这里的信用账套／伙伴门在 Sales 盘点之后，与前面的 BP 原件表锁分属不同资源。 [CreditPolicyOwnerV1.cs:113–132](../../../CP6.Core/Services/Fin/CreditPolicyOwnerV1.cs#L113)、[CreditRegistryStoreV1.cs:28–31、61–78](../../../CP6.Core/Services/Fin/CreditRegistryStoreV1.cs#L61)、[20261206234040_CreditPolicyRegistryV1.cs:126–159](../../../CP6.Persistence.PostgreSql/Migrations/Core/20261206234040_CreditPolicyRegistryV1.cs#L126)、[CreditExposureOwnerV1.cs:152–161、196–199](../../../CP6.Core/Services/Fin/CreditExposureOwnerV1.cs#L152)

**G03 保持 `UNPROVEN`。** 例如同伙伴有两张订单 `A < B`，按序启用可先持 A、等待 B，现行 C04 订单入口可先持目标 B，再盘点等待 A。两条等待边可成环。BP 财务原件的 `NOWAIT` 本身不会等待，但成功取得的表锁和伙伴身份表锁仍须纳入完整资源图。启用前，WP04-20 与 WP11-07 须证明受影响范围内 C04 两路、相关信用读取／写者及组启用采用同一资源全序，或隔离仍走旧序的入口使其无法与该组并发取冲突锁。共同路径须预收完整资源图，BP 原件门先于全部按序 Sales 根，信用策略、伙伴与目录在后，预选最强模式并禁止晚取早序资源。共享锁归并后，每条持锁等待边都只能从早序资源指向晚序资源，等待环才不能闭合。用实际 PostgreSQL 双连接覆盖伙伴入口、目标单 B 先于 A 的反序构造及信用预留竞争，记录实际锁与早退出证据。缺证时受影响组保持 `ACTIVATION_CAPABILITY_UNPROVEN`。

## 5. 启用、恢复及故障点

`PREPARED_NOT_EFFECTIVE` 表示全组准备原件齐全且未启用。部分已准备只显示待齐证。`ACTIVATION_PENDING` 表示可读范围内结果未定，包括 `UNKNOWN`，它是查询方的知识状态。终局仅 `ACTIVATED` 或 `ABORTED_WITH_FENCE`。能力未证时可保留已提交准备，禁止写假的生效或终止回执。

| 既有操作合同 | 解码与当前能力 |
| --- | --- |
| `POST /internal/main/v1/demand-sources/operations` | `ORD-DEM-SOURCE/1` 的 `PREPARE_SUCCESSOR`，核严格源版本和原 Producer，逐成员准备无成员效力。 |
| `POST /internal/main/v1/demand-sources/activation-groups` | `DEM_ACTIVATE`，完整 `ActivationApply` 和 `Idempotency-Key`，`service:planning.activation.apply` 及 Sales 自有当前批准和动作门。 |
| `POST /internal/main/v1/demand-sources/activation-groups/results/query` | `DEM_ACTIVATION_RESULT`，完整 `ActivationQuery`，`service:planning.activation.result.read` 及全部原对象当前披露权。 |
| `POST /internal/main/v1/demand-sources/activation-groups/abort` | `DEM_ABORT`，完整 `ActivationAbort` 和 `Idempotency-Key`，`service:planning.activation.abort` 及原业务范围。 |

1. **准备。** 取得源及组槽，校验批准、守恒和真实来源。原准备键的后继 ID、映射、准备出站消息及当前已获得的准备回执分别按各 Owner 正式事务落账。所有成员齐证后仍不进正式计划。
2. **启用。** 收到 `ActivationApply` 先复核当前可披露原范围并查原组原键；有同清单终态仅返回原字节，其后的控制只反映在当前适用性。首次启用持全组门，按 §4 重读全部当前原件。事务写 Sales 来源退休与后继转入事实、原 Demand 退休及新有效 Demand 版本，再一次推进成员修订，随同原结果、审计和 Outbox 提交。旧接受的 H10／H32 原结果仍按各自原版可查，Sales 当前门同时采用准确的退休决定。源退休来自转移事实，不产生商业取消。`ACTIVATED` 的 `fence=null`，`retired/activated` 各成员的版本为提交所得退休／有效 Demand 版本，输入预期版本保存在原清单。结果本体由 `decisionId` 定位同一提交的守恒依据，保持封闭 OpenAPI 字段。新的传输键对同一已启用组只查原组终局，按组和原命令恢复，无新命令别名写入。已占用命令键若意图不同、或组版与 Digest 不同，经当前读门后分别返回 `COMMAND_KEY_REUSED`／`ACTIVATION_MANIFEST_CONFLICT`，零业务写。
3. **查询。** `ActivationQuery` 仅接受原 `(groupId, groupVersion, manifestDigest)` 或原 `(DEM_ACTIVATE/DEM_ABORT, commandKey)`。先按可信租户/producer 路由和当前 `service:planning.activation.result.read` 过范围门，再复用普通对象读取的菜单、会话、对象范围和字段规则核原对象当前披露权。撤写后仍按当前读权判定。组查询按 `groupId/groupVersion` 定位，命令查询按原 operation/`commandKey` 定位。无命中、任一关联对象不可读或零可读范围均返回 `404 NOT_VISIBLE`，正文逐字节同体，沿同一查询及披露边界，避免通过状态、正文或耗时区分。只有已获披露权才比较原组摘要。原合同规定「组身份相同但 digest 不同返回 409 `ACTIVATION_MANIFEST_CONFLICT`」。同组同版且同摘要时读原组结果，原命令形态读原命令结果。只有已证存在且当前可读的记录才返回进度或知识状态，包含未观察到终态时的 `NOT_OBSERVED`。`FOUND` 才带原不可变 `ActivationResult`，其余读取状态 `result=null`。历史结果与当前适用性分别判定。单次 404、超时、`NOT_OBSERVED`、TTL 或版本冲突都不能证明零效果。回包丢失先查询原组。若按原合同重送，只允许原键同体同前置，持相同门先恢复原决定，未知范围不得换组、改键、释放控制或直接补偿。 [商业物理合同:174](../../design-handbook/remediation/02-commercial-physical-contracts.md#L174)
4. **终止。** `DEM_ABORT` 使用原 Manifest 和独立授权的终止命令，取得相同全组门。已启用返回 `ACTIVATION_ALREADY_COMMITTED`，保原事实。仍未决定且能够覆盖全部迟到 ACTIVATE／PREPARE 的路径时，在一事务写 `DEM-ACTIVATION-FENCE/1`、组终局、原命令结果、审计和 Outbox。`ABORTED_WITH_FENCE` 的 `retired/activated` 为空、成员版本不动；随后旧组的任何晚到写请求同门被 Fence 阻断。只有证明已关原组并重新批准准确范围，或对已生效事实使用新的有权后继，才允许新业务意图。

| 故障点 | 已提交事实 | 恢复动作 | 对外可见状态 |
| --- | --- | --- | --- |
| 准备发出、部分回执缺失或丢失 | 各已落地的准备、控制和原源请求；成员头未变 | 按成员原操作键查回／重发原字节，核全量；补齐前保持控制 | 准备待齐证／`UNKNOWN`，新增有效成员为零 |
| 源版本、批准、发运或控制在最终重核处变化 | 原准备与实际变化的 Owner 原件，成员未切 | 查原组确认终态；对明确未应用的旧意图按原协议围栏，按当前可转范围重审 | `PLAN_STALE`、`LOCAL_ELIGIBILITY_CHANGED` 或缺证状态；不得用旧 70 启用 |
| 某成员或第二批写失败，或明确回滚的 `40001`／`40P01` | 只有先前已提交原件，临时退休、后继、回执、Outbox 全撤回 | `40001` 依共同入口按原键整笔重试；`40P01` 仅在该入口已验证允许且确认中止时同样处理。重争锁并重核全部事实，不重试单条 SQL | 确认回滚可返回可重试技术结果，旧有效集合受当前控制 |
| COMMIT 后回包中断、无确定提交答复 | 只能是完整旧状态或完整新状态；观察方当下无法区分 | 当前读权下查原组／原键；找到即读原字节，未见仍受控；查证执行终局前不判回滚 | `UNKNOWN`／`IN_FLIGHT`；已找到为 `FOUND` 与原 `ACTIVATED` 或已围栏终局 |
| 成员事务或真执行门无法证明，含异库 | 仅可能存在真实准备、已在其他作用域发生的原事实和独立控制 | 保留原件及控制，等待共同能力及完整性证明；不做逐成员启用或假终止 | `503 ACTIVATION_CAPABILITY_UNPROVEN`，无新正式供给 |
| 激活与终止并发、或终止回包丢失 | 先获终局的单一提交，已启用效果或永久 Fence | 重读原组，迟到请求同门比较决定及 Fence | 原终局；对已激活的终止为 `ACTIVATION_ALREADY_COMMITTED` |
| 提交后 Outbox 发送失败／乱序，或旧 Run 迟到 | 历史决定、当前成员和待发原消息均已持久 | 重投同一原消息，仅投影或受控决策；执行入口重比成员修订和原控制 | 原成功可查；投影未同步另报。迟到旧版本历史可读，不能产生新供给 |
| 当前授权撤销或信用目录缺证 | 已提交的原业务证据保留；提交前的撤权竞争须经最终门 | 按普通读门遮罩原回执；Credit 重读同一 Cut 的完整原件 | 与缺失同体 404，或有权范围的信用 `UNKNOWN`；没有第二次应用 |

## 6. 原场景及未证运行门

| 原动作及原验收 | 设计推演 | 运行证据 |
| --- | --- | --- |
| `ACT-029`／`OD-R02-AC-029` | A100 已发 30，获准转余 70，B40＋C30 都准备且不可正式计划。有效最多旧 70。量、价、技术及准备回执分别可查。 | `NOT_RUN` |
| `ACT-030`／`OD-R02-AC-030` | 同一提交退出原 70 并启入 B40＋C30，保 A 已发 30 及原技术、不增销售额。原组重放复用原决定。 | `NOT_RUN` |
| `OD-R03-AC-062` | 异库、共事务或任一真执行门缺证，返回能力未证，保持未启用。 | `NOT_RUN` |
| `OD-R03-AC-067` | 新 Run 仅见已启后的 70；旧 Run 迟到仅历史。准备期间实际再发 10 或一成员未知均阻旧组；任意工单、实物库存和已发事实均无迁移动作。 | `NOT_RUN` |

所有运行门当前均为 `UNPROVEN`。下游卡在不同步骤消费本合同，按各自真实 Owner 写入及读取路径提交证据。

| 门 | 关闭前必须具备的证据 | 责任卡 |
| --- | --- | --- |
| G01 成员原子性与读写同门 | 实际 PostgreSQL 同连接原生事务及提交／回滚原件。双连接竞争与一致快照对照，覆盖首键、双组重叠、缺行竞争、第二批失败、保存点、旧 Run 和实际启用前后读集。异库与运行角色绕过拒绝。 | WP06-02、WP04-20 |
| G02 原来源、控制、在途及技术 | 真实原 Schedule／Release／Demand、完整源与生效范围、F−1/F0、真实发运／执行的已落实围栏、旧写者纳管和不可逆集合，PLM/UOM 精确转换及批准。用第二连接重现晚发 10、迟到 H10/H32、技术或用途撤销。不以孤立 Sales 观察证明物理 Owner。 | WP04-20 和 WP06-02 负责联合验证，WP04-17／WP04-18／WP05-32／WP06-13／WP10-19 提供各自已定义的原事实及入口 |
| G03 信用 Cut 与预留 | 实际 Sales 与 Finance 同 Cut 前后对照，加 AR 原件、有效预留正增量、原归属/承继、无预留全量证明、缺项及并发敞口查询。正常结果无双计，缺证为 `UNKNOWN`，不消费或复制旧预留。按 §4.3 提供 C04 两路、相关参与者与启用的实际锁序或隔离证据。 | WP04-20 负责 Sales 采用，WP11-07 负责信用最终参加及预留，WP11-06 提供已有观察合同。 [WP04-20 scope](../task-definitions.json#L6574)、[WP11-07 scope](../task-definitions.json#L21968) |
| G04 原组恢复、安全和围栏 | COMMIT 回包丢失、原结果逐字节重放、同键异体、终止竞争和迟到。真查询覆盖未命中／命中但撤权／跨租户／零可读范围的逐字节同体 404、有披露权的同组同版异摘要 409、同摘要读原结果。验证消息重复不生效、投影延迟不改变结果。 | WP06-02、WP04-20。WP14-08 的跨域专项按其自身范围联验。 |
| G05 测试副本演练 | 「在独占测试副本进行PG前向迁移/旧写者切换/应用兼容回退演练，保留原数据摘要与恢复核对」。 | WP14-09。 [原 scope:32248–32250](../task-definitions.json#L32248) |
| G05 实际发布部署采用 | 需独立授权。须保留实际目标环境的批准、候选源码与镜像 digest、前向迁移与旧写者切换记录、实际运行权限／身份及启用能力采纳证据。未证明前继续关闭启用能力。 | 无责任卡，须总控／用户另行授权立卡。业务入口证明由 WP06-02、WP04-20 提供。 [发布权威与部署门禁](../../devops/README.md#L5)、[PostgreSQL 基线:7–9](../08-postgresql-baseline.md#L7) |

直接消费边为 [WP06-02](../task-plans/WP06.md#wp06-02) 与 [WP04-20](../task-plans/WP04.md#wp04-20)。前者形成正式 Planning 成员、MRP 门和原组决定，后者接入 Sales 准备、守恒、退休、后继生效与实际业务恢复。订单结束、补发和重新购买沿 WP04-20 的独立业务判定。 [原卡交付及主线证据](../evidence/WP04-19/DELIVERY.md)
