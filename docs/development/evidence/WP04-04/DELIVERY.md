# WP04-04 价格 Profile 元数据与完整文件预检

基线 `054094e279c40c41ab7e663f20f00f4b112b345d`，DEV-2，`codex/wp04-04`。执行自 2026-12-04 13:29:08 UTC 开始，模型工作至 16:29:08 UTC 停止。端口仅用 55471–55479。

## 原范围与不变量

- P09 以可信租户、当前操作者、法人、Base、业务日、种类及格式绑定准确 Profile。政策正文、版本与当前权限由服务取得，未经证实的值保持未知。
- P01 与 P08 共用严格的行校验。输入保持原 13 列，按 Excel 物理行号或手工 UUID 精确关联补充。收集全部行错误，并以原 13 字段自然键判重。金额用十进制文本保持精度。
- 文件仅取首工作表。先执行原件与文件预算检查，再作惰性内容读取。宏、公式与外链均无执行路径。
- 预检在 PostgreSQL Owner 读边界观察，不产生价格、原件、写意图或业务回执。Vue 上传和手工预检均绑定当前面板、范围与请求，旧响应无权更新当前草稿。
- 原价格 API 与既有账保留。P03 提交和原结果、旧写者切换及 EST 采用按依赖卡执行。

## 对外出口

P09 `/api/main/v1/sheet-prices/metadata-selections`，P01 `/api/main/v1/sheet-prices/imports/preview`，P08 `/api/main/v1/sheet-prices/rows/preview`。三个入口沿用当前价格导入权限并核对原 Owner 读权。预检结果只可作为后续提交设计的观察输入。

| POST 入口 | 必传与响应 |
| --- | --- |
| P09 `metadata-selections` | `legalEntityKey`、`baseCd`、`baseDate`、`importDiv`、`formatVersion`。返回上下文标识和摘要、期限、作用域、准确 Profile 和 `COMPLETE`、`INCOMPLETE` 或 `UNPROVEN`。 |
| P01 `imports/preview` | multipart 传 P09 的五项范围字段、`file` 和 JSON `metadataSelection`。选择包含 `contextId`、`contextDigest`、完整 `profileRef` 和 `rowSupplements` 数组。返回首工作表、原件准确引用、物理行键、错误及 `READY` 或 `INVALID`。 |
| P08 `rows/preview` | JSON 传相同范围与 `metadataSelection`，带 `manualReason` 和 `rows`。每行只含 `rowId` 和原 13 列。金额为十进制字符串。返回相同观察合同。 |

原件缺失或当前不可读统一 `FILE_ORIGINAL_NOT_FOUND`。XLS 或 OLE 原件返回 `UNSUPPORTED_FORMAT`。配置未证、工作表结构、资源预算及逐行错误分别带稳定错误码。上下文不属于当前主体或范围时返回 `METADATA_CONTEXT_NOT_FOUND`，过期或来源换版返回 `METADATA_CONTEXT_STALE`。调用方重新读取 P09 后以新预检观察，P01 继续使用原 FILE 字节。保存、写命令、未知效果恢复及原预检历史读取由 WP04-05 实现。

## 实际交付与前置采用

开工和交付基线均以 `git ls-remote` 复核。前置逐项展开 `dependencies` 与 `card_execution.new_splits`，共 19 项 DONE。Main 16 项交付提交均包含于本次基线。Platform 3 项按 WP10-47 的交付记录核对 `origin/main@a07edc24160d10cb1e3936cc6f495ad4195dd8f0`。[前置核对原件](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/prerequisites.json>) · [WP10-47 交付](../WP10-47/DELIVERY.md)

