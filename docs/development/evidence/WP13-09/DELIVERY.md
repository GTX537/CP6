# WP13-09 固定空间交付

## 丙段固定交付与按原号续办

从 `b0d2882d883c01bd1ee8170f78b26762ef2bae1e`（#1601）接续。以下补充乙三 R1。生产未装配独立签发、撤销、保护和发送者，首次可固定原件，登记后等待批准。内部续批、停止沿用乙三，页面不代发。WMS 尚无“确认未收到”的已提交证明读口，交付只支持原号核验，拒绝重发。归档缺口、超时、403、404 均不算无效果。没有迁移，不改旧发布、库存、L 写者、Runtime 和 current。

### 入口和原结果

- `GET deliveries/{id}?view=progress` 在封存站点、完整目标、outbox 和操作历史均可证时才以 `current: null` 表示未登记。未带 view 的原 GET 仍以 404 隐藏未登记。checkedAt 是本次在库核实进度的数据库时点，不代表仓库签发时间。当前动作按权限和阶段取交集。登记动作只指准许提交核对，独立批准、最终有效窗和保护由原写事务决定。
- `POST deliveries/{id}/resume` 只接受 attemptId、正 Int64 修订 expectedAttemptRevision、step、contextRef、reason 和单一 Idempotency-Key。修订可沿用原 GET 的 JSON 整数或无前导零的十进制文本，入账统一为文本。当前只放行 QUERY_ORIGINAL。每次新的核验，即使同一结论，也追加一个核验修订。WMS 原件可用性与历史阶段分列。不可核实时保留上次已证事实，只能核对原号。
- `GET operations/lookup` 分 SOURCE_DELIVER 的 `source-delivery:{publicationId}:{targetId}` 和 SOURCE_DELIVERY_RESUME 的 `source-resume:{deliveryId}:{step}`。两者均按当前读权，同号同体回最初决定，异体 409。续办只存原核验结论、修订与摘要。完整 WMS 事实在当前 GET 核读门后披露，不返回仓库个人命令或强标签。
- 不新增存储。Main 日志按租户、Owner 和 operation_id 唯一。DeliveryResume 由操作域、目标及键定位，DeliveryStep 由交付、尝试、选择修订及步骤定位，均由规范 JSON 的 SHA-256 前 16 字节取 UUID 定位，读回再核对象、原文、摘要及结果。不同键命中同业务槽时只登记别名，核同一上下文，原因可变。查回重放对应修订的已提交事件，避免排队、等待和采用互相覆盖。与事件同交的操作账分别记 RequesterId 和 HandlerId，不含仓库命令正文。事务号随审计保存，排除本事务及保存点暂存的记录，提交回调重查事件、步骤账及原键账。

### 逐入口权限与锁

下表在乙三 R1「逐入口权限和锁次序」四种身份、公共项及下文甲乙逐表清单上叠加。模式均需 USAGE，读表 SELECT，函数 EXECUTE，SHARE 和 SHARE ROW EXCLUSIVE 表锁另需 UPDATE。无新增数据库函数、表、豁免或额外授予。普通登录按组获得权限，带恢复标记的源库及目标控制权只给恢复身份。

| 实际入口 | 从宿主到最后一步 |
|---|---|
| 交付进度、登记原查、续办原查 | PrivacyRestoreAdmissionMiddlewareV1 读 pg_catalog.pg_database，执行 current_database()、shobj_description(oid,text) → 会话、cp6_authentication_v1 和 IAM 当前 model:read → Space Serializable 租户、版本、模型、DesignV1 站点 → 乙三交付 GET 原件、历史、events 与 Main 日志 → 权限和会话末检。进度另核完整封存、两项发布权和 clock_timestamp()。续办原查另读 cp6_main_owner_v1.operations 的原请求、原结果、对象、actor、audit_json、xmin，使用 pg_current_xact_id_if_assigned()。已有仓库结果同样走 Location/query、Warehouse/query、全仓读门及已采用库位检查。GET 不写 HTTP 审计。 |
| 登记与续办同键 POST | 同一准入、会话及读门。控制器前后强制记录 public."Space_AuditEvent"，需 public USAGE、INSERT 和 cp6_cp936_length_v1(text) EXECUTE。开始审计失败未办理，结束失败按原号查。已有原结果不重取写权、发送批准或 EI。 |
| 新登记 | 同一宿主、Started、原查 → 站点与 source:publish、model:publish → 乙二无来源或配置来源两行的 Main 写根、当前性、写者、批准和末检 → 延迟约束及提交 → 结束审计。 |
| 新续办 | 同一宿主、Started、原查、站点和两项写权 → Main Owner RC 认证根、PhysicalSite 公共图、原目标和全仓读门、交付咨询锁、修订重读。若无已办步骤则释放 → 独立 WMS Location/query 只读原号及 EI 会话 → 新 Main RC 按前述相同顺序取头、比较步骤和修订。仅胜者 INSERT delivery_events 的 tenant_id、delivery_id、attempt_id、revision、event_id、kind、body，按 require_transport() 内层核原日志、激活与尝试。步骤和键使用 cp6_main_owner_v1.operations 的 tenant_id、owner、operation_id、actor_id、contract、state、input_bytes、input_sha256、result_bytes、object_ids、audit_json 列 INSERT，触发 before_change()，另用 pg_current_xact_id()。重核写入和当前动作 → 一次提交 → 结束审计。异键关联不二次观察。 |
| WMS 原号及办理边界 | 原号核验按乙三“仓库按原号查回”及“当前性前检”列的 Location 图 SHARE、全仓门、EI 咨询锁和 intents 行锁、映射及批次只读。部门范围 2–4、CREATE 父级及物理站点三表按乙三对应条件清单。仓库本人从 /wms/location 进入原入口，持乙三“仓库办理”另列的写权。Space 不申请这些办理权限。 |

### 页面回执比较与原号去留

| 比较位置 | 核对项 | 缺字段处理 |
|---|---|---|
| 首发与续办的直接回包和原查 | 同一 matchesOperation，原身份、站点、模型、封存版、发布、目标、deliveryId、rawSha、操作域、原键、原请求摘要。首发核原件及消费定位，续办再核 attemptId、原修订、步骤、意图和新修订。 | 意图与结果分别用 Object.hasOwn，非空字段、合法 UUID、正 Int64、有限数字，缺一侧、两侧同缺及缺 no-store 均不清键。 |
| 最新进度 | 读服务当下动作和阶段。WMS 复用仓库计划与回执判定，逐项核定位、成员、映射、语义、写集、确认与前检。核验时间可变，原请求及封存定位不变。 | 不完整、跨对象或倒退时丢弃，禁止凭未知状态重发或推定晋升。 |
| 生命周期 | 会话按身份、站点、模型、发布、完整目标、交付和操作种类分槽，封存另槽。发送前取页面锁、重读服务器头和本地记录、保存 UNKNOWN。失答和刷新都先查原号再读进度，不自动重发。只读查回无需锁，清档、重试或结束须持锁并核原存档。 | 原号 404 不能单独证明未登记。仅同一身份随后读到匹配的进度，才显示该交付的编号。换站点、模型、封存件、页签、撤权或卸载作废在途序号，换身份按会话规则清理旧身份记录。 |
| 草稿与确认 | 新稿只在显式提交时分配键。明确回滚可改稿。查无且进度未出现原操作时，可按原编号、原内容重试，或再次查无并确认后仅结束本机这条记录。两种出口都先复查原号和进度，已办就恢复原决定。改稿、结束、对象切换、重置、换身份和卸载均不把旧键交给新稿。 | 查无不等于未生效。复查失败、原件不符、同号异体或进度不可读时保留记录。取消结束不清号，迟到登记仍由进度反映。重试本次回滚不能证明此前未明的请求也已回滚。 |
| 首次登记引用 | 进度只向有当前读权的首次登记人返回首次登记的上下文与适配器引用。再次登记表单仅展示本人收到的引用，不带出办理原因。 | 未披露时不沿用上次的展示。引用缺项、空白或超长时不接受该进度。 |

### 状态、经办人和下一步

| 事实 | 谁能办理 | 可验证的出路 |
|---|---|---|
| 加载、空态 | 当前读者等待读取，具备发布权者核完整目标 | 只在服务明确可登记时提交。区分尚无记录和 404。 |
| HOLD_OWNER_GATE、授权失效 | 申请人核对，独立批准方补批准 | 未配置来源保持等待，由来源负责人接入。确认过期返回 409 SOURCE_DELIVERY_AUTHORIZATION_INVALID 和 reauthorize。重授后显式新尝试，旧号仍答等待。 |
| QUEUED、ACCEPTED_PENDING、PAUSED | 原人按乙三受控入口认领或续批，完整权限的接手人可在认领前停止 | 202 只表示排队。没有公开的续批和停止路由，页面提示原流程，不代办。 |
| 已认领未明、UNKNOWN、INCOMPLETE | 原人或有当前整目标权限的接手人按原运输号查询 | 缺少已提交未收证明时显示“等仓库核实”。请仓库核实原编号或修复归档，再查同一尝试，不换前检、原件或键。 |
| REDISPATCH_SAME_CONTENT | 预留给有独立批准的原请求人 | 现无未收证明，服务不列此步，强行请求 412。无证明时保持原保护。 |
| RECEIVED、OPEN、PREPARING、READY | 仓库本人核前检和当前动作 | 从仓库库位页核原件。失效重核，不能把收件当采用。 |
| STOPPED、SEALED_NO_EFFECT、RELEASE_PENDING、确定拒绝 | 原人申请新批准，仓库本人核原封闭和释放 | 停止不复活。仓库未提供 REJECTED 原件，不由 Space 构造拒绝。 |
| APPLIED、CONFIRM_PENDING、CONFIRMED | 仓库原经办人核原确认 | 采用与确认分别显示，Runtime 待核，禁止再应用、重发或推断晋升。 |
| PARTIAL_LEGACY | 有权者查逐项差异 | 保留旧结果，仓库复核缺件，不能整包重做。 |
| 409、412 | 经办人核原操作或重新选头 | 区分同键异体、意图冲突、暂时阻断与旧修订。不自动发送。 |
| 撤权、换身份、不可见 | 新身份重新进入 | 撤下敏感展示，旧身份未决记录不能移交，接手仅从服务器取原件。 |
| 明确回滚 | 原经办人重试或改稿 | 登记和续办写入前的读门连续四次遇到 40001 或 40P01，答 503 TECHNICAL_RETRY，未办理。按原编号和原内容重试，结束后改稿换号。提交失答后的恢复查询不作此判断。 |
| 断线、超时、刷新、未明 503 或末审计失答 | 原身份先查原号和进度 | 查回原决定即展示。查无且进度可读、未见原操作时允许按原号重试或复查后确认结束。修订或可办步骤已变时不照旧提交，可结束查无的请求再核对新步骤。仅针对 Space 登记和续办，不重发仓库业务。 |
| 进度不可读、会话过期 | 当前用户恢复身份和读权 | 隐藏编号和操作，401 提示重新登录。网络恢复后刷新，权限问题由管理员核对。若进度已出现原号但原查仍缺失，请由归档负责人核对原账，不能结束或重发。 |

### 原验收与依赖

| 原验收 | 本段与沿用的路径 | 剩余出口 |
|---|---|---|
| PUB09–12 | 固定同一交付，登记原决定与最新头分离。续办同键同体重放、异体拒绝、不同键同槽关联、旧修订拒绝。 | 未证 2,000 个真实位置的全链路。 |
| PUB13–14、K06、K12、K-R2-04 | 按运输号查 WMS 原件，核完整 DELTA、写集、封闭和确认。复用乙三未改的仓库逐项核验、缺成员和历史部分成功。 | WP10-67 承接仓库确认未收证明和同内容重发，WP13-18 承接生产独立签发、撤销、执行保护与发送宿主。两项均未交付。 |
| PUB19–23 | 权限、换人、双连接、保存点回滚、失答恢复、审计失败、期限及迟到响应。 | 未做物理断网、操作系统掉电、真库迁移或全量回归。 |

