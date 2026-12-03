# WP05-30 DEV 真实 Claim 与并发最大暴露保护

## 开工与验收

Main DEV-1，CP6-EXEC，分支 `codex/wp05-30`，派工基线 `24a6d213d1b33fc0f14bd3b5e2d2a415fda186e3`。7 个直接前置和递归依赖、拆分余卡合计 66 项，全部 DONE。开工时 DEV-2 的 WP07-01 仅占用采购资源。独占本卡的工程偏离资源和 ApprovalDispatcher 最小分支。

绑定 WP05-33 的 REL 原预约和份额谱系、WP08-17 的 MES 原意图及 WP05-29 已批准的 DEV 最大暴露政策。两条正验为并发最多取得合法剩余容量且所有限制均满足、相同意图重放不再占额。两条反验为只读预览不能准入、任一 Claim 未知时禁止新执行并保留原额。

## 实现前固定的不变量

1. 环境、租户、原主体、执行键、预留根及载荷摘要绑定同一个 MES 原件。REL 原预约引用、技术基线、配置、现场、用途和原始计量份额来自同一真实预约。
2. DEV 由冻结修订发现完整限制集。只接受能准确证明适用范围及最大暴露计量依据的政策。客户端删项、换单位、旧政策和不明确的旧文本不能证明准入。
3. 对每个稳定 Scope 分开核算当前上限 L、期初 U、期初 H 和全部在途 Claim。按原预约的物料或操作份额分别保守占用，制造范围按半开区间核对非重叠。不同政策版本、申请号、预约、意图不能重置同一谱系。
4. 一组 Claim、每项份额和原命令回执同一 PG 事务提交。任一限制不足或重叠整笔回滚。同键同体重放原决定，同键异体冲突。读余额、查不到原件、经过一段时间都不能释放 H。
5. 锁序为共同授权租约、MES 原意图、REL 许可及其现有来源围栏、DEV 修订和有序 Scope。原政策 STOP 与最终准入共用 Scope 锁。执行 Owner 在自己的根事务中以完整原 seal 最终复核。撤回、封闭、过期、改变限制集合或当前授权失效均阻断新的效果。
6. 确认的 40001 在根事务整笔重试。耗尽返回 503 TECHNICAL_RETRY。未知提交保留原键。读恢复按当前源、对象及字段授权，未命中、跨租户及不可读时返回相同的 NOT_OBSERVED、provesNoEffect=false。
7. 页面绑定所有读权，权限变化清除显示。登记前复核可写性，按原键自动恢复，短暂失败退避，只清理匹配的已知结果。迁移只给具备必要来源读取权的业务角色授予本卡表所需的读取、追加权限。

## 对外出口与责任

| 出口 | 授权及原命令处理 |
|---|---|
| 原执行键查询 | 当前 DEV、MES、REL、工程来源、对象和字段读权。相同缺失观测，无业务写入。 |
| 必需限制预览 | 从 MES、REL 及 DEV 原件取得客观范围和预期版本。预览不提供 seal。 |
| 登记 Claim | 原意图主体、DEV 动作及各对象可写、MES 与 REL 参加者资格。精确载荷与完整政策集 CAS。 |
| 执行 Owner 最终参加者 | 同连接、同事务、同租约。核实原意图、REL、全部 DEV seal 后在最终决定点再确认。 |
| DEV 政策与原 OA 回调 | 明确绑定最大暴露依据。政策停止保留 H。OA 保留原专业决定分发规则。 |

## 本卡实际交付

旧 DEV 政策首次承接真实占额时，须沿原 Scope 补充并独立批准可核对的 REL 计量依据。每个限制明确签认哪一项预约份额的全量作为本次暴露上界，逐项绑定冻结修订、基线、站点、配置、用途、对象、工序实例、事件边界、单位及精度。两份限制可以约束同一份实物，回执对实物只分配一次，对每个限制分别记 H。当前余额按 L−U−H 计算，缩限保留负值。

预览读取组合来源且零写入。登记使用原 MES 键和根事务，先核 REL 原意图及承诺，再锁 DEV 修订和排序后的 Scope。新登记须具备 DEV 占额、REL 预约及 MES 建单动作。获准时，所有份额和原回执一并提交。已提交的同体请求按当前读取权返回原决定。限额不足或范围重叠保存确定的拒绝原件并新增零份额，HTTP 200 返回业务状态 REJECTED。异体和失效等业务 4xx 整笔回滚。执行 Owner 可在自己的事务调用 HoldForAdmissionAsync 与 ConfirmAsync，按完整 seal、当前权限、全部政策和许可有效期进行最后复核。

本卡增加一个 PostgreSQL 前向迁移，追加原键索引与不可改写的份额表。外键约束到 REL 原份额和 DEV 原谱系。历史政策读取角色按已有来源权限获得最小读取范围，写角色须已有决策日志追加能力与 MES 原键持有能力。页面仅保存环境、租户、原主体、证据模式内的原键及请求摘要，重新登记前重查可写性，读不到原结果时保留原键继续恢复。

Program 只增加本服务注册。ApprovalDispatcher 对 PLM_DEV_CLAIM 沿用专业 Owner 原决策门。REL 只扩展同事务读原件、准确只读来源和最终时窗检查。MES 保持原执行意图契约。源文件、迁移、互斥资源及敏感信息审查见 [候选差异检查](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/candidate-scope-review.json>)、[审批调用方映射](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/approval-callers.json>) 和 [席位互斥核对](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/active-resource-review.json>)。

## 原卡验收与不变量的运行证据

组合测试用真实 PostgreSQL 18、模拟业务数据及已签署来源。下表“并发链”指 `Wp0530_forward_originals_parallel_multilimit_lineage_replay_unknown_retry_and_stop`，“HTTP”指 `Wp0530_HTTP_minimal_login_reads_and_cross_tenant_absent_or_unreadable_have_identical_observation`。

| 原验收或不变量 | 用例与观察 |
|---|---|
| 并发保护、多限制全部满足 | 并发链。两份独立许可下的 6+6 竞争同一 L10，只确认 6。kg 和次数各自单独不足时没有任何新增 seal，原预约仍为 Pending。独立新 4 复核后获准。 |
| 同意图重放 | 并发链。同键同体返回同一组 seal，换正文或换预约引用冲突。原拒绝保持，按原键恢复未增加 H。 |
| 余额预览、最终准入与控制 | 并发链。预览后零份额，无 Claim 的执行参加者拒绝。验证持锁后的 STOP 等待、STOP 先发生时新准入被拒、冻结窗口关闭后最终复核被拒。 |
| 任一 Claim 未知、无 TTL 或换号返额 | 并发链。回执丢失按原键恢复。缺材料 seal 阻断准入，原行保留。关闭 MES 或 REL 原键后仍读回原占额。同一范围重叠被拒。 |
| 40001、未知提交及业务回滚 | 并发链。已写份额后最终窗口失效，零份额留下。确认序列化冲突一次整笔重试，两次耗尽返回 503 TECHNICAL_RETRY。提交已成而答复失联使用原键。 |
| 历史、最小业务登录及 HTTP 原键观测 | 并发链、HTTP。同一实物受两份限制时只产生一份实物分配、两枚 seal。两租户、对象范围及字段撤权的负例比较同一 404 和完整 JSON。增限到 12 的余额为 6，缩到 3 的余额为 -3。 |
| OA 与路由权限 | `Wp0530_approval_callback_for_claim_requires_real_owner`、`Wp0530_permissions_bind_each_verb_and_route_to_current_owner_checks`。权限检查按动词和完整模板登记。其余审批调用方见下列回归组。 |

