# WP07-01 采购申请人工与计划来源接收

## 开工与原验收边界

Main 的 DEV-2 以 `CP6-EXEC` 领取 `codex/wp07-01`，起点为 `d94f0a5b47d5ad3dfebd2fd7f40a57cad9e1f31e`。直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP04-02 及递归前置与拆分余卡共 16 项均为 DONE，含 WP02-13b。DEV-1 的互斥资源为 `Main:engineering-release`。本卡持有 `Main:PUR-PR-01`、`Main:purchase-request` 和原卡列出的五个文件。

原 scope 要求人工权威解析后的真实 Draft 头、修订、行、Root、Share、Assignment、Command 同事务落库，CP22 接收保留原 SourcePortion、原摘要及逐份映射，并提供原 slot、当前源状态和 claim 参与者。正例为两种来源各自建单、同键同体恢复同一真实 PR。反例为拒绝数量差无来源建单、同料不同义务误合、跨租户、当前无权和未知提交换键重做。已提交原件可按当前披露权读取。

原 AC 来自 R3 `AC-REGISTER.json`（57 条）及 20 个具名分支和 10 个连续场景。审批、来源重组及转 PO 接续 WP07-02，规划侧真实转换接续 WP06-11，应付用途接续 WP07-08，旧库切换接续 WP14-09。WP04-02 的 AC039 在本卡承接采购建单时的 Supplier 用途，采用 I02 外层事务原件。

## 写代码前固定的不变量

| 不变量 | 在真实入口核对的证据 |
|---|---|
| 人工服务端解析当前主体、法人、基地、日期及逐行准确政策。计划只接收带真实参与者证明的原生 intake | 人工可选项、解析与建单，计划完整映射和权威缺失拒绝 |
| Scope、主体、原命令和自然键共同定位原件。已知同键同体恢复，异体冲突，未观察不证明无效果 | 两种入口并发、丢 ACK、改体、换键及按原 slot 读取 |
| 一条材料义务对应自己的来源。保留原命名空间、原摘要结构、完整载荷和精确数量 | 同一物料的不同 peg 分别保存，差量本身无法铸造来源 |
| 头、不可变修订、行、根、叶、分配、伙伴用途、原结果与审计共同提交 | 末行和参与者后段失败均回滚，原件只读恢复 |
| 当前授权覆盖租户、主体、对象、动作及字段。权限变化保留原件，只改变当前可见范围 | 新写、重放、两种查询、当前状态、claim 分别检查，撤销后复查 |
| 原 slot 和当前状态分开，claim 只在调用方同一原生事务中对准确整叶执行 CAS | 过期版本、竞争及调用方回滚 |
| 已知序列化中止按原键整笔重试，耗尽返回 503 TECHNICAL_RETRY。提交结果不明只查原键 | 两种来源的 40001、耗尽及原键查询 |
| 页面依据各数据所需读权展示。权限版本变化清缓存，写前核可写性，再保存原键 | 冷启动原键自动查询，前置失败退避，确定性拒绝只清匹配键，网络及 5xx 保留 |
| 旧入口按实际范围登记。迁移只为本卡对象授予业务角色所需权限，运行锁限本域及明确参与者 | main 前滚、最小来源只读角色、旧 PR 审批生成查询与权限反射回归 |

## 合同、写者和出口

原始登记表的 SHA-256 为 `04f60a9db8a200ef9c96c988228c5f0a2eee23fb466cdef021fe28e45b7427d6`。本轮原件目录为 `D:/CP6-test-artifacts/WP07-01/exec-20261201T163232Z/`。其中 `source-receipts.json` 保存 30 份输入的位置、字节数和摘要，以及 57 条原 AC 的完整原文、10 个场景编号和适用修订。目录中的 `run.json` 按运行保存环境、源码提交、树和验证命令。账号、令牌和密码均不进入报告。

WP04-02 的伙伴 AC039 交给 PR 的采购部分已接入。真实 `BpUseParticipant.EnlistAsync` 在 PR 自己的 PostgreSQL 事务中校验 `PURCHASE_NEW_SOURCE`、准确伙伴版本、Supplier/AP/Schedule/Payment 资格，保存来源用途。出现后段业务拒绝时一起回滚，恢复原命令不会第二次消费。AP 自身消费仍由 WP07-08 承接。伙伴 AC039 与采购申请 R3 的 AC-PUR-PR-039 各有独立含义。WP02-10 的 Main 原命令和事务栅栏、WP02-13/13b 的审计及当前披露合同均按已交付形态消费。

| 出口 | 当前权限与原件处理 |
|---|---|
| `GET /api/pur/pr/v1/options` | 已登录主体、有效租户、`pur-pr:query`、字段与对象作用域。仅返回该主体当前有效的法人、基地、业务日、写能力和计划依赖。 |
| `GET /api/pur/pr/v1/lookups/manual-create` | 检查主体、法人、基地、Draft 权和字段。返回当前政策版本的物料、单位、申请人、部门、技术、估价及供应商选项。受限选项遮盖值。 |
| `POST /api/pur/pr/v1/manual-source-authority/resolve` | 纯读。核对准确的 header、行选项 Ref 及目的，返回输入摘要、版本和截止时间。 |
| `POST /api/pur/pr/v1/requests` | 当前 `pur-pr:add`、读写字段、政策及对象授权。原主体、commandId 和 manualSubmissionKey 锚定事务。同体恢复，异体 409。 |
| `GET /api/pur/pr/v1/commands/{commandId}` | 原主体、当前读动作、原对象和字段。未观察到的原键只报告观测结果。 |
| `GET /api/pur/pr/v1/requests/{prId}` | 按当前租户与原对象部门、数据范围、字段读取真实业务号和不可变修订。页面支持 `?sourcePrId=` 精确打开。 |
| `POST /internal/pur/pr/v1/plan-intakes` | 指定 C02 服务 Bearer、issuer/audience、登记 client、租户、活动 jti 和采购主体。登记的原生 registry 与同事务 Firm/原份额/header 共同证明新效果。 |
| `GET /internal/pur/pr/v1/plan-intakes/by-request/{convertRequestId}` | 计划主体及原对象当前读权，返回原 slot 的真实 PR、映射和首个原生请求摘要。 |
| `POST /internal/pur/pr/v1/plan-intakes/by-source-allocation` | 纯读，按 allocation Ref、root 与 generation 查询同一原件。 |
| `POST /internal/pur/pr/v1/source-registry` | 纯读，验证当前法人/基地/分配、命名空间证据及原摘要后返回闭合的 registry cut 与 namespace observation。 |
| `GET /internal/pur/pr/v1/requests/{prId}/source-state` | 仅同一计划主体的来源 PR，另读当下叶状态、版本、数量和原份额。已提交 slot 独立保留。 |
| 同库 `HoldClaim` 参与者 | 要求同一原生 Serializable 事务、准确租户/主体/PR/叶、当前 `pur-pr:convert`、可写来源字段及已应用审批。整叶 FREE → PROTECTED 与 claim 凭证同语句 CAS，提交时检查授权截止时间。 |

来源页面每次新意图分别登记人工提交键与传输命令键。原键保存在当前身份的本地存储中。进入页面先查原命令，确认真实单据后才清匹配键。网络失败、可重试状态及 202 保留原键。撤权事件会清除已投影的资料。对外 11 个 HTTP 方法进入 Pur 权限反射 Owner 名单，五个服务入口使用指定认证方案。共同服务、FILE 提供者及 CRM 仓未修改。

