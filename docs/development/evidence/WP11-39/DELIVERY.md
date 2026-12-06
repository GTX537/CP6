# WP11-39 制造成本费率版本和标准 Basis

## 开工核对

2026-12-05 12:16:37 UTC 开始，12:18:50 UTC 登记 DEV-2，停模型截止 15:16:37 UTC。Main 基线为 `a1bc76b82fb315c5bdbbf29ca62f02354d0f3ced`，远端分支与同卡 PR 未出现。31 个递归前置及拆分余卡均为 DONE。DEV-1 分支未占用成本 Owner 入口。隔离 PostgreSQL 限用 55471–55479。

## 实现不变量

- 费率首根以准确租户、账套、工序和工作中心的自然键竞争，同键后继以准确头版本进入。费率业务内容、发布时间线及原采用只追加。预览绑定完整时间线及控制头，提交在同一门内复核，区间按 `[from,toExclusive)`。
- 原 Owner 决定资格、中心、工序、政策、币种、单位和零率证据。普通读权先于任何状态或冲突披露。原命令按原键和原正文恢复，参与者全部随外层事务提交。
- 已保存的完成／数量报工时段按覆盖区间计价，缺率或缺实际依据明确拒绝。实际、标准、商业估算及暂估保持各自业务身份，旧快照不重算。批准的 Person／Machine cell 以及材料、产出原件的完整采用由 WP11-40 承接。
- Vue 按当前身份、对象和尝试代次匹配结果，保留可恢复原键，业务错误以当前授权显示。

## 范围与采用

| 原 scope | 候选交付与边界 |
| --- | --- |
| 真实工序／工作中心／CC。人工／机器吸收费率不可变发布与控制 | `ManufacturingRateOwnerV1` 保留原工序 UUID、行版本及 WP08-16 工作中心准确原件。已登记账套从受信任的准确版本映射取 FIN-MASTER 原件，按 WP11-04 的 `COST_ATTRIBUTION` 同事务核定真实根、版本、工序发生项及上级期间。创建／修订／送审／独立批准／发布／停用／启用／退役有原键和当前读门，原版与已发布快照保留。 |
| 准确 Policy／Basis／标准目标量／币种／UOM及完整 timeline 预览 | 复用原批准政策、根据和费用中心日历，费用按半开区间选率，完整预览关联控制头及费率时间线头。标准 Basis 保持明确工单目标量、产出单位、币种、来源和批准版本。已纳入正式费率域的旧标准写入口在专业决定前重核原费率仍可作新采用。 |
| Actual／Standard／CommercialEstimate／Provisional 类型。Vue 费率维护 | 现有实际归集使用持久化发生段，标准依据与独立标准单继续沿各自入口。受控费率的 Vue 维护表单独立读写、显示完整预览和控制状态，原键保存当前账套、身份及原正文。商业估算和暂估没有成为此入口的费率或实绩补值。完整估算和材料／工时原件业务接入见余口。 |

专业正本使用隔离 PostgreSQL 中标记为模拟的账套、中心、设备、工序、费率／零率和专业角色。完整 MAT／EXEC／OUTPUT 来源、多重成本范围的 C65 联验、真实 GL 影响、跨域接管和环境启用均用各自卡闭环。正式账套登记 FM15 后，旧无命令键的实际归集遇 `COST_CENTER_CONSUMER_COMMAND_REQUIRED`，由 WP11-40 的正式归集消费当前中心并保存本次采用。历史仍沿普通读门读取。

本地归集沿用现有成本单的 `currencyScale=2`、`HALF_UP` 和标准产出差异政策。其余政策原件的完整量化、A2 金额表示及 GL 接线验收归 E-Actual／E-GL。跨分段的显式手工工时需要有权原件分配到各段，当前明确拒绝缺依据的分摊。已有旧费率自然键继续走旧流程，迁移仅保留原件并建新结构。旧键正式切换归 E-Cutover。

## 原卡验收与证据入口

| 原验收 | 对应用例和预期原件 |
| --- | --- |
| 相邻率区间按实际发生时段拆开计价 | `WP1139_rate_publication_original_key_controls_and_occurrence_amounts` 核对 23:00–02:00，1.00 与 2.00 人时，实际人工 12.50 CNY、制造费用 16.00 CNY。`Adjacent_rates_use_occurrence_time_and_leave_the_previous_snapshot_unchanged` 核对半开边界。 |
| 专业有据零率合法且原已用 snapshot 不改变 | 同一隔离 HTTP 场景中对照有据 0 与缺证 0，并验证停用后旧原版逐字节相同。 |
| 缺率不能回标准 hours／首 SupplyPrice | 同一场景先保留原 BOM 价格并传标准估算，发布日期缺口拒绝且成本单零写。`Gap_or_overlap_in_the_occurrence_interval_rejects_the_entire_selection` 对照日期缺口和不相容重叠。 |
| 并发首次 Root 必须争自然键范围 | `WP1139_first_rate_root_unique_natural_key_waits_for_other_postgresql_connection` 以两条实际连接和 `pg_blocking_pids` 证明等待，事务结束后只保留首根和一个草稿版本。 |