| 前置 | 本卡实际采用 |
| --- | --- |
| WP02-10、WP02-13、WP02-13b | `OperationsOwnerV1` 可信租户、主体、动作和字段判定及同一读事务最终授权检查。提交原结果和审计写账由 WP04-05 采用。 |
| WP02-14、WP02-14b | 使用现行 `FileContentOwnerV1` 对文件与其工程父原件的普通读门。匹配上传文件名、长度和 SHA-256 后，从 FILE 读取当前可用的准确原件并逐字节核对。观察时完整性失效直接拒绝，FILE 原处置仍由 FILE Owner 执行。 |
| WP04-01 | 用原伙伴工作区的法人、Base 和角色授权目录，以及 BP 当前对象与身份读取来核对客户。价格范围来自可信租户和已授权的 Base。 |
| WP04-33 | 当前经营产品及物料全引用查验 Owner、UUID、版本和摘要。获准产品币种关系由准确价格 Profile 声明，并与原币种政策、产品单位绑定一同查验。 |
| WP10-47 | 在同一 Main PostgreSQL 读事务中读取与该卡目录适配共用的原 UOM 版本、角色权限、底层单位和产品单位绑定。精确历史版本不会静默替代为当前版本。 |

### Profile、原件与下游接口

- 运维批准的准确 Profile 原 JSON 由 `SheetPricePreflight:Profiles` 提供。未登记、过期或来源无法确认时返回 `UNPROVEN` 加问题清单。版本 ID、修订、原正文、SHA-256、控制修订和原政策引用随快照输出。价格端点不提供配置写入，也不默认币种、计量单位、数量或产品适用性。每个用途政策原引用指向已批准 Profile 中对应的原文条目。
- `FileContent:PriceWorkbookV1` 提供共享的版本化资源预算。P01 的 multipart 字段保持原设计。上传的 XLSX 必须已在现有 FILE 服务登记成当前可读且可用的准确原件。相同名称、长度、摘要出现多个当前可读原件时拒绝模糊定位。上传本身只用于指认原件，并在预检时从 FILE 获取原字节。这是本卡对 P01 如何采用现有 FILE 提供者所作的接线决定。
- `PRICE-13-XLSX-1` 使用 `SheetUnitPriceService.RequiredColumns` 的完整原日文表头。X1 R2 的 [原范围清单](<D:/CP6-archives/consolidation-20261010/commercial-cache/x1/X1-R2/ORIGINAL-SCOPE.json:287>) 将价格设计工作簿登记为 `PLANNED_NOT_CREATED`，冻结的 [ERP PRICE R2 原设计](<D:/CP6/docs/CP6_完整成果归档_20261009/完整成果/docs/originals/a1/a18753ac35341b9b__ERP-PRICE-R2.original.md:190>) 给出完整 28 条 AC。正式旧业务母版仍待核。本次以原 13 列合成工作簿验证明确表头、物理行号和准确首工作表。
- P09 的读取上下文绑定租户、法人、Base、种类、业务日、格式、当前主体和 10 分钟窗口。P01/P08 使用上下文及完整 Profile 引用，按 `L:物理行号` 或 `M:UUID` 关联逐行补充。缺行或依赖无证形成 `INVALID`，其余行继续校验。手工金额以十进制文本接收。前端没有执行批次提交的按钮。
- WP04-05 使用 `supplementSnapshot`、价格自然键、原文件 Ref/摘要、`previewId`、`previewDigest` 及预检期限。读取时只能依原对象和当前权限披露。最终效果需要重新核验准确版本、依赖头、旧行版本及完整业务准入，并由后续卡落地 P02 至 P07。原先 `sheet-unit-prices` 列表和批量更新保持原合同，Vue 单列旧版导入模式。
- 本卡观察以 `contextId`、`previewId` 与 `asOf` 定位。独立响应体 `correlationId`、跨 Owner 的关联追踪和写入审计仍随 WP04-05、WP14-08 接续。

## 原卡逐条验收