运行中的原件摘要、实际授权和前滚后读回证明见 [本卡真实链原件索引](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-claim/originals-index.json>)。开发定向首次因模拟时钟早于专业批准而提前命中政策未生效。校正时钟后，写后过期由原 REL 最终授权回调按 422 拒绝。调整测试对该原合同的预期，并复核整笔回滚、竞争与恢复。[首轮定向](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/dev-integration/results.trx>) · [时窗定向](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/dev-proof-chain/results.trx>)。

开发定向还观察到同一派工内的重叠区间由 MES 按 EXECUTION_SOURCE_SCOPE_HELD 拒绝。调整用例的两个已签许可及六个原意图区间后，分别验证同一派工内的 MES 拒绝、不同许可下的 DEV 重叠拒绝，以及两段首尾相接时可获准。最终候选运行时通过独立的只读数据库连接核到 CLAIM-B 在 H0 时取得 6 和三枚 seal，CLAIM-A 在 H6 时再申请 6，留下拒绝原件和零枚 seal。[并发提交后的原决定投影](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-claim-competition-observation.json>) · [逐项额度与半开区间](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/claim-layout.json>) · [原派工防线实证](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/dev-current-arbitration/results.trx>)。

## 上游接续与原目标边界

| 来源 | 本卡接入 | 完整业务场景的未完成出口 |
|---|---|---|
| WP05-29 | 采用稳定限制谱系、独立决定和原期初余额。期初 U4 与真实 H2 同时参与新政策余额。 | WP05-31 接实际使用、去重、更正以及旧在制的后果。重复申请的原页仍缺多来源冲突展示，建议新补充卡，归 Main DEV 页面。 |
| WP05-33 | 消费准确预约、原计量份额、封闭状态和最终参加者。AC-PLM-LR03-011、013 的 DEV 原回执和未知保护有实跑。 | WP08-03 接建单答复遗失后的原 WO 和回绑。WP08-18 接 WAITING、联合提交和五方原接收。WP05-35 接 REL 实际计量与结清。 |
| WP08-17 | 使用同一 MES 原意图、原主体、预留根及时间窗口。WO-AC-008 在未确认或只见部分 seal 时保持已有 REL 和 DEV 份额。 | WP08-03、WP08-18 接真实 CreateCase、工单和最终准入。 |
| FB02-058、059、060 与 CP22-11、13 | 已核有界 DEV 试制的真实占额、硬限制和停止后的原件。 | WP05-31、WP05-35 核实际暴露及旧在制，WP05-42 核正式用途后验，WP08-18、WP14-07 核真实接收与采用。 |

两项必需修订 PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-POS 和 NEG 保持 NOT_RUN，接续 WP14-07。PLM-DEV-01 保持开放。7 个直接前置的合并提交都属于派工主线，全部 66 个前置及拆分余卡状态均为 DONE。[前置状态](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/prerequisites.json>) · [远端采用](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/direct-adoption.json>)。

## PLM-DEV-01 的 108 项原验收

六份归档原件逐份核对摘要，逐条核对编号与原断言。20 份归档工作簿逐工作表读取，两处 PB01 第 127 行引用本目标。逐条结果为13 条上游与本轮政策回归通过、87 条未完成、8 条本卡实跑通过。政策用例指 `Deviation_forward_login_successor_keeps_exposure_history_and_separate_decisions`，让步用例指 `Deviation_concession_real_times_conflicts_missing_basis_and_permission_revocation`。来源详见 [108 条原断言](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/original-108.json>)、[工作簿核对](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/workbooks.json>)及[未完成接续卡状态](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/ac-exits-verified.json>)。

