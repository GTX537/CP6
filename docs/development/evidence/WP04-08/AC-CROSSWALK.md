# WP04-08 原验收对照

顺序与固定基线 `80db5a88` 的 `roadmap.json` 一致。ERP-EST-01 的 72 项及 ERP-PRICE-01 的 8 项分别来自各自 `completion_audit.gaps[0]`。原验收来自 ERP-EST 基础 §13、GENERAL R2 §15 与 ERP-PRICE R2 §10。此对照只确认本地候选的对应落点，目标实际采用按状态台账管理。[派工执行报告](DELIVERY.md) · [估算设计](../../../design-handbook/modules/ERP-EST-01.md) · [价格设计](../../../design-handbook/modules/ERP-PRICE-01.md)

## ERP-EST-01

| 原编号 | 本卡证据或接续去向 |
| --- | --- |
| AC004 | `other_root_strong_tag_and_missing_cost_yield_zero_runs` 以未知产品类型的存稿计算，返回 `INPUT_INCOMPLETE`，零 Run。 |
| AC015 | `EstimateDraftRulesV2.Validate` 对无币种及单位分别列缺项，CALC2 拒绝。零来源探针同时覆盖空绑定。 |
| AC016 | 本根币种绑定和 RATE 的币种角色须精确相等。专业费率另核原币种；CALC2 单币种合同保留，FX 原件与财务联验交 WP14-06。 |
| AC017 | 同根计量单位绑定及 RATE 的 measureUnit 角色精确相等。归一原件还核输出单位；度量维度进 Run 行，分别计量。 |
| AC020 | `paper_scale_per_lot_and_line_totals_reproduce_all_active_tiers` 复算 q100，成本 2350、提议价 28.2、金额 2820。 |
| AC021 | 同用例复算 q200，成本 4500、提议价 27、金额 5400，固定准备费用量仍为 1。 |
| AC024 | 零成本行只产生缺项；`other_root_strong_tag_and_missing_cost_yield_zero_runs` 核零 Run。 |
| AC027 | `EstimateDraftRulesV2.ValidateLine` 列出纸材尺寸或因子缺项；`EstimateCalculationMathV2.Prepare` 仅在纸主材使用 DIMENSIONAL，实际正例见纸材档探针。 |
| AC028 | `saved_draft_has_one_explainable_run_and_exact_tiers` 对服务按真实单位与显式费率测算。采购使用同一数量公式，真实专业源联验交 WP14-03。 |
| AC030 | `EstimateCalculationMathV2` 检查中间用量及货币金额容量，溢出在 Run 写入前返回 `AMOUNT_OVERFLOW`。 |
| AC031 | `saved_draft_has_one_explainable_run_and_exact_tiers` 以 0.0000005 和 0.0000015 验正中值舍偶；纸材档探针同时验单价与金额。 |
| AC032 | 纸材档探针验 20% 加成、16.666667% 毛利率；Vue 分别展示。 |
| AC033 | 纸材档探针逐档手工提议 20，毛利率 -17.5%，结果的批准标志为 false。 |
| AC034 | 纸材档探针保留第二档明确零报价理由，金额为零，毛利率为 null。 |
| AC035 | 服务档探针验证 COST_ONLY；正式成本依据封存由 WP04-09 接续。 |
| AC036 | 纸材档与服务档分别核独立行、数量、金额；Vue 按档渲染。 |
| AC037 | A10 使用封闭 `EstimateCalculateV2`，以已保存精确修订与摘要读取正文，浏览器不能提交计算正文。 |
| AC038 | 纸材档探针保存新修订后，旧标签配新命令返回 `EST_DRAFT_STALE`。 |
| AC039 | `price_policy_change_blocks_new_run_and_commit_loss_uses_same_key` 与 `normalized_usage_closure_rejects_late_bom_revision_without_fallback` 核费率覆盖撤销、BOM 新修订均为零新增 Run；封存复核交 WP04-09。 |
| AC040 | CALC2 保留精确历史价格引用，通过原价格 Owner 的生效日、范围和控制判断；按日合法旧版的真实跨域验收交 WP14-03。 |
| AC041 | 纸材档探针以只能查原件的 Main 目录模拟缺同 UoW Guard，A10 回 `OWNER_PARTICIPANT_UNPROVEN`，零 Run；真实外部接续交 WP14-02/08。 |
| AC042 | 回包丢失探针实际提交后按原键恢复并回放；POST 回放标志独立于原回执。 |
| AC049 | WP04-09 在 A13 核封存的准确 Run 与当前 Body、引用集。 |
| AC050 | WP04-09 检查封存计划有效期、Actor 和来源代次。 |
| AC051 | WP04-09 写入 Version、Control、History、Outbox、Command 同事务。 |
| AC052 | WP04-09 以本卡 Run 的准确假设集核封存及用途采用。 |
| AC053 | WP04-09 核同 Run、说明和假设集的封存业务唯一性。 |
| AC054 | 本卡保留旧 Run 数值；WP04-09 完成历史 Version 及当前影响说明。 |
| AC056 | WP04-09 核撤回版本禁止新 I03，保存原 Usage。 |
| AC057 | WP04-09 在实际采用时独立重核来源 Guard。 |
| AC058 | WP04-09 实现 I03 同事务；WP14-03 联验真实报价目标的采用。 |
| AC059 | WP04-09 验实际目标与 EST Usage/Receipt 同事务回滚。 |
| AC060 | WP04-09 验原 UseKey 同义恢复、异义冲突。 |
| AC061 | WP04-09 实现准确后继采用；WP14-03 验真实报价修订。 |
| AC062 | WP04-09 实现 I05 历史更正权限与原证据。 |
| AC063 | WP04-09 拒绝 I05 原键、原摘要、Owner 或消费者不匹配。 |
| AC064 | WP04-09 组合新 I03 与旧 I05；WP14-03 验真实消费者事务。 |
| AC097 | 纸材档探针模拟有原始 Main 受理却缺本 Root Claim，拒绝 A10，零 Run。 |
| AC098 | WP04-09 在 A13 独立重核原 Main Claim。 |
| AC099 | WP04-09 以 VersionNo 分别登记版本控制事件。 |
| AC100 | WP04-09 完成估算事件原件，WP14-08 联验消费者乱序和缺前驱。 |
| AC107 | A05/A10 区分工程、计算和报价准备度；真实 I06 关系、目标和历史水位交 WP14-03/08。 |
| AC109 | 纸材档用例经单位 Owner 绑定 M2、JOB、输出单位，再登记 RATE 和 FACTOR；Run 保留准确用量及全部受守护依赖。 |
| GAC03 | `normalized_usage_closure_rejects_late_bom_revision_without_fallback` 验一般材料 KG／输出单位。实际线缆与紧固件组合由 WP14-03 联验。 |
| GAC04 | CALC2 识别准确 measureUnit role；归一证据的单位不符由 `EstimateDraftRulesV2.ValidateLine` 拒绝。 |
| GAC05 | RATE 角色绑定精确的 outputUnit ref，当前单位版本也须过 Guard；换版本须重新获取 RATE。 |
| GAC17 | 纸材档探针验证固定 JOB 用量对每档只计一次。 |
| GAC18 | `EstimateCalculationMathV2` 对 PER_LOT 使用当前档原申报总量，归一投影须证明全部数量档。复杂批量能力保持未证，正式专业原件联验交 WP14-03。 |
| GAC19 | 用量投影须有 `GROSS_PLANNED_CONSUMPTION` 和归一证明才可采用；完整模拟用量经过原件参加者。 |
| GAC20 | 草稿保存对带 `Usage` 的行核原量、模式、单位、位置和全部档；CALC2 复核当前原件。 |
| GAC21 | NOT_COSTED 的材料及工序明确列原 ID 与原因，结果显示 `HAS_EXCLUSIONS` 和声明范围。 |
| GAC22 | `ValidateDisposition` 拒绝缺理由或仍有收费行的 NOT_COSTED。 |
| GAC23 | 空成本行在 `INPUT_INCOMPLETE` 拒绝分支零 Run。 |
| GAC24 | `EstimateDraftRulesV2.Validate` 检查 NONE_CONFIRMED 无材料且有原因，服务档正例经实际保存和计算。 |
| GAC25 | GENERAL 的 DIMENSIONAL 在草稿行校验与计算准入中被拒。 |
| GAC26 | 纸材档探针复算 2350/4500、28.2/27，独立 `EST-FORMULA-2` 摘要由 HTTP 探针核对。 |
| GAC27 | 草稿根固定主纸模型，`EstimateDraftRulesV2.Validate` 约束角色互斥。 |
| GAC28 | 辅料依准确 `IDENTIFIED_MATERIAL` tuple，采用同通用量规则；真实胶料联验交 WP14-03。 |
| GAC31 | CALC2 用全部实际引用及传递闭包，模拟 BOM 后继立即阻运行；离线外部成员的真实故障联验交 WP14-08。 |
| GAC34 | 已提交但回包丢失，查询原键和同键同体返回唯一 Run。 |
| GAC38 | WP04-09 核封存结构披露确认和计划摘要。 |
| GAC40 | 本卡 A10 独立核 Main Claim；A13 复核及真实 Main 接续交 WP04-09 和 WP14-02。 |
| GAC43 | WP04-09 确立 v2 Version 与 I03 的当前用途门，WP14-03 联验真实 QTN decoder。 |
| GAC44 | WP04-09 完成用途协议；WP14-03 验真实消费者、准确档和独立批准。 |
| GAC45 | WP04-09 交付准确结构披露；WP14-03 验报价渲染、文件和必要文档门。 |
| GAC46 | CALC2 保留历史 Run，WP14-03/09 核实际旧报价及订单原件与存量切换。 |
| GAC47 | WP04-09 实现新 I03/旧 I05 在实际目标中共同提交。 |
| GAC48 | 计算与报价准备度独立；实际冻结、验证未通过和消费资格组合交 WP14-03。 |
| GAC49 | Run 只写估算 Owner 表和原命令，WP14-03 核真实 Quote、H07 及订单技术门。 |
| GAC51 | 复用 AC015–017、AC030–036 的定点、币种政策、零价说明、逐档金额和量纲证据。 |
| GAC52 | CALC2 提供 PER_OUTPUT、PER_LOT 和纸材 DIMENSIONAL 三种已接受方式；WP14-03 联验本版可用性；超出本版的工艺定义无已登记责任卡。 |
| R02-D | 纸材档探针验证 F 绑定移到 B 后拒绝；价格政策撤销探针验证实质 Guard 失效零新增 Run。WP04-09 重核封存同体。 |

