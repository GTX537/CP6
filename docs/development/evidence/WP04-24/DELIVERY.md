# WP04-24 交付报告 · FSC 真实模板和格式版本核定

## 结论与边界

DEV-2，Main，`codex/wp04-24`。离线基线为派工指定的 `origin/main@db4df64a8768a9d5cc97b3a13918a5a98f9b5bb3`，开工 HEAD 相同，工作区干净。只新增[格式采用合同](../../contracts/fsc-format-adoption.md)和本报告。未改原件、代码、配置、权限、迁移、台账或其他工作树。无数据切换，无正式批准。

[任务定义](../../task-definitions.json) 第 7093–7156 行固定本卡。范围是逐份读取 PA、RA 与三份 XLS，核字段、容器、打印及图片，冻结格式修订、摘要、映射和使用门槛。正向核对真实格式与可追溯映射、换版不覆盖，反向核对缺项不猜、不造声明、缺件不出伪 Excel。本次仅得到静态结构和设计推演证据。三份样本均未证明可用，**可签发格式为零**。原 ERP-FSC-01 的 24 个业务场景均不在本卡核销。

| 来源 | 实际结果 | 未证明项及处理 |
|---|---|---|
| PA100 V01 | 15 页，两个隐藏页，明细 1 画面、格式选择、逐项输出和旧号更新见合同第 2、3.1 节 | 两处失效筛选名称，封面确认格空。不能据此批准样本或沿用旧路径 |
| RA040 V01 | 9 页，四个报表图、Data 传送、人工确认、号码与估算字段见合同第 2、3.1–3.3 节 | 只找到三份指定样本。第四版身份待业务 Owner 核清。取代表估算、旧重发不保原数据不得覆盖 R2 |
| 4141 | BIFF8，宣传版，27 个版面公式，1 张 JPEG | 控件 322 引用未证，存在 VBA 和额外 SUPBOOK。禁止把图、缓存或勾选状态作批准 |
| 4257 | BIFF8，OEM 采购品版，34 个版面公式，4 张 JPEG | 有预填委托和许可栏，含 VBA。C29/C30 的版面顺序与 4293 相反，不能共享写入坐标 |
| 4293 | BIFF8，制袋版，47 个版面公式，4 张 JPEG | 工序、材料与其他许可有独立栏位。两个控件指向 C85，存在 VBA 和额外 SUPBOOK，需逐项确证 |

摘要、名称、逐页范围、合并、缓存、打印、组锚点及字段去向均见合同第 1–3 节。第 4.1 节逐方列明需补的原件。PA、RA 是 OOXML 设计资料，不能为三份 XLS 授予转换许可。原生输出须保持 `.xls` 与 `application/vnd.ms-excel`，实际生成和下载尚未发生。

## 静态核查方法

1. 用 `git show origin/main:<相对路径>` 取得五个完整 blob，与工作区对应文件逐字节比较，5/5 相同。对原始字节计算 SHA-256。基线中的快照清单命中仅能证明收录，未找到逐版正式 FILE 回执、行业决定或许可。旧索引范围见 `docs/design-handbook/modules/ERP-FSC-01.md:242`。
2. 只读解析 ZIP 内容类型、workbook 及关系、sharedStrings、各 worksheet 的 c/f/v、mergeCells、definedNames、pageSetup、drawing/图片和媒体。按工作簿顺序含隐藏页定位，区分资源与引用次数。PA 与 RA 的字段证据分别集中于第 6、8、11、13 页及第 4、6、7、8、9 页。
3. 只读遍历复合文件扇区、FAT 和目录。按 Workbook 的 BOUNDSHEET 偏移核 BOF、DIMENSIONS、SST/CONTINUE、LABELSST、RK、NAME、SUPBOOK、EXTERNSHEET、MERGEDCELLS。用 FORMULA 的引用和后续 STRING 区分数值、数值零、字符串及纯空白。再核 SETUP、WSBOOL、页边距、OBJ 控件和 OfficeArt 图片库、组锚点。三版共 108 个版面公式均位于合并区左上角，分别与 Data 的 19 个转换公式分开计数。只记录坐标、类型和汇总，不抄样例个人、客户、许可内容或链接目标。
4. 无宏执行、外链访问、公式重算、图片语义鉴定、打印预览或实际排版结论。未证项不能作为允许条件。[按影响验证](../../verification-by-impact.md) 第 7 行适用。未构建、未跑测试、未连接数据库、未占重任务锁。无同输入成功验证重跑。