原卡仍保留全部五条下游依赖。WP13-10 负责 Runtime 双流、唯一晋升，WP13-11 配合 WP10-51 负责停止后继与未选目标 KEEP，WP14-07 负责实际采用闭环，WP14-08 负责跨域撤权与恢复，WP14-09 负责前滚、旧写者切换和兼容回退。未按本段验证释放任何下游。

### 丙段 R1 验证记录

DEV-4 从 `64860f7ed0c27dafc4ad1be7638b5d63f4e3b40c` 接续，证据见 `D:/CP6-test-artifacts/WP13-09/g-20261230T164639Z/`。每步独立使用 heavy-guard，见 guard-summary.txt。此次只核未登记请求和相关回归。原页面用例第 413–429 行保留“切站点隐藏、原号不清、不自动发送、不直接另办”，补验回到原站点查无后，经本人进度核验可重试或复查后结束。

| 证据 | 实测 |
|---|---|
| red-build、green-build | 十项目 Release /m:2，两次各 316 个警告、0 个错误，编译后释放服务。 |
| pg-red、pg-green | PostgreSQL 18 隔离库，55952–55960，--no-build、--jobs 1。读门连续四次注入 40001，原登记、续办未给明确回滚码，进度缺首次引用，3 项均失败。修复后 3 项通过。原查仍 404 后同键同体重试并重放，只有一笔登记或一次核验。已提交后原查冲突仍报未明。本人、接手人、排队、停止、撤权分别核披露。 |
| pg-regression | 权限反射全类及序列化合同 47 项，隔离库空态与等待、并发、保存点与失答、末审计、撤权同体、普通组和个人命令边界 6 项。连同 pg-green 共 56 项通过，无失败或跳过。 |
| ui-red、ui-check、ui-probes、ui-final | 模拟 HTTP 的实际组件。首轮 37 项失败、116 项通过，修后 153 项通过。追加两项发现查回途中替换存档仍展示旧号、结束续办多查另一条登记。改为展示前复核存档，锁内只查选中记录。最终交付 89 项、封存 66 项全过，无跳过。 |
| types-final | 按 types.json 对交付和封存入口及依赖执行 vue-tsc --noEmit，退出 0。未做物理断网、浏览器端到端、全量回归、生产验证或真实库迁移。 |

### 丙段验证记录

证据根 `D:/CP6-test-artifacts/WP13-09/f-20261230T144324Z/`。DEV-2 逐步使用 heavy-guard。十项目 Release /m:2，red-build、probe-build、final-build 各 316 警告、0 错误，构建后释放服务。PostgreSQL 18 隔离库，端口 55471–55479，--no-build、--jobs 1、单组 900 秒。清单见 guard-summary.txt、test-results.txt 和各组 results/p001.trx。浏览器模拟接口与 PostgreSQL 宿主实测分开计。

| 证据 | 实际结论 |
|---|---|
| red-ab、red-c、red-expiry | 新续办未接入时四项返回 404。过期夹具首版 SQL 大括号被当作占位，改用逐字段访问后，延迟触发器内过期复现原 503，期望 409。 |
| green-a、solo-a | 可证空态与登记后等待通过，保存点和失答通过。并发冷启动的两个 POST 在默认 30 秒超时，单独复跑仍超时，隔离库记录权限根两次 40001。查无先在站点门内查原账，命中才读完整交付和仓库范围。新办理仍查原尝试和仓库权限。最终并发用例按实际页面先各查一次进度，两个 POST 同时发送，HTTP 超时按页面设为 60 秒。未证明冷启动 30 秒达标。 |
| permissions | SpacePermissionAttributeTests 全类 45 项，另 2 项核 Int64、额外字段拒绝及真实服务类型与前端样本互校，共 47 项通过。 |
| a-final | 4 项通过。双连接两键一次观察、重启两号查回、旧 HOLD 与 QUEUED 不混淆，保存点和 40001、失答，原登记同体 404 与激活回滚。 |
| b-final | 4 项通过。无未收证明只查不发，换人按原号核双成员 DELTA 和确认，重核乙三封闭与独立采用回执。 |
| c-final | 4 项通过。延迟约束内批准过期明确答 409 和重新授权。随机子键及撤权同体隐藏，末审计失答按号恢复，新增普通组进度及他人命令披露复核。 |
| regression | 4 项通过。原预览、预留、封存与原查，未配置来源同体隐藏，接手停止和新批准，认领回滚及失答。最终构建共 47 + 4 × 4 = 63 项，0 失败、0 跳过。green-a 中另有空态至 HOLD 的 HTTP 样本。无新增迁移，D 组不适用。 |
| ui-red、ui-green、ui-fix | 原页面无交付区。首轮封存与挂载 65 项通过，交付 31 项通过，最大修订在缺少 JSON 原数字上下文时失败。改用解析前按字段保留数字文本，新增同名内嵌字符串反例，交付 32 项通过。types-final 定向 vue-tsc 退出 0。 |
| ui-decisions、ui-current | 扩展回滚及拒绝矩阵首轮 19 项通过。切站点时在 Vue 分次更新属性之间误发一次旧目标 GET，修为同步作废并在微任务中按最新序号重读。修后交付 52 项、封存挂载及离页换人 2 项通过。另 63 项封存原用例被筛选，复用 ui-green 的通过记录；前端合计去重 117 项。 |
| browser-build、browser-check、browser-proof | 真实 Vue 组件，模拟 HTTP 回包。首次服务端计数为三次传输，按页面发起次数、业务键和正文重新取证，Chrome 断开响应前页面发起一次 POST，模拟服务器共收到三次同键同体传输。刷新仅 GET 原号再 GET 进度。gstack 另开隔离浏览器只读服务端等待状态。桌面、390 像素窄屏、独立接手截图见 desktop.png、mobile.png、handoff.png。浏览器断言通过后 gstack stop 返回 1，阶段退出码 1，单独复查两端口均无监听，见 browser-stop.txt。 |
| types-current、browser-build-final、browser-final、browser-resume-final | 切站点修正后重新检查类型与本地浏览器组件，均退出 0。首发断线和续办中途断流后刷新分别只发原查及进度两个 GET。续办仅一个 QUERY_ORIGINAL 请求，页面提示等仓库核实，无重发按钮。首发仍有同一原号同体三次传输，gstack 停止命令仍返回 1，独立端口复绑检查证明已释放。见 desktop-final.png、mobile-final.png、handoff-final.png、resume-final.png。 |

复用乙三 R1 证据 `e-20261230T114906Z/final-names.txt`。第 62–65、68 行为换版、暂停、仓库最小读组及旧部分采用，第 86、93、97–103 行为授权保存点、篡改与缺写集、迟到和撤组。只复用未修改的 WMS 原生决定核验、批准读取、历史及权限基础，不将这些记录计作本轮新 HTTP 通过。外部批准和保护应答在夹具中模拟，封存、存储、接收、WMS 采用、确认、原号查询、数据库冲突及回滚使用实际产品路径。浏览器不连接真实仓库，未执行部署、制品发布、真实数据库操作或 Actions。

## 乙三原字节运输和仓库原结果

乙三 R1 从 `fd49cb2661f9d35f72a7e888259720905595c594` 续接。以下说明优先于早期记录。正式宿主仍未提供 SOURCE_DELIVER 独立签发、撤销和执行保护，未注册可发送服务。不能用封存票、测试提供方、手填的引用或 OA 结果代替。只有隔离库装配了内部运输入口。丙段复核通过，整卡带限制登记完成。生产仍等待独立批准，未明交付只查原号，未开放同内容重发。

### 哪一份结果可以使用

| 入口或阶段 | 可证事实和下一步 |
|---|---|
| POST publications/{id}/deliveries、GET operations/lookup | 沿原请求和读门回不可变决定。旧键仍是 HOLD_OWNER_GATE，激活键仍是 QUEUED。普通后继草稿引起的模型行戳变化不影响该份封存。仍核正式指针、封存版内容和绑定、源前驱、原 cut、控制与重叠写者。正式版或前驱变化分别答 SOURCE_DELIVERY_REVISION_STALE、SOURCE_DELIVERY_PREDECESSOR_STALE。旧发布、仓库写者与控制阻断分别答 SOURCE_DELIVERY_LEGACY_BUSY、SOURCE_DELIVERY_WRITER_BUSY、SOURCE_DELIVERY_WAREHOUSE_BLOCKED。 |
| PublicationDeliveryTransport.DispatchAsync | 以已提交的 attemptId 和 expectedAttemptRevision 选择唯一队头。持有原始交付批准及撤销围栏，到提交前复核。先提交 CLAIM 并从队列排除，状态为 UNKNOWN，之后才分块调用 WMS ReceiveAsync。默认每块 65,536 字节，序号从 1 到总块数。整个请求共用原 WarehouseId、OperationId、PrecheckId、Alias、RawSha 和原字节长度。核整包 SHA 后只收一次。 |
| 激活 | 首次缺来源仍登记 HOLD_OWNER_GATE。激活已选批准但提交前末检确认过期或失效，回滚本次登记，答 409 SOURCE_DELIVERY_AUTHORIZATION_INVALID 和 reauthorize，重新授权后再办理。真正提交结果未知只查原号。 |
| 暂停、续批和停止 | 认领前原授权缺失、变更、撤销或过期记 PAUSED，其他可判明阻断保留具体原因。只有原请求人可认领或明确续批，续批须同一意图及定位、另一个未使用的批准并重核整目标。具有同租户、站点、目标完整当前权限的经办人都能停止 QUEUED 或 PAUSED。STOPPED 不复活。另起尝试须新键和新请求人自己的独立批准，先核旧停止事件及其日志，保留原槽、原字节及消费定位，拒绝此前激活和续批用过的批准号。 |
| QueryOriginalAsync | 认领后只按原号核对。具备上述完整权限的接手人可追加观察，不传发送批准。原仓库及运输号确定 Canonical，已有命令绑定先核操作号和摘要，显式指定的命令须是本人原件。未带号、无绑定时优先找本人提交的登记，别人办理也能核实已提交结果。最后在同一次 EI 会话中取当前前检和可办动作。未查到、不可读或原件不符均不能确认无效果。Space 不提交采用、封闭、确认或释放命令。 |
| GET deliveries/{id} | 原读门内按激活、事件和对应 Main 日志回读最新可证状态。修订随同一 attemptId 的事件递增，选择时同时核 attemptId 和 expectedAttemptRevision。originalResultAvailable 表示本次可核原结果。errorCode 区分失败，wmsResult 保留上次可披露的事实。未明只列 QUERY_ORIGINAL。没有原 Owner 的无效果重发证明，不列 REDISPATCH_SAME_CONTENT。412 须重新选择。 |
| 运输、采用和后续 | RECEIVED 单独表示收件。OPEN、PREPARING、READY 保留原阶段，PARTIAL_LEGACY 单列。只有完整 APPLIED 能报采用，CONFIRM_PENDING 只等原仓库确认。SEALED_NO_EFFECT 要有原封闭证明，RELEASE_PENDING 单列。当前 WMS 决定表只含 APPLIED 和 SEALED_NO_EFFECT，无可据以填 REJECTED 的确定业务拒绝。403、查无、超时和断档均不生成拒绝或新键。迟到结果不能覆盖新修订，已证采用不得倒退。 |