## 对外出口与原键读门

| 入口 | 可见范围、写入或恢复语义 |
| --- | --- |
| `GET /api/fin/cost/v1/selections?kind=RATE`、`GET /api/fin/cost/owner-v1/rate-maintenance` | 当前账套、财务查看、两费率字段、实际工作中心及产品／工序。空白页由专业依据导出准确选择。 |
| `GET /api/fin/cost/v1/rates` | Vue 费率维护使用该列表，显示费率当前头、控制状态与代次，以及准确的政策和 Basis。查询仍按工作中心、制品、版本编号及生效日收窄。 |
| `POST /api/fin/cost/v1/rates`、`POST /api/fin/cost/v1/rates/{id}/revisions` | 带原命令键、预期前版、准确币种、专业 Basis 和 Actor 绑定的成本中心定位器。首次争同一自然键，修订保留独立版本。 |
| `POST /api/fin/cost/v1/rates/{id}/submit`、`…/review` | 当前普通读门、写动作、预期工作流版本及说明。复核人独立且专业资格持续。 |
| `POST /api/fin/cost/v1/rates/{id}/release-preview`、`…/actions` | 同账套、主体、批准版本、完整区间和时间线／控制 CAS。发布独立复核并按登记参加 FM15。控制、发布通知、审计和原回执随同一事务保存。状态后继只追加。 |
| `GET /api/fin/cost/v1/rates/{id}` | 复用费率、工作中心及产品的普通读取判定，检查整条公开时间线涉及的全部版本。 |
| `GET /api/fin/cost/v1/rates/commands/{command}` | 原结果需通过上述费率／前版普通读门。缺失、不可读返回同体 404。同键同体重放复用当前读门。同键异体／另路由已占用的本域命令在可读后返回 409。确定回滚可原体重试，结果未知只查原键。 |
| `POST /api/fin/cost/{workOrderNo}/collect` | 现有 Owner 实际消费者。正式采用域验证已发布率、当前控制、工序／工作中心原版本及持久化发生时段。无记录、缺率或证据不全时业务拒绝。 |
| `POST /api/fin/cost/owner-v1/rates` 及原工作流 | 未登记域沿用封闭 DTO 和原路径。已登记的自然键拒绝由旧版本路径插入草稿或改变工作流。 |
| `GET /api/fin/cost/v1/selections?kind=BASIS&workOrder=…`、`GET /api/fin/cost/v1/basis-selections/{token}` | 签封定位器绑定租户／账套／主体／工单／版本／政策，有效 10 分钟。精确显示目标量、币种、UOM 和输入原件，披露不授予执行许可。 |
| 原标准 Basis 读取、审核、发布与撤销 | 复用已保存工单和费率普通读门，在审核及发布处重核登记费率控制。已提交重放保留原结果。 |

## 自查 A–G