| 范围或验收 | 候选证据 |
| --- | --- |
| 版本化 MetadataSelection、ProfileSnapshot、逐行补充和原 13 列 | `WP0404_exact_file_and_manual_preview_preserve_full_keys_and_current_sources_without_writes` 核对准确币种、UOM、产品、数量窗口、零价理由和快照。 |
| XLSX 首 sheet、文件/格式预算、全行错误和完整 13 字段键 | `SheetPriceWorkbookTests` 以及 PostgreSQL HTTP 真入口的原件、表头交换、物理行号、重复键全行证据。 |
| Vue 上传和手工只读预检 | `SheetPricePreflightPanel.spec.ts` 覆盖准确选择、逐行补充、延迟响应、原文件重新预检、手工 UUID 与精确金额。PostgreSQL 断言两张价表及旧价行版本保持原值。 |
| 同楞型不同背纸保不同完整键 | 同一日期、Base、客户和楞型的两行得到两条不同键。原键行 `REPLACE` 带原头，不同背纸行 `CREATE`。 |
| 一行缺补充仍返回其余行错误 | `L:17` 缺产品时仍返回 `L:18` 的缺列值、未证压纹、负价及完整键重复的所有行号。 |
| XLS、宏、公式、外链 | HTTP 拒绝 XLS 和换后缀的 OLE 字节。解析器拒绝活动内容和外链，公式单元格保留明确错误，不读取缓存值作单价。 |
| 未知 null 无通配及默认 | 缺产品精确 Ref、零价理由或 UOM 原版本使预检失效。新 UOM 版本生效后旧上下文返回冲突，P09 变为 `UNPROVEN`、无 Profile。合成正例使用明确 `USD` 和 `CASE`。 |

## 原 AC 映射

以下按冻结 R2 AC 目录逐项核对。PASS 只表示本卡已验范围。实际成交、正式价格版本、跨 Owner 采用和生产切换属后续卡。

| 原 AC | 本卡结论及未覆盖出口 |
| --- | --- |
| AC-P01 | PASS。真实 FILE 和精确 Profile 的原 13 列 P01 与 P08 同义，预检零价表写入。 |
| AC-P02 | PASS。XLS、假 XLSX 与无法解析的容器拒绝。 |
| AC-P03 | PASS。实测表头交换、负值、缺值及零价缺理由。定向复验覆盖超精度、超整数位和禁零政策。 |
| AC-P04 | 本卡覆盖 Base 和客户当前传递、逐字段原证缺失拒绝。真实企业字典与原业务配置未运行，随 WP14-03 的实际采用验证。 |
| AC-P05 | PASS。准确业务键的原价格头与不同背纸分开。 |
| AC-P06 | PASS。完整同键在所有原物理行标出。 |
| AC-P07 | PASS。Vue 的范围与请求代次匹配，修改 Base 淘汰迟到响应。提交资格由 WP04-05 接续。 |
| AC-P08 | NOT_RUN。WP04-05 实现并核对选中集合原子提交。 |
| AC-P09 | 本卡证实 UOM 头换版旧观察失效。所选旧头及全部政策在最终效果点复核由 WP04-05、WP14-08 接续。 |
| AC-P10 | NOT_RUN。WP04-05 实现原意图键、正文异同和回执。 |
| AC-P11 | NOT_RUN。WP04-05 与 WP14-08 验证未知提交的原键恢复。 |
| AC-P12 | NOT_RUN。WP04-05 实现无变化回执和来源通知。 |
| AC-P13 | FILE 原件撤读与未命中的 HTTP 404 正文同体已受验。价格提交原回执的撤权回读由 WP04-05、WP14-08 验证。 |
| AC-P14 | NOT_RUN。WP04-05 承接价格、控制、审计、命令及消息共事务。 |
| AC-P15 | 本卡按准确 ImportDiv 分开观察。Standard/Estimate 新版本共存与 EST 采用由 WP04-05、WP14-03 接续。 |
| AC-P16 | 本卡覆盖明确业务日和准确 Profile 效期。正式适用版本选择由 WP04-05、WP14-03 接续。 |
| AC-P17 | NOT_RUN。同日历史头和适用范围裁决由 WP04-05 承接。 |
| AC-P18 | PASS。精确版本及未知拒绝，无币种或 UOM 默认。 |
| AC-P19 | 本卡实现 `SPECIFIC_PRODUCT`、`COMPOSITION_ONLY`、输出单位与数量区间的成对约束。EST 档外和单位不一致的消费验证由 WP14-03 沿 WP04-05 → WP04-06 接续。 |
| AC-P20 | NOT_RUN。正式版本控制停用、原版本披露由 WP04-05 及 WP14-08 验证。 |
| AC-P21 | 本卡完整 F/C/B 建键。EST 完整选择器跨 Owner 验证由 WP14-03 沿 WP04-05 → WP04-06 接续。 |
| AC-P22 | NOT_RUN。EST 精确 Ref、构成和数量档的选择器失效由 WP14-03 沿 WP04-05 → WP04-06 接续。 |
| AC-P23 | 本卡将旧元数据缺证显示为 `UNKNOWN_TO_KNOWN`。历史未证价不作 EST Owner RATE 和旧写者回退由 WP14-03、WP14-09 接续。 |
| AC-P24 | NOT_RUN。EST 最终保护参与者在 WP04-05 → WP04-06 后由 WP14-03、WP14-08 联验。 |
| AC-P25 | NOT_RUN。无实际事务参与的 EST 采用关闭由 WP14-08 验证。 |
| AC-P26 | NOT_RUN。通知重试、异正文隔离及迟到保护由 WP04-05、WP14-08 接续。 |
| AC-P27 | 本卡预检保持旧价账原值。旧 EST Run、正式报价和财务原义务在 WP14-02、WP14-03、WP14-06 接续验证。 |
| AC-P28 | 保留旧入口且新入口只读。旧写者纳管、切换前拒绝及前向迁移在 WP04-05、WP14-09 接续。 |