**跨 Owner 核验。** Space 保留原封存快照、生产者请求与意图、清单与完整成员摘要，复用原 WMS `wms-intent-v1` 语义。WMS 将运输表、收件日志、原信封、原前检和计划按仓库、站点、目标定义、来源、完整成员、依赖、映射、前驱、摘要逐一比对。核执行意图、原命令、决定日志、保护引用、Canonical 和 ExecutionId。引用必须符合对应 Owner、非空 ID、规范版本和摘要。采用回执以 WMS-MASTER-01 为权威，原顺序逐行核 SourceId、LocationId、Mapping 操作号、Action、Effect、LocationEtag、BinDigest、NativeDigest，重算 WriteSetDigest 和引用摘要。用同次批次的 members.actual、native、result 及映射基准复核，目录后续变化不改原回执。缺项、改写或序号矛盾不采用。前端显示、resume 与刷新留丙段。

仓库命令原文仅由 WMS 的本人原号入口披露。交付事件和 Main 交付日志分列 RequesterId 与 HandlerId，命令只存 CommandRef 的 OperationId 和 Digest，查回按仓库、Canonical、语义和执行号核登记。非本人观察标为“非本人，不披露”。公开 GET 不带命令引用。交付只传当前动作名，不带命令、执行修订、步骤对象或仓库强标签。precheckStatus 单列最后一次前检，失效为 STALE，next 为空，允许的放弃入口单列。已决定为 NOT_REQUIRED，确认或释放按原决定办理。旧观察不代替仓库当前权限及写前复查。

### 乙三逐入口权限和锁次序

以下按运行身份分配。每个模式要 USAGE，读取要 SELECT，使用内置或业务函数要 EXECUTE。下表的表锁用 UPDATE 取得，FOR UPDATE、FOR SHARE 要 SELECT 和至少一列 UPDATE。各身份只叠加本行涉及的公共项和条件项，不给交付读组仓库办理权限。表名未注明模式的业务表在 public 下。HTTP 从认证前开始，内部服务由可信宿主给出当前身份，均在最后一次等待后复核相应的权限。

| 身份 | 从入口到决定点的权限、锁和数据 |
|---|---|
| 交付 GET | 先过下表的恢复准入、会话、IAM，要求 space:model:read。GET 不写强制审计。Space Serializable 内读 Space_ModelVersion、Space_Model 和 DesignV1 站点配置，按下文「原件和历史读取」的清单加读 delivery_activations、delivery_observations 和 Main 日志。operations/lookup 只回原登记。deliveries/{id} 查已排队尝试另读 delivery_events。已有仓库观察时，在同一事务再过 Location/query、Warehouse/query、全仓库位和物理站点门，读原 definitions、仓库关系、锚点及已采用的全部库位，最后核权限和会话。不走 Location 公共图、EI 会话、源批准或仓库写事务。 |
| 源端认领、续批、停止、查回选择和追加观察 | 各开 Main Owner ReadCommitted，取认证根，按文末 PhysicalSite 清单先锁业务图 SHARE ROW EXCLUSIVE，主数据图 SHARE，核 space-site/query 范围 5 与菜单 900 的 model:read、source:publish、model:publish。认领、续批按下表的源当前性检查取锁。停止和查询走交付原件、定义和全仓读门，不取发送批准。交付头按租户与 deliveryId 取 pg_advisory_xact_lock(hashtextextended(...))，再核队头、代次与修订。选择查询不写事件。其他转移须 delivery_events 七个非默认列 INSERT、Main operations 的 INSERT 和触发器内层读权。提交前重核本次事件与动作。内部调用不经过 HTTP 审计。 |
| 仓库按原号查回 | Location/query 的 Main Owner 只读业务路径，认证根后取 Location 业务图、主数据图 SHARE，核全仓读门。按运输号读 cp6_wms_adoption_v1.deliveries、intakes，按已有 Canonical 和原定义核归属，读 cp6_wms_space_target_v1.definitions、prechecks 和 cp6_main_owner_v1.operations 的原收件、命令、执行与决定。打开 EI 会话先以环境、沙箱、租户、ADOPTION 和 Canonical 取 pg_advisory_xact_lock(bigint)，再对 cp6_execution_v1.intents 取 FOR UPDATE（授 UPDATE(revision)），读 bindings、actions 和 cp6_wms_adoption_v1.decisions。未决定时走当前性前检。采用后读全部库位、mappings、cp6_space_bin_v1.batches 和 members。只核已提交事实，不写 EI，不取 WF_AUTH 租约，无需接收、采用或发送批准。 |
| 仓库办理 | 认证根后 Location 两张图均 SHARE ROW EXCLUSIVE，过同一全仓读门。写事务读 cp6_scope_authorization_v1.environment、调用 writers_ready()，对 fences 的 WF_AUTH 行 FOR UPDATE，末检租约。新收件取 Target 咨询锁，核原定位及前检、Warehouse/space-receive 和独立批准，再开 EI、写收件。仓库命令按 Canonical 开 EI 和原意图行锁。ADOPT 需 Warehouse/space-adopt，LOOKUP_PROTECTION、CONTINUE_BUSINESS 还需 space-resume，ABANDON 需 space-abandon，CONFIRM_COMMITTED、RELEASE_SEALED 需 space-finalize。准备及应用还核 Warehouse/edit 和全仓层级控制。保护在事务外调用，准备、应用、确认或释放按原事务分界办理。办理者才有后文乙一 WMS 两行的 EI、writers、保护、批次、映射和决定写集。另有两组必经权限。其一，收件、采用、查保护和继续办理都要重核交付批准：cp6_wms_ctrl_v3 的 USAGE 和 committed(xid) 的 EXECUTE（已对 PUBLIC 收回），cp6_space_publication_v1 的 USAGE 及 delivery_activations、delivery_observations 的 SELECT，连同后文所列封存与登记原件；停止后重开再发送的，另需 delivery_events 的 SELECT。其二，采用、查保护、继续办理和放弃都要核写者覆盖，与有无 CREATE 无关：cp6_location_draft_v1.ready() 和 cp6_location_hierarchy_v1.ready() 的 EXECUTE，以及内层对后文「覆盖能力及撤销围栏」所列全部仓库消费表和 T_InkLot 等五表取 SHARE 所需的 UPDATE，不需要这些表的 SELECT。层级 ready() 另需 cp6_scope_authorization_v1 的 USAGE。ready() 按调用者权限执行。缺第一组时，收件会在源端认领已提交之后被拒，交付停在结果未明。缺第二组时，收件可能成功，但采用、查保护、继续办理和放弃会被拒。所以两组都必须先配齐再开放。本身份尚未用最小权限组实跑。 |

| 公共项或条件 | 权限明细 |
|---|---|
| 认证前恢复准入 | PrivacyRestoreAdmissionMiddlewareV1 需要 pg_catalog 的 USAGE、pg_database 的 SELECT、current_database() 和 shobj_description(oid,text) 的 EXECUTE。带恢复标记才用下文「仅有恢复标记时」的目标、源控制库权限，普通业务组不授。 |
| 登录与会话、IAM | 沿下文「三个入口开始及只读结束」「三个入口当前权限」两行逐表授权。认证根为 cp6_authentication_v1.acquire() 及 cp6_platform_admin_guard_v1.acquire()，后者读 root 并更新 revision。Owner 还读 cp6_authentication_v1.identity_admission_revisions。HTTP POST 在控制器前后另写 Space_AuditEvent，需 public 的 USAGE、表 INSERT 和 cp6_cp936_length_v1(text) 的 EXECUTE。开始失败未办理，结束失败可能已提交，按下文的两种 503 查回。 |
| 全仓读门 | Location/query、Warehouse/query、T_WmsRoleScope、T_Warehouse、T_Location 和 cp6_warehouse_draft_v1.warehouses，核全仓库位范围、原站点和目标。旧仓只接受 Space_Site 唯一明确对应。部门范围 2–4 另读 cp6_operations_owner_v1.department_mappings、Sys_Dept 及健康部门树。Location 图为下文 PhysicalSite 图去掉 T_PlateMoldStock、T_WebBusinessPartner、T_PlateMold。 |
| 物理站点三表 | 新旧仓都要 space-site/query 范围 5。public."Space_Site"、cp6_physical_site_identity_v1.heads、cp6_physical_site_identity_v1.versions 各需 SELECT、UPDATE 以取 SHARE，查 pg_trigger，执行 cp6_physical_site_identity_v1.payload(jsonb)。同事务沿用原取锁登记。 |
| 当前性前检 | 原定义仍当前时对 Space_Floor、Space_Location、T_WmsBin、cp6_location_draft_v1.locations、cp6_location_control_v1.controls 取 SHARE 并读，查 pg_stat_xact_user_tables、pg_locks 和 current_setting。解析 regclass 另需 cp6_location_hierarchy_v1 的 USAGE。源端复核另含乙一的设计与来源、cp6_space_gate_v1.job_inputs、旧发布、写者、控制和覆盖目录清单。 |
| CREATE 前检与办理 | 前检有 CREATE 才加 Location/add、创建范围、层级控制与字段权。cp6_warehouse_draft_v1.warehouses 和 cp6_location_draft_v1.locations 取 SHARE，调用 cp6_location_draft_v1.ready() 和 cp6_location_hierarchy_v1.ready()，连同内层对全部仓库消费表和 T_InkLot 等五表的 SHARE 锁权（清单见后文「覆盖能力及撤销围栏」）。仓库按原号查回遇到 CREATE 前检时也走这一步，同样需要。仓库办理不论有无 CREATE 都要 ready()，见上表该行。层级 heads、versions 在普通复查取 SHARE，采用专用写路径取 SHARE ROW EXCLUSIVE。执行 cp6_location_draft_v1.reserve_code(uuid,text)，内读 T_Location 以及 T_InkLot、T_BarcodeAlias、T_InboundOrderDetail、T_InboundReceiptDetail、T_RmaDetail。真正创建时另写 T_Location 和库位草稿并推进层级头，指定部门时对 department_mappings 要 INSERT、SELECT，核组织版本并在提交前按原行复查。只读复查不授创建写集。 |

以下增量与后文「事务与权限清单」「乙一内部入口的权限与锁序」「乙二权限与锁序」合并使用。每个模式须 USAGE，读取须 SELECT，行锁和表锁须相应 UPDATE，调用函数须 EXECUTE。发送和观察是内部调用，没有独立 HTTP、客户端身份头或新的权限反射豁免。