| 既有写者与查询 | 采用边界 |
|---|---|
| `PurchaseRequestController.List/Get/Submit/Convert`、`PurchaseRequestService` 和原审批页 | 继续处理旧 `Pur_PurchaseRequest`、原审批绑定与原转 PO 调用。按既有业务号读取。此次新建页面使用有来源的 v1 入口，旧 API 调用保持基线行为。 |
| `PrGenerationService.GenerateFromShortageAsync` | PostgreSQL 原有 `PURCHASE_REQUEST_OWNER_REQUIRED` 栅栏继续有效，数量差本身无法创建新来源。 |
| `PrGenerationService.GenerateFromWorkOrderAsync` 与旧接口 `Create` | 继续在旧存储和原协议范围工作。旧 SourceRefNo、同料汇总或旧行均不能写入本卡 Root、Share 或 Claim。 |
| 计划 `IPlanToPrService` 的既有 Stub | 原调用方行为保留。新接收端只使用已登记的同事务计划参与者。实际 Firm→Converted 及替换旧 Stub 由 WP06-11 采用。 |
| 本卡 PostgreSQL 迁移 | 在 `cp6_main_owner_v1` 增量建表、唯一键、不可变原件和具体行锁函数。使用已有 Main journal 的 SELECT/INSERT 身份逐对象授予权限。技术授权栅栏复用既有根。业务登录只读来源，不能改政策、伙伴、旧 PR 或权限表。 |

计划原样采用 CP22 的 `PLAN_PO_CP18_OWNER_CURRENT_WIRE` / `1.0-proposed`。测试夹具取自归档包的 `CP19_R02_R03_PR_RELEASE_CONTINUOUS_NORMAL_DATA.json`，保留首个明确 PR 意图的原请求、registry、namespace、份额行原始 JSON 和上游 lineage 摘要。其原请求 SHA-256 为 `eda4f59bd38ac3457c1d796f063fed84163c89056bb77ddef3a63344f7d62a91`。原始传输摘要、材料义务集合的幂等比较、PR 修订内容摘要分别按各自合同计算。人工同料异义务分别生成根。计划各个 peg 独立留存需求 Ref、原行、映射证据、原量/原单位和准确有理换算。

## 原 AC 的逐条出口

状态按原工作簿整条验收判定。“部分”列出本卡实测的边界，下一列为剩余步骤的未完成任务。台账的卡级登记和目标验收读数见文末。

| AC-PUR-PR | 原验收及本卡覆盖 | 未完成接续与原因 |
|---|---|---|
| 001 | 人工授权建 Draft，真实 201、可见业务号、同键恢复和异体冲突 | 本卡验证 |
| 002 | 部分。原生计划请求建真实 PR、两个 peg、原键恢复 | WP06-11 负责计划端真实链接和以 SUCCEEDED 驱动 Converted |
| 003 | 未配置与无同事务证明分别拒绝，零 PR、零消费。页面显示缺失参与者 | 本卡验证 |
| 004 | 部分。相同分配换命令得到 409，原命令和自然键读回原 PR | WP06-11 负责计划 UI 展示同一链接及消费方未观察时的恢复 |
| 005 | 旧缺料差量入口已有栅栏，旧 PR 原件可读 | WP07-02 负责拆分、claim、转换完整闭环。WP14-09 负责实际旧资料分类 |
| 006 | 部分。技术依据约束已用于计划来源准入 | WP07-02 负责送审、转单阻断及技术事项页 |
| 007 | 业务修订 2 及原修订保留 | WP07-02 实现修订与并发更新 |
| 008 | 部分。建单保留份额、单位和估计。无业务修订 | WP07-02 验证修订时的份额与估价规则 |
| 009 | 估算、混合币种、单位和小计披露 | WP07-02 负责列表和估价汇总展示 |
| 010 | 部分。注册写入以同一事务回滚 | WP07-02 验证普通修订含受限字段的整笔拒绝 |
| 011 | 竞争修订 CAS 和当前行版本 | WP07-02 负责真实修订写者及冲突页 |
| 012 | 撤销时区分已执行、受保护及未知份额 | WP07-02 负责撤销与 PO 处置 |
| 013 | 送审事务冻结 Subject、Snapshot、Submission、Outbox | WP07-02 与 WP12-12 负责 PR 到 OA 路由采用 |
| 014 | 批准回执和 APPLIED 同事务写入 | WP07-02 与 WP12-12 负责决定应用 |
| 015 | 旧决定相对新修订成为 STALE | WP07-02 负责审批修订比较 |
| 016 | 缺前置回执保持 GAP | WP07-02 负责审批回执连续性 |
| 017 | 冻结 OA 撤回决定再转发 | WP07-02 与 WP12-12 负责原撤回协议 |
| 018 | 隔离未经验证的旧审批事实 | WP07-02 负责决定来源分类，WP14-09 验证旧数据 |
| 019 | 拆分预览及量守恒 | WP07-02 负责预览、授权和零写 |
| 020 | 真正拆分后叶谱系和父份额失效 | WP07-02 负责不可变子份额 |
| 021 | 重组修订复用各原份额 | WP07-02 负责重组写者 |
| 022 | 不相容的来源合并被拒绝 | WP07-02 负责跨头合并校验 |
| 023 | 保护中叶的整笔重组回滚 | WP07-02 负责重组和 claim 并发 |
| 024 | 重组后不承袭旧批准 | WP07-02 负责审批失效 |
| 025 | 按兼容身份分组并冻结 PO 请求 | WP07-02 负责转单预览与商业依据 |
| 026 | 缺商业依据时预览不可执行、启动零写 | WP07-02 负责转 PO 前置校验 |
| 027 | claim 消费和真正建 PO 同事务 | WP07-02、WP07-04 负责 PR 参与、PO 创建及消耗 |
| 028 | A 组成功、B 组 UNKNOWN 和全批待定 | WP07-02 负责转换分组恢复 |
| 029 | 批次恢复沿原键复用 A 组 PO | WP07-02 负责 PO 原结果与批重启 |
| 030 | 部分。准确叶在同库事务按版本保护 | WP07-02 与 WP07-03 负责 PR/RFQ 两个真实写者竞争 |
| 031 | 按已接受的 PO SourceDisposition 处理处置 | WP07-02、WP07-04 负责执行后处置和拒绝软释放 |
| 032 | 商业不兼容须分开形成 PO 组 | WP07-02 负责分组与预览 |
| 033 | 转换时依据应有的 QC 证据 | WP07-02 负责转单的质量政策 |
| 034 | 计划、工单、真实 PR、两个 PO 分组恢复的连续场景 | WP06-11、WP07-02 与 WP14-03 负责跨域供给与恢复 |
| 035 | 全写者清单中仅指定写者可产生专业事实 | WP07-02 与 WP14-09 负责后续写者全切面核对 |
| 036 | PLM 变化记录影响并阻断新效果 | WP07-02 负责对已建 PR 的后续影响处理 |
| 037 | 商业政策不可用时转换分组关闭 | WP07-02 负责商业配置与转单 |
| 038 | 未知转换量保留并守恒 | WP07-02 负责 PO 未知预算 |
| 039 | 同一审批事实重复送达只应用一次 | WP07-02 与 WP12-12 负责 PR 的审批收件箱 |
| 040 | 部分。缺计划参与者阻断新接口，已存原 slot 独立 | WP07-02 负责其他生产依赖门与审批、转 PO 的 Required/Fenced |
| 041 | 计划来源撤销与 intake 竞争的两个正式结果 | WP06-11 负责真实计划撤销参与者和赢家展示 |
| 042 | 补齐缺失 revision 后重放并推进连续链 | WP07-02 负责审批收件箱和回执链 |
| 043 | 释放保护和未知子份额后重组、保留旧 manifest | WP07-02 负责处置及重新分组 |
| 044 | 旧 PR 有证据前滚、关闭旧写者并保留历史 | WP14-09 负责真实切换，WP07-02 负责协议消费 |
| 045 | PO 响应重送仅记一次并推进原组 | WP07-02、WP07-04 负责 PO 正式结果及 PR 收件箱 |
| 046 | 冷启动经六种版本选择器、服务端解析再建单。受限和过期选项有独立展示，过期权威零写 | 本卡验证 |
| 047 | OA 双 CAS 办理与服务端 policyLocator | WP07-02 与 WP12-12 负责审批界面和真实路由 |
| 048 | 只提交商业选择 Ref 并在服务器冻结映射 | WP07-02 负责商业解析与 PO payload |
| 049 | 准确重建预览输入输出并复查摘要、授权和 heads | WP07-02 负责重组/转换快照 |
| 050 | 未绑定分组、一次绑定 CAS 和创建键恢复 | WP07-02、WP07-04 负责真实 PO 创建键 |
| 051 | 确认拆合生成唯一 PR-C 并返回所有结果头 | WP07-02 负责跨头重组 |
| 052 | 部分。相同日期的 REQUESTED 和 HARD、合法头及估计均按原件保存，错头零写 | WP06-11 负责计划页面投影，WP07-02 负责 UNKNOWN 送审阻断 |
| 053 | 部分。人工/计划新输入报告相互冲突的字段路径，零修订 | WP07-02 负责 EDIT_METADATA 替换用途及修订页面双字段提示 |
| 054 | 两次送审冻结不同完整修订字节和摘要 | WP07-02 负责提交原件与审批 |
| 055 | SC06 贯穿制造供给、采购根/代际及两组 PO | WP06-11、WP07-02 与 WP14-03 负责整链守恒 |
| 056 | 部分。原 PR 跨租户不可见，原键披露受今日字段权限制 | WP07-02 负责转换组的 recover 与对象读权验收 |
| 057 | 拆合产生不同结果头的 DRAFT、STALE 等审批轴 | WP07-02 负责多头重组状态与命令结果 |