| 项 | 证据或适用边界 |
| --- | --- |
| A1 | `ManufacturingRateOwnerV1.Commands.cs` 的 `RequireReadableAsync`、`ReadCommandAsync`。`WP1139_rate_publication_original_key_controls_and_occurrence_amounts` 对照字段撤权与随机缺键原响应，另比较账套中有费率读权与仅本人范围的旧归集响应。 证据 `CP6.Core/Services/Fin/ManufacturingRateOwnerV1.Commands.cs:177`。 |
| A2 | 同一 HTTP 用例覆盖 COMMIT 回包丢失、同体原键、改体冲突、当前恢复可见性。`RunCommandAsync` 在比对原键前核对准确原件。 证据 `CP6.Tests/Erp/ManufacturingRateControlPostgreSqlTests.cs:213`。 |
| A3 | `RequireReadableAsync` 复用 OperationsAccess 的工作中心／费率字段／产品普通读门，并用于版本、完整时间线和原结果。 证据 `CP6.Core/Services/Fin/ManufacturingRateOwnerV1.Commands.cs:332`。 |
| A4 | 本卡未新增权限反射豁免。`ManufacturingRateVersionController.cs` 按动词／模板保留 Controller 授权，由当前业务 Owner 按各动作再授权。 证据 `CP6.WebApi/Controllers/Fin/ManufacturingRateVersionController.cs:66`。 |
| B1 | `RequireLegacyRootAsync`、`ManufacturingRateStoreV1.InsertAsync`。未登记费率范围和原精确字段保持原合同，已有 W690 与 W685 受影响用例。 证据 `CP6.Core/Services/Fin/ManufacturingRateOwnerV1.cs:162`。 |
| B2 | 新命令体独立于 `owner-v1`。`WP1139_legacy_closed_rate_body_and_list_keep_original_contract` 在相同模拟原件下对照旧入口 400 和旧非空列表 200。旧列表保留原投影，新控制字段由独立列表返回。 证据 `CP6.Tests/Erp/ManufacturingRateLegacyContractPostgreSqlTests.cs:14`。 |
| B3 | 占用正式自然键后的旧写入口受控，原版本查询、原字段和同批未登记对象保持原合同。详见本报告出口表。 证据 `CP6.Core/Services/Fin/ManufacturingRateStoreV1.cs:77`。 |
| C1 | .NET `Guid` 与 PostgreSQL `uuid` 按值比较，Vue `sameRateId` 统一规范化。`ManufacturingRatePanel.spec.ts` 覆盖大写两侧。 证据 `cp6.web/src/views/fin/manufacturingRateRecovery.ts:28`。 |
| C2 | 旧 DTO 的 GUID 解析不改。新增路由使用现有 ASP.NET GUID 解析，持久化仍为 PG UUID，Web 发 RFC 形式。 证据 `CP6.WebApi/Controllers/Fin/ManufacturingRateVersionController.cs:79`。 |
| C3 | 前端测试 `两侧同缺或单侧缺任何回执字段时均拒绝匹配` 覆盖大写同值。 证据 `cp6.web/src/views/fin/ManufacturingRatePanel.spec.ts:29`。 |
| D1 | `20261205122000_ManufacturingRateControlV1.cs` 以直接表 ACL 与 schema USAGE 派生，不展开成员授权。 证据 `CP6.Persistence.PostgreSql/Migrations/Core/20261205122000_ManufacturingRateControlV1.cs:88`。 |
| D2 | 控制表追随 `rate_heads`，中心绑定表要求两个原版本表及所属 schema 的直接读权限，通知表要求原根读和原回执权限。原命令、审计及历史采用沿对应既有 ACL。 证据 `CP6.Persistence.PostgreSql/Migrations/Core/20261205122000_ManufacturingRateControlV1.cs:122`。 |
| D3 | `WP1139_forward_migration_keeps_originals_and_inherits_only_direct_schema_and_relation_grants` 比对 PUBLIC、纯成员、无 schema 权限角色和撤组后的读／写。 证据 `CP6.Tests/Erp/ManufacturingRateMigrationPostgreSqlTests.cs:82`。 |
| D4 | 同一迁移用例逐份核对原费率、根、中心、账套、政策及根据 SHA-256。只支持前滚。 证据 `CP6.Tests/Erp/ManufacturingRateMigrationPostgreSqlTests.cs:60`。 |
| E1 | `manufacturingRateRecovery.ts` 保存身份戳和同账套隔离的命令键与正文，`identity.ts` 在身份改变时清除旧身份记录。 证据 `cp6.web/src/views/fin/manufacturingRateRecovery.ts:82`。 |
| E2 | `ManufacturingRatePanel.vue` 的 `retry`、`send`、`discardDraftCommand`，组件按钮用例覆盖原体重试与更换草稿前作废。 证据 `cp6.web/src/views/fin/ManufacturingRatePanel.spec.ts:87`。 |
| E3 | 同组件用例切换页签并阻断迟到响应，回到页签按原键查询。账套更换重新挂载，身份／权限转换废止在途查询。 证据 `cp6.web/src/views/fin/ManufacturingRatePanel.vue:423`。 |
| E4 | `resetDraft`、字段监听、返回编辑和预览关闭共用 `discardRolledBack`。通过草稿关闭事件及返回编辑按钮覆盖已确认回滚的作废。新建、修订、取消／关闭、账套／页签／权限变化及字段修改保留结果未知的原键。 证据 `cp6.web/src/views/fin/ManufacturingRatePanel.vue:457`。 |
| E5 | `send` 按确定性错误分支清原记录，使用 `maintenanceMessage` 与本地 i18n。技术回滚仍可同体重试，回复未知显示原结果查询。 证据 `cp6.web/src/views/fin/ManufacturingRatePanel.vue:390`。 |
| E6 | `matchesRateResult` 校验双方必需字段存在、非空，版本为正安全整数。两边同缺／一侧缺／非有限版本及全 timeline 字段覆盖在 `ManufacturingRatePanel.spec.ts`。 证据 `cp6.web/src/views/fin/manufacturingRateRecovery.ts:32`。 |
| F1 | `PrepareMasterUseAsync` → `RecordMasterUseAsync` → FM15 Finalize 和费率发布在同一外层事务。`WP1139_rate_release_adopts_the_registered_FM15_machine_and_ancestor_versions` 对照真实原命令／采用／结果。 证据 `CP6.Core/Services/Fin/ManufacturingRateOwnerV1.Commands.cs:290`。 |
| F2 | `RunCommandAsync` 使用原命令包装已确认序列化回滚。`RateSerializationFault` 注入实际 PostgreSQL 40001 后原键整笔重试，`CommitFault` 注入随后成功 COMMIT 丢回包。原键找回原草稿并确认只有一版。 证据 `CP6.Tests/Erp/ManufacturingRateControlPostgreSqlTests.cs:361`。 |
| F3 | 单一费率版本只有一个中心，属于一批。`W692_center_use_second_batch_failure_rolls_back_all_cost_and_adoption_rows` 验证现有归集采用两批的原子性。跨域 C65 全链见余口。 证据 `CP6.Tests/Erp/ManufacturingCenterUsePostgreSqlTests.cs:15`。 |
| G1 | 本报告下方列出 76 条原 AC 和 13 条附带用例的验收出口，全部明确引用 `task-definitions.json` 依赖方向。 证据 `docs/development/task-definitions.json:24590`。 |
| G2 | `ManufacturingRateConsumptionV1` 是受影响的实际消费者。注册费率发布由 FM15 中心 Owner 在同事务采用。下游各自接续本卡合同。 证据 `CP6.Core/Services/Fin/CostCollectService.Owner.cs:8`。 |