## ERP-PRICE-01

| 原编号 | 本卡证据或接续去向 |
| --- | --- |
| AC-P15 | CALC2 通过 `ResolveEstimates` 使用已发布 Estimate 来源，旧 Standard 入口回归随受影响组验证。 |
| AC-P19 | 原 PRICE 版本携带同源适用政策、单位、币种及数量窗口；`GuardCalculationPrices` 用明文选择器和全部活动档重核，再核 v2 覆盖政策。 |
| AC-P21 | 整张覆盖按纸材完整构成和已保存材料身份重建；R02 反例另验纸层切换。 |
| AC-P22 | A10 从保存草稿重建完整客户、产品准确引用、构成和数量档；不沿用失效选择器。 |
| AC-P23 | CALC2 需真实币种／单位角色；旧表原值无角色和政策时不参与。明确费率假设在服务与纸层档探针实际消费。 |
| AC-P24 | `price_policy_change_blocks_new_run_and_commit_loss_uses_same_key` 用独立连接核真实 PRICE 身份锁地址，一直持到实际提交；Run 保存政策及价格控制参加证据。 |
| AC-P25 | 新运行需要真实 Guard，价格覆盖撤销阻新运行，原键恢复仍披露原受权结果；真实跨域及断连组合交 WP14-08。 |
| AC-P27 | 上述探针证明后续价格政策撤销不改既存 Run；Version 及消费者正式决定由 WP04-09、WP14-03 接续。 |
