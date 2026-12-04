# WP04-05 价格批次原子提交、版本查询与恢复

## 执行范围与原件

- 会话从 2026-12-04T16:09:12.8334020Z 开始。DEV-2 于 16:11:32Z 登记给 CP6-EXEC。3 小时停模线为 19:09:12.8334020Z。
- 开工核对 Main 远端 `bf531048dbadf93f6b084dba7f94feae400fe334`（#1374）。WP02-10、WP02-13、WP04-02、WP04-04 及递归前置含 WP02-13b、WP02-14b 均为 DONE。P03/P04/P07 实际消费 WP02-10 的 Main Owner PostgreSQL 事务、原结果账和许可门。WP02-13 审计随原结果同事务保存。
- 冻结 ERP-PRICE R2 原件 SHA-256 为 `a18753ac35341b9bba15837c1c12141b63eab0f26c364213bdf0f017ee690c2c`。开工来源为 [WP04-05 定义](../../task-plans/WP04.md#wp04-05)、[ERP-PRICE-01](../../../design-handbook/modules/ERP-PRICE-01.md) 与 [WP04-04 履历](../WP04-04/DELIVERY.md)。端口 55471–55479 限本卡进程。验证数据为模拟数据。

## 不变量与验收

| 原 scope 或验收 | 实现与验证入口 |
| --- | --- |
| 选中集合 ALL_OR_NOTHING、expected head/ABSENT、selectionDigest | P03 保存原 P01/P08 观察，按行 ID 规范排序并核对摘要。先取得原命令、预检、所选完整业务键及原价表围栏。通过原 `SheetPricePreflightV1` 重核原 Profile、全部依赖及业务准入，只对所选行核对原价与正式头。 |
| 不可变 Identity/Version/Control/supplement；审计、回执、SourceNotice 一次 commit | PostgreSQL 追加关系和唯一键保留控制、版本、预检与稳定事件原件。Version 保持准确日期、来源、Profile 与逐行补充。SourceNotice 覆盖本次控制影响的精确版本。原结果账同事务保存效果、原意图、回执和审计。 |
| P05–P08 准确生效日和完整键选择、历史只读、原键未知恢复、旧 BatchUpdate | 正式身份包含准确法人、据点、ImportDiv、客户 BP、楞型及三层完整构成与产品适用。P05 依据显式基准日选择合法窗口，旧价放在未证列表。P06 查原不可变版本及独立当前控制。P07 按准确控制修订闭合。P08 复用人工预检。旧服务和 HTTP 批更以 409 `COMPATIBILITY_UPGRADE_REQUIRED` 拒绝。 |
| 同批选行全成、未选零写，并发首键只有一个成功 | 实测 FILE 和人工分别选 2/3 行。两个不同 PostgreSQL 后端 PID 争同一无头业务键，以 `pg_blocking_pids` 验证真实等待，只有一笔建立 Identity/Version，另一笔为 STALE。对应 FILE 正例、未知回包和双连接用例。 |
| 同日多个合法版本无唯一控制时 CONFLICT | 实测两条同日合法价格版本和缺准确日期裁决的控制，该身份只返回冲突状态。对应旧头变化与同日冲突用例。 |
| Profile 或任一依赖头变化即整批 STALE、零价格写入 | 实测 Profile 控制头、担当 RowVersion、旧价头变化。货币、UOM、产品等准确依赖及原始 FILE 复用同一预检和 Owner 围栏。已确定拒绝以原结果保存。 |
| 新键不能覆盖未知原批次，旧 Standard 不作 Estimate fallback | COMMIT 回包丢失后同键同体回同原回执，异正文过读门后冲突。已消费预检换键返回 409，另一预检受完整头 CAS 保护。Estimate 过滤独立 ImportDiv，Standard 存在时 Estimate 仍可明确为空。同构成显式发布 Estimate 只建立独立身份。 |

## 对外出口与下游接入

前缀 `/api/main/v1/sheet-prices`。读价需 `query`、当前字段许可与可信的 BP 法人/据点读门。预检使用原 `import` 决定。新 P03 效果另需 `edit` 和单价写权，P07 另需独立 `control` 与单价写权。

| 操作 | 调用合同与结果 |
| --- | --- |
| P01/P08/P09 | 延用 WP04-04 的封闭 DTO、准确 Profile 和逐行补充。P01/P08 持久化准备证据，价格业务效果由 P03 决定。 |
| P02 `GET /imports/{previewId}` | 当前有权读取的原预检与独立 `currentStatus`。到期、消费和重新观察失效仍可核对原件。 |
| P03 `POST /batches` | Header `Idempotency-Key`，封闭 `previewId/previewDigest/selectedRowIds/selectionDigest/reason`。成功返回 `COMMITTED` 与每行 `CREATE/REPLACE/NO_CHANGE`。确定的 STALE 返回 409 和 `REJECTED` 回执。最终事务判定前的回滚返回业务错误。 |
| P04 `GET /commands/{commandKey}` | 原 scope、精确版本引用和摘要。缺键、当前不可读同体 404。占用键异体冲突先过普通读门。`COMMIT_UNKNOWN` 保留原键原正文，调用 P04 或按原键原正文重放。 |
| P05 `POST /query` | 法人、据点、ImportDiv、基准日，可选 BP ID/代码、担当、分页和排序。正式 `items` 与 `legacyItems` 分列。`CONFLICT` 不返回选中版本，`LEGACY_UNPROVEN` 只用于展示。 |
| P06 `GET /{priceId}/versions/{versionNo}` | 准确原件及独立 `currentControl`。定点单价和版号按字符串传输。 |
| P07 `POST /{priceId}/control` | 原命令键、强 `If-Match`、`expectedControlRevision/action/reason/policyRef`。RETIRE 追加控制。RESTORE 使用同一预检业务校验重核准确原件与当前来源。 |
| 旧 `PUT /api/sheet-unit-prices/batch-update` | 原 edit 权和既有合法 DTO 返回 409 `{"code":409,"message":"COMPATIBILITY_UPGRADE_REQUIRED"}`。旧列表与旧上传预览沿原合同。 |

价格侧原通知存 `cp6_sheet_price_v1.outbox`。输出包括 EST 原 I04 的 eventId、source、controlVersion、kind、affectedBindingIds、evidence、occurredAt。按原 eventId 和原 bytes 投递，原 SHA-256 可核对。WP04-06 接入准确 Read/Guard 及 EST 精确来源反向索引，WP14-08 验证真实重投、异体隔离和迟到影响。

## 原 AC 映射

| 原 AC | 本卡覆盖与后续出口 |
| --- | --- |
| P01 | WP04-04 的真实 FILE 和准确 Profile。新增模拟压纹原件下 FILE 和人工 READY。生产准确压纹出口见下表。 |
| P02 | WP04-04 的 XLS、伪 XLSX 与工作簿格式拒绝。加密文件的目标级证据继续 WP14-03。 |
| P03 | 沿用表头、定点精度、负价、零价理由检查。提交复用同一判断。 |
| P04 | 主线缺压纹 Owner 仍报 `MASTER_UNPROVEN`。正例的压纹仅在隔离夹具登记，其他主数据走 Main 原 Owner。非当前日和真实压纹见剩余出口。 |
| P05 | 同日同楞型不同背纸分别建键。旧准确头 REPLACE、不同背纸 CREATE，旧行版本推进全批 STALE。 |
| P06 | 保留 WP04-04 的所有重复物理行拒绝。 |
| P07 | 预检和提交结果按代次、范围及身份匹配。更换 Base、ImportDiv 或草稿使旧观察失去提交资格。 |
| P08 | FILE、人工 2/3 子集，已选全写，未选零写。 |
| P09 | 复用原 Profile、依赖、准入和准确头，实测换 Profile、担当或旧头后全批 STALE。跨域撤权并发由 WP14-08 接续。 |
| P10 | 同键同规范正文回原回执，等价换序摘要一致。异正文过读门后冲突。 |
| P11 | PostgreSQL COMMIT 后注入回包丢失，按原键唯一恢复。跨域未知结果由 WP14-08 联验。 |
| P12 | 无变化写回执，版本、控制与通知计数无新增。 |
| P13 | 撤 edit 保留查询可恢复；字段或范围撤权与缺键同体 404；恢复范围再读完整回执。 |
| P14 | 同事务保存版本、控制、通知和含审计的原结果。第二行失败回滚第一行全部效果。 |
| P15 | 正式 Standard 和 Estimate 同构成共存，隔离选择。EST 正式采用归 WP04-06、WP14-03。 |
| P16 | 按显式基准日和准确窗口选择，保留原业务日及旧表 native 时间。 |
| P17 | 同日两版无唯一日期裁决返回 CONFLICT，历史精确查询保留。 |
| P18 | Base、FILE、币种、UOM、BP 原件沿 WP04-04，缺准确版本拒绝准入。 |
| P19 | 版本保留产品模式、输出单位依据及数量政策。EST 活动档、单位及政策由 WP04-06 → WP14-03 接续。 |
| P20 | P07 追加停用、恢复控制，P06 保留准确历史。跨域历史、当前可用性归 WP14-08。 |
| P21 | 价格身份全 F/C/B、印刷和压纹。EST 完整选择器由 WP04-06 → WP14-03 接续。 |
| P22 | 版本原件保产品、数量档及政策。EST selector 失效归 WP04-06 → WP14-03。 |
| P23 | 旧表双 ImportDiv 只读，缺证列表独立。EST 历史假设与既有正式来源纳管归 WP04-06 → WP14-03、WP14-09。 |
| P24 | EST Guard 与真实报价/采用事务归 WP04-06 → WP14-08。 |
| P25 | 缓存 proof 拒绝采用和真实 EST 参与归 WP04-06 → WP14-08。 |
| P26 | 保存原事件及摘要，同键原回执重放无重复通知。投递去重、异体隔离与迟到防覆盖归 WP04-06 → WP14-08。 |
| P27 | 既有 EST Run/QTN 数值、引用不因控制改变的合验归 WP14-02、WP14-03、WP14-06。 |
| P28 | 业务旧 BatchUpdate 已关闭。原 EST Calculate 的旧 Estimate 直表读，以及切换、库端纳管和回退归 WP04-06、WP14-09。 |

## 剩余出口

| 直接依赖边 | 归属及要重验的出口 |
| --- | --- |
| WP04-05 → WP04-06 | 接入真实价格 Owner coverage、EST 精确 Selector、Guard 与 I04 通知适配（P15、P19、P21–26、P28）。 |
| WP04-05 → WP14-02 | 商业交接确认原价格与报价决定边界（P27）。 |
| WP04-05 → WP14-03 | 接续真实压纹与非当前业务日的 Owner 原件、准确旧头及不同背纸、加密文件目标级证据、EST 真实采用。正例重放 P01/P08，覆盖 P04/P05/P15/P16/P19/P21–24。真实压纹和日期需 Main ERP 主数据提供方交付准确来源。现台账无专卡，需总控登记具体提供者缺口。 |
| WP04-05 → WP14-06 | 财务组合保留价格原版本及正式估算来源（P27）。 |
| WP04-05 → WP14-08 | 组合撤权、未知提交、迟到通知、EST 最终参与和原结果审查（P09、P11、P13、P20、P24–26）。 |
| WP04-05 → WP14-09 | 旧 Calculate 已核只直读旧 Estimate 表。实际写者切换、运维写入、真实前滚或回退、PrimaryWriter 与历史采用归本边（P23、P28）。 |

## 原键恢复读门对照

P04、P03 同体与 P03/P07 异体或封闭键冲突均经 `SheetPricePublicationV1.Replay`。P02、P05 和 P06 共用普通对象级读门。存在但不可读与缺键均返回同体 404。

| 回执对象 | 普通读门及复用 |
| --- | --- |
| Scope、客户原身份 | BP Workspace 的 `BasesAsync`、`VisibleAsync` 与 `BusinessPartnerIdentityOwnerV1.ReadOwnedAsync` 由新普通读取及恢复共用。 |
| 预检及准确价格版本 | `RequirePreviewScope` 与 `RequireVersion` 复用 P02 与 P06，版本与关联对象逐一核对。 |
| Profile、币种、UOM、产品、FILE | `RequireProfile` 和 `RequireFile` 调用真实 Owner 准确历史及 FILE 锁定查询。 |
| 控制与历史版本 | 控制回执及 P06 共用价格版本披露，版本和当前控制独立读取。 |

## 本地验证与自查

验证使用 .NET SDK 10.0.404 Release、单 MSBuild 节点和单 VSTest 进程。真实隔离 PostgreSQL 18 仅监听 55471，实际 Program 监听 55472/55473。编译、中间快照和数据库均放本卡 D 盘 `work`。 [原始证据目录](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/>)

| 验证 | 结果、源码树和原件 |
| --- | --- |
| 受影响集 | 70 项，58 通过，12 失败，0 跳过。范围含 SheetPrice/SheetUnitPrice、原预检及旧列表、真实 PG 并发和迁移授权、BP/FILE/UOM/币种/工程来源接缝及权限反射。树 `fd84fb30c980ec2825ad0f71a0803bb4b5cfb9de`。TRX SHA-256 `7e3c0c24b81eff061dba76cf09fe41da63ab5896d212bcbdfa6c285605bdbf68`。[原件](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/candidate.trx>) |
| 权限种子和 P04 响应复验 | 23 项，22 通过，1 条 ERP 旧反射失败，0 跳过。权限种子准确登记 query/control 且原角色集合完整，实际 HTTP 原键回读及旧批更拒绝通过。树 `36662b97a2e8d1bfdb1f652861c926ca8a5ce64c`。TRX SHA-256 `96504aa9ed249780f0996e10048c0ec79076c144a280f587f194c8feb845d1fc`。[原件](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/rechecked.trx>) |
| 主线一次对照 | 13 项，2 通过，11 失败，0 跳过。树 `adce57fb7e15352bfbe999ac113fbd5be6052499`。TRX SHA-256 `786f9297446702467c097bf364b59e65c8d638e444626a7a28ff85610d1ad052`。[原件](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/main-control.trx>) |
| 前端受影响集 | 5 个 spec、27 项全部通过。`vue-tsc --build --force` 与 Vite build 均为 0。源树 `36662b97a2e8d1bfdb1f652861c926ca8a5ce64c` 的前端路径与待交付内容一致。 [Vitest](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/final-web-vitest.log>) · [构建](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/final-web-vite.log>) |
| 最后价格路由反射复验 | 10 项，9 通过，1 条 ERP 旧反射指纹一致，0 跳过。价格路由独立登记通过。最终受测树 `723323cf64f03149b3bfb696b4236965a3589d66`。TRX SHA-256 `b78e44df1baac122427dd33f5a893563d1580448b4fae4bcfe1843acc07f4477`。[原件](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/final-reflection.trx>) |

| 主线对照 | 判定 |
| --- | --- |
| ERP 1、MES 3、WMS 3、OAWF 1、PlanPub 3 | 11 条既有反射失败与本轮准确主线失败逐项同指纹，与 WP10-03 既有名单一致。 [逐项对照](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/main-comparison.json>) |
| ERP 权限种子测试 | 主线通过，初次候选因新目录断言未登记失败。追加 query/control 的精确目录断言并保持角色集合期望，复验通过。 |
| 未登记范围旧列表 | 主线与候选实际 HTTP 200 和正文共 39 字节一致。SHA-256 `02b96659b87e3b35869b1faceae41157ea6d9f5cb2c2018bc8cc9583287b3597`。 |

合并计算修正复验和新增独立路由用例后，后端受影响集共 71 项，60 通过，11 项既有失败，0 跳过。交付树在最终受测树上仅补齐本报告，前一轮未受修正影响的证据直接复用。

本次运行范围为受影响集。未执行 OrderPriceCorrection 慢用例、整仓全量、真实数据迁移、交付环境切换和 EST 下游端到端采用。

### 自查表 A–G

证据定位以本次源文件行号为准。下面的 PostgreSQL 用例从隔离迁移起步，HTTP 用例走实际 Program。

| 项 | 证据或适用性 |
| --- | --- |
| A1 | `CP6.Core/Services/Erp/SheetPricePublicationV1.Reads.cs:151`。`WP0405_actual_http_original_read_gate_and_legacy_batch_upgrade_are_exact` 实测缺键、存在但撤字段与存在但据点读范围缩到零均为 404，正文逐字节一致。租户绑定见 `SheetPricePublicationStoreV1.cs:62` 的当前租户查询及同事务原结果账。 |
| A2 | `CP6.Core/Services/Erp/SheetPricePublicationV1.Reads.cs:265`。同一读取范围门先于原键查询，HTTP 用例核对据点范围恢复后回到原完整摘要。 |
| A3 | `CP6.Core/Services/Erp/SheetPricePublicationV1.Reads.cs:184`。准确预检、价格版本与 FILE 都过普通读门，伙伴的同一 `VisibleAsync` 位于 `BusinessPartnerWorkspaceV1.Store.cs:179`。撤 edit 能恢复、撤字段或范围原键不披露，同体与异体均见 PostgreSQL 与 HTTP 组合。 |
| A4 | `CP6.Tests/SheetPricePermissionRoutesTests.cs:11`。三个新增 POST 按 HTTP 动词/路由登记 Owner 决定，旧反射集合延用，经候选和主线对照。独立登记与 DEV-1 的共用反射文件三方探针无冲突。 |
| B1 | `CP6.Tests/Erp/SheetPriceLegacyObservationTests.cs:11`。实际 Program 的旧列表与远端基线同状态和正文，旧上传沿原路径。P05 新查询为独立路由。 |
| B2 | N/A。既有列表和旧上传的请求 DTO 和绑定器沿原定义。新增封闭 DTO 只由 P03/P05/P07 路由消费。 |
| B3 | `CP6.Core/Services/Erp/SheetUnitPriceService.cs:246`。原 scope 明确关闭旧批更。`WP0405_legacy_service_rejects_batch_before_touching_price_storage` 与 HTTP 回执用例证明 409 和无旧价写入。 |
| C1 | `CP6.Core/Services/Erp/SheetPricePublicationV1.cs:105`。手工行 UUID 用 GUID 值转小写 D，选择集合顺序无关。`WP0405_selection_digest_agrees_on_set_order_and_uuid_value`。 |
| C2 | `CP6.Core/Services/Erp/SheetPricePublicationV1.cs:109`。文件位置采用原 L:物理行号，人工 M:号采用原 GUID D 值输入。新外部命令键采用原设计 UUID。 |
| C3 | `CP6.Tests/Erp/SheetPriceBatchTests.cs:9`。大写 M:UUID 等价，非规范 L:017 明确拒绝，替换成员摘要改变。 |
| D1 | `CP6.Persistence.PostgreSql/Migrations/Core/20261204161500_SheetPricePublicationV1.cs:81`。原关系直接 ACL 同时要求原 schema 的直接 USAGE。迁移专测建立原关系有 ACL、缺原 schema USAGE 的反例。 |
| D2 | `CP6.Tests/Erp/SheetPriceMigrationPostgreSqlTests.cs:15`。只读来源角色读版本。原结果、准备原件、消费记录、通知的读取与写入按原业务权限另行约束。 |
| D3 | 同一迁移专测读取 `nspacl/pg_default_acl/relacl`，直接 PUBLIC 和纯组员授予为零，实际 SET ROLE 的组员能写读，撤组后失权。 |
| D4 | 同一迁移专测在准确前驱迁移后存 Standard 和 Estimate 两份原件，前滚前后逐份比较完整行 SHA-256。Down 拒绝倒滚。 |
| E1 | `cp6.web/src/views/erp/sheetPriceBatchRecovery.ts:51`。身份戳、预检 scope/业务日及原正文按会话槽位保存。`sheetPriceBatchRecovery.spec.ts` 确认两个范围互不覆盖，切身份读取为空。 |
| E2 | `cp6.web/src/views/erp/SheetPricePreflightPanel.vue:435` 与 `sheetPriceBatchRecovery.ts:66`。已确认回滚允许原键原体重试。未知保留记录。`SheetPricePreflightPanel.spec.ts` 从实际选中提交、回包丢失、清空及换据点走到刷新后原键查询。 |
| E3 | `cp6.web/src/views/erp/SheetPricePreflightPanel.vue:407`。响应关联代次、当前键、身份和会话槽位原值。`SheetPricePreflightPanel.spec.ts` 覆盖换 Base 后迟到预检和迟到提交错误。`SheetPriceHistoryPanel.spec.ts` 验证准确版本返回。 |
| E4 | `cp6.web/src/views/erp/SheetPricePreflightPanel.vue:199`。统一失效入口涵盖清空、切法人/Base/日期/ImportDiv、模式、Profile、上传替换、手工行增删/改值、产品和零价补充、提交理由/选择编辑及退出面板。未知原命令保留。实际按钮、文件、手工和上下文路径见面板 spec。 |
| E5 | `cp6.web/src/views/erp/SheetPricePreflightPanel.vue:424`。稳定码经 i18n 展示。带持久 `REJECTED` 的回应核对原回执，事务回滚业务拒绝提示重检，`COMMIT_UNKNOWN` 提示查原键。 |
| E6 | `cp6.web/src/views/erp/sheetPriceBatchRecovery.ts:74`。比较 commandKey、scope、previewId、previewDigest、selectionDigest、所选精确行 ID，另验终态、摘要、决定时间、行结果和正式版本引用。缺字段处理为拒绝认领、保留原键。`sheetPriceBatchRecovery.spec.ts` 有两侧同缺、单侧缺、非有限数及版本缺摘要。 |
| F1 | `CP6.Core/Services/Erp/SheetPricePublicationV1.cs:52`。跟随共享 Main Owner 唯一提交。`WP0405_failure_on_second_selected_price_cannot_leave_any_native_effect` 注入第二行后核对零效果、原键可确认重试。 |
| F2 | `CP6.Core/Services/Erp/SheetPricePublicationV1.cs:180`。`WP0405_selected_rows_commit_once_and_original_key_recovers_an_unknown_reply` 在实际 COMMIT 成功后丢回包，原键返回唯一结果。本卡为价格事务，无数量参与，不触发仅适用数量参加者的 40001/40P01 自动整笔重试。 |
| F3 | `CP6.Tests/Erp/SheetPricePublicationPostgreSqlTests.cs:203` 及双连接用例。第二行故障、旧价头推进、Profile 与担当换头均整批零价格写入。`WP0405_source_share_lock_is_taken_once_and_reacquired_after_savepoint_rollback` 检查真实关系锁与保存点后重新取锁。 |
| G1 | 本报告“剩余出口”六条直接依赖边与原 AC 表。实际 Main 缺压纹 Owner 的部分随 WP04-06、WP14-03 接续。 |
| G2 | `CP6.WebApi/Controllers/Erp/SheetUnitPriceController.cs:58`、`cp6.web/src/views/erp/SheetUnitPriceView.vue:53`。实际 Program 与 Vue 消费价格 Owner 的读恢复合同，FILE 和人工提交在真实 PostgreSQL 上采用同一 Owner；真实压纹和 EST 正式采用按后续依赖验证。 |

## 交接状态

验证运行与临时环境于 2026-12-04T17:14:08.1768786Z 收尾。55471–55479 无监听，已关闭本卡进程并回收 D 盘临时源码快照、构建产物和隔离库。保留 TRX、Vitest 原件和验证脚本。 [运行收尾原件](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/runtime-closeout.json>)

价格互斥资源与 MAIN-HEALTH-01 的在途内容无重叠。共用 `ErpPermissionAttributeTests.cs` 的价格路由由独立精确登记核对，三方文本探针无冲突。 [三方探针](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/reflection-integration-verified.log>)

本地分支 `codex/wp04-05` 保留给总控复核，DEV-2 保留登记。未推送、建 PR、运行 Actions 或部署。 [改动路径](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/verified-paths.txt>) · [工作流静态核对](<D:/CP6-test-artifacts/WP04-05/exec-20261204T161132Z/workflows.json>)

## R1 返工

开工为 2026-12-04 17:41:49 UTC，验证与收尾截至 2026-12-04 18:04:53 UTC。基线为 Main bf531048dbadf93f6b084dba7f94feae400fe334，返工起点为 52f979545b8c689e1ae288c3e9717abe626a99c5。后端验证树为 68ad5a41f0666c9ab1ae454342e738c110f1b251。模拟范围包括隔离压纹 Owner 和 B1 的两日业务时钟，实际 PostgreSQL 18 只监听回环。部署状态未运行。

- B1（AC-P05、P16、P17）。P05 在全部涵盖基准日的合法版本上校验明确日期裁决，存在多个候选且裁决缺失或无法唯一指向时返回 CONFLICT。P08 预检和 P03 锁后资格复核共用窗口歧义判定，P03 对已选冲突行写前返回 409 CONFLICT。P06 仍可按原编号读取不可变原件。真实 PostgreSQL 用例 WP0405_R1_overlapping_explicit_windows_without_ruling_conflict_in_query_and_batch 覆盖冲突、合法单窗、明确裁决、准确历史和混选批次零写。对应 SheetPricePublishedHeadsV1.cs:24、SheetPricePreflightV1.cs:293、SheetPricePublicationV1.cs:60。
- B2（P07 接口和 AC-P20）。冻结 ERP-PRICE-R2 第 20、53、135 行将停用和重新裁决交给独立控制能力。原候选的预检复核可阻止价格发布，但会返回通用 PREVIEW_STALE 并保存拒绝回执。R1 在身份锁内先检查现行控制，P03 返回 409 PRICE_IDENTITY_RETIRED，不写价格原件、通知、命令结果或预检消费记录。P08 给出相同逐行错误码，P06 历史可读。WP0405_R1_editor_cannot_publish_or_restore_a_retired_price_identity 实测有维护权、无控制权的主体不能发布或恢复，恢复独立控制权后由 P07 完成恢复。对应 SheetPricePublicationV1.cs:60、SheetPricePublicationV1.Control.cs:35、SheetPricePreflightV1.cs:294。
- A1。主线上仅运行一次 Business_partner_identity_forward_migration_observes_existing_rows_once_without_role_grants。断言与候选复核同样漏列 command-result.audit.read，测试与迁移 blob 均相同，归 PRE_EXISTING。

| 原件 | 通过／失败／跳过 | SHA-256 |
| --- | --- | --- |
| candidate-r1.trx，SheetPrice、WP04-04、WP04-05、迁移、精确权限路由 | 18／0／0 | 60d2b8737719da9f64f617492c11e97091808c681732131aa6ba1b293549695a |
| reflection-r1.trx，权限反射一次 | 21／11／0，11 项与主线同指纹 | fb8751904feba2ebfd180db28d8eedc6df204fe955ce046d6de910d1f1c8caca |
| baseline-a1.trx，主线伙伴断言一次 | 0／1／0 | 4423144b262a9f8142df92860c485c1efe4bda29adca2ecd7ad4ef496ad12720 |

反射指纹和旧列表字节对照见 validation-evidence.json。红测证据见 red-r1-fixture.trx。原件和自查表存于 D:/CP6-test-artifacts/WP04-05/exec-r1-20261204T174149Z/。范围限定为定向后端验证。前端文件未改，R1 未运行前端检查。真实压纹、业务时点证据和下游实际采用沿用本报告的六条剩余出口。 本轮续提至 DEV-2 已登记的 codex/wp04-05。派工消息括号所列 codex/wp04-04 已随 #1374 合并回收。提交留在本地，DEV-2 保留给总控复核。

### R1 自查表

| 项 | 证据或适用性 |
| --- | --- |
| A1 | P05 冲突／停用分支在 SheetPricePublicationV1.Reads.cs:80 仍核全部相关版本普通读权。WP0405_actual_http_original_read_gate_and_legacy_batch_upgrade_are_exact 对照缺键与已撤权原件的 404 正文。 |
| A2 | SheetPricePublicationV1.Reads.cs:15 先核范围再查原键。原件 HTTP 用例覆盖零可读范围。 |
| A3 | SheetPricePublicationV1.Reads.cs:47、76、86。P06 保留准确历史读门，P05 公布冲突或停用前仍核普通读权。B1、B2 回归点读原编号。 |
| A4 | SheetPricePermissionRoutesTests.cs:11 按动词与模板匹配，WP0405_publication_and_query_routes_are_exact_and_require_authenticated_owner_decisions 通过。本轮反射一轮，对照主线 11 项既有指纹。 |
| B1 | SheetPriceLegacyObservationTests.cs:11 运行实际 Program 旧列表，正文和既有基线原件逐字节对照。 |
| B2 | N/A，本轮没有旧入口 DTO 或路由改动。 |
| B3 | SheetPricePublicationPostgreSqlTests.cs:26 的 WP0405_actual_http_original_read_gate_and_legacy_batch_upgrade_are_exact 重验原卡旧批更 409，DELIVERY 的 P03/旧入口合同仍适用。 |
| C1 | SheetPricePublicationV1.cs:113 的 SelectionDigest 保留规范化实现，WP0405_selection_digest_agrees_on_set_order_and_uuid_value。 |
| C2 | N/A，本轮未改输入标识校验。 |
| C3 | SheetPriceBatchTests.cs:9 覆盖大写 M: UUID 与非规范物理行号。 |
| D1 | SheetPriceMigrationPostgreSqlTests.cs:29 复测原表与原 schema 的直接授权。 |
| D2 | N/A，本轮没有迁移或消费授权变更。 |
| D3 | SheetPriceMigrationPostgreSqlTests.cs:58 核继承、撤组；同组用例核 PUBLIC 与成员直接授权。 |
| D4 | SheetPriceMigrationPostgreSqlTests.cs:72 比较前滚旧原件摘要。 |
| E1 | N/A，本轮未改前端恢复记录或身份绑定。 |
| E2 | N/A，本轮未改前端重试键或草稿生命周期。 |
| E3 | N/A，本轮未改请求代次或前端结果匹配。 |
| E4 | N/A，本轮未改清空或替换草稿路径。 |
| E5 | N/A，本轮未改前端错误映射和恢复引导。P03 两项新拒绝为服务端写前 HTTP 409。 |
| E6 | N/A，本轮未改前端匹配或回执字段。沿用原 DELIVERY 的回执比较盘点和 Vitest 原件。 |
| F1 | SheetPricePublicationV1.cs:57、60 在原外层事务身份锁内观察，两个 R1 回归用实际 PostgreSQL 断言版本、身份、通知、原结果及消费记录无新增。 |
| F2 | SheetPricePublicationPostgreSqlTests.cs:88 的 WP0405_selected_rows_commit_once_and_original_key_recovers_an_unknown_reply 在真实 PostgreSQL 注入提交回包丢失并用原键恢复。本轮未新增数量事务参与者。 |
| F3 | SheetPricePublicationPostgreSqlTests.cs:203 的 WP0405_failure_on_second_selected_price_cannot_leave_any_native_effect 复测第二选中项失败。两条 R1 回归混选正常键并确认零写。 |
| G1 | DELIVERY 原剩余出口六行与 task-definitions.json:5283、30312、30454、30990、31474、31886 的直接依赖一致。 |
| G2 | SheetPricePublicationPostgreSqlTests.cs:26、292、358 的实际 HTTP 和 PostgreSQL 调用消费本卡合同。下游实际采用按原六条依赖边跟踪。 |

## R2 返工

本轮从 2026-12-04 18:21:42 UTC 开始，于 2026-12-04 18:49:24 UTC 收尾。Main 基线为 `bf531048dbadf93f6b084dba7f94feae400fe334`，R2 起点为 `8ddd92c54429318d37cda5e2af4cf8ca461475eb`，定向验证树为 `80255a62a396dd3d2e6a4893fc288e72a1ee6e0e`。21 项递归前置及拆分余卡在基线均为 DONE。#1374 已采用并回收 WP04-04 分支，按 R2 卡和 DEV-2 登记在 `codex/wp04-05` 续提。 [前置证据](<D:/CP6-test-artifacts/WP04-05/exec-r2-20261204T182216Z/prerequisites.json>)

P03 在身份锁内检查整批已占用键的正式原件读权。P06 的租户、法人/据点、伙伴原件、Profile 依赖和 FILE 原件检查统一由 `SheetPriceOriginalReadV1` 提供。不可读时返回与缺失同体的 `404 PRICE_ORIGINAL_NOT_FOUND`，从写入点之前退出。隔离 PostgreSQL 和实际 HTTP 验证价格身份、版本、控制、通知、命令结果与审计零新增，旧预检未消费。恢复 FILE 原件读权后，同一提交键仍得到 `409 PRICE_IDENTITY_RETIRED`。

### 身份状态返回点盘点

| 入口 | 分支 | 读权与状态的先后 | 不可读时返回 |
| --- | --- | --- | --- |
| P03 新命令 | `PRICE_IDENTITY_RETIRED`、`CONFLICT`、`PRICE_HEAD_CHANGED`、当前头引起的 `PREVIEW_STALE`、发布或无变更 | `SheetPricePublicationV1.cs:34、63、111` 先过当前范围、预检和写许可，再在身份锁内对已选键的全部当前原件调用 P06 的普通读权校验。通过后才判断状态与执行原预检复核。 | 同缺失原件的 404。整批零写，预检未消费。 |
| P02 预检原件及 P03 预检准入 | 已保存的控制修订、停用/冲突行问题、`PRICE_PREVIEW_INVALID` | `SheetPricePublicationV1.Reads.cs:189` 校验原预检引用的准确版本。只有身份状态的旧行按完整键补做普通读权校验，再返回预检或判断准入。 | 同缺失预检的 404。 |
| P03 原键及 P04 恢复 | 同体、异体、封闭键冲突、既存 `PREVIEW_STALE`、已消费预检 | `SheetPricePublicationV1.Reads.cs:15、150` 与 `SheetPricePublicationV1.cs:47`。先校验范围、主体、预检及命令所引用原件；无版本号的 STALE 回执按其已选行重核当前正式原件；最后比较意图或披露消费状态。 | 同缺失键的 404；原命令账无新增。 |
| P05 查询 | `ACTIVE`、`CONFLICT`、`RETIRED` | `SheetPricePublicationV1.Reads.cs:67、76、86、146`。范围门先于查询。活跃结果按准确版本过 P06 校验，冲突和停用按相关候选版本逐个校验，再加入可见结果和计数。 | 该键和缺失键一样不出现在 `items` 和 `total`。 |
| P07 控制 | `PRICE_AMBIGUOUS`、控制修订/政策 STALE、转移及恢复资格 | `SheetPricePublicationV1.Control.cs:21、31`。先过范围，身份锁内过全部正式版本普通读权，再核状态、修订和独立 `control` 权限。原键复用上述 Replay。 | 与缺失身份同体 404，无控制改写。 |
| P08 人工预检及 P01 文件预检 | `PRICE_HEAD_UNPROVEN`、`PRICE_IDENTITY_RETIRED`、`CONFLICT`、正式头及控制修订 | `SheetPricePreflightV1.cs:169、277、284、300`。先过请求范围，再核当前键的正式版本普通读权，只把可读原件交给逐行判定。 | 正式头按缺失键处理。可观察的旧价仍沿原预检语义，P03 对实际占用的键独立强制校验。 |

### 定向验证

.NET SDK 10.0.404 Release，单 MSBuild 节点和单 VSTest 进程。隔离 PostgreSQL 18 使用本卡端口 55471，实际 Program 使用 55472/55473，均在回环。模拟压纹 Owner、工作簿与业务时钟沿正式测试夹具。 [验证原件](<D:/CP6-test-artifacts/WP04-05/exec-r2-20261204T182216Z/validation-evidence.json>)

| TRX | 通过／失败／跳过 | SHA-256 |
| --- | --- | --- |
| `red-r2.trx`，R1 产品代码与新 HTTP 断言 | 0／1／0，预期 404 实得 409 | `6a9a4840008bc3738a9c4ae2987146c8add2cfd212462583567317d67f72d72e` |
| `candidate-r2.trx`，SheetPrice、WP04-04、发布 PostgreSQL、迁移及精确权限路由 | 20／0／0 | `949f7c5151f0b449c5b3dd0939ad2a485b98ce4afb039134d75a678aa3dd0d3a` |
| `reflection-r2.trx`，权限反射一次 | 21／11／0，11 项与主线同指纹 | `819faa427f92d8ea97985cbe7bd8a5665ffc297d14e89da857072c2de64e3895` |

最终候选首次执行时，13 项 PostgreSQL 用例因夹具拒绝复用既存目录而未进入业务断言。分配新的隔离目录后复用同一源码树的编译产物执行，保留首次执行原件。 [夹具执行原件](<D:/CP6-test-artifacts/WP04-05/exec-r2-20261204T182216Z/fixture-r2-trx>)

正式用例 `WP0405_R2_hidden_retired_identity_has_the_same_http_body_as_a_missing_original` 覆盖 P02/P03/P04/P06/P07 的原件不可读和缺失同体，P05/P08 隐藏不可读头、整批零写及恢复读权后的 409。R1 B1 的重叠窗口、B2 的可读停用与独立控制权均在定向组复验。全量套件、前端、部署和真实业务库场景本轮未运行。真实压纹、业务时点原件和下游实际采用按本报告剩余出口续接。

### R2 自查表

| 项 | 证据或适用性 |
| --- | --- |
| A1 | `SheetPriceOriginalReadV1.cs:12、23`。R2 正式 HTTP 用例对照缺失与 FILE 撤权；原 HTTP 用例 `WP0405_actual_http_original_read_gate_and_legacy_batch_upgrade_are_exact` 复测字段撤权和零可读范围。 |
| A2 | `SheetPricePublicationV1.Reads.cs:15、150` 与 `SheetPricePublicationV1.cs:34` 先过范围才查原键。R2 用例核对撤权后的 STALE 原键恢复、同体与异体响应和缺失键同字节；零范围沿一致短路。未作时延分布测量。 |
| A3 | `SheetPriceOriginalReadV1.cs:23` 是 P06、P03、P05、P07、P08 的共同普通版本读权校验。R2 正式用例实测撤销 FILE 动作，B2 用例保留独立控制许可。 |
| A4 | `SheetPricePermissionRoutesTests.cs:26` 按动词与模板精确登记，定向通过；单次反射与主线指纹对照。 |
| B1 | `SheetPriceLegacyObservationTests.cs:11` 运行实际 Program 旧列表，与主线原件比较状态和字节。 |
| B2 | 不适用，本轮未改旧入口的请求 DTO 或绑定。 |
| B3 | `SheetPricePublicationPostgreSqlTests.cs:26` 实测原卡已关闭的旧批更继续返回原 409。 |
| C1 | `SheetPriceBatchTests.cs:9` 复测选中集合顺序与 UUID 值规范化。 |
| C2 | 不适用，本轮未改外部标识输入的接受范围。 |
| C3 | `SheetPriceBatchTests.cs:9` 复测大写 M: UUID 和非规范物理行号。 |
| D1 | `SheetPriceMigrationPostgreSqlTests.cs:29` 复测原表直接授权和原 schema 使用权。 |
| D2 | 不适用，本轮未改数据库对象和消费授权。 |
| D3 | `SheetPriceMigrationPostgreSqlTests.cs:58` 复测 PUBLIC、纯成员、组继承和撤组。 |
| D4 | `SheetPriceMigrationPostgreSqlTests.cs:72` 复测前滚前后存量原件摘要。 |
| E1 | 不适用，本轮未改前端原键、原正文与身份绑定。 |
| E2 | 不适用，本轮未改前端重试和草稿换键。 |
| E3 | 不适用，本轮未改前端请求代次与结果匹配。 |
| E4 | 不适用，本轮未改前端草稿入口。 |
| E5 | 不适用，本轮未改前端错误映射；不可读分支复用既有 404。 |
| E6 | 不适用，本轮未改前端参与比较的字段。原报告的回执比较表和 Vitest 已有证据继续适用。 |
| F1 | `SheetPricePublicationV1.cs:59、63` 在既有外层事务内先检查普通读权。R2 正式用例断言预检未消费、正式对象/通知/命令审计无新增。 |
| F2 | `SheetPricePublicationPostgreSqlTests.cs:88` 的 `WP0405_selected_rows_commit_once_and_original_key_recovers_an_unknown_reply` 复测真实 PostgreSQL 提交回包丢失与原键恢复。未新增数量事务。 |
| F3 | `SheetPricePublicationPostgreSqlTests.cs:203` 复测第二个选中项失败后的整批回滚。R2 用例混选正常键与不可读键、核对零写。 |
| G1 | 「剩余出口」六条依赖边核对 `task-definitions.json:5283、30312、30454、30990、31474、31886`。 |
| G2 | R2 正式用例运行实际 HTTP 及 PostgreSQL；下游采用继续由「剩余出口」列明的卡接续。 |

候选留在本地 `codex/wp04-05`，DEV-2 保留原任务登记，供总控复核。自起进程与本卡端口监听均已退出。命令执行策略拒绝递归清理，已停止的隔离库与编译输出保留在本轮 `work`。 [资源收尾](<D:/CP6-test-artifacts/WP04-05/exec-r2-20261204T182216Z/runtime-closeout.json>)

## 总控复核与同 PR 台账登记

以下登记随 [PR #1375](https://github.com/GTX537/CP6/pull/1375) 提交。上述工作区状态均为历史记录。产品候选为 `6475c17fe02ae877efff7d6f098453e69a30e28f`，树 `07c5f3b72045c298b6a347aa7ddbe736bc080d78`。PR 合入受保护的 `main` 后，须由总控核对远端同时包含产品候选和本次台账提交，本登记方生效；台账 `remote_main_sha` 暂记须包含的产品候选祖先，实际远端合并 SHA 待合并后核对记录。

### 三轮总控复核

1. 首轮 **FAIL**：[复核回执](<D:/CP6-test-artifacts/WP04-05/coord-verify-20261204T171730Z/复核回执.md>)。P05 对无唯一裁决的跨日期重叠窗口返回 ACTIVE；总控另裁定 P03 普通维护可绕开 P07 恢复停用身份，两项均返工。
2. R1 **FAIL**：[复核回执](<D:/CP6-test-artifacts/WP04-05/coord-verify-r1-20261204T180644Z/复核回执.md>)。重叠窗口 B1 已通过，但 P03 对不可读停用身份返回 409 泄露状态；伙伴迁移旧断言核对主线后为 PRE_EXISTING。
3. R2 首次复核 **FAIL（夹具初始化）**：[复核回执](<D:/CP6-test-artifacts/WP04-05/coord-verify-r2-20261204T185349Z/复核回执.md>)。脚本的隔离 PostgreSQL 目录名不满足夹具前缀，15 项在初始化停止，探针未进入断言；源码读门盘点及 R1 时间核对通过。总控修改目录名并按同一候选与筛选器[补跑](<D:/CP6-test-artifacts/WP04-05/coord-verify-r2-rerun-20261204T190451Z/RECEIPT.md>)，53 项中 42 通过、11 项反射与主线同指纹，P05 与 B2 探针通过，裁定 **R2 PASS**。首次 FAIL 原件不覆盖。

### 目标级原 AC 与暂挂归属

ERP-PRICE-01 保持 `PLANNED / OPEN_GAPS`。28 项原 AC 中，完整通过 9 项（P03、P06、P08、P10、P11、P12、P13、P14、P17），16 项仅局部证据（P01、P02、P04、P05、P07、P09、P15、P16、P18、P19、P20、P21、P23、P26、P27、P28），3 项后继整例未运行（P22、P24、P25）；局部项在原 AC 目录保持 `NOT_RUN`。四项必需修订未运行。

WP04-04 原台账暂挂至 WP04-05 的各项现按以下逐条登记；“完成”仅指原 AC 价格侧原例，表中另列的跨域联验仍未执行。

| 原 AC | 本卡结果与剩余归属 |
| --- | --- |
| AC-P02 | 部分：XLS/损坏拒绝已有证据；加密文件原例暂挂 WP14-03。 |
| AC-P05 | 部分：不同背纸与准确旧头在模拟正例已验证；真实 Owner 原件重放暂挂 WP14-03。 |
| AC-P07 | 部分：更换 Base 的迟到预检已有面板证据；ImportDiv 变更的完整原例暂挂 WP14-03。 |
| AC-P08 | 完成：FILE/人工 2/3 选行原子效果与回执，未选零写。 |
| AC-P09 | 部分：Profile、担当与旧头变更已证，货币/UOM/政策等逐项变化及跨域最终效果点暂挂 WP14-08。 |
| AC-P10 | 完成：同键同体原回执、异体拒绝与原效果保留。 |
| AC-P11 | 完成：本价格事务提交回包丢失后原键恢复唯一效果；跨域未知提交另由 WP14-08 联验。 |
| AC-P12 | 完成：NO_CHANGE 有回执，无新版本或通知。 |
| AC-P13 | 完成：撤 edit 可恢复，撤字段/范围读权不披露；跨域撤权另由 WP14-08 联验。 |
| AC-P14 | 完成：版本、控制、审计、命令和通知同事务，第二行失败回滚。 |
| AC-P15 | 部分：价格侧 Standard/Estimate 分键；EST 实际选择暂挂 WP04-06、WP14-03。 |
| AC-P16 | 部分：显式日期窗口选择已证；非当前日真实 Owner 原件重放暂挂 WP14-03。 |
| AC-P17 | 完成：同日或明确窗口重叠无唯一裁决返回 CONFLICT，含总控补跑探针。 |
| AC-P20 | 部分：停用保历史版本及独立当前控制已证；跨域历史可用性暂挂 WP14-08。 |
| AC-P26 | 部分：原通知与重放无重复写入已证；真实重投去重、异体隔离及迟到防覆盖暂挂 WP04-06、WP14-08。 |
| AC-P28 | 部分：旧 BatchUpdate 关闭；旧 Calculate、切换与真实迁移回退暂挂 WP04-06、WP14-09。 |

原表未纳入上述暂挂清单的局部与未运行项，按本报告“剩余出口”六条依赖边接续。WP04-06 提供 EST 真实 Selector、Guard 与通知接入；WP14-02/03/06/08/09 分别承担商业交接、目标级原例、财务组合、跨域最终效果及旧写者切换。真实压纹及业务时点来源须由 Main ERP 主数据实际提供者交付；本卡不以模拟 Owner 代替真实来源。

### 有效时间与台账登记

首轮从 16:09:12.833402 至 17:14:08.1768786 UTC，约 **3895.343 秒**；R1 从 17:41:49 至 18:04:53.6267040 UTC，约 **1384.627 秒**；R2 从 18:21:42 至 18:49:24.3020646 UTC，约 **1662.302 秒**。按各轮实际起止相加后取毫秒，执行方累计 **6942.272 秒**；总控复核、轮次间等待及本次台账工作不计入。M 卡预算 14400 秒，未使用缓冲。起止分别取本报告及各轮 `runtime-closeout.json` 原件。

前滚迁移 `20261204161500_SheetPricePublicationV1` 的原表权限、撤组与旧原件摘要仅在隔离 PostgreSQL 测试库验证；未对真实业务库运行迁移，也未部署。