原登记中的 20 个显式分支分别见 012、026、028、041–057，对应同一行所列后续卡。十组连续场景逐一核对如下。

| 原场景 | 已覆盖部分与剩余出口 |
|---|---|
| N01 人工→审批→拆单→两组 PO | 人工 Draft 与权威当前版本已测。WP07-02 负责审批后段。 |
| N02 计划 ACK 丢失 | 接收方返回 202、原请求及自然键可恢复。WP06-11 负责计划端完整恢复。 |
| N03 PR/RFQ 量竞争 | 准确叶 CAS 已测。WP07-02、WP07-03 负责两条真实消费路径。 |
| N04 旧决定 / 新修订 | WP07-02 负责修订与过期审批。 |
| N05 撤销 / 转换竞争 | WP07-02 负责处置与竞争。 |
| N06 旧证据不足 | 现有 PostgreSQL 缺料入口已栅栏。WP14-09 负责实际历史重建和前滚。 |
| N07 SC06 连续场景 | WP06-11、WP07-02、WP14-03 负责工单、PR、PO 与恢复。 |
| N08 多头重组 | WP07-02 负责预览时间线、跨头 CAS 及完整结果。 |
| N09 重复字段不变量 | 本卡覆盖建单时字段配对。WP07-02 负责修订时的成对约束。 |
| N10 对象/字段读取与恢复 | 本卡覆盖原命令和 Draft。WP07-02 负责转换批及各组。 |

R1 的 `DR-COM-PR-CP22-NATIVE-OWNER-ADOPTION` 正反分支在本卡验证接收方，WP06-11 接续真实调用方。 `DR-COM-PR-N01-AUTHORITY-VERSION` 的正、反、恢复在本卡验证请求定位及当前权威，审批至 PO 的连续链交 WP07-02。`DR-COM-PR-N08-PREVIEW-TIMELINE` 的正、反、恢复交 WP07-02 的多头预览。`DR-COM-RFQ-PR-SOURCE-STATE-ADAPTER` 的正反例交 WP07-02、WP07-03 的真实 RFQ/PO 处置。

## 最终验证与交接

产品候选为 `7b3693c1e4e44d45b1693c45a386116806efb9fd`，源码树为 `f73094428f67964653c744c6285202970dc6b2ff`。main 对照为 `d94f0a5b47d5ad3dfebd2fd7f40a57cad9e1f31e`，树为 `f65f8158ccb155fb081f6cbf3120c04aac5c33ea`。快照逐个校验 Git blob，包含根目录 `Directory.Build.props`，其 SHA-256 为 `646e5649625cfc386fbac2a9cbf6617d05319cb49002c4e152ae639a851bdd6e`。本卡包含一份 PostgreSQL 前向迁移。

全量在已提交候选运行一次。使用 .NET SDK 10.0.404、Release、锁定还原、同一 artifacts-path 和 PostgreSQL 18 回环隔离实例。前端在 .NET 后执行。所有业务数据和计划参与者均为 SIMULATED，真实计划侧接入、投产政策数据和部署由所属卡接续。

| 运行或对照 | 源码 | 结果 | 原件与 SHA-256 |
|---|---|---|---|
| final-dotnet | 候选 | 总数 172，通过 171，失败 1，未执行 0 | `final-dotnet/results.trx` · `6239ce14bf8c21495856977875db606c07709b7fbcef355cc07c27a4db4da8d5` |
| final-relational | 候选 | 总数 7，通过 6，失败 1，未执行 0 | `final-relational/results.trx` · `5f7ce6ee8796eaeae1db99c29376fbd08a706f0938f78cb8111e125dba6291f1` |
| final-vitest | 候选 | 总数 3827，通过 3824，失败 3，待执行 0 | `final-vitest/vitest.json` · `a6e2544c3da48c00034a873f1e64a7fb54777ce0e93ccb838d788a2ee89a9ed0` |
| final-type | 候选 | 退出码 0 | `final-type/output.log` · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| final-vite | 候选 | 退出码 0 | `final-vite/output.log` · `c3ecdf8933e39c4906f5b168a99fb998547cf95bf1d4cf02b32d1642d701832b` |
| base-dotnet | main | 总数 1，通过 0，失败 1，未执行 0 | `base-dotnet/results.trx` · `24e987faf52214932cd834c0483134d909819477230ec801a437be3d991728ad` |
| base-relational | main | 总数 1，通过 0，失败 1，未执行 0 | `base-relational/results.trx` · `40265cb17f3740750d3e3469a71c5dbfc83b92e23bde0a9109694d3a7174ad1a` |
| base-vitest | main | 总数 11，通过 8，失败 3，待执行 0 | `base-vitest/vitest.json` · `f907917809a8d2b821792035b1300a50c9e4c6595693eec7f558f19f5fdc9f22` |

`full.py` 保存完整筛选式。普通回归覆盖 Pur 申请、审批 P0、生成、旧缺料拒绝、MRP/计划调用方、RFQ、伙伴 WP04-02 及 ERP/Pur 种子与反射。旧关系库审批、锁和数据范围在单独初始化的 PostgreSQL 18 实例执行。SQL Server 专用用例未运行。候选本卡用例如下。