| 原编号 | 原场景 | 运行结果与尚需完成的原断言 |
|---|---|---|
| AC-PLM-PG03-A009 | 有据接受限定差异只产生DEV决定 | 上游与本轮政策回归通过。政策用例验证接受保存限定政策，精确匹配仍返回独立许可要求。 |
| AC-PLM-PG03-A010 | 硬条件缺失不得技术接受 | 未完成。建议新补充卡（Main DEV/专业评审）。已验专业冲突，尚需管理员对原材料身份缺项的精确场景。 台账暂挂未完成的 WP05-24，补卡后转入专业评审验收。 |
| AC-PLM-PG03-A011 | 同意图重复申请返回原Claim | 本卡实跑通过。并发同键同体恢复同一组 seal。原意图占 6 后原键重放、失联恢复均保留 6。 |
| AC-PLM-PG03-A012 | 另意图再要6不能突破10 | 本卡实跑通过。两份独立签署的 REL 预约同时申请 6。原请求明确拒绝，未擅改数量，可用余量 4。 |
| AC-PLM-PG03-A013 | 明确剩余封闭后只释放对应H | 未完成。WP05-31。须取得原执行封闭证据并只释放剩余份额。 |
| AC-PLM-PG03-A014 | NOT_FOUND不单独释放 | 未完成。WP05-31。须取得原执行封闭证据并只释放剩余份额。 |
| AC-PLM-FB01-016 | 获准试制产生最终证据 | 未完成。WP14-07。跨试制、用途、质量、改变或发运 Owner 的原场景尚未联验。 |
| AC-PLM-FB01-017 | 强制前置不能后移 | 未完成。WP14-07。跨试制、用途、质量、改变或发运 Owner 的原场景尚未联验。 |
| AC-PLM-FB01-018 | 试制失败不污染历史 | 未完成。WP14-07。跨试制、用途、质量、改变或发运 Owner 的原场景尚未联验。 |
| AC-PLM-FB01-019 | 事后让步不倒签 | 未完成。WP14-07。跨试制、用途、质量、改变或发运 Owner 的原场景尚未联验。 |
| AC-PLM-FB01-020 | 样品交付缺客户条件 | 未完成。WP14-07。跨试制、用途、质量、改变或发运 Owner 的原场景尚未联验。 |
| AC-PLM-FB01-021 | 普通库存发运不再造制造 | 未完成。WP14-07。跨试制、用途、质量、改变或发运 Owner 的原场景尚未联验。 |
| AC-PLM-FB01-022 | ECO使用已出具结果 | 未完成。WP14-07。跨试制、用途、质量、改变或发运 Owner 的原场景尚未联验。 |
| AC-PLM-FB01-023 | 无暴露不能证明改善 | 未完成。WP14-07。跨试制、用途、质量、改变或发运 Owner 的原场景尚未联验。 |
| AC-PLM-FB01-024 | 失败活动正常终结 | 未完成。WP14-07。跨试制、用途、质量、改变或发运 Owner 的原场景尚未联验。 |
| AC-DEV-001 | 事后让步保留真实不符合 | 上游与本轮政策回归通过。让步用例验证原 NCR、发生、发现与决定时间分别保存，禁止事前用途。 |
| AC-DEV-002 | 倒填批准被阻止 | 未完成。建议新补充卡（Main DEV/质量）。WP05-29拒绝夹带已发生事实的事前性质。仍缺从原制造与 NCR 反查并拒绝伪填日期的整场复测。 台账暂挂未完成的 WP05-31，补卡后联验原制造与 NCR 事实。 |
| AC-DEV-003 | 指定批次限定使用 | 上游与本轮政策回归通过。政策用例验证同批次匹配、异批次与异用途分别拒绝。 |
| AC-DEV-004 | 拆单绕过额度不允许 | 本卡实跑通过。两份许可、多个制造意图共用稳定限制，第一笔 6、新意图 4 的合计封顶 10。 |
| AC-PLM-LR02-001 | 同一限制跨版次保留 | 上游与本轮政策回归通过。政策用例验证新申请提出后继时保留 U4/H2 和旧生效余额。 |
| AC-PLM-LR02-002 | 件数不能偷换材料量 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-003 | 失败产品仍有真实暴露 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-004 | 累计回执不相加 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-DEV-005 | 条件可核验的临时接受 | 未完成。WP14-07。WP05-29保存限定条件。追加检验完成前后实际用途门尚待联验。 |
| AC-DEV-006 | 不可豁免要求不得让步 | 未完成。建议新补充卡（Main DEV/法规）。专业签署不可豁免已拒。原法规条款到本次拒绝的来源链仍待实际验证。 台账暂挂未完成的 WP05-24，补卡后转入专业评审验收。 |
| AC-DEV-007 | 偏离接受仍等待基础许可 | 未完成。WP14-07。WP05-29执行许可始终由 REL 独立给出。生产或交付 Owner 端尚未实调。 |
| AC-DEV-008 | 许可在另一范围不能借用 | 未完成。WP14-07。已测 DEV 异站点拒绝。还缺独立 REL 原许可共同核对。 |
| AC-DEV-009 | 同事实重复不双计 | 未完成。WP05-31。实际采用、实物去向与关闭依赖后续使用原件。 |
| AC-DEV-010 | 退料不自动重开偏离额度 | 未完成。WP05-31。实际采用、实物去向与关闭依赖后续使用原件。 |
| AC-PLM-LR02-005 | 共享10并发6加6 | 本卡实跑通过。L10、U0、H0，两笔希望各占 6 的意图竞争。只产生一组有效 seal，另一笔保留零新增的拒绝回执。 |
| AC-PLM-LR02-006 | Claim响应丢失 | 本卡实跑通过。第二次提交已成功而答复丢失。原键读回同一组 seal，同时发起的重放未增加 H。 |
| AC-PLM-LR02-007 | 改量必须新请求 | 本卡实跑通过。原 6 明确拒绝。用原意图换成 4 的预约引用冲突。新 4 件意图独立裁决获准，原拒绝继续可查。 |
| AC-PLM-LR02-008 | 多限制部分取得 | 本卡实跑通过。接收方缺材料 seal 时最终门拒绝。原键取回同一组 seal，全部份额保留。只有完整集合才通过本卡参加者。 |
| AC-PLM-LR02-009 | 6中4已用2未结 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-010 | 一次NOT_FOUND不足释放 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-011 | 拆批与重复不增加使用 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-012 | 返工次数依基准不同 | 未完成。已验 kg 与操作次数各自独立限制。WP05-31 接真实返工后的按次增量、按实物去重及重报。 |
| AC-DEV-011 | 到期但历史合法 | 未完成。WP05-31。需联验实际合法使用、到期和原事实回读。 |
| AC-DEV-012 | 撤销不能当已停工 | 未完成。WP05-31。停止只限制新用。MES 未知与现场后果关闭待验。 |
| AC-DEV-013 | 延期经重评仍有界限 | 上游与本轮政策回归通过。续期草案保留旧期，工程与质量均签后仍缺客户意见时拒绝。独立客户签有版本的确认单后可接受新期。 |
| AC-DEV-014 | 多次重复不能自动永久化 | 未完成。建议新补充卡（Main DEV/ECM）。缺 ECM 对重复问题的正式受理与回执。 台账暂挂未完成的 WP05-25，补卡后联验正式 ECR 接收。 |
| AC-PLM-LR02-013 | 新总12不是再给12 | 未完成。原件记录期初 U4、本卡实际 H2。原谱系新总 12 后余 6，缩至 3 后余 -3。WP05-31 接期初 U4 对应的实际使用事件追溯。 |
| AC-PLM-LR02-014 | 缩限低于暴露 | 未完成。WP05-31。已测缩限负差额。U4/H6 缩至 5 并持续到原 Owner 终结的原场景待验。 |
| AC-PLM-LR02-015 | 未先Claim的真实超用 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-016 | 撤回且结果未知 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-DEV-015 | DEV关闭而质量案件仍开 | 未完成。WP05-31。实际采用、实物去向与关闭依赖后续使用原件。 |
| AC-DEV-016 | 未知余料阻止关闭 | 未完成。WP05-31。实际采用、实物去向与关闭依赖后续使用原件。 |
| AC-PLM-PG04-A025 | 事前事后以真实事实分流｜正常路径 | 上游与本轮政策回归通过。让步用例验证原不符合、真实时点与服务器提交时间共同入库。 |
| AC-PLM-PG04-A026 | 事前事后以真实事实分流｜指定边界 | 未完成。建议新补充卡（Main DEV/质量）。WP05-29保实际时点，需联验原制造事实对伪造事前申请的鉴别。 台账暂挂未完成的 WP05-31，补卡后联验原制造与 NCR 事实。 |
| AC-PLM-PG04-A027 | ECM批准不能代替DEV评估｜正常路径 | 未完成。建议新补充卡（Main DEV 专业分流）。缺独立请求、实际接收与后续应答的交接原件。 台账暂挂未完成的 WP05-24，补卡后转入专业评审验收。 |
| AC-PLM-PG04-A028 | ECM批准不能代替DEV评估｜指定边界 | 未完成。建议新补充卡（Main DEV 专业分流）。缺独立请求、实际接收与后续应答的交接原件。 台账暂挂未完成的 WP05-24，补卡后转入专业评审验收。 |
| AC-PLM-PG04-A029 | 范围可审与可执行分层｜正常路径 | 未完成。WP05-31。已有限定对象核对。全范围库存未知、父子批和在途覆盖须由实物 Owner 联验。 |
| AC-PLM-PG04-A030 | 范围可审与可执行分层｜指定边界 | 未完成。WP05-31。已有限定对象核对。全范围库存未知、父子批和在途覆盖须由实物 Owner 联验。 |
| AC-PLM-PG04-A031 | 全范围不能被筛选和拆批隐去｜正常路径 | 未完成。WP05-31。已有限定对象核对。全范围库存未知、父子批和在途覆盖须由实物 Owner 联验。 |
| AC-PLM-PG04-A032 | 全范围不能被筛选和拆批隐去｜指定边界 | 未完成。WP05-31。已有限定对象核对。全范围库存未知、父子批和在途覆盖须由实物 Owner 联验。 |
| AC-PLM-PG04-A033 | 换单号不能重置共享限制｜正常路径 | 上游与本轮政策回归通过。政策用例验证相同技术位置的后继草案沿用谱系，批准前维持原余额。 |
| AC-PLM-PG04-A034 | 换单号不能重置共享限制｜指定边界 | 未完成。建议新补充卡（Main DEV 页面）。已拒绝换号重开额度。重复申请时展示多源冲突和已有谱系的完整场景待验。 原台账暂挂本卡。建议未完成的 WP05-31 联验所列的历史用量、未结额与原限制关系，重复申请页的多来源冲突展示由所建议的 Main DEV 补充卡承接，待总控正式登记。 |
| AC-PLM-PG04-A035 | 计量含义未定不可批准可用额度｜正常路径 | 上游与本轮政策回归通过。政策用例验证计量政策有准确事件、原观察人、单位与新总额，决定不产生执行许可。 |
| AC-PLM-PG04-A036 | 计量含义未定不可批准可用额度｜指定边界 | 上游与本轮政策回归通过。名义上限 10 缺计量含义时拒绝。另测已签计量和专业意见、缺截止时仍拒绝。 |
| AC-PLM-PG04-A037 | 专业意见冲突不由协调人多数决消除｜正常路径 | 未完成。建议新补充卡（Main DEV 专业分流）。意见按主体与版本留存。跨专业请求接收与未回复逐项回读待验。 台账暂挂未完成的 WP05-24，补卡后转入专业评审验收。 |
| AC-PLM-PG04-A038 | 专业意见冲突不由协调人多数决消除｜指定边界 | 未完成。建议新补充卡（Main DEV 专业分流）。已测质量反对阻批准。仍待联验原始意见分歧与提交协调人路线。 台账暂挂未完成的 WP05-24，补卡后转入专业评审验收。 |
| AC-PLM-PG04-A039 | 交接的是完整限制而非一个状态｜正常路径 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A040 | 交接的是完整限制而非一个状态｜指定边界 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A041 | 完整同范围依据才能关联采用｜正常路径 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A042 | 完整同范围依据才能关联采用｜指定边界 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A043 | DEV暴露来自特定真实事件｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A044 | DEV暴露来自特定真实事件｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A045 | 拆批不重计，真实超用不裁剪｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A046 | 拆批不重计，真实超用不裁剪｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A047 | 多限制全部满足和未知保护｜正常路径 | 未完成。已验完整原预约、意图和全部 seal 的最终参加者。WP08-18 登记原 Owner 提交关系，WP08-03 核真实建单与回绑。 |
| AC-PLM-PG04-A048 | 多限制全部满足和未知保护｜指定边界 | 未完成。已验材料 seal 未知时保留实物占用，按原键恢复。WP08-18 接制造提交端拒收部分结果及 WAITING 原件。 |
| AC-PLM-PG04-A049 | 累计先核同范围和权威版本｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A050 | 累计先核同范围和权威版本｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A051 | 停止资格不是现实停止事实｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A052 | 停止资格不是现实停止事实｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A053 | 恢复按Owner逐项判断｜正常路径 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A054 | 恢复按Owner逐项判断｜指定边界 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A055 | 延期是后继评审不是改旧日期｜正常路径 | 上游与本轮政策回归通过。后继待审同时读到旧期、新期及原 U4/H2。后继获批且起点仍在将来时，按当前实际生效政策核对。 |
| AC-PLM-PG04-A056 | 延期是后继评审不是改旧日期｜指定边界 | 上游与本轮政策回归通过。待审时尝试修改旧批准截止命中不可变触发器 23514。未来窗口未到时禁止提前匹配。停止事件隔断旧版。 |
| AC-PLM-PG04-A057 | 反复偏离不能变成永久无条件标准｜正常路径 | 未完成。建议新补充卡（Main DEV/ECM）。须有重复偏离向 ECM 分流并取得真实处置的后继。 台账暂挂未完成的 WP05-25，补卡后联验正式 ECR 接收。 |
| AC-PLM-PG04-A058 | 反复偏离不能变成永久无条件标准｜指定边界 | 未完成。建议新补充卡（Main DEV/ECM）。须有重复偏离向 ECM 分流并取得真实处置的后继。 台账暂挂未完成的 WP05-25，补卡后联验正式 ECR 接收。 |
| AC-PLM-PG04-A059 | 新上限是总额且不能裁剪已使用｜正常路径 | 上游与本轮政策回归通过。政策用例验证L10 至 L12，草案期间余额 4，批准后余额 6。 |
| AC-PLM-PG04-A060 | 新上限是总额且不能裁剪已使用｜指定边界 | 上游与本轮政策回归通过。政策用例验证缩至 3 时保留 U4/H2 和负差额，阻止新用。 |
| AC-PLM-PG04-A061 | 更正不等释放，后果必须独立闭合｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A062 | 更正不等释放，后果必须独立闭合｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A063 | 到期不等临时差异后果结束｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A064 | 到期不等临时差异后果结束｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A065 | 关闭签署需当前依据且不能代关原案件｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A066 | 关闭签署需当前依据且不能代关原案件｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-FB02-007 | 6次里2次失败仍消费6 | 未完成。WP05-31。需真实操作、实物谱系、旧占用或未决后果的原件。 |
| AC-PLM-FB02-008 | 按钮重试不重复实际 | 未完成。WP05-31。需真实操作、实物谱系、旧占用或未决后果的原件。 |
| AC-PLM-FB02-009 | 未启动的拒绝操作 | 未完成。WP05-31。需真实操作、实物谱系、旧占用或未决后果的原件。 |
| AC-PLM-FB02-010 | 多腔一次与四件 | 未完成。WP05-31。需真实操作、实物谱系、旧占用或未决后果的原件。 |
| AC-PLM-FB02-011 | 计件已得但操作额度不足 | 本卡实跑通过。原件数预约已成立，操作次数单独不足，整组无新 Claim。准入拒绝，件数 Pending=1、Released=0。 |
| AC-PLM-FB02-012 | 换计量配置不清历史 | 未完成。WP05-31。需真实操作、实物谱系、旧占用或未决后果的原件。 |
| AC-PLM-FB02-019 | TRIAL样件拟售出 | 未完成。WP14-07。用途、条件与质量专业 Owner 的独立采用和最终决定待验。 |
| AC-PLM-FB02-020 | 合法后续使用不再制造 | 未完成。WP14-07。用途、条件与质量专业 Owner 的独立采用和最终决定待验。 |
| AC-PLM-FB02-021 | 服务备件新制与现货 | 未完成。WP14-07。用途、条件与质量专业 Owner 的独立采用和最终决定待验。 |
| AC-PLM-FB02-022 | 返工不是补造 | 未完成。WP05-31。需真实操作、实物谱系、旧占用或未决后果的原件。 |
| AC-PLM-FB02-023 | 一个批次混入新物件 | 未完成。WP05-31。需真实操作、实物谱系、旧占用或未决后果的原件。 |
| AC-PLM-FB02-024 | 通知更正不改用途 | 未完成。WP14-07。用途、条件与质量专业 Owner 的独立采用和最终决定待验。 |
| AC-PLM-FB02-055 | 消费者不认识条件 | 未完成。WP14-07。用途、条件与质量专业 Owner 的独立采用和最终决定待验。 |
| AC-PLM-FB02-056 | 一次校验不代表全部实例 | 未完成。WP14-07。用途、条件与质量专业 Owner 的独立采用和最终决定待验。 |
| AC-PLM-FB02-057 | 条件完成不覆写确认 | 未完成。WP14-07。用途、条件与质量专业 Owner 的独立采用和最终决定待验。 |
| AC-PLM-FB02-058 | 限定DEV试制不循环 | 未完成。已核限定试制、独立 REL 许可和 DEV 原占额。WP05-31 核暴露计量，WP05-42、WP08-18 和 WP14-07 联验全部试制硬条件与执行结果。 |
| AC-PLM-FB02-059 | DEV硬前置不可后置 | 未完成。已核限制未知不得进入最终参加者。WP05-42、WP08-18 和 WP14-07 接正式前置及各专业签认结果。 |
| AC-PLM-FB02-060 | 观察触发后有旧在制 | 未完成。已核 STOP 阻新准入且历史保留。WP05-31、WP05-35 接旧在制现场结果、实际使用和安全结清，WP14-07 联验。 |
| AC-PLM-PG05-X012 | 多产出B缺报：各账按自己的事件，整组不假关闭 | 未完成。WP14-07、WP05-31。多产出、缺报与各 Owner 实际计量仍待联验。 |

