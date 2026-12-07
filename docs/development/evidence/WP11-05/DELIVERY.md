# WP11-05 信用政策和 Credit 到 GL 身份 Registry

Main 线 DEV-2，执行人 CP6-EXEC。总控 CLI 派工文件写入于 2026-12-06 23:35:53 UTC，席位于 23:40:40 UTC 登记。按派工时间计，停模线为 2026-12-07 02:35:53 UTC。远端基线 `fa9ba4094db147442ac9dd23c25921439601b696`，树 `d2ed55751f685113afe6e957d77b0f07da2cb4dc`。

[派工卡](D:/CP6-test-artifacts/WP11-05/WP11-05-CARD-20261206.md) · [原卡](../../task-plans/WP11.md#wp11-05) · [信用设计](../../../design-handbook/modules/FIN-CREDIT-01.md) · [身份适配补充](../../../design-handbook/remediation/04-finance-correction-contracts.md#1-ops-if-001creditgl-的无损身份绑定) · [原 AC 目录](../../assessments/20261011/catalogs/commercial-finance.json#L21653)

S01-03、S01-10、WP02-10、WP02-13、WP04-02 及拆分余卡 WP02-13b 均核为 DONE。DEV-2 为 CP6 固定席位。开工时远端未见 `codex/wp11-05` 或同卡 PR，已登记本地任务分支。与 DEV-1 的 WP11-12 互斥资源无交集。Core 审查目录属于两个迁移的共同生成物，由总控按合并顺序重生成。

## 范围与验收

| 原卡范围或验收 | 实现与证据 |
| --- | --- |
| 五维 Credit 到 GL scope binding、四轴 alias、六字段 Ref 原 UTF-8 和摘要 | `CreditGlRegistryV1` 使用受信租户和账套双向查找。完整 source 和 target 占用唯一根，四轴逐值匹配各自批准证明。原串、原 JSON UTF-8、原内容摘要和新适配绑定的域分离摘要分别核对。 |
| consumer type／purpose 白名单、退休后继及 `accountingAuthority=NONE` | 受信库按租户、账套、主体、consumer contract、原 owner/type/purpose 登记。当前操作持 Scope 共享锁，退休在相同根上取排他锁。旧操作键查回固定版本，读门在辨别缺失、重放和冲突之前。 |
| 有效期信用政策、六类规则和四类缺失／零处理 | 有效区间为左闭右开，PostgreSQL 排斥约束逐动作保护。ACTIVE 需要精确财务批准，任一显式无限额需要所选版本对应的 Owner 理由证据。六类各一次，方向、纳入规则、必需与最大时效均独立。 |
| 正例，同 owner/id/version 不同 type | `WP1105_reference_type_and_long_unicode_survive_both_scope_directions_and_gl_is_fenced` 登记同值两种 type，并逐一回读各自五字段目标和完整原对象。 |
| 正例，长 Unicode 以无损 alias 绑定，历史原 bytes 可回溯 | 同一用例核对 200 个 Unicode 标量、组合字符、原空白、Scope 原控制字符及 bytea 原字节。退休回执用例在后继生效后仍按原版本回查。 |
| 反例，null／zero 不继承旧无限额 | `WP1105_effective_policy_uses_committed_interval_and_explicit_missing_zero_unlimited_modes` 分别显示 BLOCK／ZERO、MANUAL_REVIEW 和带批准证据的显式无限额。WP11-65 旧表原 null／0 分别保真，只有带当前 FIN-CREDIT 专业原件的 BP 引用可向新政策供给额度。 |
| 反例，Credit PASS／Ref 不成为 GL 经济 source | 实际主线 `GlSourceWireV1.Envelope` 拒绝适配器 Owner 拟制的入站事件。原 Ref 的用途和新目标摘要只授权身份适配，WP11-14 的封闭来源入口继续承接经济事件。 |

## 原合同与运行边界

- `GET /api/fin/credit/v1/policies/effective` 使用服务器签发的 `X-Finance-Context` 和当前授权。支持原动作、毫秒 UTC `asOf` 及可选原法人定位，用完整冻结 `CreditPolicyView` 和 ETag 返回。缺政策给 422 `POLICY_UNAVAILABLE`，非法字段给 400 `INVALID_FIELD` 与 JSON Pointer。当前对象不可读和缺失给同体 404。具备对象读权且信用字段被遮罩时，三个敏感字段均为 null 并列入 `redactedFields`。
- `GET /api/fin/credit/v1/bindings/uses?operationKey=` 给当前有权的原主体返回身份适配回执。原键自然作用域为可信完整 Scope 和固定 `IDENTITY_ADAPTATION_ONLY` 用途。回执保存两 Scope、两 Ref、固定 binding 版本、原请求摘要。遮罩或撤销 consumer 资格时，原键查询和冲突分支与缺失同体。这个入口使用补充合同的 `BindingUse`，C13 的业务终态依原下游实现。
- 下游在同一真实 Main PostgreSQL UoW、当前 IAM 及专业 Owner 门内调用参加者。`FindCurrentInUowAsync` 双向定位可读 Scope 版本。`UseInUowAsync` 消费准确 pin 和已登记的 consumer，已确认 40001 由外层整笔重试，提交结果未知时查原键。`ResolveHistoricalInUowAsync` 在当前披露下回读原六字段与 UTF-8。两个历史入口均不重新发放当前使用资格。
- `EffectiveInUowAsync` 为完整 Cut 提供有效政策原件。政策选择使用有效业务时间和当前事务可见的已提交版本。`ReadCurrentPartnerLimitInUowAsync` 先进入 WP04-02／WP11-65 伙伴原件读门，再查当前政策。没有可信 FIN-CREDIT 原件给 `LIMIT_UNPROVEN`，已核证的空值才进入缺额度分支。额度解析复用 S01-03 的 `CreditAmount`，S01-10 的存储映射用边界向量核证。AR、汇率、预留和敞口计量由相应下游完成。
- 订单新建页复用当前选率的服务器账套上下文，按当前身份和请求代次显示缺失及零模式。切换账套或撤权立即清理提示。此查询独立于旧订单保存及旧信用提示，历史 `/api/orders/credit-check` 和 `/api/fin/ar/credit/check` 仍按旧观察合同返回。
- PostgreSQL 迁移为前滚，初始无新政策、登记或业务回执。业务角色按原表直接 ACL 加 schema USAGE 派生。专业 Owner 证据、登记人和白名单由有权维护角色配置。隔离验收用 SIMULATED 原件。正式政策、真实批准者、跨租户生产身份映射和消费者采用仍为 UNPROVEN。

## 剩余出口与依赖边

| 任务定义直接边 | 剩余出口 |
| --- | --- |
| WP11-06 → WP11-05 | 联合 WP11-62 的 AR 原义务、收款贷项效果、吸收和 frontier。完成 C03/C04 完整上下文、C05、C13 EVALUATION、旧订单全集，以及真实 BP 权证和正式 FIN-CREDIT 额度来源。继续由 WP11-07 完成业务原键、C06/C07～C12、特批、Sales/AR 最终 UoW 和信用 writer 约束。 [依赖](../../task-definitions.json#L21873) |
| WP14-06 → WP11-05 | 用实际专业政策、批准者、平台及 GL alias 分配、准确版本和独立原业务效果完成全链验收。Credit PASS、GL Completion、实际资金、源 Owner Apply 与物理完成各自保留证据。 [依赖](../../task-definitions.json#L31112) |
| WP14-08 → WP11-05 | 使用精确产物验证跨域旧权撤销、unknown、迟到返回和实际消费者按原键恢复。 [依赖](../../task-definitions.json#L31734) |
| WP14-09 → WP11-05 | 经单独批准演练真实库前滚、旧 writer/PrimaryWriter 切换、历史数据与前向恢复，核对实际租户授权、部署环境和资产版本。 [依赖](../../task-definitions.json#L32144) |

WP11-65 较早交付报告把 OPS-IF-001 的登记写给 WP11-07，本轮以现行任务定义由本卡交付登记，实际业务消费仍由下游接入。C03 完整金额遮罩含 AR Cut，归 WP11-06。OPS-IF-042 的冻结向量 SV-01/SV-02 是 C06 Reserve 请求，WP11-07 以原入口、原回执及零副作用核证。本卡 C02 的 400／Pointer 实测仅适用于其自身的读取请求。

## 原 AC 和必需修订

以下逐项口径只登记本地隔离证据。完整原业务验收及生产采用保持原台账口径。01～04 为原目录 `AC-FIN-CREDIT-01-*` 后缀，R1 为 `AC-FIN-CREDIT-R1-*`。

| 原项 | 场景 | 本卡证据或接续 |
| --- | --- | --- |
| 01-01 | 有效政策唯一 | 本卡政策选择、间隙、排斥约束；WP14-06 实际政策 |
| 01-02 | 缺失模式必填 | 本卡封闭政策校验；WP14-06 实际政策 |
| 01-03 | null 阻断 | 本卡 BLOCK；WP11-06 实际评估，WP11-07 零预留 |
| 01-04 | null 人工 | 本卡 MANUAL_REVIEW；WP11-06 HOLD，WP11-07 特批 |
| 01-05 | null 显式无限 | 本卡准入证据；WP11-06 实际 PASS 和原证回执 |
| 01-06 | zero 零额度 | 本卡 ZERO；WP11-06 评估和 WP11-07 预留 |
| 01-07 | zero 显式无限 | 本卡版本和理由核对；WP11-06 实际 PASS |
| 01-08 | BP 当前使用 | WP11-06 接 BP 原件，WP11-07 销售事务 I02 |
| 01-09 | BP 冻结竞争 | WP11-07 销售终门及冻结竞态 |
| 01-10 | AR 同 Cut 分页 | WP11-06 采用 WP11-62 完整 Cut |
| 01-11 | 收款防双扣 | WP11-06 收款与吸收守恒 |
| 01-12 | 贷项防双扣 | WP11-06 贷项与吸收守恒 |
| 01-13 | FX 缺失 | WP11-06 必需准确汇率与 UNKNOWN |
| 01-14 | 来源时效 | 本卡规则保留 maxAge，WP11-06 实际 Cut |
| 01-15 | H09 隔离 | WP11-06 信用观察与 WP04-15 ATP |
| 01-16 | QTN 来源 | WP11-06 评估主体和 WP04-14 草稿来源 |
| 01-17 | 服务端订单金额 | WP11-06 评估主体，WP11-07 终核 |
| 01-18 | 金额遮罩 | 本卡 C02 遮罩，WP11-06 完整 C03 金额单元 |
| 01-19 | 极值及 8 位小数 | 本卡 S01 PG 往返，WP11-06 完整敞口求和 |
| 01-20 | 旧服务边界 | 本卡迁移保存 null 和 0、空政策表，WP14-09 生产旧写者演练 |
| 02-01 | Check-only | WP11-06 C05 持久评估，不形成预留 |
| 02-02 | Reserve pass | WP11-07 预留决定同事务 |
| 02-03 | 竞争 A | WP11-07 伙伴锁正向竞争 |
| 02-04 | 竞争 B | WP11-07 伙伴锁反向竞争 |
| 02-05 | Unknown | WP11-06 UNKNOWN 来源，WP11-07 零预留 |
| 02-06 | 超限 | WP11-07 完整额度及写点校验 |
| 02-07 | 同体重放 | WP11-07 业务预留原回执 |
| 02-08 | 异体重放 | WP11-07 业务命令冲突 |
| 02-09 | 政策改变 | 本卡政策版本定位，WP11-07 终门 POLICY_CHANGED |
| 02-10 | AR 改变 | WP11-07 终门 EXPOSURE_CHANGED |
| 02-11 | 订单改变 | WP11-07 终门 ORDER_CHANGED |
| 02-12 | 过期 | WP11-07 原预留 EXPIRED |
| 02-13 | 后继 | WP11-07 预留前驱与后继 |
| 02-14 | 释放重放 | WP11-07 C08 原释放收据 |
| 02-15 | 仅最终消费 | WP11-07 内部参与与端点核对 |
| 02-16 | 消费后释放 | WP11-07 预留终态 |
| 02-17 | 预留转订单 | WP11-07 Sales 同事务转移 |
| 02-18 | 订单转 AR | WP11-07 FinArFinalPost 互斥 |
| 02-19 | 提交未知 | WP11-07 Reserve C13，WP14-08 实际链 |
| 02-20 | 安全视图 | WP11-07 C07 当前字段读权 |
| 03-01 | 申请不可变 | WP11-07 C09 原申请 |
| 03-02 | 批准边界 | WP11-07 C10 有界决定 |
| 03-03 | 拒绝 | WP11-07 C10 拒绝结果 |
| 03-04 | 撤销先赢 | WP11-07 最终动作竞争 |
| 03-05 | 动作先赢 | WP11-07 保留已提交历史 |
| 03-06 | 到期 | WP11-07 特批时效 |
| 03-07 | 使用次数 | WP11-07 特批计次 |
| 03-08 | 错订单 | WP11-07 完整主题 |
| 03-09 | 错动作 | WP11-07 保护动作绑定 |
| 03-10 | 超金额 | WP11-07 特批最高额 |
| 03-11 | 政策换版 | WP11-07 终门重核 |
| 03-12 | 批准人撤权 | WP11-07 人员当前权限 |
| 03-13 | 证明缺失 | WP11-07 特批证据披露 |
| 03-14 | UNKNOWN 不豁免 | WP11-07 特批保持 UNKNOWN |
| 03-15 | 最终权限 | WP11-07 动作拒绝 |
| 03-16 | 决定遮罩 | WP11-07 C12 披露 |
| 03-17 | 决定重放 | WP11-07 C10 原键 |
| 03-18 | 决定竞争 | WP11-07 单后继和竞态 |
| 03-19 | 不改额度 | WP11-07 证明业务特批不改原政策及 BP |
| 03-20 | 审计 | WP11-07 特批完整审计 |
| 04-01 | H07 报价来源 | WP04-14 和 WP11-06 带版本的订单主体 |
| 04-02 | H07 直接来源 | WP04-14 和 WP11-06 原外部键 |
| 04-03 | BP 双用途 | WP11-07 真实 SALES_CONFIRM I02 |
| 04-04 | 冻结终门 | WP11-07 销售同事务复核 |
| 04-05 | 同 UoW | WP11-07 正式 Sales/AR 参加者 |
| 04-06 | 假 HTTP 原子 | WP11-07 终门拒跨事务 |
| 04-07 | 全锁序 | WP11-07 完整 15 类锁和实际写者 |
| 04-08 | 最终版本变化 | WP11-07 旧 PASS 不产生业务效果 |
| 04-09 | 原子回滚 | WP11-07 Finance 与 Sales 业务写集 |
| 04-10 | Outbox | WP11-07 真实终门输出 |
| 04-11 | 页面前驱 | 本卡 C02 提示，WP11-06／07 全流程 |
| 04-12 | 写权撤销 | WP11-07 新动作撤权 |
| 04-13 | 读权撤销 | WP11-06／07 C13，WP14-08 跨域 |
| 04-14 | ATP FOUND | WP04-15 实际观察与 WP11-06 信用边界 |
| 04-15 | ATP UNPROVEN | WP04-15／WP11-06 真实未证页 |
| 04-16 | ATP 非信用 | WP04-15／WP11-07 双门 |
| 04-17 | SHIP 门 | WP11-07 SHIP 独立重新核定 |
| 04-18 | 取消释放 | WP11-07 Sales 专用减少 |
| 04-19 | 切换 fence | WP11-07 实现门，WP14-09 采用 |
| 04-20 | 无供给副作用 | 本卡无 GL 经济来源，WP11-06 实测 C05 业务隔离 |
| R1-01 | 收款吸收 | WP11-06 固定 Cut 70 守恒 |
| R1-02 | 贷项吸收 | WP11-06 固定 Cut 80 守恒 |
| R1-03 | 更正后继 | WP11-06 互斥后继和历史 |
| R1-04 | 预留互斥公式 | WP11-06 三类口径守恒 |
| R1-05 | 确认到发运 | WP11-07 delta 0 |
| R1-06 | 部分发运 | WP11-07 delta 0 和物理历史 |
| R1-07 | 订单增量 | WP11-07 25→32 仅占 7 |
| R1-08 | 取消已确认 | WP11-07 32→0 单向减少 |
| R1-09 | 后继动作竞争 | WP11-07 唯一 lineage 头 |
| R1-10 | C05 丢回包 | WP11-06 EVALUATION 原 C13 |
| R1-11 | C05 键冲突 | WP11-06 EVALUATION 去重 |
| R1-12 | C05 后继 | WP11-06 UNKNOWN 到完整 Cut |
| R1-13 | C05 撤销披露 | WP11-06 原 C13，WP14-08 跨域 |
| R1-14 | 未知字段 | 本卡 Ref 封闭与 C02 Pointer，WP11-07 原 Reserve 向量 |
| R1-15 | 金额非法 | 本卡 p38/s8 拒非规范，WP11-06／07 原业务写入 |
| R1-16 | 本域 Rev | 本卡绑定及政策校验，WP11-06／07 原评估和预留版本 |
| R1-17 | Owner 语义版本 | 本卡 Ref UTF-8 无损回读，WP11-06 业务源采用 |
| R1-18 | BP I02 无损 | WP11-07 真实 Sales I02 原件和回滚 |
| R1-19 | ATP 主体绑定 | WP04-15 ATP 与 WP11-06 评估 |
| R1-20 | 切换激活 | WP11-07 writer 门，WP14-09 真实演练 |
| R1-21 | 切换后旧 writer | WP11-07 writer epoch，WP14-09 演练 |
| R1-22 | 允许切回 | WP14-09 通过授权验原约束 |
| R1-23 | 禁止切回 | WP14-09 已有新效果时前滚 |
| R1-24 | 旧回包丢失 | WP11-07 原墓碑，WP14-08／09 跨域及切换演练 |

| 修订验收 | 场景 | 本卡证据或接续 |
| --- | --- | --- |
| OPS-IF-001-POS | 200 字符身份与可逆 alias | 本卡 PostgreSQL 原字节和五维双向读取，WP14-06 实际注册。 |
| OPS-IF-001-NEG | 跨 mode、重复绑定、少 type／摘要错 | 本卡封闭 wire、当前头和精确原证明约束，WP14-06 实际上下游。 |
| OPS-IF-002-POS | 38 位全 9、8 位小数 | 本卡按已采用精确合同验系数和 scale 往返，WP11-06／07 正式写集和回执。 |
| OPS-IF-002-NEG | 39 位、指数、负零 | 本卡准确额度入口拒绝，WP11-06／07 原业务动作和回执。 |
| OPS-IF-042-POS | 原 Reserve 合法封闭 DTO | WP11-07 C06 原操作和回执，本卡核对冻结向量。 |
| OPS-IF-042-NEG | 原 Reserve SV-02 额外成员 | WP11-07 C06 验 400、Pointer 及零写入。 |

## 交付自查

| 检查项 | 证据或适用范围 |
| --- | --- |
| A1 | `CreditRegistryStoreV1.cs:28` 统一主体、动作、字段、数据范围和账套读门。`CreditPolicyRegistryPostgreSqlTests.cs:153` 比对撤销白名单、字段、范围、动作、成员和菜单以及跨租户的结果。`WP1105_actual_credit_http_reads_closed_policy_wire_and_hides_original_use_after_permission_change` 用真实 HTTP 比对 404 正文逐字节一致。C02 获准读对象并遮罩模式时，按原冻结响应返回 null。 |
| A2 | `CreditRegistryStoreV1.cs:178` 将原键、当前主体和消费白名单合在一次 SQL 读。`WP1105_whitelist_and_scope_successor_keep_original_replay_and_hide_on_revocation` 比对缺失、撤权以及冲突的隐藏响应，并断言缺失与消费撤权的原键查询只有一条且相同的 SQL。 |
| A3 | `CreditPolicyOwnerV1.cs:41` 复用 IAM 当前事务和服务器财务上下文，`CreditRegistryStoreV1.cs:34` 读主线 PostgreSQL 汇总权限。`WP1105_whitelist_and_scope_successor_keep_original_replay_and_hide_on_revocation` 验菜单停用、动作撤销和当前成员边。 |
| A4 | `CP6.Tests/OwnerPermissionRoutes.cs:378` 以 GET＋完整路由登记，`CreditPolicyPermissionAttributeTests.cs:9` 核对两个路由及实际过滤器。权限反射组同时核对主线既有列表。 |
| B1 | `CreditControlController.cs:25` 的旧 Check 原样保留，`CreditControlServiceTests` 四个既有场景和 `Ordinary_order_auxiliary_credit*` 验旧行为。 |
| B2 | N/A。两个新增 GET 使用独立路由，原订单及历史信用入口的 DTO、模型绑定和状态码没有改动。由主线对照和既有用例核对。 |
| B3 | N/A。订单页新增独立提示。原保存、信用业务调用和响应仍沿用原路径，`OrderDraftReplacement.spec.ts:130` 断言查询提示不调用创建。 |
| C1 | `CreditIdentityContractV1.cs:100` 使用类型化 GL 租户 UUID，Credit 侧原各轴为专业业务串并逐字节比较。`OrderEntryView.vue:203` 使用主线 UUID 语法并转小写后匹配财务上下文。 |
| C2 | `CreditIdentityContractV1.cs:67` 保留外部原值和摘要。GL 端适配目标按主线约束校验，`WP1105_identity_rejects_unverified_proof_altered_bytes_duplicates_and_noncanonical_target` 验证。 |
| C3 | `OrderDraftReplacement.spec.ts:130` 提供大写财务上下文 UUID。`CreditPolicyRegistryPostgreSqlTests.cs:103` 拒绝非规范 GL 目标和改变原 UTF-8 后仍带旧摘要的输入。 |
| D1 | `20261206234040_CreditPolicyRegistryV1.cs:255` 及 :284 按直接 ACL 和 schema USAGE 推导。`WP1105_forward_migration_preserves_legacy_limit_bytes_and_uses_direct_acl` 验证有原表 ACL 无 schema USAGE 时无新授权。 |
| D2 | `20261206234040_CreditPolicyRegistryV1.cs:297` 按逐表权限派生。相同迁移用例验证只有政策读取权时无法读取原 Ref 或回执。 |
| D3 | `CreditPolicyMigrationPostgreSqlTests.cs:48` 先配置默认直授，迁移后逐类确认 PUBLIC 和纯成员零直授。该夹具的真实组成员可读写隔离原回执，撤组后两权均消失。 |
| D4 | `CreditPolicyMigrationPostgreSqlTests.cs:22` 迁移前后逐份对比伙伴与 BP Owner 版本原件的 SHA-256，涵盖 null、0、正额度。`20261206234040_CreditPolicyRegistryV1.cs:318` 只支持前滚。 |
| E1 | N/A。新增政策只读观察，没有浏览器恢复记录。`OrderEntryView.vue:119` 的采用路径在身份变更时清理选择和旧身份的既有 FX 记录。 |
| E2 | N/A。新增政策只读观察，无命令键、写入或技术重试。原单 FX 同键同体恢复由既有订单 spec 覆盖。 |
| E3 | `OrderEntryView.vue:208` 对成功与异常统一检查当前身份、归一化账套和请求作废状态。`OrderDraftReplacement.spec.ts:130` 覆盖大写财务上下文、账套转换、旧响应迟到和撤权。 |
| E4 | N/A。新增观察没有提交键。当前订单的清空与替换沿用既有 store 路径，组件用例包含实际工具条及替换票面操作。 |
| E5 | `OrderEntryView.vue:227` 将可读政策枚举交由 `creditPolicyMessages.ts` 本地化。查询错误或无读权显示统一提示，读取没有业务写入决定。 |
| E6 | 见下方响应比较盘点。`OrderDraftReplacement.spec.ts:157` 覆盖两个模式字段同缺、单侧缺与 null。 |
| F1 | `CreditGlRegistryV1.cs:103` 参加者走外部原生事务且不自行提交。`WP1105_recovery_rolls_back_competing_effect_and_recovers_lost_commit_by_original_key` 验外层回滚无孤儿。 |
| F2 | `CreditPolicyOwnerV1.cs:41` 复用 IAM 的已知中止重试，写入参加者让外层处理 40001。`WP1105_scope_retirement_waits_for_shared_use_and_stale_postgresql_snapshot_retries` 见真实 40001，重开事务读当前版本。恢复用例注入真实 COMMIT 后回包丢失，按原键取相同回执。 |
| F3 | N/A。信用政策和身份登记交付范围不含经济批次。写多批次资金、额度占用或业务结果的事务在各接续卡执行。 |
| G1 | 本报告「剩余出口与依赖边」逐项列出 WP11-06、WP14-06、WP14-08 和 WP14-09 的直接依赖，以及 WP11-07 后续采用。 |
| G2 | `CreditControlController.cs:30` 和 `:64` 是真实 Main 程序的消费者，读取有效政策和 Registry 回执。HTTP 及 PostgreSQL 测试采用隔离模拟权威原件，订单组件有调用覆盖。正式来源与下游接入列在剩余出口。 |

| 响应比较 | 当前匹配输入 | 缺字段处理 |
| --- | --- | --- |
| 订单只读政策 | 当前新建页、主体身份戳、归一化账套、当前查询代次，且响应为 ACTIVE／ORDER_CREATE、`modesVisible=true` | 没有请求回执的双边比较。缺账套不发查询。响应缺任一必需字段不能应用。用 `Object.hasOwn` 对两个模式逐项核对，null、undefined、空串和未知枚举均落入不可读提示。无数字匹配字段。 |
| Registry 原键查询 | 服务端以可信账套、原键和当前主体查询固定回执 | 有且可读的已提交原件才交付回执。暂无订单前端回执比较入口。 |

## 改动文件

- 服务：`CP6.Core/Services/Fin/` 下的 `CreditIdentityContractV1.cs`、`CreditGlRegistryV1.cs`、`CreditRegistryStoreV1.cs`、`CreditPolicyContractV1.cs`、`CreditPolicyOwnerV1.cs`。
- PostgreSQL：`CP6.Persistence.PostgreSql/Migrations/Core/20261206234040_CreditPolicyRegistryV1.cs`，及 `CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.json`。
- API：`CP6.WebApi/Controllers/Fin/CreditControlController.cs`、`CP6.WebApi/Program.cs`。
- 前端：`cp6.web/src/api/fin/creditPolicy.ts`，`cp6.web/src/views/erp/` 下的 `OrderEntryView.vue`、`OrderDraftReplacement.spec.ts`、`order/creditPolicyMessages.ts`。
- 后端用例：`CP6.Tests/Fin/` 下的 `CreditPolicyRegistryPostgreSqlTests.cs`、`CreditPolicyMigrationPostgreSqlTests.cs`、`CreditPolicyPermissionAttributeTests.cs`，及 `CP6.Tests/OwnerPermissionRoutes.cs`。
- 证据：本文 `docs/development/evidence/WP11-05/DELIVERY.md`。

## 主线对照

| 口径 | 派工基线 | 候选核对 |
| --- | --- | --- |
| 新 Owner 结构 | 隔离 PostgreSQL 在 `fa9ba409` 运行新用例，`WP1105_core_migration_installs_empty_credit_owner_registry` 首次运行符合预期地失败。红测 0 通过、1 失败，TRX SHA-256 `820f9a6335b268fb72bea1d0c08ee5df6c79797e1bedaef8ee6990b0ad2d8cd9`。 | 单独验成功能、迁移及读门后，纳入最终受影响集。 |
| 旧信用和订单调用 | 对照主线服务、控制器旧动作、Web 订单 store 和原入口 DTO，静态检查未见旧合同变化。 | 重放既有 `CreditControlServiceTests`、订单辅助信用、伙伴财务原件、订单计算／回查与 Vue 草稿用例。 |
| GL 和 AR 采用 | 主线已采用 WP11-14、WP11-62。 | 真实 GL 封闭来源拒绝信用适配引用，相应既有 GL 与 AR 迁移用例纳入受影响集。 |
| 身份目录和权限 | MAIN-HEALTH-06 的 110 条对照表第 22、23 项目录安装与恢复基线通过。既有反射豁免保留，并按动词和路由扩充两个入口。 | 最新 PostgreSQL 18 逐对象重生成只新增本卡对象。依赖目录的 Git blob 仍是 `052222c587e9b08a181b1af805e5ae4207798b27`。实际安装、恢复、目录及权限反射和种子纳入受影响集。 |
| 迁移、财务范围与并行资源 | 隔离迁移自 WP11-62 已采用历史点开始，按原表 ACL。DEV-1 的预算入口及其资源清单独立。 | 旧额度逐份摘要相等。候选路径与 WP11-12 的五个预算文件及 `Main:fin-bud-owner` 无交集。仅 Core 生成目录存在合并顺序约束。 |

## 验证范围

- PostgreSQL 18 使用本卡的隔离数据目录，固定分配 55471 和 55473。实际 Main HTTP 使用席位范围 55474～55479，测试探针核对实际端口。各 .NET 分组先用 `--list-tests` 确认选择，按各自夹具串行执行。订单后端只选取普通录入信用、账套和已采用的 BP 原件调用。按类名共享夹具的调价审批慢用例未纳入。
- `IdentityDirectoryConfiguredHttpMatrixTests`、`IdentityDirectoryConfiguredHttpPostgresTests`、`IdentityDirectoryHttpPostgresTests` 未跑，原因：席位并行。它们使用动态 HTTP 端口。非动态目录守卫、真实 CLI 安装及丢回包恢复均在受影响集。
- 前端核对依赖锁与已安装的 426 项一致。维持两个受影响 spec、`vue-tsc --build --force` 和 Vite 生产构建。本地验证使用隔离模拟数据。正式生产原件、跨域采用及切换演练对应上表的剩余出口。


## 最终验证与交付

.NET 受影响集为 271 通过、0 失败、0 跳过。后端验证树为 `fd27cee19d445434f76d9e2a12d57cf761ccb4d2`。最终源码树为 `1c54b056a6c8440e68436e2fe1aa59076b894d1c`。两树唯一差异是前端信用政策请求配置沿用项目现有 Axios 写法，用于修正首次 `vue-tsc` 报告的 TS2353。后端输入相同，复用该树上的 .NET 结果。前端复验为 Vitest 52 通过、`vue-tsc --build --force` 通过、Vite 生产构建通过。

执行证据在 `D:/CP6-test-artifacts/WP11-05/exec-20261206T234040Z`。各组目录含 `listed.txt`、`done.json` 和 `tests.trx`。最终汇总为 `verification-summary.json`，最终前端报告为 `affected-web-confirmed/done.json`。Core 目录在 `catalog-confirmed` 用 PostgreSQL 18 迁移到最新后生成，生成器 1 通过、0 失败，TRX SHA-256 `95042d9b83b852a438736ece2512eef625a34b124e467e9f0b49e9109dd1e64e`。

| .NET 组 | 总计 | 通过 | 失败 | 跳过 | TRX SHA-256 |
| --- | ---: | ---: | ---: | ---: | --- |
| affected-finance | 34 | 34 | 0 | 0 | `44bd6727be26849a03576e7f374cc413cfd992b32b7df4467d7a1957ce2c3255` |
| affected-migration | 16 | 16 | 0 | 0 | `5948259e6d387cea8f28ce3ccacb437ee3f715282963d5be46fd1c542d775fd5` |
| affected-permissions | 19 | 19 | 0 | 0 | `4c106a190849762bef90619052a051da8b12fa748ce5dd87f512f962dcc563c2` |
| affected-directory-config | 18 | 18 | 0 | 0 | `cf737e748853de8ae88fcbca1e8816a196ad10ec84158b6ac97b00ad15e2cd88` |
| affected-directory-crm | 11 | 11 | 0 | 0 | `402a31231a78450037562a50895a2b38b4a8f4966d8091b9aa841051037659d5` |
| affected-directory-auth | 6 | 6 | 0 | 0 | `a35b2c71ecf77a9de1f12153f6a620f7800cf4c99138c507f988e2e2b4287a97` |
| affected-directory-business | 2 | 2 | 0 | 0 | `1f9a6897c1fd1eac410d823029db363ba4db7a48d211d495e4e341b61c19c760` |
| affected-directory-catalog | 5 | 5 | 0 | 0 | `161f8361e3707dd9d998388a2a2288aed425863a9cdfa5050da8ff78615ed372` |
| affected-directory-install | 1 | 1 | 0 | 0 | `ad40e05b635f3d4fa839d2787436e7dbd3d241e5305cb93d4316374a0accf48d` |
| affected-directory-recovery | 1 | 1 | 0 | 0 | `9092ec6955ecec28e3e629c8e97685725b639db3ba4b32395b47e2c9462c29cf` |
| affected-directory-isolation | 5 | 5 | 0 | 0 | `585cbdfa542605017c330a69f934190d44e1581e95fbe3dbbf7160f29096acdf` |
| affected-directory-tenant | 5 | 5 | 0 | 0 | `2179c3fa57f33d6f4b0d59f0ce59ef034741a71bc91f4129d0214a8a97beb3a6` |
| affected-directory-reader | 9 | 9 | 0 | 0 | `9ae880149229b7f9dd84e74086c5fc1cf4eb1bd7535b4fdd4cfdb73cd827c229` |
| affected-permission-reflection | 130 | 130 | 0 | 0 | `eaec89fae79849aced61dc10c5d3f0834513bbea0862584f376594fcf72ec31e` |
| affected-posting-seed | 9 | 9 | 0 | 0 | `6b57135d7792009cf22fe450fb3ac8cc763935ca0337a15b4a061084bcdc475f` |
| 合计 | 271 | 271 | 0 | 0 | |


完成清理时，已按本卡临时目录调用 `dotnet build-server shutdown`。移除 22 个隔离数据集目录及本卡编译输出，确认端口 55471～55479 已无监听。保留原始日志、TRX 和摘要，见 `cleanup.done.json`。

交付为 DEV-2 的本地分支 `codex/wp11-05`，席位保留给总控逐卡复核。远端 Main 仍为派工基线。同卡远端分支及 PR 均无记录。本次执行仅覆盖本地编译、测试与隔离 PostgreSQL 前滚。

## R1 有效政策仅采用已提交证据

DEV-2 在原分支从 `698a285f64406152da37f3b16b8699b38d268603` 接续，远端主线为 `fa9ba4094db147442ac9dd23c25921439601b696`。总控独立复核发现，已停用的财务批准在恢复事务提交前即被有效政策读取采用。R1 对应 C02 的政策可用性及 `AC-FIN-CREDIT-01-01`、`AC-FIN-CREDIT-01-05`、`AC-FIN-CREDIT-01-07` 的政策和显式无限额依据。原 AC 下游采用及正式权威原件仍按上文「剩余出口与依赖边」推进。 [总控 FAIL 原件](D:/CP6-test-artifacts/WP11-05/coord-verify-20261207T010028Z/RECEIPT.md)

| 判定输入 | 提交边界 |
| --- | --- |
| `policies` | 原迁移的政策插入触发器写入顶层事务 ID，政策行保持不可变。有效区间查询排除本事务登记。 |
| `authority_evidence` 的 `POLICY_APPROVAL` 和 `EXPLICIT_UNLIMITED_REASON` | 原写门在每次插入和更新时记录顶层事务 ID，包括同值更新。有效读取按同一政策修订、摘要、用途和原证明匹配，当前事务修改的行使政策不可用，读取不会回退到旧行。独立连接在提交后可采用新证据。登记校验沿用其同事务证据语义。 |
| `scope_roots` | 触发器登记根的创建事务，根的业务身份及创建事务均不可变。有效读取排除本事务新建的根。已有根的 `write_epoch` 供写门检测竞态，根身份的读取只取已提交的创建结果。 |
| 其余本卡表与主线读门 | `policy_interval_claims` 随政策原子投影并约束区间，政策查询直接读取 `policies`。绑定历史、登记资格、消费白名单、Ref 和回执各在其既有路径使用。调用仍先通过当前 IAM 和账套读门。 |

迁移修改限定为本卡未合并的 `20261206234040_CreditPolicyRegistryV1`。新增事务 ID 字段跟随现有表 ACL，触发器沿用现有函数及 PUBLIC、`aclexplode(proacl)` 清理。Core 目录从最新迁移重生成，只改信用 schema 下三个函数和一个触发器记录。生成的依赖目录与远端主线、返工前的 Git blob 同为 `052222c587e9b08a181b1af805e5ae4207798b27`。 [目录核对](D:/CP6-test-artifacts/WP11-05/rework-r1-20261207T012401Z/catalog-review.json)

`CreditPolicyRegistryPostgreSqlTests.cs` 新增 `WP1105_effective_policy_requires_committed_approval` 与 `WP1105_effective_policy_requires_committed_unlimited_reason`，覆盖恢复、同值更新后回滚、删除后重插，以及提交后从另一连接回读。修复前用原工作分支重现两项恢复断言失败，保留原断言。修复后的同两项随信用组验证。 [红态 TRX](D:/CP6-test-artifacts/WP11-05/rework-r1-20261207T012401Z/red/tests.trx) · [绿态 TRX](D:/CP6-test-artifacts/WP11-05/rework-r1-20261207T012401Z/final-credit/tests.trx) · [A–G 自查](D:/CP6-test-artifacts/WP11-05/rework-r1-20261207T012401Z/SELFCHECK.md)

| R1 验证 | 通过 | 失败 | 跳过 | TRX SHA-256 |
| --- | ---: | ---: | ---: | --- |
| 修复前两条回归 | 0 | 2 | 0 | `3b6c35dc1566bec41102794ab200c6747c47ff48adc17c3604424f76df895e46` |
| 目录生成器 | 1 | 0 | 0 | `723a2f79e47fc82e23b23a26c543381e7b0439912bc3d9181207a0ba9e2c1a30` |
| 信用政策及旧信用组 | 15 | 0 | 0 | `58bbe3d6bcc4a01016edd1a9a2a42307613294afc13a4446f3bd467e61ac66cb` |
| Core 审查目录守卫 | 5 | 0 | 0 | `e70eb4bc176428a308977dfe0834ad9ee1298c6bf665e964af0c91c8b54ea942` |
| 迁移组 | 16 | 0 | 0 | `09556f6eb92865a499ccf1ef1354cc6af64c1a8f21ed0092ae0a49557e17e3f1` |
| 六组权限反射 | 32 | 0 | 0 | `dce44338e332f50f382cf6b835adfbcd138d85a1d6502814bcade2314e65d488` |
| 最终定向合计 | 68 | 0 | 0 | [原件索引](D:/CP6-test-artifacts/WP11-05/rework-r1-20261207T012401Z/TRX-SHA256.tsv) |

定向用例使用隔离 PostgreSQL 18 和明确标记的模拟证据。最终监听记录为 PostgreSQL 55471、实际 Main HTTP 55474，均在 DEV-2 范围。六组权限反射首次列测试时触发本轮预检脚本的命名空间误判，修正后实际执行一次。三个动态身份目录 HTTP 类未跑，原因是席位并行。前端与其他既有验收复用同一源文件上的前次验证。主线尚无本卡政策 Owner，两条回归以返工起点的实际失败作为对照。 [验证摘要](D:/CP6-test-artifacts/WP11-05/rework-r1-20261207T012401Z/validation-summary.json) · [监听证据](D:/CP6-test-artifacts/WP11-05/rework-r1-20261207T012401Z/ports.json) · [前次复核](D:/CP6-test-artifacts/WP11-05/coord-verify-20261207T010028Z/RECEIPT.md)

本轮编译服务器关闭后清理 `work` 中的编译输出和五个隔离 PostgreSQL 数据目录，TRX 原件保留。DEV-2 和本地任务分支留给总控逐卡复核。 [清理证据](D:/CP6-test-artifacts/WP11-05/rework-r1-20261207T012401Z/cleanup.json)

## 同 PR 登记与复核裁定

候选 `8db504c4cff2e4b92ed6386f40dc084b950ca623`，树 `fc36798921de56f66041ef4aedbb3f817ccb28a3`；总控已建立 Draft [PR #1389](https://github.com/GTX537/CP6/pull/1389) 并登记席位。本节与卡级 DONE 均为同一 PR 的候选登记；只有 #1389 合并至受保护的 `main`，且总控核实远端同时包含产品候选与本次台账提交后，本登记才生效。当前不表示远端已经采用、所属目标验收通过或已经部署。前文“同卡远端分支及 PR 均无记录”是首轮交付时的历史观察。

| 轮次 | 结论和依据 |
| --- | --- |
| 总控独立复核 | **FAIL**。候选卡内定向 144 通过、0 失败；独立 PostgreSQL 探针 2 通过、1 失败。唯一阻塞为有效政策读取采用当前事务尚未提交的财务批准。原件：`D:/CP6-test-artifacts/WP11-05/coord-verify-20261207T010028Z/RECEIPT.md`。 |
| R1 返工与验证 | 证据与 scope 根由触发器记录写入事务，有效判定排除当前事务写入。批准及显式无限额证据两条回归修复前红、修复后绿；定向 68/0，含权限反射 32/0。原件：`D:/CP6-test-artifacts/WP11-05/rework-r1-20261207T012401Z/`；返工要求：`D:/CP6-test-artifacts/WP11-05/WP11-05-REWORK-R1-CARD-20261207.md`。 |
| 总控直接复核 | 总控直接查看 R1 增量 diff，裁定 **PASS**；结论记载于 `D:/CP6-test-artifacts/WP11-05/WP11-05-LEDGER-CARD-20261207.md`。精确复核发生时刻未记录；台账核对时刻不是复核发生时刻。 |

所属目标 FIN-CREDIT-01 仍为 `PLANNED`。原 104 项 AC 和 6 项必需修订未因本卡登记而标为目标通过。信用评估和 AR 上下文归 WP11-06，实际预留、特批及 Sales/AR 同事务消费归 WP11-07；实际全链验收、跨域恢复和经授权的真实环境迁移分别归 WP14-06、WP14-08、WP14-09。直接依赖边与每项原 AC 接续见前文表格；本 PR 不新增卡定义。

## 有效时间与迁移登记

有效时间取每轮 `launch.ps1` 最后写入 UTC 至对应 `run.done` 内容中的完成 UTC，不计轮间等待、总控复核或本次台账工作：

| 轮次 | 依据目录 | 起点 UTC | 终点 UTC | 秒数 |
| --- | --- | --- | --- | ---: |
| 首轮 | `D:/CP6-test-artifacts/WP11-05/dispatch-20261206/` | `2026-12-06T23:36:36.9681405Z` | `2026-12-07T00:58:20.6574593Z` | 4903.689 |
| R1 | `D:/CP6-test-artifacts/WP11-05/rework-r1-dispatch-20261207/` | `2026-12-07T01:21:39.5033614Z` | `2026-12-07T01:37:19.9889716Z` | 940.486 |
| 合计 | 两轮原值相加后保留毫秒 |  |  | **5844.175** |

M 卡预算为 14400 秒，未超预算，新增缓冲 0 秒。五项直接前置 S01-03、S01-10、WP02-10、WP02-13、WP04-02 及递归前置和拆分余卡共 19 项均为 DONE；五项直接前置与 WP02-13b 的交付提交已核对包含于开工远端主线 `fa9ba4094db147442ac9dd23c25921439601b696`。

新增前滚迁移为 `20261206234040_CreditPolicyRegistryV1`。迁移及授权验证原件为 `D:/CP6-test-artifacts/WP11-05/rework-r1-20261207T012401Z/final-migration/tests.trx`；按生成器更新 `IdentityDirectoryCoreCatalogV1.json`，仅增加本迁移对象。隔离 PostgreSQL 验证不表示真实业务库已经迁移。