恢复必需字段盘点

| 字段 | 缺字段处理 |
| --- | --- |
| 命令键、状态、费率 UUID | 任一侧缺失、null、undefined、空串或 UUID 不规范即拒绝应用。创建／修订原意图尚无新 UUID，仍要求有明确 null 占位，结果须给非空新 UUID。 |
| 前版 UUID（修订） | 双方都须准确且非空，必须与新 UUID 不同。 |
| 版本号 | 结果须自身字段为有限、正安全整数。 |
| 发布预览区间、控制版本 | 缺开始日、缺明确终点／无穷占位、缺控制代次或目标版缺席均拒用。 |

## 已登记依赖边及剩余出口

| 编号 | 依赖边与剩余责任 |
| --- | --- |
| E-Actual | `WP11-39 → WP11-40`。正式归集消费源原价、全部 MAT／EXEC／OUTPUT、实际批准 Person／Machine cell、制造发生与事件修订。含成本阶段 C65 的 64+1 全链。 |
| E-Alloc | `WP11-39 → WP11-40 → WP11-41`。批准权重、完成度、分配、价量率差和单位成本完整场景。 |
| E-GL | `WP11-39 → WP11-40 → WP11-41 → WP11-42`。GL 独立腿、权威过账、成本最终结清以及原键接管。 |
| E-Estimate | `WP11-39 → WP04-07`。工程商业估算独立用途、复制和原价来源。与实际、标准及暂估的联合对照再接 E-Actual。 |
| E-Control | `WP11-39 → WP14-08`。跨域撤权、原键未知、迟到、资格竞争与接管专项。 |
| E-Cutover | `WP11-39 → WP14-09`。旧写者合作、历史缺证和真实迁移回退演练。发包、部署、切换另逐次批准。 |
| E-Close | `WP11-39 → WP14-06`。财务原义务、成本／GL／源完成和更正完整链、专业正式提供方采用。设备中心独立专业发布的 `AC-LEG-12` 和 `CM01`–`CM05` 系列按 WP11-04 建议由总控登记补充卡。 |

### WP11-04 移交的 FM15 原场景

| 原 AC／附录 C | 本卡证据与余口 |
| --- | --- |
| `AC-CC-11`、`AC-CC-13`、`AC-R1-19` | `WP1139_rate_release_adopts_the_registered_FM15_machine_and_ancestor_versions` 覆盖费率发布从已登记中心版本纳入机器、工序及父链，并保存同一事务的采用和原结果。中心状态、缺门反例及历史更正须以原完整成本消费者场景复测，接 E-Actual。 |
| `CD01`、`CD02`、`CD3W1`、`CD03`、`CD3W2L`、`CD3W2`、`CD04`、`CD3W3`、`CD05`、`CD06` | 本卡消费已批准部门中心。独立专业页面从空白开始的部门全发布链及正式归集效果仍缺，接 E-Actual。 |
| `CC01`、`CC02`、`CC3W1`、`CC03`、`CC3W2L`、`CC3W2`、`CC04`、`CC3W3`、`CC05`、`CC06`、`CC07P`、`CC07`、`CC07C` | 本卡覆盖机器维度费率发布与真实原采用。原机器专业发布全链、成本归集与历史更正仍缺，接 E-Actual。 |
| `NG04P`、`NG04`、`IR06` | 本卡从持久化原件生成门范围。旧归集调用方有第二批回滚和无采用试验。原缺机器门、资源证明完整性及零业务写入仍须按原例复测，接 E-Actual。 |
| `AC-LEG-12`、`CM01`、`CM02`、`CM3W1`、`CM03`、`CM3W2L`、`CM3W2`、`CM04`、`CM3W3`、`CM05` | 本卡用隔离专业原件证明实际消费。独立设备成本中心专业工作流从空白、预览至发布须由总控按 WP11-04 建议登记补充卡。`AC-LEG-12` 仍是 WP14-10 的开工条件。 |

[任务定义](../../task-definitions.json) · [财务设计入口](../../../design-handbook/modules/FIN-COST-01.md) · [原 AC 目录](../../assessments/20261011/catalogs/commercial-finance.json)

## 原 AC 与附带场景

原目录有 76 条 AC 和 13 条附带用例。表中按来源行保留每项，局部断言以本报告实测与已复用结果为准，未完成的整域义务仍归对应出口。完整原文和来源 SHA-256 保存在本轮 `fin-cost-ac-inventory.json`。

