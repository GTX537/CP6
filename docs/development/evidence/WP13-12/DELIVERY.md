# WP13-12a 设计版本兼容查询与旧编辑只读保护

2027-01-01，DEV-3，Main 基线 `3fbede40680925b9cfc71f629c894e411f45160c`。本段已完成本地实现与定向验证，待总控独立复核。本轮解决了上轮的生成阻塞。未推送或核销原卡，未改变台账、登记、数据库结构、运行时、创建命令、冻结写门或共享权限目录。

## 上轮阻塞与本轮处理

在工作树干净时，按 `tools/generate-space-design-sdk.ps1` 第 251–253 行的入口分步离线构建并运行同一 OpenAPI 生成器。签入合同有 125 条路径、151 个操作。基线原样生成有 132 条路径、159 个操作。按 JSON 结构比对有 16 处新增，全部早于本卡改动。

| 既有差异 | 基线位置 |
| --- | --- |
| 三个属性 reviews、review、importPreview，四个导入类型和两个主数据类型 | CP6.Space.Contracts/SpaceExcelCadApplyContracts.cs:71、SpaceExcelCadMatchArtifactContracts.cs:20,73、SpaceImportPreviewContracts.cs:6–45、SpaceDesignCodingContracts.cs:3–8 |
| 两条审核及文件路径，五条主数据及命令批路径，登记路径含两个动词 | CP6.WebApi/Controllers/Space/SpaceExcelCadMatchController.cs:111,119、SpaceDesignCodingController.cs:46–84 |
| 签入路径全表及 151 个唯一操作的断言，OpenAPI、C# 和 TypeScript 三份产物一起更新 | CP6.Tests/Space/SpaceDesignV1OpenApiTests.cs:156–169、tools/generate-space-design-sdk.ps1:246–308 |

上轮因 WP13-07/DELIVERY.md:262,317 将 reviews 的合同生成留给后段，按简案第 22、46 行暂停接线。提交 `213fef4da9a3db217c58eedf850d0b2f7412ec06` 只保存旧创建回归和当时的阻塞报告。主控核对 WP13-03/DELIVERY.md:78、WP13-06/DELIVERY.md:22、WP13-07/DELIVERY.md:262 与目标上的实际服务，确认串行窗口及三份生成物范围。续接后在 `990b5bcb21c11ee0bf1df90fe3ac721fe78a6948` 单独同步上述既有合同和精确断言。WP13-07 后段仍负责导入功能、面板、原号查回、断线恢复及 XI01–08 联验。

| 合同比对 | 路径 / 唯一操作 | 结构证据 |
| --- | --- | --- |
| 目标签入版 | 125 / 151 | 原目录 compare-baseline.log，续接目录 delta-base.log |
| 主线服务原样生成 | 132 / 159 | 只增前表 7 路径、8 操作、6 类型和 3 个可选属性。原始 baseline.openapi.json 的 SHA256 为 `c9643fb8a7df533af60d4c7c68211a7a12be8f23764a40ea3ba991f6650130d7` |
| 本段相对同步基线 | 133 / 160 | delta-final.log:1–10 只增 GetVersionCompatibility 及成功和隐藏拒绝两个类型，既有路径、类型和必填集合无修改 |

原件在 `D:/CP6-test-artifacts/WP13-12/a-20270101T080906Z/`，本轮证据均在其 `continue/`。generate.ps1 直接调用仓内生成脚本第 28–244、247–249、259–308 行的函数和步骤。离线 NSwag.ConsoleCore 14.7.1，用原参数、可空处理、标准化及 Check 比对。基线复用已核实原件，最终用同一项目的 Release 生成器从本轮服务生成。build-sdk-base.log、build-sdk-base-check.log、build-sdk-final.log、build-sdk-final-check.log 分别保留三份摘要。生成顺序有移动，按行多重集合比较两次均未丢失原 SDK 行。未手改产物或生成器。