## 八项逐步推演

编号是 [R2 原 AC](../../../design-handbook/modules/ERP-FSC-01.md) 第 205–211、221–222 行，不是同号 API。以下业务样例均为虚构。假设的已批准版仅用于推演，现实中三版均不可选。每行的运行状态均为 `NOT_RUN`。

| 场景与探针 | 输入及步骤 | 本卡静态结论 | 尚须证明 |
|---|---|---|---|
| AC-F01 空配置 | ① 清空可用格式集合。② 查询某有权基地。③ 尝试空路径或手输名称签发 | 无可选项，显示原因，零受理、零编号。旧逻辑会补空路径默认项，与合同冲突 | 格式列表与禁选交互无明确独立责任卡。WP04-25 验签发入口不接受伪格式 |
| AC-F02 重名逆序 | ① 假设两版同名但 ID 不同。② 两次颠倒返回顺序，仅按名称提交。③ 改用准确 ID、修订、摘要，再使该版退役 | 前两次均拒绝歧义，不取第一。准确选择只命中原版，退役后不能自动换版 | 重名选择界面无明确责任卡。WP04-25 验原格式绑定及签发重核 |
| AC-F03 样本冒正本 | ① 给出 4257 正确摘要但无 Owner 决定。② 反过来给决定但缺 FILE 字节。③ 给 4141 的失效控件、未知分类或无授权图 | 三种均未证明，禁激活、禁签发。只读实测坐标不能填补证书、类别和资格空缺 | 正式原件与政策由合同第 4.1 节各方提供。维护激活流程无明确责任卡。WP04-25 验缺件拒绝 |
| AC-F04 格式与内容 | ① 假设两版变体获准，Data!C29 填虚构码 A，C30 填 B。② 核 H21、AA21，4257 应为 A、B，4293 应为 B、A。③ 分别换成文本、错后缀、错 MIME、原模板、过期缓存或缺模板 | 结构已证。前两步须逐版对上快照，第三步任一情况均不能形成可签成品 | WP04-25 实渲染、回读、检查、暂存及签发。宏处置、视觉等价和转换批准另取证 |
| AC-F05 同名换版 | ① 假设文档 D 的修订 1 已绑定格式 A1、成品 P1、摘要 H1。② 同名模板改一字节并激活 A2。③ 读旧版本，再以已退役的 A1 完成在途项 | 必须有新修订和新摘要。旧记录仍指 A1/P1/H1。在途项确认无提交后拒绝，暂存按孤件保留 | WP04-25 核真实格式引用、原件不变和换版竞态。格式管理写入口另待归属 |
| AC-F07 第二行干扰 | ① 指定报价 Q 版本 7、关系 R、估算 E 版本 3。原明细 1 为 2 件、单价 5 CNY/件、原金额 10 CNY，另有第 2 行 90 CNY，EST 原总额 120 CNY。② 交换行序。③ 分别删单位、换币种、重复明细 1 或给错关联 | 仍取 Q/R 的原 10，120 单列，不能采用 100、首行或重算值。第三步均阻断。金额仅在快照和有权列表，不能硬填模板 | WP04-25 实证明细桥接、精度和两份守卫共同覆盖。行业金额口径和额外字段需真实依据 |
| AC-F17 换源再下载 | ① 记录 D/1 的 P1 全字节和摘要。② 换模板、推进报价或估算，再纠正为 D/2。③ 有权者请求 D/1，随后撤销金额读权再请求 | 有权时只读 P1，全字节相同，原类型和名称不变。撤权后无文件。重印不发号或加修订 | WP04-25 对比成品字节、长度、摘要、修订和当前披露 |
| AC-F18 缺件与篡改 | ① 在推演中分别令 P1 缺失、截短、等长改一字节。② 保留可读新模板和 D/2。③ 再查原结果 | 缺件 `ARTIFACT_NOT_AVAILABLE`，后两者 `ARTIFACT_INTEGRITY_UNPROVEN`。均无下载字节，D/1 仍为 ISSUED，不能取 D/2 或再生 | WP04-25 用隔离文件验证异常、原回执和零再签，旧无原件记录由 WP04-26 收敛 |