| 不变量与正反验收 | 最终候选用例（共同前缀 WP07_01_） | 结果 |
|---|---|---|
| 人工完整事务、同料异义务、原键冲突和撤权后披露 | `Manual_authority_creates_one_draft_with_all_obligations_and_rechecks_disclosure` | Passed |
| CP22 原份额、原摘要、原 slot、批准后的整叶 CAS、回滚及最终截止 | `CP22_preserves_portion_digest_pegs_original_slot_and_transactional_claim` | Passed |
| 无来源、跨租户、缺参与者、错绑定及后段业务回滚 | `incomplete_sources_cross_tenant_and_late_rejection_leave_no_effect` | Passed |
| 两种来源的 40001 整笔重试、耗尽 503 及零残留 | `both_sources_retry_the_whole_transaction_on_40001_and_exhaust_without_partial_rows` | Passed |
| WP04-02 I02 真正入账，后段拒绝时回滚，重放不增凭证 | `purchasing_enlists_I02_supplier_receipt_and_rolls_back_later_line_rejection` | Passed |
| 真实提交后丢 ACK，202、原键恢复、换键 409、人工 HTTP 201/200 | `after_commit_loss_returns_unknown_and_recovers_only_the_original_for_both_sources` | Passed |
| main 前滚、原 PR 与原命令、原授权、最小业务登录的全部出口 | `forward_from_main_preserves_old_facts_and_allows_minimum_source_reader_login` | Passed |
| 归档原生请求、registry 与 namespace、原份额及 lineage 摘要 | `CP22_archived_native_request_namespace_portion_and_original_lineage_digest_round_trip` | Passed |
| 两个独立连接并发同体创建，每类只提交一个 slot | `parallel_identical_manual_and_plan_requests_return_a_single_committed_slot_each` | Passed |
| 同日期不同约束及准确头权威，字段对冲突零写 | `header_authority_preserves_requested_and_hard_dates_and_identifies_mismatched_fields` | Passed |
| 跨租户查询、受限来源与过期授权零写 | `cross_tenant_originals_stay_private_and_expired_or_redacted_manual_authority_cannot_write` | Passed |
| 命名 Bearer、租户与当前令牌，原生接收及撤销后拒绝 | `machine_endpoints_require_the_named_bearer_trusted_tenant_and_current_token` | Passed |

两组 .NET 回归合计 179 项，177 项通过。本卡 PostgreSQL 用例 12/12 和 Pur 权限反射 4/4 均在最终候选通过。全量前端中本卡来源页面 9/9、既有审批页面 2/2 通过。

页面定向 `dev-web-projection/vitest.json` 检查原键冷启动、查询先于列表、退避、版本事件清缓存、确定性拒绝只清自己的键、临时失败保留、六种选择器和读写字段。最终候选全量报告可按 `PrSourceForm.spec.ts` 和 `PrApproval.spec.ts` 检索对应断言。

### 失败对照

| 运行 | 用例 | 对照结果 |
|---|---|---|
| final-dotnet | `CP6.Tests.ErpPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption` | PRE_EXISTING |
| final-relational | `CP6.Tests.DatabaseCompatibility.PermissionsRelationalTests.Production_data_scope_filters_real_purchase_requests_and_preserves_tenant_boundary` | PRE_EXISTING |
| final-vitest | `main.spec.ts / permission preload at application startup does not issue protected requests from login with a stale authenticated marker` | PRE_EXISTING |
| final-vitest | `main.spec.ts / permission preload at application startup retains preload on an authenticated workspace` | PRE_EXISTING |
| final-vitest | `StockQcOwner.spec.ts / [测试文件加载]` | PRE_EXISTING |
| final-vitest | `SpaceHomeView.spec.ts / Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存` | PRE_EXISTING |

逐项结果与两个源码树的原始错误见 `comparison.json`、对应 TRX 及 Vitest JSON。同一主线用例仅对照一次。

前端两树的诊断原文相同。`main.spec.ts` 的两个启动断言都未收到预期的调用，`SpaceHomeView.spec.ts` 读到词条键，`StockQcOwner.spec.ts` 因测试替身缺少 `createI18n` 在加载阶段失败。逐条原文在 `web-failure-details.json`。加载失败另外登记，未计作一个断言。

ERP 反射所列 19 个方法与 main 名单逐项相同。针对旧 PR 的原生部门范围断言在两树均期望一个当前部门对象并实际返回空集。两树的堆栈均定位到 PermissionsRelationalTests 第 56、61 行。

### 工作区与原件

本地交付相对 `origin/main` 的完整统计包含产品实现、测试和本报告。

```text
CP6.Core/Services/Pur/PrIntakeWire.cs              | 207 +++++++++++++++++
 .../Pur/PurchaseRequestSourceOwner.Commands.cs     | 246 +++++++++++++++++++++
 .../Pur/PurchaseRequestSourceOwner.Queries.cs      | 245 ++++++++++++++++++++
 .../Services/Pur/PurchaseRequestSourceOwner.cs     | 209 +++++++++++++++++
 .../Core/20261201163500_PurchaseRequestSources.cs  | 147 ++++++++++++
 CP6.Tests/Pur/Fixtures/PrCp22Native.json           |  71 ++++++
 CP6.Tests/Pur/PrSourceMigrationPostgreSqlTests.cs  | 102 +++++++++
 CP6.Tests/Pur/PrSourceNativePostgreSqlTests.cs     | 144 ++++++++++++
 CP6.Tests/Pur/PrSourceOwnerPostgreSqlTests.cs      | 227 +++++++++++++++++++
 CP6.Tests/Pur/PrSourceRecoveryPostgreSqlTests.cs   | 192 ++++++++++++++++
 CP6.Tests/PurPermissionAttributeTests.cs           |  50 ++---
 CP6.WebApi/Controllers/Pur/PrSourceController.cs   | 119 ++++++++++
 CP6.WebApi/Program.cs                              |   2 +
 cp6.web/src/api/pur/prSources.ts                   |  39 ++++
 cp6.web/src/views/pur/PrApproval.spec.ts           |   3 +-
 cp6.web/src/views/pur/PrSourceForm.spec.ts         | 136 ++++++++++++
 cp6.web/src/views/pur/PrSourceForm.vue             | 211 ++++++++++++++++++
 cp6.web/src/views/pur/PrView.vue                   |  85 +------
 docs/development/evidence/WP07-01/DELIVERY.md      | 236 ++++++++++++++++++++
 19 files changed, 2561 insertions(+), 110 deletions(-)
```

登记的工作分支为 `codex/wp07-01`，Owner 为 `CP6-EXEC`，DEV-2 保留 active 供总控复核。远端与席位复核见 `candidate-workspace.json`、`delivery-workspace.json`。本地交付报告另作一次证据提交，其余文件按 Git blob 与上述候选相同。最终提交及其 `git diff --stat origin/main...HEAD` 由 `delivery-workspace.json` 记录。发布、Actions 和真实库迁移均未执行。

本地脚本 `scripts/check-workflows.mjs` 的交付提交记录为 `workflow-audit.json`，包含两侧工作流的事件、路径和依赖。新功能与交付证据均走本地验证。

收尾时按 Git blob 逐个复核候选的 18355 个源码对象和基线的 18340 个源码对象，两份快照相对各自 Git 树均为零差异。见 `verified-source-trees.json`。

隔离库已停止后，从其新建只读副本提取人工与归档 CP22 各一份实际提交记录，包含传输请求原字节、journal 结果、修订摘要、份额、原来源、审计和出站计数。提取只执行 SELECT。原件为 `native-receipts.json`，SHA-256 为 `b177e643e6119f5c334bbbbbef935deac104204010e4c81c9271a295bd07ec2b`。

- MANUAL `PR3-20261201-0001` 为 DRAFT，有 2 个叶份额、0 条本域出站记录，持久命令结果为 SUCCEEDED。
- PLAN `PR3-20261002-0001` 为 DRAFT，有 2 个叶份额、1 条本域出站记录，持久命令结果为 SUCCEEDED。

旧关系库回归首次启动时，Windows 子进程持有 pg_ctl 输出管道。测试尚未启动即停止该隔离实例，改用独立日志文件和新夹具目录后执行选中用例一次。原始记录为 `relational-bootstrap-recovery.json`。