| 入口 | 从宿主到提交的顺序及增量 |
|---|---|
| 两个 GET 和同键 POST | PrivacyRestoreAdmissionMiddlewareV1 的 pg_catalog、恢复标记条件权限 → 原会话、租户和 IAM → 仅 POST 强制审计 Started → Space Serializable 范围、模型、站点及封存原件 → 原槽、尝试、激活、观察与 Main 日志。仅 GET deliveries 的已排队尝试另读 delivery_events，已有仓库结果还通过 Location/query、Warehouse/query 全仓读门，核原 definitions、物理站点、锚点及实际 L。最后重核权限、会话，POST 再写强制结束事件。恢复身份条件权限不授普通角色。审计故障答复和原号恢复见后文。 |
| 新键 POST | 同一宿主准入与审计。写入前后继续按乙二「无来源的新键」「配置可信来源的新键」「写者和控制状态」「授权与提交」的完整顺序。仅改变模型行戳判断和阻断原因。没有新 DTO 字段或路由。 |
| 认领与续批 | Main Owner ReadCommitted，认证根、PhysicalSite 公共图及权限 → 原请求人、已提交尝试 → 租户 Target 咨询锁、模型及版本 FOR UPDATE、heads.lock_xact → 封存、每个 source_refs 与来源观察、原操作 → 完整原前检、前驱、目录、保护与旧写者表 SHARE、控制、未决依赖 → 交付头咨询锁及版本重读 → 批准和撤销围栏 FOR SHARE → 事件、日志、当前性和有效窗末检。提交并释放后才允许外呼。没有来源时不发出。 |
| 停止、查询选择和追加观察 | 独立 PhysicalSite 写根，实际经办人当前动作、已提交激活与原请求人、原仓库读域与定义 → 原交付头 → 重新核事件和修订。查询选择不写业务结果。观察只追加在仍匹配的头上。实际写入与原操作在提交前核实。未进入 HTTP 审计，使用 cp6_main_owner_v1.operations 的当前事务审计。 |
| WMS 接收和原号查询 | 各走独立 Location 原生事务，认证根、公用图、当前主体、仓库全读域及 Scope。Location 图用后文 PhysicalSite 图去掉 T_PlateMoldStock、T_WebBusinessPartner、T_PlateMold，写时业务及主数据表均 SHARE ROW EXCLUSIVE，读时均 SHARE。写入才取 Scope 租约，environment 只 SELECT，fences 的 WF_AUTH 行 FOR UPDATE。原接收及采用动作、EI、外部证明和内层函数见乙一。只有 WMS 主体办业务步骤。 |
| WMS 原结果核实 | 复用 WMS 普通读门、原定义与 Location 读权。除乙一清单外读 cp6_wms_adoption_v1 的 deliveries、intakes、decisions、mappings，cp6_space_bin_v1 的 batches、members，cp6_wms_space_target_v1.prechecks，执行意图、动作、绑定及 Main 收件、命令、原执行和决定日志。使用 sha256、convert_to、encode、jsonb、bool_and 等内置函数，不对当前 B/L 重放。 |

新增 Space 第九项 `20270114100000_SpacePublicationTransportV1`。保留旧行和 outbox.sendable，delivery_queue 以调用者权限只列未认领的初始排队或续批。delivery_events 禁改删，沿用 cp6_space_gate_v1.immutable()。按原六表加 delivery_activations、delivery_observations 的直接 SELECT 及模式 USAGE 交集授读，原激活和排队观察必写列均有直接 INSERT 才授事件七列 INSERT。recorded_xact、recorded_at 由数据库生成。require_transport() 由安装者挂接，延迟核前序、原日志、事务、原件、一次数据库时点的有效窗，读取事件、激活、Main operations，调用 pg_current_xact_id、convert_from、sha256、encode、clock_timestamp。撤销 PUBLIC 和默认直授，不展开成员。旧安装的先后次序与补权仍按乙二说明。

本次只改尚未合入的第九项迁移。原激活主键限制一个交付只能激活一次，旧队头触发器也会永久拒绝停止后的新尝试。原位将激活主键扩至 attempt_id，事件外键和队列末项均按具体尝试归属，保留原观察的五列外键，整份交付仍只有一个 CLAIM。check_delivery_head 仅在先前激活全部已有已提交 STOP 时放行，require_transport 增读 delivery_attempts 核原请求人和日志经办人。旧表数据、其他迁移和仓库写集不变。首次登记无旧激活时无须读事件，有已停止前序的原键查询、新登记和仓库办理重核批准须加读事件。

### 乙三 R1 定向验证

证据在 `D:/CP6-test-artifacts/WP13-09/e-20261230T114906Z/`。十项目 Release /m:2，构建与每组测试分别取本机重任务锁，隔离 PostgreSQL 18，端口 55850–55859，测试 --no-build、--jobs 1。独立授权提供方和外部保护应答只在测试中模拟，原件、权限、收件、采用、封闭和确认走真实服务与数据库事务。

| 原件 | 核查 |
|---|---|
| red/results/p001.trx | 只跑新增八例。七例失败，仓库查回普通组一例通过。失败包括 GET 带强标签、暂停接手被拒、换版仍报 READY、换人封闭仍报 PREPARING、末检过期报 503。另外两例的无权第三人最初使用停用账号，身份不可用早于业务动作门。改为有效无权角色，保留原请求人离岗场景。 |
| green/results/p001.trx、p002.trx | 空间权限清单全类 45/45，原仓库回归 12/12 与新增 8/8。普通组按 DeliveryReadGroup 中逐表授权，独立事件组直接查表，另核交付日志和真实 HTTP GET。仓库查回组在事务开始前切换角色，核 OPEN、APPLIED 及整份回执。实跑样本为 REUSE_EXISTING，部门和 CREATE 的分支权限依据代码核对。 |
| transport/results/p001.trx | 15/15。含只认领一次、暂停、续批、停止、提交丢回包、封闭释放、采用确认、改写原件、迟到结果、普通组撤权和保存点。 |
| activation/results/p001.trx | 12/12。含原激活末检过期、旧槽前滚、并发激活、明确回滚和未知恢复。128 项真实成员样本原件 109,488 字节，认领至释放上界 666.49 毫秒，含收件和查回 1,645.76 毫秒。单次隔离样本不代表生产容量。 |
| recovery/results/p001.trx | 14/14。含原授权、撤销与保存点、旧迁移、HTTP 审计、隐藏与损坏归档、回滚重试和提交失联。 |

按 testId 对齐上一轮 98 项并新增 8 项，绿态 106 项全部通过，零失败、零跳过。见 final-counts.txt、final-names.txt、guard-summary.txt。附加目录核对见 catalog-review.txt。涉及该模式的 FULL JOIN 对比业务事实和日志，pg_proc 用于授权，未发现需补录的模式对象白名单。未新增迁移、强制审计豁免或 HTTP 路由。

### 乙三首轮验证与原验收出口

证据根为 `D:/CP6-test-artifacts/WP13-09/b3-20261230T072430Z/`。每步各取一次 heavy-guard，见 guard-summary.txt。十项目 Release /m:2 构建 red-build、green-build、proof-build、final-build 均零错误，警告依次为 316、316、316、314。纯测试使用 --no-build、--jobs 1、单组 900 秒，隔离 PostgreSQL 18，端口 55850–55859。下表 TRX 位于各组 results 子目录。

| 原件 | 观察与适用范围 |
|---|---|
| red/p001.trx | 仅三个新例。后继草稿被模型行戳拦截、没有恢复修订读数、仓控关闭返回通用原件错误，均复现。 |
| green/p001.trx、p002.trx | 空间权限清单全类 45/45。乙三 7/15 通过，含上述三例转绿。另八例同一事务重复打开执行会话，被 EXECUTION_SESSION_ALREADY_OPEN 拦截。 |
| proof/p001.trx | 视图和原件核验共用一次执行会话，八例 8/8。含真实双成员 DELTA、故障后原号查回、逐字段篡改、双连接争用、暂停续批、普通组撤销和封闭。没有放宽会话检查。 |
| scale/p001.trx | 1/1。128 个真实成员各自建观察、映射和前检证据。109,488 字节原包，认领入口至提交释放、准备调用接收者共 663.55 毫秒，含逐行取证、事务前开销和分块，是源端持锁时间上界。加 WMS 接收、原号核实和观察提交共 2,034.14 毫秒。单次隔离库样本，不含建样或仓库另行批准采用，不作为生产容量结论。 |
| activation/p001.trx | 13/13。前滚前后旧原件逐份摘要不变。组员直接授权、撤组、认领前保存点、末检过期、旧写者与仓控、模型行戳、原槽及多键竞争、40001 和 40P01、提交丢应答。 |
| warehouse/p001.trx | 12/12。原 WMS 分块、单 Canonical、重叠、分区、强标签、旧部分成功、复用与 DELTA、第二成员或回执故障回滚、原 HTTP 读权及采用丢应答。 |
| final/p001.trx | 14/14。收窄交付 GET 的命令原文披露后，复验实际 DELTA 确认、迟到应答和撤权。原有登记、宿主同体 404 及审计、原件损坏、批准、映射与并发回归通过。 |

按 testId 取最后一次结果，**98 项通过，0 失败，0 跳过**，见 final-counts.txt、final-names.txt。green 到 proof 改动集中在仓库原结果读取与对应探针，复用未进入该路径的通过项。proof 到 final 仅改交付 GET 返回时隐藏 Command 和对应 DELTA 断言，未改写事件、运输、采用或迁移。代码指纹见各轮 *-code.txt。历史失败原件单列，不计入去重通过数。

| 原验收 | 已实测和剩余出口 |
|---|---|
| PUB09–12 | 两连接仅一份认领，重复分块沿原消费者定位，错序拒绝。双成员 DELTA 一项更新、一项沿用，两项均由 WMS 回执逐行证明。实测旧号 3 和源修订 7。上限及格式另复用乙一 regression 和乙二 green 的原规范用例，未做 2,000 份真实位置端到端。 |
| PUB13–14、K06、K12、K-R2-04 | 真实采用、确认待办及封闭释放分开。对第二成员与整份回执改写、少项、重复、换序、错执行、错语义和重新计算摘要均不能报采用。实际业务命令只从 WMS 发起。确认未完成不重做应用。实际生产批准来源和跨域运行门无责任卡，仍须主总控落实。 |
| PUB19–23 | 共享锁下双连接撤销受阻，保存点回退及外层故障无孤儿，提交结果未知只查原号，旧结果不能冲掉已采用事实。未发出可显式续批或停止。丙段仍需实际 resume 入口、页面身份及在途恢复。 |

只在 CP6.Tests 用独立连接模拟外部冻结、交付批准和保护，另用历史来源、隔离角色、归档视图、事务拦截器和应答丢失模拟。封存、登记、运输、收件、保护后的准备、整组应用、写集、确认、原件查询和追加观察使用产品代码。断点通过异常或忽略应答后重建服务验证，未做物理断网、系统进程强制重启、生产迁移、实库、发布、全量回归或浏览器。迁移清单的 Space.IntegrationTests 和 RuntimeProbe 宿主未单独运行，实际迁移和旧入口写入由 CP6.Tests 覆盖。未动 current、Runtime、旧逐项 B 写者或库存控制。

## 乙二激活与排队

本段从 Main `284efc9d6d83277b25c1f2978fc441b8f3e4417a`（#1592）接续。以下规则覆盖甲段、乙一的历史描述。范围限 SOURCE_DELIVER 到已提交 QUEUED。正式宿主没有注入独立批准源，仍返回等待。没有后台发送者、自动投递、WMS 代办、Runtime 或 current 晋升。保护和签发的生产提供方仍无责任卡，需主总控与源负责人落实。

| 入口 | 本次可证结果 |
|---|---|
| POST publications/{id}/deliveries | 请求字段、权限和键域沿用甲段。首次生成的消费者定位尚未提交，不能在同笔事务获得交付批准。未配置来源或未获独立批准时登记 200 HOLD_OWNER_GATE。批准到达后显式提交新键，保持原目标、原摘要、contextRef、adapterRef、意图及消费者定位。核验通过后原槽新尝试返回 202 QUEUED，只表示本地已排队，WmsAdoption 仍为 UNKNOWN。 |
| 同键 POST 和 GET operations/lookup | 当前读门通过后原键同体回原决定。旧键仍为 200 HOLD_OWNER_GATE。已激活尝试的回放为 200 QUEUED，不要求持有原写权或再次获得批准。异体 409 REQUEST_CONTENT_CONFLICT，换意图 409 SOURCE_INTENT_CONFLICT，同意图已在排队又来新键 409 SOURCE_DELIVERY_PENDING，不追加新头，不记为永久拒绝。 |
| GET deliveries/{id} | 读同一逻辑交付的最新可证尝试。尝试、激活、排队观察的租户、交付号、尝试号、序号和写入事务一致，并与 Main 日志的操作对象、状态及批准摘要匹配。可读原件断档或矛盾答 503，不能退回旧 HOLD。无读权与不存在同体 404。 |
| 未知及临时失败 | 写前确认回滚的 40001、40P01 保留原请求，最多三次整笔执行。提交回包丢失只读原键，无法证明结果时保留编号。开始或结束审计故障沿下文原处理。409 未决查原交付，412 重新核对封存。撤权、404、超时均不证明此前未生效。 |