## H7 主线入口、锁序与交接

以下坐标均以报告开头所列基线为准，路径相对仓库根。每条区分主线现状与对 WP04-25 的要求。静态调用次序不证明真实锁竞争结果。

### 旧 FSC 入口

| 入口和引用 | 实际调用次序及缺口 |
|---|---|
| 列表 `CP6.WebApi/Controllers/Erp/FscChecklistController.cs:28-39`，`CP6.Core/Services/Erp/FscChecklistService.cs:32-102` | ① 校验 Base。② 无跟踪连接报价、计算关系、估算，左连明细 1，第 49 行仅排 null 和 0。③ 按报价日等过滤，以估算管理号判断已发，未应用项目过滤。④ 先计数再排序分页，缺明细投空。无显式共同锁、准确版本或最终资格判定。`CP6.Entity/DomainModels/Erp/FscChecklist.cs:52-53` 的 1/2/3 仅给原码语义 |
| 格式 `CP6.WebApi/Controllers/Erp/FscChecklistController.cs:43-47`，`CP6.Core/Services/Erp/FscChecklistService.cs:204-222` | ① 扫配置 1–10。② 按逗号分名称与路径，空集补空路径默认项。③ 控制器连路径一起返回。无数据库锁、FILE 绑定或版本控制。新列表只能返回有权摘要 |
| 签发前半 `CP6.WebApi/Controllers/Erp/FscChecklistController.cs:51-63`，`CP6.Core/Services/Erp/FscChecklistService.cs:109-152`、`CP6.Core/Services/Erp/FscChecklistService.cs:225-231` | ① issue 动作后按名称取首项。② 按目标顺序用计算号取首条，缺则跳过。③ 有号沿用，无号取前缀调用 DocNumber 并修改被跟踪估算。④ 对报价计算确认行立即 ExecuteUpdate，更新行受该语句所在事务保护。无显式外层逐项事务或双守卫，不能宣称后续失败会撤销该语句 |
| 旧取号分支 `CP6.Core/Services/Common/DocNumber.cs:24-44`、`CP6.Core/Services/Common/DocNumber.cs:47-85` | 默认 FSC 先读本上下文 Local，再查序列表，必要时新增并在内存递增，随稍后的 SaveChanges 落库。仅当代码为 ORD 且匹配支持的数据库才转专用分支，PostgreSQL 用已有事务或自开 RC、UPSERT、仅自开时自行提交。不能把 ORD 的锁保证归给普通 FSC |
| 签发后半 `CP6.Core/Services/Erp/FscChecklistService.cs:154-190`、`CP6.Core/Services/Erp/FscChecklistService.cs:234-262` | ⑤ 固定 .xlsx，记录请求客户与担当，Base 为空。⑥ 文件在则原样读，否则返回 UTF-8 文本，随后累加已发数。⑦ 循环后一次 SaveChanges。没有快照渲染、原件绑定、修订或逐项终态。不得沿用此写序 |
| 下载 `CP6.WebApi/Controllers/Erp/FscChecklistController.cs:67-77`，`CP6.Core/Services/Erp/FscChecklistService.cs:193-202`、`CP6.Core/Services/Erp/FscChecklistService.cs:234-262` | ① 按管理号无跟踪取首记录，未命中返 404。② 再读当前路径或生成文本。③ 仅按 .xlsx 后缀返回 OOXML 类型，其余为文本。无成品锁、修订校验或原摘要核对。新下载只读获准的原版本 |
| 页面 `cp6.web/src/views/erp/FscChecklistView.vue:25-38`、`cp6.web/src/views/erp/FscChecklistView.vue:122-129`、`cp6.web/src/views/erp/FscChecklistView.vue:181-199` | 先按名称选首项，加载异常被吞，再上传名称和行内客户/担当，成功只取第一份通用二进制。WP04-25 需准确选择与单件披露。全量下载、项目过滤与晚到处理属 WP04-26 |