## 候选与本地验证

执行期间远端先后合入 WP07-01（#1363）和 WP11-10（#1364），主线为 `2edd93341bfacbf9b8fb9d2e87d31873b68cf9f2`。派工起点与交还分支的共同祖先仍为 `24a6d213d1b33fc0f14bd3b5e2d2a415fda186e3`。两条分支的共同文件为 Program.cs，采购与 DEV 的注册在不同位置。使用最新主线建临时索引，本卡完整补丁通过 git apply --cached --check。三张卡的前向迁移编号独立。候选后端实跑与失败归因对应派工时指定的主线。[最新主线差异与完整补丁检查](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/handoff-remote-delta.json>)。

WP11-10 增加了订单汇率的身份清理。核对两个版本的 AUTH_EVENT 和 identityStamp 实现后，在独立目录组合最新主线与本卡前端，在 Claim、偏离政策、应用启动三个文件实际执行 41 项，全部通过。组合前端树 `ae1cbb3b6f47180aa749d7a4e5e9c42cde1c3e21`。首次类型检查的临时目录缺少仓库根 SDK 及合同文件，补入经 Git blob 核对的完整仓库依赖后，vue-tsc --build --force 退出 0。WP11-10 合并报告另已核对其 ERP 路由反射仍为固定主线相同的 19 项。[上游身份与权限合同](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/latest-contracts.json>) · [组合源码与命令](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/latest-frontend/run.json>) · [41 项原件](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/latest-frontend/vitest.json>) · [前端临时目录回收](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/latest-frontend/cleanup.json>)。