### 乙二权限与锁序

从宿主进入的顺序和逐表权限见下文「事务与权限清单」及「乙一内部入口的权限与锁序」。下表逐入口列出适用步骤和增量，表名无前缀时属 public。各模式须 USAGE，所有读取须 SELECT，行锁和 SHARE 表锁另须相应 UPDATE 权，调用的函数须 EXECUTE。

| 入口 | 按实际次序核验 |
|---|---|
| 两个 GET 与同键 POST | PrivacyRestoreAdmissionMiddlewareV1、pg_catalog 和恢复标记条件分支 → 会话认证与 IAM 当前动作 → 仅 POST 的 Space_AuditEvent 强制开始事件 → Space Serializable 的租户、主体、模型及站点读门 → 甲段封存、槽、尝试、日志加 cp6_space_publication_v1.delivery_activations 和 delivery_observations → 当前权限及会话末检 → 仅 POST 的强制结束事件。两个 GET 均不需要批准原表写锁或外呼。条件恢复权限仅给恢复身份。 |
| 无来源的新键 | 同一宿主路径，未命中后再查两项写权和站点。Main Owner ReadCommitted 认证、PhysicalSite 公共图、主体和动作 → 原模型、版本 FOR SHARE → 已提交封存和原键历史 → 新槽或原槽 → 尝试、Main 日志和末检。check_delivery_head() 对租户及原交付取事务咨询锁，读激活表，拒绝覆盖已排队尝试。 |
| 配置可信来源的新键 | 同一宿主、Main 根、主体和动作 → HoldRootsAsync 的租户 Target、模型及设计版 FOR UPDATE、heads.lock_xact → 已提交封存、原槽与前次日志、逐项原件 → 当前模型指针与封存后 RowVersion、原冻结绑定、设计状态和写门、源 frontier、整目标定义、原前检、成员和 WMS 已采用前驱 → 覆盖能力、旧写者和仓控 → 交付咨询锁及尝试头重读 → 批准和撤销围栏 → 新尝试、激活、排队观察和 Main 日志。首登只固定消费者定位。锁内无网络。 |
| 写者和控制状态 | 沿乙一当前性与 ready() 清单，另对 Space_PublishAttempt、Space_PublishBatch、cp6_space_bin_v1.protections、T_WmsFeatureFlag 和 cp6_wms_ctrl_v3.gates 取 SHARE。阻断同站点未决旧发布、部分或未知批次、仓库保护与 WMS 原写者绑定或代次不符、未安装控制和移动或序列控制阻断。复用 WMS 的 WriterBinding，保留环境、沙箱、租户、仓库和能力的原字段及摘要顺序。FeatureGate.Installed 另按下文 WMS 准备与采用行持有十表 SHARE，读取 pg_locks、pg_stat_xact_user_tables、pg_trigger，需 cp6_mobile_work_v3、cp6_wms_ctrl_v3 模式和原目录函数权限。读 anchors、writers、decisions 核目录内容和未决重叠。 |
| 授权与提交 | DeliveryAuthorizationReader 从提供方指定的本地关系 FOR SHARE 同行取 approval、fence、issued、changed，并由 cp6_wms_ctrl_v3.committed(xid) 检查 xmin。需该函数 EXECUTE，内层用 pg_current_xact_id_if_assigned、pg_xact_status、mod。其余事务可见性和时点按乙一。current_setting、set_config 随事务和保存点，hashtextextended、pg_advisory_xact_lock 用于交付根。仅测试使用 public.test_delivery_owner。原件、权限、批准和围栏在提交回调重核，延迟触发器在外层权限检查后再核日志、观察、原序号和同一数据库时点下的有效窗。 |
| 新存储 | cp6_space_publication_v1.delivery_activations 和 delivery_observations 按非默认列 INSERT，写入核实后的授权快照、SHA、排队状态和原定位关联。permanent 复用 cp6_space_gate_v1.immutable()。check_delivery_head()、require_activation() 由安装者挂接，除上述表还读 cp6_main_owner_v1.operations，调用 sha256、encode、convert_from、clock_timestamp 等内置函数，无业务角色函数直授。delivery_queue 以调用者权限连接原 outbox、槽、尝试、激活和观察，排除当前事务。后续认领仍须核原批准、撤销、保护和当前性。 |

### 乙二前滚与安装顺序

新增 Space 第八项 `20270113100000_SpacePublicationActivationV1`，不改旧迁移，不回填，不改变 outbox.sendable。每份交付至多一个激活。首次 QUEUED 与明确批准的新尝试共用序号，外键绑定同一事务。原尝试表保留初始 HOLD，查回按同一尝试的不可变观察和日志还原。两个表及视图撤默认直授，按模式 USAGE 和 commands、seals、targets、outbox、deliveries、delivery_attempts 六表直接 SELECT 交集授读。具备 delivery_attempts 全部必写列直接 INSERT 的组另获新表必写列 INSERT。不给成员或 PUBLIC 展开授权，不给视图写权。未发现需要放宽的 publication 模式目录精确检查。

先装 Space 时，甲段迁移在找不到 cp6_main_owner_v1.operations 时跳过历史索引。补装 Core 后，安装负责人需在首次业务写入前核实该表及下列索引定义与 pg_index.indisvalid、indisready。缺失时在受控前滚中补建。已存在异形索引须先处理，不能靠同名跳过。不得重跑已采用迁移。

```sql
CREATE INDEX space_delivery_history ON cp6_main_owner_v1.operations
    (tenant_id,(object_ids[4]),(object_ids[5])) WHERE owner='Main.Space.SourceDeliver.v1';
```

若业务组或原件 ACL 晚于 Space 安装，先按宿主清单补齐 Core、会话、公共图、原操作及锁权限。按直接 grantee 从 cp6_space_gate_v1.bindings 追溯授权，依次核对预留、封存、甲段四表读权与 commands 必写列、乙二六表读权与 delivery_attempts 必写列。安装者参照各 Up 的 ACL 查询按组补齐模式 USAGE、表 SELECT、指定列 INSERT，核对 relacl、attacl、nspacl、proacl，不复制成员有效权限。仅装 Core 或仅补索引不会补授这些权限。撤组后复验读写，未齐保持关闭。本次未执行生产安装或补授。

### 乙二验证与原验收出口

证据目录 `D:/CP6-test-artifacts/WP13-09/b2-20261230T052100Z/`。重锁逐步串行，十项目 Release /m:2，隔离 PostgreSQL 18，55471–55479，测试 --no-build、--jobs 1、单组 900 秒。表内 TRX 均在对应组的 results 目录。

| 组与原件 | 结果和复用范围 |
|---|---|
| red/p001.trx | 新增 11 例全部红，含原 200 和 HOLD、缺队列和迁移、过期后仍登记、旧写者、模型修订、损坏授权、事务号沿用。部分首个失败断言是旧库无新表。 |
| green/p001.trx、p002.trx | 45 项空间权限与 13 项乙二通过，未跳过。含以上 11 例转绿及普通成员、上限计时。HTTP 202 通过真实控制器方法及服务验证，来源由测试夹具注入。正式无提供方宿主由原有 HTTP 用例验证。 |
| authority/p001.trx | 12 项通过，未跳过。乙一授权与归档 10 项，WMS 真实双成员应用、原回执与第二成员和回执故障回滚 2 项，均保持原行为。 |
| boundary/p001.trx | 两个已授权键竞争时一个排队，一个答 409，原队头未变。封存批准为 JSON null 时原内部错误仍为 SPACE_PUBLICATION_UNKNOWN，保留此红态。 |
| final/p001.trx | 14 项全部通过，未跳过。含 JSON null、非法 UTF-8 和无法解析的信封转绿，原 13 项登记、迁移、归档、读权、强制审计及故障恢复回归通过。 |

去重共 85 项通过、0 失败、0 跳过。逐项见 final-names.txt，统计见 final-counts.txt。四次构建均零错误，警告依次为 316、316、239、76。第三次仅追加两个边界探针。最后一次产品差异只在内部授权入口将封存未知、数据库解码或 JSON 形状错误映射为交付原件不可用。green-code.txt 和 final-code.txt 除此分部和新增测试分部外一致。正常审批、权限、竞争、WMS 接收和应用路径沿用前述成功结果，不重复运行。

| 原验收 | 已实测 | 剩余出口 |
|---|---|---|
| PUB09–12 | 原定位和原字节不变，未授权等待，显式新尝试激活。双连接同键同体同一次，两个获准键也只占一个队头。原等待回放与新队头分离，晚到的新键不覆盖。 | 乙三按同一定位收件、分块重启、查回真实整组采用。完整多成员 DELTA 仍待贯通。 |
| PUB13–14、K06、K12、K-R2-04 | 3/7 原绑定、封存与 WMS 语义摘要分列，排队不表示发送或采用。WMS 原生产服务回归另列。 | 乙三按原件逐字段核真实写集、局部旧账及确认待办。丙段显示和原步骤恢复。 |
| PUB19–23 | 保存点自写、撤组、撤销竞争、末检过期、代次改变、旧发布并发风险及仓控阻断、旧行前滚、故障回滚、40001 和 40P01、提交后丢应答查原键。 | 乙三补发送前重新授权，验证发送、接收和应用各网络断点。真实批准、撤销、保护与跨域运行门仍未证。 |

上限计时见 green/p002.trx 中 SpaceDelivery_B2_locked_recheck_of_two_thousand_members_at_wire_limit。持有真实 PostgreSQL 发布根和同库授权锁，单次对 **2,000 项、2,097,152 字节** 的扩容样本重核耗时 **262.85 毫秒**。包含快照反序列化、完整清单和映射评估、信封读取、SHA、成员依赖、生产者和 WMS 语义摘要。该样本从真实单成员原件在内存扩成 2,000 项，未执行 2,000 个独立数据库前检或逐项观察，不能作为端到端排队延迟或生产容量结论。

模拟范围包括隔离库的外部签发、撤销、保护、历史前驱、归档损坏及故障注入。没有真实外呼、跨库部署、真实数据迁移、浏览器、全量、Actions 或远端交付。单独运行的 Space.IntegrationTests 与 RuntimeProbe 不在派定十项目内，本轮仅校对其迁移清单。按甲段原有真实写入与本次完整安装的 PostgreSQL 用例核对迁移和兼容性。

## 甲段交付边界

本次按 DEV-2 派工从 Main 的 `5c729c7c27e6765192e182dfa037e923113e1171` 开始。原任务定义见 `task-definitions.json` 第 34621–34696 行，设计见 `SPACE-PUB-01.md` 第 36、45、54、71–75、84–100 行。仅处理封存后的本地登记和查回。没有网络发送、授权签发、WMS 写入、运行态晋升或页面操作。未动旧发布、封存决定、WMS 接收端和 Program.cs。