| 原编号 | 来源行 | 状态 | 证据／余口 |
| --- | --- | --- | --- |
| `AC01` | 668 | 本卡局部断言 | 费率空白选择与视图查询 |
| `AC02` | 669 | 本卡局部断言 | 真实首根双连接与旧 W690 竞争预览 |
| `AC03` | 670 | 本卡局部断言 | 既有实际快照及控制后继 |
| `AC04` | 671 | 本卡局部断言 | 制订者自审否决 |
| `AC05` | 672 | 本卡局部断言 | 有据零率、无据拒绝 |
| `AC06` | 673 | 本卡局部断言 | 真实发生段拆价 |
| `AC07` | 674 | 本卡局部断言 | Actor 定位器拒绝 |
| `AC08` | 675 | 完整场景未运行 | E-Actual |
| `AC09` | 676 | 完整场景未运行 | E-Actual |
| `AC10` | 677 | 完整场景未运行 | E-Actual |
| `AC11` | 678 | 完整场景未运行 | E-Actual |
| `AC12` | 679 | 完整场景未运行 | E-Actual |
| `AC13` | 680 | 完整场景未运行 | E-Actual |
| `AC14` | 681 | 完整场景未运行 | E-Actual |
| `AC15` | 682 | 完整场景未运行 | E-Actual |
| `AC16` | 683 | 完整场景未运行 | E-Actual |
| `AC17` | 684 | 完整场景未运行 | E-Actual |
| `AC18` | 685 | 完整场景未运行 | E-Actual |
| `AC19` | 686 | 完整场景未运行 | E-Estimate／E-Actual |
| `AC20` | 687 | 完整场景未运行 | E-Actual |
| `AC21` | 688 | 完整场景未运行 | E-Alloc |
| `AC22` | 689 | 完整场景未运行 | E-Alloc |
| `AC23` | 690 | 完整场景未运行 | E-Alloc |
| `AC24` | 691 | 完整场景未运行 | E-Alloc |
| `AC25` | 692 | 完整场景未运行 | E-Alloc |
| `AC26` | 693 | 完整场景未运行 | E-Alloc |
| `AC27` | 694 | 完整场景未运行 | E-Alloc |
| `AC28` | 695 | 完整场景未运行 | E-Alloc |
| `AC29` | 696 | 完整场景未运行 | E-Alloc |
| `AC30` | 697 | 完整场景未运行 | E-Alloc |
| `AC31` | 698 | 完整场景未运行 | E-Alloc |
| `AC32` | 699 | 完整场景未运行 | E-Alloc |
| `AC33` | 700 | 完整场景未运行 | E-Alloc |
| `AC34` | 701 | 完整场景未运行 | E-Alloc |
| `AC35` | 702 | 完整场景未运行 | E-GL |
| `AC36` | 703 | 完整场景未运行 | E-GL |
| `AC37` | 704 | 完整场景未运行 | E-GL |
| `AC38` | 705 | 完整场景未运行 | E-GL |
| `AC39` | 706 | 完整场景未运行 | E-Actual |
| `AC40` | 707 | 完整场景未运行 | E-GL |
| `AC41` | 708 | 完整场景未运行 | E-GL |
| `AC42` | 709 | 完整场景未运行 | E-GL |
| `AC43` | 710 | 完整场景未运行 | E-GL |
| `AC44` | 711 | 完整场景未运行 | E-GL |
| `AC45` | 712 | 完整场景未运行 | E-GL |
| `AC46` | 713 | 完整场景未运行 | E-GL |
| `AC47` | 714 | 完整场景未运行 | E-GL |
| `AC48` | 715 | 完整场景未运行 | E-GL |
| `AC49` | 716 | 完整场景未运行 | E-GL |
| `AC50` | 717 | 完整场景未运行 | E-Control／E-GL |
| `AC51` | 718 | 完整场景未运行 | E-Control／E-GL |
| `AC52` | 719 | 完整场景未运行 | E-Alloc |
| `AC53` | 720 | 完整场景未运行 | E-Alloc |
| `AC54` | 721 | 完整场景未运行 | E-Alloc |
| `AC55` | 722 | 完整场景未运行 | E-Alloc |
| `AC56` | 723 | 完整场景未运行 | E-Alloc |
| `AC57` | 724 | 完整场景未运行 | E-Estimate／E-Actual |
| `AC58` | 725 | 完整场景未运行 | E-Estimate／E-Actual |
| `AC59` | 726 | 完整场景未运行 | E-Estimate／E-Actual |
| `AC60` | 727 | 完整场景未运行 | E-Estimate／E-Actual |
| `AC61` | 728 | 完整场景未运行 | E-Estimate／E-Actual |
| `AC62` | 729 | 完整场景未运行 | E-Estimate／E-Actual |
| `AC63` | 730 | 完整场景未运行 | E-Actual |
| `AC64` | 731 | 完整场景未运行 | E-Cutover |
| `AC-R1-01` | 883 | 完整场景未运行 | E-GL |
| `AC-R1-02` | 884 | 完整场景未运行 | E-Control |
| `AC-R1-03` | 885 | 完整场景未运行 | E-Control |
| `AC-R1-04` | 886 | 完整场景未运行 | E-GL |
| `AC-R1-05` | 887 | 完整场景未运行 | E-Control |
| `AC-R1-06` | 888 | 完整场景未运行 | E-Alloc |
| `AC-R1-07` | 889 | 完整场景未运行 | E-Alloc |
| `AC-R1-08` | 890 | 完整场景未运行 | E-Actual |
| `AC-R1-09` | 891 | 完整场景未运行 | E-GL |
| `AC-R1-10` | 892 | 完整场景未运行 | E-Actual |
| `AC-R1-11` | 893 | 完整场景未运行 | E-Close |
| `AC-R1-12` | 894 | 完整场景未运行 | E-Close |
| `VALID` | 37718 | 完整场景未运行 | E-Close／E-Control |
| `DENIED` | 38163 | 完整场景未运行 | E-Close／E-Control |
| `UNPROVEN` | 38632 | 完整场景未运行 | E-Close／E-Control |
| `MainSC15` | 28736 | 完整场景未运行 | E-Close／E-Control |
| `CommandIdentityConflict` | 38914 | 完整场景未运行 | E-Close／E-Control |
| `ResponsibilityBranch` | 38971 | 完整场景未运行 | E-Close／E-Control |
| `CrossPeriodMirrorReplacement` | 39739 | 完整场景未运行 | E-Close／E-Control |
| `ZeroBranch` | 47314 | 完整场景未运行 | E-Close／E-Control |
| `0`（`ATTEMPT_A`） | 62830 | 完整场景未运行 | E-Actual |
| `1`（`ATTEMPT_B`） | 78170 | 完整场景未运行 | E-Actual |
| `2`（`ORIGINAL_SUCCESS_COMMAND_REPLAY`） | 94172 | 完整场景未运行 | E-Actual |
| `0`（`REGISTRATION_X_WINS`） | 94291 | 完整场景未运行 | E-Actual |
| `1`（`QUALIFICATION_X_WINS`） | 95689 | 完整场景未运行 | E-Actual |

