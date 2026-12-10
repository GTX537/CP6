# WP07-16 采购取锁探针与原件准入

DEV-2 从 `origin/main@125e6a4685f1fd38e1aad40a0ed8c63ea5276ff2` 登记 `codex/wp07-16`。直接前置 WP07-06、WP11-67 与库存探针基线 WP10-14 均为 DONE。执行证据在 `D:/CP6-test-artifacts/WP07-16/exec-20261210T082755Z`。 [任务定义](../../task-definitions.json) · [跨 Owner 事务裁定](../../decisions/DECISION-20261210-cross-owner-rc-admission.md)

## 取锁探针

| 实际入口 | 到达阶段与物理地址 | 结论与证据 |
| --- | --- | --- |
| 公开 `PreparePurchaseAsync`，本币及外币 | 观察连接先读取已提交的同租户 `OWNER_CALL`，随后在准备事务到达 Stock 预收集和 PO 原订单门时截停。两种到达顺序均核对真实 Stock Canonical／叶 advisory 地址。 | 两种顺序均先在 IAM 共同根等待。等待模式是事务 ID 的 `ShareLock`，后到方尚未持有采购／Stock advisory 锁。排队后两个事务完成。主线 TRX 中 4 例通过。 |
| 公开 `PostPurchaseAsync`，本币及外币 | 同一已准备的 IN 请求及 GR 许可。对照实际 Stock 预收集和同一 PO 根，观察提交和确认的 40001 原键重试。 | 两种顺序均在 IAM 串行化，4 例通过。读者先到时公开写者各观察一次 40001 后以原键完成。写者先到时两个事务均直接完成。 |
| 外币原披露、GR 原许可和 VOID、PO 生命周期 | 外币准备／过账先经过运营关系门及 FX 披露，再进入 Stock Canonical 和 PO。RC 演练采用采购、Stock、FX 顺序，并执行 WP11-67 的最终复核。GR 和 PO 专项采用真实产品入口。 | IAM 串行化使上述相反请求不能同时进入业务锁区间。采购本卡交付专用准入读端口，公开写入口沿现行顺序运行。 |
| 通用 `SealWithinOwnerAsync` | 通用本地封止在有计划分支先预收集 Stock，再请来源提供闭合证明。采购接口在该闭合分支返回空。 | 静态对照。准备及过账以各自公开入口实际写阶段为准。 |

主线 `baseline-lock-and-red/baseline-lock-and-red.trx` SHA-256 为 `32f62b1819857dcfb730f9e26654c0e3268301b224dc0cf47847fb94d1604b9d`。8 个真实锁序用例通过，第 9 个用例记录旧质量门拒绝 RC 且独立端口缺失的预期红态。TRX 输出保留会话 PID、阻塞方向、地址和结果。结论适用已验证的公开采购入口及带 Scope 的 RC 消费者。直接参加者仍须由调用方取得共同前缀，其他库存及运营入口继续由 WP10-53 验证。

## 专用端口与原件边界

