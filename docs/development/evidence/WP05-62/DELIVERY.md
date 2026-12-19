# WP05-62 报价用途的工程裁定

本卡只交付 ERP-QTN-01 的 I07 工程侧。依据为 [任务定义](../../task-definitions.json)、[WP05-62](../../task-plans/WP05.md#wp05-62-报价用途的工程技术适用性裁定与同事务复核)、[同事务准入决定](../../decisions/DECISION-20261210-cross-owner-rc-admission.md) 以及原始规格（SHA-256 `45ac9a34dec6e8e49c7fceaa0020e314f2e753f631b93a03cf280eec1fae29da`，第 224、261–281、447、451–452、476、481、714–720、60149–60152 行）。`AllowedForQuote` 仅说明指定用途的工程依据是否齐备。它不决定客户、价格、单位、税、估价或整单资格，更不是生产许可。

## 原件与调用

`CP6.WebApi/Program.cs` 把 `IEngineeringQuoteOwnerV1` 和 `EngineeringQuoteOwnerV1` 绑定到同一个请求实例。报价方只取前者，不接受外部自填的通过标志。合同在 `CP6.Core/Services/Plm/EngineeringQuoteContractV1.cs`。工程方在独立事务调用 `SubmitAsync`，须有 `plm-engineering-product:confirm` 和源对象读权。每个命令只选政策、用途裁定、撤回之一。

1. 工程方提交 `EngineeringQuotePolicyV1`，绑定法人、商业产品准确版本、工程规格、已确认的映射、适用期、无估价条件、当前验证判据及允许保留的条件。`PLM.QuotePolicy` 以商业产品标识定位政策流。
2. 工程方用返回的 `Reference` 提交 `EngineeringQuoteFindingV1`。`ENG.QUOTE` 以本次报价标识定位裁定流，正文绑定行、客户、要约、数量、单位、日期、正文摘要和完整产品引用。同一流只有一个现行头，不按相似产品或日期猜测其他行。制造类填准确技术引用及实测证据，结果由工程方按判据算出；服务类必须显式声明制造资料不适用。
3. 新建时 `Previous=null`；替换或撤回传原头的完整 `Owner/Id/Version/Digest/Purpose`，用途固定 `QUOTE_READ`。撤回追加版本，不覆盖旧记录。复用 `MainOwnerOperationJournalV1` 的只追加原件，保留原命令、操作者、权限摘要、理由与结果字节；不新增表或授权。`ReadAsync` 按当前读权追溯指定版本，不证明它仍可采用。未知提交先以原主体和原 `OperationId` 调 `RecoverAsync`，确认回滚才同键同体重试；异体返回 `409`，旧头返回 `412`。

下面的 `subject` 由报价方从真实待决定正文生成，`policyRef`、`findingRef` 来自上述工程原件。`actor` 来自当前身份，`actorPolicyRef` 是调用方本次动作的政策引用。示例省略其他 Owner 的门和外层错误处理。

```csharp
var query = new EngineeringQuoteQueryV1(subject, actor, "SEAL", actorPolicyRef, policyRef, findingRef);
var observed = await engineering.QueryAsync(query, ct);
if (observed is not { AllowedForQuote: true }) return;
await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
var native = (NpgsqlTransaction)transaction.GetDbTransaction();
var final = await engineering.RecheckForAdmissionAsync(db, native, query, observed, ct);
await writeAfterAllGates(db, final, ct);
await transaction.CommitAsync(ct);
```

`QueryAsync` 在事务外作准备；外层已开启时用 `QueryForAdmissionAsync`。不存在、不可读或无法证明为现行的引用均不披露原件，返回 `null`。已知的当前失败给出原因，不给正向依据。`RecheckForAdmissionAsync` 在外层写入前复核，隐藏结果统一 `404 OBJECT_FORBIDDEN`，准确意图、依据或权限水位不符拒绝，技术故障不能当作否决原件。返回的是复核时刻重新取得的结果，不信任传入的 `observed`。调用方必须在最终决定点采用，不能缓存延长有效期；确认序列化回滚后重走整个外层命令，不能只重试最后一句写入。

准入要求同一 `CP6Context`、同一连接与当前原生 RC 事务。先取认证根、业务图与当前权限，取得 Scope 租约，依次持有政策根、裁定根，再走工程映射、规格和所需基线、需求集的原读门与写者共用围栏。锁齐重读原件、头和来源，复核主体、权限、租约及时间。I07 根用 `OwnerAdmissionLocksV1` 事务内登记，回滚到保存点后重新取得。准入按先读后写约定保守拒绝本事务有业务写入或无法证明计数的情况，不把暂存、已释放保存点或墙钟时间当已提交事实。锁随调用方结束事务释放，工程参加口不提交。

## 原验收项与剩余出口

| 原条款 | 本卡工程证据（`CP6.Tests/Plm/EngineeringQuoteOwnerPostgreSqlTests.cs`，方法均以 `EngineeringQuote_` 开头） | 尚未覆盖 |
|---|---|---|
| AC-QTN-194 | `service_exact_no_estimate_not_applicable_and_outer_rollback`：无 CRM、无 EST，取得并同事务复核准确规格、政策与工程裁定，回滚不留采用效果 | 客户、商业、价格、单位、税、评审、封存和 Issue 独立 BP 门 |
| AC-QTN-195 | `service_needs_real_spec_explicit_disposition_and_current_policy`：拒绝空规格、缺明确不适用、失效或不允许无 EST 的政策。不造 BOM、Baseline、H06、ESTUsage 或零成本 | 报价准备与商业规则组合 |
| AC-QTN-196 | `custom_native_baseline_exact_load_pass_fail_never_defers_failure`：准确需求、候选、技术清单、评审包和基线；当前静载达标，未来工装条件单列，只允许限定报价，`IsManufacturingPermit=false` | 客户可见条件固化、整单决定、接受与订单消费 |
| AC-QTN-197 | 同例：缺证、错预检、错摘要不成立；未达判据的原件保留，`REQUIRED_CURRENT_LOAD_TEST_FAILED` 不可后置 | 报价方拒绝路径和后续专业验证 |

| 任务定义直接后继 | 剩余责任 |
|---|---|
| WP04-10（唯一直接后继） | 接入 I07 和 I02，核完整主体和其他专业门、整单效果与恢复，逐项复验原 AC。这里不实现报价消费、审批、Q13、完整验证系统或制造许可，不宣称四项整体验收、目标关闭或远端采用。 |

## 本地验证

基线 `ea981fffdef612bcd5864acee51ccaa2fe4bebb4`，十个直接前置和 WP02-13b 都已 DONE，采用提交均为本地已核 `origin/main` 的祖先。没有修改旧入口、HTTP 合同、迁移、目录、前端、工作流或台账。`QualitySpecification:EvidenceMode` 须由受信部署配置提供；隔离测试使用 DEMO，不能当作生产环境证据。

- 十项目一次隔离 Release，0 错误、316 警告（无 `EngineeringQuote` 文件警告）；产物和测试目录内同名副本已核对。首次测试的隔离目录名未满足夹具前缀要求，11 项均未进入业务逻辑。修正仓外运行参数后复用原产物，PG18 单组 `--no-build` 实跑 11 项，通过 11、失败 0、跳过 0。
- 九项新增用例还覆盖撤权与隐藏、实测失败留存、跨对象错版本、最终时间和主体变化、双入口正反顺序与保存点重新取锁、同事务暂存、双连接撤回等待、服务端 `40001` 整笔重试及提交回包丢失恢复。直接回归为 `EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery` 和 `EngineeringMapping_two_sites_keep_original_ERP_keys_and_require_both_Owner_actions`。
- 原始证据在派工回执所列隔离目录的 `build.log`、`quote.log`、`pg1.log`、`results/pg1.trx`。夹具已停止，授权端口无监听。未运行全量或无关专项；未对外发布。