### 已交付提供者的实际顺序

1. **QTN 进入双守卫**　`CP6.Core/Services/Erp/FormalQuoteOwnerV1.Facts.cs:15-57`。先验写围栏、同一上下文和两个请求，取来源的价格/金额读权及范围，取得 scope 租约，调用 `RequireCommitted`，预读报价头并核对象、法人、基地和商业范围，然后核 SEALED、报价版本、头、关系/明细/估算及原采用。此处尚未锁报价根。`CP6.Core/Services/Erp/FormalQuoteOwnerV1.cs:31-36`、`CP6.Core/Services/Erp/FormalQuoteOwnerV1.cs:73-77` 调用真实 `HoldScopeAsync`，缺商业提供者时不可用。`CP6.Core/Services/Erp/FormalQuoteContractV1.cs:79-86` 只规定接口，未获生产实现内部锁序证据。
2. **EST 单独入口及被 QTN 调用的共同路径**　`CP6.Core/Services/Erp/EstimateFactGuardV2.cs:31-43`、`CP6.Core/Services/Erp/EstimateFactGuardV2.cs:66-113`。先核写围栏、当前 FSC 动作且登记提交复查，再核 EST 读权、准确主体。`CP6.Core/Services/Erp/EstimateVersionReadsV2.cs:97-104` 顺次读全量当前草稿、准确版本、原草稿修订和计算运行，再解码。核固定请求及五种可识别路径的原事实摘要后才进入计算来源保护。单取 EST 不能签发。
3. **计算来源分支**　`CP6.Core/Services/Erp/EstimateCalculationSourcesV2.cs:18-112` 先重建纸价条件。`CP6.Core/Services/Erp/SheetPricePublicationV1.Calculation.cs:11-39` 无纸价时直接返回，有则核写目录，进入 `CP6.Core/Services/Erp/SheetPricePublicationV1.Estimate.cs:71-161`，先启用来源保护、观察基地、收集候选，再锁 identity 集合、读头、核原版本、产品与政策，依次核单位和币种。其余来源含主来源按 Owner、Id、Version、BindingId 排序，主来源或 USAGE 先取原 Owner 证明，主来源直接继续，其他绑定重读原来源核水位与值，工程和工序还核映射、工程及经营产品。`CP6.Core/Services/Erp/EstimateDraftOwnerV2.cs:376-387` 再核主来源及认领，无主来源跳过。
4. **EST 草稿再到 QTN 根**　`CP6.Core/Services/Erp/SheetPricePublicationV1.Estimate.cs:24` 取 estimate-draft，`CP6.Core/Services/Erp/SheetPricePublicationStoreV1.cs:81-89` 按去重排序后的锁 ID 取事务 advisory 锁并排除已持有者。`CP6.Core/Services/Erp/EstimateFactGuardV2.cs:113-130` 核控制与源集合、取已提交切点、生成 EST 原证。`CP6.Core/Services/Erp/FormalQuoteOwnerV1.Facts.cs:58-73` 收到 EST 结果后才经 `CP6.Core/Services/Erp/FormalQuoteStoreV1.cs:25-30` 在 OwnerAdmissionLocksV1 中持有报价根事务 advisory 锁，重读 ETag，变动报 TECHNICAL_RETRY，核 EST 返回并登记提交租约复核，最后交回双证。禁止先锁报价根再回头取 EST。
5. **合同身份与切点**　`CP6.Core/Services/Erp/FormalQuoteContractV1.cs:53-64`、`CP6.Core/Services/Erp/FormalQuoteContractV1.cs:110-125` 和 `CP6.Core/Services/Erp/FormalQuoteEstimateV1.cs:120-124` 分开定义行、金额、原枝号、关系与明细。`CP6.Core/Services/Erp/EstimateFactGuardV2.cs:14-27` 固定准确请求和 EST 回显。`CP6.Core/Services/Plm/EngineeringQuoteStoreV1.cs:45-62`、`CP6.Core/Services/Erp/EstimateCalculationSourcesV2.cs:115-120` 检查当前事务写入与快照，不能先写本次业务事实再把它当批准。真实领域批准仍需独立的已提交证据。
6. **FILE 上传与复用**　`CP6.Core/Services/Pub/FileContentOwnerV1.cs:111-144` 先在授权读门取 FILE 读围栏，再核原操作或工程父件。读流验长度及摘要，重放重核披露后返回。新上传在写事务前独立暂存、验存储、检查，再取授权写门与 FILE 写围栏，重查重复、权限、父件、原字节后保存及记回执。`CP6.Core/Services/Pub/FileContentStoreV1.cs:34-46` 每次先取工程修订读围栏，再对内容、头、事件、草稿、绑定和处置表按所列顺序取 SHARE 或 SHARE ROW EXCLUSIVE 并验就绪。`CP6.Core/Services/Pub/FileContentContractV1.cs:6-23` 与 `CP6.Core/Services/Pub/FileContentBytesV1.cs:27-49` 显示父件及通用媒体类型边界。
7. **FILE 读取分支**　`CP6.Core/Services/Pub/FileContentOwnerV1.cs:182-189` 直接下载先核版本 1 与摘要形状，再进授权事务。`CP6.Core/Services/Pub/FileContentOwnerV1.cs:225-265` 的绑定下载先由 BoundSource 取读围栏、核准确引用与父件，再同直接下载进入 DownloadWithin，取写围栏、核当前可见性/摘要/可用性、读并验字节，失败走隔离。父件与当前读权见 `CP6.Core/Services/Pub/FileContentOwnerV1.cs:38-56`。这条既有工程路径未证明适合 FSC，不得仿造父件或假定放到双守卫前后都安全。
8. **SYS-NUM 分支**　`CP6.Core/Services/Pub/NumberAllocationOwnerV1.cs:23-42`、`CP6.Core/Services/Pub/NumberAllocationOwnerV1.cs:49-53`、`CP6.Core/Services/Pub/NumberAllocationOwnerV1.cs:102-139` 使用独立 RC 事务，先认证完成门、读权限与规则，再读原操作或前身结果。读取分支止于当前授权下的原结果。新预留再核分配权限和规则版本，切换分支另核旧写者及原回执，然后锁周期计数、推进并保存，最终验权提交。登记行与周期行分别见 `CP6.Core/Services/Pub/NumberAllocationStoreV1.cs:16-35` 的 FOR UPDATE，切换分支见 `CP6.Core/Services/Pub/NumberCutoverOwnerV1.cs:102-119`。`CP6.Core/Services/Pub/NumberAllocationContractV1.cs:4-16` 区分预留与业务状态。纠正不用新根预留。