从席位登记至证据封存的有效历时为 6842 秒，含编译和等待验证。封存时间 2026-12-01T18:26:35.008521+00:00。C 盘本轮临时目录已回收，55471–55479 无监听，本轮相关残留进程为 0。见 `cleanup.json`。提交前的产品候选和提交后的交付分支均用 `git status --porcelain` 核对，空输出保存在工作区记录。

## R1 复核返工

总控复核原交付为 FAIL，三项阻塞在本节处理。DEV-2 以原 Owner 和分支接续，旧交付和全量记录保留为历史证据。

R1 产品候选为 `01f05ff1047f7a75c78a383406e86b3e78cf1c88`，源码树为 `ccac5ab063681620868311045ec47b17b4e896b5`。R1 原件目录为 `D:/CP6-test-artifacts/WP07-01/exec-20261201T211951Z-r1/`。最终交付提交只补此报告，提交号和工作区状态由同目录的 `handoff.json` 记录。

### 三项改动与验收

| 复核项 | 改动与用例结果 |
|---|---|
| 机间声明与 Swagger | PrSourceController.cs 第 47–64 行将五个机间动作移出 ApiExplorer，第 80–89 行逐字核对 tenant_id 和 jti 与各自的小写 D 形 GUID。逻辑对齐 EngineeringIntakeControllerV1.cs 第 65–75 行。工程入口未抽取或改动。签名 Bearer 定向验证两类声明的大写、带花括号与 N 形均返回 403，PR、journal、计划消费均为零。规范声明通过，创建 201、重放 200，撤销令牌后为 403。 |
| Pur Owner 豁免 | PurPermissionAttributeTests.cs 第 74–138、168–222 行使用 MVC 动作描述校验完整路由及动词。11 个 Owner 动作、5 个匿名机间动作和 6 个 ApiExplorer 可见动作分别精确比对。旧 24 个写入口保留原贴点、oracle、计数及重复检查。负向自测 OwnerHttpIdentity_RejectsUnregisteredEndpointsOnSameMethod 使用同方法新增 HttpPatch 与接受 DELETE、OPTIONS 的 AcceptVerbs，断言遗漏这些身份时登记检查抛错。 |
| 计划自然键观测 | PurchaseRequestSourceOwner.Queries.cs 第 158–165 行先按当前可信租户及调用主体定位 slot，再返回原件或观测。PurchaseRequestSourceOwner.cs 第 195–207 行供两种查法共用六字段响应。用例确认自然键未命中返回 200、NOT_OBSERVED、provesNoEffect=false。命中后与请求键查询的持久结果逐字段相同，撤权后保持拒绝。 |

自然键采用 PUR-PR-01 R3 第 132、140、259–260、386–387 行及 CP22 ACCEPTED_OWNER_WIRE_EXTRACTS.md 第 19–26 行。CP22 ACCEPTED_OWNER_WIRE_SCHEMAS.json 第 111–113、655–685 行要求包括 convertRequestId 字符串在内的六字段闭合响应。自然键请求未携带 convertRequestId，因此在未观察结果中用全零 D 形 GUID 表示无可返回的命令 ID，queryRef 为自然键查询路由。这个值不参与原命令定位，创建仍拒绝空 GUID。请求键未命中继续回显请求键，命中分支返回实际原命令。两条查询使用当前披露授权，观测结果不证明无效果，也不授权换键写入。

机间及自然键组合用例为 `WP07_01_machine_endpoints_require_the_named_bearer_trusted_tenant_and_current_token`。负向自测与原反射用例在同一份 TRX。原合同、工程参考实现的行号和摘要见 `contract-receipts.json`。

### 定向复验与原件

| 运行 | 通过／执行 | 原件及 SHA-256 |
|---|---:|---|
| .NET 10.0.404 Release，隔离 PostgreSQL 18。本卡 12 项、Pur 权限反射 5 项、总控 C# 探针 1 项 | 18／18 | `r1-pg/results.trx` · `f35d0092cba223498370be853f64383c924958995595bdf266736080216c751c` |
| 总控 Vue 断线恢复探针 | 1／1 | `r1-self-web/vitest.json` · `852741bd23725ae40144dc7a3d2009913fc1850e79990033a85074262623117e` |

总控脚本 `CoordIndependent.cs` 和 `CoordRecovery.spec.ts` 按原字节放入同一候选源码快照。C# 用例 `Coord_independent_allocations_for_same_item_commit_separate_prs_and_originals` 再次验证同物料两项独立计划分配各得一个真实 PR，四个原键或自然键查询各回其原件。Vue 探针再次验证第一次读单断线后重进按原键恢复，创建 POST 总数为 1。两个探针的原路径、摘要和零字节差异见 `candidate-source.json`。

本轮按返工卡仅执行上述定向验证。编译与测试复用同一 artifacts-path，模拟业务数据使用回环隔离库。验证结束逐个复核 18355 个 Git blob，差异为零。C 盘临时目录已回收，端口和进程清理由 `cleanup.json` 记录。

证据封存于 2026-12-01T21:34:04.913167+00:00。DEV-2 保持 active 并移交总控复核。

## R2 计划原件查询的范围不变量

R2 窄复核指出自然键查询在查键前缺少当前范围授权。本轮核对发现，计划请求键查询原先也先查键、后查对象读权。以下验收使用同一有效服务主体、同一可信租户和同一查询范围。

- 在查原键之前，按当前法人、基地授权和 grant 的部门复用 `Scope(write:false)`。已登记分配的源引用由租户内 registry 解析范围。闭合的自然键正文保留 R3 第 387 行的三个字段。两条查询均可用 URL 查询参数 `legalEntityKey`、`siteKey` 成对限定范围。授权以服务端 grant 为准，已登记自然键的归属还须与指定范围一致。
- 裸请求键没有法人和基地。它只在该主体当前通过范围门的法人、基地组合内查原件。已绑定范围失权或可读组合为空时，两种查询在查键前都返回相同的 404。找到原件还须按原创建人和原部门再过对象级范围门。
- 对未观察结果，只要同一主体在所查范围内仍有当前无法披露的历史部门或范围，就统一返回 404。该检查与本次查找的键无关。调用者仍可读回当前有权的已知原件。能观察该范围时，未命中返回原来的六字段 200 `NOT_OBSERVED`，包含 `provesNoEffect=false`。
- 范围撤销、恢复和查询均保留已提交的采购申请、命令与计划消费。验收分别比较自然键和请求键在失去法人／基地、失去组织读权时的 404 响应正文，并复核恢复后的原件和观测结果。

### R2 改动与定向验收

| 位置 | 处理 |
|---|---|
| `PrSourceController.cs:52`、`:57` | 两条计划查询接收可选的一对法人、基地参数。自然键正文和请求键 URL 均兼容原调用。 |
| `PurchaseRequestSourceOwner.Queries.cs:161`、`:190`、`:209` | 由本租户的来源登记或当前授权确定查询范围，先用原 `Scope` 判定 grant 有效期、数据范围 1–5 和字段读权。只有该主体能观察所查范围的缺失时，才返回未观察结果。 |
| `PurchaseRequestSourceOwner.cs:174`、`:195`、`:215` | 计划查询按可信租户、主体和已授权的法人／基地组合查 slot。命中后读取原命令时再次验证原创建人和原部门。人工请求键沿用原查询分支。 |
| `PrSourceRecoveryPostgreSqlTests.cs:26`、`PrSourceReadScopePostgreSqlTests.cs:14` | 复用同一签名服务凭据夹具，通过两个控制器动作比较状态码、正文和业务行版本。 |

新用例 `WP07_01_plan_original_queries_require_current_site_and_department_for_both_keys` 对应下列验收。