## 定向验证与过程偏差

| 证据 | 结果 | TRX SHA-256 |
| --- | --- | --- |
| `pg-10.trx` | 6 通过，0 失败，0 跳过。覆盖实际分段、首根双连接、FM15、前滚 ACL、旧封闭合同和 W696 标准 Basis。 | `6673db46f17dd163570a686ecc7d82a1e278add49c240fc7c9529cbc7bafcd90` |
| `read-gate-red2.trx` | 普通读门修复前复现 1 项预期失败。仅本人可读的归集调用方仍收到 FM15 登记相关的 409。 | `3c4124f7690f387962819072c32b553c1e95c6762b3a1d1c40fa9c3d7b4e984e` |
| `read-gate-green2.trx` | 修复后 1 通过，0 失败，0 跳过。有普通读权时返回原业务冲突，收窄读取范围时返回 403，原成本摘要不变。 | `2ef050a0a746251dcc59ef7bfc557654dabaf6216fd2085b8315f5caacaa5c71` |
| `rounding-fix.trx` | 2 通过，0 失败，0 跳过。复测原 W686 工时舍入和 WP11-39 分段费率的完整 HTTP 场景。旧工时查询与固定主线的源码块一致，见 `legacy-execution-query.json`。 | `74838d42dab761bf37c40d2181e84a56d492d61cd34e148e9b6583dc821a2255` |

开发轮有一批旧 HTTP 夹具启动在默认临时端口，其中 `pg-09` 的越界进程已定向停止。当时受影响的 W696 失败作废，`pg-10` 在 55471–55479 内重验。开发轮的类型检查曾写入工作树现有的 `node_modules/.tmp`，早期前端检查也曾短时与后端重叠。正式候选使用证据目录下独立源码和编译缓存，依次运行后端、Vitest、类型检查和构建。

在交付审查中，首次候选启动只完成源码准备，发现读门缺口后终止，尚未开始受影响集。读门定向用例先因新增模拟登记缺少关联账簿失败，补齐模拟账簿后得到上述预期失败和成功证据。查看测试源文件时，搜索输出曾带出仓库已有的固定测试夹具口令字面量。后续读取屏蔽敏感字段。

受影响集执行期间，静态复核发现旧费率列表会附加控制字段，收敛到独立的新列表契约。受影响集还抓到 `W686_cost_collect_actual_HTTP_values_work_order_hours_at_effective_rates` 的 `StandardHours` 舍入回归，固定主线通过原断言。修订将已核定的发生段从旧工时金额查询的输入中排除，保留旧查询的原 PostgreSQL 数值表达式；发生段直接按原事实计价及生成成本行。两处修订做定向复验，其他路径复用受影响集证据。

## 受影响集与主线对照