| 原验收与本段出口 | 实现及后续责任 |
|---|---|
| 同一发布及 Canonical Target 只有一份，多个尝试使用同一内容 | 复用封存 outbox 的 delivery_id，固定同租户整目标的一份原字节、原长度、SHA-256、存放位置和 WMS 消费者定位。异键同意图增加本地登记尝试，不能增加目标或触发网络发送。同键同体只读回原尝试。 |
| 真实全目标 APPLIED、语义摘要和 writeSet，部分旧账 PARTIAL_LEGACY | 甲段从原信封和封存 Cut 调用 WMS 的 SpaceAdoptionWireV1.Semantic 取得待核 wms-intent-v1。任何 PlanHash 都不单独充当该值。乙段核实 WMS 原回执及完整写集，区分旧账。 |
| 不代签 WMS 结果 | 甲段一律 HOLD_OWNER_GATE，WmsAdoption 为 UNKNOWN。冻结票仅作历史证据。原 outbox 仍为 AWAITING_DELIVERY_AUTHORIZATION 且 sendable=false。 |
| 查无、无权、归档缺口不能证明无效果 | 查回只读已提交事实，查无与不可读同为 404。登记在而原件不符或丢失时返回 503，不从设计重建，不改写旧尝试。后续真实运输的 UNKNOWN 不得换键或创建后继，丙段负责页面保留和续办。 |

## 入口和保存内容

沿用 `/api/space/publications/v1`。新行为在既有 SpacePublicationFreezeService 的独立分部文件 SpacePublicationDeliveryService.cs 中，复用注册、站点和读门。服务通过 SpacePublicationParticipant 参加 Main 事务。真实封存、角色切换、事务注入及宿主夹具均在 CP6.Tests，因此业务测试位于 CP6.Tests/Erp，与任务定义的拟定新路径有差异。

| 入口 | 合同 |
|---|---|
| POST `publications/{id}/deliveries` | 单个 Idempotency-Key，与封存相同的 1–80 字符键。请求为 targetId、expectedPublicationDigest、contextRef、reason、adapterRef。摘要取该发布封存结果的 IntentDigest，上下文和适配器为本地意图引用，不构成批准。成功 200 表示登记并等待，不返回代表激活的 202。 |
| GET `operations/lookup` | operationKind 为 SOURCE_DELIVER，targetKey 为 `source-delivery:{publicationId}:{targetUnitId}`，operationKey 为原键。两个 UUID 按 D 形解析、按值匹配、规范输出小写。无须结果编号、原写权或在线批准。原 SOURCE_FREEZE 分支保持不变。 |
| GET `deliveries/{id}` | 用本租户已提交的交付槽、尝试或原 outbox 联接封存记录，只取归属并核站点。通过读门后核登记历史，再按 attemptRevision 倒序查最新一次。原键仍查原尝试。两种读取均核原字节和 Main 日志。 |

查键和取最新前按租户、发布、完整目标核对已提交的 Main 日志与可见尝试。写入在 Main 事务取得锁后再次核对，首次建槽要求两侧均无登记。逐笔核对参与对象、操作号、尝试号、序号和原键，要求末次序号等于登记数。缺尾行、整份归档丢失而日志仍在、同序号换了尝试号，都返回 503 `SPACE_DELIVERY_ORIGINAL_UNAVAILABLE`，禁止回退到旧尝试或补造。

首次登记和回读都从已核实的封存意图取批准绑定，与保存的批准和决定引用比对。用实际快照的摘要、清单摘要和当时的发布身份、前驱重算原批准意图摘要，不重新申请批准。已登记且可读的尝试与批准目标矛盾或缺原 outbox 时，按交付号、原键和同键重试均报原件不可用。未知交付编号、跨租户、站点不符或已撤读权限按同体 404 处理，先于历史核对。历史可核实时，GET 查询同一目标未用过的原键答 404。POST 新键仍按登记合同办理。同一目标的登记历史对不上时，按任何原键查询都答 503，包括从未用过的键，因为此时无法证明它没有登记过。

乙一补正归档缺口。缺 `targets` 时仍可从同一发布、设计版和冻结绑定的唯一目标区分填错的编号。错误目标的 POST 与 GET 均答 404，真实目标缺原件时新登记和已登记结果的回读均答 503。日志与所有尝试同时缺失但已提交槽仍在，交付号、原键查询及 POST 一律答 503 `SPACE_DELIVERY_ORIGINAL_UNAVAILABLE`。不能把这类空历史当成首次登记。

规范请求 `space-source-deliver-request-v1` 包括发布和完整请求，原键不参加摘要。业务意图另绑整份原件摘要、语义摘要、预检、仓库与原槽，排除说明。同键异体 409 REQUEST_CONTENT_CONFLICT，异键异意图 409 SOURCE_INTENT_CONFLICT，当前发布摘要不符 412。状态与字节均受当前读门保护。例外和拒绝不新增永久终态，查回不得解除未决。

乙段可从 PublicationDeliveryResult 取得 ConsumerLocator 的 WarehouseId、OperationId、PrecheckId、Alias 和 Raw、RawSha、ByteLength。StorageLocator 定位本租户的 deliveries 原行。消费者 OperationId 独立于交付编号、源命令键、尝试编号。网络层只可将同一 Raw 按顺序分段，全部段共享同一 ConsumerLocator，重组后验证完整字节。正式运输前须先另核以下事项。

1. 源负责人提供已提交且当前有效的 SOURCE_DELIVER 批准、分区证据及保护服务，明确 contextRef 和 adapterRef 的权威解析与有效期。在同一决定事务锁定原槽和前驱、末次等待后复核，才可新增可发送事实。不得改写或复用 SOURCE_FREEZE 批准。现有 outbox 的不可变约束仍有效，激活见乙二追加迁移。
2. WP10-50 接收路径仍读取旧 `s.Version`。乙一仅在具名来源核实整个封存包后分列核对逐位置修订和旧号。乙三须依原 WMS OperationId 查回原尝试，复核全部成员、依赖、语义摘要、writeSet 及回执，不将 RECEIVED 当作 APPLIED。
3. 丙段按原 attemptId、expectedAttemptRevision、step、contextRef、reason、key 续办。只开放服务当前允许的 QUERY_ORIGINAL 或 REDISPATCH_SAME_CONTENT，过期重新选择，APPLIED 不重发。甲段无 resume 和前端存档。

## 事务与权限清单

表名省略模式时均属 public。下述模式分别要求 USAGE。入口共用认证、IAM 和封存原件读取，新登记再用写入项。只列本卡调用链，建样用的 WMS 历史写入和模拟批准不属于交付权限。

| 入口及次序 | 表、函数、锁和条件 |
|---|---|
| 三个 HTTP 入口，认证之前 | Program.cs:3910 的 PrivacyRestoreAdmissionMiddlewareV1 先调 PrivacyRestoreAdmissionV1.AcquireAsync。普通 PostgreSQL 库需要 pg_catalog 的 USAGE、pg_database 的 SELECT 和 current_database()、shobj_description(oid,text) 的 EXECUTE。准入不可核时先答 503、no-store，不进入业务登记。 |
| 仅有恢复标记时 | 目标库另读 cp6_privacy_disposition_v1.restore_admission，两库用 inet_server_addr()、inet_server_port() 及上述目录函数核库身份。源控制库事务取认证根（含内层平台管理根），读 cp6_scope_authorization_v1.environment、cp6_privacy_disposition_v1.restore_epoch、restore_outcomes，保持到响应序列化结束。相关模式 USAGE、SELECT、函数 EXECUTE 与根更新权仅给指定恢复身份，不授普通业务角色。本卡未接触恢复库。 |
| 三个入口开始及只读结束 | Space Serializable，拒绝外部主体、空身份、跨租户和借用未完成事务。HTTP 会话调用 cp6_authentication_v1.acquire()，内层 cp6_platform_admin_guard_v1.acquire()，两层要 EXECUTE，后者在 cp6_platform_admin_guard_v1.root 上 SELECT、UPDATE revision。会话和租户有效性检查读取 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens、cp6_authentication_v1 的 access_sessions、session_evidence、interactions。会话黑名单走既有缓存，关联浏览器族时另读 Sys_BrowserSessions，非 Web 设备另读 T_ClientDevice、T_WmsFeatureFlag、device_versions、device_policy_versions，共享快切另读 shared_windows。 |
| 三个入口当前权限 | PostgreSqlPermissionReader 读取 Sys_Users、Sys_Dept 健康部门树、Sys_Roles、Sys_UserRole、Sys_RoleMenus、Sys_Menus、Sys_RoleAction、Sys_RoleDataScope、Sys_RoleFieldPerm，RequireAsync 另联 Sys_MenuAction，要求用户、角色、菜单启用且动作真实登记。按当前 space:model:read 查，不要求仍有写权。按租户读取 Space_ModelVersion 和 Space_Model，验证未删除和 DesignV1 站点配置，原键或交付状态在站点核验后读取。结束前重核动作和会话。 |
| POST 新登记和同键重试的强制审计 | SpaceAuditActionFilter 在控制器前写 Started，动作结束后再写结果。SpaceAuditWriter 使用当前租户和执行主体，SpaceAuditDbContextFactory 按 Core 运行身份另开上下文，独立于登记事务。该数据库身份须有 public 模式 USAGE、public."Space_AuditEvent" 的 INSERT，以及约束所用函数的有效 EXECUTE，含 public.cp6_cp936_length_v1(text) 和约束调用的 pg_catalog 函数。即使只回放原结果也须具备这些权限。 |
| GET operations/lookup、GET deliveries/{id} | 两个普通 GET 均未标记 AuditRead，不写上述开始和结束事件。外部主体在控制面授权过滤器处被拒绝时，按原规则尽力记录拒绝事件，审计失败仍拒绝。 |
| 原件和历史读取 | SELECT cp6_space_publication_v1 的 seals、targets、outbox、source_refs、commands、deliveries、delivery_attempts，cp6_space_gate_v1.bindings、cp6_main_owner_v1.operations。封存写集同一 recorded_xact，已提交过滤排除本事务。回读命令及日志时比原请求、摘要、合同、参与对象、决定和精确结果，原件比消费者定位、长度、SHA、完整字节、来源及业务摘要。 |
| POST 新键 | 预读无原结果时复核 900 的 source:publish、model:publish。Main Owner 开 ReadCommitted，认证根 → PhysicalSite 业务表 SHARE ROW EXCLUSIVE → 主数据表 SHARE → 当前身份、space-site/query 全范围 5 和两项写权 → Space_Model、Space_ModelVersion 顺序 FOR SHARE → 已提交封存 → 原交付槽 → 追加尝试 → Main 日志。图表锁用 SELECT、UPDATE，行锁用 SELECT、UPDATE。角色、目录、字段、组织及绑定版本另读 cp6_authentication_v1.identity_admission_revisions。末检核实际写入、当前动作、身份和范围后仅外层提交。 |
| POST 原件写入 | 对 deliveries、delivery_attempts 仅授非默认、非生成列 INSERT。cp6_main_owner_v1.operations 需 INSERT，原 authority_gate 调 cp6_authentication_v1.before_change() 和上述两层 acquire。新表 permanent 触发器复用 cp6_space_gate_v1.immutable()，complete_delivery 延迟触发器调用 cp6_space_publication_v1.require_delivery() 核原 outbox、targets 和第一条尝试。触发器函数由安装者挂接，无业务角色直接调用授权。既有日志触发器按原 Owner 条件执行，不产生别的 Owner 决定。 |

开始审计失败时，POST 返回 503 `SPACE_AUDIT_UNAVAILABLE`，本次未进入登记。若动作成功而结束审计失败，返回 503 `SPACE_OPERATION_OUTCOME_UNKNOWN`。登记可能已提交，须保留原键与原请求，按原键查回，不得换键重造。此前有未明请求时，新的开始审计失败也不能证明此前未登记。

通用 OperLogFilter 另有尽力记录的操作日志。未投递 Kafka 时会尝试写入 public."Sys_OperLogs"，默认跳过 GET。缺少这项旁路写权会记录降级错误，不改变上述答复，也不能代替 Space 强制审计。

