# WP07-07 采购来料验收应用

## R1 返工：第二人复核、写前拒绝、断线重开和单叶夹具

首轮独立复核在 `f1d0389963c757b91139434c2ce147fd112a53c6` 给出 FAIL。本轮只改复核列出的四处，没有新增迁移、权限动作或默认授权，结果待独立复核。原 AC 的开放项不变。下文与 C1 各节不一致时以本节为准。

1. **相同验收事实也在写事务内复核。** 首次读取与写入是两个事务。[写入前](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.cs#L166)先按收货单核对全部检验任务当前是否可看，再判断版本和状态，因此不可看时返回与找不到相同的 404。内容相同的分支改为调用 [HoldCommercialReadAsync](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Commercial.cs#L136)，沿用采购、到货、收货、Stock、IN、专业依据、任务头的原有先后，核对收货原件、任务和当前决定，并登记提交前复核。它不重做专业准入，也不写质量 Use。全部作废的空范围同样核对任务。等锁期间发现同编号已登记时先回滚，再走按原编号查看的读门。
2. **写入前拒绝和没有登记由服务端答复。** 应用请求因 `OWNER_SCOPE_MAPPING_UNAVAILABLE` 失败时，503 正文增加 `registration: REJECTED_BEFORE_REGISTRATION`，只表示本次请求没有写入。新增只读核对入口 `POST /api/pur/gr/v1/receipts/{id}/acceptance/resolve`，正文、`Idempotency-Key` 和 `If-Match` 与 apply 相同。它先等在途写入结束，再以新快照走原读门，返回 `REGISTERED` 和原结果，或 `NOT_REGISTERED`。当前不可读、别的租户和不存在仍是同一个 404。其他 503 不带该字段。
3. **查回后保留原单号和原结果。** 没有载入收货单时，页面显示原收货单、原请求、验收应用编号，并注明历史回执不代表当前有效量。点“查看原收货单当前状态”后由父面板按当前权限另读，再显示四项状态。历史区域不出现数量。
4. **旧夹具恢复原断言。** [RequireCandidates](../../../../CP6.Tests/Erp/IqcDecisionFixture.cs#L95) 在登记前核对整个发现列表。单叶路径总数必须为一且身份相符，分批路径必须恰好等于预期叶集合。没有改产品逻辑。

### 会清除原编号或停在结果未知的页面分支

行号对应 `cp6.web/src/views/pur/GoodsReceiptAcceptance.vue`。

| 分支 | 处理 | 本轮 |
| --- | --- | --- |
| 直接应用或查回成功，回执逐字段相符 | 清除原编号，保留历史说明 | 改，见 167–168 行 |
| 应用返回 400、404、409、412、422 且带业务码 | 服务端在提交前拒绝，清除并说明原因。没有载入收货单时同时保留原单号 | 改，原先整块消失，见 180–189 行 |
| 应用返回 503 且带写前拒绝答复 | 保留原编号，只开放原编号重试，不提供放弃 | 新增，见 174–176 行 |
| 应用返回 `TECHNICAL_RETRY` | 保留原编号，可重试或明确放弃 | 未改 |
| 点“放弃已回滚请求” | 仅 `ROLLED_BACK` 可用，清除后重新取数 | 未改 |
| 断线、超时、401、403、5xx、`GR_OUTCOME_UNKNOWN`、不带答复的同码 503 | 保留原编号，只能查询 | 未改，新增反例 |
| 查询返回 404 | 保留原编号，再请服务端核对登记。只有逐字段相符的 `NOT_REGISTERED` 才开放原编号重试 | 改，原先永久停在未知 |
| 核对也返回 404、409、5xx 或字段不符 | 保留原编号。权限恢复后可再次查询 | 新增 |
| 查询时权限范围仍不可用 | 保留原编号并说明原因 | 改，只补说明 |
| 回执或核对答复与原请求不符 | 改回 `UNKNOWN`，只能查询 | 未改 |
| 换收货单、卸载、关窗 | 作废在途回包，原编号留在本标签页，返回原单或重开后先查询。未登记的结论不跨打开保留 | 未改 |
| 身份变化 | 清除旧身份的记录和历史说明，不用新身份继续核对 | 未改，新增用例 |
| 本地记录损坏 | 不清除、不发送，提示核实。现行代码只写入完整记录，只有外部改动会触发 | 未改 |

仍会停在未知的正常情形只有一种：结果未明后，当前人员又失去这张收货单或检验任务的读权。此时按要求保留原编号，本标签页暂不能提交其他收货验收，恢复读权后查询即可继续。

### 验证

证据在 `D:/CP6-test-artifacts/WP07-07/r1c-20261223T110601Z/`，各步命令、起止和结果见同名 `.start.json`、`.end.json`、`.log`，后端 TRX 在同名目录的 `results`。每步经 `heavy-guard.ps1` 排队，标签为 `WP0707-R1C-<步骤>`。

| 步骤 | 结果 | 说明 |
| --- | --- | --- |
| build-red、pg-red | 构建通过，0/2 | 用上一轮产品逻辑加新用例，`resolve` 只放签名桩。第二人收窄范围后仍取得回执，未抛错。范围故障的 503 没有写前拒绝答复。 |
| web-red | 16/27 | 新增用例 11 项不通过。其中 1 项停在原断言，其余因旧接口没有核对入口或匹配函数而不通过，不作为行为依据。 |
| web-daily-old | 1/3 | 复核原件 `VerificationDaily.spec.ts` 原样跑旧页面，范围故障和重开两项按原断言不通过。 |
| build-final、build-final2 | 1 次编译失败，1 次通过 | 辅助方法与静态导入重名，改名后通过。 |
| pg-gate | 7/8 | 新用例发现同编号已由并发请求登记时，写前拒绝答复可能让页面放弃原编号。已改为只开放原编号重试，保留失败原件。 |
| build-final3 | 0 错误 | 十项目 Release、离线锁定、`/m:2`，是最后的产品和测试输入。 |
| pg-gate3 | 8/8 | 两条新用例和 6 条采购授权反射。 |
| pg-card3、pg-card3b | 3/3、22/22 | 收货先行、更正与作废、双叶竞争、补链与撤回、跨租户、前滚、精度、引用，及权限种子、旧收货服务、收货提供者回归。 |
| pg-browser | 1/1 | 库存先行 HTTP 用例和一次浏览器回放。 |
| pg-iqc1、pg-iqc2 | 5/5、6/6 | 直接使用旧单叶夹具的决定、签发、失效、库存采用共 11 条，均按恢复后的整体唯一断言通过。 |
| web-final3、web-type-final3 | 38/38，退出 0 | 三个采购收货 spec 与 `vue-tsc --build`。 |
| web-daily-new | 2/3 | 复核原件原样跑改后页面。范围故障一项仍不通过，因其模拟正文没有服务端新增的 `registration`。页面按要求不凭同码 503 放行。正式用例改用后端实测正文，原断言未改。 |

浏览器回放见 `browser/replay.json` 和四张截图。范围故障的 503 正文和两次断线由浏览器端注入，核对登记、提交、原键查回、收货单及四项状态均来自隔离库上的真实服务。全程三次发送使用同一编号，只提交一次。

新增用例为 `Wp0707_second_reader_is_rechecked_before_recording_the_same_acceptance` 与 `Wp0707_scope_outage_states_no_write_and_the_original_key_can_continue`。前者用另一名人员和另一条连接，在读写之间、写锁内和提交前分别收窄可读范围，核对命令数不变、有权人仍可查回。后者核对写前答复、未登记、已登记、异体、不可读及在途写入时的等待。

未覆盖：真实部门范围故障的浏览器端到端、生产登录和导航、目录重放（没有迁移变化）、全量回归、响应耗时等同性。写前拒绝答复目前只覆盖 `OWNER_SCOPE_MAPPING_UNAVAILABLE`，其他暂时故障须先核对登记再重试。

## C1 本轮边界

本轮在 `codex/wp07-07` 续接前置核查提交 `d14fd3046e5f0015e9619f2112fddf2ac1f3513b`，对照本地已核实的 `origin/main` `959771915de0ea41763aaa3f66a5eb843fab78ff`。范围取[任务定义](../../task-definitions.json#L13999)、[单卡计划](../../task-plans/WP07.md#wp07-07)、[原验收](../../assessments/20261011/catalogs/operations.json#L32944)及本轮派工。原件提供者和采购准入的九项直接依赖、含拆分的 93 项前置沿用同一基线核查。未修改台账、批准额度、依赖或席位。本阶段状态为 READY，等待独立复核。以下为本机候选，未推送、开 PR、运行 Actions、部署或接触真实库。

**部分作废停在待重新评定。** 未改变专业签发、重评周期、旧实收许可的 VOID 限制或逐槽审批。原有效范围发生变化后，即使旧验收恰好可以用减法得到 70，也不允许据此恢复。保留已提交的历史版本和原键。当前验收量与订单验收量为空，供给当前事实为 UNKNOWN。只有有据全作废才允许 EMPTY_SCOPE。本文末段保留首轮阻塞证据及十一条直接后继，供补卡联验使用。

## 落地与写者边界

| 入口 | 本轮行为 |
| --- | --- |
| `POST /internal/pur/gr/v1/quality-notices` | 按真实 IQC 原包中的决定定位签发任务。重建已签发 GR 信封，核专业决定、审批、范围证明、原叶、原坐标域、Family、流、前驱及摘要。运输键可换，异体追加冲突证据。202 只代表收件。 |
| `POST /api/pur/gr/v1/receipts/{id}/acceptance/apply` | 只提交当前头集合摘要、原键和强标签。先核历史披露及同义结果，当前应用另开 RC 事务，缺一叶或任一专业证明无效均不推进。完整快照替换旧投影。 |
| `POST /internal/pur/gr/v1/receipts/{id}/acceptance/resume` | 续办使用同一入口和确定性请求号。按原业务流补前驱，只应用当前完整决定。按收货根递增租约，提交前核最新代次及有效期。收件与范围更正有持久唤醒事件。没有部署后台调度器。 |
| `POST /internal/pur/gr/v1/stock-quality-results` | 按库存原键复读当前可见的真实应用。仅记录库存观察，无收货应用及库存写权。页面也能直接读取已经生效的库存结果。 |
| 读取与恢复 | 收货单下的 acceptance、inspection-sources、scope-sets、acceptance/commands，以及内部 ingress、facts、allocation-manifests 与 supply-acceptance 复用当前采购和专业披露。按原事实读取历史不代表仍可使用。 |
| 旧写者 | `POST /api/pur/gr/{grNo}/apply-qc` 继续只查旧表、沿既有 qc 权和旧号处理，见 [旧服务](../../../../CP6.Core/Services/Pur/GoodsReceiptService.cs#L223)。旧号上限 20，原生 GR 在独立 schema 以 UUID 定位，不双写旧表。旧接口、请求及旧角色授权保持不变。 |
| 动作 | `pur-gr` 新增 inspection.read、acceptance.apply、ingest.quality、ingest.physical。只登记动作，不向旧角色授予。对先前已提交结果重新核读权，撤销写权不能产生新效果。 |

### 事务与数量

1. 普通披露和接收使用 Serializable 快照。写入前持身份门。新应用持 Scope 租约、PO 及 RFQ 或 PR 前缀、到货和 GR，之后由 IQC 复用同一收货准入，批量保持 Stock、IN、来源及专业依据、目录、政策和任务头。不同叶不从任务头回取目录。最终复读任务、观察、专业批准、业务根、前驱、入站完整性和权限。见 [应用根事务](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.cs#L137)、[商业只读复核](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Commercial.cs)与[批量政策准入](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.PurchaseAdmission.cs#L32)。
2. 已提交与否取 PostgreSQL 顶层事务和快照。GR 验收应用、逐叶四分区、验收事件、订单投影和命令一次提交。唯一前驱约束确定当前头。40001、40P01 整笔重试，提交应答不明只查原键。历史冲突和更正均不重写原记录。[前滚迁移](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261223080000_GoodsReceiptAcceptanceV1.cs)增加六个不可变表，原表直接读写角色按 GR、PO 分别继承。
3. [归约](../../../../CP6.Core/Services/Pur/GoodsReceiptReductionV1.cs)要求每个非空原叶唯一、每个区间连续覆盖完整有效集合，排除段保持原坐标。PO 按原行、交期、份额和收货叶持久化版本化 AcceptedQty，逐段以整数刻度精确换算。出现不可表示的六位边界时整份 PO 投影为 PRECISION_BLOCKED，GR 原件保留。见[订单投影](../../../../CP6.Core/Services/Pur/PurchaseOrderAcceptanceV1.cs)。
4. [供给读取](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.Read.cs#L106)直接返回有效验收原件及读取切点。保留原份额、原范围、单位、根、决定及应用前驱，未新建 GR 供给桶。未对齐、冲突或投影受阻时不发布旧量。库存可用走库存 Owner 的生产预留用途读门，只有唯一归属、完整覆盖才返回值。混池、跨池、混单位、缺非质量限制或专业证明时返回空值，不从合格量推算。
5. 生产未注册的外部专业来源仍拒绝。隔离数据沿用 GrProfessionalFixture、IsolatedProfessionalOriginals、SimulatedIqcObservations、质量政策及库存非质量限制夹具。专业到货、实物与质量依据、测量、人员与内容资格、正式更正依据、外部召回等为明确的隔离输入。实收、原生事务、IAM、检验状态机、审批、签发、双路原包、收货应用、订单及库存采用均走真实服务。初次逐槽事件以既有状态机和存储在夹具内提交，更正用批量测量、独立复核和重新提交。未覆盖全部采集页面。

## 原验收和剩余出口

沿用 [WP07-06 原项目分工](../WP07-06/AC.md) 和 [R1 两组修订](../../../design-handbook/remediation/08-acceptance-catalog.json#L4046)。下表只标本轮涉及的分项，不核销完整模块。

| 原项 | 本轮证据与边界 |
| --- | --- |
| GR-AC021、033、043、049–052，E17–E19，A07–08 | 复用实收、政策和专业签发入口。缺任务、无完整决定均不能当通过，未用抽样 10 代替整批 100。无政策、豁免撤销和跨系统故障仍沿原提供者验收。 |
| 053–060、062，E20–E28，A09 | 两种顺序、重放、真实更正、异体、补链、整体验收和 PO 后继见运行表。库存不再收货。发件状态不代替应用结果。 |
| 061、063–064、066、068–070，E29–E30、A14 | 逐叶区间、HOLD、离散与八转六精度、回执和工程缺证。精度微量用纯投影入口验证，未让离散全检伪造分数成员。消耗后非现存量和独立库存义务仍属库存实链。 |
| 078–079、082–083、086–089、092–095，A11–12、A22 | 获取真实来源及范围，核跨租户、异体、读门和停用。仅交本卡供给读取和当前验收，未交供给合并、开票准入、估价、退货、全量导出或真实机器身份联验。 |
| 097、099–107、109、111，R00–09、R14–15、R18 | 非前缀作废后原范围可追溯，历史回读与当前采用分离。新范围没有完整专业后继不能裁剪旧版。[实收清单](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.Manifest.cs)仅取有效段，验收清单仅取已接受段。完整作废单独验空域。真实物理更正签发和下游 Handoff 的未证部分沿原分工保留。 |
| **098、108、110，R10–13、R16–17** | **开放，补卡后回本卡验证**。须对同一原叶出具新总体、逐槽复用或排除批准、新任务、新完整决定及 ScopeProof。联验实收 80、验收 70、拒绝 10，后继先到再唤醒、旧范围迟到、原键恢复、人工与自动竞争、新旧清单和供给替换。当前未伪造或补签。 |
| COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION 正反、OPS-IF-013 正反 | 实测采购侧完整参与、40/60、漏叶及错映射。制造总体、MATCH、专业重评和跨系统最终归属不在本轮，不能整项销账。 |

## 页面回执盘点

| 入口 | 核对原件与响应 | 缺字段处理 |
| --- | --- | --- |
| 当前状态 | 收货 ID、所需版本、原强标签、逐叶 ID、有效量与单位，另核验收标签目标、摘要、应用与目标 ID、各轴枚举和数量格式。每次刷新可变化的是当前专业决定、收件、应用和库存观察，仍按本次所查原件校验。 | 缺必需字段、错对象、错单位、重复或缺叶均整份放弃。空值仅表示合同允许的待定或未知。 |
| 直接应用与原键查回 | 共用 matchesAcceptance。意图必须含当前身份、原键、目标、正文摘要、目标应用 ID 和强标签。回执逐值对应 requestKey、receiptId、heads、applicationId、tag，状态须为 COMMITTED。 | 双侧缺失也拒绝，保留 UNKNOWN。仅明确未写入时允许换键。 |
| 替换与清空 | 无手工数量编辑。刷新、换单、卸载、身份变化同步作废在途请求。明确回滚后可同键同体重试或主动放弃。确认成功、写前确定拒绝、身份失效与放弃均统一比对存档后清理。 | 迟到回包不改新单；损坏记录不自动重发。 |

## 本轮验证记录

证据在 `D:/CP6-test-artifacts/WP07-07/exec-20261223T063756Z/`。步骤名对应同名 `.request`、`.start.json`、`.end.json` 和日志。隔离组另有同名目录中的 `partitions.json`、`summary.json`、`results/*.trx` 与 `cases.json`。每步先设置 HEAVY_WAIT 为 14400，使用 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP0707-C1-<步骤> pwsh -NoProfile -File <证据根>/step.ps1 <步骤> <筛选>`。测试使用 PostgreSQL 18，`eng/development/run-cp6-tests.py --configuration Release --no-build --jobs 1 --timeout-seconds 900`，实际端口与筛选见各步骤原件。范围仅本卡和受影响回归。

| 步骤 | 结果 | 证据含义 |
| --- | --- | --- |
| build-catalog、build-flow、build-fixed、build-final | 各 0 错误、314 警告 | 十项目 Release、离线锁定、/m:2。按迁移、首条业务流程、双叶与 HTTP、清单变更分别构建。build-final 是最后的产品输入。 |
| build-isolation、build-tenant | 0 错误、237 警告 | 只增加隔离拒绝测试。与 build-final 比对十份程序集，只有 CP6.Tests 摘要改变。 |
| pg-generate | 2/2 | 上一迁移前滚及直接角色授权。生成 Core 目录，依赖目录不变。 |
| pg-first | 3/3 | 收货先行、更正与作废，另有八位精度与原件引用反例。后两项复用。 |
| pg-browser | 1/1 | 库存先行。隔离 HTTP 实测 200、202、400、404、409、412 与拒绝禁缓存，确认旧租约、撤权、同体及当前可用的正反例。真实回放一次。 |
| pg-chain-run | 2/2 | 两原叶、拒绝第二叶和双连接竞争。后版先到、冲突、撤回与全作废。 |
| pg-manifests | 8/8 | 新增实收与验收清单后的两条业务用例及 6 条采购反射门禁。部分作废保留 [0,20) 和 [40,100)，没有生成第三版验收，全作废两份清单均为空。 |
| pg-catalog | 20/20 | 8 条权限种子、5 条旧服务、2 条打包目录门禁、5 条真实 GR 提供者回归。 |
| pg-receipt-run | 4/4 | IQC 后继、抽样不完整拒绝、失效与真实 40/60 实收原件回归。 |
| pg-owner | 1/1 | 原库存质量应用、可用限制及冻结切点回归。 |
| pg-isolation、pg-tenant | 首次 0/1，修正后 1/1 | 首次把两个租户同一编号的合法自有单误判为应当不存在。保留同号隔离并增加异号反例，确认不能收件或采用别的租户的决定，零任务可读范围同体拒绝，应用记录为零。 |
| web-spec、web-accept-run | 15/15、15/15 | 首次为原页面、原件面板和新增组件。组件增加实际样本、换单和放弃回滚后只重验受影响文件。第二次含 5 个既有组件用例，不能把两次计数当成 30 个独立用例。 |
| web-type、web-type-final、bundle-browser、bundle-ui | 各退出 0 | 两批页面输入分别执行 vue-tsc --build 和本页隔离回放打包。最终页面与 `browser/server-wire.json` 的版本对应。 |

### 证据和复用

- 收货先行用例为 `Wp0707_commercial_first_replay_correction_and_nonprefix_void`。先写入 90/10，此时库存应用待处理。注入 40001、40P01 后原键整笔恢复，COMMIT 后丢应答仍能原键回读。五个成员更正、独立复核和新审批后为 85/15。两版历史均保留，验收清单分别 90 与 85。部分作废后实收 80，当前验收和订单量均空。以新增清单断言的 pg-manifests 结果为准。
- 库存先行用例为 `Wp0707_stock_first_http_recovery_and_identical_hidden_subkeys`。只用本机回环和隔离库，宿主提供已登记的合成操作员，不接入真实登录。实际库存应用、服务权限和查询均执行。用完整外部限制证明读到 90，加入前五件召回后可用 85，缺一项限制变回未知。内置浏览器连接失败，改用独立 gstack 实例对真实 Vue 组件和隔离 API 回放一次。截图与步骤见 `browser/before.png`、`after.png`、`gstack-replay.json`。未回放整个生产登录和导航。后续增加清单路由、范围版绑定及跨单键冲突检查，未重复这次成功操作。
- 双叶用例为 `Wp0707_split_40_60_missing_second_leaf_never_partially_advances`。按 40 和 60 建两个实际任务和两个库存根。缺第二叶、第二叶映射错误均无应用。人工和续办者各用一条数据库连接竞争，结果同一 application，39+59=98。补链用例为 `Wp0707_gap_repair_withdrawal_wrong_body_and_revocation`。先收第二版，沿原键补第一版后只采用 65 接受、25 保留、10 拒绝，冲突及撤回不再供数。全作废保留有据空域。
- 隔离用例为 `Wp0707_other_tenant_and_empty_task_scope_are_indistinguishable_from_missing`。前滚用例为 `Wp0707_forward_preserves_originals_and_only_direct_business_roles_inherit`。精度和引用用例分别为 `Wp0707_eight_place_ranges_preserve_holes_and_refuse_lossy_six_place_projection`、`Wp0707_references_are_required_and_only_the_transport_alias_can_change`。完整方法定位和逐条自查见派工目录的 RECEIPT-C1.md。
- 历史失败保留。build-owner 漏引数量区间的命名空间。build-candidate 排锁结束时跨项目输入变化，Core 未含新方法而 WebApi 已引用，编译报错。后续以固定输入逐份核对。pg-chain、web-accept-final、pg-receipt 三个启动器漏传锁路径，退出 64，未启动测试，已修正为绝对路径。无单独重复构建基线取红，按必要验证政策保留真实失败及原探针。
- 本轮未跑全量、未操作外部服务或远端。未部署自动扫描宿主，后台主动派发不能据此算作已运行。真实的当前验收数据供授权读取，外部生产签发、跨目录合并、正式对外消费链路及补卡后的新范围联验均未验证。

### 计数与工时说明

- 9 个成功筛选组共 42 次通过、39 个不同方法，失败、跳过、超时均为 0。目录生成和打包复核分别执行，另两项业务场景因输入及清单断言改变而复验。历史 pg-isolation 红态 1 次，未计入成功组，见同目录 TRX。原始计数、端口与最终未占用情况见 final-steps.json 和 pg-release.json。前端两轮去重 25 项。
- 本机回放使用隔离宿主提供的合成人员。gstack 在新建独立状态目录中启动，未连接真实用户会话。只执行一次业务回放。服务端原样本与 `cp6.web/src/views/pur/goodsReceiptAcceptanceWire.json` 摘要相同。对真实回执六字段逐个变更，对两个视图及嵌套行逐项注入非法值。未发现需要归档的纯模拟矛盾例外。
- [现有身份推导](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.cs#L111)以环境、到货和区间确定编号，租户是独立隔离键。首次探针中两租户都是同事件 [0,40)，本租户同号原件按权限可查。修正后同时保留同号和 [0,60) 异号对照，在无任务的本租户单上没有显示别的租户的决定。未放宽任何拒绝断言。
- 实测测试执行约占墙钟的 28%，含排锁约 41%，超出三分之一目标。等锁区间按并集核算，期间已有本卡步骤执行的部分不重复扣除。总用时未超原卡有效工时及本轮上限。时间明细见回执和 timing.json。

## 首轮前置核查原始记录（C1 前）

**以下为首轮 BLOCKED 结论，仅说明本轮之前的状态。** 首轮只提交前置缺口与复现证据。GR 和 PO 的验收应用、页面及供给读取尚未交付，不能据此开放下游。

## 必须取得的原件

[任务定义](../../task-definitions.json#L13999)和[单卡计划](../../task-plans/WP07.md#wp07-07)要求按原收货叶采用完整专业决定与范围证明。根据[原验收 GR-AC082](../../assessments/20261011/catalogs/operations.json#L33997)、[GR-AC098](../../assessments/20261011/catalogs/operations.json#L34205)和[GR-AC108](../../assessments/20261011/catalogs/operations.json#L34335)，收货 100 件、验收 90 件后，作废原区间 [20,40)，新有效范围为 [0,20) 和 [40,100)。新商业应用需要来自 IQC 的完整决定，接受 [0,20) 和 [40,90)，拒绝 [90,100)。实收和验收清单分别记 80 和 70。直接裁掉旧决定的 20 件，即使算术相同，也没有新范围的专业授权。

[WP07-06 原验收表](../WP07-06/AC.md#L111)明确把这项消费留给 WP07-07。[IQC 规范](../../../design-handbook/modules/QA-IQC-01.md#L100)要求同叶新总体、逐槽复用或排除的独立批准、新检验周期和新完整决定。[WP09-04 交付记录](../WP09-04/DELIVERY.md#L204)已将其列为缺项。已核对 9 个直接前置，按依赖和拆分父卡展开共 93 张，台账均为 DONE。

## 当前生产入口为何无法提供新证明

以下定位对应 `959771915de0ea41763aaa3f66a5eb843fab78ff`，与主控预检基线 `a7e48451` 比较的 20 组相关路径没有变化。

1. [GR 更正](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.Scope.cs#L125)同事务调用[IQC 失效处理](../../../../CP6.Core/Services/Wms/IqcSourceBarrierV1.cs#L59)。它清除旧决定，记录待重评义务和影响。旧凭证可查。
2. [登记](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.cs#L62)和[处置](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Disposition.cs#L81)均由[实收参加者](../../../../CP6.Core/Services/Wms/IqcPurchaseSourceV1.cs#L14)读取当前已收原叶。[采购许可复核](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.Inbound.cs#L345)发现任一 VOID 即拒绝原许可。[普通历史披露](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.cs#L176)仍可读取，不能替代新效果准入。
3. [采购总体](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.Quality.cs#L118)按原叶数量核对，[质量策略](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.PurchaseAdmission.cs#L89)按原叶的完整数量区间制定计划。[任务读取和写入](../../../../CP6.Core/Services/Wms/IqcInspectionStoreV1.cs#L20)第 22、45 行都固定第一周期。[已有任务复用](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.cs#L90)还要求映射、总体和范围标签与旧任务一致。复测与裁决仍作用于原任务，不能激活新周期。
4. [签发决定及双路信封](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Decisions.cs#L43)要求有效任务和批准包。只读参加方法能够核对已经签发的决定，不能代签或写入新任务。不能借[库存最终检查](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Final.cs#L22)代替商业复核，不能用库存应用充当专业证明。

## 隔离复现

本机证据目录为 `D:/CP6-test-artifacts/WP07-07/exec-20261223T061112Z/`。仅给测试项目临时编入 `Wp0707ScopeProbe.cs`，未改产品源码、原测试文件或工程。测试方法为 `Wp0707_scope2_requires_new_iqc_original_after_nonprefix_void`。

| 步骤 | 本次观察 | 探针行号 |
| --- | --- | --- |
| 建立原件 | 实收 100，100 个槽，首次完整决定 90/10。GR 原包与当前决定均可查。 | 20–97、102–118 |
| 以原强标签提交更正 | 作废 [20,40)，GR 范围版本 2、有效量 80、状态 SCOPE_CONFLICT。IQC 状态为 REOPEN，当前决定为空，历史 GR 原包逐字节相同。 | 119–134 |
| 核对新范围 | 70/10 完整覆盖两段，旧 90/10 被判 CROSSES_VOID。 | 135–142 |
| 请求专业后继 | 用同叶、新范围标签调用 RegisterAsync，再用原任务当前标签和观察快照调用 FreezeAsync 送入完整 70/10。两个服务调用均返回 404 NOT_FOUND_OR_NOT_VISIBLE。 | 143–151 |
| 独立回读 | 按租户、环境、收货和叶查得任务 1、GR 信封 1。最后一次签发仍是原决定，当前决定为空，没有新信封。 | 152–169 |

复现以 [IqcDecisionFixture.cs](../../../../CP6.Tests/Erp/IqcDecisionFixture.cs#L28) 的单叶夹具为基础，改为末 10 个成员不合格。沿[现有百件夹具](../../../../CP6.Tests/Erp/StockIqcApplicationPostgreSqlTests.cs#L23)采用隔离库和真实库存结果读取器。外部专业证据和测量使用明确标记的合成数据，更正证明沿[原作废夹具](../../../../CP6.Tests/Erp/IqcInvalidationPostgreSqlTests.cs#L37)提供，绑定租户、环境、原收货、物理操作、范围版和原坐标。样本、测量、复核事件由原夹具通过业务状态机和存储写入。实收、任务、提交观察、独立审批、决定、发件、作废、失效和回读使用现有服务和 PostgreSQL 事务。没有绕过服务写入新任务、决定或证明，也没有执行库存质量应用或声称外部真实签发。

- 分别经 `heavy-guard.ps1` 的 `WP0707-build` 和 `WP0707-pg-scope2` 执行。十项目离线锁定 Release 构建一次，`/m:2`，314 个警告、0 个错误。探针仅供本次诊断，保留的测试程序集包含该探针，不应当作普通候选程序集复用。
- PG18 使用 55952–55961，`run-cp6-tests.py --no-build --configuration Release --jobs 1 --timeout-seconds 900`，按上述唯一方法名过滤。发现、列出、运行及通过均为 1，失败、跳过、超时均为 0。**通过只表明阻塞可复现**。原件见 `step.ps1`、`probe.targets`、`build.log`、`assemblies.json`、`pg-scope2/summary.json`、`pg-scope2/results/p001.trx` 第 10–13、31 行。收尾核对 `pg-release.json`，所用端口无监听，本次实例无残留 PID 文件。

## 覆盖与恢复

- 本次仅证明 GR-AC082、097 的实收范围更正和旧决定失效片段，以及 GR-AC098、106 的分区形状对照。GR-AC098 的后继应用和两份清单、GR-AC108 的新范围消息先到和更正后续办、GR-AC110 的手工和自动并发处理均未打通。R10–R13、R16–R17 的后继链缺原件。未核销任何完整原 AC 或 R1 组合场景。
- GR-AC021、033、043、049–064、066、068–070、078–079、082–083、086–089、092–095、097–111 的本卡其他分项保持未验。两种应用顺序、85/15 全量替换、40/60 逐叶、精度阻断、撤权、读门同体、原键恢复、供给读取、四轴显示及未知可用量均待实现。独立导出下载的责任未确认。原提供者、实收及接收截止等未证分项沿 [WP07-06 原验收表](../WP07-06/AC.md)保留。
- 旧写者 `POST {grNo}/apply-qc` 见 [GoodsReceiptController.cs](../../../../CP6.WebApi/Controllers/Pur/GoodsReceiptController.cs#L69) 与 [GoodsReceiptService.cs](../../../../CP6.Core/Services/Pur/GoodsReceiptService.cs#L223)。本轮保留原逻辑，未验证新单隔离。未改页面、迁移或权限，未运行相应专项、旧组或全量。
- 恢复条件为专业侧在同一原叶上建立新总体与获批的逐槽重评，能以新周期签发绑定当前范围的完整决定、ScopeProof 和 GR 原包。由主控确认实现归属和采用版本后，以原卡剩余预算续接，先验 GR 先于 Stock 的路径，再验反向顺序。保持原依赖、旧范围失效和采购只读复核边界。

## 直接后继与原验收剩余出口（C1 再核）

下表逐条对应 `docs/development/task-definitions.json` 中将 WP07-07 列为直接依赖的 11 张卡。只标责任边界，均未提前实施。IQC 重评签发缺口不能转交联验代为实现。

| 任务 | 定义起始行 | 后续责任 |
| --- | ---: | --- |
| WP06-05 | 12727 | 结合各来源按份额去重，形成供给快照和回流。 |
| WP07-08 | 14078 | 发票匹配、AP 释放与原结果。 |
| WP07-10 | 14231 | 退货来源、可退范围和执行授权，含 GR-AC084–085。 |
| WP07-13 | 14520 | 委外财务、义务与关闭。 |
| WP07-14 | 14596 | GR 匹配来源全集、财务输入及更正准入。 |
| WP07-15 | 14668 | 委外实际消耗、退回和成品收货来源。 |
| WP08-13 | 15965 | 追加料采购、供给回流及重新领料。 |
| WP14-04 | 31999 | 采购到货、检验、入库与供给实链联验。 |
| WP14-06 | 32379 | 财务原义务、更正和关账联验。 |
| WP14-08 | 32863 | 跨域撤权、未明、迟到及恢复联验。 |
| WP14-09 | 33275 | 旧写者切换与迁移回退演练。 |
