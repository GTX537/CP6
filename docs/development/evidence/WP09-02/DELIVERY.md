# WP09-02 任务族、来源映射与同事务最终质量门

## 开工记录

DEV-1 从已核远端主线 `1b51212cecfce5e828166e241a5ea6c3b9216184` 领取 `codex/wp09-02`。9 个直接前置与递归依赖、拆分余卡共 69 张均为 DONE。WP07-03 与本卡互斥资源交集为空。

## 实现前确定的不变量

1. 采购总体取准确来源和 part 的完整叶映像。制造始终以已发生的完整总体解析。局部拟用范围完整映射到永久坐标，过期映射、等量错位或命中空洞均不能产生效果。
2. 目录以租户、环境、物理域及阶段为界，按 36 → 40 → 41 加锁。REQUIRED 登记逻辑 OPEN。新族、重开、处置及目录修订在同一事务写入，重放原键不增加修订。缺完整族证明时禁止跳检。
3. F01、真实效果与 F02 在相同外层 PostgreSQL 事务。F02 比对准确意图、来源、part、局部与永久坐标及真实业务结果。缺结果或任一最终复核失败则整笔回滚。
4. 已提交的业务原件、Use 和原命令保留。结果未知按原业务键查询，输出前经过各对象普通读门。未登记的质检和自动 QC 维持已核主线合同。
5. AC-QAP-028、105 的 MASTER／ENG 真实技术 NA 仍按总控裁决部分覆盖。跨域消费者的采用按各自未完成的依赖卡验收。

## 原卡与交接

原卡为 Main、CODE、L，目标 QA-POL-01。

**原卡范围**

采购按source/part叶总体、制造按完整总体提供精确解析和TaskContext。实现FamilyDirectory、F01/F02及F03/F04同UoW当前门/Use。注册Source/EffectMap及36→40→41等原局部边、撤回/目录变化阻新效果。

**正向验收**

采购40/60分别按叶解析；制造总体100的消费60仍按100规则；实际效果与Use同commit。

**反向验收**

等量错坐标、HTTP前检替代最终门、缺family/ground证据零新效果。跨租户/当前无权的新效果被拒；已提交原件不删除，原结果输出重核当前披露权；UNKNOWN不得换键重执。

原始工作簿、逐条映射、69 张已完成前置、13 条直接下游边的来源记录见 [`authority.json`](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/authority.json>)。116 条原 AC、97 个连续步骤及 8 个必需修订分别列在 [原验收映射](AC-MAPPING.md)。其中本卡接收的 23 条 AC、32 个步骤和 8 个修订的准确身份来自已合并 WP09-01 的 QA-POL-01 缺口。

## 原生合同及采用