| 标准化文件 | 同步基线 SHA256 | 本段 SHA256 |
| --- | --- | --- |
| OpenAPI | `898add274fd2753bd16671d18808043edf79b43501164a092d11965010d26658` | `3bb45536a11609069dd4317af59ebea09606818880d48ab8ffac60e52fb85f04` |
| C# | `9befab58bb573d14f50c4928e5718b31aa3ff083969d6a2dc5a35e7497393b68` | `c44c51d3d22f2cffa1a42aaa66958e646d90a8532b5b9c0303984f7499225413` |
| TypeScript | `925a6b99d7a522070bd384eb490e1cb450347557fff2701f2fd8339a0261734e` | `de75f88ab52826fe91e8df54d59623740e3d6e9fc76edf5ebcf63e8c336b9674` |

**必要的适配依赖。** DesignUnderlayView.vue 直接引用 designExcelCadMatch.ts。build-web-types.log:3–10 暴露原第 80、84 行的两处 TS2430。该扩展来自已采用的 WP13-06（ebc5f00b9，roadmap.json:262134），见该卡报告第 22 行。生成 SDK 把嵌套属性声明为类，HTTP 适配器收到的是 JSON 对象。仅在两处继承时排除重名属性，继续使用原先声明的可空预览和必填审核正文。build-adapter-proof.log 比较两个版本的去注释转译结果逐字相同，原接口其余 21、6、9 个字段声明均未变。未改导入操作、页面或恢复逻辑。

## 旧创建回归

依据 task-definitions.json:34898 起第三项范围，SPACE-DES-01:27,31,41,45 和 SPACE-PUB-01:49,96,98。主线创建入口保持四种输入，先核模型、权限和指定源，原键重放仍按原逻辑。真实占槽在 EfSpaceVersionClone.cs:311–362 再核空槽、当前发布指针、Published 状态和内容。冻结释放草稿槽的事实由 SpaceFrozenWriteGateService.cs:184–187 写入。

上轮新增 `CP6.Tests/Erp/SpaceVersionCompatibilityPostgreSqlTests.cs:20–90` 的 `Compatibility_LegacyCreate_requires_current_published_and_replays_only_the_original_reservation`。隔离站点和初始发布版复用领域夹具，规则、能力及发布预留输入为模拟数据。空白创建和从发布版创建走真实 HTTP，冻结走正式服务。用大写站点 UUID 路由，核冻结 Ready、别的模型发布版、随机版本均返回 409，两种后继来源及未知创建模式均返回 400。比对模型、版本、作业、尝试、回执、楼层、租约及批次未变。当前发布版创建后占用活动槽，原键同体返回同一版本和作业，换键不能覆盖，再查原冻结结果不变。未模拟 WMS 采纳。

证据目录为 `D:/CP6-test-artifacts/WP13-12/a-20270101T080906Z/`。每步单独经 heavy-guard。生成器及十项目离线 Release 构建用 /m:2 并关闭编译服务，分别为 79、245 个警告，均为 0 错误。PostgreSQL 18 隔离端口 55850–55859，--no-build、--jobs 1、单组上限 900 秒。输入摘要见 inputs.sha256。

| 证据 | 结果与限制 |
| --- | --- |
| build-baseline.log、build-openapi-baseline.log、baseline.openapi.json、compare.py、compare-baseline.log:7–22、contract-operations.txt | 构建与生成均成功，比对退出 1。既有差异阻止继续生成 SDK。 |
| pg-legacy | 4 通过。新增旧创建用例与主线封存保存点、冻结后原命令及底图历史回归。保存点只证明原冻结门。 |
| pg-reservation | 4 通过。SpaceVersionWriteAuthorityPostgreSqlTests.cs:17–133，Blank 和 PublishedVersion 各验业务先、租户停用先及同键恢复。 |
| pg-templates | 2 通过。同文件第 140–234 行，系统模板和租户模板在楼层提交后、租约取得前中断，恢复沿用同一草稿和作业。 |
| web-legacy.log | 现有 designProject.spec.ts 和 SpaceDesignStartView.spec.ts 共 13 通过。使用 HTTP 或页面服务替身，仅证明旧行为。 |

三个数据库组各见组内 summary.json 与 results/p001.trx。verified-results.json 记录逐组核对过的 TRX 摘要和用例结果，共 10 通过、0 失败、0 跳过。旧创建负例检验已有拒绝，无产品修复的红转绿。未运行全量、Actions、发布、部署或真实库迁移。