派工主线 `24a6d213d1b33fc0f14bd3b5e2d2a415fda186e3`，树 `33d27f1b91d711322c1780d4935e8ee941332db8`。最终全量候选 `9bfc4fc2af19ba194ef063dd6b1f3a02c28db8f5`，树 `6b3666821f908d5a74c5c1fa60a7305c81780d5a`。快照从 Git blob 逐项核验并保留根 Directory.Build.props。[候选源码核验](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/candidate-source.json>) · [主线源码核验](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/baseline-source.json>)。

使用 .NET SDK 10.0.404 Release、PostgreSQL 18.6、Node 20.19.0。业务账户、工序、材料、签署及计量输入为 SIMULATED。服务组合调用真实 Owner 和原生数据库。HTTP 经过实际 Program 与最小数据库登录。浏览器组件测试使用模拟网络答复。每组独立回环实例、同一源码树的 restore/build/test 共用 artifacts-path。前端与后端顺序执行。WP08-17 的三个原用例各用一套新实例。上游曾观察到共用大夹具使最后一次停库超过其 45 秒时限，此处每例各执行一次。[环境](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/environment.json>) · [用例选择](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/filters.json>)。

后端 14 组共 335 项，323 通过、12 失败、0 跳过。失败的 12 项在派工主线上均复现。受影响前端 44/44 通过。全量 Vitest 有 3 个断言失败和 1 个收集失败，均在相同主线文件复现。类型检查和 Vite 构建通过。[原件及授权核验](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/claim-originals-verified.json>) · [逐项对照结论](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/classification.json>)。

| 后端组 | 执行 / 通过 / 失败 / 跳过 | 原 TRX 与 SHA-256 |
|---|---:|---|
| final-reservation | 4 / 4 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-reservation/results.trx>) · `78b9157fc80881e49baf94a75277bd336c429a470f1887a469f35b4d6e9042b6` |
| final-use | 7 / 7 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-use/results.trx>) · `34a3082e9bea682bd90227a0b9b212d34a066ca34065c8cf17d6f91fcd646e91` |
| final-mes | 97 / 94 / 3 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-mes/results.trx>) · `25dcdf8774ee4aa160ba88c50dd038033d4f95420c3fb0921a400f94d5195fe3` |
| final-mes-owner | 88 / 82 / 6 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-mes-owner/results.trx>) · `da617d46aeae185a505af96ee551c65d490adf8a5329ecd890f88822a68c3993` |
| final-freeze | 43 / 42 / 1 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-freeze/results.trx>) · `76dae4b96976db073cba0b41ecacd6e1b2f743716da0bb6d3e5c86815acadeaf` |
| final-freeze-http | 4 / 3 / 1 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-freeze-http/results.trx>) · `dd4bbc346226163684a813005e97644c04e0621cb9ea76ad775bc3f42c04d2bc` |
| final-claim | 4 / 4 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-claim/results.trx>) · `9eea0d73d1778ee350bb1d64999ac5006e7641a50f16b71ca5165bd099a0e7fa` |
| final-deviation | 6 / 6 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-deviation/results.trx>) · `248596a607c91eeae94a2fcfe945cd6b8462bc1e2b463bc9b5ace8c7243b2c4c` |
| final-workflow | 64 / 64 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-workflow/results.trx>) · `fa13c84620ed2537539bec1e845fd2dcae607d8276b2bcdd9453bf22e44e3d83` |
| final-erp | 9 / 8 / 1 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-erp/results.trx>) · `fa0a86e056ca8cee2e09366ebcdecd5ec067227136fe442303f106cd18314f03` |
| final-relational | 6 / 6 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-relational/results.trx>) · `055f0c1569ab7555e94acbc2ae4e8a07d9fdf71f7f553813530aed1e247b412c` |
| final-intent-1 | 1 / 1 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-intent-1/results.trx>) · `f22798995f896252600a746069214d7c1cb911f30fbe84d41d87e07baa72fb3d` |
| final-intent-2 | 1 / 1 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-intent-2/results.trx>) · `07922470f19bbf670ae8ef43a89a2d3c825912f59b96807746acfeb79aab6c67` |
| final-intent-3 | 1 / 1 / 0 / 0 | [TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-intent-3/results.trx>) · `12b4cee74eaddccd365a844df4df7a03b1e5e048d416810e856376fc10f3af00` |

### 后端失败逐项对照

| 组与用例 | 观察与主线对照 |
|---|---|
| mes · `CP6.Tests.MesPermissionAttributeTests.MesControllers_AreDiscovered` | PRE_EXISTING。原断言处 CP6.Tests/MesPermissionAttributeTests.cs:58。错误信息及项目内断言栈同位。 |
| mes · `CP6.Tests.MesPermissionAttributeTests.AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged` | PRE_EXISTING。原断言处 CP6.Tests/MesPermissionAttributeTests.cs:118。错误信息及项目内断言栈同位。 |
| mes · `CP6.Tests.MesPermissionAttributeTests.EveryNonGetAction_IsGuarded_WithConventionalKey` | PRE_EXISTING。原断言处 CP6.Tests/MesPermissionAttributeTests.cs:69。错误信息及项目内断言栈同位。 |
| mes-owner · `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.W687_completion_finance_third_gl_leg_rolls_back_and_finance_can_recover_manually` | PRE_EXISTING。23505。错误信息及项目内断言栈同位。 |
| mes-owner · `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.W687_completion_finance_actual_HTTP_collects_and_settles_after_backflush` | PRE_EXISTING。23505。错误信息及项目内断言栈同位。 |
| mes-owner · `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.W687_completion_finance_needs_both_finance_actions(missing: "settle")` | PRE_EXISTING。23505。错误信息及项目内断言栈同位。 |
| mes-owner · `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Operations_actual_Program_login_csrf_current_owner_and_transport_contracts` | PRE_EXISTING。LOCATION_CONTROL_UNAVAILABLE。错误信息及项目内断言栈同位。 |
| mes-owner · `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.W687_completion_finance_needs_both_finance_actions(missing: "collect")` | PRE_EXISTING。23505。错误信息及项目内断言栈同位。 |
| mes-owner · `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.W687_completion_finance_zero_keeps_the_collected_sheet_without_a_journal` | PRE_EXISTING。23505。错误信息及项目内断言栈同位。 |
| freeze · `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits` | PRE_EXISTING。原断言处 CP6.Tests/Erp/Wp0512EngineeringFreezePostgreSqlTests.cs:405。错误信息及项目内断言栈同位。 |
| freeze-http · `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringRebase_TC018_two_engineers_recover_an_occurrence_conflict_and_adopt_the_newer_frozen_baseline` | PRE_EXISTING。两侧在同一冻结 POST（第 69 行，经第 44、35 行发送）命中相同的 HttpClient 15 秒时限。测试及宿主源码、五个项目内栈帧和外层三个异常均一致。底层传输异常分别为 ResponseEnded 和 Windows 套接字中止。[双侧原始栈核对](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/tc018-reviewed.json>) |
| erp · `CP6.Tests.ErpPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption` | PRE_EXISTING。ERP 权限反射列出的 19 个端点。错误信息及项目内断言栈同位。 |