## 补充反例与剩余出口

以下为设计自查，均未运行。旧入口与合同不符处已在上表保留。此轮未修产品代码，无运行红转绿结论。

| 探针 | 步骤和预期 |
|---|---|
| H1 同事务批准 | ① 在同一事务或保存点内写入拟批准记录。② 随即核同版资格，不能视作已提交。③ 另取连接 A 的切点，B 之后才提交的批准不能反入旧切点。不得以早于切点的创建时间放行。无正式批准源或 Writer 互斥证据仍禁用 |
| H2 撤权与缺子键 | ① 比较有权范围外真实 D/1、真实 D 的不存在修订、缺根、撤销文件或金额权。② 均先核读门，对隐藏分支要求 404 和相同正文，不暴露原件故障。③ 仅在完整现权通过后分流 AC-F18 |
| H3 同根重入 | ① 同一外层事务内重复触达同一报价根和估算草稿。② 分别按原登记或已持有锁去重。③ 回滚保存点释放其后所得锁，再触达必须重新取锁。主线这两处用 advisory 锁，不能拿零次 FOR UPDATE 当作已验证去重。真实计数待联验 |
| H4 异对象同修订 | ① 两版均为修订 1。② 用 4257 身份配 4293 的摘要或使用另一报价根的同序号头。③ 先核当前读权，再拒绝错误主体。锁后报价 ETag 改变重走外层事务，不把后来的头换入原选择。未定义新 HTTP 标签 |
| H6 金额重复 | ① 对 AC-F07 的同一明细同时提供旧投影和当前关系。② 即使两份金额相等，也须证实唯一对应。③ 关系不唯一时阻断，禁止重复计入、任选一份或补零 |
| H7 引用与责任 | ① 对照派工基线验证报告列出的路径、行段及语义，区分原入口和后续设计。② 按请求逐步核对上述顺序。③ 以任务定义的直接边、scope 及 roadmap 状态分配下表，无法对应者保留无责任卡 |