| 同一计划主体的当前范围 | 自然键和请求键的实测结果 |
|---|---|
| 基地读权撤回或到期，主体仍可读另一基地 | 原键、缺失键均为 404 `NOT_FOUND`，剔除 `traceId` 后正文逐字节一致。请求键显式指定仍有读权的另一基地时，可观察该基地的缺失。 |
| 主体移出原部门，或授权记录改到可读部门而原件仍在旧部门 | 裸查询与显式限定法人、基地的查询均满足同一 404 断言。 |
| 恢复法人、基地及原部门读权 | 两个键读回同一持久原件。两种查询未命中均为 200 `NOT_OBSERVED`、`provesNoEffect=false`。请求键回显原查询 ID，自然键返回全零 GUID。覆盖数据范围 1–5、同一分配不同代际和未登记分配。 |
| 已提交后反复撤权、恢复和查询 | 对比 10 张采购业务表、命令记录及计划消费凭证的行版本。业务行零写入，计划消费仍只有创建时的 1 次。 |

### R2 验证原件与交接

产品候选 `417db5a1b9ddc0b98abe6736af281506dfbfdf5d`，源码树 `588d4505201f9f85c50450bf766423f022fb4a78`。原件目录 `D:/CP6-test-artifacts/WP07-01/exec-20261201T215352Z-r2/`。

| 验证范围 | 通过／执行 | 原件及 SHA-256 |
|---|---:|---|
| .NET 10.0.404 Release，PostgreSQL 18.6。本卡 13 项、Pur 反射 5 项、总控 C# 原探针 1 项 | 19／19 | `r2-pg/results.trx` · `01c5d1cad0ef3040a704d27afcad8fb7dccb68ac22aa26e6ee4a3091ea9c0498` |
| 总控 Vue 原探针，首次读单离线后按原键恢复，创建 POST 一次 | 1／1 | `r2-self-web/vitest.json` · `174adeeda7200298bdb7aabc6d177d85b7c7423329dec990f39e6d537de73fba` |

两份探针取自 `coord-verify-20261201T205322Z`，逐字节一致。C# 探针验证同一物料的两个独立分配生成各自的 PR，两种键均读回各自原件。测试跳过数为 0，本轮只执行表内用例。锁定依赖与 Release 构建记录在 `r2-restore`、`r2-build`。测试辅助方法第 153 行按固定表名列表核对行版本，构建记录 EF1002 告警，租户值使用绑定参数。

隔离 PostgreSQL 使用回环端口 `55475` 与本轮 `permission-consumption-r2-pg` 夹具。验证后逐一回读 18356 个 Git blob，差异为零。C 盘临时目录已回收，监听、属主进程和 `postmaster.pid` 均为零。与 R1 对比，机间鉴权方法、五个隐藏路由属性、既有范围判定、原件及未观察响应实现、Pur 反射测试均逐项一致。摘要见 `verification-summary.json`，回收见 `cleanup.json`。

最终交付提交仅补本报告。DEV-2 由 CP6-EXEC 保持 active，等待总控复核。最终 HEAD、树及空的 `git status --porcelain` 见 `handoff.json`，远端与席位回读见 `workspace-verified.json`。

## R3 恢复查询的不变量

本轮在 DEV-2 接续 WP07-01，只改计划原件的请求键和自然键恢复查询。R2 的“其他范围有不可读历史就拒绝缺失观测”已由总控 R3 规则取代。审批及转 PO 仍由 WP07-02 承接，规划侧真实转换由 WP06-11 承接。

- 机间凭据、查询动作和字段读权先于查键。调用方显式指定法人、基地时，先验证该范围的当前读权。无权时，命中与未命中均返回同体 404。通过后只在指定范围内找原件。
- 对两种恢复查询，只有当前范围及原件对象复核均通过才能披露原件。缺失与不可读命中共同返回六字段 200 `NOT_OBSERVED`。请求键查询回显本次请求键，自然键查询使用全零 GUID。其他基地是否有历史原件，不影响本次观测。
- `NOT_OBSERVED` 只表示调用方当前不可观察，`provesNoEffect=false` 保留已提交事实。PUR-PR-01 R3 第 523、534 行要求按当前对象读权披露，防止跨范围暴露原件是否存在。显式无权的范围请求统一返回 404。恢复查询采用 CP22 已交付的 200 观测合同，隐藏不可读原件，并允许既有只携带请求键的 GET 继续恢复。该观测不给予换键或重新创建的权限。
- 已提交命令以同键再次 Receive 时，写入口仍须通过原件权限检查。组合验收逐字节比较两种键的隐藏命中与真实缺失，核对恢复读权后读到同一原件，并核对查询及同键写拒绝前后的业务行版本和计划消费次数。

### R3 改动与验收

产品改动限于 `PurchaseRequestSourceOwner.Queries.cs:164` 的计划恢复查询。在请求键或自然键查找前统一检查字段读权，第 195 行沿用现有当前范围判定。显式范围无权直接返回 404。自然键的登记归属进一步限定可读基地，查找只读取本租户、本主体、可读范围内的 slot。只有原件对象复核产生的 `404 NOT_FOUND` 汇入缺失观测。两种情况使用同一份已有响应实现。已删除其他历史原件参与本次缺失判断的查询。[R3 对象读权](<D:/CP6-archives/consolidation-20261010/commercial-cache/pr/R3/PUR-PR-01_采购申请与审批_前后端开发Spec_v1.0_R3_DRAFT.md:523>) · [R3 跨范围错误](<D:/CP6-archives/consolidation-20261010/commercial-cache/pr/R3/PUR-PR-01_采购申请与审批_前后端开发Spec_v1.0_R3_DRAFT.md:534>) · [CP22 请求键调用与 HTTP 200 校验](<D:/CP6-archives/consolidation-20261010/root-planning-cache/plan-po-cp22/members/PLAN_PO_R3_CP18_OWNER_QUERY_HTTP_DESIGN.cs:8>) · [六字段观测合同](<D:/CP6-archives/consolidation-20261010/root-planning-cache/plan-po-cp22/members/ACCEPTED_OWNER_WIRE_SCHEMAS.json:655>)

| 验收情形 | 对应用例与结果 |
|---|---|
| B 有权，A 从未创建过原件，或 A 创建后已撤权 | 总控 `Coord_readable_site_missing_request_survives_revoked_site_history` 在两次状态下用同一主体、同一 B 请求键访问既有 GET，均为 200。B 的显式请求键及已登记自然键查询也均为 200。业务行版本相同，计划消费只有 1 次。 |
| 两种键的真实缺失与不可读命中 | `PrSourceReadScopePostgreSqlTests.cs:19` 的组合用例保留入库前的响应，在 A 撤权、授权到期、原部门失权及授权部门与原部门分离时用同一键再查。固定时钟下比较完整六字段 UTF-8 字节，包括 `observedAt`、`queryRef` 和 `convertRequestId`，均一致。请求键回显本次键，自然键用全零 GUID。 |
| 显式范围与原件恢复 | 同一用例第 87 行比较显式 A 无权时命中与缺失的 404 正文，仅移除 `traceId`。如果显式范围可读但原件部门不可读，两种键得到同一未观察合同。A 恢复读权后两种查法均读回同一持久原件，覆盖数据范围 1–5。 |
| 不可读命中后同键 Receive | 同一用例第 125 行使用原键和原正文重放，得到 404 `NOT_FOUND`。重放前后 10 张采购业务表、命令记录及计划消费凭证的行版本相同。PR 数和消费次数均为 1。 |
| 当前可读基地为零 | `PrSourceReadScopePostgreSqlTests.cs:174` 的新用例验证，具有凭据、查询动作和字段读权的裸请求仍可得到 200 观测。无凭据为 401，缺字段读权或查询动作为 403。各自的命中、缺失以及显式与裸查询均满足同体断言。 |