| 阶段 | 计数与结果 | TRX SHA-256 |
| --- | --- | --- |
| `candidate` 一次受影响集，源码树 `1190f38eb10c6b351a5f8eda15072eddd6d51941` | 后端 105 项，93 通过、12 失败、0 跳过。7 项本卡新增用例均通过。Vitest 三个文件共 23 通过，0 失败，0 跳过。`vue-tsc --build --force`、Vite build 退出 0。 | `49675949028932769f7dc7a7ec27bacc23256126893d445da031cc6e21533bc5` |
| `main-control` 固定 `origin/main`，源码树 `778ea09f88710f226acfdac717d409abbad4eb2e` | 13 项，2 通过、11 失败、0 跳过。主线产品源码保持原样。仅覆盖同一旧合同探针和将 HTTP 限到指定端口的测试夹具适配，覆盖文件 SHA-256 见 `main-control-source.json`。 | `4538e27fea97c4974c6a9aed964b7c7af3f274487f547c12715efd989984a699` |

| 对照项 | 固定主线 | 受影响集初始结果 |
| --- | --- | --- |
| 权限反射 ERP 1、MES 3、OAWF 1、PlanPub 3、WMS 3 | 11 失败 | 同名 11 项逐项匹配本轮主线及 WP10-03 历史错误正文 SHA-256，既有失败归 MAIN-HEALTH-01。 |
| `W686_cost_collect_actual_HTTP_values_work_order_hours_at_effective_rates` | 通过 | 标准人时预期 `3.46759259`、实际 `3.46759258`，该断言的金额相同。回归由本卡负责。 |

| 旧合同 | 状态与正文 | 双方 SHA-256 |
| --- | --- | --- |
| `GET /api/fin/cost/owner-v1/rate-maintenance` | 200。一条模拟旧费率及原字段，原始 HTTP 正文逐字节一致。 | `a5f30ddb22d16eb3c868c0646d1f11b6b4342da06f0f1b96a02a38b14a292012` |
| `POST /api/fin/cost/owner-v1/rates` 收到新命令体 | 400。去除 ASP.NET 框架逐请求生成的 `traceId` 后，问题正文逐字节一致。 | `7ed7c4021e8e948354df3098d8370ac2b165fe83e14f43a10326af1c979a244e` |

## 最终修订复验

| 阶段 | 计数与结果 | TRX SHA-256 |
| --- | --- | --- |
| `compatibility`，源码树 `eb929491ae7637b16df1ea5b400950da4c289c92` | 后端 11 通过、0 失败、0 跳过。原 W686 工时精度、分段费率、标准 Basis、既有政策采用和旧列表兼容均通过。费率面板 Vitest 7 通过。`vue-tsc --build --force`、Vite build 退出 0。 | `c59171b9ce8d58f10a09c5e1bf02a233446aec9304d2226e96388ce68a3240e3` |

相较一次受影响集，仅费率列表／归集计算、其接线和相应测试发生修订。耗时用例之外的成本结算、迁移、FM15 发布采用、首根双连接、权限反射及种子、专业主数据视图和预算前端用例复用 `candidate` 的已核对结果。`compatibility-paths.txt` 记录修订范围。`comparison.json` 保留逐项主线指纹、W686 从失败到通过的归属和旧合同摘要。

证据根目录为 `D:/CP6-test-artifacts/WP11-39/exec-20261205T121637Z/`。文档中的原 AC 清单摘要为 `5b890c719ce2cb9a3309bf648d5978f765ef01cdd178c070e88332d3801fa6a4`。受影响集和修订复验于 2026-12-05 14:42:25 UTC 完成，用时 2 小时 25 分 48 秒。仍待总控独立复核和远端采用。DEV-2 保持 `CP6:WP11-39` active，工作区处置留待总控。

## R1 返工

2026-12-05 17:17:44 UTC 从 `codex/wp11-39@4def9e0acd3f50c1b19cce62b669087ebcfdfdf3` 续办，停模型截止 19:17:44 UTC。已核实远端 `main@a1bc76b82fb315c5bdbbf29ca62f02354d0f3ced`，直接前置及拆分余卡共 31 项均为 DONE。DEV-2 保留 `CP6:WP11-39` 登记，与 DEV-1 的权限反射和路由登记工作分开占用。

- `ManufacturingRateReadGateV1` 复用费率查询的中心范围、制订人及金额字段权限，并交集工作中心资源 Owner 的可见对象。详情与原键保留产品查询范围。受控列表按可读版本分页，仅可读的当前头参与管理标志与控制字段输出。
- 正式归集在解释控制和费率缺口前核对整条路线，空费率集合也要求工作中心资源 Owner 读权。不可读与缺失中心均返回 `404 RATE_VERSION_NOT_FOUND`。完整读门后的缺率沿用 `409 PUBLISHED_RATE_UNAVAILABLE`，分段计价和原快照沿用原验收。
- 延迟报工归集用原报工主体核对工作中心资源查询权。费率不可见或缺失沿用确定业务拒绝的回滚与死信流程。
- 标准 Basis 的生成、历史原件、维护列表及控制重核共用该门。工作中心资源不可读时，版本详情与缺失版本使用 `404 STANDARD_BASIS_NOT_FOUND`，查询选项和历史列表省略不可见版本。
- `20261205122000_ManufacturingRateControlV1` 枚举触发函数的直接 ACL，撤销 PostgreSQL 默认权限带入的具名非 Owner 直授。`immutable_source()` 由上游迁移提供，本迁移创建的函数只有 `require_managed_rate_head()`。