派工主线 base-backend 的 12 项中 0 通过、12 失败、0 跳过。[主线 TRX](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/base-backend/results.trx>) · `d83aeea7889b16795178d0b2553a7f8ffbebd36800d5b013c4b176b46fae2c40`。

[候选与主线逐断言错误与栈](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/comparison-observations.json>)。

### 前端

| 命令 | 结果 | 原件与 SHA-256 |
|---|---|---|
| final-web-affected | 5 个文件，已收集 44 项，44 通过、0 失败、0 挂起或待办 | [vitest.json](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-web-affected/vitest.json>) · `e692e75b55b45edb490c8cde16d4423ab8778017423f00792224005a1d378b52` |
| final-web | 413 个文件，已收集 3841 项，3838 通过、3 失败、0 挂起或待办 | [vitest.json](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-web/vitest.json>) · `ffeb17422327c0fb0dfa010fdc9ae23ade555895ff00d6f8d25e12756f14cd00` |
| final-type | 退出 0 | [output.log](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-type/output.log>) · `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| final-vite | 退出 0 | [output.log](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/final-vite/output.log>) · `1330e15c6ea280cad7aada1b39382cc017609d510202a02da8949907ed096acf` |
| base-web | 3 个文件，已收集 11 项，8 通过、3 失败、0 挂起或待办 | [vitest.json](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/base-web/vitest.json>) · `c10cede9861dd547dc27436c75c1c20211310f2b2c9ca573f80df7a819d68f67` |

- src/main.spec.ts · permission preload at application startup does not issue protected requests from login with a stale authenticated marker，PRE_EXISTING。候选与主线的原错误相同。

- src/main.spec.ts · permission preload at application startup retains preload on an authenticated workspace，PRE_EXISTING。候选与主线的原错误相同。

- src/views/wms/StockQcOwner.spec.ts · <收集>，PRE_EXISTING。候选与主线的原错误相同。

- src/views/space/__tests__/SpaceHomeView.spec.ts · Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存，PRE_EXISTING。候选与主线的原错误相同。

## 差异、工时与交还

相对远端主线的完整差异如下。交付说明是产品候选之后的唯一文档变更。测试源码、编译树、工作流、最终 HEAD 与树见 [交还回执](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/handoff.json>)。

```text
 CP6.Core/Services/Plm/DeviationClaimRules.cs       |  98 +++++
 CP6.Core/Services/Plm/DeviationClaimService.cs     | 215 ++++++++++
 CP6.Core/Services/Plm/DeviationClaimStore.cs       | 110 ++++++
 .../Plm/EngineeringDeviationPolicyService.cs       |  68 +++-
 CP6.Core/Services/Plm/EngineeringDeviationRules.cs |   5 +
 .../Services/Plm/ReleaseReservationContract.cs     |   7 +-
 CP6.Core/Services/Plm/ReleaseReservationService.cs |  30 +-
 CP6.Core/Services/Wf/ApprovalDispatcher.cs         |   3 +-
 CP6.Entity/DomainModels/Plm/DeviationClaim.cs      |  28 ++
 .../DomainModels/Plm/EngineeringDeviationPolicy.cs |   3 +-
 .../Core/20261202003000_DeviationClaims.cs         |  70 ++++
 CP6.Tests/Plm/DeviationClaimTests.cs               | 434 +++++++++++++++++++++
 CP6.Tests/Plm/EngineeringDeviationPolicyTests.cs   |   7 +-
 CP6.Tests/Plm/ReleaseReservationTests.cs           |   4 +-
 .../Controllers/Plm/DeviationClaimController.cs    |  34 ++
 CP6.WebApi/Program.cs                              |   1 +
 cp6.web/src/api/plm/deviationClaims.ts             |  41 ++
 cp6.web/src/api/plm/engineeringDeviation.ts        |   1 +
 cp6.web/src/views/plm/DeviationClaimView.spec.ts   |  80 ++++
 cp6.web/src/views/plm/DeviationClaimView.vue       | 168 ++++++++
 .../plm/EngineeringDeviationPolicyView.spec.ts     |   3 +
 .../views/plm/EngineeringDeviationPolicyView.vue   |  20 +-
 docs/development/evidence/WP05-30/DELIVERY.md      | 288 ++++++++++++++
 23 files changed, 1681 insertions(+), 37 deletions(-)