PhysicalSite 公共图由 OperationsOwnerV1.GraphTableNames 的实际 EF 映射分别去重排序，业务表含 T_Order、T_OrderDetail、T_OrderProcess、T_OrderMaterial、T_OrderProcessNote、T_WorkOrder、T_WorkOrderProcess、T_WorkOrderMaterial、T_OutboundOrder、T_OutboundOrderDetail、T_Stock、T_StockTransaction、T_WmsSequence、T_MesSequence、T_ShippingPackage、T_MaterialShortage、T_ProductionResult、T_InboundOrder、T_InboundOrderDetail、T_InboundReceipt、T_InboundReceiptDetail、T_StockTake、T_StockTakeDetail、T_DefectRecord、T_QualityInspection、T_QualityInspectionItem、T_QcInspection、T_QcInspectionItem、M_Machine、T_MachineDowntime、T_OeeDaily、T_PlateMoldStock、T_WebBusinessPartner、T_PlateMold。主数据表含 T_WmsRoleScope、T_Location、T_Warehouse、T_OutboundRoutingRule、T_ProductProcess、T_ProductMaterial、T_ProductMaster、M_GenericCode、M_DefectCategory、M_InspectionTemplate。

## 前滚与兼容

新增 Space 迁移 `20270110110000_SpacePublicationDeliveryV1`。封存和 outbox 由同库的 SpacePublicationSealV1 建立，复合外键直接指向它们。SpaceContext.cs:11 使用 `__EFMigrationsHistory_Space`，WorkSlotClaimGates 和 SpacePublicationFreezePostgreSqlTests 的已知链从六项追加至七项。IdentityDirectoryCoreCatalogV1.cs:137–140 读取独立的 Core 历史 `__EFMigrationsHistory`。身份目录的基线比较只适用于纯 Core 首装，Space 对象不纳入该基线。目录查询本身仍会枚举非系统模式的函数和触发器。核查 pg_trigger、pg_proc、FULL JOIN、CATALOG_UNPROVEN、prosrc 未发现对 cp6_space_publication_v1 另有精确清单。其他模式未知对象拒绝逻辑不变。

迁移撤销新对象的默认直授。角色需直接拥有本模式 USAGE 及 commands、seals、targets、outbox 四表 SELECT，写入另须直接持有 commands 全部必写列 INSERT。按 relacl、attacl 逐项判定，无成员展开。旧数据不回填。两表禁改、删、截断，尝试有唯一原键、唯一编号及连续前驱外键。提交后丢应答只按原键查回。只有提交前已确认回滚的 40001、40P01 才整笔有限重试。

R1 只修订未合入的 `20270110110000`。缺少末次尝试时无法取得原操作号，Main 日志主键也不能按发布定位。已有 Core 日志表的安装由具备该表建索引权限的迁移身份创建局部索引 `cp6_main_owner_v1.space_delivery_history`，仅收录 `Main.Space.SourceDeliver.v1`，键为租户、object_ids[4] 发布、object_ids[5] 目标。尝试侧按租户、操作类型、规范目标键使用主键前缀。单独安装 Space 且尚无 Core 日志表时跳过索引，不具备交付运行条件。先装 Space 后装 Core 时，本迁移不会自动重跑，索引和按当时日志表权限派生的授权都要另行补建，部署前由迁移负责人核安装次序和建索引窗口。没有该索引时查询结果不变，只会按日志主键前缀过滤，长历史下可能变慢，尚未测量。

## 剩余出口

直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP10-50、WP13-08 均已在派工基线登记 DONE。以下逐条对应 task-definitions.json 的直接下游。本次不关闭整卡和原目标。

| 责任卡 | 尚需验证 |
|---|---|
| WP13-09 丙段 | 补原步骤续办、页面和前后端原号恢复。对应 PUB09–14、19–23 的剩余部分及 K06、K12、K-R2-04。生产签发、撤销、保护和真实跨域运行门仍未证。 |
| WP13-10 | 全目标真实 APPLIED，Runtime 双流、观察和唯一 current 晋升。 |
| WP13-11 | 原完整目标的停止后继、未选项 KEEP、未知未封闭时阻断，配合 WP10-51 的停复用。 |
| WP14-07 | 工程许可、OA 决定、SPACE 实际采用闭环。 |
| WP14-08 | 跨域撤权、未知、迟到与恢复。 |
| WP14-09 | 前滚、旧写者切换和应用兼容回退演练。 |

## 乙一交付授权与逐位置对应

基线为 Main `6d2200ee43cf3dd2c9433d5b5575a6d39d4a88eb`，含甲段 #1588。只增加同库的授权核验和具名接收适配，修订两处归档判定。无新表、迁移、HTTP 路由、权限豁免、启动注册、激活写入或发送调度。甲段的 200、HOLD_OWNER_GATE、UNKNOWN 和不可发送 outbox 保持原义。本文后面的甲段验证数字仅作历史证据。

**真实提供方缺口。** 生产还没有签发、撤销和持有保护的源发布负责人实现。WP13-08 只交 SOURCE_FREEZE，WP10-50 只交 WMS 采用，未发现已分配生产签发及保护接入的责任卡。需要主总控与 SPACE-PUB-01 负责人落实。Program.cs:232、848 保持原注册，测试表和模拟来源只在 CP6.Tests。当前生产不能取到独立授权，也不能靠动作、OA 通过、手填引用或封存票排队。

| 核对位置 | 采用的原件和拒绝条件 |
|---|---|
| 源端 DeliveryBindingOwnedAsync | 原尝试号只用于定位。按可信租户查已提交的登记、原请求人与日志，核原槽、消费者定位、完整字节及封存。接口只返回待核范围。绑定包含原请求人、由可信适配取得的实际发送身份、环境和沙箱、contextRef、adapterRef、站点、发布、冻结绑定与决定引用、前驱、稳定意图、原始 SHA 和长度、原定位、快照、清单、完整成员与依赖和 WMS 语义摘要。 |
| HoldDeliveryOwnedAsync | 在 PhysicalSite 写根内核当前主体、源写权、完整读域、源头、冻结写门、原 cut、逐项观察、WMS 已采用前驱、目录内容、覆盖能力及未决写者重叠。IPublicationDeliveryOwner 按租户和两项引用锁定唯一决定与撤销围栏。Issuer 和决定 Owner 均为 SPACE-PUB-01，Audience 为 SOURCE_DELIVER，决定 ID 非空且与封存票分开，规范正版本和正文 SHA 与围栏指向的完整引用一致；请求人、发送人分别获准。复核两个顶层事务号已提交、当前快照可见且非自写。最后等待后同一数据库时点核决定和围栏有效窗，外层提交回调复核。返回的 DeliveryTicket 只定位本次尝试、原决定、代次和原 SHA，不能替代持久激活。 |
| 原件与两列 | 原始发布引用及版本保持不透明。按租户、站点、设计版、ContentRevision、LogicalId 将 source_refs 原字节与封存快照逐一比对，再核原观察号、操作号、原始内容、状态、映射、前修订和摘要。复用 PublicationManifest.Assess、ProducerDigests 和 WMS 原摘要算法，不重绘信封。LegacyPublishVersion 按旧 S、原观察 PublishVersion、原生 ETag 和 cut 的 SourcePublishRevision 核。SourceLocationRevision 是 1 至 9223372036854775807 的规范十进制文本，native 原值另留。两列即使同号也必须有证。 |
| WMS ReceiveAsync | 原定位同体重放仍按已收运输查回。新收件只有 IBoundSpaceAdoptionSourceV1 能按完整封存包和原 cut 返回两列。逐项核原 ETag、旧版本和信封修订，计划 Revision 与 B.Version 仍取旧号。DELTA 省略项必须能沿已采用原前驱还原并匹配旧 B。完整目标无独立分区时不许拆分。普通旧来源沿用旧比较。 |
| WMS 保护与原结果 | CurrentOwnedAsync 从已提交原件取得信封内的封存引用，另核独立决定、受众、实际消费者、撤销代次和有效期。GuardCurrentOwnedAsync 核真正准备后产生的 executionId、candidateDigest、scopeDigest 和保护引用，MatchesOutcomeOwnedAsync 逐字节核原动作与外部原回执，DispatchAsync 只准事务外。没有把执行号提前当成交付前提。WMS 独立决定和确认，Space 未代发业务命令。 |

### 乙一内部入口的权限与锁序

上述三个 HTTP 入口完整保留前文从恢复准入、会话、强制审计到读门和 Main 日志的清单。下列是内部参加者，无新增 HTTP 或页面。均需所列模式 USAGE、读表 SELECT、被调用函数 EXECUTE 和原有锁权，不能把普通 GET 角色当作写者。测试角色授权仅用于隔离库。

| 入口 | 事务和权限增量 |
|---|---|
| 源端待核范围与授权 | Main Owner ReadCommitted，认证、PhysicalSite 公共图和原动作后，读已提交尝试和封存归属。沿 SpaceFrozenWriteGateService.HoldRootsAsync 复用租户 Target 事务咨询锁（hashtextextended、pg_advisory_xact_lock、current_setting、set_config），再对 Space_Model、Space_ModelVersion 取 FOR UPDATE，按 cp6_space_gate_v1.heads.lock_xact 复用根锁，需该列 UPDATE。读取甲段原件清单及 cp6_space_source_v1.observations、Main 原操作。无交付票写入。 |
| 当前性检查及其内层 | 另读 Space_ElementCommandBatch、Space_GenerationRun、Space_Job、Space_JobAttempt、cp6_space_gate_v1.job_inputs；cp6_wms_space_target_v1.definitions、prechecks；cp6_wms_adoption_v1.intakes、decisions、writers；cp6_space_bin_v1.anchors。按原完整目录门查仓库、库位、站点、层级和物理位置。设计投影还读 Space_Model、Space_ModelVersion、Space_LocationRevision、Space_DesignAttribute、Space_FloorRevision、Space_RackRevision、Space_RackLevelRevision、Space_Location。Space_Floor、Space_Location、T_WmsBin、cp6_location_draft_v1.locations、cp6_location_control_v1.controls 用 SHARE，需 UPDATE 等锁权。另读 cp6_warehouse_draft_v1.warehouses、cp6_location_hierarchy_v1.heads、versions、cp6_physical_site_identity_v1.heads、versions，调用其 payload(jsonb)。CREATE 分支还要新增动作及层级和编码保留能力，本次正样本为 REUSE_EXISTING。 |
| 覆盖能力及撤销围栏 | SpaceAdoptionStoreV1.RequireCoverage 读 pg_trigger，调 cp6_location_draft_v1.ready()，内调 cp6_location_hierarchy_v1.ready()。按 20261216030000_WarehouseSpaceFencesV1 的 WarehouseConsumers 扫 information_schema.columns、tables 和 pg_class、pg_attribute、pg_index、pg_trigger，核 cp6_warehouse_draft_v1.consumer_fences。逐表 SHARE 包括有 TenantId 且带 WarehouseCd/Code/Id 后缀列的 public 基表（排除 T_Warehouse、T_WmsRoleScope），含 Space_DispatchRecommendation、Space_LocationExternalBinding、Space_PutawayRecommendation，再锁 T_InkLot、T_BarcodeAlias、T_InboundOrderDetail、T_InboundReceiptDetail、T_RmaDetail。要求可见完整目录且有相应锁权。20261222190000_SpaceBinAdoptionFenceV1 对 ready() 的补充还要解析 cp6_storage_core.set_rowversion_v1()、cp6_space_bin_v1 等触发器引用，需相应模式 USAGE。批准围栏最后持有，pg_current_xact_id、pg_current_snapshot、pg_snapshot_xmax、pg_visible_in_snapshot、pg_xact_status、clock_timestamp 核提交状态和期限。 |
| WMS 收件及复核 | 需要 cp6_scope_authorization_v1.writers_ready() 的 EXECUTE，内查 pg_trigger、to_regclass、current_setting 和 before_authority_change() 的登记。沿 Location 认证与图、仓库全域读权、cp6_scope_authorization_v1.environment 普通 SELECT 和 fences 的 WF_AUTH 行 FOR UPDATE、Target、原运输与定义/前检、space-receive、绑定和当前性、独立批准、执行意图、收件原件的顺序。原读权限外加上述封存、登记和观察原件 SELECT，不倒取 Space 模型或交付写锁。按 WP10-50 向 cp6_wms_adoption_v1.intakes、deliveries 和 Main 日志追加。cp6_execution_v1 的 intents、aliases、bindings、actions、observations 按原 EI 合同读写。 |
| WMS 准备与采用 | 原命令另核仓库动作、强标签和前驱，预留 writers。外部保护在事务外，回库核原回执，准备和应用分别提交。cp6_space_bin_v1.sources、protections、T_WmsFeatureFlag、cp6_wms_ctrl_v3.gates 取 SHARE，再取 Target、定义与前检 SHARE。FeatureGate.Installed 另对 cp6_mobile_work_v3.entries、T_LabelJob、T_TaskCommandReceipt、T_MobileTask、T_MobileTaskReservation、T_StockSerial、T_StockSerialTransaction、T_LogisticsUnit、T_LpnContent、T_LpnEvent 持 SHARE。沿原 control_snapshot、current_source、native_snapshot、apply、complete 及内层 permits、batches、members、anchors、T_WmsBin、T_Location、作业控制、映射与 decisions 读写和 protect、check_batch、check_decision 延迟检查。仅原 Owner 具备这些权限，不把 WMS 写权授给 Space。 |
| 外部原件 | 正式表、权限和签发主体未定。仅在隔离库模拟 public.test_delivery_owner 与 test_delivery_guard，签发连接负责写入，消费端 SELECT 并持 FOR SHARE 所需的锁权。测试沙箱内执行，不能作为生产授权清单。 |