`PrSourceOwnerPostgreSqlTests.cs:48` 的测试夹具支持注入固定观测时钟。正常调用继续使用系统时钟。与 R2 对比，写路径文件、原件读取与响应生成、机间控制器、wire 及 Pur 反射测试的 Git blob 均一致。Release 构建中的 EF1002 仍在 R2 已复核的固定表名测试辅助方法（本轮第 266 行）。

### R3 验证原件与交接

受测产品提交 `ef4bb69a85fbc71ba6ce8726d39dab7305b1a80c`，源码树 `0d04ab95a23ebfa511ee06432935d8f81ae7d15e`。原件位于 `D:/CP6-test-artifacts/WP07-01/exec-20261201T224802Z-r3/`。

| 验证与原件 | 通过／执行 | SHA-256 |
|---|---:|---|
| .NET 10.0.404 Release，PostgreSQL 18.6，卡内 14 项、Pur 反射 5 项、总控 C# 探针 2 项。[TRX](<D:/CP6-test-artifacts/WP07-01/exec-20261201T224802Z-r3/r3-pg/results.trx>) | 21／21 | `117e966d6b2e6abf2bc31ef6f7eda6c98ab2ae9ad1ad5089a3c43cb55d44fb48` |
| 总控 Vue 断线恢复探针，重新挂载后按同一请求键读单，创建 POST 共 1 次。[Vitest JSON](<D:/CP6-test-artifacts/WP07-01/exec-20261201T224802Z-r3/r3-self-web/vitest.json>) | 1／1 | `ae387899f12c2977d1e4586e9a6a9a3363b061cb512086c20f198719ed65a2e1` |
| 跨基地探针在两次查询之间创建 A 原件并撤权，保留控制器返回的正文。[跨基地响应](<D:/CP6-test-artifacts/WP07-01/exec-20261201T224802Z-r3/mixed-site-result.json>) | 1／1（计入 .NET 合计） | `ed433d5738094529bf30b53f9bab63666a74bea2af131ab1bc17605581ef0b05` |

三份探针与复核原件逐字节一致，来源及摘要见 `candidate-source.json`。本轮仅运行表中定向用例，跳过 0 项。PostgreSQL 使用回环端口 `55475` 和 `permission-consumption-r3-pg` 夹具，锁定依赖、构建与测试共用同一份候选快照。逐个回读 18356 个 Git blob，差异为零。隔离实例已停，临时目录已回收，端口监听、所属进程和 `postmaster.pid` 均为零。

最终交付提交仅补本报告。DEV-2 由 CP6-EXEC 保持 active，交接提交、树及空的 `git status --porcelain` 见 `handoff.json`。远端基线与席位回读见 `workspace-verified.json`。

## R4 零可读计划范围

按 PUR-PR-01 R3 第 523、534 行，机间凭据、查询动作和字段读权通过后，若主体当前可读的法人／基地集合为空，请求键和自然键均在查键及自然键归属取交集之前返回同体 404 `NOT_FOUND`，结果与键是否存在无关。

此条取代 R3 记录中的零范围 200 预期。主体仍有任一可读范围时，沿用 R3 的原件披露和缺失观测合同。原 AC 002／004 中的计划侧结果消费接续 WP06-11，审批及转 PO 接续 WP07-02。

### R4 合并与修复

DEV-2 从 R3 交付 `460522f523e8c9a034f77d3ea93b44a7437a3afd` 执行 `git fetch origin`，再用 `--no-ff` 合入 `origin/main@24a6d213d1b33fc0f14bd3b5e2d2a415fda186e3`（WP05-33，#1362）。独立合并提交为 `820c958109512e7468049a592479a9c229b2d092`，实际合并树与 `git merge-tree` 预检一致，无冲突。`CP6.WebApi/Program.cs` 自动保留双方的服务注册。父提交及树见 `merge.json`。

产品修复提交为 `54b46003f5f6feffd7fcfa1b9d0dc9d8319c53de`，受测源码树为 `f03a8189970bfdd15b0ad382d09cb259ffc5751e`。两种查询在 `PurchaseRequestSourceOwner.Queries.cs:171` 先判断初始可读范围集合，再处理自然键登记归属。这是相对合并提交的唯一产品代码改动。初始集合非空且与登记归属的交集为空时，仍走原有 200 观测分支。

| 验收条件 | 定向结果 |
|---|---|
| 凭据、查询动作和字段读权有效，初始可读范围为零 | `PrSourceReadScopePostgreSqlTests.cs:209`、`:224` 分别覆盖全部基地撤权，以及基地授权有效但未获部门范围。请求键和自然键分别查命中、缺失，裸查询与显式查询均返回同体 404。缺凭据、缺字段读权或缺查询动作各自的拒绝断言通过。 |
| 零范围，原件创建前后使用同一组键 | `CoordNoReadableScope.cs:16` 在创建前、创建后、显式撤权范围各保留 4 个响应。12 份响应均为 404 `NOT_FOUND`，剔除 `traceId` 后字节一致。查询前后业务行版本相同，唯一一次计划消费来自合法创建。 |
| B 仍可读，A 有不可读历史原件 | R3 跨基地探针中，同一 B 请求键在 A 有无历史时均返回 200 `NOT_OBSERVED`、`provesNoEffect=false`。卡内第 19 行的组合用例继续验证两种键的不可读命中与真实缺失同体、恢复后读回原件，以及同键写重放拒绝且没有新增 PR。 |

### R4 定向验证与交接

原件目录为 `D:/CP6-test-artifacts/WP07-01/exec-20261202T002910Z-r4/`。使用 .NET 10.0.404 Release、回环 PostgreSQL 18.6、端口 `55475` 及独立 `permission-consumption-r4-pg` 夹具。四份复核探针逐字节复制到合并后产品快照，各执行一次。

| 验证或原件 | 结果 | SHA-256 |
|---|---:|---|
| 卡内 PostgreSQL 14 项、Pur 反射 5 项、总控 C# 独立分配、跨基地、零范围探针各 1 项。[TRX](<D:/CP6-test-artifacts/WP07-01/exec-20261202T002910Z-r4/r4-pg/results.trx>) | 22／22 | `e7a048f4e09a30c16a72c569bf4501461d371224955aa0c21e8e6be72ca90e4c` |
| Vue 原探针验证首次读单离线后按同一键恢复，创建 POST 一次。[Vitest JSON](<D:/CP6-test-artifacts/WP07-01/exec-20261202T002910Z-r4/r4-self-web/vitest.json>) | 1／1 | `65e8cf6c261ab731b28da49cd0ce0343c82f21486d3e1b28d0a891d369ddc65e` |
| [零可读范围控制器响应](<D:/CP6-test-artifacts/WP07-01/exec-20261202T002910Z-r4/zero-readable-result.json>) | 12 份同体 404 | `b46158d1f317fff386f5ec05647b232cf53107a2ad3337a1f9b02ae9d7ddb962` |
| [跨基地控制器响应](<D:/CP6-test-artifacts/WP07-01/exec-20261202T002910Z-r4/mixed-site-result.json>) | B 同键前后均为 200 | `8b66a64bf544d35ab9168af3074761c28512005a3b9372adb5ac62316416f419` |

本轮仅执行上述定向验证，跳过 0 项。验证后逐个回读 18368 个 Git blob，差异为零。隔离库已停止，C 盘临时目录已回收。端口监听、所属进程和 `postmaster.pid` 均为零，见 `cleanup.json`。

