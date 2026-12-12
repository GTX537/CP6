# WP08-04 工单下达与当前执行准入

开工基线为 `2baae48a20a7cbddabd60070b81a41238d5f24a2`，DEV-1 分支为 `codex/wp08-04`。直接前置 11 张，递归采用的前置及拆分余卡共 73 张，均为 DONE。远端任务分支和同卡 PR 的开工查询均为空。DEV-2 上的 WP04-08 与本卡的 Owner 和四个指定文件无互斥交集。

原范围、前置绑定及验收由 [WP08-04](../../task-plans/WP08.md#wp08-04) 固定。十一项 `source_refs` 为 [数据库基线](../../08-postgresql-baseline.md)、[实施评估](../../assessments/20261011/implementation-assessment.json)、[MES-WO-01](../../../design-handbook/modules/MES-WO-01.md)、[规划夹具生成工具](../../../../tools/build_planning_fixture_patches.py)、[计划与物料消费](../../../design-handbook/remediation/05-planning-material-mapping.md)、[夹具说明](../../../design-handbook/remediation/assets/planning-fixtures/README.md)、[生成配方](../../../design-handbook/remediation/assets/planning-fixtures/generation-recipe.json)、[夹具补丁](../../../design-handbook/remediation/assets/planning-fixtures/patches.json)、[闭环清单](../../../design-handbook/remediation/assets/planning-fixtures/planning-closure-manifest.json)、[静态验证](../../../design-handbook/remediation/assets/planning-fixtures/validation.json)和[操作验收目录](../../assessments/20261011/catalogs/operations.json)。R1 夹具的 1347 项静态检查及 `NOT_RUN`、`UNPROVEN` 采用口径继续由原件记录。

## 本地实现和验收口径

| 原范围 | 本卡实现及验证入口 |
| --- | --- |
| 对完整 Root 组核冻结技术、Source、QAP、资源和当前 Purpose | 从 WP08-03 原键及固定快照得到每个根的完整工序，核对精确快照、来源委托、原 REL 预约和完整 DEV seal。WP09-02 原目录、原 TaskContext 与当前判定须匹配，WP08-01 的预检、Claim、Scope、资源版本及归属由原门保持。已建单阶段复用原事务参加者和原物理锁。正式用途依赖 WP08-18，当前返回 `REL_REQUIRED_FENCED`。 |
| 下达生成准确准入与原回执，执行独立 | 同交易保存原命令、每根绑定与三路通知。下达回执返回 `RELEASED` 与 `REQUIRES_CURRENT_ADMISSION`。WP08-07 的执行参加入口重核新准入，保留其真实执行登记与最终决定。受控根的旧状态写者由本 Owner 的工单触发器封止。 |
| 控制后继与三个独立状态 | 下达、暂停各自保存原命令及 EXEC、MAT、SUP 待接收项。暂停仅停止新的准入，已发生事实与历史回执继续保留。三路接收、正式后验和迟到事实联验走各自责任卡。 |
| 现场受控技术包副本采用、替换、封止及原键查询 | 现场 WO Owner 读取来源方证明和冻结工序的准确文件版本，按指定副本槽追加应用记录。替换以原应用键比较，并封止上一副本。独立原键查询重查当前工单、包及成员读权。WP05-17 接入真实 PLM 发送和接收原件。 |

原命令、冻结快照、REL、DEV、QAP 和 RES 参加事务的顺序为现有 Main 授权和工单表围栏、命令键、已建单来源及许可、排序后的 WO 根、QAP 目录及政策、排序后的资源根。源头已提交检查在采用前执行，依赖原件在对应的写者锁保护下复核。回滚到保存点时，持锁登记随数据库事务状态退回。事务使用 `ReadCommitted`，授权租约沿用 WP02 已交付协议。SERIALIZATION／死锁重试沿用原命令和同正文，提交回包未知按原键查询。

| 原验收 | 证据定位 |
| --- | --- |
| 有效冻结工单下达，真实执行有自己的最终门 | `Wp0804_release_recovers_committed_original_and_keeps_execution_separate` 走真实工单、QAP 与 RES 准入，比较下达后旧工单状态、真实报工数、独立执行参加以及暂停后的拒绝。 |
| 技术撤回或缺 QAP，整笔拒绝 | 缺 QAP PostgreSQL 用例检查零通知和原建单回执；完整用例覆盖第二根缺口及文档撤回。 |
| 迟到的旧批准不能激活新快照 | 完整用例把已登记质量原件用于同一工程基线的另一准确制造快照，期望 `QAP_SOURCE_MISMATCH`。 |
| 跨租户／当前无权，原件保留并按当前读权披露 | 缺 QAP 用例比较第二租户与不存在的响应；完整用例重核快照、子键、下达原件和现场副本撤权后的隐藏响应。 |
| 提交结果未知，按原键恢复 | 完整用例注入事务回滚与提交确认丢失，按原键恢复既有回执并拒绝以换键再次下达。前端组件用例保留同一请求直到匹配回执。 |

## 旧入口和共用文件

| 文件 | 追加范围与回归 |
| --- | --- |
| `WorkOrderService.Intake.cs`、`WorkOrderService.Owner.cs` | 复用 WP08-03 原件读取及归属核验，增加已建单的同事务准入。旧 Issue 的既有流程保留，为已加入受控下达的根映射专用触发器拒绝。WP08-03 及旧 MES 生命周期用例复验。 |
| `ExecutionIntentService.cs`、`MainOwnerOperationJournalV1.cs` | 新增 `CREATED` 的最终参加及提交来源读取。旧原键、`PENDING`、关闭及旧日志查询沿原协议。 |
| `ReleaseReservationContract.cs`、`ReleaseReservationService.cs`、`ReleaseReservationStore.cs`、`DeviationClaimService.cs` | 已建单分支在原锁上读取精确 REL 预约和原 DEV Claim，旧参加者继续用 PENDING 分支。 |
| `ResourceWriteGateV1.Admission.cs`、`ResourceWriteGateV1.Requirements.cs`、`OperationsAccessV1.ResourceControl.cs` | 让具名下达帧参加既有 RES 的 NEW_ADOPTION，跨组资源按同一物理地址获取。旧排程和执行参数仍由已交付入口验证。 |
| `QualityPolicyOwnerV1.Mapping.cs` | 开放具名工单质量准备的已建单分支，MQA 的既有登记和最终采用继续传入原缺省模式。 |
| `WorkOrderController.cs`、`Program.cs`、`MesPermissionSeed.cs`、`OwnerPermissionRoutes.cs`、`MesPermissionSeedTests.cs` | 追加具名 API、DI 及逐租户动作登记。专用种子探针验证幂等且无角色直授。动态事务判权按动词与路由模板登记，原测试断言保留。 |
| `RequirePermissionAttribute.cs`、`MesPermissionAttributeTests.cs` | 工单下达的五个 GET 声明普通 `query` 动作，主动选择 404 同体。原权限过滤器的既有 403 和 Space 审计行为继续走原分支。独立探针比较固定 404 JSON 与缓存标头。 |
| `ExecutionIntakePanel.vue` | 原建单结果显示后挂接受控下达面板，原建单正文、状态码与旧入口维持现有合同。 |

### 旧写者台账

| 旧入口 | 准确写入范围与本卡约束 |
| --- | --- |
| `WorkOrderService.CreateAsync`、`UpdateAsync`、`DeleteAsync`、`ExpandFromOrderAsync` | 原手工、订单展开、编辑和删除继续走自己的对象 Scope、关联约束和原建单围栏。已冻结头、物料、工序及原建单日志受 WP08-03 保护。 |
| `WorkOrderService.IssueAsync`、`CancelAsync` | 原下达可更新尚未登记受控下达的工单状态，保留原 `issue` 权限和关联检查。登记了 `Main.Mes.WorkOrderRelease.Root.v1` 后，旧状态写入由 `mes_work_order_current_admission` 阻止。旧取消仍先核原工单及活动出库关联。 |
| `ProductionResultService` 的 `start`、`suspend`、`resume`、`complete` 及原报工 | 旧状态、时间及数量写入沿用原动作和报工事务。受控根的 `T_WorkOrder.Status` 变更受同一 PostgreSQL 围栏，独立执行采用由 WP08-07 接续。 |
| `QualityInspectionService` 原检验提交 | 旧检验及工单检验状态保留原校验。写到受控根的旧 `Status` 变更受同一 PostgreSQL 围栏，正式检验、入库与生产联验归原责任卡。 |

前滚测试覆盖受限旧写者与原数据兼容。旧报工和原检验状态用候选 MES 受影响组复验。 [WP08-03 原写者运行态列](../WP08-03/DELIVERY.md#运行态列)

## 原 AC 接续

改挂原件来自 [WP08-03 原 AC](../WP08-03/AC.md) 与 [WP08-17 原 AC](../WP08-17/DELIVERY.md#原-ac-逐条出口)。本表描述本卡的验证点和未闭合的完整场景。

| 目标及原编号 | 本卡检查和后续责任 |
| --- | --- |
| ENG-BOM-01 `AC-PLM-FB01-027` | 下达确认冻结工序和现行资格，准确的工具规格、实例和双工序实际验证由 WP05-21、WP10-36 接续。正式后验由 WP05-42、WP08-18 接续。 |
| ENG-BOM-01 `AC-CFG-015` | 固定 BOM 组成、许可、Site 和预约份额，按原来源拒绝缺失或失效许可。正式生产及实际领料接续 WP08-18、WP08-06。 |
| ENG-BOM-01 `AC-PLM-FB01-014` | MATCH、无许可的建单与原预约变更分别走真实 Owner 检查。正式用途或独立用途申请接续 WP05-42。 |
| ENG-BOM-01 `AC-PLM-FB01-015` | 原回执保留且新下达受当前许可控制。真实消费及历史采用并列接续 WP05-35、WP05-36。 |
| ENG-ROU-01 `AC-PLM-FB01-027` | 固定工序发生及资源资格，准确分开规格与实例。双工序场景接续 WP05-21，现场实例接续 WP10-36，正式后验接续 WP05-42。 |
| ENG-ROU-01 `AC-CFG-015` | 固定 ROU 及现场，许可和逐工序份额在下达复核。当前独立执行与正式用途接续 WP08-07、WP08-18。 |
| ENG-ROU-01 `AC-PLM-FB01-014` | 技术匹配与取得许可分别检查，许可缺失拒绝创建或下达。正式用途接续 WP05-42。 |
| ENG-ROU-01 `AC-PLM-FB01-015` | 原工序、许可和下达回执保留，新准入受当前头控制。实际消费与目标采用接续 WP05-35、WP05-36。 |
| ENG-ROU-01 `AC-PLM-PG03-M015` | 保留试制的准确用途；后续销售依独立裁决，由 WP05-42、WP08-18 接续。 |
| WO-AC-018 | 资源 Claim 重核原 Site、工序及许可窗口，变更日程接续 WP08-11。 |
| WO-AC-027 | Resource ReferenceCheck 无完整 Claim 时拒绝新下达。 |
| WO-AC-028 | 使用 NEW_ADOPTION 预检及执行 Owner 参加帧；正式采用接续 WP08-18。 |
| WO-AC-029 | 快照、Site、日期、用途和资源原件按值比较。全量计划变化接续 WP08-11。 |
| WO-AC-030 | 工序集合及所有必要 Claim 完整才提交。实际候选多工序及 UNKNOWN 责任由 WP08-18 联验。 |
| WO-AC-031 | 持久化回执与分路通知，原键恢复。三路重投和下游实收分别由 WP08-07、WP08-06、WP08-18 接续。 |
| WO-AC-032 | 下达保留执行待准入状态。首次投入、实际消费与出入库由 WP08-07、WP08-18 接续。 |
| WO-AC-033 | 采用 WP08-01 原工作中心及资源资格，工序执行所用的当前证据由 WP08-07 接续。 |
| WO-AC-034 | 外协专业授权、实际供应者和资源条件由 WP08-18、WP05-42 接续。 |
| WO-AC-035 | 暂停保护新准入，范围取消和恢复需 WP08-18 联验执行与原取消义务。 |
| WO-AC-036 | 暂停只建立新准入围栏，真实子作业及安全处置由 WP08-07、WP08-18 接续。 |
| WO-AC-037 | 新准入重读 REL、DEV，不延用原成功。重新启用和实际份额验证由 WP08-18 接续。 |
| WO-AC-038 | 固定制造快照，日程与资源变更由 WP08-11 接续。 |
| WO-AC-041 | 运行工作身份与下达命令分开，真实子执行防重由 WP08-07 接续。 |
| WO-AC-042 | 下达按冻结 Root Scope，子批预算与重叠保护由 WP08-07 接续。 |
| WO-AC-048 | 已提交回执和原键保留，真实 MAY_EXECUTE 绑定及恢复由 WP08-07、WP08-18 接续。 |
| WO-AC-077 | 本卡使用当前事务授权租约，后台持有人续办、过期与复活由 WP08-18、WP14-08 接续。 |
| WO-AC-082 | RES 当前不成立时阻新准入。有效运行停机证据及实际执行由 WP08-07、WP08-18 接续。 |
| 原文 17.1 下达任务 | 本地核对下达 Owner 及原键，后续真实接线依下表。 |

## 下游与剩余出口

| 直接依赖边 | 实际采用及联验 |
| --- | --- |
| WP05-07 | 从工单准确快照、工序资格和原结果核双角色工具文档与影响。 |
| WP05-17 | 连接真实发放和当前撤回、现场副本原应用及封止；纸本去向按 WP05-17 的独立承接处理。 |
| WP05-23 | 试制申请绑定准确用途、原意图、真实根及下达回执，联合取消与恢复。 |
| WP05-27 | ECN 逐对象从历史与当前实际适用结果核采用，闭合相关影响。 |
| WP05-36 | 逐目标核真实下达、现场与后继代次，保历史及当前受阻的各自证据。 |
| WP08-06 | 接 MAT 通知、准确义务与材料数量，不由下达直接构造库存成功。 |
| WP08-07 | 接 EXEC 的实际执行资格、工序、预算、报告、计量和有效运行事实，保持最终执行门。 |
| WP08-11 | 真实日程、换机六阶段、资源重新判定和原结果。 |
| WP08-18 | 接 WP05-42 后验 Purpose、正式 DEV 多限制与 REL，联合实际生产、Source、QAP 和资源。 |
| WP14-05 | 制造追加料、真实报工、质量入库及领料闭环。 |
| WP14-08 | 生产语义的撤权、未知提交、迟到及完整恢复。 |
| WP14-09 | PostgreSQL 真实租户旧写者兼容、前滚及获准后的回退和写者切换。 |

来自动作原件的 CP22 份额继续随已提交 WP08-03 快照可查。真实 PLAN 来源与份额当前门由 WP06-11 提供。带 CP22 原份额的工单在当前来源尚不可核时停在 `WORK_ORDER_SOURCE_CURRENT_REQUIRED`。 [WP08-03 的 CP22 剩余出口](../WP08-03/DELIVERY.md#原-ac-和后续依赖)

## 验证原件

本地验证目录为 `D:/CP6-test-artifacts/WP08-04/exec-20261212T023909Z`。实际环境为 Windows、PostgreSQL 18.6、.NET SDK 10.0.404 及 Node.js 20.19.0。验证脚本限定 DEV-1 端口，隔离 PostgreSQL、临时输出和编译产物位于本卡 `work/`。生产部署、真实数据库迁移和 PrimaryWriter 按授权卡另行验证。

执行期间 `main` 经 #1418 合入 WP04-08，远端核对为 `9f319e59903d361be5b2deeace95817fb7e6deb1`。两卡路径交集只有 `IdentityDirectoryCoreCatalogV1.json`，证据见 `logs/remote-overlap.json`。本候选按派工基线生成并验证目录。合入最新 `main` 后须以两组 Core 迁移重新生成和验证该目录。

交付前使用派工指定的注册表复核了五项互斥资源，未发现活动席位交集。DEV-1 保持本任务登记，其余两个席位在复核时空闲。登记及远端主线见 `logs/seat-delivery-summary.json`。

| 定向验证 | 当前证据 |
| --- | --- |
| 首个已建单预约探针红转绿 | `wp0804-red.trx` 得到 `EXECUTION_INTENT_NOT_PENDING`，SHA-256 `E9761E0591949E6C5DD7F5E48BFD6E618C8C6554BCF8BD72E166822549B7D766`。`wp0804-green.trx` 通过 1 项，SHA-256 `DD12CEF98E7C9F876F039893925F4DE9D42C8DA4EEE0F4A860473426152502AC`。 |
| 前端五个受影响规格文件 | 28/28 通过，`logs/front-vitest.json` SHA-256 `B0DE8B93BAADFC63F0395A07F86E7AA7E4292D86E59513BB581282067137FF5C`，`vue-tsc --build --force` 退出 0。 |
| Core 审查目录 | 生成探针 `Reviewed_catalog_matches_packaged_migrations` 通过。候选目录 SHA-256 `18FBDA629B2A9FEE046A4AAE3C9466EEA7D86DC1ECF67A6A90932A59C9BF5319`。`final-catalog.trx` 5/5 通过，SHA-256 `A5C36D9AD81252C73F9CBFC984406221C367C6555AA6FBC58451AC2463A17F33`。 |
| 权限反射与种子 | `final-permissions-v3.trx` 146/146 通过，SHA-256 `4DAB22163F7F9DFFF0317F7EB78BA610E1A91F316CEA777C0480F0C826DE284F`。现有 Space SQLite 并发种子用例未纳入 PostgreSQL 验收筛选。 |
| WP08-17 原执行意图回归 | `final-intent.trx` 3/3 通过，SHA-256 `EEFDBD2652A41B0278B703C97BEAA65DD66F09B3F5BC07EBF956723494F48445`。 |
| WP08-03 建单回归 | `final-intake.trx` 9/9 通过，SHA-256 `7A6479D92DA46981826A615C5B8BCC0F44D6D7BECC255F08A1AC3DD2BDDC429D`。 |
| PLM 许可、预约与偏离占用 | `final-plm.trx` 17/17 通过，SHA-256 `ACC8271051549C394864D1BA9A47774C198E71AB8E8D2EFEEA548BDDFCF95205`。 |
| WP08-04 前滚、当前准入锁与缺质量义务 | `final-new-guards.trx` 3/3 通过，SHA-256 `F3DCFD71CD6731F0C7FBECFFA8E0CA8FA2DC926C2A3845E0484AB9D8D842E229`。 |
| 既有工单与 `ProductionResult*` | `final-mes.trx` 54/54 通过，SHA-256 `E15C332E5C131A2356D0F4C49ED97038B0755071403B59A671542A3F9F445881`。 |
| WP09-02 QAP 与质量策略 | `final-quality.trx` 30/30 通过，SHA-256 `5AD176E9F10E22D716157CA9802D08FFB07D7C638E9A227215B261DBC9DF6DEF`。旧封闭 HTTP 合同的候选原件与主线原件 SHA-256 相等。 |
| WP08-01/02 资源门和资源事实 | `final-resource.trx` 35/35 通过，SHA-256 `6C4BA97C189E46D0E58ACABEB87F07EEBAF744DB0FE3B78028DF554E237FB5AD`。旧资源接口同一无效请求的规范化响应与派工基线 SHA-256 相等。 |
| PostgreSQL 迁移回归 | `final-migration.trx` 8 通过、2 失败，SHA-256 `A661EABBCE665E052FB8A66DF7740A7B857A81A15AFB1CDC04A656BD3ED09DFD`。两项失败的测试名、正文和首个堆栈位置与派工基线一致，逐项证据见 `logs/migration-baseline-fingerprints.json`。设备 Owner 前滚用例通过。 |
| 完整下达夹具定向检查 | `wp0804-effects.trx` 中完整场景的审批人缺项目读权，改用原签署夹具已有的独立项目成员。`wp0804-native-next.trx` 在 QAP 提交前报 `REL_OUTSIDE_WINDOW`，SHA-256 `51629149CF29292A663F7DB4FAB76B7509ED7BF28BCC2399E4C1948EF5C00847`。最终用例使用明确的隔离许可时窗与固定资源时钟。 |
| QAP 质量原件键红态 | `final-new-positive.trx` 中，旧准备接口返回单独的上下文摘要，读取方以已持久化的整份决定摘要查找，得到 `WORK_ORDER_QUALITY_OBLIGATION_REQUIRED`。SHA-256 `FB7318F397FA4BACD141EF8EA59FC8E40953AE71CC46EC1638E6B98035B6F549`。准备接口改用 QAP 存储实际返回的原件键，探针校验该键可命中完整原件且等于其正文摘要。 |
| QAP 原件键修订后回归 | `final-quality-context-recheck.trx` 的 `NONE`、`EXEMPT` 两项全部通过，SHA-256 `2B5A2A88E4A2280DCA55C3E893758DA8C24CA735204111CC78C107A1B25A44ED`。 |
| 完整下达验收 | 修订后的 `final-new-positive-v2` 已按 `--list-tests` 预检启动。隔离 PostgreSQL 在 07:51:33 UTC 记录了写通知前的 `40001` 故障注入，见 `logs/final-new-positive-v2-rollback-observed.txt`。以 `WP08-04-最终验证结果齐备.json` 中 `final-new-positive-v2-Test.done.json` 的计数与 TRX 摘要判定运行结果。 |

基线定向重放 4 项，2 通过、2 失败。`wp0804-baseline-compare.trx` SHA-256 为 `C70AB72334AE8551B73CC01C4A3786DAEDF304EB440B5ECA8BDAFFEDBFE95585`。

| 基线用例 | 观察结果 |
| --- | --- |
| `Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits` | `AssertSourcesReadOnly` 第 405 行，`Assert.True` 得到 `False`。 |
| `Business_partner_identity_forward_migration_observes_existing_rows_once_without_role_grants` | 第 286 行，实际动作集合比旧预期多 `command-result.audit.read`。 |
| `QualityFinal_old_closed_policy_entry_rejects_extra_mapping_before_writing` | 400 `QAP_COMMAND_INVALID`，零持久效果。固定响应原件 SHA-256 `5EEE155A1A36977F60FAC53A8FC8597D7964DEF690FFEB90928CE42B318054A4`。 |
| `Wp0801_postgres_unregistered_legacy_http_rejects_unknown_field_and_accepts_original_shape` | 额外字段 400，原对象不变。原形状重放成功。去除请求追踪字段后的拒绝体 SHA-256 `70796C702EC5E6CD98EADAE325A99DCC2BC72DB767B4ED0FF221197C048A579C`。 |

## A 至 H 自查及探针

`WorkOrderReleasePostgreSqlTests.cs` 沿用既有 PostgreSQL 夹具登记已提交工程、REL 预约、QAP 政策和资源 Claim。隔离夹具的 QAP 来源映射、专业资格与现场技术包标为模拟。产品入口对缺失或重复的专业提供者保持关闭。

| 项 | 检查位置与证据 |
| --- | --- |
| A1 | `WorkOrderReleaseOwnerV1.Visible` 使用普通工单 Scope 和统一隐藏响应。跨租户、同租户无权限、原件撤权分别取自缺 QAP 与完整下达 PostgreSQL 用例的固定 404 正文比较。 |
| A2 | `WorkOrderReleaseOwnerV1.OriginalAsync` 先核根对象，`DiscloseOriginal` 复核组内工单、QAP、RES 的读权。技术副本和暂停原键各有独立查询。完整下达用例比较不存在快照、工序 Claim、原键及撤权回执。 |
| A3 | 查询和原件恢复使用 `OperationsOwnerV1` 的 `Mes/query`，各方来源通过 `SourceAsync`。`HoldCurrentExecutionAsync` 同时要求 `Mes/start` 当前权限。 |
| A4 | `OwnerPermissionRoutes.cs` 只追加 `(HTTP 动词, 路由模板)`；反射及权限种子作为候选独立组。 |
| B1 | 原 Release API 单独登记。`WorkOrderService.Owner.IssueAsync` 仍走旧参数和流程。本次 PostgreSQL 触发器只封止持有下达绑定的工单，前滚探针核对原受限写者。 |
| B2 | 旧 DTO 保持字节合同。既有 `QualityFinal_old_closed_policy_entry_rejects_extra_mapping_before_writing` 和 `Wp0801_postgres_unregistered_legacy_http_rejects_unknown_field_and_accepts_original_shape` 在基线与候选重放。 |
| B3 | 受控工单的旧状态更新映射 `WORK_ORDER_CURRENT_ADMISSION_REQUIRED`，范围依据为独立执行门与 WP08-03 旧写者护栏。未登记分支由前滚、原 intake 与 MES 生命周期用例检查。 |
| C1 | `WorkOrderReleaseIdentityV1` 统一构造 Snapshot 与工序标识。服务用 `Guid` 比较，前端复用 `sameWorkOrderId`。 |
| C2 | API 的 `Guid`/`:guid` 与工单原入口一致，业务摘要沿用 `EngineeringProductValuesV1.ValidDigest`。 |
| C3 | `workOrderReleaseRecovery.spec.ts` 的“大写原键按 UUID 值匹配”及旧入口 JSON 大写 UUID 重放。 |
| D1 | 前滚 `Wp0804_forward_keeps_old_rows_and_derives_original_direct_grants` 验证清理默认授权和直接 ACL 派生。 |
| D2 | 同用例验证仅有旧工单写权的角色无新 schema 访问。新表采用原工单权限和原日志权限交集。 |
| D3 | 同用例验证 PUBLIC、纯成员直授为零，组成员行级访问、跨租户阻止及撤组失权。 |
| D4 | 同用例对迁移前后的两份旧工单执行相同规范化字节摘要比较。Migration `Down` 拒绝执行反向迁移。 |
| E1 | `workOrderReleaseRecovery.ts` 将原操作键、完整请求和 `identityStamp` 放在原工单快照的 session slot。身份不符时移除此记录。 |
| E2 | `WorkOrderReleasePanel.spec.ts` 通过真实按钮路径验证确认回滚后的同键同体、放弃后改稿换键，以及未知结果调用原键查询。 |
| E3 | `WorkOrderReleasePanel.capture` 每个响应检查请求序号、认证、原根和快照。组件用例先换工单再释放迟到响应，验证丢弃。 |
| E4 | 匹配成功、首次请求确定拒绝和确认回滚后的放弃共用 `clearReleaseDraft`；读取时换身份删除原记录。切换工单、卸载或变更权限作废在途请求；未决记录按原工单保存。 |
| E5 | 组件以 i18n 错误码映射确定拒绝和业务下一步，确认回滚给出原键重试，未确定结果保留原键。“缺 QAP”是决定前拒绝。 |
| E6 | 下表逐项说明比较字段、缺字段处理和用例。 |
| F1 | `ReleaseAsync` 在 `OperationsOwnerV1.ExecuteAsync` 的根事务中保存回执及三路通知。各参加者留在本地事务，缺 QAP 探针检查原建单及下达写集。 |
| F2 | 完整下达 PostgreSQL 用例用非查询拦截器注入 `40001`，下一次提交后注入丢失回包，同键找回原件并检查无重复三路通知。 |
| F3 | 完整下达 PostgreSQL 用例发起两个完整根的请求，第二根缺质量原件，核对两根仍可读为待下达。 |
| G1 | 本报告“下游与剩余出口”覆盖台账任务定义的 12 条直接边，ENG-BOM-01/ENG-ROU-01 的九个改挂缺口逐项映射。 |
| G2 | WorkOrder Release 直接使用已交付的建单、REL／DEV、QAP 和 RES Owner 入口。独立真实业务动作走各后继卡。 |
| H1 | `Wp0804_created_root_holds_original_reservation_and_rechecks_withdrawal` 排除保存点自写，并让另一连接的许可暂停与先取得准入的事务竞争。完整下达用例增加真实受控文档撤回与当前工程准入等待的观察。 |
| H2 | `Wp0804_missing_quality_obligation_leaves_no_release_binding_or_handoff` 对比外租户与不存在响应。完整下达用例逐字节比较已提交回执、技术复制回执、快照与工序子键在撤权及不存在时的响应。`Work_order_release_read_without_query_uses_the_same_not_found_body` 另外检查入口权限过滤器。 |
| H3 | `Wp0804_created_root_holds_original_reservation_and_rechecks_withdrawal` 用原 `WorkOrderAdmissionTrace` 统计执行意图实际 `FOR UPDATE`。准入与确认合计一次，保存点回滚后一次。 |
| H4 | 完整下达用例让两个副本槽都处于版本 1，用第一槽原操作键覆盖第二槽，断言 `WORK_ORDER_TECHNICAL_COPY_CHANGED`。 |
| H5 | 完整下达用例从原快照和原工序构造专业原件定位，原原件的错误快照被拒，正确快照取得 QAP、Claim、下达及原键恢复。跨代真实完成结果由 WP08-18、WP05-36 接续。 |
| H6 | 缺 QAP、两根完整组、切换快照、下达和执行分离、提交未知同键恢复都在新增探针。实际投料、生产与经济量守恒是 WP08-06、WP08-07、WP08-18 的下游口径。 |
| H7 | N/A，本卡为 CODE 卡。 |

原生探针见 [已建单预约与同锁恢复](../../../../CP6.Tests/Mes/WorkOrderReleasePostgreSqlTests.cs#L20)、[缺质量义务与跨租户](../../../../CP6.Tests/Mes/WorkOrderReleasePostgreSqlTests.cs#L100)、[完整下达与原键恢复](../../../../CP6.Tests/Mes/WorkOrderReleasePostgreSqlTests.cs#L211)、[前滚和直接授权](../../../../CP6.Tests/Mes/WorkOrderReleaseMigrationPostgreSqlTests.cs#L13)、[入口隐藏正文](../../../../CP6.Tests/MesPermissionAttributeTests.cs#L22)和[逐租户种子](../../../../CP6.Tests/MesPermissionSeedTests.cs#L162)。

| 回执字段 | 缺字段处理 | 探针 |
| --- | --- | --- |
| `operationId` | 两侧用 `Object.hasOwn`，要求有效 UUID，再按值比较。 | 两侧同缺和大写原键。 |
| `roots` | 两侧要求自有、非空数组，长度相等且每个根恰有一条匹配。 | 原根数量不同与重复根。 |
| `rootId`、`snapshotId` | 两侧用 `Object.hasOwn`，要求有效 UUID，再按值比较。 | 逐字段单侧缺失与两侧同缺。 |
| `snapshotDigest` | 两侧要求自有摘要，按规范摘要原文比较。 | 缺摘要的组件原键响应保留草稿。 |
| `lifecycle`、恢复 `state` | 两者都要求自有字段，回执生命周期须为 `RELEASED`，恢复外层须为 `COMMITTED`。 | 恢复用例只接受匹配的已提交完整回执。 |
| 恢复外层 `rootId`、`operationId`、`receipt` | 三者都要求自有字段，原根与原键按 UUID 值比较，内层回执逐项匹配。 | `workOrderReleaseRecovery.spec.ts` 验证外层字段缺失和仅从原型继承时均保留原请求。 |

## 正例补证

原 `final-new-positive-v2` 没有写出完成摘要或 TRX。停止后的隔离 PostgreSQL 证实，07:51:33 UTC 注入 `40001` 后，同键重试于 07:55:16 UTC 提交一份下达及三路通知，08:22:33 UTC 提交暂停及另三路通知，08:35:36 UTC 提交第二代副本。旧运行缺少完整的测试终态证据。

在旧数据库中，受控文档仍是 `AVAILABLE`。08:39:25 UTC 的 PostgreSQL 日志显示，取消的语句在等待更新 `cp6_platform_admin_guard_v1.root`，随后 PostgreSQL 快速关闭。原末段撤回探针使用任意被持有事务阻塞的查询判定成功，在平台授权锁处即可满足条件，无法证明到达文档锁。REL 参加者为当前事务启用原生工程来源围栏，补证夹具以独立连接核对撤回触发器实际使用的 `cp6_engineering_baseline_v1.source_guard_document` 上的物理锁、等待者及持有者，随后调用原撤回入口。保留 `40001`、已提交后丢回包和原有业务断言，测试附阶段记录和有界等待。

续做证据目录为 `D:/CP6-test-artifacts/WP08-04/exec-resume-20261212T091222Z`。旧运行时间线见 `logs/v2-committed-timeline.log`，取消和关闭记录见 `logs/v2-injection-and-shutdown.masked.log`。续做使用 `df837e701d33ed924fc2bcacd594410937eaf865` 编译并预检两组。正例和其余五项分别从 55440 和 55444 启动隔离 PostgreSQL，两组均设了单测上限和任务级看门进程。

| 续做组 | 结果与 TRX |
| --- | --- |
| WorkOrderRelease 配套探针 | 5/5 通过。覆盖原预约当前准入、保存点、撤权、缺质量义务、隔离前滚及权限。 `workorder-release-r2.trx` SHA-256 `3C8784F4AF889E84C7EE23B91D00E4D675B4380A9E89B1C32005374480843E4E`。 |
| 完整下达正例 | 续做时限中止。10:45:39 UTC 进入故障注入阶段，未得到完整断言结果。 `positive-r2.trx` 为中止原件，执行计数为 0，SHA-256 `03969EF612C071458B7374EE6DE971015B053E477730CC5FFA399B42C8FA7C90`。 |

限时监控先抓取 `logs/positive-r2-Stop-104545-40264.stack`，再停止本卡测试。已复核无本卡遗留 PostgreSQL 或 .NET 测试进程，也无席位端口监听。完整正例仍缺通过 TRX。恢复时保留原有故障注入和业务断言，在现有 DEV-1 分支单独为该用例预留充分运行时间，再核其原生回执及精确物理撤回锁。
