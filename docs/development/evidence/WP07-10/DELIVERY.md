# WP07-10a 采购退货原收货区间核对

原收货 100，选 `[10,30)` 得到所选量 20，原片仍是 `[0,100)`。这 20 只说明坐标属于本次交接的有效实收片。现时可退量未知，本段不发放执行额度。原卡 [WP07-10](../../task-definitions.json#L14866) 仍开放。

## 读取合同

[采购退货内部服务](../../../../CP6.Core/Services/Pur/PurchaseReturnService.cs#L40) 每次对一张收货单的一行调用一次 [GR 交接](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.Handoff.cs#L30)。请求只携带预期身份、引用、版本和选段。数量、原片、换算比例和质量决定取自同一份实际交接。没有替代供方、历史回退、按段重读或 MATCH 业务判断。

1. GR 在[普通读事务](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.cs#L66)中核租户、当前主体、数据范围、检验和商业读权，再核整单当前收货、验收和 PO 投影。它末次复核后回滚。退货方没有独立锁、缓存、提交或外层事务资格。
2. 核对整单与行范围、实收和验收引用、验收修订、PO 及其修订、行、交期、商业引用和原币。逐段绑定原片、Root、坐标单位与版本、PO 份额、源单位和换算引用。沿用 [SameReference](../../../../CP6.Core/Services/Wms/InboundReceiptProtocolContractsV1.cs#L89) 和 [CanonicalReference](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderContractsV1.cs#L112)，UUID 按值比较，保留提供者原文。
3. 按 [RET-F08](../../../design-handbook/modules/PUR-RETURN-01.md#L75) 要求升序、正长度、互不重叠。每段必须整个落在所指有效片内。相邻段保留各自边界，间隔不填补，任一段错误时整组失败。[PO 投影](../../../../CP6.Core/Services/Pur/PurchaseOrderAcceptanceV1.cs#L29) 已核原分区边界，片内逐端点用 [GR 整数刻度换算](../../../../CP6.Core/Services/Pur/GoodsReceiptReductionV1.cs#L103) 核八位基准量与六位采购量，均不舍入。
4. 结果包括完整 GR 交接原件、逐段原片与原坐标、所选基准量和采购量。按有序验收段判断是否整段有验收依据，未覆盖部分不推断为拒收、待检或合格。保留原质量决定引用，不截成已验收交集。缺供应商申请、协议、独立批准、全域保护、Quality 与 Stock 专用退运用途、现时物理位置。整段已验收同样缺这些依据。

切片按规范化原引用建索引，选段和验收段顺序扫描，工作量随三组段数线性增长。无新增宿主、路由、注册、角色、数据库对象、外呼或页面。旧 GR、采购、MATCH、WMS 与客户 RMA 入口保持原样，无负调整、发号、建单、冻结、审批、签发、发货或账务效果。

| 观察或错误 | 处理 |
| --- | --- |
| `404 GR_ORIGINAL_NOT_FOUND` | 隐藏不存在和无权差别。核对本人当前读权与行定位后重读。 |
| `409 GR_ACCEPTANCE_SCOPE_CONFLICT` | 原交接同时用此码表示版本冲突或尚不能给出完整当前依据。未取得交接与专用用途证明，不推定具体原因，不合成成功。待 GR 补齐或刷新预期版本后重读。 |
| `409 RET_SOURCE_IDENTITY_CONFLICT` | 原件、版本引用、Root、原币或单位映射不符，回查原件。 |
| `409 RET_SCOPE_NOT_EFFECTIVE`、`409 RET_RANGE_OVERLAP` | 空组、非正长度、倒序、越片或跨洞需按有效片重选。重复与重叠不得计入。 |
| `422 RET_PART_MULTI_PORTION`、`422 RET_QUANTITY_PRECISION` | 跨份额或源单位须分行，坐标格式或换算不精确须核原值。 |
| `503 GR_OWNER_TRANSACTION_REQUIRED` | 不能嵌入写事务。使用普通读上下文重新取得当前依据。 |

## 原验收和剩余出口

依据 [PUR-RETURN-01](../../../design-handbook/modules/PUR-RETURN-01.md#L946) 逐项限定本段结论。正式预览、冻结和执行均未运行。

| 原验收 | 本段证据与限制 |
| --- | --- |
| 同源重复回原 Case，100 实退 20 保原 GR 和准确范围 | 核实 100 选 20，重读原件摘要未变。同源登记、执行实退与原结果恢复仍缺。 |
| 递归终叶，拒历史行替代，未批准或无协议不领额度 | 本段只核当前 GR 版本，无领取入口。全域 active、actual、unresolved 终叶并集及真实协议、审批与撤回仍缺。 |
| 跨租户、无权拒绝，原件保留、输出复核、未知按原键 | 验证当前读门和原件保留。新效果最终授权、退货结果披露和未知提交恢复待后续。 |
| RETURN-AC011 | 100 选 `[10,20)` 得 10，原 Root、份额、单位、原片保持。没有新提交。 |
| RETURN-AC012、013 | 实际作废 `[20,40)` 后，拒绝 `[10,50)`，保留尾段 `[90,100)` 的 10。拒收尾段无完整验收依据，未证明可退。 |
| RETURN-AC014 | 实测同量的洞内段和错片被拒。尚不能判定同一有效片内的另一个区间是否符合某份未提供的用途许可。 |
| RETURN-AC015 | 实测首段或次段改份额或源单位时整组失败。当前 GR 一叶只交接一个份额，未构造真实一域双份额来源。 |
| RETURN-AC017 | 真实同单异叶替换 Root 或原片被拒。未做同批号库存实物替代或资格判定。 |
| RETURN-AC021、022、024–028、122 相关部分 | 用 10 基准单位折 1 箱核端点及尾数，未做 PO 投递。拒收、保留与投影未齐均不补造用途或 PASS。无专用适配、正常退运或执行后净量。 |

[修订入口](../../../design-handbook/modules/PUR-RETURN-01.md#L4) 的原义务共享预算和 MRX、递归当前集合、H31 组合资源及子额度修订、来源命名空间仍须在各自实际采用点验证。本段没有登记或核销这些修订。原卡其余验收均保留。

### 七条直接下游依赖

按任务定义的 `dependencies` 反查。以下均等待原卡剩余出口。

| 依赖方 | 待联验 |
| --- | --- |
| [WP07-11](../../task-definitions.json#L14959) | 正式 Part、实际退运、结算调整与取消恢复 |
| [WP10-19](../../task-definitions.json#L20955) | 准确授权、出库拣配与真实发运原结果 |
| [WP11-23](../../task-definitions.json#L27958) | 原义务共享预算、贷项分配与真实退款分轴 |
| [WP14-04](../../task-definitions.json#L35797) | 采购来料、检验入库与供给更新闭环 |
| [WP14-06](../../task-definitions.json#L36215) | 财务原义务、退货纠正与关账闭环 |
| [WP14-08](../../task-definitions.json#L36745) | 跨域撤权、未知、迟到与原键恢复 |
| [WP14-09](../../task-definitions.json#L37193) | PostgreSQL 隔离迁移、旧写者切换与兼容回退 |

## 验证范围与原件

基线 `7fef5a7130153ffc18a362c5984024ed4d27ffde`，包含 WP07-07 交接采用提交 `333ab8cc9`。本机证据根为 `D:/CP6-test-artifacts/WP07-10/a-20270101T144818Z/`。十项目清单见 `Verify.slnx`，逐步命令、UTC 和退出码见 `steps.txt`。使用本机重任务锁，离线 Release 构建 `--no-restore /m:2 /nr:false`，由锁工具在独占段内关闭编译服务。测试使用 PostgreSQL 18 隔离库、端口 55850–55899，分组 `--no-build --jobs 1 --timeout-seconds 900`，每组最多四例。

沿用 [GR 实库夹具](../../../../CP6.Tests/Erp/GoodsReceiptAcceptancePostgreSqlTests.cs#L19)、[采购收货夹具](../../../../CP6.Tests/Erp/PurchaseReceiptAdmissionPostgreSqlTests.cs#L967) 和 [事务观察器](../../../../CP6.Tests/Erp/MatchFinanceSourcePostgreSqlTests.cs#L31)。PO 与历史采购资料、单位比例、来货、检验样本和作废材料由隔离夹具准备。收货、检验决定、交接收件与应用、更正、PO 投影、权限核查和本段读取运行实际服务。没有向退货方注入交接结果，未验证生产签发或外部真实业务。既有 HTTP 回归只启动隔离宿主。

| [新增用例](../../../../CP6.Tests/Erp/PurchaseReturnSourcePostgreSqlTests.cs) | 观察项 |
| --- | --- |
| Return_Source_Original100Selected20 | 核对所选量、相邻、重复、重叠、空组、倒序、混合质量、原件摘要和 GR 领取、应用、PO 投影及命令计数 |
| Return_Source_VoidKeepsCoordinatesAndChecksEveryEndpoint | 非前缀作废、投影缺口、错版本、两片一次快照、尾段与换算精度，整组成功和失败均零提交 |
| Return_Source_OnlyCommittedAndCurrentlyReadable | 保存点与双连接可见性、拒绝嵌套事务、跨租户、数据范围、菜单和商业动作撤权，错误状态与消息字节一致 |
| Return_Source_LateDecisionAndOriginalReferences | 后版先到补链、保留段、质量决定、缺字段、异义引用、原币和大小写不同的 UUID |
| Return_Source_SameVersionCannotSwapLeaves | 同单同版本不同收货叶的 Root、有效范围、原片不能互换，混用份额与单位的顺序探针 |

GR 回归见 [GoodsReceiptAcceptanceFinishPostgreSqlTests](../../../../CP6.Tests/Erp/GoodsReceiptAcceptanceFinishPostgreSqlTests.cs#L122) 的 `Wp0707_W_line_handoff_current_version_and_hidden_subkeys`、`Wp0707_W_inexact_boundary_never_claims_or_applies` 与 `Wp0707_W_two_boxes_batches_only_changed_leaf_replaced`。分别核既有 HTTP 正文与版本、精度障碍、同一单据只替换变化叶。

### 红态、修正与复验

| 步骤 | 结果和处理 |
| --- | --- |
| build-red、red | 0 错误，321 警告。隔离库实测 1 例按预期失败。`red.cs:26` 直接累计包含选段的实收片，期望 20、实际 100。此反例不表示 GR 原片错误。 |
| build-candidate、green | 0 错误，321 警告。4 例中 2 通过、2 失败。整片误计已纠正。夹具取 IQC 历史会[单独提交读事务](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.cs#L158)，原计数 255 对 256，改到计数前取对照。数据范围 1 [允许本人](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.cs#L406)，原用例误期望拒绝，改用经办人与第二读者对照。 |
| build-probe、probe | 0 错误，244 警告。1 例失败。首段份额不符时逐片检查先报 409，次段不符时报 422。将混用份额与源单位检查移到逐片比对前，两种顺序都应报 422。 |
| build-final | 0 错误，76 警告。新增源文件无编译警告。整组检查时点已变，需覆盖正例、空引用、混用份额及拒绝路径。 |
| final-source | 4 通过，0 失败、0 跳过。所选量、非前缀作废、读门、同版本异叶与顺序探针均通过，原两处测试前提已校正。 |
| regression | 4 通过，0 失败、0 跳过。迟到决定与引用缺失检查通过，GR 三例回归通过。 |

最终 8 个不同用例均在同一最终构建上通过。两组直接复用 build-final。首轮中的正例及缺引用用例经过本次调整的整组检查，按变更影响复验。此前失败分别保留，未计入最终通过数。未运行全量、Actions、发布或生产验证。

每组 `summary.json` 的头为提交前基线。用 `final-files.json` 和 `final-assemblies.json` 核对最终源码与程序集，用 `verified-final-source.json` 和 `verified-regression.json` 核对用例、时长、结果和 TRX 摘要。初始候选源见 `candidate-core.cs`、`candidate-tests.cs`。排队与各步耗时见 `timing.json`。