## 兼容读取与旧编辑器

`GET /api/space/design/v1/versions/{versionId:guid}/compatibility` 只读取生产设计。SpaceDesignV1Controller.cs:150–167 沿用 model:read、读取审计和 no-store。路由提前拒绝与服务层拒绝都返回 404 和同一正文。SpaceDesignV1Service.Compatibility.cs:11–46 走同一连接的当前授权、普通 EnsureReadable 和会话终检，按可串行化事务重读完整快照。版本、模型均带租户和未删除过滤。未新增动作、豁免、作业、编辑租约或设计写入。

冻结认定核对租户、版本、模型、站点、头指针、绑定号、门修订、内容修订和两个摘要。排除本事务写入。缺失、未提交或冲突不返回绑定号。只有头存在且两侧均无绑定才报 Unfrozen。原状态、来源、冻结原件、活动槽和当前发布指针各自返回，均不能推断 WMS 或 Runtime 已采用。EDITABLE 仅说明旧来源和版本条件兼容，实际写入仍受原动作、租约、修订与永久门约束。

旧列表和详情保留四种原值。无法识别的枚举投影为 Unknown，保留有权的版本内容。两种未来来源仅由合同样本验证，未添加枚举或持久化。启用它们前仍须单独证明旧客户端绕过页面也不能写入。起始页并列展示来源、冻结、草稿及发布指针。无可信结果不显示建稿或楼层写入口。直达编辑器沿用原 Draft 条件，兼容失败保留已读场景，禁止新取租约和写入。旧原号查询保留，涉及重发时另核原租约与当前版本。

| 入口或回包 | 核对依据 | 缺字段处理 |
| --- | --- | --- |
| 进入项目、切站、切身份、重载、恢复宽屏、创建后加载及新增楼层前 | SpaceDesignStartView.vue:102–181,220–254,271–335,383–402。身份戳、序号、站点、模型、版本、来源、状态和修订。版本变动先撤销旧结果 | 无有效草稿号不推断空槽。版本不符不展示错对象，缺兼容证据保留有权内容并只读 |
| 直达、换版换楼层、切身份、刷新、接管、续租、失效及重试 | DesignUnderlayView.vue:297–328,899–957,3057–3062,3382–3398,3622–3751。先清旧租约及定时器，按身份、版本、楼层、场景、请求序号接收结果 | 缺有效版本、楼层、客户端、租约号、归属、有效期或状态相互矛盾均不解锁。旧成功和旧失败一律丢弃 |
| 共用版本核对 | designProject.ts:23–82。非空 D 形 UUID 按值比较，必需属性逐项检查，自有字段、非空字符串、非负安全整数、相同修订、活动槽与无冻结均需成立 | 两侧同缺、任一侧缺、未知来源、非有限数和未识别结论均只读。仅发布指针、冻结绑定等语义可空项允许缺值 |
| 草稿和原号 | 只替换页面读取结果，未新增提交键或恢复存储。页面变更不自动重发。原创建、原令牌和原命令结果协议未改 | 不拼接缺失标识，不补零修订，不因取回新租约把旧内容当作可重发 |

## 本轮验证和限制