## 剩余出口依赖边

| `task-definitions.json` 直接依赖边 | 留给接收卡的出口与原 AC |
| --- | --- |
| WP04-04 → WP04-05 | 采用确定观察版本和原文件、所选集合、原头重核、原子提交、历史读与恢复。AC-P07–17、AC-P20、AC-P26、AC-P28。 |
| WP04-04 → WP14-02 | 商业交接合成闭环核对价格观察和下游正式单据的职责衔接。AC-P27 的组合范围。 |
| WP04-04 → WP14-03 | 在正式估算、报价订单和需求链验证准确数量档、主体、产品和单位。依 WP04-05 → WP04-06 取得完整 EST coverage 与 Guard。AC-P04、AC-P15–16、AC-P19、AC-P21–24、AC-P27。 |
| WP04-04 → WP14-06 | 财务原义务、纠正、关账组合中保留原历史价格来源和正式估算引用。AC-P27 的财务组合范围。 |
| WP04-04 → WP14-08 | 复核跨域撤权、效果未知、迟到响应与原键恢复。AC-P09、AC-P11、AC-P13、AC-P20、AC-P24–26。 |
| WP04-04 → WP14-09 | PostgreSQL 旧写者的准确纳管、切换回退与旧静态价完整性。AC-P23、AC-P28。 |

## 自查表 A–G

表中 HTTP 主用例为 `WP0404_exact_file_and_manual_preview_preserve_full_keys_and_current_sources_without_writes`。旧入口对照用例为 `WP0404_legacy_price_list_keeps_original_status_and_body_for_unregistered_scope`。