### 直接依赖与出口

固定 [task-definitions.json](../../task-definitions.json) 第 7102–7106、7141–7156、7177–7198、7205–7212、7267–7283 行，[roadmap.json](../../roadmap.json) 的状态按派工基线读取。下列合并提交来自该基线的第一父链，不代表联网刷新。

| 边或缺口 | 采用证据、范围和剩余动作 |
|---|---|
| WP02-14 → WP04-24 | `roadmap.json:205531-205548` 为 DONE，`b173cc6501b580b86df10cddb889e6a71600dc15`。拆分余卡 WP02-14b 在 `roadmap.json:205848-205865` 为 DONE，`4ecad67f4a5a092c3e415d2c9516b084adc9e89d`。固定 FILE v1 版本、检查与绑定。已交付能力不等于样本已有正式原件。条件消费仍未证明 |
| WP04-09 → WP04-24 | `roadmap.json:218376-218397` 为 DONE，`d0471ead0bad4657f3b0c86c30370b868729b9c4`。EST v2 事实读，保留原 Usage 域。实际入口见上述第 2–5 步 |
| WP04-10 → WP04-24 | `roadmap.json:218606-218633` 为 DONE，`3d500cf9f1ab693d131b516b4d1f4bcd02482ae6`。正式 QTN v1 版本、披露、准确关系及双守卫入口见上述第 1、4、5 步。未证明所有实际业务字段 |
| WP04-24 → WP04-25（唯一直接下游） | `task-definitions.json:7168-7198`、`roadmap.json:220055-220080`，PLANNED。原 scope 覆盖准确 QTN→EST 关系、Detail1 快照、事实读扩展双守卫、真实渲染暂存、稳定编号、同事务签发与成品摘要、原修订下载与当前披露、沿用原号纠正。须实测八项中相应出口及渲染后源变更、孤件、无新 Usage 和缺原件拒绝 |
| WP04-25 → WP04-26（间接） | `task-definitions.json:7258-7283`、`roadmap.json:220096-220117`，PLANNED。负责批次受理与逐项恢复、四计数、全量下载、项目过滤、防晚到、原号和原成品续办、旧号投影与旧入口收敛。不能倒置为本卡前置 |
| 无责任卡 | 未找到明确覆盖独立格式维护/激活、重名选择全流程、外部正式签批、证书和徽标许可、转换批准、第四版补件的未完成卡。行业与 FILE 等提供者见合同第 4.1 节。若需新增 FILE 的 FSC 父件/媒体类型合同、生产商业来源实现或超出现有合同的上游字段供给，专门的提供方改造也无已核责任卡。请主总控核定归属。不得回挂已 DONE 的提供者或扩大 WP04-25 范围 |

### 原验收覆盖

- `docs/development/assessments/20261011/catalogs/commercial-finance.json:64734-64745` 登记 24 项，`docs/design-handbook/modules/ERP-FSC-01.md:205-228` 为逐项依据。F01–05、F07、F17–18 已逐项静态推演。其余 F06、F10、F12、F14、F16、F20、F23 的来源、签发和披露部分随 WP04-25，F08–09、F11、F13、F15、F19、F21–22 的批次、恢复及旧入口部分随 WP04-26。跨卡场景须共同复验，F24 的声明边界贯穿两卡，真实专业批准未证明。未明列的维护、政策和外部证明缺口沿上表处理。
- `docs/design-handbook/remediation/05-planning-material-mapping.md:90` 固定双门且不扩 I03。`docs/development/assessments/20261011/implementation-assessment.json:17434-17445` 的旧缺口已按当前源码复核。`docs/development/08-postgresql-baseline.md:7-8` 约束后续实现。原目标保持开放，本地普通提交后交主总控独立复核。本席不推送、不操作 PR、台账或席位。