```

自 DEV-1 登记到报告汇总已用 24832 秒，最终交还秒数见回执。DEV-1 保留在 CP6-EXEC 的 codex/wp05-30，临时库、编译输出及验证快照均已回收。[停库与回收](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/cleanup.json>) · [席位状态](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/seat.json>)。

交还前再次核对两个独占资源。[当前各席位资源](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/active-resource-review.json>)。导出原件检查见 [凭据脱敏核验](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/output-audit-final.json>)。

交还时 git status --porcelain 输出为空。[原始输出](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/status-porcelain.txt>)。

WP05-30 READY-FOR-REVIEW

## WP05-30 R1 复核返工

本轮根据总控对 `788016435` 的两项复核发现修正。按 DEV-1 原登记恢复 `codex/wp05-30`，开工核对与 DEV-2 WP11-04 的独占资源无交集。[恢复登记与远端基线](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/preflight.json>)。

1. 政策的基线、配置与现场引用在同一处解析 UUID。发现限制、登记和最终 seal 复核共用该比较，以 UUID 值匹配并保留版本和摘要的精确字符串比较。已批准的历史文本可直接读取。新 PostgreSQL 用例 `Wp0530_equivalent_policy_baseline_uuid_keeps_material_limit_and_rejects_without_seals` 验证批准基线 UUID 大写的材料政策后继后，预览仍含件数和材料两项。本次材料暴露 1 kg，政策上限 0.5 kg，记录 `REJECTED / DEV_CLAIM_LIMIT_EXCEEDED`，seal 与份额均为空。[DeviationClaimRules.cs:58](<D:/CP6-worktrees/wave17-dispatch-20261018/CP6.Core/Services/Plm/DeviationClaimRules.cs:58>) · [DeviationClaimTests.cs:304](<D:/CP6-worktrees/wave17-dispatch-20261018/CP6.Tests/Plm/DeviationClaimTests.cs:304>)。
2. 停用、限制集变化、预约封闭及 MES 原意图变化等已确认回滚的响应，按业务错误码显示原因，并提供“重新预览当前限制”入口。清理仅与本次键及载荷摘要相同的恢复记录。已存在原决定的 `409 ORIGINAL_OPERATION_INPUT_CONFLICT` 仍按原键读取。503 或失联继续保留原键恢复。组件覆盖停用、限制版本变化、预约封闭、MES 状态变化及已存在的原决定。[DeviationClaimView.vue:17](<D:/CP6-worktrees/wave17-dispatch-20261018/cp6.web/src/views/plm/DeviationClaimView.vue:17>) · [DeviationClaimView.vue:177](<D:/CP6-worktrees/wave17-dispatch-20261018/cp6.web/src/views/plm/DeviationClaimView.vue:177>) · [DeviationClaimView.spec.ts:75](<D:/CP6-worktrees/wave17-dispatch-20261018/cp6.web/src/views/plm/DeviationClaimView.spec.ts:75>) · [DeviationClaimView.spec.ts:93](<D:/CP6-worktrees/wave17-dispatch-20261018/cp6.web/src/views/plm/DeviationClaimView.spec.ts:93>)。

R1 验证候选 `1f7d2344df59290d865773edc22506108b2e473c`，源码树 `9981aa4cf076b842500792e934712233fe1c5559`。使用 .NET SDK 10.0.404 Release、独立回环 PostgreSQL 18 与模拟数据。总控探针以原文件字节加入测试构建，SHA-256 `b8e6d3bd8d655d76ea55a851a35021f5c305e8802be3f88f384fc263e9a6c113`。研发组与探针使用独立实例，前端在 PostgreSQL 组后运行。

模型流中断后回读三组原件，核对全部已执行完成、测试结果与 SHA-256 一致，本次接续直接复用。交还时最新主线为 `e702d852290274c74e0d264b048624e8ab6db407`，WP11-04 新合入路径与 R1 四个代码文件无交集，Git 组合树核验通过。[接续回读与远端核对](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/resume-readback.json>)。

| 定向组 | 通过 / 总数 | 失败 | 跳过 | 源码树 | 原件与 SHA-256 |
|---|---:|---:|---:|---|---|
| DEV Claim PostgreSQL | 5 / 5 | 0 | 0 | `9981aa4cf076b842500792e934712233fe1c5559` | [results.trx](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-claim/results.trx>) · `3c2ce1a5ed37c7fd5724d67145a2d31fb7cb89953ff51c74675a629fd3c1c0ab` |
| 总控原件探针 | 2 / 2 | 0 | 0 | `9981aa4cf076b842500792e934712233fe1c5559` | [results.trx](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-probes/results.trx>) · `2eaad9fe292633eae8d0e8d4bdfdfdba5f3cf6d194a7f9e226bf4590103bf39b` |
| Claim 页及相关组件 | 49 / 49 | 0 | 0 | `9981aa4cf076b842500792e934712233fe1c5559` | [vitest.json](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-web/vitest.json>) · `842434816be0489f57db6dbeafb40cb2ef21fe5c445386ceadb95c6995d8e23e` |

总控的等价 UUID 探针显示批准后继前后的限制集合相同。拒绝答复遗失探针按原键恢复到同一拒绝摘要，seal 为零，余额为 1。[限制集合原件](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-probes/coord-equivalent-pin.json>) · [失联恢复原件](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-probes/coord-rejected-ack.json>)。

本轮代码变更集中在 Claim 规则、页面和各自的定向用例。原 AC 归类及后续卡沿用上文。临时源码、构建输出和 2 个 PostgreSQL 隔离实例已回收，交还登记和最终 HEAD 见回执。[停机与回收](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/cleanup.json>) · [R1 交还状态](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/handoff.json>)。

### 执行方逐条自查

本表按总控 2026-12-02 清单核对。通用草稿条款及旧链路、迁移条款按本次返工范围判定。已有证据注明原件，新增实跑来自 R1 固定候选。

| 项 | 证据或 N/A 理由 |
|---|---|
| A1 | 原键入口在 DeviationClaimController.cs:18 统一输出未观察正文。DeviationClaimTests.cs:404 的 R1 HTTP 用例验证跨租户、对象范围收紧、字段撤权与缺键。总控上轮原件对六次 404 做了逐字节比较。OperationsOwnerV1.cs:143 的菜单和动作判定返回拒绝，再由 DeviationClaimService.cs:128 归并。菜单停用、动作撤权及零范围的独立探针 N/A，本轮未改访问路径。 [总控逐字节证据](<D:/CP6-test-artifacts/WP05-30/coord-verify-20261202T072522Z/RECEIPT.md:17>) |
| A2 | DeviationClaimService.cs:38 在查键前取当前菜单、动作及字段授权。DeviationClaimStore.cs:20 按环境、租户和主体限定查键。逐对象范围在 DeviationClaimService.cs:103 复核，查询出口收敛不可读结果。R1 HTTP 用例覆盖不存在与不可读的相同状态和 JSON。恒定耗时实验与独立零范围预查 N/A，本轮按原卡的未观察合同验收。 [R1 HTTP 原件](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-claim/dev-claim-http.json>) |
| A3 | N/A。本轮没有新增或改写读入口，原键、预览和登记沿用 DeviationClaimService.cs:21 的 DEV 读取授权，R1 HTTP 用例回归已有路径。 |
| A4 | DeviationClaimTests.cs:447 中 `Wp0530_permissions_bind_each_verb_and_route_to_current_owner_checks` 通过。以 HTTP 动词和完整路由模板核对三条端点。ERP 反射基线 19 条沿用本卡全量证据。 [原反射对照](<D:/CP6-worktrees/wave17-dispatch-20261018/docs/development/evidence/WP05-30/DELIVERY.md:227>) |
| B1 | N/A。没有动旧入口或登记边界，变更位于 Claim 限制解析及其组件。 |
| B2 | N/A。没有给旧入口增加字段，也没有改写 DTO 或写入入口。 |
| B3 | N/A。没有改变旧入口行为。返工两项列在本节，产品差异保存在交还原件。 |
| C1 | DeviationClaimRules.cs:58 统一解析，:72 比较 UUID 值及精确版本和摘要。DeviationClaimService.cs:58 的适用限制发现由预览、登记和最终 seal 复核共用。新 PG 用例与等价 UUID 总控探针均通过。前端仅传原件引用及验证预览回执，无政策字符串匹配。 [总控探针原件](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-probes/coord-equivalent-pin.json>) |
| C2 | 原卡结构、版本与摘要校验继续生效。R1 对政策引用的 UUID 子段明确按值兼容不同形式，通用清单的“小写 D”示例在该字段 N/A。API 中的独立意图键、原引用 DTO 及正文合同沿用原校验。 [校验入口](<D:/CP6-worktrees/wave17-dispatch-20261018/CP6.Core/Services/Plm/DeviationClaimRules.cs:27>) |
| C3 | DeviationClaimTests.cs:304 的 `Wp0530_equivalent_policy_baseline_uuid_keeps_material_limit_and_rejects_without_seals` 及原样总控探针 `Coord_wp0530_equivalent_baseline_uuid_preserves_both_limits` 均覆盖大写 UUID。 |
| D1 | N/A。本轮没有新增或修改迁移、表函数或授权。 |
| D2 | N/A。本轮没有新增或重分配消费方授权。 |
| D3 | N/A。本轮没有修改角色关系、PUBLIC 或业务角色授权，复用原审查的权限结论。 |
| D4 | DeviationClaimTests.cs:126 及 :160 在 R1 并发用例中逐份比对迁移前后三份原件摘要，本轮沿用既有前向迁移。 [迁移与并发原件](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-claim/dev-claim-chain.json>) |
| E1 | DeviationClaimView.vue:62 按环境、租户、主体和证据模式分区，:77 以 identityStamp 和响应代次约束应用。Vitest `完整份额和原键只登记一次，权限版本变化清除原件`、`迟到的确定拒绝保留另一标签页原键` 通过。通用保存正文 N/A，原 Claim 合同只持久化原键与摘要。 |
| E2 | DeviationClaimView.vue:124、:151 仅按同键同摘要重试，:169 清理仅匹配的确定结果。组件用例 `按同一份载荷区分确定拒绝和待恢复结果` 覆盖 503、断网和确定拒绝。原 PG 组合用例实跑 `TECHNICAL_RETRY` 和提交答复失联。改稿换键 N/A，执行键属于 MES 原意图。 |
| E3 | DeviationClaimView.vue:73 按键与摘要清理，:77 校验身份代次，:103 校验响应与当前执行键及预览，:206 在提交或待恢复时锁定输入，换键清预览。组件 `迟到的确定拒绝保留另一标签页原键` 通过，换键清预览沿用总控已核路径。 |
| E4 | N/A。本组件没有可编辑 Claim 草稿或草稿 store，只有 MES 原键入口。DeviationClaimView.vue:84、:95、:124、:172、:206 的清空点分别用于身份权限变化、查询、回滚和切换键，组件实跑覆盖权限变化、重新预览和原键恢复。 |
| E5 | DeviationClaimView.vue:17、:174 用业务错误码及 i18n 显示回滚原因与重新预览入口。Vitest `写入原决定前的拒绝`、`原键已有决定的 409 保留原键查询入口` 及已提交限额拒绝用例通过。 [49 项组件原件](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-web/vitest.json>) |
| F1 | DeviationClaimService.cs:191 的参加者持有调用方的事务，生产提交点位于根事务 :46。DeviationClaimTests.cs:185、:273 的真实 PG 用例覆盖拒绝时无占额与持锁确认，写后过期沿用 REL 错误并回滚。 |
| F2 | DeviationClaimService.cs:137 复用整笔重试，:115 读原回执。DeviationClaimTests.cs:195 实跑 40001、重试耗尽及 COMMIT 回包遗失。总控 `Coord_wp0530_lost_ack_of_rejection_recovers_without_seals` 实跑拒绝后同摘要恢复。 [失联恢复原件](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-probes/coord-rejected-ack.json>) |
| F3 | DeviationClaimService.cs:148 裁决完整限制集。DeviationClaimTests.cs:219、:235 验证第二笔竞争及材料或次数单独不足均零 seal。任一限制不足留下确定拒绝原件且零占额。多批同一命令 N/A，本卡命令绑定单个 MES 原意图。 |
| G1 | 上文 108 项原验收原文保留，87 项剩余出口逐行核对到最新主线任务定义、依赖边及未完成状态，12 项建议补充卡保留原暂挂归属。 [逐项依赖和原 AC](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-ac-dependency-crosscheck.json>) |
| G2 | WP05-30 定义以 WP05-29 政策、WP05-33 预约和 WP08-17 原意图为直接前置。R1 组合用例经真实 REL 与 MES 参加者完成事务锁与回执复核。WP08-03、WP08-18 延续消费方向，保留上文已登记出口。 [任务定义](<D:/CP6-worktrees/wave17-dispatch-20261018/docs/development/task-definitions.json:10843>) |

WP05-30 READY-FOR-REVIEW

## 同 PR 台账登记

经过登记的 [Draft PR #1366](https://github.com/GTX537/CP6/pull/1366) 以产品候选 `f27ac83bc64c5dc7c3db95e69288726e119fc0ff` 为交付来源，候选树为 `4fb330f2baaaabb456272493e2c031b14b7aee8e`。本地任务分支已合入经核实的 `origin/main@e702d852290274c74e0d264b048624e8ab6db407`。新增 PostgreSQL 前滚迁移 `20261202003000_DeviationClaims` 已在隔离库验证最小授权与三份历史原件摘要的前后等值。

PR #1366 合入受保护的 main 并核对远端同时包含产品候选及本次台账提交后，本登记生效。实际远端合并 SHA 以总控回执为准。

### 两轮总控独立复核

| 总控轮次 | 结论与观察 | 原件 |
|---|---|---|
| 首轮 | **FAIL**。批准后继所引用的政策基线 UUID 按文本匹配，大写 UUID 导致漏掉 0.5 kg 材料限额。政策 STOP 后已回滚的 409 DEV_CLAIM_POLICY_INACTIVE 页面未显示停用原因。 | [首轮复核回执](<D:/CP6-test-artifacts/WP05-30/coord-verify-20261202T072522Z/RECEIPT.md>) |
| R1 | **PASS_WITH_NITS**。PostgreSQL 5/5、同构探针 2/2、Vitest 49/49，两项返工通过。412 ENGINEERING_BASELINE_SOURCES_CHANGED 仍显示通用原因，重新预览入口可用。此项来自静态路径核对，为非阻塞已知小项。 | [R1 复核回执](<D:/CP6-test-artifacts/WP05-30/coord-verify-r1-20261203T002738Z/RECEIPT.md>) |

执行侧唯一一次全量固定在 `9bfc4fc2af19ba194ef063dd6b1f3a02c28db8f5`、树 `6b3666821f908d5a74c5c1fa60a7305c81780d5a`。后端 323/335，Vitest 3,838/3,841，另有一个文件收集错误，失败项均在派工基线 `24a6d213` 复现并登记为 PRE_EXISTING。执行侧 R1 在树 `9981aa4cf076b842500792e934712233fe1c5559` 跑定向组，PostgreSQL 5/5、探针 2/2、Vitest 49/49。总控 R1 针对返工范围独立复跑，既有全量及上轮独立回归沿用原件。[初版执行回执](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/handoff.json>) · [R1 执行回执](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/handoff.json>)

### 有效时间与预算

初版 handoff.json 的 elapsedSeconds 为 24,945 秒，R1 handoff.json 的 effectiveSeconds 为 7,940 秒。R1 扣除该轮定向验证原件完成至恢复之间约 11 小时 15 分钟的模型停滞，派工卡约记为 12 小时。有效时间含执行及本地验证，轮间等待、总控独立复核和台账登记不计入，接续复用的验证不重复计时。累计 32,885 秒，超出 L 卡预算 4,085 秒并计入缓冲，低于 43,200 秒强制拆分线。总控已授权按原卡登记。 本次登记后计划累计 806,221.051 秒，累计已用缓冲 123,672.256 秒，已关闭卡登记 102 张。[初版计时原件](<D:/CP6-test-artifacts/WP05-30/exec-20261202T002451Z/handoff.json>) · [R1 计时原件](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/handoff.json>)

### PLM-DEV-01 剩余验收归属

原 AC 21/108 项通过，其中 13 项来自上游及政策回归，8 项为本卡实跑。剩余 87 项原 AC 与两项必需修订均为 NOT_RUN，目标保持 PLANNED。下表按主归属计数，联合验证职责保留在台账各行。

| 归属 | 原 AC | 必需修订 | 接续事项 |
|---|---:|---:|---|
| WP05-31 | 48 | 0 | 实际使用、计量、更正及安全结清，WP05-35 接续旧在制的 REL 计量。建议补充的倒填和重复申请页面 3 项暂挂本卡。 |
| WP14-07 | 28 | 2 | 跨 Owner 联验，WP05-42、WP08-18 接试制及正式用途，WP05-31 接实际暴露与多产出。接续两项 role15 必需修订。 |
| WP05-24 | 6 | 0 | 暂挂专业评审、法规依据及专业分流补充验收。 |
| WP05-25 | 3 | 0 | 暂挂重复偏离的 ECM 真实分流、ECR 受理与处置回执补充验收。 |
| WP08-18 | 2 | 0 | 联验完整回执准入、缺项时 WAITING 和保留原份额，WP08-03 接真实工单原键回读及回绑。 |

12 项建议补充验收保留暂挂归属，补充卡立卡后改挂。[87 项逐项出口和实际依赖](<D:/CP6-test-artifacts/WP05-30/exec-20261202T102904Z-r1/r1-ac-dependency-crosscheck.json>)