| 提供者／writer | 使用方法与决定点 |
| --- | --- |
| 来源及商业事实 | [QualityPolicyOwnerV1.Purchase.cs:30](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Purchase.cs#L30)、[QualityPolicyOwnerV1.Mapping.cs:205](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Mapping.cs#L205)。采购从已登记 GR 读取六字段来源、part、PO 版次、时点、适用商业原件与单位；Q28 返回持久解析引用。部署尚无 GR 提供者时返回 UNKNOWN 及空原件。 |
| 数量、物理坐标和任务上下文 | [QualityEffectCoordinatesV1.cs:74](../../../../CP6.Core/Services/Mes/QualityEffectCoordinatesV1.cs#L74)、[QualityPolicyOwnerV1.Mapping.cs:73](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Mapping.cs#L73)。采购按完整叶，制造按真实总体定规则与抽样；局部范围、永久范围、成员证据、单位及目录修订分别固定于原件。 |
| F03／F04 | [QualityPolicyOwnerV1.Families.cs:45](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Families.cs#L45)、[QualityPolicyOwnerV1.Families.cs:99](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Families.cs#L99)。IQC 与 IPQC 分阶段签署；在专业前缀锁下取域／阶段 36、目录决策 40，再写目录当前头 41 和同事务 Outbox。重放同键不加修订；接收义务须逐段覆盖原义务。 |
| F01／F02 | [QualityPolicyOwnerV1.Final.cs:127](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs#L127)、[QualityPolicyOwnerV1.Final.cs:263](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs#L263)、[QualityPolicyOwnerV1.Final.cs:182](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs#L182)。消费方先查原业务回执，按其已登记协议在同一 DbContext 和 PostgreSQL 事务保持已知源与写权，批量先规划全部根和目录。F02 对照该事务内可读的实际业务结果、两套坐标及相同来源；缺 F02 的事务在提交前失败。 |
| DEV／REL 和普通路径 | [QualityPolicyOwnerV1.Mapping.cs:112](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Mapping.cs#L112)、[DeviationClaimService.cs:132](../../../../CP6.Core/Services/Plm/DeviationClaimService.cs#L132)。偏离分支使用原预约、完整 seals 与真实批准数量范围；普通路径须有可读的不适用依据。技术冻结、用途、独立质量要求仍经 WP09-01 原门。 |
| 真实 MES 采用 | [QualityInspectionService.Policy.cs:50](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L50)、[QualityPolicyOwnerV1.Final.cs:291](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs#L291)。存在映射的登记工单走封闭命令；F01 后写真实待检单、采用记录、命令日志，F02 从数据库重读业务行和原提交，核对后写 Use。模拟的是上游业务事实；质检服务、数据库、HTTP 主机及授权都是实际实现。 |
| 旧 writer 及 UI | [QualityInspectionService.Owner.cs:36](../../../../CP6.Core/Services/Mes/QualityInspectionService.Owner.cs#L36)、[QualityInspectionEntryView.vue:382](../../../../cp6.web/src/views/mes/QualityInspectionEntryView.vue#L382)、[QualityPolicyOwnerV1.Inspection.cs:15](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L15)、[QualityPolicyPanel.vue:254](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L254)。POST、PUT 及其自动 QC 联动 用 WP09-01 的范围发现；未登记工单保留旧 DTO 与联动，既有已登记但未映射源沿用 WP09-01。启用映射后通过单独的 mapped-entries 命令写入。 |
| IQC R5、IPQC/NCR 后继 | [QualityFinalContractV1.cs:87](../../../../CP6.Core/Services/Mes/QualityFinalContractV1.cs#L87)。普通库存用途须登记 R5、原库存业务动作及当前处置；专业测量、IPQC/NCR 原 Envelope、独立执行与 Resolution27 的实际下游采用见依赖边表。 |

## 原键恢复读门对照

| 原键路径 | 回执对象 | 普通读门 | 恢复调用及拒绝观察 |
| --- | --- | --- | --- |
| 质检 GET operations／POST 原键重放 | QA 工单、MES 工单、质检单和命令主体 | [QualityPolicyOwnerV1.Inspection.cs:39](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L39)、[QualityPolicyOwnerV1.Inspection.cs:395](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L395) | [QualityPolicyOwnerV1.Inspection.cs:375](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L375)；权限或对象不可读与不存在为相同 404。 |
| 同上 | 工单来源修订、来源关联商业物料、工程物料及厂区 | [QualityPolicyOwnerV1.Inspection.cs:71](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L71)、[QualityPolicyOwnerV1.Disclosure.cs:56](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Disclosure.cs#L56) | [QualityPolicyOwnerV1.Inspection.cs:411](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L411)；读取采用时绑定修订。 |
| 同上；Use 原键；持久解析原件 | 原始总体、批次、成员集／成员、映射、别名、单位、换算及普通／DEV 路径 | [QualityPolicyOwnerV1.Disclosure.cs:36](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Disclosure.cs#L36)、[QualityPolicyOwnerV1.Mapping.cs:31](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Mapping.cs#L31)、[DeviationClaimService.cs:132](../../../../CP6.Core/Services/Plm/DeviationClaimService.cs#L132) | [QualityPolicyOwnerV1.Mapping.cs:64](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Mapping.cs#L64)；完整引用列表的任一普通读门拒绝即整件隐藏。 |
| 同上 | 策略、计划、依据、规格、技术绑定、抽样及工作指令 | [QualityPolicyOwnerV1.Sources.cs:103](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Sources.cs#L103)、[QualityPolicyOwnerV1.Disclosure.cs:40](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Disclosure.cs#L40) | [QualityPolicyOwnerV1.Inspection.cs:411](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L411)、[QualityPolicyOwnerV1.Mapping.cs:73](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Mapping.cs#L73)。 |
| 同上；F04 原请求 | 历史目录、所有族、义务、cause、处置、成员覆盖、单位 | [QualityPolicyOwnerV1.Families.cs:24](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Families.cs#L24)、[QualityPolicyOwnerV1.Disclosure.cs:56](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Disclosure.cs#L56) | [QualityPolicyOwnerV1.Families.cs:32](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Families.cs#L32)、[QualityPolicyOwnerV1.Families.cs:64](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Families.cs#L64)；按准确目录版本复用。 |
| F04 的 signer／请求 UUID | 原签发权限证据、租户、环境、业务域、命令主体 | [QualityPolicyOwnerV1.Disclosure.cs:56](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Disclosure.cs#L56) | [QualityPolicyOwnerV1.Families.cs:64](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Families.cs#L64)；未命中或不可见向参加者返回同一空结果。 |
| F02 UseKey | 消费者实际结果、MES 原回执，R5 处置与支撑原件 | [QualityPolicyOwnerV1.Final.cs:254](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs#L254)、[QualityPolicyOwnerV1.Inspection.cs:375](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L375) | [QualityPolicyOwnerV1.Final.cs:30](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs#L30)；外部消费者须从普通授权结果读接口返回完整证据，范围撤回时隐藏，零新效果。 |
| 既有策略版本命令 | 版本、规格、计划／依据及签署证据 | [QualityPolicyOwnerV1.cs:163](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.cs#L163)、[QualityPolicyOwnerV1.Disclosure.cs:22](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Disclosure.cs#L22) | 沿用 WP09-01 的普通版本读门及原键测试。 |

MES HTTP 用例在同一工单下单独收窄商业伙伴、单位、工程对象和配置四类引用，比对未命中、已有键、预览、POST 重放的正文，再恢复范围比对完整成功回包。数据库日志的原结果字节保持相同。

## 原键作废路径对照

| 实际入口 | 状态变化与依据 | 组件或存储门 | 缺字段处理 |
| --- | --- | --- | --- |
| 新建、关闭编辑、选择版本、后继、替换依据／工单、字段改稿 | 通过 replaceDraft 更新请求代次、废弃当前草稿 UUID。已提交的待查原键另存，按原正文恢复。 | [QualityPolicyPanel.vue:167](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L167)、[qualityPolicyRecovery.ts:134](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L134) | 草稿替换只更新编辑代次。待查原键的解除由完整回执和存储当前值共同决定。 |
| 刷新目录、重新预览、验证、折叠／卸载与重开 | 清理当前面板代次并订阅模块共享记录。迟到原提交只可删除它仍拥有的记录，不能回填新面板。 | [QualityPolicyPanel.vue:245](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L245)、[QualityPolicyPanel.vue:274](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L274)、[QualityPolicyPanel.spec.ts:456](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L456) | 不完整的映射预览没有可比较的任务依据。已存版本预检两侧引用都须完整才显示核验结果。 |
| 发起提交／按原键查询或重试 | 存储先读当前 identityStamp、作用域、规范 UUID、尝试代次和 retry 状态。替换与删除均经同一个 compare-and-delete。 | [qualityPolicyRecovery.ts:67](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L67)、[qualityPolicyRecovery.ts:113](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L113)、[QualityPolicyPanel.spec.ts:133](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L133) | 环境、租户、主体 UUID 或证据模式缺失时暂停提交和查询，存储中的原键及正文保留。 |
| 明确成功、业务拒绝、已确认回滚、UNKNOWN／不可读 | 匹配原动作、工单、策略版本、来源、提交上下文及两套坐标才接受映射回执。确认回滚允许同键同体重试，结果未知或不匹配保留原记录。 | [qualityPolicyRecovery.ts:30](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L30)、[qualityPolicyRecovery.ts:75](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L75)、[QualityPolicyPanel.spec.ts:301](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L301) | 任何一侧必需字段缺失，或值为空、来自原型、数字非有限，均拒收回执并保留 UNKNOWN 和原 UUID。旧质检协议仍可省略映射上下文。 |
| 退出、更换身份、storage 刷新、损坏记录 | 身份模块按当前共享值仅保留现身份记录，清理后重新读取。不同身份、不同尝试代次不能删除新的原键。 | [identity.ts:88](../../../../cp6.web/src/auth/identity.ts#L88)、[qualityPolicyRecovery.ts:100](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L100) | 回执缺字段只影响本次匹配。旧存档中含空来源版本的任务依据无法与完整回执相等，也不会被不完整回执清除。 |

## 逐条下游依赖边

| 未完成接入卡 | 本卡交付之后的真实出口 |
| --- | --- |
| WP07-06 · 采购到货源、GR商业根与收货授权提供者（PLANNED） | 提供真实采购 Source／商业依据／EffectMap，固定 GR 的来源与单位版本。 |
| WP08-04 · WO下达与当前执行准入（PLANNED） | WO 执行读取冻结技术、REL／DEV 及真实源前缀，输出采用完整制造总体。 |
| WP09-03 · IQC真实来料任务、采样与完整测量证据（PLANNED） | IQC 签发成员、义务、采样、专业结果与 R5 库存应用权。 |
| WP09-05 · 过程与最终检验任务、测量与复核（PLANNED） | IPQC/FQC/TRIAL 的测量和复核，核定 NCR 的原 SourceEnvelope、standalone、Resolution27。 |
| WP10-03 · 库存唯一数量过账、移动与原结果恢复（PLANNED） | Stock 各 writer 以原业务键持原 Canonical／Leaf，在同 UoW 读取成功结果并写 Use。 |
| WP10-14 · 采购实际收货、GR/PO共同门与质量应用（PLANNED） | 将采购 Q28、估价、GR／PO／库存门和真实物理收货合为一次决定。 |
| WP10-15 · 生产产出分批入库与OUTPUT预算采用（PLANNED） | 将真实 OUTPUT 分批、纠正及预算采用加入当前门，按制造总体验证。 |
| WP10-34 · 卷材分切、消费与真实废边组成事务（PLANNED） | 在分切、消费、废边参与者中接入实际库存结果、谱系与确认恢复。 |
| WP10-37 · 油墨Stock绑定、首开封和INKQ当前资格（PLANNED） | 油墨首开封、实际 Stock 绑定及 INKQ 当前资格。 |
| WP14-04 · 采购来料、检验入库与供给更新闭环（PLANNED） | 采购来料端到端；复演精确 Q 原接口和真实 MASTER／ENG NA 证据，原 028／105 部分覆盖。 |
| WP14-05 · 制造追加料、报工质量入库与领料闭环（PLANNED） | 制造报工、检验、入库到领料端到端，复演真实 P100/P90、别名和旧结果。 |
| WP14-08 · 跨域撤权、Unknown、迟到及恢复专项（PLANNED） | 不同 Owner 撤权、UNKNOWN、乱序、丢回复；复演原时间窗与当前披露。 |
| WP14-09 · PostgreSQL旧写者兼容与迁移回退演练（PLANNED） | 真实部署角色、历史 writer、数据迁移、兼容与前滚演练。 |

上述接入卡均在 task-definitions.json 中直接依赖 WP09-02。精确 Q 合同的新增卡名沿用总控建议，正式立卡与台账转挂由总控办理。MODE 为 DEMO 的测试源、消费者或专业决定不计为 REAL 部署。

## A–G 交付前自查

R1 重跑前端匹配、原键和身份回归。A、B、D、F、G 的原件沿用独立复核，C、E 有本轮组件及身份验证。关于异常路径的静态观察见 R1 末节。

| 项 | 本次核对 | 位置 | 用例名或探针原件 |
| --- | --- | --- | --- |
| A1 | MES 历史原件各类引用范围收窄、四路与随机不存在键逐字相等，恢复后回包一致；通用新效果另测错误租户。 | [QualityPolicyBoundariesPostgreSqlTests.cs:262](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L262)、[QualityFinalGatePostgreSqlTests.cs:348](../../../../CP6.Tests/Erp/QualityFinalGatePostgreSqlTests.cs#L348) | `QualityFinal_mapped_MES_original_HTTP_scope_restore_lost_commit_and_legacy_QC_fence` |
| A2 | 先验 QA/MES 工单，按当前主体和工单选历史范围，每份采用原件过普通读门后才比原键。两种 404 比较读查询序列、逐字节正文及成对用时。消费者 Use 另先过普通结果读门。 | [QualityPolicyOwnerV1.Inspection.cs:386](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L386)、[QualityPolicyBoundariesPostgreSqlTests.cs:468](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L468)、[QualityPolicyOwnerV1.Final.cs:35](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs#L35) | `QualityFinal_mapped_MES_original_HTTP_scope_restore_lost_commit_and_legacy_QC_fence` |
| A3 | 复用普通证据读门逐件读完整引用，DEV 按原意图复用原 Owner 读门。 | [QualityPolicyOwnerV1.Disclosure.cs:63](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Disclosure.cs#L63)、[DeviationClaimService.cs:132](../../../../CP6.Core/Services/Plm/DeviationClaimService.cs#L132) | `QualityPolicy_inspection_mapping_and_independent_population_owners_share_preview_and_historical_HTTP_gates` |
| A4 | 新增两个 POST 有权限属性且特定业务写门另在事务内执行；权限反射源码与豁免列表的 Git blob 与主线相同。逐项主线对照见验证结果。 | [QualityInspectionController.Policy.cs:59](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L59)、[QualityInspectionController.Policy.cs:101](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L101) | `backend-comparison.json、source-review.json` |
| B1 | 先发现登记；未登记仍走原 DTO／CRUD／自动 QC。实际旧接口请求在候选与主线重放。 | [QualityPolicyOwnerV1.Inspection.cs:15](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L15)、[QualityFinalLegacyHttpProbe.cs:11](../../../../CP6.Tests/Erp/QualityFinalLegacyHttpProbe.cs#L11) | `QualityInspection_legacy_HTTP_replays_identical_open_body_and_invalid_type` |
| B2 | 封闭旧命令收到新增映射字段返回 400、写入 0。候选与主线分别启动真实 API；基线只额外编译同一个测试探针。 | [QualityInspectionController.Policy.cs:97](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L97)、[QualityFinalLegacyHttpProbe.cs:18](../../../../CP6.Tests/Erp/QualityFinalLegacyHttpProbe.cs#L18) | `QualityFinal_old_closed_policy_entry_rejects_extra_mapping_before_writing` |
| B3 | 既有已登记且映射生效的工单必须提交 TaskContext；原卡要求撤回后阻新效果、旧 writer 全覆盖。未登记和旧自动 QC 回归另保留。 | [QualityInspectionService.Policy.cs:39](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L39)、[QualityPolicyBoundariesPostgreSqlTests.cs:262](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L262) | `QualityFinal_mapped_MES_original_HTTP_scope_restore_lost_commit_and_legacy_QC_fence` |
| C1 | 持久键中租户、域、环境和操作主键使用 Guid／uuid。前端只接受可规范化的 UUID 字符串并按值比较。采购业务号等外部原值按协议保留。 | [QualityCurrentStoreV1.cs:14](../../../../CP6.Core/Services/Mes/QualityCurrentStoreV1.cs#L14)、[qualityPolicyRecovery.ts:55](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L55) | `未知提交只查原键、回执须匹配对象，成功支持大写 UUID` |
| C2 | 旧入口保持既有 guid 路由和封闭 DTO；新增工单命令拒空 UUID，同一规范下处理已有存储原键。 | [QualityInspectionService.Policy.cs:21](../../../../CP6.Core/Services/Mes/QualityInspectionService.Policy.cs#L21)、[QualityInspectionController.Policy.cs:81](../../../../CP6.WebApi/Controllers/Mes/QualityInspectionController.Policy.cs#L81) | `QualityFinal_old_closed_policy_entry_rejects_extra_mapping_before_writing` |
| C3 | 大写 UUID 作为旧业务输入；组件还从大写成功回执恢复同一原键。 | [QualityFinalLegacyHttpProbe.cs:18](../../../../CP6.Tests/Erp/QualityFinalLegacyHttpProbe.cs#L18)、[QualityPolicyPanel.spec.ts:208](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L208) | `登记分段保留局部和永久坐标，未知提交只取原键，错目录回执不清原件` |
| D1 | 新关系仅从 inspection_adoptions 的直接 ACL 复制 SELECT／INSERT；清除默认权限、PUBLIC 和函数额外执行者。 | [20261203070000_QualityFinalGateV1.cs:89](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261203070000_QualityFinalGateV1.cs#L89)、[QualityPolicyMigrationPostgreSqlTests.cs:12](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L12) | `QualityFinal_migration_preserves_prior_policy_records_and_group_revocation_and_mapping_history` |
| D2 | 只有版本读取权的角色无法读取任务上下文、族、Outbox 和 Use。 | [20261203070000_QualityFinalGateV1.cs:95](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261203070000_QualityFinalGateV1.cs#L95)、[QualityPolicyMigrationPostgreSqlTests.cs:60](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L60) | `QualityFinal_migration_preserves_prior_policy_records_and_group_revocation_and_mapping_history` |
| D3 | 直接授权残留为零；以纯成员 SET ROLE 实际读写，撤组后四张表失权。 | [QualityPolicyMigrationPostgreSqlTests.cs:63](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L63)、[QualityPolicyMigrationPostgreSqlTests.cs:70](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L70) | `QualityFinal_migration_preserves_prior_policy_records_and_group_revocation_and_mapping_history` |
| D4 | 前滚迁移按已合并地点初始化版本启动；逐份保存旧策略、专业与来源原件 digest 比对。更新映射不能原版改坐标、跳修订或重新启用无映射。 | [QualityPolicyMigrationPostgreSqlTests.cs:44](../../../../CP6.Tests/Erp/QualityPolicyMigrationPostgreSqlTests.cs#L44)、[20261203070000_QualityFinalGateV1.cs:103](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261203070000_QualityFinalGateV1.cs#L103) | `QualityFinal_migration_preserves_prior_policy_records_and_group_revocation_and_mapping_history` |
| E1 | 模块级共享响应式源保存 identityStamp、原 UUID 和原正文，身份回收只按共享存储当前值操作。 | [qualityPolicyRecovery.ts:98](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L98)、[AuthenticationBoundary.spec.ts:159](../../../../cp6.web/src/auth/AuthenticationBoundary.spec.ts#L159) | `身份边界延迟同步时保留当前质检策略 UNKNOWN 正文，并清除旧登录记录` |
| E2 | 确定回滚同键同体重试，改稿重建键。UNKNOWN、404、错误上下文或缺字段回执保留原键。 | [qualityPolicyRecovery.ts:168](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L168)、[QualityPolicyPanel.spec.ts:61](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L61)、[QualityPolicyPanel.spec.ts:301](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L301) | `实际新建、关闭、选中旧版和后继按钮使旧提交键失效，确认回滚仍能原键同体重试`、`复核原步骤` |
| E3 | 先验证两侧必需字段再匹配原策略、工单、UUID、来源、目录和坐标。迟到响应须按当前存储比较身份与尝试代次后才可处理。 | [qualityPolicyRecovery.ts:30](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L30)、[qualityPolicyRecovery.ts:85](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L85)、[QualityPolicyPanel.spec.ts:133](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L133)、[QualityPolicyPanel.spec.ts:284](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L284) | `意图与回执均缺来源版本时，直接回执和原键查询均保留 UNKNOWN`、`同键的较新尝试写入存储后，迟到的成功不能改写它或旁边的原件` |
| E4 | 编辑、替换、清空及折叠入口汇合到 replaceDraft，各入口及缺字段处理见原键作废路径对照。 | [QualityPolicyPanel.vue:167](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L167)、[QualityPolicyPanel.spec.ts:456](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L456) | `质检录入折叠并重开面板后，旧回执清除新面板的原键并保留新输入` |
| E5 | 错误码走现有 i18n。缺字段回执经 QAP_RESPONSE_MISMATCH 提示保留原键，确认回滚和业务拒绝使用各自原因。 | [QualityPolicyPanel.vue:143](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L143)、[qualityPolicyRecovery.ts:169](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L169)、[QualityPolicyPanel.spec.ts:366](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L366) | `已存版本与预检回包均缺引用字段时，不显示核验通过` |
| E6 | 映射意图和回执均要求自有且非空的必需字段，数字须有限。双缺、单缺和空作用域的原键保留见回执比较盘点及原键作废路径对照。 | [qualityPolicyRecovery.ts:10](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L10)、[QualityPolicyPanel.spec.ts:271](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L271) | `意图与回执均缺来源版本时，直接回执和原键查询均保留 UNKNOWN`、`仅回执缺来源版本时，直接回执和原键查询均保留 UNKNOWN` |
| F1 | F01/F02、目录写和真实 MES 业务同一原生事务；注入拒绝 Use 的数据库约束后检查业务与目录一并回滚。 | [QualityCurrentStoreV1.cs:34](../../../../CP6.Core/Services/Mes/QualityCurrentStoreV1.cs#L34)、[QualityPolicyBoundariesPostgreSqlTests.cs:386](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L386) | `QualityFinal_mapped_MES_original_HTTP_scope_restore_lost_commit_and_legacy_QC_fence` |
| F2 | 复用 40001 整事务重试；在真实 MES COMMIT 成功后注入丢回包，用原操作读取并重放。 | [EngineeringIterationService.cs:176](../../../../CP6.Core/Services/Plm/EngineeringIterationService.cs#L176)、[QualityPolicyBoundariesPostgreSqlTests.cs:391](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L391) | `QualityFinal_mapped_MES_original_HTTP_scope_restore_lost_commit_and_legacy_QC_fence` |
| F3 | 预收集两批来源和全部目录。第二批等量错位时，第一批已经写的真实数据库效果和 Use 同时回滚。 | [QualityPolicyOwnerV1.Final.cs:182](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs#L182)、[QualityFinalGatePostgreSqlTests.cs:363](../../../../CP6.Tests/Erp/QualityFinalGatePostgreSqlTests.cs#L363) | `QualityFinal_population_original_leaf_or_full_population_exact_effect_and_native_rollback` |
| G1 | 按 task-definitions.json 逆向计算 13 条直接依赖，并从 roadmap.json 校验前置和 23／32／8 原出口。 | [`authority.json`](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/authority.json>)、[原验收映射](AC-MAPPING.md#L5) | `authority.json` |
| G2 | 真实 MES 在当前库写入待检、采用、命令及 Use；Stock、GR、OUTPUT 和专业 Owner 通过已列依赖边接入。 | [QualityPolicyOwnerV1.Final.cs:291](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs#L291)、[QualityPolicyBoundariesPostgreSqlTests.cs:262](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs#L262) | `QualityFinal_mapped_MES_original_HTTP_scope_restore_lost_commit_and_legacy_QC_fence` |

## 正反验收与原件

| 验收及实际边界 | 执行用例 | 结果 | 探针原件 |
| --- | --- | --- | --- |
| 采购 C40、D60 分叶按各完整叶；100-only 旧版保留，40..100 版本单独批准。制造 D60 的总体仍为 100。 | `QualityFinal_population_original_leaf_or_full_population_exact_effect_and_native_rollback` | 2 Passed，修正树 2 Passed | [recheck-backend-originals/wp09-02-IQC.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-IQC.json>)、[recheck-backend-originals/wp09-02-FQC.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-FQC.json>) |
| 等量错坐标、跨租户、来源撤权、缺 F02 与缺真实结果；批次第二项失败使首项一起回滚。 | `QualityFinal_population_original_leaf_or_full_population_exact_effect_and_native_rollback` | 2 Passed，修正树 2 Passed | [recheck-backend-originals/wp09-02-IQC.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-IQC.json>)、[recheck-backend-originals/wp09-02-FQC.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-FQC.json>) |
| IQC 普通使用须具备 R5 当前处置、真实结果和无相交 OPEN；本轮用显式模拟 Stock／GR。 | `QualityFinal_population_original_leaf_or_full_population_exact_effect_and_native_rollback` | 2 Passed，修正树 2 Passed | [recheck-backend-originals/wp09-02-r5.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-r5.json>) |
| NONE、EXEMPT 缺当前 ground 或重开复检后拒绝新 Use，仍可按原件读已提交效果。 | `QualityFinal_skip_requires_ground_and_complete_current_family_and_preserves_committed_use` | 2 Passed，修正树 2 Passed | [final-backend.trx](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/final-backend.trx>) |
| 专业义务转移须保留 cause、原义务及新承接范围，并覆盖全部原坐标。 | `QualityFinal_transfer_keeps_original_obligation_and_covers_every_coordinate` | 1 Passed，修正树 1 Passed | [final-backend.trx](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/final-backend.trx>) |
| writer 先行和消费先行均在原生库观察阻塞；禁止临时扩大未预收目录。 | `QualityFinal_family_writer_and_guard_share_native_lock_in_both_winning_orders` | 1 Passed，修正树 1 Passed | [recheck-backend-originals/wp09-02-locks.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-locks.json>) |
| 当前 DEV Claim 与 REL 授权在外事务确证，错段与不完整封印拒绝。 | `QualityFinal_actual_DEV_and_REL_claim_seals_and_coordinate_scope_enlist_in_outer_transaction` | 1 Passed | [final-backend.trx](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/final-backend.trx>) |
| 真实 MES 预检后再过最终门，与业务、Use、原命令同 commit。确认已提交但回包丢失后按同一键恢复，范围变窄得到与未命中同体 404，恢复后同字节回执。 | `QualityFinal_mapped_MES_original_HTTP_scope_restore_lost_commit_and_legacy_QC_fence` | 1 Passed，修正树 1 Passed | [recheck-backend-originals/wp09-02-mes.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-mes.json>) |
| 迁移前后逐份原件一致，只向直接持有者授予权限；组成员可用、撤组即失权。 | `QualityFinal_migration_preserves_prior_policy_records_and_group_revocation_and_mapping_history` | 1 Passed，修正树 1 Passed | [recheck-backend-originals/wp09-02-migration.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-migration.json>) |
| 旧封闭 DTO 收到新字段时在写入前返回同体 400 和零效果；原开放 DTO 另以主线逐字重放。 | `QualityFinal_old_closed_policy_entry_rejects_extra_mapping_before_writing` | 1 Passed，修正树 1 Passed | [legacy-comparison.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/legacy-comparison.json>) |

组件用例“登记分段保留局部和永久坐标，未知提交只取原键，错目录回执不清原件”覆盖错单据、错坐标、目录跳号、同修订异摘要和合法登记后修订。复制页签交错与折叠重开走实际组件和共享存储。执行明细见 [components.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/components.json>)。

## 验证结果与交接

业务源码提交 a993f837dc913de9a61e10868eb682f94f2bb10d，树 42a4c3244806df54f6c04f398e985756e1c1a245。已逐件核验候选 7643 个 Git blob。主线提交 1b51212cecfce5e828166e241a5ea6c3b9216184，树 1f08b4ef508b9dea4da40b70518d01fdd5e175c9。基线仅在隔离目录附加封闭 DTO 测试探针，原件记录在 [baseline-probe.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/baseline-probe.json>)。源码和锁文件验证见 [final-src.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/final-src.json>)、[baseline-src.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/baseline-src.json>)、[dependency-lock.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/dependency-lock.json>)。

下表计数以实际 TRX 和 Vitest JSON 为准。后端按卡规定的受影响过滤器在候选运行一次，前端指定组件和全量分别运行。C 盘隔离构建，PostgreSQL 18，单线程 Release 测试。选择的后端组见 [backend-filter.txt](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/backend-filter.txt>)。

| 原件 | 结果 | SHA-256 |
| --- | --- | --- |
| [final-backend.trx](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/final-backend.trx>) | 18 Failed、191 Passed | 749f3aa036e50abede4d52af6a26b06501175ed39a0b0d201b227624320355c8 |
| [baseline-backend.trx](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/baseline-backend.trx>) | 8 Failed、21 Passed | 0c3d7fbd60bf7031673c1d9e7cdd16f4167702639cf023042c52db8965333523 |
| [components.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/components.json>) | 2 个文件，18 个断言，18 通过，0 失败，0 跳过 | aad5db4aaa25a0b7c64203e1a9185250dbbfea724f337150360750a435fae150 |
| [vitest-all.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/vitest-all.json>) | 417 个文件，3938 个断言，3935 通过，3 失败，0 跳过 | a6221cc9de01aa15f11228cbd7f691368cb92b57ee1328679fdec3648c462418 |
| [baseline-vitest.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/baseline-vitest.json>) | 3 个文件，11 个断言，8 通过，3 失败，0 跳过 | 8add0a78b61bcdd14ad10941f4c74c1b2b2a03de87ba6a1626f5395641bcddbd |

| 后端回归组（分组可重叠） | 候选 | 主线失败对照轮入选结果 |
| --- | --- | --- |
| 本卡新增原生、HTTP、并发与迁移 | 10 Passed | 1 Passed |
| 既有质检与 QC | 6 Passed | 1 Passed |
| 质检自动联动 | 3 Passed | 未选中 |
| WP09-01 | 19 Passed | 未选中 |
| DEV、REL、BASE 接续 | 1 Failed、18 Passed | 1 Failed |
| 质量 Owner | 16 Passed | 未选中 |
| ERP 权限反射 | 1 Failed、8 Passed | 1 Failed、8 Passed |
| MES 权限反射 | 3 Failed、1 Passed | 3 Failed、1 Passed |
| WMS 权限反射 | 3 Failed | 3 Failed |

候选失败逐项记录如下。错误原文、执行时长和断言详情见 [backend-comparison.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/backend-comparison.json>)、[web-comparison.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/web-comparison.json>)。

| 后端失败用例 | 候选 | 同名主线用例 |
| --- | --- | --- |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_actual_HTTP_draft_and_dual_Owner_confirmation_use_original_runtime | Failed | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_actual_Site_is_tenant_bound_and_missing_source_capture_fails_closed | Failed | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_business_ABA_invalidates_adoption_and_current_revocation_protects_history_and_recovery | Failed | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_commit_failure_rolls_back_confirmation_and_original_then_exact_CAS_writers_arbitrate | Failed | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_real_site_ABA_and_engineering_disable_invalidate_new_adoption_preserving_history | Failed | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_two_sites_keep_original_ERP_keys_and_require_both_Owner_actions | Failed | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.UomProfile_native_sources_reject_another_Owner_context_or_an_unheld_store_fence | Failed | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.UomProfile_product_adoption_has_no_legacy_code_fallback_and_requires_both_current_authorities | Failed | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.UomProfile_product_binding_actual_http_pins_both_native_versions_and_rejects_stale_adoption | Failed | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits | Failed | Failed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Wp0533_prepare_without_original_intent_never_reserves_and_HTTP_requires_current_read | Failed | Passed |
| CP6.Tests.ErpPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption | Failed | Failed |
| CP6.Tests.MesPermissionAttributeTests.AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged | Failed | Failed |
| CP6.Tests.MesPermissionAttributeTests.EveryNonGetAction_IsGuarded_WithConventionalKey | Failed | Failed |
| CP6.Tests.MesPermissionAttributeTests.MesControllers_AreDiscovered | Failed | Failed |
| CP6.Tests.Wms.WmsPermissionAttributeTests.EveryMutatingAction_HasRequirePermission_WithConventionalKey | Failed | Failed |
| CP6.Tests.Wms.WmsPermissionAttributeTests.ReadOnlyGetAction_UsesAReadOrManagementPermissionWhenPresent | Failed | Failed |
| CP6.Tests.Wms.WmsPermissionAttributeTests.WmsControllers_AreDiscovered | Failed | Failed |

| Vitest 失败文件及断言 | 候选 | 主线 |
| --- | --- | --- |
| src/main.spec.ts permission preload at application startup does not issue protected requests from login with a stale authenticated marker | failed | failed |
| src/main.spec.ts permission preload at application startup retains preload on an authenticated workspace | failed | failed |
| src/views/wms/StockQcOwner.spec.ts 套件未完成 | failed | failed |
| src/views/space/__tests__/SpaceHomeView.spec.ts Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存 | failed | failed |

vue-tsc 候选诊断 1 条，主线 0 条。以文件、错误码、消息和重复次数核对。候选新增 1 条。Vite 候选退出码 0。明细、退出码和 Vitest 文件对账见 [frontend-audit.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/frontend-audit.json>)。

旧封闭合同两侧响应 400、业务效果 0，探针原件 SHA-256 为 5eee155a1a36977f60fac53a8fc8597d7964def690ffeb90928ce42b318054a4。旧开放合同逐个相同序号核对完整成功回包，400 标准错误正文只扣除运行时 traceId。完整范围恢复的四组 HTTP 状态、字节和两侧实测延迟见 [legacy-comparison.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/legacy-comparison.json>)。

本卡含前滚迁移 20261203070000_QualityFinalGateV1。迁移在本卡独占的 PostgreSQL 实例执行。清理已核对端口、实例停机与临时目录，结果见 [cleanup.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/cleanup.json>)。

分支 codex/wp09-02 留在 Main 线 DEV-1，交总控独立复核。分支与远端的完整差异统计见 [final-stat.txt](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/final-stat.txt>)。

## 修正树与受影响回归

完整候选的 MES 原键未命中走了提前返回。四类证据的已命中不可读请求走了更长的普通读门。修正后，在当前主体和可读工单的采用原件中先过普通读门再选操作键。数据库索引限定租户、环境、模式、工单和采用。F02 同样按消费者、来源及 part 确定读范围，F04 按主体、签发者、物理域和阶段限定原件。已有原意图键的算法及历史回执字节继续使用原合同。

后端修正提交 a43aa18978c7b661b102da9e89077ba03b7f7abc，树 838898b5ffc3ee08dbf1aef1bd2f8c51805ce812，核验 7643 个 Git blob。复验原件 [recheck-backend.trx](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend.trx>)，SHA-256 217debaf92e501d441121fc8760ebdc262a5004ed3d351aab0dacd82f5c1900e。实际结果 {"Passed": 53}。精确过滤器见 [recheck-filter.txt](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-filter.txt>)，执行覆盖见 [repair-verification.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/repair-verification.json>)。

完整候选的类型检查新增 TS1117。QualityPolicyPanel 中 QAP_MAPPED_COMMAND_REQUIRED 的中文提示键重复。删除先声明的重复项，保留原来实际生效的后项。前端修正提交 aa293bd243b6e57e11562d8ac08625410b029b76，cp6.web 子树 12e9b3f91dbc85f6760e7fa22e378475755a8c9f。在该修正树跑完两个直接组件，18/18 通过，vue-tsc 与 Vite 退出码均为 0。组件 JSON 的 SHA-256 为 fcc74a58f6f67af36a05c71261a19d711e3eb687e6e1a31215dd570f35586fad。原件见 [recheck-components.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-components.json>)、[recheck-vue-tsc.exit](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-vue-tsc.exit>)、[recheck-vite.exit](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-vite.exit>)。

真实 HTTP 四路均为未命中 404、不可读 404、复权 200。同一路径两种 404 的正文逐字节相等，复权后返回完整原件。另以数据库命令拦截器对商务伙伴收窄情形逐条比较 8527 条读取 SQL，两侧顺序及文本相同。表内为本机各一次的实测毫秒。原件见 [final-backend-originals/wp09-02-mes.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/final-backend-originals/wp09-02-mes.json>)、[recheck-backend-originals/wp09-02-mes.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-mes.json>)。

| 收窄范围 | 修正前未命中 / 不可读（ms） | 修正后未命中 / 不可读（ms） |
| --- | ---: | ---: |
| erp-business-partner | 682 / 7073 | 4897 / 4655 |
| uom-profile | 672 / 6628 | 4700 / 4739 |
| plm-engineering-product | 684 / 7218 | 4741 / 5021 |
| plm-configuration-rule | 606 / 8390 | 5892 / 5560 |

这些请求在单机隔离库仍需约 5 秒，来源与证据逐份授权的读取开销可从上述 SQL 数量和耗时核对。本轮只测本卡数据规模。

模拟消费者 F02 的两种否定查询读取相同的真实结果键。F04 的同域两种否定查询到达相同的普通证据读门，恢复读权后取回原签发目录。IQC 与 FQC 的逐项原件见 [recheck-backend-originals/wp09-02-IQC.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-IQC.json>)、[recheck-backend-originals/wp09-02-FQC.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/recheck-backend-originals/wp09-02-FQC.json>)。

| 全量失败且主线通过或无对应项 | 修正树定向结果 |
| --- | --- |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_business_ABA_invalidates_adoption_and_current_revocation_protects_history_and_recovery | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Wp0533_prepare_without_original_intent_never_reserves_and_HTTP_requires_current_read | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_actual_Site_is_tenant_bound_and_missing_source_capture_fails_closed | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.UomProfile_product_adoption_has_no_legacy_code_fallback_and_requires_both_current_authorities | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_commit_failure_rolls_back_confirmation_and_original_then_exact_CAS_writers_arbitrate | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.UomProfile_product_binding_actual_http_pins_both_native_versions_and_rejects_stale_adoption | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_actual_HTTP_draft_and_dual_Owner_confirmation_use_original_runtime | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_real_site_ABA_and_engineering_disable_invalidate_new_adoption_preserving_history | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringMapping_two_sites_keep_original_ERP_keys_and_require_both_Owner_actions | Passed |
| CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.UomProfile_native_sources_reject_another_Owner_context_or_an_unheld_store_fence | Passed |

## 远端主线与互斥资源复核

本地最终产品提交为 `aa293bd243b6e57e11562d8ac08625410b029b76`，源码树为 `97dd8a9980ec893ef43cb00238ccec8f9b7ad993`。相对后端定向复验，只删除了前端重复提示键。远端集成树已作静态合并检查，本轮运行时验证使用各测试原件登记的派工基线、完整候选和修正树。

派工主线 1b51212cecfce5e828166e241a5ea6c3b9216184。验证期间远端推进到 66f423229d81b0dbbb120e1bf93e76b8f51c9bf7，合入 WP07-03。已核 50 个主线变化文件，与本卡变更路径交集为 0。RFQ 迁移 20261203055000 在本卡 20261203070000 前，两者使用独立 schema。静态合并树、迁移文件和工作流复核见 [remote-advance.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/remote-advance.json>)。上表运行结果所属的源码树以每份原件为准。

## 调用方夹具与本地交付

完整候选的跨 Owner 调用方有 9 项因菜单主键 9144 冲突失败。读取共享测试库时，该编号已分配给 pub-role-perm，派工主线对照轮同一编号分配给 erp-product。修正后的夹具按菜单业务键选取授权对象，保留先占者及原权限断言。另有 1 项 WP05-33 准备预留测试在全库发现同租户的 3 条既有预留。该用例改用独立临时数据库，继续断言整库零预留。现场结果见 [shared-menu-observation.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/shared-menu-observation.json>)、[baseline-backend-menu-observations.jsonl](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/baseline-backend-menu-observations.jsonl>)、[shared-reservations.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/shared-reservations.json>)。

两棵树有 8 项同名失败且断言错误正文逐字相同。其中 ERP、MES、WMS 权限反射共 7 项，WP05-12 升级验证 1 项。反射规则及豁免沿用主线原件。逐项错误、测试范围与源文件核对见 [failure-detail-comparison.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/failure-detail-comparison.json>)、[source-review.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/source-review.json>)。

Vitest 全量收集到 417 份文件，3 项断言失败。另有 StockQcOwner.spec.ts 因 vue-i18n 模拟缺少 createI18n 在收集时失败，因此该文件的断言未运行。两侧错误及所属文件见 [frontend-failure-details.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/frontend-failure-details.json>)。

WP14 的采购贯通、制造贯通、故障回放和环境迁移由对应消费者验收。本地用真实 MES、DEV 和 REL 合同配合显式模拟提供者覆盖本卡出口。前端全量与定向复验的源码差异，以及后端修正范围，见 [frontend-tree-reuse.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/frontend-tree-reuse.json>)。本卡迁移仅在本地独立测试库前滚。

从 DEV-1 登记到回执数据冻结累计 32169 秒。分支留在 DEV-1 供总控复核。工作区状态、最终提交与树、席位及远端分支见 [final-state.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/final-state.json>)。同卡远端 PR 查询见 [final-prs.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/final-prs.json>)，两侧工作流复核见 [final-workflows.json](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/final-workflows.json>)。

## 全量之后各修正文件对应的复验

| 修正文件 | 实际入选用例（唯一前缀或组） | 本次结果 |
| --- | --- | --- |
| [QualityCurrentStoreV1.cs](../../../../CP6.Core/Services/Mes/QualityCurrentStoreV1.cs) | `QualityFinal_population_original_leaf_or_full_population`、`QualityFinal_mapped_MES_original_HTTP` | 3/3 通过 |
| [QualityPolicyOwnerV1.Families.cs](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Families.cs) | `QualityFinal_population_original_leaf_or_full_population`、`QualityFinal_family_writer_and_guard` | 3/3 通过 |
| [QualityPolicyOwnerV1.Final.cs](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs) | `QualityFinal_population_original_leaf_or_full_population`、`QualityFinal_skip_requires_ground` | 4/4 通过 |
| [QualityPolicyOwnerV1.Inspection.cs](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs) | `QualityFinal_mapped_MES_original_HTTP`、`QualityPolicy_inspection_original_checks`、`QualityPolicy_inspection_mapping_and` | 3/3 通过 |
| [QualityPolicyStoreV1.cs](../../../../CP6.Core/Services/Mes/QualityPolicyStoreV1.cs) | `QualityFinal_mapped_MES_original_HTTP`、`QualityPolicy_real_inspection_adopts` | 2/2 通过 |
| [20261203070000_QualityFinalGateV1.cs](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261203070000_QualityFinalGateV1.cs) | `QualityFinal_migration_preserves_prior`、`QualityPolicy_migration_preserves_every_original`、`QualityFinal_mapped_MES_original_HTTP` | 3/3 通过 |
| [CommercialProductIdentityPostgreSqlTests.cs](../../../../CP6.Tests/Erp/CommercialProductIdentityPostgreSqlTests.cs) | `QualityFinal_prerequisite_product_menu`、`Commercial_product_identity_`、`EngineeringMapping_`、`UomProfile_` | 38/38 通过 |
| [QualityFinalGatePostgreSqlTests.cs](../../../../CP6.Tests/Erp/QualityFinalGatePostgreSqlTests.cs) | `QualityFinal_prerequisite_product_menu`、`QualityFinal_population_original_leaf_or_full_population` | 3/3 通过 |
| [QualityPolicyBoundariesPostgreSqlTests.cs](../../../../CP6.Tests/Erp/QualityPolicyBoundariesPostgreSqlTests.cs) | `QualityFinal_mapped_MES_original_HTTP`、`QualityPolicy_inspection_original_checks`、`QualityPolicy_inspection_mapping_and` | 3/3 通过 |
| [ReleaseReservationTests.cs](../../../../CP6.Tests/Plm/ReleaseReservationTests.cs) | `Wp0533_prepare_without_original_intent` | 1/1 通过 |
| [QualityPolicyPanel.vue](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue) | QualityPolicyPanel.spec.ts、QualityInspectionOwner.spec.ts、vue-tsc、Vite | 18/18 通过，两项构建检查退出码均为 0 |

## R1 前端回执完整性

总控在 `db4ff252a` 上复现了映射预览和原键回执同时缺来源版本时，待恢复记录由 1 条变为 0 条。R1 修正前端映射和同类回执接受条件，验收要求直接提交和原键查询都保留不完整回执对应的 UNKNOWN、原 UUID 及正文。先前已核验的原 AC 后续出口见 [原验收映射](AC-MAPPING.md)。[总控回执](<D:/CP6-test-artifacts/WP09-02/coord-verify-20261203T155404Z/RECEIPT.md>) · [独立探针](<D:/CP6-test-artifacts/WP09-02/coord-verify-20261203T155404Z/CoordVerifyQualityReceipt.spec.ts>)

| 比较位置 | R1 核对及接受条件 | 缺字段处理 |
| --- | --- | --- |
| 映射依据及目录 | 先查 TaskContext 的自有字段。来源六字段、阶段、域四字段、part、总体数量、任务族、目录摘要使用非空字符串，映射与目录修订须为有限数字。三组范围均为数组且每段含非空的 from／to。完整依据沿用旧序列化格式，旧存档只在其依据等于完整回执时通过。前后目录修订须分别存在且有限，摘要须分别存在且非空，同修订比较摘要，单步推进沿用 64 个小写十六进制字符的摘要规则。[构造与匹配](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L30) | 任一侧缺少完整依据或目录字段，回执待确认，保留原键。 |
| UUID、作用域 | 回执与意图的 UUID 只有成功规范化才可相等。环境、租户、主体 UUID 和证据模式各段齐全才构造作用域。[标识与作用域](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L55) | 空 UUID 无法匹配。作用域有空段时暂停提交与查询，保留现有存档。 |
| 版本引用、预检 | 两侧 id、version、revision、digest 均齐备才比较。版本预检复用同一函数。选择器查找及提交成功后的定位使用返回的非空规范 UUID 和已验证版本。[引用比较](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L72) · [版本预检](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L245) | 任一侧引用不完整，按回执不匹配处理。预检不会显示核验通过。 |
| 策略与质检结果 | 策略回执匹配操作 UUID、对象、版本和动作，要求实际引用、状态与目录版本。质检回执匹配操作 UUID、工单、来源修订、REQUIRED 策略和目录版本，并要求实际质检号。表单渲染和原意图共用已验证的映射依据。[结果匹配](../../../../cp6.web/src/auth/qualityPolicyRecovery.ts#L79) · [组装原意图](../../../../cp6.web/src/views/mes/QualityPolicyPanel.vue#L254) | 必需结果字段缺失时保留原键。旧质检协议允许省略 submittedContext 和 taskContext。预览只剩映射摘要时仍按映射匹配，旧协议回执无法解除原键。 |

新增 18 项。参数化的“直接回执和原键查询均保留 UNKNOWN”覆盖来源版本双缺及单缺、目录摘要双缺及回执单缺、继承字段、空坐标端点、空任务族及无穷修订。单列用例覆盖总控原步骤、两侧引用三字段全缺、来源修订双缺、预览仅有映射摘要、两侧不完整的版本预检、旧存档空位、策略结果缺字段、旧协议解除及空作用域。此前的合法映射回执解除、复制页签、迟到回包和折叠重开仍通过。[新增组件用例](../../../../cp6.web/src/views/mes/QualityPolicyPanel.spec.ts#L271)

修正前的仓内组件首轮复现 7 项预期失败。预检和只有映射摘要的场景另各复现 1 项预期失败。修正后定向 Vitest 共 39/39，QualityPolicyPanel 31/31、QualityInspectionOwner 5/5、AuthenticationBoundary 3/3。vue-tsc --build --force 退出码 0。最终 Vitest JSON 的 SHA-256 为 `c9463264c8aa4adb808988b8a5a964d9650de43965db7c94efc1b39c12cb0b7a`。[首轮修正前](<D:/CP6-test-artifacts/WP09-02/exec-r1-20261203T181646Z/red.json>) · [预检修正前](<D:/CP6-test-artifacts/WP09-02/exec-r1-20261203T181646Z/preflight-red.json>) · [映射摘要修正前](<D:/CP6-test-artifacts/WP09-02/exec-r1-20261203T181646Z/mapped-marker-red.json>) · [修正后](<D:/CP6-test-artifacts/WP09-02/exec-r1-20261203T181646Z/vitest.json>) · [类型检查](<D:/CP6-test-artifacts/WP09-02/exec-r1-20261203T181646Z/vue-tsc.exit>) · [验证输入摘要](<D:/CP6-test-artifacts/WP09-02/exec-r1-20261203T181646Z/validation-inputs.json>)

独立复核记录了技术故障面。MES、F02、F04 的普通读取遇到 503 时，匹配键会传播异常，其它候选继续扫描。此前普通授权 404 的实测范围与此不同，503 路径需要故障场景验证。R1 复用总控的后端、迁移和下游复核原件，本轮自动化范围为前端。[MES](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Inspection.cs#L400) · [F02](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Final.cs#L54) · [F04](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Families.cs#L93)

## 同 PR 台账登记

WP09-02 在 Main 线 DEV-1 由 CP6-EXEC 执行。9 项直接前置及递归依赖和拆分余卡共 69 项，均已完整 DONE。产品候选为 `562e90e48a8fa7308f9785ef0cc7c75629f7f70e`，树为 `1e8636407f39bffea34ad1ded8fc748cee1e1d01`。本地合并提交 `12d69297e2a7f7bae8a03a3b50c7308574eaece6` 纳入远端主线 `66f423229d81b0dbbb120e1bf93e76b8f51c9bf7`。[PR #1370](https://github.com/GTX537/CP6/pull/1370)

台账登记 WP09-02 卡级 DONE。按同 PR 登记口径，`delivery_evidence.remote_main_sha` 填受保护主线须包含的产品候选祖先。PR #1370 合入受保护的 `main`，且总控核对远端同时包含产品候选和本次台账提交后，登记生效。实际远端合并 SHA 由总控合并后记录。

### 总控两轮复核

| 轮次 | 结论 | 复核事实与原件 |
| --- | --- | --- |
| 首轮 | FAIL | 映射预览和原键回执同时缺 `sourceVersion` 时删除 UNKNOWN 原键。最终质量门、旧入口与权限、原键读门、夹具、迁移和下游边通过。组合树后端 28/28 验证 RFQ 前滚迁移 `20261203055000_RfqRevisionOwner` 早于 QA 前滚迁移 `20261203070000_QualityFinalGateV1`。[首轮回执](<D:/CP6-test-artifacts/WP09-02/coord-verify-20261203T155404Z/RECEIPT.md>) · [组合树 TRX](<D:/CP6-test-artifacts/WP09-02/coord-verify-20261203T155404Z/combined.trx>) |
| R1 | PASS | 定向 Vitest 39/39，首轮原探针和旧格式会话探针分别 1/1，`vue-tsc --build --force` 退出 0。范围与当前合并树的后端差异为空，沿用首轮后端复核。[R1 回执](<D:/CP6-test-artifacts/WP09-02/coord-verify-r1-20261203T191524Z/RECEIPT.md>) · [计数与原件摘要](<D:/CP6-test-artifacts/WP09-02/coord-verify-r1-20261203T191524Z/validation.json>) |

执行侧唯一全量候选树为 `42a4c3244806df54f6c04f398e985756e1c1a245`。后端 191/209，8 项在派工主线以相同诊断复现，10 项夹具差异在 `a43aa1897` 的 53/53 中逐项通过。全量 Vitest 3,935/3,938，另有 1 个收集错误，均在主线复现。执行 R1 定向 39/39，类型检查退出 0。前滚迁移在隔离 PostgreSQL 中核对直接授权、撤组和旧原件摘要。[执行侧首轮](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/repair-verification.json>) · [执行侧 R1](<D:/CP6-test-artifacts/WP09-02/exec-r1-20261203T181646Z/final-audit.json>)

### QA-POL-01 目标原验收及下游归属

目标保持 `PLANNED`，`completion_audit.result` 为 `OPEN_GAPS`。116 条原 AC 中 20 条完整通过，51 条部分验证，45 条未运行。AC-QAP-110 至 114 已有本卡机制验证，真实跨域场景各有接续责任。目录中的 96 条未完整通过的原 AC 仍为 `NOT_RUN`。97 个必需连续步骤及 10 个必需修订均待整链验收，其中 8 个修订由 WP09-01 移交本卡，另有 COM-GR 正反两个修订沿用既有归属。[原验收映射](AC-MAPPING.md) · [逐项台账归属](<D:/CP6-test-artifacts/WP09-02/ledger-20261203T192855Z/case-audit.json>)

| 现有跟踪卡 | 原 AC／步骤／修订 | 接续范围 |
| --- | ---: | --- |
| WP14-04 | 25／53／6 | 采购、来料和库存实际贯通。AC-QAP-059 由 WP09-03 接续 IQC 成员证明。AC-QAP-028、105 保持部分覆盖，与 AC-QAP-093 一并暂挂真实 MASTER／ENG 技术 NA 签发和当前头补充卡。OPS-IF-013 与 WP14-05 联验。 |
| WP14-05 | 29／22／2 | 制造实际来源、出入库及 P100／P90。AC-QAP-068 及 OPS-IF-016 保留 WP09-05 专业采用。 |
| WP14-08 | 32／18／2 | 原请求、权限窗口、撤权、UNKNOWN、迟到、重复和原键恢复。与 WP09-03、WP10-03 联验 OPS-IF-014。 |
| WP14-09 | 9／4／0 | 旧写者、部署角色及前滚与回退演练。 |
| WP10-03 | 1／0／0 | AC-QAP-114 真实库存回执、等量错坐标及同事务回滚。 |

五个跟踪卡均为 WP09-02 的现有直接下游且仍未完成。逐项原例保留专业采用边，具名建议补充卡正式立卡后再改挂。

### 有效时间与预算

执行累计 33,113 秒，首轮 32,247 秒为 DEV-1 领取至交付核验，R1 866 秒为返工恢复至交付核验。两段均含本地验证。轮间等待、总控独立复核和台账登记工时单列。L 卡预算为 28,800 秒，超出 4,313 秒计入缓冲，累计在 10 小时停止线内。登记后计划累计有效时间 886,400.327 秒，缓冲累计 127,985.256 秒，`closed_cards` 共 106 张。[首轮计时](<D:/CP6-test-artifacts/WP09-02/exec-20261203T065535Z/handoff-audit.json>) · [R1 计时](<D:/CP6-test-artifacts/WP09-02/exec-r1-20261203T181646Z/final-audit.json>)
