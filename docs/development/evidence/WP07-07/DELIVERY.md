# WP07-07 采购来料验收应用

## R4 旧按钮与页面锁

WP07-07x 仅交第一阶段复核。以 `602ffd44` 为第一父，普通合并派工指定的 `485022be`，提交 `13686cb2411cffff3eacad7b3c15369de1c7a76f`。接合只带入主线的 12 个文档与台账文件，未改后端。原 AC 和后继边界见下文。

[应用当前验收决定](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.vue#L179)是本页唯一发新编号的入口，含放弃或结束后重新确认。两页先后操作时，原页成功清号会让另一页读到和最初相同的空存档。[取得页面锁后](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.vue#L284)，按原单重读当前验收，响应返回后再核本次操作、单据、身份及本机存档。有效目标、强标签、正文摘要均相同才保存并发送。已应用或发生变化时显示新状态和“已在其他窗口处理”，迟到的存储通知不清掉这条说明。重读失败或返回不合法时不发送，可刷新后重新确认。原号重试沿用原标签和原正文，不增加发送前读取。

[取锁与查回](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.vue#L241)区分其他窗口持锁、浏览器不提供锁或拒绝取锁、存储失败和查询失败。首次无法安全保存时不发送，分别提示页面锁或浏览器存储。查回匹配的已提交结果时，缺锁仍显示历史回执，不提供重试或结束，不清原号。页面提示换用支持页面锁的浏览器或通过安全连接重新打开。原号只在原浏览器配置、同源且存档仍在时可自动恢复，换浏览器或换源不会转移存档。

### R4 验证

证据根为 `D:/CP6-test-artifacts/WP07-07/r4-20261223T210646Z/`。所有构建和测试按步骤经本机重任务锁执行。

- [复核反例](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.spec.ts#L1041)在旧页面发出两次，见 `repro.log:123–133`。正式用例改为首次提交成功才返回已应用，通知送达前后都断言只发一次。新增探针见 `red.log:124–371`，旧页面 12 失败，原号重试对照通过。追加的迟到通知提示断言见 `notice-red.log:250–259`，首版自动刷新会清掉说明。
- 定稿 `web-final.log:123–149` 共 140/140，验收组件 130、收货面板 7、收货页 3，零跳过。`vue-tsc --build` 退出 0，见 `type-final.end.json`。复核反例在迟到通知前后保持一次发送，自动刷新保留处理说明。
- 旧程序集门禁虽报 2/2，生成目录与主线相同，缺本卡 6 个触发器和 1 条迁移，不采用。首次构建参数被拆分，修正后仅构建 Release 的 CP6.Tests 及依赖，0 错误、313 警告。重建后 PostgreSQL 18 隔离目录门禁 2/2，两份生成文件与候选 Git 对象逐字节相同，见 `pg-catalog-final/summary.json`、`catalog-check.txt`。
- 沿用 R3 的 `verified-groups.json` 29/29 和 `inputs.txt` 所列检验 11/11。目录两项已包含在 29 条中，不重复计数。未跑其他后端组、全量或真实双窗口。并发由组件测试控制锁、接口及通知顺序。

## R3 关窗、换人和多窗口恢复

本轮登记为 WP07-07x，只交 WP07-07 第一阶段复核。接合提交 `ecf890c30ae363e74b28f3100ea5435085935fd6` 的第一父为主线 `69591c48a4fba93226dd89987e07a9e0244efea4`，第二父为 R2 候选 `30e912373e058561895f5ef3984e1fe21cd39f01`。以 `95977191` 为共同祖先，只有 Core 目录冲突。保留主线对象版本，增加 6 个触发器和一条迁移。结果含 2577 个触发器、798 个函数和 379 条按时间排序的迁移。接合时其余 36 个文件与上轮候选逐个对象一致。

[恢复入口](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.vue#L374)通过既有[收货身份读取](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.cs#L147)取得当前租户和操作员。两者及收货单均按 UUID 值规范化，按三者分开存入本机同源浏览器。重新登录后用新身份戳约束本次操作。取不到可信身份时不载入存档，恢复权限后可刷新。换人、换单和卸载使在途操作失效，换人同时撤下旧界面和历史，保留旧人的存档。

[写入与兼容](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.vue#L101)只保存请求编号、单号、目标应用编号、强标签、正文摘要、已发送标记、未明或回滚状态及本地版本。每次发送前先写入已发送和未明，保存失败不发送。不保存原始登录资料、数量、历史结果或“未登记”资格。旧标签页存档仅在身份戳相符时迁入，缺发送标记按已发送且未明处理。已有不同原号时保留两份，优先核对本机记录。清除浏览器数据、私密窗口销毁存储、换浏览器或换设备不在恢复保证内。

[并发处理](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.vue#L228)用浏览器 Web Locks 按租户、操作员和单号互斥，进入后重读并比对快照。每次重试更新本地版本，同键同体也能识别过期操作。其他窗口收到存储变化后重读，撤销过期的重试或结束资格。只读查询可在原发送未返回时进行，清除之前仍须取得锁并核对版本。缺少安全存储或锁的浏览器不能提交。卸载、换人和换单主动释放旧操作的锁。打开原单或空面板优先查原号，不自动发送应用。查看其他单据不替换原请求。

**剩余出口**　[任务定义](../../task-definitions.json#L14008)的原九项前置已完成。WP09-13 和 WP09-14 仍待交付。GR-AC098、108、110 和 R10–R13、R16–R17 中依赖同叶新范围、逐槽复用或排除批准、新周期完整决定及 ScopeProof 的部分继续开放。旧决定在部分作废后立即失效，显示待重新评定。后续回本卡联验 80 实收、70 验收、10 拒绝以及迟到、恢复、竞争、清单和供给替换。保留下文原验收表及十一条后继边界，未登记完成或开放下游。

### R3 验证

本轮证据位于 `D:/CP6-test-artifacts/WP07-07/r3-20261223T185416Z/`。旧页面关窗后查询为零，换人再换回找不到原编号，见 `web-red.log`。新增并发、隔离和存储异常探针见 `web-races-red.log`。中途发现卸载后未返回的发送仍占锁，保留 `web-new.log`。两条复核反例已固化在[正式用例](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.spec.ts#L806)中并转绿。

| 验证 | 结果和原件 |
| --- | --- |
| 构建和目录 | 十项目 Release /m:2 一次，0 错误、314 警告。隔离 PostgreSQL 18 重放和身份依赖门禁 2/2，生成的 Core 和依赖目录均与 Git 对象逐字节相同，见 `catalog-check.txt`。 |
| 定向后端 | 两种安装顺序和前滚 4/4，商业先行与更正、双叶竞争、补链 3/3，读权及采购权限 19/19，库存先行 HTTP 1/1。含目录共 29/29，覆盖全部 10 个 Wp0707 方法，见 `verified-groups.json`。R1 的检验回归 5+6 条按输入核对后复用，见 `inputs.txt`。 |
| 页面 | 初跑发现迁移后仍检查旧位置及失败组件残留的问题，改为同时断言新旧人员存档并自动卸载。验收组件 116/116，另两份未变输入复用同轮收货面板 7/7、收货页 3/3，合计 126/126。修正测试类型后 vue-tsc 通过。见 `web-acceptance.log`、`web-page.log` 和 `web-type-final.end.json`。 |
| 真实浏览器 | Edge 关闭唯一窗口后新开，原号查询仍断线，换人撤下界面，切回本人查回原号，另读现量，再开不再查旧号。1 次应用、2 次查询、他人旧号调用 0，见 `browser/replay.json` 与 5 张截图。使用真实父面板、隔离服务和数据库，模拟回包丢失、查询断线、身份切换与第二人身份答复。未接生产登录。多页同时操作由组件用例覆盖。 |

以上为本地第一阶段证据，未运行全量、生产环境或远端工作流。下文 R2、R1 和 C1 的结论分别记录当时的版本。

**为什么要区分首次和重试。** [应用服务](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.cs#L141)先读后写。第一次发送可能仍在读写间隔中，[只读核对](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.cs#L94)等已持门的写者退出后看到未登记，原发送随后仍可能提交。再次发送时，当前读权又可能在查询历史之前被拒绝。重试的 404、写前拒绝和单次回滚都不能排除此前已登记。

### 原编号去留和操作入口

表中“保留”包含原内容和强标签。“清除”只处理当前身份和本次请求相符的本地存档。用例行号见 [GoodsReceiptAcceptance.spec.ts](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.spec.ts#L471)。

| 答复或动作 | 首次发送 | 此前已发送的同号重试 | 用例行 |
| --- | --- | --- | --- |
| 直回、查回或核对已登记，回执相符且持锁 | 清除，展示历史并另读当前状态 | 同样清除并展示历史 | 118、257、421、471、563、580、689 |
| 缺少页面锁 | 不发送，不新建存档 | 不发送。查询匹配则展示历史，保留原号待恢复后重新打开核对 | 1141、1153 |
| 带业务码的 404 | 清除，核实权限后刷新再确认 | 保留，只开放查询，权限恢复后查原结果 | 257、471、537、715 |
| 带业务码的 400、409、412、422，含冲突、来源变化和过期 | 清除，按原因重新取数 | 重新核对。可读且未登记才清除并给刷新入口，已登记按历史处理，冲突、不可读或断网保留待查 | 454、537、689 |
| 带写前拒绝标记的 503 | 保留，可查或同号重试 | 保留，可查或同号重试，先前的未登记结论已失效 | 257、471、580 |
| `TECHNICAL_RETRY` | 保留，记录首次回滚，可查、同号重试或点放弃再核对 | 保留先前未明状态，可查或同号重试，不能凭单次回滚放弃 | 144、186、580、715 |
| 放弃或结束 | 首次回滚点放弃时再核对，未登记才清除并刷新 | 查得未登记后由本人确认结束，再核对仍未登记才清除并刷新 | 186、580、715、742 |
| 断线、超时、401、403、无业务码、其他 5xx、结果未知、同码 503 无标记 | 保留，只能查 | 保留，只能查 | 284、563 |
| 查询返回 404 | 保留，继续核对，未登记才可重试或确认结束 | 同样重新核对，已登记且匹配则展示历史 | 327、471、563、614 |
| 核对返回 404、409、5xx 或断线 | 保留，稍后再查 | 保留，稍后再查 | 614、689、742 |
| 查询时范围异常 | 保留，恢复后查。已确认首次回滚仍可同号重试 | 保留未明记录，恢复后查 | 307、614 |
| 回执、核对字段不符或缺失 | 保留，退回只查 | 保留，退回只查 | 90、352、596、689、742 |
| 换单、卸载、重开 | 保留，其他单可看，回原单先查 | 保留，旧回包失效，重新核对后才可结束 | 118、208、634、715、806 |
| 换身份 | 撤下旧界面、作废在途动作，保留旧人原号 | 按身份隔离保留，原人回来先查询，不复用结束资格 | 144、384、634、742、827、868、1002 |
| 损坏存档 | 保留，不自动发出，提示人工核实 | 同样保留，不自动发出 | 672、791、1023 |

“结束这次未登记的操作”仅在当前核对相符时提供。确认前和核对返回后检查在线状态、身份、当前请求、收货单及存档。取消、断网、核对失败或登记已变化均不按结束清号。登记变为已登记时提示重新查询。迟到的原发送仍可能生效，结束操作不会撤销服务端写入。其他收货单可只读查看，未决时不能覆盖原请求。

## R2 同号重试被拒绝后的恢复（历史验证）

证据目录为 `D:/CP6-test-artifacts/WP07-07/r2-20261223T170211Z/`。各步经 `heavy-guard.ps1` 单独执行，命令和输入摘要见同名 `.start.json`，结果见 `.log` 和 `.end.json`。

- `red.log` 在原页面运行新增和加强后的验收用例，60 通过、46 失败。第 37–38 行复现同号重试撤权后存档为空，第 102 行复现单次回滚开放放弃。失败数包含新增按钮尚不存在等断言。
- `spec.log` 三份收货页面用例 116/116，含本组件 106 条。第 35 行确认原复核失败场景已通过，第 20、22、34、81、94–112 行覆盖放弃、首次撤权、过期、重试回滚、结束和旧存档。使用真实组件、隔离 HTTP 序列化样本及受控异步答复。
- `type.end.json` 记录 `vue-tsc --build` 退出 0。类型检查和通过的三份页面测试使用相同的组件、接口和用例输入。
- 后端输入与开工提交相同，复用下文 R1 的六组 45/45。双连接同号先登记再撤权见 [读门用例](../../../../CP6.Tests/Erp/GoodsReceiptAcceptanceReadGateTests.cs#L121)，不同编号同时应用同一决定只产生一个版本见 [双叶用例](../../../../CP6.Tests/Erp/GoodsReceiptAcceptanceAdversarialTests.cs#L57)。本轮未重建后端、运行数据库或重放浏览器，未做真实网络与数据库联动复现。

本地目标跟踪提交 `862778e5918d6be132b1d7b8fa0476b811177dd6` 已登记 WP09-13 的同叶重评批准和 WP09-14 的新周期完整决定，两项仍为 PLANNED。保留 GR-AC098、108、110 和 R10–R13、R16–R17 中依赖新决定的部分，待两卡交付后回本卡联验。末尾十一条后继不变。本次只交第一阶段返工供复核。

## R1 返工：第二人复核、写前拒绝、断线重开和单叶夹具

首轮独立复核在 `f1d0389963c757b91139434c2ce147fd112a53c6` 给出 FAIL。本轮只改复核列出的四处，没有新增迁移、权限动作或默认授权，结果待独立复核。原 AC 的开放项不变。下文与 C1 各节不一致时以本节为准。

1. **相同验收事实也在写事务内复核。** 首次读取与写入是两个事务。[写入前](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.cs#L166)先按收货单核对全部检验任务当前是否可看，再判断版本和状态，因此不可看时返回与找不到相同的 404。内容相同的分支改为调用 [HoldCommercialReadAsync](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Commercial.cs#L136)，沿用采购、到货、收货、Stock、IN、专业依据、任务头的原有先后，核对收货原件、任务和当前决定，并登记提交前复核。它不重做专业准入，也不写质量 Use。全部作废的空范围同样核对任务。等锁期间发现同编号已登记时先回滚，再走按原编号查看的读门。
2. **写入前拒绝和没有登记由服务端答复。** 应用请求因 `OWNER_SCOPE_MAPPING_UNAVAILABLE` 失败时，503 正文增加 `registration: REJECTED_BEFORE_REGISTRATION`，只表示本次请求没有写入。新增只读核对入口 `POST /api/pur/gr/v1/receipts/{id}/acceptance/resolve`，正文、`Idempotency-Key` 和 `If-Match` 与 apply 相同。它先等在途写入结束，再以新快照走原读门，返回 `REGISTERED` 和原结果，或 `NOT_REGISTERED`。当前不可读、别的租户和不存在仍是同一个 404。其他 503 不带该字段。
3. **查回后保留原单号和原结果。** 没有载入收货单时，页面显示原收货单、原请求、验收应用编号，并注明历史回执不代表当前有效量。点“查看原收货单当前状态”后由父面板按当前权限另读，再显示四项状态。历史区域不出现数量。
4. **旧夹具恢复原断言。** [RequireCandidates](../../../../CP6.Tests/Erp/IqcDecisionFixture.cs#L95) 在登记前核对整个发现列表。单叶路径总数必须为一且身份相符，分批路径必须恰好等于预期叶集合。没有改产品逻辑。

### R1 当时的页面分支（已由 R2 修订）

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
| 身份变化 | R1 当时清除旧身份的记录和历史说明。R3 改为仅撤下界面和历史，保留原号供本人恢复 | 现行口径见 R3 |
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

本轮在 `codex/wp07-07` 续接前置核查提交 `d14fd3046e5f0015e9619f2112fddf2ac1f3513b`，对照本地已核实的 `origin/main` `959771915de0ea41763aaa3f66a5eb843fab78ff`。范围取[任务定义](../../task-definitions.json#L14008)、[单卡计划](../../task-plans/WP07.md#wp07-07)、[原验收](../../assessments/20261011/catalogs/operations.json#L32944)及本轮派工。原件提供者和采购准入的九项直接依赖、含拆分的 93 项前置沿用同一基线核查。未修改台账、批准额度、依赖或席位。本阶段状态为 READY，等待独立复核。以下为本机候选，未推送、开 PR、运行 Actions、部署或接触真实库。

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
| 新编号发送前 | 持锁重读当前状态和存档。收货单及逐叶校验通过后，按 UUID 值比对可应用目标，逐字比对强标签与正文摘要。目标消失或变化时显示新状态，停止本次操作。 | 读失败、缺必需字段或错单均不写档、不发送，须刷新后再确认。 |
| 当前状态 | 收货 ID、所需版本、原强标签、逐叶 ID、有效量与单位，另核验收标签目标、摘要、应用与目标 ID、各轴枚举和数量格式。每次刷新可变化的是当前专业决定、收件、应用和库存观察，仍按本次所查原件校验。 | 缺必需字段、错对象、错单位、重复或缺叶均整份放弃。空值仅表示合同允许的待定或未知。 |
| 直接应用与原键查回 | 共用 matchesAcceptance。意图必须含当前身份、原键、目标、正文摘要、目标应用 ID 和强标签。回执逐值对应 requestKey、receiptId、heads、applicationId、tag，状态须为 COMMITTED。 | 双侧缺失也拒绝，保留 UNKNOWN。仅明确未写入时允许换键。 |
| 核对登记与结束 | 比对 requestKey、receiptId、tag、heads、registration。已登记须再核完整 result，未登记仅允许 result 为 null 或省略。结束时重新按同键、同体、同标签核对。 | 必需字段缺失、错对象、错正文、错标签、结果矛盾均保留原号。旧版缺 sent 视为已经发出，其他非法标记按损坏处理。 |
| 恢复身份与存档 | 先核当前登录代次、租户和操作员，再按收货单读取。核对本地版本、已发送标记和全部冻结字段。旧档仅迁入同一身份且无其他原号的记录。 | 缺身份或必要字段不采用，不据空值匹配，不发应用请求。 |
| 替换与清空 | 无手工数量编辑。刷新、换单、卸载、跨窗口变更、身份变化均使旧的操作资格失效。确认成功、首次明确拒绝、重试拒绝后核实未登记、本人结束前核实未登记均通过 discard 比对本地版本后清理。换身份只清界面。 | 迟到回包不改新单，损坏记录不自动重发。 |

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

[任务定义](../../task-definitions.json#L14008)和[单卡计划](../../task-plans/WP07.md#wp07-07)要求按原收货叶采用完整专业决定与范围证明。根据[原验收 GR-AC082](../../assessments/20261011/catalogs/operations.json#L33997)、[GR-AC098](../../assessments/20261011/catalogs/operations.json#L34205)和[GR-AC108](../../assessments/20261011/catalogs/operations.json#L34335)，收货 100 件、验收 90 件后，作废原区间 [20,40)，新有效范围为 [0,20) 和 [40,100)。新商业应用需要来自 IQC 的完整决定，接受 [0,20) 和 [40,90)，拒绝 [90,100)。实收和验收清单分别记 80 和 70。直接裁掉旧决定的 20 件，即使算术相同，也没有新范围的专业授权。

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

## 直接后继与原验收剩余出口（R4 按接合基线再核）

下表逐条对应 `docs/development/task-definitions.json` 中将 WP07-07 列为直接依赖的 11 张卡。只标责任边界，均未提前实施。IQC 重评签发缺口不能转交联验代为实现。

| 任务 | 定义起始行 | 后续责任 |
| --- | ---: | --- |
| WP06-05 | 12727 | 结合各来源按份额去重，形成供给快照和回流。 |
| WP07-08 | 14105 | 发票匹配、AP 释放与原结果。 |
| WP07-10 | 14258 | 退货来源、可退范围和执行授权，含 GR-AC084–085。 |
| WP07-13 | 14556 | 委外财务、义务与关闭。 |
| WP07-14 | 14632 | GR 匹配来源全集、财务输入及更正准入。 |
| WP07-15 | 14704 | 委外实际消耗、退回和成品收货来源。 |
| WP08-13 | 16046 | 追加料采购、供给回流及重新领料。 |
| WP14-04 | 34128 | 采购到货、检验、入库与供给实链联验。 |
| WP14-06 | 34528 | 财务原义务、更正和关账联验。 |
| WP14-08 | 35032 | 跨域撤权、未明、迟到及恢复联验。 |
| WP14-09 | 35454 | 旧写者切换与迁移回退演练。 |

## WP07-07y 甲段 · 重新检验后写回商业验收

本段基于 Main 5da8cbd27283cb2219099c5dee73a532a8286ef7（#1578）。原卡 WP07-07 的直接前置 WP10-64 已合入，台账由主总控另办。甲段只交更正后的商业采用，不登记整卡完成。

### 入口和不变量

- 收件、状态、当前供给和归并共用 [逐叶证明核对](../../../../CP6.Core/Services/Pur/GoodsReceiptReductionV1.cs)。整单并发标签 GRA1 仍含当前整单版、当前整单范围、决定头和前一应用。检验来源版取收货原叶，实物域取已实收的 Root 和 Operation，签发标签取该叶最近一次实际变化的版本。只改旁叶时原包和旧证明原样保留。原始质量信封、原运输号、替换关系和前驱继续按实发位核对。
- [商业参加](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.Commercial.cs) 只用于 VOID_SUCCESSOR。沿已提交的许可和实收重放连续更正，按原坐标校验有效段与排除段，逐叶对照更正原件、ChangedAt、摘要、物料映射和单位。作废不算待检，未变叶按原依据重核。空叶须有排除段，全空仍走正式作废门。普通采购准入、免检规则、预留和普通移动不变。没有新增 HTTP、动作、生产授权、迁移、表或触发器。
- [检验商业复核](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Commercial.cs) 通过原已过账 IN 复读请求和库存原件，核任务、当前观察、签发包、独立复核、专业资格、批准版、重评逐槽依据、目录、族头和绑定。按真实上一签发位越过未签发周期。原批准只证明测量可沿用，验收只取完整专业决定。签发者按 FULL_SNAPSHOT 重建双包，采购校验四分区并集等于有效段。检验分区按采购单位给出，采购单位与库存基准单位不同时，先按本叶实收的同一比例精确换成库存坐标再核对，见下文 R1。拒收不入验收清单，跨洞、漏段、错根、换绑和失效头不得形成当前事实。
- [应用](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.cs) 仍只在 GR 外层追加应用、事件、PO 快照和命令。原键回历史，同事实另号只复核原件和当前头。旧投影和当前范围或决定头不一致时不发当前验收量。逐段八转六不精确时 GR 保留，整份 PO 为 PRECISION_BLOCKED，供给 UNKNOWN。混单位两轴分别不合计。既有两种清单按各自产生的真实版本读取，保留行、交期、份额、根、原坐标和单位。商业应用不签发质量决定、不产生库存 Use、无第二次实收。

### 分入口事务和锁

1. 查询与收件各自 Serializable。先身份读围栏或写门，核范围和原件。查询回滚，收件只提交收件账和适用事件。ResolveAsync 在独立 RC 事务等写门并释放，再用新快照查原号。等锁时同号已登记也释放写锁后重过披露门。
2. 手工应用预读后开 RC，身份及 Scope 租约 → PO → 适用的 RFQ 单据与组 → PR 头、站点与份额 → 到货 → GR。直采跳过 RFQ。全任务权限复核后一次预收 Stock 地址，再取 IN 来源和请求。更正单只读原许可和实收，逐叶准备全部工程、专业和重评依据，再按 Owner、域、阶段排序持目录 36 → 政策头 40 一次 → 升序 Part 41。确认阶段只查已持采购前缀，不重新进入单叶采购取锁。普通单叶重评仍先准备、随即持锁。登记随保存点回滚。
3. 参加者不提交。终检复读主体、权限、租约、来源、观察、批准、决定、前驱、冲突和范围。更正后的新效果在最后一次等待后，用同一数据库时点复核生效窗，随后一次提交。技术政策的期限核全部非空叶。商业有效期只核本次新采用的重检结论，已并入该叶检验周期的起止时间。锁后读到的上一份已提交事实已记入同一叶、同一来源的，只要求当时采用时有效，之后到期不再核。没受影响的叶与未更正收货同口径，商业窗口只要求覆盖收货发生时点，之后到期不挡整单重新验收。专业资格仍由政策和检验的当前检查负责。40001 和 40P01 确认回滚后原键同体整笔重试，提交结果未知只按原号恢复。
4. 续办先读，GAP 补实发前驱后重读，单独 Serializable 锁 GR 领 epoch，释放后确定键进入同一应用路径。更正仍是 Serializable 身份 → PO → 到货 → GR → 受影响目录、政策、Part，重开和 VOID 同笔提交。更正先行阻断旧标签，验收先行则历史可读、当前量停用。

### 甲段各入口的权限、锁和条件

以下按实际分支叠加。每个命名模式都需 USAGE，读表或视图需 SELECT，直接调用和调用者身份的内层函数需 EXECUTE。定义者函数的内层对象和锁由定义者负责。行锁需相应列 UPDATE 或等效权限。隔离夹具的组有宽读和函数执行权，表锁按下表另配。它验证继承和撤组，不能证明生产最小权限，也没有给生产角色授权。

| 入口 | 额外条件和读写 |
| --- | --- |
| 查询状态、逐叶来源、范围、原命令、事实、两类清单、供给和回执 | Serializable 读围栏。pur-gr 的 query、inspection.read 和 wms-qc-inspection 的 query，复查 PO、实收、任务及专业原件当前可读范围。读 cp6_pur_gr_v1 的 quality_inbox、acceptance_applications、acceptance_commands，cp6_po_v1.acceptance_snapshots。查回不重做决定。ResolveAsync 先开 RC 等待并释放身份写门，另开读快照，仅回答登记情况。 |
| 质量收件、库存观察 | Serializable 身份写门，额外核 pur-gr 的 ingest.quality 或 ingest.physical。读取实际签发包，或核库存原件和结果。对 quality_inbox 需 INSERT，首次真实质量位另对 acceptance_outbox 需 INSERT。两种收件均不推进验收，不需 wms-stock 的 source.resume。 |
| 手工应用及续办 | 预读后 RC 身份与范围写门，另核 pur-gr 的 acceptance.apply。命中旧号回读门。同事实另号重核来源和任务头。新应用对 acceptance_applications、acceptance_outbox、cp6_po_v1.acceptance_snapshots 需 INSERT，新命令对 acceptance_commands 需 INSERT。续办补真实前驱另走质量收件，单独领租约需锁 GR，对 acceptance_claims 需 SELECT 和 INSERT，应用终检复读租约。全空无 IQC 新决定。 |
| 身份、部门和范围 | public 的 Sys_Tenants、Sys_Users、Sys_Roles、Sys_UserRole、Sys_Dept、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleFieldPerm、Sys_RoleDataScope 和 cp6_authentication_v1.identity_admission_revisions，部门范围另读 cp6_operations_owner_v1.department_mappings。读门对 cp6_platform_admin_guard_v1.root 取 FOR SHARE。写门调用 cp6_authentication_v1.acquire() 及内层 cp6_platform_admin_guard_v1.acquire()，读并 UPDATE root.revision。cp6_scope_authorization_v1.writers_ready() 核 pg_trigger，读 environment、fences，写租约锁 fences FOR UPDATE。 |
| PO、到货和收货 | pur-po 的 query、source.read、commercial.read 及 Source、Commercial、Result 字段。cp6_po_v1 的 orders、revisions、events、site_access、evidence、evidence_readers、rates、tax_uses，cp6_pur_gr_v1 的 arrivals、receipts、facts，按需 slices。committed_facts(uuid,uuid,pg_snapshot) 内读 facts，committed_tuple(xid) 核提交。写准入先锁订单，再按下行锁来源，hold_arrival、hold_receipt 由定义者分别锁 arrivals、receipts FOR UPDATE。 |
| 按采购来源 | RFQ 另锁单据和组，读 cp6_rfq_v1 的 rfqs、records、states、edits、links、site_access、source_versions、source_readers。PR 读 cp6_main_owner_v1 的 pr_heads、pr_shares、pr_claims、pr_revisions、pr_lines、pr_assignments、pr_slots、pr_roots。pr_hold_receipt_head、pr_receipt_site_for、pr_hold_receipt_grant、pr_access_for 按调用链核 committed_tuple，定义者对 pr_heads、pr_access、pr_shares 取 FOR SHARE。供应商、产品、税码、汇率、单位按原 PO 来源合同复查，币种及未启用工程围栏的单位表需 SHARE，供应商需行锁，税码回执可能再入两层 acquire。 |
| 库存地址和原件 | 预收 public.T_Stock 的 SHARE ROW EXCLUSIVE 需 UPDATE。cp6_stock_posting_v1 的 action_results、aliases、claim_spends、command_keys、control_ranges、executions、legs、line_effects、outbox、pool_writes、resolved_ranges、results、root_identities、root_legs、source_uses 均取 ROW EXCLUSIVE，隔离组用 INSERT 满足。咨询锁和表锁不产生库存写入。核 pg_database、pg_locks、pg_trigger、pg_proc、pg_class、pg_attribute、pg_index、pg_namespace，按绑定需 cp6_rma_formal_v1、cp6_stock_move_v1、cp6_stock_ordinary_authority_v1、cp6_storage_core、cp6_warehouse_draft_v1、cp6_stock_creation_writer_v2 的 USAGE。读历史池及原库位需 wms-stock 的 query，public 的 T_Stock、T_Warehouse、T_Location、T_StockTransaction，非管理员另读 T_WmsRoleScope。成功原流水另读 cp6_stock_return_v1.movement_sequences，容量变化按组或逐库位读 cp6_capacity_v1.operations。 |
| 已过账 IN | wms-inbound-receipt 的 query。cp6_inbound_receipt_v1 的 requests、facts、source_roots、source_ranges。预收需 source_roots INSERT，hold_source、hold_request 由定义者对 source_roots、requests 取 FOR UPDATE。按实收号读 public 的 T_InboundReceipt、T_InboundOrder、T_WorkOrder，本人或非管理员另读 T_InboundReceiptDetail。范围 2–4 按来源读 cp6_rma_formal_v1.inbound_receipt_sources、cp6_order_owner_v1.department_mappings、public 的 Sys_Dept、T_Order、T_OutboundOrder，非管理员另读 T_OutboundOrderDetail。 |
| 工程、质量和检验 | mes-quality-inspection 的 query。工程按绑定调用 cp6_engineering_baseline_v1.hold_source(text)，定义者对保护表取 SHARE NOWAIT，旧结构探测 public.__EFMigrationsHistory。专业原件包括技术、方法、资格、观察、独立复核和复用规则。cp6_quality_policy_v1 的 revisions、source_originals、family_cuts，按引用读 inspection_sources、inspection_adoptions、task_contexts、effect_uses。目录 36、政策头 40、Part 41 取事务咨询锁。cp6_wms_iqc_v1 的 tasks、observation_events、dispositions、deliveries，后继读 reassessments，按结果读 impacts、effect_uses 及 cp6_main_owner_v1.operations。无 IQC 签发、批准或 Use 写入。 |

共用来源和条件表见 [WP09-14](../WP09-14/DELIVERY.md) 的权限表和 [WP10-64](../WP10-64/DELIVERY.md) 的逐表、函数和锁。真实部署角色、未启用的商业和专业适配器私有表及生产联验仍须按实际来源验证。

### 隔离验证和复用

证据根为 `D:/CP6-test-artifacts/WP07-07/z1-20261229T100503Z/`。每步经 heavy-guard，十项目离线锁定 Release /m:2。测试用 run-cp6-tests.py、--no-build、--configuration Release、--jobs 1、--timeout-seconds 900，隔离 PostgreSQL 18，端口 55952–55999。steps.txt 和 lock-times.txt 记录执行，cases.txt 列全名。按组查 summary.json、results/p*.trx 和 logs/p*.test.log。verified.json 逐项保留通过和失败。以下按唯一方法统计，保留三条历史失败，最终 16 项均有通过结果，无跳过。

| 组 | 实测结果 |
| --- | --- |
| build-red、build-red2 | 首次因清单计量函数原为另一用例局部函数而编译失败。新增测试专用计量后 0 错误、240 条警告。 |
| red、red-split | 基线各运行 1 项，各失败 1 项。后者已签发的 D 叶被误记 PENDING_SCOPE，前者表明原来源版本写成 2 未被匹配函数拒绝。 |
| build-green、build-green2 | 初次修改的内部检查记录与普通移动共用构造方式不兼容。保留原位置参数，商业附加字段可选。重编 0 错误、317 条警告。无修改普通移动调用方。 |
| main | 2 项中 P80 通过，split 已通过首次 D 更正、替换和回滚检查，第二次更正后 C 只有 30 件，原夹具下限 40，专业重评返回 NO_RULE。 |
| guard、chain | 各 2/2。普通成员、撤组、竞争和终检，未签发中断与跨任务补位，八位数量和精度阻断。 |
| build-tests、split | 测试修正重编 1 次，0 错误、240 条警告。仅分叶用例用下限 30 走真实审批，另核错根、标签与换绑。单跑 split 1/1。 |
| base1、base2、http | 2/2、3/3、1/1。商业先行、双叶、补链与撤回、第二读者、隔离租户、库存先行 HTTP 及原号查回。 |
| iqc、stock | 各 2/2。WP09-14 的 P80 和旁叶作废，WP10-64 的 P80 和只改 D。库存回归不能替代丙段的跨轴联验。 |

build-green2 与 build-tests 的 CP6.Core.dll、CP6.WebApi.dll 摘要分别相同。两次之间只改测试，首版新增用例保存为 red-green2-test.cs.txt，摘要见 red-test.sha256。共用建样函数增加可选政策下限，其他调用继续使用 40。main 的 P80、guard 和 chain 共五个成功项据此复用，未重跑。同一测试程序集没有重复成功项。

**模拟和未覆盖**。隔离夹具按合同提供到货、作废证据、专业人员资格、技术来源、检测程序及复用规则等外部输入。重评清单、独立批准、激活、采测与复核、真实专业签发、双包、收件、商业应用、清单、PO 和恢复均走产品路径。撤权、故障、时钟前移、确认丢失及入站错体为受控探针，错根和错标签只改比对入参。不涉及生产凭据、真实库或生产最小角色。混单位不合计由 GoodsReceiptAcceptanceV1.Read.cs:72–76 的两处独立条件静查，未新建跨单位整单。没有全量回归、前端、迁移、生产装配、外部 SUP 消费或发布验证。未覆盖项不得当作整卡通过。

### 原验收、后续出口与采用边界

| 原项 | 本段证据与保留出口 |
| --- | --- |
| 正例，GR-AC053、058、082、097–099，R10–13、16–17 | 已有实收 100、初验 90。真实更正排除 [20,40)，重评后验收 [0,20) 和 [40,90)，拒收 [90,100)。实收清单 80、验收清单 70、PO 70，原号和旧清单仍为 90。专业决定和商业应用成立时库存仍为 PENDING，Use 为 0。商业供给可读，未将此作为 MATCH 许可。 |
| 反例一，054–057、060、099、102、104、106–107 | 同号、别名与同事实另号去重。后版先到只补真实位置，未签发中间周期不占位。旧决定迟到、重贴异体、撤回、缺叶、错根、换绑、更正先提交和窗口过期均不发错误当前量。40/60 两批先改 D，再改 C，PO 88→78，D 沿用原证明。重叠、漏段、跨洞和八转六精度沿原分区及投影用例。首个 DELTA 不能签发由专业方负责，采购只采重建后的完整实发包。 |
| 反例二，066、068、102、110 部分 | 撤权、原键核对、同号等锁、前后两种提交次序、40001、40P01 和提交应答丢失。验收先提交只保留历史，更正先提交拒绝旧标签。后继周期的人工与自动续办争用、组合故障和完整 110 仍留乙段。 |
| 乙段 | 108 按真实检验包先于更正通知处理，另用隔离可见性延迟验证持久等待和同槽唤醒。补启动和周期扫描、并发续办、租约及丢确认组合。不伪造早于更正落库的检验签发。 |
| 丙段 | 059、064、083、103、R18 等留库存先行与商业双向、限制和可用量同切点、页面及逐行交接。收货方提供只读依据，匹配和退货准入分别由 WP07-14、WP07-10 负责。其他原 AC 及修订按本文历史表保留。 |

下表是本段按 task-definitions.json 重新提取的全部直接后继。原定义行号以本基线为准。没有提前放行。

| 任务 | 定义行 | 剩余出口 |
| --- | ---: | --- |
| WP06-05 | 13326 | 按份额汇总供给、去重和回流。 |
| WP07-08 | 14713 | 发票匹配、AP 释放和原结果。 |
| WP07-10 | 14866 | 退货来源、冻结、可退范围和执行。 |
| WP07-13 | 15164 | 委外财务、义务与关闭。 |
| WP07-14 | 15240 | 逐行交接后的匹配来源、财务输入和更正准入。 |
| WP07-15 | 15312 | 委外实耗、退回和成品收货。 |
| WP08-13 | 16654 | 追加料采购、供给和重新领料。 |
| WP14-04 | 35797 | 采购实链联验。 |
| WP14-06 | 36215 | 财务义务、更正和关账联验。 |
| WP14-08 | 36736 | 跨域撤权、迟到和未明恢复。 |
| WP14-09 | 37175 | 旧写者切换和迁移回退演练。 |

## WP07-07y 乙段，收货验收自动续办

### 运行条件与持久等待

[后台任务](../../../../CP6.Core/Services/Pur/GoodsReceiptResumeWorkerV1.cs) 由收货服务注册。部署配置 `GoodsReceiptResume.Enabled` 默认关闭。`Targets` 每项必须有 `TenantId`、`EnvironmentId`、`Legal`、`SubjectId`。法人使用 PO 的原值，三个标识均不得为空。部署方提供已有服务主体及其当前业务权限。配置中没有账号口令或默认代办人。修改配置后重启服务。外部采购及专业原件适配器必须能在该作用域内证明当前读权和准入，不能证明时不产生验收。

1. 启动扫描一次，之后每 30 秒扫描。每项配置独立按收货编号向后取最多 16 张，末页后回到起点。只看本租户、部署环境、已授权法人站点的真实订单和已提交的 QUALITY_RECEIVED、SCOPE_CHANGED 事件。编号仅用于分页，业务先后以范围、专业前驱和当前头为准。
2. 收件和更正成功返回后在进程内投递收货编号，指定单据的唤醒不移动周期游标。提示队列最多 128 条。重启、提示溢出、别的进程提交或提交后丢应答时，由原事务内的事件和扫描补办。扫描不消费或删除事件。单项配置和单据分别退避，首次 15 秒，逐次加倍至 300 秒，最多保留 4096 个退避项。实际重试要等后续触发。游标和退避重启后重建。
3. 已验真的信封在实收暂不可见或范围未对齐时以 PENDING_SCOPE 保存在 quality_inbox 原槽，缺真实前驱时为 GAP。重新披露的实收、范围和链决定当前状态。历史收件回执不改写，当前结果查 IngressAsync。缺少可信签发原件或披露权仍拒绝。过时决定迟到只留历史，同槽重贴不同载荷记冲突。
4. [续办入口](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.Resume.cs) 按原流、纪元和实际签发位补包。领取递增代次后用原收货编号、范围标签和决定头生成固定请求号。已发出提交但应答丢失时先用该号、原标签和原正文核对登记，未查实不声称成功。手工应用、手工续办和后台续办共用 Apply，保留原手工入口。

### 锁与提交

- 扫描、查原件或读状态用 Serializable 身份共享围栏及当前范围快照。每次扫描释放读事务后再逐单建独立作用域。补前驱先读历史，再走原收件事务，Serializable 身份写门下只提交收件和事件。领租约是另一笔 Serializable 事务，身份门、范围和整单披露后锁 GR，追加五分钟租约并释放。旧代次及过期租约不能产生新效果。
- 应用预读后开 RC，身份及范围租约 → PO → 适用 RFQ 单据与组 → 适用 PR 头、站点和份额 → 到货 → GR → 全任务读权 → Stock 地址 → IN 来源和请求 → 工程和专业依据 → 目录 36 → 政策头 40 → Part 41。初验租约后参加各路径，终检主体、来源、前驱、范围、入站、时窗及租约，再由 GR 一次提交应用、事件、PO 快照和命令。已登记的同号按读门查回，不重复应用。
- 更正沿用 Serializable 身份 → PO → 到货 → GR → 受影响目录、政策和 Part，同笔重开、写 VOID 和 SCOPE_CHANGED。提示在事务退出后发布。不持有检验锁回取采购锁，不在锁内调用外部服务。40001 和 40P01 仍整笔重试，租约代次唯一键竞争也重开快照。

### 仅供后台续办服务主体的权限清单

每个列出的模式需 USAGE，表和视图需 SELECT，直接函数及调用者权限函数的内层调用需 EXECUTE。定义者函数内的锁及访问由定义者承担。行锁还需相应表至少一列 UPDATE。下列条件按实际来源叠加，不新增授权。

| 环节 | 业务条件、对象及锁 |
| --- | --- |
| 主体与业务动作 | [独立作用域](../../../../CP6.Core/Services/Pur/GrResumeIdentityV1.cs) 绑定当前连接上下文和配置主体，不创建 HTTP 会话。沿用 ReadTrustedSubjectAsync 及当前角色、字段、部门、菜单和动作判定。pur-gr 需 query、inspection.read、ingest.quality、acceptance.apply。wms-qc-inspection、wms-inbound-receipt、wms-stock、mes-quality-inspection 按路径需 query 和当前对象范围。pur-po 需 query、source.read、commercial.read 和 Source、Commercial、Result 读权。按来源另核 RFQ、PR 和主数据。无需库存 source.resume 或签发、批准权限。 |
| 身份、菜单、部门、范围 | public 的 Sys_Tenants、Sys_Users、Sys_Roles、Sys_UserRole、Sys_Dept、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleFieldPerm、Sys_RoleDataScope，cp6_authentication_v1.identity_admission_revisions，按部门范围另读 cp6_operations_owner_v1.department_mappings。读围栏对 cp6_platform_admin_guard_v1.root 取 FOR SHARE。写门调用 cp6_authentication_v1.acquire() 和内层 cp6_platform_admin_guard_v1.acquire()，读并 UPDATE root.revision。cp6_scope_authorization_v1.writers_ready() 核 pg_trigger，读 environment、fences，写租约取 fences FOR UPDATE。 |
| 候选、收件、租约、应用及查回 | cp6_pur_gr_v1 的 arrivals、receipts、facts、按需 slices，quality_inbox、acceptance_outbox、acceptance_claims、acceptance_applications、acceptance_commands，cp6_po_v1.acceptance_snapshots。后六张表需按写入路径 INSERT。committed_facts 内读 facts 并以 pg_current_xact_id_if_assigned、pg_visible_in_snapshot 排除自身和切点外写入。committed_tuple 调 pg_xact_status。hold_arrival 和 hold_receipt 由定义者取 FOR UPDATE。 |
| PO 和来源 | cp6_po_v1 的 orders、revisions、events、site_access、evidence、evidence_readers、rates、tax_uses。订单根取事务咨询锁。RFQ 加单据和组锁，读 cp6_rfq_v1 的 rfqs、records、states、edits、links、site_access、source_versions、source_readers。PR 读 cp6_main_owner_v1 的 pr_heads、pr_shares、pr_claims、pr_revisions、pr_lines、pr_assignments、pr_slots、pr_roots。pr_hold_receipt_head、pr_receipt_site_for、pr_hold_receipt_grant、pr_access_for 按链核 committed_tuple，定义者对 pr_heads、pr_access、pr_shares 取 FOR SHARE。供应商、产品、税码、汇率、单位沿原来源，供应商需行锁，币种及未启用工程围栏的单位需 SHARE，税码回执可能重入两层 acquire。 |
| 历史池和地址预取 | public 的 T_Stock、T_Location、T_Warehouse、T_StockTransaction，非管理员加 T_WmsRoleScope。T_Stock 取 SHARE ROW EXCLUSIVE，需 UPDATE。cp6_stock_posting_v1 的 action_results、aliases、claim_spends、command_keys、control_ranges、executions、legs、line_effects、outbox、pool_writes、resolved_ranges、results、root_identities、root_legs、source_uses 取 ROW EXCLUSIVE，需对应表锁权限。按原流水读 cp6_stock_return_v1.movement_sequences 和 cp6_capacity_v1.operations。核 pg_catalog 的 pg_database、pg_locks、pg_trigger、pg_proc、pg_class、pg_attribute、pg_index、pg_namespace，按绑定另需 cp6_rma_formal_v1、cp6_stock_move_v1、cp6_stock_ordinary_authority_v1、cp6_storage_core、cp6_warehouse_draft_v1、cp6_stock_creation_writer_v2 的 USAGE。 |
| 已过账入库 | cp6_inbound_receipt_v1 的 requests、facts、source_roots、source_ranges。source_roots 预取需 INSERT。hold_source、hold_request 由定义者对 source_roots、requests 取 FOR UPDATE。public 的 T_InboundReceipt、T_InboundOrder、T_WorkOrder，按范围加 T_InboundReceiptDetail、T_Order、T_OutboundOrder、T_OutboundOrderDetail、Sys_Dept，cp6_rma_formal_v1.inbound_receipt_sources、cp6_order_owner_v1.department_mappings。 |
| 检验、工程与质量 | cp6_wms_iqc_v1 的 tasks、observation_events、dispositions、deliveries、reassessments，按结果读 impacts、effect_uses、cp6_main_owner_v1.operations。cp6_quality_policy_v1 的 revisions、source_originals、family_cuts、inspection_sources、inspection_adoptions、task_contexts、effect_uses。按绑定执行 cp6_engineering_baseline_v1.hold_source(text)，定义者取 SHARE NOWAIT，旧结构读 public.__EFMigrationsHistory。技术、方法、资格、独立复核、观察、复用规则及目录和头按甲段原件复核。条件依赖另见 [WP09-14](../WP09-14/DELIVERY.md) 和 [WP10-64](../WP10-64/DELIVERY.md)。 |

### PostgreSQL 隔离验收

[乙段用例](../../../../CP6.Tests/Erp/GoodsReceiptAcceptanceWorkerPostgreSqlTests.cs) 运行收货注册的真实后台服务。启动、周期和唤醒走 StartAsync 和 ExecuteAsync。精确编排多连接争用时也直接调用相同的 ScanAsync 批次入口。手工调用单列，不计作自动运行。每组使用 Release、单作业、900 秒上限。证据目录为 `D:/CP6-test-artifacts/WP07-07/z2-20261229T153142Z/`，筛选和退出状态见 steps.txt，各组保留 summary.json 和 results/p001.trx。

| 范围 | 实测与判定 |
| --- | --- |
| 基线 red | 两条新增用例均失败。后台注册为空，续办提交后丢应答报 GR_OUTCOME_UNKNOWN。租约到期回滚和隔离的范围等待在基线已成立。 |
| 108 通知先后 | auto 3/3。先真实提交更正，随后重评和签发。收件在处理更正提示前完成。启动后处理队列中的原更正提示，原槽从等待到 APPLIED，PO 验收 70。旧范围晚到只查历史，换消息号将旧正文贴到新位置记 CONFLICT。 |
| 108 可见性及补链 | 只在隔离连接的查询中暂时隐藏已提交 VOID 或 RECEIVED，原信封和持久槽不变。启动扫描未越过缺来源门。恢复可见性后用可控时钟推进一次 30 秒周期，按真实签发号修复 GAP，原决定为 SUPERSEDED。未伪造早于更正落库的检验原件。 |
| 身份负例 | auto 中未配主体、空主体、不存在主体、跨租户、错环境、错法人、菜单停用和任务范围撤销均未增加收件、租约、应用、命令或 PO 投影。 |
| 110 和 102 | races 3/3。两次后台扫描、手工续办和手工应用以不同连接交错，人工先提交且丢应答，原号可查，只生成一份应用和一份 PO 投影。启动先提交也按原号恢复。更正在领租约后先推进时，旧代次和旧标签无新效果。扫描首项注入不存在的候选号，后项仍成功，重复触发跳过退避项。 |
| 租约与原号 | lease 3/3。仅对第二次租约查询前移数据库时钟，已暂存应用及 PO 全退。新领取后实际提交，隔离拦截器抛出丢应答，按原号和原体查回，未重复登记。甲段 P80 和未签发中间周期一并通过。 |
| 甲段回归 | z1 3/3。普通组成员从取锁前到应用、核对和查询，撤组后失权。另验逐叶保留、回滚、两种提交次序及范围终检。此组使用甲段普通角色夹具，未证明生产最小授权。 |
| 前驱提交唤醒及反向争用 | order 1/1。更正已发起，手工续办补入真实前驱，手工应用完成预读，后台由前驱收件唤醒并先提交。两份租约、一份应用、一份采购投影、两个可查命令。更正随后推进到范围 3，范围 2 的应用只可查历史。所有等待点均在新事务取锁前。 |
| 直接影响的旧例 | base 3/3。原范围 GAP 补链、撤回、异体和撤权，跨租户及空任务范围的同体响应，HTTP 原号恢复、隐藏子键、保存点和双连接提交切点。 |

六组最终结果共 16 条不同用例，乙段 8 条、甲段 5 条、首期 3 条，失败和跳过均为 0。两条红态已分别在 auto 和 lease 转绿。十项目 Release 构建 build-red、build-green、build-order 分别为 318、317、240 个警告，均为 0 错误。最后一次只补充测试和夹具，Core 与 WebApi 程序集摘要前后一致，已绿用例复用原结果。核对记录见 verified-counts.json、green-assemblies.json 和 order-assemblies.json。

**验收边界**　上述介入点只控制连接先后、读取可见性、时钟、异常和候选编号。到货、作废依据、专业资格、技术资料和复用规则使用甲段隔离夹具。实收、重评、批准、签发、收件、应用、PO 和原号恢复使用产品逻辑。服务主体取隔离库当前获权用户，测试直接向独立作用域装配专业来源，未使用生产配置或凭据。启动补办以新建后台实例读取已有库记录验证，双实例用同库独立作用域验证，未做真实宿主断电、多机部署、生产最小授权或大规模积压压测。

**剩余出口**　乙段覆盖 108、110 和 102 的范围再推进及租约保护。通知乱序与隔离可见性延迟分别取证。没有总体验收、发版或远端采用结论。上方 11 条后继与当前任务定义的直接反向依赖一致，边界未变。059、064、083、103、R18 等库存双序、页面、同切点可用量、供给和逐行交接留丙段。其余原验收及修订继续按历史表保留。

## WP07-07y 甲乙段返工第一轮，批次到期与不同单位

依据甲段独立复核的必改项和主总控派工，只改商业应用的终检时窗和单位换算。没有新增迁移、表、权限、HTTP 入口或签发字段，锁次序不变。

### 规则

- **没变的批次过期不再挡整单**。[终检](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.cs)的商业有效期只核本次新采用或来源有变化的重检结论，取该叶检验周期的起止时间。结论已写进上一份已提交事实、来源逐字段相同的，不再核是否到期。没受影响的叶只要求商业窗口覆盖收货发生时点。技术政策期限仍核全部非空叶。重检结论还没入账就过期，返回 IQC_CYCLE_EXPIRED，不留命令、应用或订单投影。
- **采购单位和库存基准单位可以不同**。检验分区按采购单位，收货范围、有效量、清单和验收事实按库存基准单位，订单投影按采购单位。[归约](../../../../CP6.Core/Services/Pur/GoodsReceiptReductionV1.cs)先把检验分区按本叶实收的同一比例换成库存坐标，再核并集。[订单投影](../../../../CP6.Core/Services/Pur/PurchaseOrderAcceptanceV1.cs)用同一个换算函数换回。单位相同时分区原样使用，旧事实和摘要不变。
- **除不尽就拦住，不舍入**。检验边界在库存单位八位内表示不了时，返回 422 UNIT_NOT_EXACT，不写任何结果。库存坐标换回订单六位不精确时，沿用 PRECISION_BLOCKED。计件的整数边界按检验单位核，一箱折 2.5 公斤这类小数库存量可以采用。
- 更正范围仍须对应整数个采购单位才能重检。只作废半箱时，重评返回 UNIT_NOT_EXACT，当前供给为 UNKNOWN，旧结果可查。这是原有检验规则，本轮未放宽。

### 已知限制

- **同一张收货单一批作废后，另一批若还没做完首次检验，就不能继续采测和签发**。普通检验准入见到任何作废都会拒绝，整单因此暂时凑不齐决定。按丙段 R1 派工由 WP09-15 承接。
- **不同单位的库存质量应用未打通**。[库存分区](../../../../CP6.Core/Services/Wms/StockKernel/StockIqcStoreV1.cs)仍拿采购单位的检验范围直接比库存基准坐标，不核单位。以下均为静态核对，未实跑，商业验收不受影响。库存数字大于采购数字时（10 箱等于 100 件，按件存）会拒绝，库存状态停在待处理，可用量为空。库存数字小于采购数字时（100 件等于 10 箱，按箱存）不会拒绝，会按错的位置应用：检验 0–90 件合格、90–100 件拒收，库存 10 箱却全部落进合格段，拒收的 1 箱没被挡住。生产尚未接入其余库存限制来源，可用量仍为空，所以现在还不会放行。主总控定在丙段优先处理，换算接通前先按单位不同拦住，本轮未改。

### 验证

证据根为 `D:/CP6-test-artifacts/WP07-07/r1z-20261229T172955Z/`。每步经 heavy-guard，十项目 Release /m:2，随后 --no-build、--jobs 1、单组 900 秒，隔离 PostgreSQL 18，端口 55952–55999。

| 组 | 结果 |
| --- | --- |
| build-red、red | 构建 0 错误、317 警告。旧产品代码上两条新用例均失败，分别为 IQC_CYCLE_EXPIRED 和首次验收即返回的 GR_QUALITY_SCOPE_MISMATCH。 |
| build-green | 构建 0 错误、317 警告。之后没有再改产品或测试。 |
| green | 4/4。C 商业窗口早已过期、D 在自己的有效期内作废重检，应用后 C 保留 39，D 为 49，PO 88。先把时钟推过 D 的期限，应用被拒且命令数为 0。收 10 箱等于 100 件，首次验收 90 件、PO 9 箱，作废 20 件重检后 70 件、PO 7 箱，实收清单 80，验收清单 70，旧清单仍为 90。再作废半箱时重检被拦住。另两条为纯换算与原精度反例，其中换算反例和产品方法同批加入，没有单独红态。 |
| z1 | 5/5。甲段 Wp0707_Z1_ 全组。 |
| base | 4/4。Wp0707_split_40_60、commercial_first，乙段的 committed_scope_wakes 和 scope_wait_expiry。 |

到货、作废依据、商业有效期、专业资格、换算比例和时钟前移由隔离夹具按合同提供。实收、签发、重评、收件、应用、清单、PO 和续办走产品路径。未跑全量，未接真实单位来源、生产角色或页面。

### 补充，已入账批次到期（R1-Z2）

期限逐处核对。商业采用只有应用终检一处核检验周期，读取、手工续办和自动续办都进入同一应用。HoldCommercialAsync 中的 VerifyCycle 核任务、批准和目录是否仍为当前，不核期限。重检激活、采测、签发和库存应用各自的期限检查未改。

证据根为 `D:/CP6-test-artifacts/WP07-07/r1z2-20261229T182202Z/`，标签 WP0707-R1Z2-步骤，其余条件同上。

| 组 | 结果 |
| --- | --- |
| build-red、red | 0 错误。旧代码上新用例失败：C 重检入账后到期，D 更正重检后由续办采用时报 IQC_CYCLE_EXPIRED。同一用例前半的反例在旧代码上已成立。 |
| build-green、green | 0 错误。3/3。C 未入账就到期被拒，命令 0 条。C 入账 29 后到期，D 作废并重检，续办后 C 来源和数量不变，D 49，合计 78，实收清单 80，两次应用两条命令。R1Z 两条数据库用例一并重跑通过。 |
| z1 | 5/5。甲段 Wp0707_Z1_ 全组。 |

## WP07-07w 丙段，库存坐标与按行交接

本段接续 #1581，保留上文当时的结果和限制。任务定义中 WP07-07 的 12 个直接前置在派工基线均为 DONE。交付范围只到本地候选，远端采用、台账和跨卡放行由主总控核定。

### 读写边界和数量

- [采购原叶](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.StockScope.cs)核对已提交的收货、许可、实收核对单、叶、操作、来源、原根和两种单位。[换算](../../../../CP6.Core/Services/Wms/StockKernel/StockIqcScaleV1.cs)始终使用原采购上界和原实收量。更正只排除原坐标上的区间。商业验收与[库存质量应用](../../../../CP6.Core/Services/Wms/StockKernel/StockIqcStoreV1.cs)的检验分区边界必须精确到八位，除不尽报 UNIT_NOT_EXACT。PO 六位限制沿用 PRECISION_BLOCKED。
- 丙段 R2 保留库存切片的精确实物坐标、库位、质量和应用编号。出库或移库可切开整箱。在库、非在库及各自的 HOLD 先按实物汇总，再按原比例换算为任务单位。八位内可精确表示的数量沿用原值和格式，否则该项明确写 null，不舍入，不影响应用。总量与 HOLD 分别判断。10 箱共 120 件，消耗 10 件后，在库 110 件、非在库 10 件的箱数均留空。没有保留量时两项 HOLD 仍是 0.00000000。只移库未出库时在库合计仍为 10.00000000 箱。
- [库存应用面板](../../../../cp6.web/src/views/wms/IqcStockApplication.vue)在直接响应和原号查回时[共用核对](../../../../cp6.web/src/views/wms/iqcStockReceipt.ts)。有应用编号且含非在库段时，不能精确表示的说明量显示“不能换算成整箱”。未应用时的空值不显示此提示。可用量依旧按实际库存和限制核算。

| 回执比较项 | 缺字段处理 |
| --- | --- |
| 任务、叶、库存根、消息、决定及其引用、序号、摘要、状态和实物变动 | 逐项核对。单侧缺失、双方同缺或无效均不采用。 |
| 应用编号、在库量、非在库量、在库和非在库保留量 | 键必须存在。未应用时均为 null。已应用时编号必须匹配，数量与保留量各自成对核对，显式 null 与缺失、空串、非法数字分开处理。核对失败保留未明请求供原号查回。 |

- [普通使用](../../../../CP6.Core/Services/Wms/StockKernel/StockIqcUseV1.cs)的预留、分配、拣配、发运、消耗及[普通移动](../../../../CP6.Core/Services/Wms/StockKernel/StockMoveQualityUseV1.cs)按实际库存区间记账。丙段 R1 对异单位、按件检验的合格货，把每段触及的检验单位用整数商和余数向外取整，同一命令内求并集。合格段和未结义务逐箱核，碰到一箱未合格就整笔拒绝。库存坐标另核实物覆盖、占用和限制。用途按原消息及命令分别登记，撤回可定位同一箱内的多笔用途。原结果按实际库存腿重新计算同一区间。质量应用、同单位以及非计件的精确换算保持不变。多周期的普通移动与使用仍由 WP10-65、WP10-66 承接新准入。
- [页面读门](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.Read.cs)和供给读取都在外层 Serializable 事务内。按任务及 STOCK 原消息，经 [ReadWithin](../../../../CP6.Core/Services/Wms/StockIqcApplicationV1.cs) 共用库存授权、历史池、已提交入站、实发链、执行、出站及使用证明。RECEIVED、GAP、PENDING_SOURCE 均无应用编号，不能写成已应用观察。读门不补链、不领租、不获取 source.resume。可用量另按 RESERVE、PRODUCTION 核实同一快照的在库、占用、质量、召回、盘点、技术和库位。作废仍在库部分独立拦截。没有限制提供者、缺证、混根、多池或范围未齐时不返回可用数字。生产未配置的限制源继续未知。
- [逐行交接](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.Handoff.cs)使用 GET /api/pur/gr/v1/receipts/{id}/lines/{lineId}/handoff-basis。lineId 为收货叶编号。可指定 scopeVersion 与 basisRevision，不指定时取当前。同快照按普通验收与 PO 商业读权核单及子键，范围、逐叶证明、分区、应用和订单投影必须一致。不可见与不存在同为 404，未形成当前完整依据或版本不符为 409 GR_ACCEPTANCE_SCOPE_CONFLICT。原币及原商业摘要取自已发布 PO 版本。返回原份额、换算引用、实收切片、已接受区间和专业依据。估价政策和金额无独立原件时为 PENDING，分量留空。createsMatchOrReturnPermission 固定为 false，无可开票或可退余额。
- [验收页](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.vue)分列专业、收货验收、库存应用和当前可用。未知库存代码只显示提示，不显示未经证实的数量。换算受阻时不发新申请。商业先收到决定时，服务端仅在受阻叶返回 conversionError。库存先收到时按该叶库存状态提示。页面列出批次编号，提示撤回后按能除尽的边界重新判定，或作废该批。发新号、重试、查询、核对、结束、刷新、换单、换人和存储事件继续使用上文原编号表。没有新草稿或第二个发号入口。必需字段缺失、两边同缺及不符都不能认作匹配。
- [扫描](../../../../CP6.Core/Services/Pur/GoodsReceiptAcceptanceV1.Resume.cs)按已提交最新应用比较更正范围版和逐叶签发序号。旧事件不再使已办完的单反复入选。新增一次前滚迁移 20270110100000_GoodsReceiptResumeIndexV1。原主键按租户、事件类型和事件号查重，缺收货单检索列。部分索引按租户、收货单、类型和事件号覆盖两个触发类型。只登记迁移名，不增表、触发器、函数或授权。
- [后台](../../../../CP6.Core/Services/Pur/GoodsReceiptResumeWorkerV1.cs)对不精确分区在领租前返回稳定状态。实例按已提交触发事件数等待新输入，重启或缓存淘汰后重新只读判断。暂时失败从 15 秒开始倍增，至多一小时。同实例同输入同请求失败时沿用原租约，真实代次、主体和时限由数据库复核。缓存租约过期时，回滚后在同一次扫描内按原编号补领一次。收货根锁下若发现其他续办者已领取新代次，不抢回。未知提交仍仅查原号。日志仅给收货单号、分类和间隔，不输出异常正文、人员、租户、法人或信封。

### 入口、锁和权限

以下各行按入口组合，命名模式均需 USAGE，读对象需 SELECT，调用者执行的函数及内层函数需 EXECUTE。定义者函数在定义者权限下访问表，行锁需相应列的 UPDATE。普通组隔离夹具以较宽的读和执行权覆盖各来源，不能据此认定已验证生产最小权限。

HTTP 请求在认证前经 [恢复准入](../../../../CP6.WebApi/Middleware/PrivacyRestoreAdmissionMiddlewareV1.cs)。普通库需 pg_catalog 的 USAGE、pg_database 的 SELECT、current_database() 和 shobj_description(oid,text) 的 EXECUTE。恢复标记有效时另由候选连接读 cp6_privacy_disposition_v1.restore_admission，两端核库身份并执行 inet_server_addr()、inet_server_port()。独立控制源执行下表身份锁，读环境、restore_epoch 和 restore_outcomes，持锁至响应完成。恢复专用权限不授予普通业务角色，准入失败返回 503 且不缓存。详见[恢复分支](../../../../CP6.Core/Services/Platform/PrivacyRestoreAdmissionV1.cs)。本次均为采购和库存路径，不经 Space 审计或空间任务。后台扫描沿用独立服务身份。

| 路径 | 判定、对象与取锁 |
| --- | --- |
| 全部入口 | public.Sys_Tenants、Sys_Users、Sys_Roles、Sys_UserRole、Sys_Dept、Sys_Menus、Sys_MenuAction、Sys_RoleMenus、Sys_RoleAction、Sys_RoleFieldPerm、Sys_RoleDataScope，cp6_authentication_v1.identity_admission_revisions，按部门加 cp6_operations_owner_v1.department_mappings。读围栏对 cp6_platform_admin_guard_v1.root 取 FOR SHARE。写门执行 cp6_authentication_v1.acquire() 及内层 cp6_platform_admin_guard_v1.acquire()，需 root.revision 的 UPDATE。cp6_scope_authorization_v1.writers_ready() 内读 pg_trigger，读 environment、fences，写租约锁 fences FOR UPDATE。 |
| 验收查询、供给、逐行依据、清单与原号 | pur-gr 的 query、inspection.read，wms-qc-inspection 的 query 与任务范围，pur-po 的 query、source.read、commercial.read 与 Source、Commercial、Result 字段。cp6_pur_gr_v1 的 arrivals、receipts、facts、按需 slices、quality_inbox、acceptance_applications、acceptance_commands，cp6_po_v1 的 orders、revisions、events、site_access、evidence、evidence_readers、rates、tax_uses、acceptance_snapshots。committed_facts 内读 facts，pg_current_xact_id_if_assigned、pg_visible_in_snapshot 与 pg_current_snapshot 核提交切点，committed_tuple 内核 pg_xact_status。按原编号核对先用 RC 等身份门退出，再取新读快照。交接额外复用 PO_RELEASED 与许可中的原转换，不借用供给接口。 |
| 库存观察、状态和可用 | wms-stock 的 query。按任务和池读 cp6_main_owner_v1.operations，cp6_stock_posting_v1 的 executions、aliases、outbox、pool_writes、legs、root_legs、results、line_effects、control_ranges、action_results、claim_spends、root_identities、source_uses。public 的 T_Stock、T_Location、T_Warehouse、T_StockTransaction，非管理员加 T_WmsRoleScope。成功原流水读 cp6_stock_return_v1.movement_sequences，有容量时读 cp6_capacity_v1.operations。按用途核四类非质量限制和披露。仅收件不产生应用或可用依据。 |
| 专业及 IN | mes-quality-inspection、wms-inbound-receipt 的 query。cp6_wms_iqc_v1 的 tasks、observation_events、dispositions、deliveries、reassessments、按结果读 impacts 和 effect_uses，cp6_quality_policy_v1 的 revisions、source_originals、family_cuts、inspection_sources、inspection_adoptions、task_contexts、effect_uses。工程按绑定调用 cp6_engineering_baseline_v1.hold_source(text)，定义者取 SHARE NOWAIT，旧结构读 public.__EFMigrationsHistory。cp6_inbound_receipt_v1 的 requests、facts、source_roots、source_ranges。按单据读 public.T_InboundReceipt、T_InboundOrder、T_WorkOrder，本人或非管理员加 T_InboundReceiptDetail。范围 2–4 加 cp6_rma_formal_v1.inbound_receipt_sources、cp6_order_owner_v1.department_mappings、public.T_Order、T_OutboundOrder，非管理员加 T_OutboundOrderDetail。 |
| 收件、应用、续办 | 收件按 ingest.quality 或 ingest.physical 单独提交，quality_inbox 需 INSERT，真实质量位对 acceptance_outbox 需 INSERT。后台还核服务主体、租户、环境、法人、站点及 ingest.quality 和 acceptance.apply，扫描另读 acceptance_outbox。领租独立锁 GR，对 acceptance_claims 需 INSERT。应用以 acceptance.apply 进入 RC 身份及范围门，依次持 PO、适用 RFQ 单据和组、PR 头与站点及份额、到货、GR、全组 Stock 地址、IN 来源和请求、工程专业、目录 36、政策头 40、Part 41。应用、事件、命令及 PO 快照分别需 acceptance_applications、acceptance_outbox、acceptance_commands 和 acceptance_snapshots 的 INSERT。外层终检并一次提交。 |
| 采购来源和地址预锁 | RFQ 读 cp6_rfq_v1 的 rfqs、records、states、edits、links、site_access、source_versions、source_readers。PR 读 cp6_main_owner_v1 的 pr_heads、pr_shares、pr_claims、pr_revisions、pr_lines、pr_assignments、pr_slots、pr_roots。pr_hold_receipt_head、pr_receipt_site_for、pr_hold_receipt_grant、pr_access_for 经 committed_tuple 由定义者在 pr_heads、pr_access、pr_shares 取 FOR SHARE。币种及未启用工程围栏的单位表需 SHARE，供应商需行锁。hold_arrival、hold_receipt、hold_source、hold_request 由定义者分别取 FOR UPDATE。IN 预锁需 source_roots 的 INSERT。库存取 public.T_Stock 的 SHARE ROW EXCLUSIVE 及甲段库存地址表清单的 ROW EXCLUSIVE，沿用甲段 316 行全部目录和模式依赖。 |
| 库存独立写入 | 收件核 receipt.ingest，应用核 source.resume，普通使用核 edit 和原消费动作。先身份和范围，再沿采购、Stock、IN 和专业原锁，库存来源账、分区、Use 在同一外层事务内。原操作账 INSERT 触发 cp6_authentication_v1.before_change() 及两层 acquire。来源账、执行、出站及两份 effect_uses 的写入与延迟核对沿用 [WP10-64 逐表说明](../WP10-64/DELIVERY.md#逐表函数和锁)和 [WP09-14](../WP09-14/DELIVERY.md)。新增换算只从已提交原件读取，不申请第二次根锁。 |

### 限制与后续归属

[LocalEffective](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.Reassessment.cs) 的重检映射只接受可精确反算为整数检验单位的边界。按箱收、按件用不改变重检条件。非计件物料部分作废后，现有重评和重检也不支持按连续量重新采测。另一批尚未完成初检就发生作废时，仍不能继续采测和签发，按丙段 R1 派工由 WP09-15 承接。

[直接后继表](#原验收后续出口与采用边界)按本轮任务定义复核，11 条均未放行。WP06-05 汇总和去重，WP07-08 发票及 AP，WP07-10 退货，WP07-13、WP07-15 委外，WP07-14 匹配来源和财务准入，WP08-13 追加领料，WP14-04、WP14-06、WP14-08、WP14-09 分别负责采购、财务、跨域恢复和迁移联验。估价另由 WP11-35 负责。这里的只读原件不决定下游准入。

### 原验收逐项映射

| 任务定义 | 本卡实测及分段证据 | 仍由后继负责 |
| --- | --- | --- |
| 正例，PO 到货、WMS 实收、IQC、商业与库存独立生效、SUP 可追溯 | 首期和甲段见上文 170–176、345 行。乙段补同槽唤醒和竞争。丙段新增集 W_boxes、W_smaller、W_received_gap、W_two_boxes 覆盖库存先、商业先、两批只改一批、两种单位换算与真实供给读回。059、064 对照 RECEIVED、APPLIED 和当前可用，按原根及原号回读。083、103、R18 由 W_line_handoff 和普通组逐行读取核原币、有效域、原实收与验收引用，错误版本 409。 | 到货外部原件、限制、估价和签发资格依赖隔离适配器。供给汇总 WP06-05。真实采购组合 WP14-04。发票、匹配、退货按上表。 |
| 反例一，重复通知不累计，撤回、迟到、异版不能套用新范围 | 首期同号、别名、撤回和错误正文，甲段逐叶后继、空域、交错更正和整笔回滚，乙段 108、110 补原位置、迟到、冲突和旧代次，见 345–348、404–412 行。丙段 W_two_boxes 同一收货单一叶保留一叶替换，W_inexact 拒绝非精确映射，W_completed 验证新更正能重新入选。 | 剩余的普通库存写准入 WP10-65、WP10-66，真实跨域乱序 WP14-08。 |
| 反例二，跨租户、无权、保留历史、结果未明不换号 | 首期 other_tenant_and_empty_task_scope、second_reader，甲段 group_member、commit_order，乙段范围撤销、丢确认和续办竞争。丙段 role 在锁前 SET ROLE，读页、写入、查回、交接后撤组失权。prior 注入序列化冲突、死锁及已提交后丢应答，按原编号查回。新增行接口逐字节比较缺单、缺行、商业撤权与无权错误版，均不缓存。 | 外部身份及跨仓授权恢复 WP14-08，切换演练 WP14-09。 |

### 丙段隔离证据

证据根 D:/CP6-test-artifacts/WP07-07/w-20261229T234717Z/。按本机重任务锁逐步执行，十项目 Release /m:2，随后 --no-build、--jobs 1、每组 900 秒上限。所有 PostgreSQL 用例只使用 DEV-4 端口 55952–55999。各组可核对 steps.txt、timing.txt、summary.json、results/p001.trx 和 logs/p001.test.log。新增集见 [GoodsReceiptAcceptanceFinishPostgreSqlTests.cs](../../../../CP6.Tests/Erp/GoodsReceiptAcceptanceFinishPostgreSqlTests.cs)。

| 组 | 结果和边界 |
| --- | --- |
| build-red、red-units、red-flow | 原产品构建 0 错误、317 警告。7 条新增例全部复现原缺口。正向换算和两批应用报库存原件未证，反向把 100 个检验单位中的 90 个误认非现存。除不尽仍为 READY 和 PENDING，库存已收仍报 PENDING，逐行接口不存在，已完成仍入选。 |
| build-green、green-units | 构建 0 错误、317 警告。3/3。10 箱实收 100，原分区 90，通过真实预留后 60，更正后商业 70、PO 7、可用 40。反向 100 个采购单位实收 10，拒收尾段不可预留，预留 3 后可用 6。9 折 3 在第 8 个边界除不尽，两个 Owner 均拒绝，后台两次扫描跨模拟两小时无租约、应用、PO 或命令。 |
| green-flow | 4/4。初验 80 中 70 合格，库存已收尚未应用无可用量，应用后 70，预留 30 后 40，更正排除另 5 后 35。两批 4 和 6 分别折为 40 和 60，第二批作废 10 后验收 30 和 40，PO 7。隔离 HTTP 按大写行号查原件，核对错误范围、错误依据版、更正后旧投影、撤权同形。事务前注入两次故障，15、30 秒退避，沿用一份租约，完成后退出扫描，更正后重入。 |
| role、catalog | 3/3 和 2/2。普通成员从身份锁前到应用、查回和逐行交接，撤组后无权。迁移前后旧实收及许可摘要相同，索引有效。按动词和模板登记 GET。实际打包迁移与 Core 目录、身份依赖目录均通过。在派工基线上验证，未包含接合后的其他迁移。 |
| prior、stock | 3/3 和 3/3。首期 commercial_first、stock_first_http 和乙段 bad_item_backoff。另跑 Wp1046_ordinary_reservation、Wp1064_history_cut、Wp1064_P80_later_first，含撤回、两次真实跨库位移动、历史池失权和后版先到恢复。丙段首轮的异单位预留只测了整箱边界。该轮消耗和移动实测使用相同单位，零头组合另见下方 R1。 |
| 页面首轮 | web-red 限定本轮新增 6 例，均失败。web-green 验收组件 142/142，webtype-green 退出 0。模拟传输与浏览器并发，保留首期真实服务端样本。没有重新进行真实浏览器双窗口测试。 |
| 补充缺证探针 | build-red-proof 只加用例，0 错误、240 警告，业务程序集与 build-green 一致。red-proof 只隐藏库存执行与两份 Use 的共同提交证据，旧读取从 RequireUses 抛 STOCK_QUALITY_INPUT_CONFLICT，整页失败。web-red-proof 单例原先仅显示无法识别。 |
| build-final、green-proof | 最终十项目构建 0 错误、317 警告。仅对展示和供给处理已识别的库存证据错误，原件查询和写入仍严格拒绝。2/2，W_proof_gap 实际补链、隐藏证据、恢复原件，另复测受影响的 commercial_first。前者在恢复后再次查到同一个应用和 70 的可用量。 |
| 正式宿主 | host-first 无数据库，host-pg 使用隔离库，两次均在工作流通知后台退出，未算通过。核对 Program.cs 1779–1798 后，按无邮件服务的隔离环境关闭邮件回退，未调整产品默认值。host-final 使用全新 PostgreSQL 18，正式 CP6.WebApi.dll 初始化退出 0，再以 Testing 独立内容根启动相同程序集，未跳过后台服务，也未配置 GoodsReceiptResume。/health/live 返回 200，收货自动续办未启用日志一次，扫描零次，见 host-final/proof.json。取证后探针结束自有宿主进程，故 serviceExit 为 -1，隔离数据库已停止。未测优雅关停。 |
| 最终页面 | web-final 验收组件 143/143，webtype-final 的 vue-tsc --build 退出 0。额外的 UNKNOWN 缺证提示与原来未识别的新代码分别验证。 |

后端成功记录合计 20 次，19 个不同用例。其中 18 个 PostgreSQL 例，1 个路由反射例。零跳过。verified-groups.json 按各组 TRX 与 summary.json 复核。build-green 的成功组在补探针前执行，build-red-proof 只更改测试。最终后端差异限于 GoodsReceiptAcceptanceV1.Read.cs 的库存缺证展示与 GoodsReceiptAcceptanceV1.Inbox.cs 的观察原件判定。green-proof 覆盖改动路径及原商业先行观察。其他路径按变更影响复用本轮结果，未把全部组写成最终程序集重跑。业务变更、测试与迁移清单见本卡 Git 差异。

实测走隔离真实实收、签发、GR、PO、库存应用、预留、供给读取与 HTTP 处理。到货来源、采购初始原件、单位比例、更正依据、技术资料、专业人员资格、非质量限制和需求来源由隔离夹具提供。拦截器仅用于安排时序、失败、共同提交证据短暂不可见及丢应答。未接真实生产来源、执行全量回归、普通 Actions、部署或真实库迁移。本轮只提交派工基线上的更改。运行中本地 origin/main 新增 20270108100000_QuoteAcceptanceCorrectionV1，与本卡共同追加身份目录末尾。接合时保留两条迁移并在接合结果复验目录。

### WP07-07v 丙段返工 R1

证据在 D:/CP6-test-artifacts/WP07-07/v-20261230T030206Z/。开工头为 4562ee4a6a2ed6060f081c2de723d9b98084d8fa。DEV-2 仅用 55471–55479 端口的隔离 PostgreSQL 18，逐步经 heavy-guard，十项目 Release /m:2，测试复用该步程序集，按 --no-build、--jobs 1 串行执行。筛选见 filters.json，原件见各组 results/p001.trx、summary.json 及页面日志。

| 检查 | 实测 |
| --- | --- |
| build-red、red、web-red | 构建 0 错误、317 警告。新增 [5 条数据库用例](../../../../CP6.Tests/Erp/GoodsReceiptPartialBoxPostgreSqlTests.cs)均失败。预留 15 件和分段移动被整数校验拒绝，12 件取 10 件在精确除法处被拒。旧租约过期后没有应用，商业受阻未标批次。页面新例找不到批次提示。 |
| build-green、green | 构建 0 错误、317 警告。5/5，无跳过。10 箱 100 件，末箱拒收。跨界 [85,95) 被拒，可用仍为 90。[0,15) 和 [15,18) 各自登记为 [0,2) 和 [1,2) 箱，可用剩 72。消耗 [23,36) 后实物 87，已占 18。撤回影响含两条预留、消耗和质量应用，再申请原段及第二箱剩余段均被拒。 |
| 同组其他断言 | 12 件一箱预留 10 件成功，可用剩 2。一次移动 [1,4) 和 [6,10)，合计移动 7 件，检验用途只记 [0,1) 一次。预留、消耗和移动均由另一连接按原命令回读，与 IQC、质量政策两份用途证据核对。两批分界只有第二批不精确，库存未收件时仍能识别。模拟缓存租约过期，下一次扫描内补领，累计两次领租、一条应用、一条 PO 投影、一条命令。 |
| web-green | [验收组件](../../../../cp6.web/src/views/pur/GoodsReceiptAcceptance.spec.ts)定向 2/2，其他 142 条未选。对照库存已收到与尚未收到，检查大写批次编号、错码、不可应用和操作建议。 |
| regression-units | 4/4。Wp0707_W_boxes、Wp0707_W_smaller、Wp0707_W_inexact、Wp0707_W_completed。覆盖整箱预留和更正、100 件折 10 箱、八位除不尽时两个应用均拒绝、未过期租约沿用和完成后退出扫描。 |
| regression-stock | 2/2。Wp1046_ordinary_reservation 包含同单位预留、消耗、限制和撤回。Wp1064_history_cut 包含普通移动及同根历史库位读权。 |

本轮绿态后端 11 个不同用例，无跳过。verified-groups.json 核过 TRX 与汇总。真实路径包括隔离库实收、签发、质量应用、普通库存操作、使用证据及原结果读取。外部到货、采购初始资料、单位比例、需求、非质量限制、移动授权及专业资格由夹具提供。租约测试通过拦截器模拟首次写入失败和到期，页面使用模拟传输。同单位及连续量的额外换算断言直接调用换算方法。未单独实跑异单位分配、拣配、发运或连续量完整业务流程，未做真实浏览器联调和全量回归。本轮未改表、迁移、权限动作或路由。

### WP07-07u 丙段返工 R2

[库存重应用用例](../../../../CP6.Tests/Erp/GoodsReceiptReapplyPostgreSqlTests.cs)覆盖消耗和移库后改判、撤回重签、部分作废后重检。按原消息查回，分别核对实物、保留量、用途、可用量和历史摘要。[库存面板用例](../../../../cp6.web/src/views/wms/IqcStockApplication.spec.ts)区分已应用回执的显式空值、零、缺字段和矛盾值。旧实现下三条隔离库用例均在回执反算处报 UNIT_NOT_EXACT，两条页面用例均误判空值。逐步结果见本轮回执和 `D:/CP6-test-artifacts/WP07-07/u-20261230T044849Z/` 下的 steps.txt、各组 TRX 及页面日志。