| 项 | 证据或适用性 |
| --- | --- |
| A1 | `CP6.Core/Services/Erp/SheetPricePreflightV1.cs:61`，HTTP 主用例对比当前 FILE 字段撤权后的已存在原件与未命中，状态均为 404，正文逐字节相同。整个价格导入动作的早期拒绝沿用公共鉴权。 |
| A2 | N/A。P01/P08 不保存原键或业务回执。P09 上下文解封与范围比对失败统一 404，见 `CP6.Core/Services/Erp/SheetPricePreflightV1.cs:118`。 |
| A3 | `CP6.Core/Services/Pub/FileContentOwnerV1.cs:195` 复用 `ReadVisibleContent`。`CP6.Core/Services/Erp/BusinessPartnerWorkspaceV1.Store.cs:147` 复用 `BasesAsync`、`RequireBase`、`VisibleAsync` 和 BP 身份原读取。HTTP 主用例实走。 |
| A4 | `CP6.WebApi/Controllers/Erp/SheetUnitPriceController.cs:22` 的三个精确 POST 路由均贴 `erp-sheet-unit-price:import`。无新增反射豁免。完整反射失败逐项对照下表。 |
| B1 | `CP6.WebApi/Controllers/Erp/SheetUnitPriceController.cs:59` 开始的原列表、原导入和原批更方法保留。旧入口对照用例实测 200 和正文同体。 |
| B2 | `CP6.Core/Services/Erp/SheetUnitPriceService.cs:24` 仅开放现有列定义给新观察器，原 DTO 和序列化不变。新封闭输入只在 P01/P08/P09。旧入口对照用例实走原列表。 |
| B3 | `cp6.web/src/views/erp/SheetUnitPriceView.vue:62` 新预检获独立面板，旧版导入另列且只标示 XLSX。这项页面改动落实卡内格式和双模式范围。 |
| C1 | `CP6.Core/Services/Erp/SheetPricePreflightV1.cs:161` 按 UUID 值归一手工 `M:` 补充键。产品、文件等原 Ref 使用类型化 UUID 值。HTTP 主用例覆盖大写 `M:UUID`。 |
| C2 | `CP6.Core/Services/Erp/SheetPricePreflightV1.cs:161` 接受 UUID D 形、保留原 `L:` 物理行键。版本正整数字符串、摘要小写十六进制按原协议验证。公开原接口规范不变。 |
| C3 | `CP6.Tests/Erp/SheetPricePreflightPostgreSqlTests.cs:164` 的大写人工补充键在真实 HTTP 中匹配同一行。 |
| D1 | N/A。预检没有新增 PostgreSQL 表、函数或授权。 |
| D2 | N/A。没有新意图、回执或结果存储。现有 FILE 与主数据只复用各自读取授权。 |
| D3 | N/A。没有迁移或直接授权变更。HTTP 主用例另有 FILE 字段撤权检验。 |
| D4 | N/A。无前向迁移。HTTP 主用例比较旧价、原行版本、Standard 和 Estimate 行数。 |
| E1 | N/A。没有原写键或本地恢复记录。`cp6.web/src/views/erp/SheetPricePreflightPanel.vue:183` 在身份变化时作废本面板的临时观察。 |
| E2 | N/A。没有写决定和确认回滚。再次预检获新 `previewId`，HTTP 主用例覆盖。 |
| E3 | `cp6.web/src/views/erp/SheetPricePreflightPanel.vue:222` 将正常响应、错误和结束状态绑定当前请求代次及身份，`:279` 另检查上下文与 Profile。`SheetPricePreflightPanel.spec.ts` 覆盖换 Base 后的迟到响应。 |
| E4 | N/A。没有提交键。范围改变、换文件、换方式、改行、修改逐行补充、清空、身份退出及卸载均使相应请求失效，见 `cp6.web/src/views/erp/SheetPricePreflightPanel.vue:149`。用例经过实际清空和文件输入。 |
| E5 | `cp6.web/src/views/erp/SheetPricePreflightPanel.vue:298` 使用错误码和 i18n 显示。没有需要按原业务键查看的已写入拒绝。 |
| E6 | `cp6.web/src/views/erp/sheetPriceObservation.ts:5` 检查两边自有字段、非空和有限数值。`sheetPriceObservation.spec.ts` 覆盖两侧同缺、单侧缺、空值和非有限数。无共享存储记录或跨面板恢复。 |
| F1 | `CP6.Core/Services/Erp/SheetPricePreflightV1.cs:109` 在共享 Owner 读事务观察，HTTP 主用例验证零价格效果。`CP6.Core/Services/Erp/SheetPriceProfileCatalogV1.cs:61` 折叠币种与单位围栏，产品单位复用其同一原存储。`CP6.Core/Services/Pub/FileContentOwnerV1.cs:200` 复用本次 FILE 获取的工程修订围栏。该读路线不设保存点。 |
| F2 | N/A。无提交命令或未知业务效果，后续原键处理归 WP04-05。 |
| F3 | N/A。无库存、扣减或批次写入。 |
| G1 | 上节列出定义中全部六条直接依赖边及各自原 AC。 |
| G2 | `cp6.web/src/views/erp/SheetUnitPriceView.vue:62` 接入真实预检入口。HTTP 主用例经实际 PostgreSQL、FILE 和产品/UOM Owner 走通。正式下游采用为接收卡职责。 |

