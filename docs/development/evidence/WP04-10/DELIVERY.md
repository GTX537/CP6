# WP04-10 正式报价版本、审查与来源披露

本卡只处理报价侧。依据 [任务定义](../../task-definitions.json)、[ERP-QTN-01](../../../design-handbook/modules/ERP-QTN-01.md)、[EST 交接](../WP04-09/DELIVERY.md)、[工程用途交接](../WP05-62/DELIVERY.md) 和 [共同事务准入](../../decisions/DECISION-20261210-cross-owner-rc-admission.md)。起始主线 `48f5e87aa6c248a33f2323dae55df49eb1fdc9e8`。不登记整目标通过。

## 第 1 轮返工

业务卡仍为 WP04-10。DEV-4 登记名 WP04-10x，从本机已核主线 `a5345809` 普通合入原候选 `632d2be2`，合并点 `baf8b0299`。主线的仓库控制、预算和资产审批均保留。原候选的验证记录单独保留，以下变更及本轮记录优先。

| 复核项 | 处理和验收入口 |
| --- | --- |
| 1 | 原件账按报价根与当前前驱版本定位本稿 CREATE、COPY、SAVE、REVISE，逐份核对后加上提交人。快照与分离名单一起冻结，受理、办理、接收、应用、封存复验，主办和实际处理人均排除。见 prior_editor、registered_OA。 |
| 2 | 命令先过当前读权和操作键，原主体同体重放返回原件。同一封存意图换操作键只追加 NO_CHANGE，核主体和原命令其余字段。新写在同一事务内另核动作、金额、单价和范围。HTTP 仅正式报价三条写路由启用读权恢复，未增加权限豁免。见 read_only_exact、Command_filter。 |
| 3 | 前滚 FormalQuoteReceiptV1 补齐两项 Owner 约束。应用原件账记录回执摘要、事件、提交和决定，接收侧逐字节核对受保护原件，数据库 complete 另核已提交事务及关联字段。无新增角色、表或直接授权。见 registered_OA、forward_preserves、approved_application。 |
| 4–5 | 候选、选择与保存核对准确估算档和披露。票据绑定估算证明，草稿记录已核验的截止时间。保存、送审、应用批准和封存在提交前复核票据期限及来源。应用批准和封存还核对原政策及工程裁定。DECIDED 中的批准和 APPROVED 均可明确放弃本稿批准，经 REVISE、重新选源、SAVE、SUBMIT 进入新轮次，原决定与应用可按原键查回。见 wrong_estimate、ticket_expires、ticket_alone_expires、changed_price。 |
| 6 | 操作键和封存业务去重键与根锁分开。先定位可读报价头，取得商业、审批、工程和估算计算来源，再按顺序锁估算草稿，最后锁报价根并核对预读标签。报价头变化回滚并重走事务。FSC 先取估算守卫再锁报价，头变化交外层整笔重试。见 real_EST_adoption、intake_and_owner_root。 |
| 7 | 同一事务锁旧头、旧计算关联、明细和估算展示来源。保留旧 DTO，同时单列主枝番、原接受摘要、完整计算行 FSC 管理号和明细关联，保留 null。旧档完整读取仍需全范围和金额权限，旧写请求未改。见 legacy_capture。 |
| W1–W4 | 比较正文、来源、整单与逐行金额、披露、条件和旧档，标明未保存正文。拒读清除正文、候选和历史，切旧单隔离在途操作。明确缺来源可同体重试或改稿，未知提交仍仅查原键。见 FormalQuoteBoundaries.spec.ts。 |

## 使用边界