### 乙一沙箱边界与复测依据

隔离库在两次采用之间保留真正的仓库保护原件。WMS 的写者绑定包含环境、运行模式和沙箱编号。原夹具的历史前驱使用无沙箱模式，不能与新模拟沙箱混用。现在只有实现内部 IPublicationSandbox 的可信封存来源可以指定模拟边界，前驱必须是同环境同一非空沙箱的 SIMULATION，交付来源再核同一编号。未指定沙箱的正式宿主仍只认本环境的 PRODUCTION 且 SandboxScopeId 为空。旧 WMS 写者比较和存储原样保留。

证据根为 `D:/CP6-test-artifacts/WP13-09/b1-20261230T025720Z/`。每步经 heavy-guard，十项目 Release /m:2，单组 --no-build --jobs 1、900 秒，隔离 PostgreSQL 18，端口 55850–55859。red-build、green-build、authority-build、sandbox-build 均 0 编译错误、316 条警告。最后一轮代码指纹见 sandbox-code.txt。

| 原件 | 观察和复用边界 |
|---|---|
| red/results/p001.trx | 仅三个新增反例。原 3/7 先报版本冲突，归档错目标 POST 误报 503，只剩槽时原键查询误报 404。 |
| green/results/p001.trx、p002.trx | SpacePermissionAttributeTests 45/45，无路由、动作或权限清单改动。乙一 4/10，三个红态断言均转绿。复用两个归档用例，其后未改动该分支或非沙箱样本行为。失败涉及测试分部同名 Encode 选错序列化合同，以及 ready() 解析触发器需 cp6_storage_core USAGE。 |
| authority/results/p001.trx | 修正夹具使用 MainOwnerOperationJournalV1.Encode 和隔离角色模式权限，另核准备回执的保护代次和控制修订。6/7，已真实收件，采用被原写者围栏挡住。原历史模式与模拟沙箱不一致，保留失败原件。 |
| sandbox/results/p001.trx | 同一显式沙箱重建前驱和本次交付，8/8 通过，无跳过。保留另一沙箱拒绝。真实旧号 2 的前驱已采用，S 推进到 3，当期封存修订 7。原定位接收并重放得到同一 Canonical，先 RECEIVED 无采用回执，再由 WMS 命令真实 APPLIED、UPDATE 后 B.Version 为 3。保护代次改变使原保护核验失败，已应用结果仍可独立确认。 |
| archive/results/p001.trx | 甲段交付回归 13/13，无跳过。含真实宿主缺 targets 和错目标的同体 404、真实目标 503、断档第三键 GET、普通角色双审计、双连接竞争、40001 整笔重试、提交丢应答和已有前滚。 |
| regression/results/p001.trx | 12/12，无跳过。原版本格式与上限、完整目标和依赖、分块去重、强标签、权限与保护代次、第二成员及回执故障、旧部分成功、复用与 DELTA、WMS 未注册来源的实际 HTTP 宿主。 |

最终按 TRX testId 去重 **80 项通过、0 失败、0 跳过**，其中权限类 45、归档新增 2、同沙箱 8、交付回归 13、原清单和 WMS 回归 12。详见 final-counts.txt 和 final-names.txt。验证以派工基线为准，未合入执行期间共享 origin/main 新增的提交。

### 本段验收覆盖与剩余出口

| 原验收 | 本段证据 | 未完成部分 |
|---|---|---|
| PUB09–12，同发布整目标与映射 | 甲段一槽多尝试，乙一按已登记原定位接收，换别名、操作号、错沙箱和同号缺证均拒绝。完整前检与封存快照逐项比，3/7 为真实封存和接收。 | 乙二、乙三补多次激活、消费运输并发及完整分块重启。新来源 DELTA 多成员贯通留乙三，不能用原 WMS 来源的 DELTA 回归替代。 |
| PUB13–14、K06、K12、K-R2-04 | 原字节 SHA、成员、清单、生产者请求和意图各自核验。实际 WMS 服务按原 cut 计算语义，隔离样本核单成员回执和写入效果，Space 状态仍为 HOLD、UNKNOWN。 | 乙三从原定位消费全部真实回执并核写集逐字段、旧部分成功和确认待办，丙段显示分栏。当前未实现从 Space 读取采用结果。 |
| PUB19–23，原键、当前授权与并发 | 撤销和保护原件仅在测试库模拟。自写及保存点、双连接撤销阻塞、提交前最后等待过期、代次变化、错误引用、不同请求人与发送身份、普通组全程取锁，均在真实原生事务内核验。 | 乙二、乙三补排队和发送时的末检、断在网络各边界后重启、撤权恢复。40P01 未注入，未运行实库、跨域运行门、浏览器和全量。 |

未新增真实签发、保护或分区提供方。测试的独立连接模拟批准、撤销和保护原件，另有历史来源、归档视图及故障注入。真实封存、登记、WMS 原生接收、准备、目录更新、回执和确认均使用产品服务。没有从 Space 执行调度，甲段结果不回写成已采用。

## 甲段 R1 定向验证

DEV-3 从 `5dc133a32e86f396b8a86b85852356e30b2fec99` 开始。证据根为 `D:/CP6-test-artifacts/WP13-09/r1-20261230T013430Z/`。两次十项目 Release /m:2 构建各 0 错误、316 条警告。逐步经 heavy-guard，测试用 --no-build、--jobs 1，隔离 PostgreSQL 18，端口 55850–55859。

| 证据 | 实测与模拟边界 |
|---|---|
| red/results/p001.trx | 只跑新增四例。三个归档反例失败，分别复现退回旧尝试、错误预检号获准登记和可读原件矛盾误报 404。普通角色审计用例通过，原问题是权限清单缺项。 |
| green/results/p001.trx | 修订后的 13 个 SpaceDelivery_ 用例全部通过，无跳过。隔离库用视图隐藏归档行，另改末次编号、快照及配套摘要、批准绑定。实测三入口、同体 404、无新增、保存点内暂存日志、双连接、提交故障和迁移索引有效性。 |
| SpaceDelivery_http_audit_uses_listed_role_for_first_post_retry_and_outcome_recovery | 真实宿主登录建样后，交付全程按清单切普通角色，用约束核实审计身份。缺审计 INSERT 时首次及回放均被拒绝，恢复权限后新登记和回放各写两条审计。普通 GET 无此写入。用约束拒绝结束事件，实测成功动作改答 503，按原键查回第 2 次登记。 |

本轮未跑全量、真实运输、生产迁移或生产数据量下的查询计划。以下保留甲段初版的历史证据，R1 结果单独计数。

## 甲段初版验证与复用

证据根为 `D:/CP6-test-artifacts/WP13-09/a-20261229T234717Z/`。每一步由 heavy-guard 独立加锁。release.slnx 收十项目，run.ps1 用 Release、/m:2，测试以 --no-build、--jobs 1、端口 55471–55479、单组 900 秒执行。隔离 PostgreSQL 18。红态和产品候选构建各 316 条警告，新增探针增量构建 239 条，最终错误码修订增量构建 241 条，四次均零编译错误，无测试写错导致的重编。最终按用例去重 **24 通过，0 失败，0 跳过**，各次历史失败仍保留。

| 原件 | 观察 |
|---|---|
| red/results/p001.trx | 只跑新增两例，实测入口尚为 404、历史末项仍是旧封存迁移。 |
| green/results/p001.trx | 12/12。精确路由、读权限集合、变更权限和九个外部主体拒绝检查。 |
| green/results/p002.trx | 9/9。七个新 PostgreSQL 用例与两条原有 SpacePubRecovery 回归。真实 HTTP 双用户竞争、双连接同键、普通角色、原件损坏、保存点回滚、撤权和旧行摘要。 |
| probes/results/p001.trx | 新增两例。提交拒绝通过。无效交付键返回封存错误码，失败原件保留。 |
| final/results/p001.trx | 2/2。交付非法编号返回 SOURCE_DELIVER_INVALID，80 个补充平面字符可按原键恢复，原封存非法编号和过期条件回归通过。 |

green 之后仅增加两条探针，产品改动只给共用编号校验增加可选报错函数，原入口默认不变，交付入口指定自己的错误码。成功键及其余产品路径、迁移、权限和旧用例输入未改。复用 green 的 21 例和 probes 的提交拒绝，缺陷仅按影响复测。没有将历史失败计入最终通过数。

| 核查 | 实测与模拟边界 |
|---|---|
| 写入和恢复 | 真实 PostgreSQL 事务、复合约束、永久触发器及 Main 日志。用测试钩子在提交前注入失败和 40001，提交后通过拦截器模拟已提交却收不到回包。另装隔离库延迟触发器使 COMMIT 真正失败，以非事务序列证明恰好一次，三类表均零残留。 |
| 原件与权限 | 隔离库模拟历史源、批准、角色、站点和归档介质。改动字节同时重算 SHA、隐藏原行、逐字段改动批准引用共 16 个反例，均未采用损坏原件。真实宿主验证跨租户和无读权等 404 字节同体。普通数据库成员从取锁前切换，实跑服务并撤组，HTTP 会话试验与角色试验分开。 |
| 未测 | 没有物理断网、重启进程故障注入、真实交付批准、网络发送、WMS 新采纳、浏览器、生产迁移或全量回归。未单跑 Space.IntegrationTests 和 RuntimeProbe 宿主，清单变更静态核对，实际前滚和完整安装后的原有写入由 CP6.Tests 覆盖。未执行远端采用、Actions 或部署。 |