### 前端观察匹配

| 入口 | 核对字段 | 缺字段处理 |
| --- | --- | --- |
| P09 Profile 列表 | 代次及身份、法人、Base、ImportDiv、业务日、格式，响应必须具备租户及上下文标识和摘要 | 任一必需字段为空、缺失或不是合法比较类型时拒收。 |
| P01 文件、P08 手工 | P09 核对项，加已选租户、上下文 ID/摘要、预检 ID/摘要及准确 Profile ID/版本/摘要 | 必需字段单侧或两侧缺失同样拒收。`INVALID` 明确给出无 Profile 时仅显示问题。 |

## 实际改动

- 后端增加 `SheetPricePreflightContractV1`、`SheetPricePreflightV1`、`SheetPriceProfileCatalogV1` 和 `SheetPriceWorkbookV1`。原 `SheetUnitPriceController` 添加三个独立 POST，原 `SheetUnitPriceService` 共用原 13 列定义。复用 Main Owner 范围、BP 读取、原 FILE 与工程修订围栏、产品单位和 UOM 精确数量校验。
- Vue 增加价格预检面板、API 类型及响应匹配。旧查询与旧导入各自保留。错误由当前面板在核对代次和身份后显示。
- 新增 PostgreSQL HTTP、工作簿解析、旧响应对照及 Vue 组件和字段匹配用例。没有 PostgreSQL 迁移或生产配置文件改动。源码路径与统计随收尾原件保存。

## 验证环境与候选记录

测试使用 .NET SDK 10.0.404 Release、单 MSBuild 节点及单 VSTest 进程。隔离 PostgreSQL 18 监听 `127.0.0.1:55471`，实际 HTTP 主机使用 `127.0.0.1:55472`。构建和数据库均位于本卡 C 盘临时根。Vue 依赖安装记录的 426 个包与锁文件版本一致。测试与构建按顺序运行，终端只读取计数、错误指纹与必要摘要。

全量源码为 `fd5e4de954b803f5b23d4d6e34011e5b480088a8`，树 `5a6d9ffa3290688236d920803aee1ccacd0b8ff8`。首次启动中发现筛选器包含 SQL Server 历史静态组，测试宿主启动前停止了本卡构建并纠正筛选器。最终全量只执行了一次，未运行 SQL Server 组或 OrderPriceCorrection 慢用例。[最终筛选器](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/final.filter.txt>)

全量后集中复核修正首 sheet 和共享字符串类型声明，合并同次预检的币种、UOM、FILE 父修订读锁请求，原 UOM 数量比较保留大整数和小数精度。复验覆盖受影响的工作簿、两条 HTTP、FILE、产品、UOM 和币种用例。前端源码与全量受验树一致。

修正后受测源码为 `25ca74161f553a34b1ceb8f0840b0e8fa78f067b`，树 `81adc5ecbf1d58b5c17380842d1da90dd2a4c8bb`。定向验证锁定暂存树，修正提交的树逐字相同。后续报告提交仅补充证据。[受测源码登记](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/verified-source.json>) · [源码清单](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/changed-files.txt>) · [完整差异统计](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/diff-stat.txt>)

