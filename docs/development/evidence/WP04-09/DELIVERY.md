# WP04-09 估算封存、版本控制和实际采用

## 范围和授权边界

派工由本机主总控在 DEV-2 完成，分支 `codex/wp04-09`。初次开工基线 `origin/main@7a0aa37057d2a467075159fb6384085a7c79bef1`。直接前置 WP02-10、WP02-13、WP04-08 与递归前置共 47 项均为 DONE，另核 WP02-13b 已完成。开工时无同名远端分支或打开的 PR。互斥资源是 Main 估算 Owner、EstimateCalcService、EstimateCalcView 和 EstimateCalcController，未触及保留的 Program.cs 或 OA。没有跨主机操作、发布、真实库变更或台账写入。

按[原卡](../../task-plans/WP04.md#wp04-09)、[原验收交接](../WP04-08/AC-CROSSWALK.md)和[估算主文](../../../design-handbook/modules/ERP-EST-01.md)执行。本地证据根为 `D:/CP6-test-artifacts/WP04-09/exec-20261216T014836Z`。入口判定已写入 `entry.txt`。

基础 EST 主文 `f7d7141b4ceffa15` 第 435、573–579、676–678 行允许产品业务参考与报价依据分别采用。实际产品参考以已绑定的产品主档准确身份、当前读写权和原参考头为依据。每次显式确认形成独立产品参考修订，同一原生事务中保存被引用估算、用途、原决定与回执。撤回只停止新采用。纠正以同产品真实后继及旧回执为凭据，保留原引用及时间。

[报价主文](../../../design-handbook/modules/ERP-QTN-01.md)确认 v1.0.3 R2 的 D-QTN01–14 仍生效。原件 `45ac9a34dec6e8e4` 第 76、318、615–617 行要求 QUOTE_BASIS 与完整 QuoteVersion 同事务。依 [WP04-08 交接](../WP04-08/AC-CROSSWALK.md) 的 AC058、061、064 和 GAC43、44，本卡交付准确 EstimateBasis 读取、受保护的 v2 原文与披露，以及 PRODUCT_REFERENCE 实际消费事务。没有在旧 QuotationService 的草稿、预览、确认或保存路径中补写 QUOTE_BASIS。正式报价审批、Q13 及报价后继归 WP04-10，真实报价组合归 WP14-03。该区分也适用于下表的任务级证据，两个目标仍开放。

## 原卡范围与验收

| 条目 | 代码与验证入口 |
| --- | --- |
| 封存预览、确认与原回执 | EstimateVersionOwnerV2 的 A12 核准当前 Run，固定 Actor、模型、假设、披露和来源向量。A13 在最终门内核十分钟有效期、Main Claim、当前源、草稿及版本前驱。EstimateVersionReadsV2 处理跨入口原键和复查。 |
| 业务唯一性、控制与原历史 | EstimateVersionStoreV2 只追加版本、绑定反查、控制历史与最小事件。业务摘要含 Run、模型、说明、假设及披露。当前版本撤回后仍可成为下一版本的父版本。 |
| 真实采用与历史纠正 | ProductEstimateReferenceV2 通过 Product query、当前 edit 和真实对象范围进入外层操作，EstimateUseParticipantV2 持有准确来源和控制至提交。I05 把更正事实与旧引用关联，保留旧回执。 |
| 独立 FSC 事实 | EstimateFactGuardV2 使用原生事务、FSC issue、EST 读权、格式字段、准确版本、控制及最新来源，拒绝误用用途。FSC 只接收 EST 侧结果。关系证明和正式签发另有后继。 |
| 同业务封存换键 | HTTP 与 plan_expiry 探针核 NO_CHANGE 仍指原版本，撤回不被重开。 |
| 外层回滚 | product_adoption 探针在末端写入注入失败、序列化冲突以及新 I03 后旧 I05 失败，按表计数核对。 |
| 禁止推导许可 | 记录商业成本依据，保持报价 OWNER_REQUIRED、价格未批准，工程独立。产品主表、订单与生产事实不写。 |
| FSC 不扩域 | fsc_current 探针检查错误用途、控制、摘要、字段、租户、动作授权与零 Usage。 |

## 共用文件与兼容性

| 文件 | 修改理由 |
| --- | --- |
| EstimateDraftOwnerV2.cs | 复制和复制来源披露采用本地准确封存原件，保留外部原件适配。与封存共用原命令互斥域。 |
| EstimateCalculationOwnerV2.cs、EstimateSheetPriceOwnerV2.cs | CALC2、原纸板价命令核跨入口复用冲突，A19 在既有分流之后恢复版本回执。 |
| SheetPricePublicationV1.Estimate.cs | 仅对完整草稿路径保留已过读门的版本、计划和控制前置失败，旧入口继续原有隐藏规则。 |
| EstimateCalcController.cs、EstimateDraftPermissionRoutesTests.cs | 五个 v2 路由沿用已注册的 Owner 和原异常映射。按动词和完整模板登记，原 api/estimate-calcs 与原 DTO 未改。 |
| EstimateCalculationPanel.vue | 在原计算路径挂载 EstimateVersionPanel。原草稿和计算操作继续走相同 URL。 |
| ProductEstimateReferenceV2.cs、EstimateUseContractV2.cs、EstimateUseParticipantV2.cs | 消费侧扩展用于准确产品身份、参考修订、原键恢复、Usage 和旧关系更正，不调整其他 Owner 既有表结构。 |
| EstimateFactGuardV2.cs | 额外的 ERP 消费侧只读路径，将完整 EST v2 投影为 QTN 准确原字段。FSC 独立复核自己的动作和字段集合。 |
| IdentityDirectoryCoreCatalogV1.json | 生成器只增加 20261216020000_EstimateVersionV2。既有 764 个函数、2481 个触发器与身份依赖完全相同，见 catalog-compare.txt。 |

## 原 AC 和补充场景逐项去向

[前卡证据](../WP04-08/DELIVERY.md)在下表按编号复用。复用涉及的计算算法、草稿前置和历史业务证明保留原边界。真实组合、外部采用和环境切换未在本卡执行。

| 原编号 | 本卡落点、复用或明确后继 |
| --- | --- |
| AC004 | WP04-08 的空草稿、材料缺项与零 Run 探针。A12 仅接受已成功的准确 Run。 |
| AC015 | WP04-08 的空草稿、材料缺项与零 Run 探针。A12 仅接受已成功的准确 Run。 |
| AC016 | WP04-08 逐行角色与单币种精度。财务 FX 联验归 WP14-06。 |
| AC017 | WP04-08 逐行角色与单币种精度。财务 FX 联验归 WP14-06。 |
| AC020 | WP04-08 纸材双档与服务舍偶、容量、零价和负毛利，保留 Run 原值。 |
| AC021 | WP04-08 纸材双档与服务舍偶、容量、零价和负毛利，保留 Run 原值。 |
| AC024 | WP04-08 的空草稿、材料缺项与零 Run 探针。A12 仅接受已成功的准确 Run。 |
| AC027 | WP04-08 的空草稿、材料缺项与零 Run 探针。A12 仅接受已成功的准确 Run。 |
| AC028 | WP04-08 服务费率。采购专业源联验归 WP14-03。 |
| AC030 | WP04-08 纸材双档与服务舍偶、容量、零价和负毛利，保留 Run 原值。 |
| AC031 | WP04-08 纸材双档与服务舍偶、容量、零价和负毛利，保留 Run 原值。 |
| AC032 | WP04-08 纸材双档与服务舍偶、容量、零价和负毛利，保留 Run 原值。 |
| AC033 | WP04-08 纸材双档与服务舍偶、容量、零价和负毛利，保留 Run 原值。 |
| AC034 | WP04-08 纸材双档与服务舍偶、容量、零价和负毛利，保留 Run 原值。 |
| AC035 | 本卡 HTTP 封存 COST_ONLY，QTN 投影按档保留无提议价的 null，复用 WP04-08 的逐档算法。 |
| AC036 | 本卡 HTTP 封存 COST_ONLY，QTN 投影按档保留无提议价的 null，复用 WP04-08 的逐档算法。 |
| AC037 | WP04-08 保存草稿强标签与完整输入。封存另测错根标签与改稿。 |
| AC038 | WP04-08 保存草稿强标签与完整输入。封存另测错根标签与改稿。 |
| AC039 | A13 与采用重跑 CALC2 来源保护。价格覆盖撤销、工程源变化沿用 WP04-08 及本卡价格探针。 |
| AC040 | WP04-08 以准确日期和身份选价。跨域合法旧版归 WP14-03。 |
| AC041 | 未接真实参加者时拒绝。真实 Main 原件和外部失联归 WP14-02、WP14-08。 |
| AC042 | WP04-08 计算回包丢失，本卡封存用相同原键恢复。 |
| AC049 | 改稿后 A13 拒绝旧 Run，旧版本原文保持。 |
| AC050 | 计划绑定租户、Actor、准确模型与来源向量，10 分钟到期边界拒绝。 |
| AC051 | 封存写 Version、Control、绑定索引、事件及 WP02 审计原回执，同事务一次完成。 |
| AC052 | 封存与采用均比较完整排序假设，缺失或额外字段不能替代确认。 |
| AC053 | 封存同业务换键回原版本 NO_CHANGE。撤回后重复不恢复控制。 |
| AC054 | 读历史使用精确修订，披露 draftChanged，未核当前来源标 UNKNOWN。外部通知归 WP14-08。 |
| AC056 | 已撤回版本拒绝新 I03，已采用原件仍可恢复。 |
| AC057 | 每次前向采用重新持有授权、准确来源与控制，旧上下文不构成许可。 |
| AC058 | 真实 Product 参考修订与新 I03 同事务。报价 Q13 由 WP04-10 实现、WP14-03 联验。 |
| AC059 | 末端日志注入回滚，产品修订、Usage 与回执均无残留。 |
| AC060 | 产品原键同体回原引用，异义冲突。 |
| AC061 | 本卡验证真实后继与新采用。既有 Quote 的真实修订归 WP04-10、WP14-03。 |
| AC062 | 撤回后允许有权的 Product 纠正历史，不重走前向 USABLE。 |
| AC063 | 错引用、错原摘要、错消费者拒绝，已写新采用同时回滚。 |
| AC064 | 产品替换提交新 I03 和旧 I05，任一步失败保留原记录。正式报价联验归 WP14-03。 |
| AC097 | WP04-08 缺原 Claim 的计算拒绝。真实 Main 组合归 WP14-02。 |
| AC098 | 本卡 A13 独立核对精确 Claim，真实跨域受理归 WP14-02。 |
| AC099 | 两版的 Control2 在 Outbox 分别存在，版本号参与业务唯一域。 |
| AC100 | 本卡写入准确事件。消费者缺前驱、乱序恢复归 WP14-08。 |
| AC107 | 保持计算、工程、报价三个状态独立。I06 真报价及失联归 WP14-03、WP14-08。 |
| AC109 | WP04-08 真实单位闭包和准确 RATE、FACTOR。本卡沿用计算入口。 |
| GAC03 | WP04-08 一般材料、准确量纲、输出单位依赖。真实组合归 WP14-03。 |
| GAC04 | WP04-08 一般材料、准确量纲、输出单位依赖。真实组合归 WP14-03。 |
| GAC05 | WP04-08 一般材料、准确量纲、输出单位依赖。真实组合归 WP14-03。 |
| GAC17 | WP04-08 固定费用、整档与毛用量原件。复杂批次和真实用量联验归 WP14-03。 |
| GAC18 | WP04-08 固定费用、整档与毛用量原件。复杂批次和真实用量联验归 WP14-03。 |
| GAC19 | WP04-08 固定费用、整档与毛用量原件。复杂批次和真实用量联验归 WP14-03。 |
| GAC20 | WP04-08 固定费用、整档与毛用量原件。复杂批次和真实用量联验归 WP14-03。 |
| GAC21 | WP04-08 排除项、无材料原因和空成本拒绝，本卡复用 Run 已保存证据。 |
| GAC22 | WP04-08 排除项、无材料原因和空成本拒绝，本卡复用 Run 已保存证据。 |
| GAC23 | WP04-08 排除项、无材料原因和空成本拒绝，本卡复用 Run 已保存证据。 |
| GAC24 | WP04-08 排除项、无材料原因和空成本拒绝，本卡复用 Run 已保存证据。 |
| GAC25 | WP04-08 纸模型互斥、双档金额和辅料 tuple。真实胶料归 WP14-03。 |
| GAC26 | WP04-08 纸模型互斥、双档金额和辅料 tuple。真实胶料归 WP14-03。 |
| GAC27 | WP04-08 纸模型互斥、双档金额和辅料 tuple。真实胶料归 WP14-03。 |
| GAC28 | WP04-08 纸模型互斥、双档金额和辅料 tuple。真实胶料归 WP14-03。 |
| GAC31 | WP04-08 原价源、用量和 BOM 后继探针。外部断连归 WP14-08。 |
| GAC34 | WP04-08 计算回包丢失，本卡封存用相同原键恢复。 |
| GAC38 | A13 缺结构确认拒绝，A12 从服务端 Run 重建准确披露。 |
| GAC40 | 本卡 A13 独立核对精确 Claim，真实跨域受理归 WP14-02。 |
| GAC43 | 本卡核 v2 模型、公式、闭包、结构披露。无 Q13 接入不写 QUOTE_BASIS。正式接入归 WP04-10、WP14-03。 |
| GAC44 | 本卡逐档读取 EstimateBasis，保留成本和空价。正式审批及真实报价采用归 WP04-10、WP14-03。 |
| GAC45 | 本卡只交付结构披露。真实报价文档支持与模板门归 WP14-03。 |
| GAC46 | 原报价与订单历史保真及切换归 WP14-03、WP14-09。 |
| GAC47 | 产品替换提交新 I03 和旧 I05，任一步失败保留原记录。正式报价联验归 WP14-03。 |
| GAC48 | 封存及参考不批准报价、工程或制造，无订单及 BOM 写入。真实工程、H07 组合归 WP14-03。 |
| GAC49 | 封存及参考不批准报价、工程或制造，无订单及 BOM 写入。真实工程、H07 组合归 WP14-03。 |
| GAC51 | WP04-08 以整数比例计算，保留币种精度、逐档金额和零价证据。 |
| GAC52 | WP04-08 三种已接受计量模型。真实组合归 WP14-03，超出合同的工艺能力无责任卡。 |
| R02-D | A13 和采用复用 GuardCalculationSources 明文重建材料覆盖，旧版本不重算。 |
| AC-P15 | WP04-08 已发布价格与准确选择器，本卡复用来源门。 |
| AC-P19 | WP04-08 已发布价格与准确选择器，本卡复用来源门。 |
| AC-P21 | WP04-08 整张材料身份、构成和真实单位角色。旧列不能代替当前证明。 |
| AC-P22 | WP04-08 整张材料身份、构成和真实单位角色。旧列不能代替当前证明。 |
| AC-P23 | WP04-08 整张材料身份、构成和真实单位角色。旧列不能代替当前证明。 |
| AC-P24 | WP04-08 真实覆盖政策和价格锁，本卡每次封存、前向采用重新取得。 |
| AC-P25 | 覆盖撤销禁止新动作，真实断连与撤权联验归 WP14-08。 |
| AC-P27 | 本卡版本保真与 Product 真实参考决定。正式报价和最终价格归 WP04-10、WP14-03。 |

### 其余原条的台账责任

| 责任卡 | 原编号 |
| --- | --- |
| WP14-02 | AC074、AC093、AC095、AC096、GAC40 |
| WP14-03 | AC001、AC002、AC003、AC005、AC006、AC007、AC008、AC009、AC010、AC011、AC012、AC013、AC014、AC018、AC019、AC022、AC023、AC025、AC026、AC029、AC055、AC071、AC072、AC075、AC076、AC077、AC078、AC079、AC080、AC089、AC091、AC092、AC094、AC108、AC110、GAC01、GAC02、GAC06、GAC07、GAC08、GAC09、GAC10、GAC11、GAC12、GAC13、GAC14、GAC15、GAC16、GAC29、GAC30、GAC39、R01-A、R01-B、R01-C、R02-A、R02-B、R02-C、R02-E |
| WP14-08 | AC043、AC044、AC045、AC046、AC047、AC048、AC065、AC066、AC067、AC068、AC069、AC070、AC090、AC101、AC102、AC103、AC104、AC105、AC106、GAC32、GAC33、GAC35、GAC36、GAC37 |
| WP14-09 | AC073、AC081、AC082、AC083、AC084、AC085、AC086、AC087、AC088、GAC41、GAC42、GAC50 |

GAC40 的 A13 门和真实 Main 联验分开记录。WP14-06 与 WP14-02 共享部分外部组合责任。162 条原 AC、8 条 R01/R02 补充断言和下列 11 项 runtime_case_ids 分开统计。

| 修订编号 | 本地边界与接续 |
| --- | --- |
| AC-W5-COM-04-R | WP04-09 核 A12 十分钟准备期和到期拒绝。完整派生夹具与 QTN 策略组合未跑，WP04-10、WP14-03。 |
| COM-OWNER-LOCK-ORDER-POS | 台账已 PASS。沿用 IAM、外部来源、EST 根和消费头的顺序。 |
| COM-OWNER-LOCK-ORDER-NEG | 台账已 PASS。未证来源不动态补锁。 |
| COM-EST-PRICE-COVERAGE-V2-POS | A13 重新核准确整张覆盖，沿用 WP04-08 的来源明文判定。 |
| COM-EST-PRICE-COVERAGE-V2-NEG | 退役覆盖禁止封存，历史版本仍可读。 |
| COM-FSC-FACT-GUARD-EXTENSION-POS | 仅 EST_FACT_READ 的准确头与字段门。本卡不签发 FSC，QTN 侧归 WP04-10、双门组合归 WP04-25。 |
| COM-FSC-FACT-GUARD-EXTENSION-NEG | FSC 误用途、缺字段、错控制及撤销动作拒绝。完整双门拒绝归 WP04-25。 |
| COM-EST-QTN-V2-DECODER-POS | QTN 投影取封存准确档及披露，未执行 Q13。WP04-10 与 WP14-03 验实际报价。 |
| COM-EST-QTN-V2-DECODER-NEG | 本卡核 v2 限定、假设、披露摘要和用途。真实报价及旧 decoder 组合归 WP04-10、WP14-03。 |
| COM-PRICE-EST-UNIT-SCALE-POS | WP04-06 及 WP04-08 的真实单位精度，复跑 WP0406 与 CALC2。 |
| COM-PRICE-EST-UNIT-SCALE-NEG | 复跑 WP0406_price_accepts_exact_owner_scale_13。更高精度不得降格充当准确输入。 |

## 剩余出口与依赖边

| WP04-09 的直接后继 | 原计划中的采用责任 |
| --- | --- |
| WP04-10 | 正式 QuoteVersion、准确 EST 来源、确认和独立审批，Q13 在版本事务中接 I03，真实纠正才 I05。完成 QTN_RELATION_FACT。 |
| WP04-24 | 固定 PA100、RA040 和模板的来源、格式版本、字段路径及证书声明。 |
| WP04-25 | 精确明细关系和快照，FSC 最终事务双守卫、签发、下载和纠正。 |
| WP14-02 | 真实 CRM 交接、Main 原受理、映射和 Claim。 |
| WP14-03 | 估算、正式报价、实际工程用量和工作簿的跨域检验，以及订单真实链路。 |
| WP14-06 | 专业费率、真实财务义务和准确金额上下文。 |
| WP14-08 | 通知消费、乱序缺前驱、断连、未知及跨域撤权。 |
| WP14-09 | 存量及历史采用、旧入口的写者切换和兼容回退演练，真实切换另行授权。 |

## 回执与页面状态盘点

| 入口 | 匹配依据 | 缺字段处理 |
| --- | --- | --- |
| 封存预览 | 当前身份、请求序号、根、Run、模型、来源假设、结构披露 | 计划或披露、摘要、日期、必需数组缺失时不显示确认 |
| 封存和 A19 | identityStamp、原键、原正文、草稿强标签、Run、计划与披露摘要、版本及控制。A19 另核含理由和全部假设的完整请求指纹 | 双侧 Object.hasOwn、非空和正安全整数检查。缺指纹、错键、原正文破损或回执不完整均不接受，同键且指纹明确不同则拒绝 |
| 撤回和 A19 | 根、准确版本号和摘要、ETag、预期控制修订、当前操作。A19 另核含理由和目标版本的完整请求指纹 | 同上。旧控制标签被明确拒绝后清空列表，归档失败时保留内存拒绝和重试归档入口 |
| 列表 | 当前请求、根、各版本和强标签 | 非完整列表不提供撤回操作 |

确认前不分配命令键。改稿、取消、预览说明变化、切换修订或 Run、选择撤回、重读列表和切换身份均经 `resetDraft` 或 `reset` 作废旧预览与请求序号。卸载时断开原面板观察，未知命令保留在原槽位。回执核实、明确输入拒绝、显式放弃回滚或重新发起异体请求均经 `replace` 核对原记录并使旧键失效。换身份时清除旧身份记录。R2 的 `archiveRejection` 与 `replace` 共用 `exchangeVersion` 复核槽位，归档不产生业务写入。详见文末 R2。

## 初次交付验证记录

### 验证命令与证据

所有后端构建和测试在仓根使用证据根中的 run.py。包装脚本指定 DOTNET_ROOT、PostgreSQL 18 隔离目录、55471 端口、55475–55479 的 HTTP 池和单一 Release 编译目录。每步独立执行 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP04-09-<步骤> ...`，先按过滤器列出用例，再用同一过滤器执行。证据根的 commands.txt 和各步骤的 args.json 保留实际参数，index.tsv 记录逐份 TRX 及哈希。正式分组在 final-plan.json。按影响覆盖封存、前置草稿与计算、价格和产品身份、相关迁移、Core 目录、权限反射和种子。未运行全量或远端 Actions。

- 构建使用 `dotnet build CP6.Tests/CP6.Tests.csproj -c Release -m:1 --artifacts-path <work>/backend --disable-build-servers -p:NuGetAudit=false -p:UseSharedCompilation=false`。首轮包装将 -m:1 拆分，未编译。改用逐参数传递后 red-base 通过。dev1 出现 Json 命名空间冲突，明确指定 CommercialCanonicalV1.Json 后重编。浏览器用例通过仓外 Browser.targets 在测试项目中追加，业务程序集未替换。dev5 含全部后端产品修订，保留构建警告，零错误。dev6 只重编测试，去掉仓外浏览器夹具。与 dev5 比对，本仓仅变化 EstimateFactGuardPostgreSqlTests.cs 一份测试文件，业务程序集不变。
- 后端 `dotnet test CP6.Tests/CP6.Tests.csproj -c Release --no-build --filter <分组> --results-directory <证据根>/trx --logger "trx;LogFileName=<组名>.trx"`。复用上述构建参数。生成器仅在 generate-v1 指定 CP6_CORE_REVIEW_OUTPUT。
- Web 用 node 运行 vitest list 和 run，限定 EstimateDraftSourceDetails、EstimateCalculationPanel 和 EstimateVersionPanel 三份 spec，maxWorkers=1。新版本入口 3 条原始失败转绿，补充同缺字段、确认回滚后修改、控制过期和真实 eTag 案例。最终 14/14，见 web-final-candidate.test.log。重任务锁内 `node node_modules/vue-tsc/bin/vue-tsc.js --build --force` 与 `node node_modules/vite/bin/vite.js build --outDir <work>/dist` 均退出 0。Vite 有大块提示。
- 浏览器运行 gstack Chromium，真实 EstimateDraftSourceDetails、计算与封存子组件，通过仓外夹具提供测试身份和转接层，所有业务请求由隔离 Main HTTP 处理。未验整站登录或生产环境。browser1 因夹具虚拟模块路径错误停止。browser2 首次返回 eTag 时页面缺计算入口，见 qa-first.txt。修复 estimateCalculationRecovery.ts 统一标签读取，EstimateDraftSourceDetails.vue 与 EstimateCalculationPanel.vue 均保留旧 etag 支持，冲突拒绝。浏览器重新加载后验证 1、3 两档成本、未勾选禁封、已封存、同业务无变更和撤回后历史，10 次 HTTP 200，数据库只有两条控制历史。见 steps.log、qa-preview.png、qa-seal-result.txt、qa-nochange.txt、qa-withdrawn.png。浏览器使用 dev4 的 HTTP 程序，之后后端只修改产品原引用 UUID 规范化和 FSC 测试计数，与该页面调用无交集。

### 对抗探针与红转绿

| 探针 | 故障或边界 | 裁决依据 |
| --- | --- | --- |
| http_acknowledgements | 基线 404，首轮出现 503 | 共享摘要工具对 members 采用订单分配排序。改为 sourceMembers 后确认、跨根强标签、重复封存、撤回和失权同体通过。 |
| forward_preserves_originals | 基线无 seal_plans | 新增 8 张表，核对直接角色 ACL、撤组失权和旧原件摘要，禁止 UPDATE、DELETE、TRUNCATE。 |
| plan_expiry | 到期、回包丢失、撤回父版 | 确认数据库已提交后抛出模拟异常，原键恢复，两个版本的控制事件互不覆盖。 |
| missing_main_claim、retired_price | 匹配 Run 缺 Claim 或真实整张价格覆盖撤销 | 隔离拦截器只模拟 Claim 未命中，价格取真实 Owner。拒绝新封存，旧数值保留。 |
| product_adoption | 末端 23514、40001、错误引用、大小写与真实纠正 | 共同事务计数、精确原键回放，probes4 暴露文本比较，改为同一 Guid 规范入口。 |
| fsc_current | 自写、保存点、越域、撤权、丢失披露 | probes4 使用临时计数器时发生自写拒绝。改用语句内事务局部设置统计穿过去重条件的实际锁，保存点回滚后清零并重新获取。probes5 已过自写与锁检查，随后重开菜单变更了授权代次，旧请求先于撤回检查被拒。补上旧授权失效断言，再以新授权独立测量控制变更。 |

### TRX 逐组实测

| 路径 | 总数 | 通过 | 失败 | 未执行 | SHA-256 |
| --- | ---: | ---: | ---: | ---: | --- |
| `trx/red-api.trx` | 1 | 0 | 1 | 0 | `861c252a335091380dfdc8350c5c3d2f8298402c343cc1f39b4838d9647c8f50` |
| `trx/red-migration.trx` | 1 | 0 | 1 | 0 | `f020052e6d27a559a8e67e2969174084c34e7d75d9d29ce0ed4ce93d2a6f705e` |
| `trx/generate-v1.trx` | 1 | 1 | 0 | 0 | `327b8f8ff55e02806e7fe776d71765040a363bdca6cb84129426ef9592c2355e` |
| `trx/probes.trx` | 8 | 2 | 6 | 0 | `834456beb0c0773c6f9c68a27a591a67af3dffe12792fd328d874379aedc63e2` |
| `trx/probes4.trx` | 8 | 6 | 2 | 0 | `dcf5c18348fbb2bbb9deead62035c63444f72fe1a462eb91d1b7b61c421204a1` |
| `trx/browser1.trx` | 1 | 0 | 1 | 0 | `88a3b4028c0ad3336cd2b8315b9052813807903321142c1190942e17912abae2` |
| `trx/browser2.trx` | 1 | 1 | 0 | 0 | `fb1dbc161d28342e45c221d591a539c958b9406a88c287439096158399e16927` |
| `trx/probes5.trx` | 2 | 1 | 1 | 0 | `40e4d3f67b3b511383a84f6cad5638c358540107043ad3a5c40fcb7b9353137c` |
| `trx/final-permission.trx` | 150 | 150 | 0 | 0 | `ccc487b9775e62a63180f1a1a4c54c452ed7e3be389554dff16da23ce3844bc6` |
| `trx/final-core.trx` | 5 | 5 | 0 | 0 | `dca965f072ce76d3144a677e9da43e18b7870bdbea6f0715ad31d61cd5f5331e` |
| `trx/final-migration.trx` | 5 | 5 | 0 | 0 | `08f8aae7648d299f6f3971ba3fa965bc79276505b3662e356f77902797779c1f` |
| `trx/probes6.trx` | 1 | 1 | 0 | 0 | `ef702733478db20d8be5586e397ad2e85b705058aaafd14e089be8e3dab1aa31` |
| `trx/final-owner.trx` | 43 | 43 | 0 | 0 | `d8e5b1cd7b32309800cd5aa215ea60ca301531c9e8c102117c667183b6c519ad` |

最终后端四组 203/203。权限反射和种子 150、Core 5、迁移 5、估算与产品身份 43，失败 0、未执行 0。另有真实浏览器联验 1/1 及前端 14/14。初始红态、生成器和定向复测独立列示，不重复计入最终后端四组。最终组使用本地产品提交 da9c556dba7983c288029583a6655d6258504d2a 的代码和测试，结果追加仅变动本报告。最后核对 origin/main@8420fb08828663a6928276842e0d46b16134755d 的 25 个上游路径，和本卡 29 个路径无交集。

### 浏览器和前端原件

| 相对证据路径 | SHA-256 |
| --- | --- |
| `qa-preview.png` | `e138c401ce6fcc46bc127432c19893db192d2d0a16465454c61bfa2387c226f5` |
| `qa-withdrawn.png` | `9c3e27c58f34f43ebdee8bd3815dbe712b83fd4264303ba5863c2c9966b5e8ea` |
| `steps.log` | `a4105bc15f892fbd380246bef809247c99f538ac414439ca08b8ff3fd41caa97` |
| `web-final-candidate.test.log` | `04b3f6b60225ba5df9c9257ae59ba17d2abec3c738e849209986e7d94bc311f0` |
| `final-web-types.log` | `a9148fd511751d34fd5888db5acd66f1e822939869332bdff7af6f5794c92a0f` |
| `final-web-vite.log` | `2f5e3206a0da1ebb2c52ab38d27382bffa1102ae458a3419d5e8d6983643127d` |
| `catalog-compare.txt` | `27196631c140b313584becae93ea1a3a24fd47c69dec9342ce7d48584abc9312` |

### 分支与集成

候选只在本地任务分支提交。轨迹见仓外 RECEIPT.md 和 workflows.json。未推送、未发起 PR、未合并、未运行远端工作流，未执行 finish。交付复核及正式采用由总控按双机分工接续。

## R1 写入恢复和复核证据

初交付 `c116d584ea7d26e8d7df4f47f86243efeef23b9e` 收到两个前端阻断项。取回主线 `ca054cca224d07c97408758a4d20a6a8ac92b6b0` 后执行 `merge --no-ff`，得到 `be204a2cc0d10e0e062cfd48e38199e84f5b0679`。无冲突，当时目录不含 `20261216035500_SupplyCutV1`。R1 仅改版本面板、恢复函数、三份后端测试、本组件测试及本报告。后端产品、迁移、目录、OA 与共享夹具没有 R1 改动。

### 原命令的发送与恢复

| 场景 | 裁决和操作入口 | 缺字段处理 |
| --- | --- | --- |
| 首次封存、撤回或已准重试 | `write` 冻结正文并计算 SHA-256，复核当前序号、身份和编辑权。先在 sessionStorage 同步写入同身份、同根、原键、操作、正文、强标签、摘要、毫秒时间和 UNKNOWN，再调用 POST。 | 记录不完整、重试正文摘要不一致、持久化失败或原槽已变化时不发送。 |
| 同身份重开或查询未命中 | UNKNOWN 只呈现 A19 查询。旧 POST 迟到成功在重挂面板触发重新查询，匹配后显示原件并清记录。换身份、换根或已被替换的记录不能接收旧结果。 | 旧格式缺阶段或元数据只准查询。404、断连、异类回执或未识别的 409 保留 UNKNOWN。 |
| 确认回滚 | 原 POST 返回 TECHNICAL_RETRY，或在本页原请求已结束后，查询给出同键、同根、同操作、同标签、同摘要的明确无效果证明，才转入 ROLLED_BACK。可同键同体重试，或显式放弃后改稿。 | 缺少积极证明、`noEffectProven` 不为 true 或仅有 IN_FLIGHT 均不放行。查询自身失败不代表原写已回滚。 |
| 暂时拒绝和确定异体 | LOCK_BUSY 等暂时拒绝保留原命令，只准同键同体重试。写端 409 KEY_REUSED_WITH_DIFFERENT_INTENT 归档为 REJECTED，刷新后仍不可重试或查询，用户显式重新发起并再确认才换键。 | 无明确写端码不按异体或锁冲突处理。旧强标签等明确输入拒绝提示重新读取。 |

`EstimateCalculationOwnerV2.cs:101–111` 的实际 A19 只返回可读的已提交原件或同体 404。`ERP-EST-01.md:316` 禁止把“暂未观察到”推导为无效果。带 `ROLLED_BACK` 或 `NOT_COMMITTED` 的肯定查询结果仅在组件测试中构造，当前服务未发出。实际 `TECHNICAL_RETRY` 来自写端。`EstimateVersionReadsV2.cs:24–35` 已有独立异体码，由 `EstimateVersionPostgreSqlTests.cs:90,129` 验证 HTTP 状态和正文。本次没有新增 A19 响应或放宽读门。

### 探针和运行边界

- `EstimateVersionPanel.spec.ts:113–159` 分别挂起封存和撤回，卸载后重挂，404 保留，迟到成功查回，原写计数不变。两操作均核发送前的摘要与请求头，伪证明不放行，明确证明后原键、正文和强标签逐项相等。`:160–273` 覆盖旧查询迟到、旧格式、篡改正文、卸载空档、换身份、存储失败、异体、暂拒和未知。`:274–366` 保留确认、编辑、切根及旧 ETag 场景。
- `EstimateVersionTransactionsPostgreSqlTests.cs:21–67` 在同一事务的保存点写入第二份日志，未释放、回滚到保存点、重写并释放三个时点均断言公开查回拒绝嵌套事务，第二连接只看见先前提交的原件。外层回滚后两连接查回均为 404。同连接底层 Read 依次可见、不可见、可见。`MainOwnerOperationJournalV1.cs:36–44` 只过滤当前顶层事务号，不能独自证明同连接排除了子事务行。公开入口依赖 `OperationsOwnerV1.cs:193–216` 的事务边界。
- `EstimateVersionTransactionsPostgreSqlTests.cs:158–185` 核 Main.Product 原消费者的 ID、版本、摘要和 Owner。缺字段、空、null、错误 Owner 等均拒绝并核对无新增采用。`EstimateFactGuardPostgreSqlTests.cs:45–71,96–107,118–130` 以真实根锁入口及事实守卫互换顺序，计数 1→1→1，保存点回滚为 0，逆序 1→1。关系、明细和 QTN 头仍是合成输入，结构反例仅证明 EST 一侧，正式关系真实性与双守卫仍见上表后继。
- Chrome 158.0.8127.109 在真实版本组件挂起 V1 撤回，重挂并查 A19 得 404，原 POST 放行后得到 200，再查 A19 为 200 且显示原件。V2 故意使用其封存键，写端 409，页面刷新仍为明确拒绝，显式重新发起后新键成功。含三个列表请求的实际状态序列为 200、404、200、200、200、409、200、200。控制历史 4 行，页面错误 0。测试身份、宿主和传输适配由仓外夹具提供，业务请求由隔离 Main HTTP 和 PostgreSQL 处理，未测整站登录。复现包为派工目录 `exec-r1-browser.zip`，摘要 `152442e6f7f003381f0461ebb5602b7726e7aa01df4005ccb274e3f3353c1d80`。

### R1 命令和计数

证据根为 `D:/CP6-test-artifacts/WP04-09/exec-r1-20261216T133106Z`。每个运行单独经过 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP04-09-R1-<步骤> <命令及参数>`。Web 工作目录为 `cp6.web`。后端在仓根执行，显式指定 DOTNET_ROOT。`*.args.json`、`final-plan.json`、各组 `partitions.json`、`logs`、`summary.json`、`trx-check.json` 与 `evidence.sha256` 保留参数、分组、复核和文件摘要。未执行全量回归或远端 Actions。

- `node node_modules/vitest/vitest.mjs run src/views/erp/estimate/EstimateVersionPanel.spec.ts --reporter=verbose` 在 `web-red` 为 8 失败、6 通过，`web-green` 为 14 通过。卸载空档专项 `web-gap-red` 为 1 失败、16 通过，修复并加两项竞态检查后 `web-gap-green` 为 19 通过。`web-final` 使用同一命令把路径换为 `src/views/erp/estimate/`，三份 spec 共 26/26。既有 EstimateDraftSourceDetails.spec.ts 仍有 el-button 组件解析警告。`node node_modules/vue-tsc/bin/vue-tsc.js --build --force` 首次 `tsc1` 出现 TS2339，细化旧记录和新元数据的类型收窄后 `tsc-final` 退出 0。
- `python -X utf8 eng/development/run-cp6-tests.py --output <证据根>/<步骤> --pg-bin "C:/Program Files/PostgreSQL/18/bin" --ports 55471-55479 --jobs 1 --configuration Release --filter "<表达式>"`。runner 禁用构建服务器与共享编译，每组先列后跑。`catalog` 单独运行 `FullyQualifiedName~Reviewed_catalog_matches_packaged_migrations|FullyQualifiedName~Identity_dependencies_match_the_reviewed_definitions`。`live1` 使用仓外 `Browser.targets`，过滤式见 `live1.args.json`，浏览器和修正后保存点探针各一项。
- 正式 `union` 与 `union2` 的表达式为下列四组各加圆括号，以 `|` 连接。初次 `union` 仅新增保存点探针失败，跨连接 A19 在授权根等待超时。改为外层事务中用独立读事务观测日志，事务外再执行公开查回。去掉浏览器夹具后 `union2` 重新构建，测试项目 237 个警告、CLI 1 个警告，均零错误。逐名含重复次数匹配初交付 43 项 Owner、5 项迁移、5 项 Core、150 项权限。原 203 项加 1 项保存点为 204/204，零跳过。指定目录两项已包含在 Core，单独运行另记，浏览器探针独立计算。

```text
owner = (FullyQualifiedName~.EstimateVersion_WP0409_|FullyQualifiedName~.EstimateDraft_WP0407_|FullyQualifiedName~.EstimateCalc2_WP0408_|FullyQualifiedName~.EstimateCalc2_R1_|FullyQualifiedName~.WP0406_|FullyQualifiedName~.Commercial_product_identity_)&FullyQualifiedName!~_browser_live&FullyQualifiedName!~_forward_
migration = FullyQualifiedName~.EstimateDraft_migration_|FullyQualifiedName~.WP0406_forward_migration|FullyQualifiedName~.EstimateCalc2_WP0408_forward_|FullyQualifiedName~.EstimateVersion_WP0409_forward_|FullyQualifiedName~.Commercial_product_identity_forward_migration
core = FullyQualifiedName~.IdentityDirectoryCoreCatalog
permission = FullyQualifiedName~PermissionAttributeTests|FullyQualifiedName~PermissionSeedTests|FullyQualifiedName~.PermissionSeedInterlockTests.|FullyQualifiedName~.EstimateDraftPermissionRoutesTests.
```

| TRX 相对路径 | 分区 | 通过 / 失败 / 跳过 | SHA-256 |
| --- | --- | --- | --- |
| `catalog/results/p001.trx` | IdentityDirectoryCoreCatalogPostgres | 2 / 0 / 0 | `cf44493f6e7d89c3c72680f3282e3446190dcabf348e0d093497ffed2f59c9f2` |
| `union/results/p001.trx` | other | 151 / 0 / 0 | `a0530ab49d9fc8d08e36e103fda168382facf43082e9f3c3f32ec67833800d94` |
| `union/results/p002.trx` | IdentityDirectoryCoreCatalogPostgres | 5 / 0 / 0 | `fcd84c3fc02e12a64a38e295f3e2720919df3658f5a5f40a734f06cbf87efa79` |
| `union/results/p003.trx` | TenantManagementPostgres | 4 / 0 / 0 | `08a96804f322d3de27366bd0530d1d0c4922b6c4b2061d762ad3f0e86d04fd03` |
| `union/results/p004.trx` | order-001 | 43 / 1 / 0 | `a3b5491a1827c2b875ee9edb652a9e3bfe78f759e773d7e6683f4887ce685cb1` |
| `live1/results/p001.trx` | order-001 | 2 / 0 / 0 | `ea2d85b6aab192ca36ea0bb77c72cba22bc6d67c836368d95f56bef94a8c2a74` |
| `union2/results/p001.trx` | other | 151 / 0 / 0 | `60ea3c9325b9a5d1da785c7c7ea5da2204cb3fd1156caf7ef7a7b51c198bff8c` |
| `union2/results/p002.trx` | IdentityDirectoryCoreCatalogPostgres | 5 / 0 / 0 | `679bba72eae92856e64fa843781eb5944ebcdd3965406e899b6f886e8e9a85fa` |
| `union2/results/p003.trx` | TenantManagementPostgres | 4 / 0 / 0 | `12e19b668541b1cb3c42c56e617b3492c6ad3c515a48d153567f7f5c4b6e520d` |
| `union2/results/p004.trx` | order-001 | 44 / 0 / 0 | `1bfd3708571179bec0385bd7240a7811d6c4549ee19fc60c133f292dc6e29202` |

## R2 异体原件与拒绝归档

本轮从 `98d772f40ae32b44d2bbfe2296dbc93fb4430621` 开始。先只增加测试，在该版产品代码上复现，再合入实际 `origin/main@405b5b81f9d7215dadcdd83dcf0ab09981f36fc8`。合并提交 `0847cddde3b97d60de2e284058ff09b622a85016`。候选 29 条路径与上游 78 条路径只在 Core 目录末尾相交。除该文件外已逐侧核对索引与各自原提交一致。

### 目录同步

- `20261216004000_SpaceSourceIdentitiesV1`、`20261216020000_EstimateVersionV2`、`20261216035500_SupplyCutV1` 按迁移时间排列。相对新主线只加本卡一项。没有修改迁移或表结构。
- 按 MAIN-HEALTH-05 R2 在 PostgreSQL 18 重放打包 Core 与 IdentityPriority，只在 generate 设置 CP6_CORE_REVIEW_OUTPUT。生成文件与手工合并及 Git 暂存字节完全相同，SHA-256 为 `32aca1db2cd47365cf3df4575554389608cd8dca299d1ff97b23f5e68a408019`。351 项迁移、764 个函数、2481 个触发器。身份依赖原件不变，SHA-256 为 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。旧口径整库摘要 `7fd50773d4f85c1440da2f110dd4f5462f260999f87406cb887b0f786f46d7f2`。关闭生成开关后目录与身份依赖专项 2/2 通过。

### A19 完整请求指纹

选用服务端返回可验证摘要。既有日志包含规范正文摘要和原命令目标，读门核实后可直接使用，无须在 GET 中传递业务理由、确认集或长正文。EstimateCalculationOwnerV2 的 RecoverEstimateCommandAsync 与旧服务方法走同一 DraftAccess。EstimateVersionReadsV2 复核本人、合同、已提交状态、当前及历史草稿、版本、Run、控制与回执，再从原输入取正文摘要。按原操作和原决定还原当时强标签，复用写端 VersionInput 与日志 Matches 校验完整字节和哈希。若原件不可信则拒绝签发摘要。EstimateCalcController 只在版本 GET 的外层增加 `versionIntentDigest`。原 data、receiptHash、ETag、草稿与计算响应以及原请求合同保持兼容。

1. 保留本地 JSON 原正文的 SHA-256，重试和查询时用于检测正文变动。完整指纹另按 CommercialCanonicalV1 计算，使用 UTF-8、域名后换行、按序号排序的属性名、原数组顺序、规范 UUID 和毫秒 UTC。封存的确认集、计划、修订、披露、理由及撤回的版本、控制修订、动作、理由均进入 `EST-VERSION-COMMAND-2`。
2. `EST-VERSION-RECOVERY-2` 覆盖 commandKey、operation、id、number、etag 和上一步的 hash。封存的 number 为 null，撤回取准确版本号。前端 verifyVersionQuery 先核正文完整性和回执原键，指纹一致后仍由 matchesVersionReceipt 核准业务字段。未附指纹的旧服务响应不能清掉 UNKNOWN。技术回滚的查询证明仍为组件模拟分支，当前真实 A19 不签发无效果证明。
3. 同页以查询发起时是否有原写在途为准。若有，查询不能结算命令或开放重试。写先到时，拒绝使旧查询的序号失效，成功由重挂者重新查证。整页刷新后没有原 Promise，仍须查到同键完整指纹。POST 明确异体或同键已提交指纹不同均进入 REJECTED。只允许用户显式重新发起并再次确认才生成新键。404 和不明结果维持 UNKNOWN，LOCK_BUSY 保持原键原体，明确 TECHNICAL_RETRY 允许原键重试。
4. 仅拒绝归档失败时按原槽及完整快照保留内存拒绝。同页再挂仍显示拒绝，旧查询即使返回也不能清槽。重试归档只替换原记录，若用户已换键则重新读取，无业务请求。此时整页刷新会丢失内存提示，持久化的 UNKNOWN 仍须按 A19 完整指纹核实。没有引入跨标签页互斥。

### 红态与对照

- 本轮证据根为 `D:/CP6-test-artifacts/WP04-09/exec-r2-20261216T220804Z`。旧树仅改变测试，见 tests-red.patch、all-tests-red.patch 和 tests-verify.patch。后两份字节一致。api-red 真实 PostgreSQL 和 HTTP 取得 200 原件但缺少完整请求指纹。web-red 的 7 个新增反例均失败，web-red2 补齐活动面板两条归档异常后为 9 失败、19 通过。原版封存和撤回均会先展示旧成功并清掉槽位。单次归档失败还可能造成活动面板只剩查询，或重挂观察者重复归档。
- web-green 的 EstimateVersionPanel.spec.ts 共 32/32。封存、撤回分别复验查询先到、只剩 UNKNOWN、缺指纹与错键、同体成功、连续重挂、正文变化、404、迟到成功和回滚重试。另验 POST 与 A19 归档失败、切换命令后重试归档、先拒绝后旧查询、卸载空档与身份切换。

### R2 命令、范围及浏览器

- 每次运行都经 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP04-09-R2-<步骤> <命令及参数>`。精确参数保留于 web.ps1、live.ps1、backend.ps1、discover.ps1、final-plan.json 和各组 args.json。等锁、退出码与提交后核验见本机 RECEIPT-R2.md。
- 在 cp6.web 执行 `node node_modules/vitest/vitest.mjs run src/views/erp/estimate/ --reporter=verbose`，web-final 三份规格共 39/39。红态和组件专项将路径换为 `src/views/erp/estimate/EstimateVersionPanel.spec.ts`。既有来源详情规格仍有 el-button 解析警告。`node node_modules/vue-tsc/bin/vue-tsc.js --build --force` 退出 0，证据为 tsc-final.exit 与重任务退出记录。
- 真实 Chrome 159.0.8154.59 挂载版本面板，以合成身份和传输适配器转发原请求到真实 Main HTTP 与隔离 PostgreSQL。封存和撤回各三组。V1 的 409 暂扣，重挂后先查到 200，仍显示待确认，放行 409 后拒绝。V2 暂扣 409 后整页刷新，A19 识别仅理由不同的旧回执，仍拒绝。两个场景再刷新后只允许显式重开。V3 暂扣同体 200，刷新后 A19 核实并展示成功。监听状态文案，异体未出现短暂成功，未增加面板业务写入。合计 22 次 HTTP，含夹具 4 笔原写、6 笔预览或列表、面板 6 笔写、6 次 A19。控制历史 6 行、页面错误 0。已核对 live1-steps.log、live1-browser.log 与 8 张截图。未覆盖整站登录。派工目录复现包 `exec-r2-browser.zip` 的 SHA-256 为 `11d61ecc8b1ace5b08792bca018b84d2ca5f52d11e331f81b52386691f859a2e`。
- 仓根执行 `python -X utf8 eng/development/run-cp6-tests.py --output <证据根>/<步骤> --pg-bin "C:/Program Files/PostgreSQL/18/bin" --ports 55471-55479 --jobs 1 --configuration Release --filter "<表达式>"`。用例先发现后运行。生成器与目录守卫的过滤器见 generate.args.json、catalog.args.json。live1 仅在测试项目临时加载仓外浏览器探针。去掉探针后 api-green 重新构建 Release，测试项目和 CLI 分别 237 和 1 个警告，零错误。EstimateVersion_WP0409_http_recovery_proves_full_seal_and_withdraw_intents 专项由 0/1 转为 1/1，验证真实 GET 摘要与理由、操作、版本号、标签、确认集或键发生变化的差异。
- 发现在同一 Release 程序集上逐组执行 `dotnet test CP6.Tests/CP6.Tests.csproj -c Release --disable-build-servers --no-build --no-restore --list-tests --filter "<表达式>"`，附单线程设置。首次 discover 独立列举漏配隔离夹具，TenantManagementPostgresTheory 将 scope 2、3、4 合成一行，Owner 只有 43 项，未据此开跑。按正式 runner 补齐夹具配置后重新执行 listed 四组。Owner 45、迁移 5、Core 5、权限 150，原 204 项按方法和参数化次数均无缺失。原 44 项 Owner 已含保存点，新增一项 HTTP，合计 205。以下四个表达式各加圆括号，以 `|` 连接。正式 union 复用 api-green 的无探针构建，指定 `--no-build`，各分区独立再发现并核对 TRX。目录两项及 HTTP 专项已计入并集，浏览器和生成器单列。
- 正式并集 205/205 通过，零失败、零跳过。178 个方法的逐组发现与分区计数一致。最终 TRX 按显示名及重复次数对比 R1 union2，204/204 项均在，另增完整指纹 HTTP 一项。运行器实际分区为 151、5、4、45，按测试集合分配，与上面的业务过滤组一一核对后取并集。详见 discovery.json、union/partitions.json、union/summary.json、trx-check.json。本轮未跑整仓全量回归。

```text
owner = (FullyQualifiedName~.EstimateVersion_WP0409_|FullyQualifiedName~.EstimateDraft_WP0407_|FullyQualifiedName~.EstimateCalc2_WP0408_|FullyQualifiedName~.EstimateCalc2_R1_|FullyQualifiedName~.WP0406_|FullyQualifiedName~.Commercial_product_identity_)&FullyQualifiedName!~_browser_live&FullyQualifiedName!~_forward_
migration = FullyQualifiedName~.EstimateDraft_migration_|FullyQualifiedName~.WP0406_forward_migration|FullyQualifiedName~.EstimateCalc2_WP0408_forward_|FullyQualifiedName~.EstimateVersion_WP0409_forward_|FullyQualifiedName~.Commercial_product_identity_forward_migration
core = FullyQualifiedName~.IdentityDirectoryCoreCatalog
permission = FullyQualifiedName~PermissionAttributeTests|FullyQualifiedName~PermissionSeedTests|FullyQualifiedName~.PermissionSeedInterlockTests.|FullyQualifiedName~.EstimateDraftPermissionRoutesTests.
```

| TRX 相对路径 | 通过 / 失败 / 跳过 | SHA-256 |
| --- | --- | --- |
| `api-red/results/p001.trx` | 0 / 1 / 0 | `f7c6629086e06a29a93a3b7229ee021fefc741283186bf27eb8243b4431c923b` |
| `generate/results/p001.trx` | 1 / 0 / 0 | `650de2a2c2db28ce7f02b29ef8a03858e57ff260ca6afab645a423a38ef338ad` |
| `catalog/results/p001.trx` | 2 / 0 / 0 | `87161f2d66eda15c43aab03af78f5c2f647ee56691215ad2955278c52c6932a9` |
| `live1/results/p001.trx` | 1 / 0 / 0 | `4be30dc242904341d196f79f2063c3edb7e82de32c70c26b2632e8e9b79450b5` |
| `api-green/results/p001.trx` | 1 / 0 / 0 | `cc00358ae8d9ac183e7bc2901ce3ab0b2eb0e2bd1cca5d8384eccf1eea718c34` |
| `union/results/p001.trx` | 151 / 0 / 0 | `f12d0f39db81058077dffbdd99234b1d674e8804be95bdd1ed8c649dc5ffeb92` |
| `union/results/p002.trx` | 5 / 0 / 0 | `d8af4c94bb1fd659eb2b1948b44080efa3879079b8eb807a982efc6f77911b4b` |
| `union/results/p003.trx` | 4 / 0 / 0 | `7bbd511c51f2adf4ad7425c2befa596c1ca07365cb13371eb7ed433c47f216d2` |
| `union/results/p004.trx` | 45 / 0 / 0 | `a38074c83fa897be417ded4da79ea556849fd87e945b12d18e9a03fa118bc495` |