最终交付提交只补本报告。DEV-2 由 CP6-EXEC 保持 active，等待总控复核。交付 HEAD、源码树及空的 `git status --porcelain` 见 `handoff.json`，远端与席位回读见 `workspace-verified.json`。

WP07-01 R4 READY-FOR-REVIEW

## 总控独立复核

交付候选为 `eb19c58d101a6d4c6ea5958c6b1e16e836141398`，候选树为 `544260ef51290cb57f570ffb3afec75e7d1651aa`。产品提交 `54b46003f5f6feffd7fcfa1b9d0dc9d8319c53de`，产品树 `f03a8189970bfdd15b0ad382d09cb259ffc5751e`。发起台账登记时，远端主线仍为 `24a6d213d1b33fc0f14bd3b5e2d2a415fda186e3`，已在 R4 以 `820c958109512e7468049a592479a9c229b2d092` 合入。

| 轮次 | 结论与后续 | 回执原件 | SHA-256 |
|---|---|---|---|
| 1 | **FAIL**。机间凭据声明规范化及隐藏路由 IgnoreApi 不足。Pur 权限反射按方法名豁免。计划自然键未命中缺少 NOT_OBSERVED。由 R1 返工。 | [coord-verify-20261201T205322Z](<D:/CP6-test-artifacts/WP07-01/coord-verify-20261201T205322Z/RECEIPT.md>) | `e96fab2d307d20a45ad5f89b50b37ccd72958b032637e10c6223824968edafeb` |
| 2 | **FAIL**。机间声明和 Pur 反射已修正。撤回原对象读权后，自然键命中返回 404，未命中返回 200，响应可区分原件是否存在。由 R2 返工。 | [coord-verify-r2-20261201T213818Z](<D:/CP6-test-artifacts/WP07-01/coord-verify-r2-20261201T213818Z/RECEIPT.md>) | `7a1ae61e088313652eb7009f52c3b5ab11754fd1f558f2604d6197bcf92b727c` |
| 3 | **FAIL**。R2 的统一 404 误挡 mixed-site 恢复。B 基地仍可读时，A 基地不可读的历史原件会把同一 B 缺失请求由 200 变成 404。由 R3 返工。 | [coord-verify-r3-20261201T222403Z](<D:/CP6-test-artifacts/WP07-01/coord-verify-r3-20261201T222403Z/RECEIPT.md>) | `c7b8d54afd03ae52330b9acfd21baa3a0a9cf12714243f1b71195525cdaa93ed` |
| 4 | **FAIL**。主体零可读法人／基地时，裸请求键和自然键仍返回 200 NOT_OBSERVED。总控定向 .NET 21/22，Vue 1/1，零范围探针失败。由 R4 返工。 | [coord-verify-r4-20261202T001118Z](<D:/CP6-test-artifacts/WP07-01/coord-verify-r4-20261202T001118Z/RECEIPT.md>) | `219ae4d3f66037d622c9741d498a5d57d2e3d80e8146dfb61fb867fa03a6f9ad` |
| 5 | **PASS_WITH_NITS**。零可读范围探针的 12 份响应同体 404。B 仍可读时，A 不可见历史不影响 B 的 200 NOT_OBSERVED。恢复读权后读回同一原件，撤权期间同键写重放被拒。合体 .NET 26/26（含 WP05-33 预约 4/4），Vue 1/1，跳过 0。合并树及 Program.cs 双方服务注册一致。测试编排先用系统 Python 3.8，启动测试前修正哈希接口，结果核对用 UV Python 3.14，各组实际测试一次。 | [coord-verify-r5-20261202T004328Z](<D:/CP6-test-artifacts/WP07-01/coord-verify-r5-20261202T004328Z/RECEIPT.md>) | `7edbf9a2a566c6ebe2e83d41a568fb7ffef1cd8aff3385acdbaed94c91ef6789` |

执行侧初版唯一全量及其逐项主线失败对照见「最终验证与交接」。R1–R4 本地返工分别通过 .NET 18/18、19/19、21/21、22/22，Vue 各 1/1，原件见各轮定向验证。总控 R5 源码回读及隔离结果见回执中的 TRX 和 Vitest JSON。

## 有效时间与预算

初版采用 [handoff-verified.json](<D:/CP6-test-artifacts/WP07-01/exec-20261201T163232Z/handoff-verified.json>) 的 `elapsedSeconds`，计 6842 秒。返工以每轮恢复登记到交付原件封存为有效区间，含执行侧编译和验证等待，轮间总控复核与等待未计。

| 返工 | `resume.json` 的 `updated_at`（UTC） | `handoff.json` 封存（UTC） | 实际秒数／入账秒数 | 原件 |
|---|---|---|---:|---|
| R1 | `2026-12-01T21:19:57.214292+00:00` | `stamped` = `2026-12-01T21:34:38.170633+00:00` | 880.956341／881 | [恢复](<D:/CP6-test-artifacts/WP07-01/exec-20261201T211951Z-r1/resume.json>)、[交接](<D:/CP6-test-artifacts/WP07-01/exec-20261201T211951Z-r1/handoff.json>) |
| R2 | `2026-12-01T21:53:57.701151+00:00` | `utc` = `2026-12-01T22:20:46.114076+00:00` | 1608.412925／1608 | [恢复](<D:/CP6-test-artifacts/WP07-01/exec-20261201T215352Z-r2/resume.json>)、[交接](<D:/CP6-test-artifacts/WP07-01/exec-20261201T215352Z-r2/handoff.json>) |
| R3 | `2026-12-01T22:48:15.285555+00:00` | `utc` = `2026-12-01T23:07:10.145059+00:00` | 1134.859504／1135 | [恢复](<D:/CP6-test-artifacts/WP07-01/exec-20261201T224802Z-r3/resume.json>)、[交接](<D:/CP6-test-artifacts/WP07-01/exec-20261201T224802Z-r3/handoff.json>) |
| R4 | `2026-12-02T00:29:28.415675+00:00` | `utc` = `2026-12-02T00:40:34.890744+00:00` | 666.475069／666 | [恢复](<D:/CP6-test-artifacts/WP07-01/exec-20261202T002910Z-r4/resume.json>)、[交接](<D:/CP6-test-artifacts/WP07-01/exec-20261202T002910Z-r4/handoff.json>) |

本卡累计 11132 秒，L 预算 28800 秒，余额 17668 秒。计划累计 741681.051 秒，登记关闭卡 99 张。

## 台账登记与生效

WP07-01 在 [PR #1363](https://github.com/GTX537/CP6/pull/1363) 登记卡级 `DONE`。PR #1363 合入受保护 main 并核对远端同时包含交付候选和本次台账提交后生效。实际远端合并 SHA 以总控 PR 回执为准。DEV-2 仍由 CP6-EXEC 持有，状态为 active。

PostgreSQL 前滚迁移 `20261201163500_PurchaseRequestSources` 已在隔离环境验证，历史 PR 原件和最小登录已核对。生产采用与实际迁移仍待正式批准。[合体迁移原件](<D:/CP6-test-artifacts/WP07-01/coord-verify-20261201T205322Z/migration-history.json>)

PUR-PR-01 保持 `PLANNED`。原 AC 001、003、046 按隔离 PostgreSQL 与前端模拟验证登记 `PASS`，其余 54 项为 `NOT_RUN`。20 个具名分支中的 046 复用同一已验证证据，另外 19 个分支、10 个连续场景及 6 项完整必需修订均为 `NOT_RUN`。

`completion_audit` 将未执行项按五个主责任卡登记。WP06-11 负责计划接入，WP07-02 负责修订、审批、重组与转单，WP07-03 负责 RFQ 联验，WP07-04 负责 PO 联验，WP14-09 负责旧资料和切换。每条 AC 的联合责任见「原 AC 的逐条出口」。
