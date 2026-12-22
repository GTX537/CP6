# WP08-05 材料义务账与 MAT-MRP-RESIDUAL 只读提供者

Main，DEV-2，codex/wp08-05。基线为已核准的 origin/main@8090a11bad1e1c5ebf3d395cbeb788b7c712fad1。按 [任务定义](../../task-definitions.json)、[原卡](../../task-plans/WP08.md#wp08-05)、[MES-MAT-01](../../../design-handbook/modules/MES-MAT-01.md)、[MES-WO-01](../../../design-handbook/modules/MES-WO-01.md) 及 [R1](../../../design-handbook/remediation/05-planning-material-mapping.md) 执行。保留 [原验收与修订映射](AC.md)、[写者与旧入口](WRITERS.md)。

## 交付边界

WO 在真实建单事务中生成材料行、义务和逐份额转移原件。MAT 消费同事务移交，记录应用回执。Planning 仅有读取和原键恢复端口。未实施上游大载荷审批协议、完整领退耗、追加料、成本结转、Planning 正式 Seal 或部署。

|来源|采用与未采用的范围|
|---|---|
|S01-02、S01-05、S02-00|原生十进制字符串、稳定标识、封闭 JSON、PostgreSQL 和租户复合键。|
|WP02-10、WP02-13、WP02-13b|复用 OperationsOwnerV1 的当前身份、范围、事务图锁、最终复核和 MainOwnerOperationJournalV1。ScopeAuthorizationFenceV1 保持同连接 ReadCommitted。|
|WP05-10、WP05-12、WP05-39、WP08-03|保留既有工程来源、冻结基线、输出关系、配置解析和建单入口。实际材料处理从 AssembleIntake 的受信工程输入边界开始，非空工程输入在隔离测试中模拟。|
|WP08-04b|只取原根、下达和暂停头，PENDING 无法证明材料承接。|
|WP10-05、#1474|复用真实用途检查、当前切点、StockSourcePageV1 完整性、原区间、Claim、库存腿和当前披露。使用已提交 PostgreSQL 快照核对创建请求与实物回执，不以墙钟顺序推断已提交。|

### 接线与恢复

1. 计划/工程提供者实现 IWorkOrderMaterialPlanSourceV1，持有来源预算并返回逐发生、逐工序的计划量、原派生义务、份额坐标、保护、技术规格、冻结绑定摘要与单位转换。WO 不从当前 BOM、完工量或旧领料累计推算。一个发生跨多个消耗点时须逐一给出有依据的分配。无法唯一解释的替代组合拒绝。材料原件为空的历史工单继续走原路径。
2. 建单沿用认证根、业务图、Scope、许可和工程读门。取得来源参加者后按稳定来源排序加锁，核同源份额不重叠。WO 先分配不同的行号与义务号，将原件纳入快照摘要。建单、转移、MAT 收件、预算回绑和审计共用一次提交。最终重核来源、Scope 及本笔实际写入的回执。后继物理写不在本卡。永久保留原业务键，重发只能重取同一回执，同版异体独立隔离。
3. IMaterialReadSourceV1 负责已认证调用者、原义务、用途与目标 Scope 的授权，以及专业事实序列和当前保护。服务端核租户、主体、环境、模式、权限和绑定，读取与原键查询均检查当前披露。生产未配置来源时拒绝，测试模拟没有生产注册。工作台用 mes-work-order 的 query 与 material.read。Planning 另须 MAT_MRP_BASIS_READ 和已认证的服务主体。迁移与新租户目录只登记动作，不给任何角色自动授权。
4. 读取先取得授权和受保护的当前头，再按同一库存 cut 核对用途、Demand、技术、池、原回执与 Claim。对照原消耗、逆向、线边和退回，按根及半开区间拆分，已占与已耗只计当前阶段。低精度无法无损表达时拒绝。净模式返回毛责任减覆盖并集和全部已抵项，毛模式给毛责任与空已抵集合。两者均排除已经使用的物理成员，保留仍占用的证据。缺页、重复归属、交叠未知和相交未决禁止正式资格，未知不向页面或 Planning 输出零。
5. 捕获按租户、consumer、1.0.0、requestKey 定位。库存切点、源窗口、原生 RemainingBasis 字节、请求与返回字节及日志同事务追加。nativeRemainingBasisRef.digest 为所存完整原生字节的 SHA-256。捕获自身摘要的输入为 captureRef.digest 置空后的完整结果。按原键取历史值不重新计算当前量，也不代表当前 Seal 准入。40001、40P01 经确认回滚才整笔重试，提交未明只查原键。

### 入口和前端响应核对

|入口|行为|
|---|---|
|GET /api/mes/work-orders/intake/{rootId}/snapshots/{snapshotId}/materials|工单回执下的“读取当前材料责任”，按义务列出实际阶段、原代表与保护。|
|POST /internal/mes/material/v1/materials/{id}/remaining-basis|按原版号和完整当前向量读取原生 RemainingBasis，缺必要依据不提供确定量。|
|POST /internal/mes/material-obligations/{materialObligationId}/mrp-basis/v1/read|MAT-MRP-RESIDUAL-READ/1，请求字段严格按 1.0.0；生产者给出 MAT-MRP-RESIDUAL/1。|
|GET /internal/mes/material-obligations/{materialObligationId}/mrp-basis/v1/reads/{requestKey}|当前授权下取原捕获，原键缺失与无权同体。|

|比较对象|比较字段|缺字段处理|
|---|---|---|
|建单与材料查询|工单根、工单、快照、摘要和请求序号，身份变化作废在途结果|两侧均要求自有、非空，UUID 按值比较，缺失或不符不显示。|
|材料承接|材料义务、回执、转移 owner/id/version/digest|只认 MES_WO。任一侧缺字段、空或错 Owner 均拒绝。|
|数量|精确字符串和 unitRef 的 owner/id/version|已知量缺失或非法不显示。仅合同允许的未知量展示“未知”。|
|本次观察|observationRef、材料版本、asKnownCut 的八项来源，核绑定与转移的 owner/id/version/digest、工单、义务和库存摘要|缺项、空值、错误 Owner 或原件不符均不显示。部分或未知还须有服务端给出的 missingScopes 和 missingItems。|

新增面板只有 GET，不产生草稿或写意图。身份、权限、对象改变或卸载时清空视图，晚到的成功或失败结果均不应用。

## 验证边界

隔离证据根为 D:/CP6-test-artifacts/WP08-05/c1-20261219T223351Z。工程、计划份额、许可和执行意图输入、专业用途限制、质量与外部动作通知由明确标记的隔离夹具提供。WO 组装、建单和写入、来源预算回绑、MAT 应用、真实 WMS 库存过账和读取、权限和事务均由对应实际代码运行。页面回放使用 PostgreSQL 用例导出的真实上下文，只替换浏览器身份及 HTTP 传输。

首轮 D:/CP6-test-artifacts/WP08-05/exec-20261219T213736Z 保留两次 ITERATION_REVIEW_OA_SNAPSHOT_TOO_LARGE，单个成员分别 280612 和 266208 字节，均超过整份 262144 字节上限。无材料 CP22 对照 1/1 不计材料采用。C1 没有再运行上述全链。真实非空送审和实际外部采用未通过本卡证明。

|验证|结果与本地证据|
|---|---|
|后端构建|十项目 Release，/m:2。build5.log 为 0 错误、315 警告。受测树 3972b148705b2158053256ae2ea6bf6e457c2a90，测试后只补本段交付记录。|
|必要后端用例|final/summary.json 35/35，0 跳过。普通回归 17，Core 目录和依赖目录 2，业务组 16（本卡 10、相关旧例 6）。前滚至 20261219224500_MesMaterialObligationsV1。pg-verification.json 复核 TRX 计数和三组端口。|
|红态与复验|contract-red.log 为初始缺少读取端口，build1.log 为命名空间冲突。probe1 的 1 例 SCOPE_MAPPING_REQUIRED 由于隔离夹具只检查全库环境。改为核租户、环境和 WF_AUTH 后 probe2 10/10，增强逆向及双行回滚等探针后 probe3 4/4。最终候选另按上行验证。|
|读合同|wire-final.log 核 10 个正反设计样例及最终 PostgreSQL 捕获的请求和净量响应。check-wire.py 对照本版 schema 使用的字段约束及原脚本的数量断言。|
|页面|web-spec1.log 为材料面板与下达面板 45/45，typecheck1 为 vue-tsc 成功。browser1.log 和 materials.png 为单次隔离回放，使用 probe2 的真实读取结果，验证净 40、展开原义务和 375 像素布局。未登录生产系统。|

原始命令、后续主线核对、A–H 和附加五项见派工目录 RECEIPT-C1.md。尚未推送或创建 PR，远端采用、席位处置和跨机独立复核由总控接续。

## 独立复核返工 R1

本轮以本地已核实目标 `75902bec68e7b64a26810636254cf6323cadf2e4` 和原执行头 `f3d5d99835fa47c00f16be48f50d7c36c484892c` 为准。前述交付状态属于 C1。本次仅在原分支修正草稿 #1486 的材料读取与显示，未操作远端。

|复核场景|处理与验收依据|
|---|---|
|未决动作跨页|按 ActionId 分组，完整内容相同只列一次，重复仍标 UNKNOWN。种类不同或一页缺少另一页给出的数量时，不任选其一。原窗口保留两页，面板列出待核实的动作标识。原生与交接只列可确认的动作，保护不变。单条相交未决仍为 PARTIAL。|
|责任 10、覆盖 20|超过毛责任的份额整体退出可抵集合，原责任、库存切点、原始占用和保护保留。即使另有 30 留在原处也不借用。两模式均为 UNKNOWN，数量为 null，只准诊断。生成和复读均核单份额、合计、状态与原生清单。旧不合规捕获按不可用处理，不改写历史。|
|本次观察|服务端用本次原生依据的引用标识观察切点，显示每项量的来源及同一切点下的八项证据。无法证明净量时按当前交接覆盖口径标出未证实的请求范围，列明缺失或冲突原因。重新读取区分切点未变和已更新，切换身份、工单或快照时作废在途结果。|
|已抵 20 中 10 受限|隔离专业来源先给 [20,45)，与占用 [0,20) 接边。再加 [10,20)，旧向量不能签发新读取，原键仍查得净 40。完整后继毛量 60、可抵 10、净量 50，原占用 20 及保护保留。Planning 的 170→180 与正式 Seal 仍由下游验证。|

定向用例见 `CP6.Tests/Mes/MaterialResidualPostgreSqlTests.cs` 与 `MaterialResponsibilities.spec.ts`。工程、计划、许可、专业限制和动作通知沿用隔离模拟，材料计算、WO 建单、库存占用、切点和 PostgreSQL 持久化使用实际服务。PostgreSQL 12/12、面板 6/6、vue-tsc 和一次隔离浏览器回放通过。按 1.0.0 本版字段约束及原脚本的数量断言检查 16 组首次响应与原键回执，32 份均符合。两次工程送审 422、WO-AC-079／17.1 导出联验及真实消费者未跑项均未重试。验证证据在 `D:/CP6-test-artifacts/WP08-05/r1-20261220T075756Z/`，实跑与复用边界见本次派工目录 `RECEIPT-R1.md`。

## 剩余出口

|直接依赖本卡的任务|必须接续的工作|
|---|---|
|WP06-07|按份额展开需求、净毛模式、去重及算法算例。|
|WP06-08|完整输入捕获及正式 Seal 时重验原向量、保护、技术和权限。|
|WP08-06|领料 MOVE、消费 CONSUME、退料及反冲，旧写者切换与同事务实际效果。|
|WP08-07|真实工序执行、Basis、报工及计量预算。|
|WP14-05|追加料、报工、入库、领料等真实跨域链。|
|WP14-08|跨域撤权、未知提交、迟到与恢复。|
|WP14-09|旧写者兼容、前向迁移及应用回退演练。|

另保留 WP08-13 的追加料责任后继、WP08-14 的未决后继、WP11-42 的成本应用和冲回。WP08-03 交接的 WO-AC-079／17.1 下载首字节鉴权无本卡新增下载入口，原联验未跑。MES-MAT-01 总目标保持开放。