| 验证 | 结果 | 证据 |
| --- | --- | --- |
| .NET 全量 | 40 通过，11 权限反射失败，0 跳过 | TRX SHA-256 `582612abc84952536b0f90ab07059909a03781e1a7509ac1efc1230fd16cb28c`。[TRX](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/final.trx>) |
| 修正后 .NET 定向复验 | 10 通过，0 失败，0 跳过 | TRX SHA-256 `2c6104fe93dce246dd5037ee1771eabed877962fcfab3c4f8dc0786d685dcd1b`。[TRX](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/retest.trx>) |
| Vitest 全量 | 4,008 通过，3 个失败断言，0 跳过；另有 `StockQcOwner.spec.ts` 收集失败。新增 5 项全通过。 | SHA-256 `90f5bc70aaecbb8f5acfe048bf0171e817a41d4409456fadc336b1fb900c5eaf`。[JSON 原件](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/web-final.vitest.json>) |
| `vue-tsc --build --force`、Vite | 两项退出码均为 0 | [执行结果](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/web-final.result.json>) |
| 工作流内容与适用范围 | `scripts/check-workflows.mjs` 退出码 0。相对核实基线没有工作流改动。 | [检查日志](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/workflows.log>) |

### 主线逐项对照

对照源码固定在 `054094e279c40c41ab7e663f20f00f4b112b345d`，树 `e13e71ea7bca62d24e00838c018f0e9f6dfe04dc`。仅在 C 盘临时快照加入同一只读旧列表探针，两侧使用同一版本的运行依赖。每类失败对照一次。按用例、问题正文和哈希比较，规范化临时目录并遮蔽可能的敏感字段。[逐项指纹与比较原件](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/baseline-comparison.json>)

| 类别 | 候选与主线对照结果 |
| --- | --- |
| ERP 权限反射 | 1 项同指纹，`EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption`。 |
| MES 权限反射 | 3 项同指纹，控制器发现、非 GET 键惯例和已采用 Owner 独立读门。 |
| WMS 权限反射 | 3 项同指纹，控制器发现、变更权限键和 GET 读取动作。 |
| OAWF 权限反射 | 1 项同指纹，变更动作权限。 |
| PlanPub 权限反射 | 3 项同指纹，变更动作权限、原资源键和读权限绑定。 |
| Vitest `src/main.spec.ts` | 2 个失败断言，正文指纹一致。 |
| Vitest `src/views/space/__tests__/SpaceHomeView.spec.ts` | 1 个失败断言，正文指纹一致。 |
| Vitest `src/views/wms/StockQcOwner.spec.ts` | 测试收集失败，正文指纹一致。 |
| 旧价格列表 | 两侧 HTTP 200 加正文共 39 字节同体，SHA-256 `02b96659b87e3b35869b1faceae41157ea6d9f5cb2c2018bc8cc9583287b3597`。 |

.NET 主线对照 22 通过、11 失败、0 跳过，TRX SHA-256 `05d46b79d3ec60bf98c05163b41046157ddec13f94736f427431f411929c3bff`。Vitest 主线对照 8 通过、3 个失败断言、1 个文件收集失败。两端没有候选新增失败。[主线 TRX](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/baseline.trx>) · [主线 Vitest JSON](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/web-baseline.vitest.json>)

## 工作区收尾

在交付前再次以远端检查确认 Main 仍为指定基线，准确 `codex/wp04-04` 未推送。核对 DEV-1 的 MAIN-HEALTH-01 提交和工作差异，24 个交付路径无重叠。该卡端口和进程保持独立。本地 PostgreSQL 与 HTTP 结束后，55471–55479 无监听且无本卡残留进程。C 盘临时区只承载本卡构建、测试和只读主线对照。[互斥核对](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/resource-overlap.json>) · [运行收尾](<D:/CP6-test-artifacts/WP04-04/exec-20261204T133113Z/runtime-closeout.json>)

`codex/wp04-04` 的候选保存在固定 DEV-2 工作区，由总控独立复核。无迁移、Actions、发包、部署、PR 或席位释放。本卡未改原任务定义和状态台账。

本卡临时 C 盘目录已回收，保留 DEV-2 原依赖缓存。自官方登记至本次回执取证共 **3831 秒**，在 10,800 秒停模型线内。原始测试结果、对照和执行脚本均留在卡片的证据目录。