- 入口为原报价页内的“正式报价 · 来源、审查和版本”、`api/quotations/formal` 及同一个 `FormalQuoteOwnerV1`。旧 API、原确认/签发、旧接受及转单入口仍只认识旧单号，不能写入正式版。正式根不写旧表或将旧状态冒充审批。通过 `CREATE.LegacyNo` 在同一事务持有旧头、计算和明细的读锁，核全范围和据点、业务员，再以原服务读出的 DTO 保留旧观察，包括备注与空值。它不是对旧报价的写者切换；不操作真实库。
- 部署要有租户、已登记 Scope、当前身份、`erp-quotation` 的 query 与各动作、组织范围和 Amount/UnitPrice 字段授权。普通读、历史、原键使用同一范围门。字段不足不能访问完整可写正文；独立 summary 返回 nullable 金额和 redactedFields，绝不把隐藏价替换为零。旧入口不新增字段，不新增权限豁免。
- 业务宿主注入 `IQuoteCommercialSourceV1`，在调用方同一 CP6Context、原生 PostgreSQL RC 事务下提供范围门、完整候选和锁后观察。模式须与受信工程运行模式一致。身份、租户、法人、报价、修订、准确正文和用途由报价侧组装；选择票据用 Data Protection 绑定主体、根、修订、权限、正文、完整观察、环境和期限。外部服务不得在持锁期间做远程 I/O。未配置来源时明确拒绝，Program 不注册测试宿主。REAL 要重查 BP 当前身份和经营据点，相关汇率依据走受信 `IQuoteFinanceContextV1` 和 FIN-FX 的同事务准确版本读取。报价本身单币种，不做跨币换算、下单或金融交易。
- 集成用例的 `DemoQuoteHost` 只在 CP6.Tests 注入，模拟商业候选、BP、单位、币种、税、价格及审批方决定输入。模拟价格具备独立引用、证明、客户、产品、币种、数量窗和适用期，改价写者与采用者共用事务级锁。演示工时价不在产品实现中。真实权限、租户、Scope、数据库、加密原结果、工程政策/裁定、报价方规则与决定接收都必须生效。未把模拟审批当成真实审批流程部署。

## 命令与恢复

1. `CREATE` 允许不完整草稿；候选须明确选择，`SAVE` 绑定准确来源。行 ID 保持独立，复制准确版创建新根和新行，清空审批、价格选择和估算。正式版不能修改；`REVISE` 建后继草稿并保留历史。报价文本按 NFC 处理；数量、单价为规范十进制串，整数定点精确运算，先按行净额 HALF_EVEN，再据其算税和含税额。隐藏小计仍计入总额。
2. `SUBMIT` 记录冻结的 OA 提交，固定 `Main.QTN / ERP_QUOTE_REVIEW / QUOTE_DRAFT_REVISION`。审批业务方可从提交原结果取得提交原文；`ApprovalBusinessEvidenceV2` 接核对、决定政策、人数和撤回。`WITHDRAW` 仅生成撤回请求。接收端 `RECEIVE` 只收标识，回读并解析准确 OA 原件，不接受浏览器提供决定或批准布尔值。通过、驳回或撤回都要另行 `APPLY`，形成应用原件，应用流按同一 submissionId 与固定业务方单元映射。收据接收使用原结果核实原字节。没有自动签发、创建订单或自动向外投递。
3. `SEAL` 在业务写入前重核准确来源、审批人与证据、工程及估算。I07 查询绑定报价、要约、真实客户、指定行、数量、日期、产品和整单摘要；按产品单政策头和报价单裁定头，不把某行裁定默认为其他产品许可。不同产品无法证明共同覆盖时明确拒绝。无 EST 不造 Usage。存在 EST 时核 v2 原件、客户与产品、档位、披露、假设全集及现行控制；按准确版本去重采用，在同一事务写 I03，只有显式指定旧引用、更正键、原摘要与理由才做 I05。内容摘要不包含后生成的采用回执。FSC 使用内部 `HoldExactAsync` 取得准确关系、明细、现行报价头和 EST 原事实两个证明，不签行业认证。
4. 复用 Main 原结果账和事务内根锁登记，输入和结果加密，只追加。先查当前授权下的原操作，再按锁内业务键找已封存同一意图。后者返回 NO_CHANGE，保留当前头，不追加 EST Usage。新意图再走强标签、资格、批准和最终同事务复核。已确认的序列化回滚重试整笔，提交不明只按原主体原键回读。

## 页面恢复检查