| 证据 | 结果与边界 |
| --- | --- |
| inputs-checked.log:1–22 | 核对原三组 TRX 摘要和结果，原创建用例正文、控制器、服务创建段、请求、克隆、冻结服务和写门保持一致。复用 10 项旧 PG。原 13 项 Web 留存，因页面及 SDK 变化在新输入复测 |
| contract-red、contract-base、contract-final、generated-legacy、read-unit、permission-red | 旧路径全表先红，基线 3 项通过。新增路由前权限 2 项红。最终路径、唯一操作、响应类型、原版本摘要、客户端名称 4 项通过。旧编码、确认、运行时客户端和写权限 4 项通过。权限与来源投影 4 项通过，含四类旧值、无 current 的内存样本及未知枚举保留 |
| pg-read-red、pg-read、pg-boundary-access、pg-zero-sites | 隔离 PG 18，正式服务。最初 3 项红。首轮 2 项通过，撤组夹具误把主角色当附加组，改用无权主角色并先证附加组实际授予，再撤组。该项及扩展后的提交边界共 2 项复验通过。第 296–331 行另核同租户、同用户、同版本从有权到零配置站点，确认与不存在版本逐字节同体且业务快照不变。按用例去重共 4 项通过，无跳过 |
| SpaceVersionCompatibilityPostgreSqlTests.cs:97–173,177–242,245–293 | HTTP 对照冻结 Ready、另一活动空白稿和真 Published。前后比对版本、槽、摘要、作业、租约、批次、发布计划、尝试、采纳和冻结原件。大写 UUID、空号、随机号、错站、另一租户无配置站、禁菜单、撤动作及撤组均核 404 正文。保存点同事务和第二连接直接调用产品绑定查询，覆盖回滚、提交、错站、错内容和缺头。未伪造冻结 |
| web-start-red、web-view-red、web-editor-red2、web-edge-red、web-final | 模拟 HTTP、路由、图层和租约。旧入口和直达先红，附加探针发现提交前冻结仍显示旧摘要、矛盾租约可解锁，修正后最终 40 项通过。含原 13 项、迟到成功与失败、换站换版及身份、宽屏恢复、刷新、接管、续租、模板目录失败。无跳过 |
| web-adapter、build-web-final、build-client | 适配器与匹配面板 26 项和当时起始页 13 项通过，后者不重复计数。按 tsconfig.app.json 对受影响文件和依赖做 vue-tsc 无发射检查通过。生成 C# 客户端 Release 构建 0 警告 0 错误。build-read 为 321 个警告，build-probes、build-zero-sites 各 244 个警告，均 0 错误 |
| ui-final.log、final-start.png、final-studio.png、final-editable.png、final-frozen.png | gstack 命令行依赖服务凭据，按本轮限制改用项目 Playwright 和全新无头 Chrome 离线上下文。实际 Vue 页面与路由，HTTP 为模拟，核按钮、楼层跳转、只读失败、正常取租约、窄屏释放和宽屏遇冻结。初次夹具缺少构建常量和场景头的失败单独留存 |

未验证真实环境、全站全量、外部客户端采用、真实 WMS、真实库迁移或部署。无 current 的持久化场景受原模型激活前置限制，只验证内存投影。未注入只读事务的序列化失败或提交丢包。无新增迁移，未运行新旧迁移切换。正式 HTTP 与浏览器模拟分开验证。

## 原验收与剩余出口

| 原要求 | 本段证据与待验项 |
| --- | --- |
| 旧创建只接受真 Published，未知来源只读 | 已核旧创建、已提交兼容查询、当前读权和两个旧页面。新来源持久化及旧客户端绕过页面的服务端保护留待启用前验证。 |
| 冻结拒绝、未交付、UNKNOWN 均可隔离克隆，旧源永久不变 | 待专用后继固定 Binding、内容、frontier 和活动槽，保留原身份与历史。 |
| UNKNOWN 的新草稿可编辑，旧未决仍挡交付和晋升 | 待独立初始化、恢复与交付及晋升联验。 |
| 已有草稿不得覆盖，新后继不得继承批准或 WMS | 仅证旧创建的占槽拒绝。后继双人争槽及不继承尚未验证。 |
| undo/redo 不能撤回 WMS，缺模板原版不得取最新 | 底图旧门回归不能代替原版几何、校准、历史、文件保留和来源全链。XD02、03、07–09 仍依 WP13-02/DELIVERY.md:45–53 分工。 |

直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13 及 13b、WP02-14 及 14b、WP13-02、WP13-08 已核 DONE 和本地目标祖先。以下为 task-definitions.json 中全部直接下游，均不解锁。

| 下游 | 仍需联验 |
| --- | --- |
| WP13-13 | 布局情景分支、仿真比较与受控采用 |
| WP13-17 | AI 逐项审阅与设计原子应用 |
| WP14-07 | 工程许可、OA 决定与 SPACE 实际采用 |
| WP14-08 | 跨域撤权、未知结果、迟到与恢复 |
| WP14-09 | PostgreSQL 旧写者兼容及迁移回退 |