1. 消费者使用同一可信租户、`CP6Context`、连接及原生 `ReadCommitted` 事务，先取得身份共同根和 `ScopeAuthorizationLeaseV1`。`HoldReceiptForAdmissionAsync` 通过已提交指针定位，先取 PO 原订单门，再取适用的 RFQ 文档及采购组、PR 原 head、站点披露行与 grant，最后取 Arrival 与 GR。本事务同根复用已有登记，保存点回滚清除随之释放的锁登记。
2. 调用者以 IN 已提交原计划定位 `StockPlanRef`。`LocateStockForAdmissionAsync` 给出现有库存门所需的准确地址。调用者按场景持 Stock 关系门、Canonical／叶和 IN source、request，随后使用 `ReadSourceForAdmission` 复用 IN 普通披露、Stock 原计划和原结果比对。采购核原许可、原信封同体、Stock 已提交操作、逐叶实收量及原结果摘要。当前预算与 PR 当前 `PROTECTED` 资格留在各自的签发和执行入口。
3. 锁后按现有 PO／RFQ／PR 权限判断披露。RFQ 重新展开原组、文档、状态、覆盖和递归引用。授权采购包沿原 PR 修订取精确份额和六位数量。FX 原率、历史选择和绑定结果统一调用 WP11-67 三个准入入口。递归读取先完成所有 FX 检查，随后执行适用的财税历史读。 [WP11-67 已交付合同](../WP11-67/DELIVERY.md#wp07-16-采购接线合同)
4. `HoldActualQualityBasisForAdmissionAsync`、`HoldPurchaseForAdmissionAsync`、`HoldMappingForAdmissionAsync` 和 `ReadAuthorizedCurrentForAdmissionAsync` 向 IQC／QAP 提供同一 GR 叶的商业依据、映射和总体。按值比较已选部件 UUID，保留原数量、单位、范围和摘要。来源缺失、未实收、已 VOID、部件不符及失权均走采购隐藏合同。调用方提交点复核 Scope、采购原件及 FX 上下文。

专业到货、库存签发依据和 QAP 专业映射需由注册的 `IGoodsReceiptAdmissionProfessionalSourceV1` 证明已提交性、原件读权及决定性行的原写门。隔离库使用显式模拟的专业原件、真实 PostgreSQL 事务及实际 GR／PO／RFQ／PR／IN／Stock／FX 服务。真实专业来源覆盖由 WP09-03 按采用场景补证。

## 共用逻辑与前滚

| 文件 | 变更用途及旧调用依据 |
| --- | --- |
| `GoodsReceiptProviderV1.Inbound.cs` | 追加历史适配器和取锁定位。旧 `ReadGrant`、当前预算、Stock 写参与及原 `RECEIVED` 写入继续走原方法。 |
| `GoodsReceiptProviderV1.Quality.cs` | 新旧两支共享相同的叶、范围、数量及专业原件校验。`HoldQualityLeaf` 继续检查 `Serializable`。 |
| `GoodsReceiptProviderV1.Scope.cs` | 追加采购锁计划和随事务保存点回滚的有效性检查。旧 GR 根获取及 VOID 留在原方法。 |
| `GoodsReceiptStoreV1.cs` | 复用稳定事务锁登记，准备准入专用 SQL 谓词。普通 PO／RFQ／PR 查询不依赖 GR schema 的额外授权。 |
| `PurchaseOrderCommercialOwner.cs`、`.Receipt.cs`、`.Authorized.cs` | 增加已提交 PO／采购包重读与 FX 历史分支。普通披露、对象权限与当前 `ReceiptBudget` 继续走各自合同。 |
| `RfqRevisionOwner.Handoff.cs`、`.Store.cs` | 追加文档、组和 PR 根收集，沿用引用展开及读权约束。`ReadPoGroup` 的原生 Serializable 检查继续生效。 |
| `PurchaseRequestSourceOwner.Queries.cs`、`PurchaseRequestSourceOwner.cs` | 在已持 PR 物理行锁后读原修订和份额，沿同一动作、字段和部门判断读取准确站点。准入披露只重读此前所持站点行。旧 `ReadAccess` 仍使用 `pr_access_for`，`RfqLeaf`、`RfqProtected` 分别维持原事务门和原执行谓词。 |
| `20261210090000_PurchaseRequestReceiptAdmissionV1.cs` 和 `IdentityDirectoryCoreCatalogV1.json` | PostgreSQL 原行 `FOR SHARE` 需要表更新权限。新增 PR 自有的三个 `SECURITY DEFINER` 函数，分别持 head、站点披露和 grant 的物理行。按业务原表及 schema 的直接权限派生 `EXECUTE`，站点函数另继承 `pr_access_for` 的直接执行边界。前滚保留原数据、表结构和表 ACL。Core 审查目录增加这三个函数和该迁移。 |
| `GoodsReceiptProviderInboundPostgreSqlTests.cs`、`PurchaseReceiptAdmissionPostgreSqlTests.cs` | 在基线夹具补齐可选的 RFQ 历史原选择及实物 FX 使用绑定。旧用例断言继续运行。新增定向锁序、同体、量守恒、保存点和隔离 ACL 验证。 |

## 原验收片段与下游

| 原验收 | 本卡证据及接续 |
| --- | --- |
| `GR-AC011`、`GR-AC014–016` | 采购读门及部件不存在和撤权同体。完整导出、晚到机器入站及权限边界仍按原目标验收。 |
| `GR-AC020–022`、`GR-AC033–038`、`GR-AC044–046` | 同一已实收 40 量样本，以同一原计划、原请求和 Stock 摘要对照旧读门。按原件拒绝暂存、未收和同域错误部件。完整业务场景沿 WP10-14 和原验收目录接续。 |
| `GR-AC049–062`、`GR-AC082`、`GR-AC097` | 取得原质量依据和实收范围，验证并发 VOID 后新读拒旧全叶。实际 IQC 样本、测量、历史 FAIL、同槽恢复、质量后继及商业接受分别由 WP09-03 和原后继责任卡验证。 |
| 其余原条目及修订验收 | 继续使用既有 199 条原场景映射。此次隔离证据用于准入片段，原目标业务状态仍依台账实际验收。 [原验收目录映射](../WP07-06/AC.md) |

任务定义的唯一直接下游为 WP09-03。按上列四步在其原生 RC 事务接线，以准确 `POSTED` IN 请求和 `SUCCEEDED` Stock 原结果确认同部件，再采用当前可披露的采购叶。该卡继续完成 QAP／TaskContext 的专业参加者、最终授权复核和原 IQC 验收。真实环境及库的迁移与部署由原授权流程接续。

## 本地验证

隔离 PostgreSQL 18 使用 55471，适用二级夹具时使用 55472。实际 HTTP 启动使用 55474–55479。NuGet 恢复和最终 Release 构建完成。
最终受影响集 316 项，通过 313，失败 3，跳过 0。
本卡新增 20 项、权限反射与种子 145 项、身份目录 58 项均通过。三项失败均已用主线同名程序集复现相同错误，分别为 RFQ 投影 HTTP 503、旧库存财务内存测试的采购入库和盘盈凭证金额。原 GR 40／60 收货恢复用例隔离验证通过。
身份目录初次执行有 26 项在夹具初始化被拦截。六个集合使用各自全新目录补跑原项。安装 CLI 用例补齐实际 apphost 后另行复验。下表保留每次 TRX 原始计数。汇总按同一用例的补跑实际结果计入，并复用首轮已进入测试体的 32 项。

| 组 | 通过／失败／跳过 | 进程退出码 | TRX SHA-256 |
| --- | ---: | ---: | --- |
| purchase-isolated | 1／0／0 | 0 | `1b3baf89be025a9bc4e0407eb2c4505eb71a6d6c66ca0c9dafa1a7afb3b836a7` |
| purchase | 52／1／0 | 1 | `15ec22d5fa33ca3ab5571c0809710b119e484b3e63b4f2677d09fd947a54d869` |
| stock | 25／2／0 | 1 | `4d188cc5a2fcccd9a05e8c67770f30e0c22438ebc4a9e4ee82b9330b284bc04b` |
| qap | 5／0／0 | 0 | `1b95c1431582e3e017a49fe7bd7f436a478e3f04b46d12a426875d96290e5115` |
| fx | 7／0／0 | 0 | `50d3d42410602caa3a9337be62168d0bb365f450bbecc321eab52e683eeaed0f` |
| admission | 20／0／0 | 0 | `147de90985ccc0f7ff73bfedc546410a58976d1ce3490e5b19e2aeb7221744da` |
| permission | 145／0／0 | 0 | `f9c3482e0ebb31955f24072e0757783ac507398712eba65f3dc08a5c0b73026b` |
| identity | 32／26／0 | 1 | `d9b996943735a61cc404e88a0a0fdcb0c0f15efac957252188838c40b80fb679` |
| identity-recovery-crm | 11／0／0 | 0 | `0acadbe6052ded8fe935d384b4ec2df1f3f2b93f3aaac6c611d75303b066321e` |
| identity-recovery-authorization | 6／0／0 | 0 | `327ab55364cceb0cfce54280da641312492c920774fcf09b72c409dbf62c9e03` |
| identity-recovery-business | 2／0／0 | 0 | `1e8bbbd45e7525873abd079d1ea00281fb636b4efebb006cbca2ee86f876a745` |
| identity-recovery-core | 5／0／0 | 0 | `8576b0bf634d98c91cc4b1d4976a71e05a62533f51d7c9d8ae1d2baf2ae1a3bc` |
| identity-recovery-installation | 0／1／0 | 1 | `d579685600da004eb77f23db77353a8bed36d7059729d899bde3d85c4d8d2ba4` |
| identity-recovery-installation-recovery | 1／0／0 | 0 | `69949c6e707c9f7343eaea7e0e4d30050b51416eaa959083a042170e75e62633` |
| identity-cli-final | 1／0／0 | 0 | `8b1a5b9e2b42ad94a464a14ea959f9e3cec95b11d5dbf7b32ca2615b7bb33f27` |

动态 HTTP 类 `IdentityDirectoryHttpPostgresTests`、`IdentityDirectoryConfiguredHttpPostgresTests`、`IdentityDirectoryConfiguredHttpMatrixTests` 未跑，原因是席位并行。
本卡专业适配使用已标记的隔离模拟。完整部署、真实库迁移和实际 IQC 验收沿各自出口接续。

主线对照、PR 站点定向及审查目录生成原件

- `candidate-site-reuse-2/candidate-site-reuse-2.trx` 为 3 通过、0 失败，SHA-256 `bcf6dcc598ee927cc6f79f2471d2086cb4fbb80fbcb0e06a7198b144c4609821`。
- `core-catalog-site-final-2/core-catalog-site-final-2.trx` 为 1 通过、0 失败，SHA-256 `8c2a066dec3b2eb587d04df45c9e0c55dc9122d2e94b9b625e7b9b09a51239d3`。
- `baseline-purchase-comparison/baseline-purchase-comparison.trx` 为 52 通过、2 失败，SHA-256 `0ed7a695e73299b50c7255aae02f5f11a135fde999303f6b56eb5f59ea6334a3`。
- `baseline-rfq-order-1/baseline-rfq-order-1.trx` 为 0 通过、1 失败，SHA-256 `42478c57daaaaf55e56b15e9adfe1a16bbc47f017d7b31bd92807a888125ee11`。
- `baseline-stock-finance/baseline-stock-finance.trx` 为 0 通过、2 失败，SHA-256 `6f811c2d06cb42a1c2b8a1492bfbdcbaf3da90a42961b15438544e556229f2f5`。

## PR 与独立复核

候选交付为 [Draft PR #1409](https://github.com/GTX537/CP6/pull/1409)，产品候选 `f47117785c0d88fdf156e133c5716bb7ba3c62f9`。本记录为卡级候选验收；须由总控复核，PR 合入受保护 `main` 并核对远端同时包含产品候选及台账提交后，交付证据才生效。`PUR-GR-01` 的原验收和下游实际采用仍按上述出口接续。

总控独立复核结论为 **PASS_WITH_NITS**，回执原件 `D:/CP6-test-artifacts/WP07-16/coord-verify-20261210T110935Z/RECEIPT.md`，回执 SHA-256 `2f2fc7ef9488764563cff3c9b1980bda61ad574a9ecf7533983d3feebe034f60`。七组原始结果为 223 通过、2 失败、0 跳过；FX 登录超时单项复跑通过后，按 225 个唯一用例计 224 通过、1 失败、0 跳过。八个同址取锁探针验证公开入口的原写顺序保留；权限组 145／145，Core 目录生成结果与候选逐字节一致。

- RFQ 撤回断言失败与执行方历史主线 `baseline-rfq-order-1` 的方法、错误消息及首个源码位置同指纹，消息 SHA-256 为 `f5f0ff98e23ecc55b83d042587753156a0280e60205a442f3d260641f4e82750`；复核期间新跑的主线同名隔离用例通过，故保留其间歇性。执行方原 316 项中仍为 313 通过、3 失败；原 RFQ 投影 HTTP 503 和旧库存财务两项均有主线同指纹，不改写为通过。
- FX 首轮登录前置超时，单项隔离复跑通过。复核流程中曾有输出超过 20 KB 及首次补列漏设运行环境的问题，回执记录了后续有界读取和正式预检，不改变产品结论。
- 本次复核使用隔离 PostgreSQL 18 和标记的专业模拟；三个动态 HTTP 类、真实库及真实 IQC 采用未在本次完成，依原出口接续。

以下原始 TRX 的 SHA-256 摘自独立复核回执；补跑为相同用例的复验，不与原始组重复相加。

| 组 | 通过／失败／跳过 | TRX SHA-256 |
| --- | ---: | --- |
| candidate-admission | 20／0／0 | `76465e9078f4812d23bfdecae5bc4f5999ba3eaf04825bf7e7abb965f2a38b72` |
| candidate-inbound-legacy | 1／0／0 | `0a5f82a807d52d2b51863455b26b817da5ab51354353fabbe8dada1ac4d3f451` |
| candidate-purchase | 42／1／0 | `323577490a238c7b31048653cfd0a55db73804933ce0f3cffebaeb7e062a5c60` |
| candidate-inbound-protocol | 4／0／0 | `f19079900fb552a443765bbd81e8ca06ef09ec5013e4590381b07bf9e3db13f3` |
| candidate-fx | 6／1／0 | `d8ebe95341c215af04f2b8e9416497b6a93751276ea5250c4d9225fc799aa561` |
| candidate-permission | 145／0／0 | `e9f32d9246fc579ac12b01ddf7c892528fcaf7718ba80919b2b61bac6cb186df` |
| candidate-catalog | 5／0／0 | `833f7918614afa955f577daf9ad47409ac6a943e6aaa6f443d366b02390ed40d` |
| retry-fx-login | 1／0／0 | `75fcb74fed810654e554b2f6dcda6795ada2028cbb02cbc8e9a5fb095a1afdcf` |
| baseline-rfq-withdrawn | 1／0／0 | `419b3a8355164c6e37267b87602de2ac85a7e2b1101ab3cbdc54bb92a5a5a9d9` |

## 有效时间与预算

执行 `D:/CP6-test-artifacts/WP07-16/dispatch-20261210/launch.ps1` 的末次写入时间为 `2026-12-10T08:26:36.9499000Z`，同目录 `run.done` 的末次写入时间为 `2026-12-10T10:24:05.0752563Z`。据原件精确时间计算有效时间 **7048.125 秒**；仅按整秒时间戳计算约 7049 秒。独立复核与本台账工作不计入。

M 卡预算 14400 秒按已授权划拨自 WP07-06 的剩余预算，未用 7351.875 秒，低于 21600 秒强制拆卡线。