| 入口 | 比较与失效 | 缺字段处理 |
| --- | --- | --- |
| 新建、保存、复制、后继、送审、接收、应用、撤回、封存 | 发前同步记录 UNKNOWN、identityStamp、原键、原正文和原 If-Match。按身份、旧单、请求序号、根与操作 UUID、动作、阶段、修订和强标签核对。写和原键恢复只向原主体回显原请求，比对正文及引用。普通读取不回显请求 | 必填项逐侧核对存在性和有效值，UUID 按值，修订须为安全整数。缺字段或不匹配时保留 UNKNOWN |
| 候选、选源、摘要、历史 | 候选及选择响应回显根、强标签和请求。对照候选不可变字段、准确产品和价格引用、工程主体与逐行金额。摘要只读，历史限定当前根和指定版 | 缺 Owner、版本、摘要、行或金额不放行。拒读不保留旧显示值 |
| 重挂、失联、显式回滚 | 重挂仅 GET 恢复；确认回滚可同键同体重试，改稿废止重试键；暂拒不被当作真实异体冲突 | 无确认不重发；换身份丢弃，拒绝原因用 i18n 展示 |
| 切换根、清空、切换旧单、读取当前版、摘要、历史、采用候选、增删或修改行 | reset / invalidate 与同步深度观察统一废止旧请求和选择；历史只读，按稳定行标识比较；摘要不回填草稿 | 身份、根、修订、版本或裁剪字段缺失不回填；未知请求不能被清空操作改写 |

## 第 1 轮验证记录

本轮隔离证据位于 `D:/CP6-test-artifacts/WP04-10/r1-20261222T163838Z/`。命令逐次通过本机重锁，PostgreSQL 18 仅用 55952–55999，单任务，每组上限 900 秒。日志索引为 steps.txt、checks.txt、assembly-inputs.txt 和 catalog-bytes.txt。

- 修复前核对原候选与合并点，报价服务、控制器、报价页和原测试输入相同。复用独立复核 `WP04-10-VERIFY/probe.log` 的 7 个失败断言及改价、锁序记录，按该反例写入正式测试。后端没有对原候选再构建。页面 web-red 复现 4 个原问题及新增的两项来源错配。另在 ticket-red 复现价格仍有效而选择票据在应用提交点到期，结果被错误接受。
- AllProjects.slnx 一次十项目 Release 构建，/m:2，314 个警告，0 个错误。后续只针对生成目录嵌入及到期反例、修复变更增量编译 Core 或 Tests，各次 0 错误。最终 Core 测试副本与编译输出逐字节相同。所有 .NET 测试通过 run-cp6-tests.py 加 --no-build、--jobs 1 运行。
- business 的 p001、p002、p003 分别通过 26、2、29 项，含原有报价 23 项、估算版本、权限、迁移及 WP1025、WP1113、WP1152 的代表路径。补正票据截止后，ticket-green 的 18 项正式报价 PostgreSQL 用例全过，覆盖原 17 项和新增 1 项。其余 40 项未改变规则、权限、迁移、估算和非报价业务输入，沿用 business 证据。去重 58 项通过，0 失败、0 跳过。
- generate 和 replay 运行仓内生成器，Core 目录只有本迁移记录与回执 complete 函数摘要变化，依赖目录不变。两次输出和提交内容逐字节一致，旧指纹一致。catalog 的目录与身份依赖两门 2/2 通过。后续票据期限修改不涉及迁移、目录或依赖输入。
- Vitest 本页 2 个文件 13/13 通过，含原有 5 项。vue-tsc --build 退出 0。web 通过后仅去掉新增 spec 末尾空行。浏览器按 gstack 的交互、DOM 断言、截图和错误检查方法，用原卡隔离 Playwright 脚本回放一次。模拟 HTTP 下核实摘要裁剪、封存只读、同正文不同税额和丢包后重挂只查回，1 次 POST、1 次恢复，见 browser.log 与 panel-demo.png。没有使用登录态或生产服务。
- 未运行全量、Actions、生产投递、真实组织审批、真实库迁移、发包或部署。原清单的责任划分和未验组合仍适用。没有替后继验收或登记目标关闭。

## 原候选验证和出口

隔离证据目录 `D:/CP6-test-artifacts/WP04-10/exec-20261219T175032Z/`。原 218 项和 21 项运行修订逐项定位见 `AC-EXIT.md`，4 个历史引用不计运行。下面只说明本卡贡献，不把所列区间的全部原断言等同于本次实跑。