原 AC 及接续关系见本报告「已登记依赖边及剩余出口」和「原 AC 与附带场景」。本次局部修订覆盖普通读门和隔离前滚授权，正式专业来源及完整材料、工时、产出、GL 接入和切换仍归对应后续卡。

### 定向验证与主线对照

证据根目录为 `D:/CP6-test-artifacts/WP11-39/exec-r1-20261205T171801Z/`。正式隔离 PostgreSQL 定向验证使用 55472 和 55473，HTTP 使用 55474–55479。初次试跑修正了缺失中心的夹具编码长度。55471 绑定受其他本地进程占用，后续改用卡内端口，保留了失败原件。

| 原件 | 结果 | TRX SHA-256 |
| --- | --- | --- |
| `focused-final.trx` | 三项返工用例全部通过，包括 W696 的延迟归集实际入口。 | `4d4c92d7e7e5c80ba0365b37c0b1a6d9fc0dbd454541012503ef963ea82f3b7c` |
| `candidate.trx` | 受影响集一次执行 168 项，155 通过、13 失败、0 跳过。11 条权限反射错误正文与固定主线完全一致。另有 W698 的测试授权目录缺项及 W688 的双进程锁等待超时。 | `d04daa75dde8b82ed6fb473fc86cf6e74124c17f58e48695349778279473ca27` |
| `fixture.trx` | W698、W688 定向复测 2 通过、0 失败、0 跳过。为 W698 夹具补齐工作中心资源目录。W688 沿用原双进程判据和超时值。 | `ded6aa8359e15645a2eb37699ceae7d1d37d43f1c5cba7f1e561ee6ff52e3729` |

`test-slices.json` 记录首轮分组计数。费率 8 项、标准 Basis 1 项、财务专业主数据 11 项、归集／结转 34 项、关联迁移 2 项均通过，分组可能重叠。`comparison.json` 记录 11 条主线指纹和旧合同对照。旧列表 200 的原始响应正文相同，旧请求 400 的正文按双方夹具去除每请求 `traceId` 后相同。

按用例合并两份 TRX 后，168 项中 157 通过、11 项权限反射与主线同指纹、0 跳过。`combined-result.json` 记录合并口径。受影响集源码树 `84c22a22a170cc7e95403480a1fcb016927ebed7` 与复测树 `05172591b6b08688fb1d5c87b4cbffc42853b5c7` 之间只有 W698 的一个测试目录登记改动，其他结果按相同输入复用。R1 仅涉及后端与交付证据，前端沿用原卡验证。

R1 验证及运行清理于 2026-12-05 18:22:45 UTC 完成，距启动 1 小时 5 分 1 秒。`runtime-closeout.json` 记录卡内监听与任务进程均为零。逐条自查附于同目录 `SELFCHECK.md`，本地提交与远端复核信息见 `RECEIPT.md`。交付保存在 DEV-2 的任务分支，席位保留当前任务登记，由总控接续复核。

## 总控独立复核与同 PR 登记

本卡产品候选为 `f45966b25b7df457866aef0ecadfd37fa4b38d51`，登记于 [PR #1377](https://github.com/GTX537/CP6/pull/1377)。上述各阶段记录保留当时的时间与状态；总控复核结论如下：

1. 首轮 **FAIL**。费率普通读门不统一，前滚迁移函数保留具名默认直授。候选 204 项中 193 通过、11 项权限反射失败与固定主线同指纹。原件：`D:/CP6-test-artifacts/WP11-39/coord-verify-20261205T163024Z/RECEIPT.md`。
2. R1 **PASS**。两项阻塞闭合；定向组及探针 122 项中 111 通过、11 项权限反射失败与固定主线同指纹。原件：`D:/CP6-test-artifacts/WP11-39/coord-verify-r1-20261205T182710Z/RECEIPT.md`。

卡级 DONE 仅在 PR #1377 正常合入受保护 `main`，且总控核实远端同时包含产品候选和本次台账提交后生效。实际远端合并 SHA 以总控回执为准。`FIN-COST-01` 仍为 PLANNED／OPEN_GAPS；原 AC 和必需修订的完整场景及实际下游采用继续按上表接续。

## 有效时间与迁移登记

按本报告记录的实际执行与验证区间，首轮 2026-12-05 12:16:37–14:42:25 UTC 为 8748 秒；R1 17:17:44–18:22:45 UTC 为 3901 秒；合计 **12649 秒**。总控复核、等待和本次台账工作不计入。M 卡预算 14400 秒，无新增缓冲或拆卡。

新增 PostgreSQL 前滚迁移 `20261205122000_ManufacturingRateControlV1`。隔离库核对了前滚、直接表／函数授权、撤组失权及旧原件摘要；未对真实业务库执行迁移。迁移和后续切换按 WP14-09 接续并逐次取得授权。