- 逐步经 heavy-guard。十项目 Release 构建 `dotnet build AllProjects.slnx -c Release /m:2 --artifacts-path <隔离目录>/backend`；build2 是当前产品输入，316 警告、0 错。原 build1、pg1 16 项不重复计数。其后仅改测试夹具，build3、build4、build5 增量重编，各 0 错；最终 build5 238 警告。没有迁移或生成目录变更。
- `dotnet test CP6.Tests/CP6.Tests.csproj -c Release --no-build --no-restore`，复用隔离产物、PG18 单实例，过滤 FormalQuote、EstimateVersion_WP0409 的产品采用和 FSC 两项、App_receipt_、App_intake_、ErpPermissionAttributeTests。pg2 为 53 通过、1 失败、0 跳过；唯一失败的 EST 双守卫联验在 pg5 通过，按组统计 53+1。pg2、pg3、pg4 原件保留，依次定位产品助手只留前六字符、法人修订已推进、先计价后换客户使费率选择失效。改用六字符检索、当前租户的真实修订，并在费率前绑定客户。未改拒绝断言，未放宽检查。
- `node ./node_modules/vitest/vitest.mjs run src/views/erp/quote/FormalQuotePanel.spec.ts` 5/5，`node ./node_modules/vue-tsc/bin/vue-tsc.js --build` 返回 0。npm 脚本未解析本地工具的两个失败日志保留，不算用例。browser1 的仓外 Vite 库产物引用了不存在的 Node 全局对象，未触达首个控件。dom1 离线复现，修正隔离打包参数后 dom2 挂载成功。panel-flow 在独立 Chromium 页面用模拟 HTTP 输入完成一次交互回放：摘要隐藏金额、封存只读、按行对价、写请求丢包后刷新仅查询原键，1 次 POST、1 次恢复，见 panel-flow.log、panel-demo.png。
- 生产价格、税、外汇、真实组织审批投递和真实迁移均未运行。前端通过正式接口交互，浏览器夹具只用隔离演示数据，不代表上线或全站验收。没有运行全量测试或 GitHub Actions。

| 关联原 AC 或修订 | 本卡实现及用例定位 | 仍需另验 |
| --- | --- | --- |
| 001–020、077、191–193 | FormalQuoteOwnerV1、FormalQuoteStoreV1；legacy_capture、exact_selection、service_exact_owner_price | 旧库全量迁移、独立客户决定和协商后接受历史 |
| 021–035、125–132 | QuoteApprovalParticipantV1；submission_identity、approved_application、intake_and_owner_root | 全流程宿主投递、真实组织配置、复杂评审拓扑、跨系统重放 |
| 036–052、133–134、182–190 | FormalQuoteRulesTests、price_replaced、price_writer、service_exact_owner_price、real_EST_adoption | 非演示汇率和税源、完整真实组合与订单承诺替代 |
| 083–084、114–116、161–162、167–168 | current_gate、confirmed_abort、FormalQuotePanel.spec.ts | 跨域撤权和延迟、全角色组合、全链故障注入 |
| 194–197 | 工时服务实接 I07，真实条件验证依据限 WP05-62；报价方不得放宽本次技术失败 | CUSTOM_MAKE 全链、条件文件及其后继消费 |
| COM-FSC-FACT-GUARD-EXTENSION、COM-EST-QTN-V2-DECODER | FormalQuoteEstimateV1、FormalQuoteOwnerV1.Facts 和 real_EST_adoption | 准确格式、批量签发及下载 |
| 其余、H06/H07 修订 | 保留原合同、现行门和后继；不生成接受或订单事实 | 下表后继及组合验证 |

| 直接后继 | 本卡不替代的责任 |
| --- | --- |
| WP04-11 | 正式签发、清单、客户决定、接受更正与 H06；订单分配经其到 WP04-12，非直接边 |
| WP04-24 | FSC 真实模板及格式版本 |
| WP04-25 | FSC 采用双守卫、原件签发与下载 |
| WP14-02 | CRM 入站、转化和商业交接联验 |
| WP14-03 | 报价订单、需求释放与计划转单联验 |
| WP14-06 | 财务原义务、退货纠正与关账联验 |
| WP14-08 | 跨域撤权、Unknown、迟到与恢复联验 |
| WP14-09 | PostgreSQL 旧写者、真实迁移与回退演练 |
