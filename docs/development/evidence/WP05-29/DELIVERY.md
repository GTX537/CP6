# WP05-29 临时偏离范围、限额政策与决定

本报告随 PR #1356 登记 WP05-29 卡级 `DONE`。总控复核的候选为 `117c9ddbe207e2e7a0ca2417feeba6cfd346eb26`，最终源码为 `1f8597a19afc8b1e10aa3006207ba654c85c4c41`，产品树为 `ece319204b72bedb42bcb39119d7deb9d9e5b800`。最终源码到候选的文件差异仅涉及本报告。 [PR #1356](https://github.com/GTX537/CP6/pull/1356)

## 总控独立复核

总控结论为 `PASS_WITH_NITS`，四项卡级正反验收有证据。复核使用固定候选、隔离 PostgreSQL 18.6 和模拟业务数据。执行侧唯一全量后端为 398/409，10 项与主线同例同败。冻结 HTTP 由 R1 在原 15 秒时限下完成 A-B-A-B 同负载对照，判为 `PRE_EXISTING`、负载敏感。四份对照 TRX 均保留失败原结果。首轮受影响前端 88/88，修正后 90/90。R1 的 vue-tsc 和 Vite 各退出 0。 [执行首轮回执](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/RECEIPT.md>) · [执行 R1 回执](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/RECEIPT.md>) · [总控复核回执](<D:/CP6-test-artifacts/WP05-29/coord-verify-20261130T095032Z/COORD-VERIFY.md>)

| 独立复核 | 通过 / 执行 | SHA-256 |
|---|---:|---|
| [DEV 后端 TRX](<D:/CP6-test-artifacts/WP05-29/coord-verify-20261130T095032Z/dev/result.trx>) | 6/6 | `9d51c7400738cbd59e7cec702e71fa71813d9bc04624efdb57ca81e1e3c578ea` |
| [审批派发 TRX](<D:/CP6-test-artifacts/WP05-29/coord-verify-20261130T095032Z/dispatcher/result.trx>) | 7/7 | `0a06d55cb0e8738cfb03138635a871c718963f387d487f01c288f84a2882e00b` |
| [自构 PostgreSQL TRX](<D:/CP6-test-artifacts/WP05-29/coord-verify-20261130T095032Z/self/result.trx>) | 2/2 | `fa7f490ccd4163f4ef0b13a32d282757c7c77ff779facbcde5379ac6a5cf3f4a` |
| [DEV 页面 Vitest](<D:/CP6-test-artifacts/WP05-29/coord-verify-20261130T095032Z/web/vitest.json>) | 7/7 | `a5ce23c13b4f5e0914513f5158f0f3bcfa2747d04cea965ab8e7249a00ff1a55` |

自构场景实测了批准连续两次遇到 40001 后的原键恢复，以及并发后继仅接受一个待审版本、保留旧政策余额。上表各组零失败、零跳过。 [独立复核结果](<D:/CP6-test-artifacts/WP05-29/coord-verify-20261130T095032Z/direct-results.json>)

总控两项建议分别登记在原 AC 矩阵和台账。

1. 12 项建议补充验收在目标关闭前落实卡号。台账暂挂 WP05-24 的专业评审 6 项、WP05-25 的 ECM 受理 3 项、WP05-30 的重复申请展示 1 项，以及 WP05-31 的制造与 NCR 原事实 2 项，补充卡立卡后改挂。
2. `AC-PLM-LR02-012` 关联 WP05-31，由真实返工事件验证操作次数计量、同一实物按件去重及原操作重报。WP05-30 接续真实 Claim 与不同计量限制下的暴露保护。

PLM-DEV-01 保持开放。108 条原 AC 中 13 条有模拟运行证据，95 条保持 `NOT_RUN`。其中 83 条由 WP05-30、WP05-31 或 WP14-07 接续，12 条待补充卡。两项必需修订仍由 WP14-07 联验。 [总控逐项核对原件](<D:/CP6-test-artifacts/WP05-29/coord-verify-20261130T095032Z/remaining-acceptance.json>)

## 有效时间与预算

| 执行轮次 | 本轮秒数 | 累计秒数 |
|---|---:|---:|
| [首轮交付原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/delivery.json>) | 13,048 | 13,048 |
| [R1 交付原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/delivery.json>) | 2,103 | 15,151 |

累计 15,151 秒（4 小时 12 分 31 秒），L 预算 28,800 秒，余 13,649 秒，新增拆分 0。计划累计 603,283.051 秒，缓冲累计 105,138.256 秒，登记关闭卡 92 张。

## 卡级台账生效

登记前 fetch 核实 `origin/main@8f55afde022f547225af61a8bbbfb482f9be3b8a` 已在候选历史中。七项直接前置及递归、拆分余卡共 19 项均为 `DONE`。前滚迁移 `20261130060000_EngineeringDeviationPolicy` 已在隔离 PostgreSQL 核验工程原件保留、非属主最小授权及七类服务入口。

卡级 `DONE` 在 #1356 合入受保护 `main` 且核实远端包含产品候选和本次台账提交后生效。实际合并 SHA 以 PR 回执为准。分支 `codex/wp05-29` 与 Main 线 DEV-2 席位保留给 `CP6-EXEC`，租约为 `active`。

## 开工记录与实现前的不变量

2026-11-30 05:28:57 UTC，Main 的 DEV-2 由 CP6-EXEC 领取。远端 main 为 8f55afde022f547225af61a8bbbfb482f9be3b8a，无同卡远端分支或 PR。直接前置 S01-02、S02-00、WP02-10、WP02-13、WP05-03、WP12-06、WP12-07 及递归前置和 WP02-13b 均为 DONE。独占 Main:engineering-deviation 和 ApprovalDispatcher.cs。DEV-1 持有 WP05-12 的工程基线资源。

1. 原差异位置与准确技术身份标识限制谱系。申请编号变化、续期和重审沿用谱系。版本只追加，申请、工程与质量意见、接受、拒绝、停止新用各有独立原件。
2. 政策保计量对象、发生事件、观察 Owner、单位、精度、去重口径、计量方式和专业证据。缺失、未知或冲突时不能批准。计量基准不兼容时禁止推定换算。已用 U 与未结 H 跨申请承继，新总额 L 的差额为 L−U−H，负差额保留真实值。
3. 事后让步保存原不符合及发生、发现和提交时点。决定时间由服务端产生。事后批准不产生事前 Claim，所有政策动作均不修改 REL 或执行事实。
4. DEV 决定仅适用于准确基线、位置、配置、Site、对象、用途、有效期与专业条件。缺独立 REL 依据或组合不匹配不能取得用途许可。停止新用保留历史事实。历史版本只读其当时已存在的数据。
5. 当前主体、租户、动作、对象和整组字段在每个出口核对。写入时在同一事务复核当前授权。原命令同体重放，异体冲突，业务结果、审计与版本原子提交。错误前不得提交部分业务数据。并发 CAS 和原键互斥。40001 仅整笔重试本卡写入，耗尽返回 503 TECHNICAL_RETRY。
6. 原命令恢复绑定原主体和范围。前端写前检查动作及可写性，丢响应立即保留原键，加载时自动查询，确定拒绝清理对应原键。权限版本变化清除受控展示。异步迟到结果不能跨身份展示。
7. 新对象逐表与函数授权，收回 PUBLIC。业务登录只在本卡表或共同授权门的具体行持锁，其他来源只读。既有 OA 来源派发保持原合同。DEV 专业决定不得由旧流程终态回调代写。
8. 本卡四项正反验收以组合测试验证。原目录 PLM-DEV-01 共有 108 项。真实 Claim/多限制并发由 WP05-30 接续，实际使用、更正、释放与关闭由 WP05-31 接续，跨 Owner 的独立许可和执行由 WP14-07 联验。

## 业务边界与对外出口

本卡将 WP05-03 工作修订的原 ID、版本、摘要与差异位置绑定。相同技术位置的第二个谱系被拒绝。新申请须在原谱系提出后继。每一版可同时看到待审、已接受和最近拒绝的政策。工程、质量、必要客户意见按准确政策版分别留原，反对或不可豁免时禁止接受。计量起点由具备计量动作权的原观察人签认一次。批准只能沿用已签认的计量基准。后继批准前沿用原余额。后继起点在将来时，范围核对读取当时有效政策及其余额。缩限时显示完整负差额。真实 Claim 分配与后续动态 U/H 事件归 WP05-30/31。

所有 HTTP 读写沿可信原会话取租户、主体与环境。只对本人或租户范围开放，三个字段组 Decision、Exposure、Scope 整组核读或写。引用工程修订还需当前工程修订查询权与原对象可见性。服务端对本卡资源使用原 OperationsOwner 授权计算，在自己的事务中获取共同授权门、复核原主体及来源。修改时既有 IAM 锁只落在共同门的具体行上，工程来源表只读。原正文、办理主体、理由、结果与版本在同一事务留存。

| 入口（API 根为 /api/engineering-deviations/owner-v1） | 当前授权、原命令与版本 |
|---|---|
| GET scope | DEV、修订查询权与三个字段读权。只返回本租户、环境、主体、权限版本和字段可写性。 |
| GET 首页或分页 | 同时按 DEV 数据范围和技术来源对象过滤，再分页。 |
| GET {id}?version= | 同一两侧对象读权。准确历史快照，未指定版本时取最新。 |
| POST {id}/applicability | 只读。按提交的完整技术身份、范围、余额及实际生效时间核 DEV，返回独立 REL 许可要求。 |
| POST commands，PROPOSE | propose 动作、两侧对象与源修订原版摘要。创建以版本 0 为前提，后继沿原位置和版本。 |
| 同入口，ENGINEERING、QUALITY、CUSTOMER | 各需对应动作、独立于申请人的专业主体、准确待审版本和原证据版本。 |
| 同入口，OPENING | meter 动作并符合政策指定原观察人，仅首次签认完整 U/H 与证据。 |
| 同入口，ACCEPT、REJECT | decide 动作，申请人不能自批。接受需计量、完整期限和一致专业意见，拒绝保留原生效决定。 |
| 同入口，STOP | stop 动作，须有有效接受记录。追加停止新用事件，不修改历史实际。 |
| GET operations/{id} | 同主体、当前 DEV 与修订读权。已提交结果另核原对象。未知原键返回 UNKNOWN。 |
| POST operations/{id}/close | 已有结果按当前授权回读。对未提交键重核原动作、范围、源对象及可写字段，与迟到命令争用同一原键锁。 |
| OA ApprovalDispatcher | PLM_DEV_DECISION 在旧终态回调前交回专业 Owner。既有 ITER 防线、无 BizType、未知类型、通过与驳回均沿原实现。 |
| /plm/engineering-deviation | 按 DEV 与修订读权展示，按各动作、字段可写性、待审状态与独立身份提供办理。权限事件使旧展示失效，持租户与主体浏览器锁后再登记原键，确定性拒绝只清本笔。 |

commands 共用原键锁、谱系锁、期望版本和同事务原命令日志。新谱系增加原技术位置唯一约束。整笔 40001 使用既有重试助手。提交失联按原键查询。表单以十进制字符串传递精确数量，历史只读所选版本。

## 原 AC 逐项出口

原目录六个来源的文件摘要已逐份与主目录归档核同，完整 108 条断言见本轮原件 original-108.json。归档 originals 下 20 个 XLSX 逐工作表核对。主链 PB01 工作簿两处第 127 行引用本目标，登记状态 PLANNED_NOT_CREATED。RC1/RV01 包含 188 个 Markdown、JSON 或 HTML 成员。目标目录标明 COMPLETE，计数为 108。未发现另列独立 DEV 编号的工作簿验收，不将 ITER 的 30 项套入 DEV。检索原件见 workbook-matches.json。

下表“政策”“让步”分别指 Deviation_forward_login_successor_keeps_exposure_history_and_separate_decisions 和 Deviation_concession_real_times_conflicts_missing_basis_and_permission_revocation。测试数据均为 SIMULATED。未完成项保留原断言的完整义务，移交只指后续验收出口。

| 原编号 | 原场景 | 本卡运行或未完成出口及理由 |
|---|---|---|
| AC-PLM-PG03-A009 | 有据接受限定差异只产生DEV决定 | 本卡已验。政策：接受保存限定政策，精确匹配仍返回独立许可要求。 |
| AC-PLM-PG03-A010 | 硬条件缺失不得技术接受 | 未完成。建议新补充卡（Main DEV/专业评审）。已验专业冲突，尚需管理员对原材料身份缺项的精确场景。 |
| AC-PLM-PG03-A011 | 同意图重复申请返回原Claim | 未完成。WP05-30。原意图并发及去重须运行真实 Claim。 |
| AC-PLM-PG03-A012 | 另意图再要6不能突破10 | 未完成。WP05-30。原意图并发及去重须运行真实 Claim。 |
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
| AC-DEV-001 | 事后让步保留真实不符合 | 本卡已验。让步：原 NCR、发生、发现与决定时间分别保存，禁止事前用途。 |
| AC-DEV-002 | 倒填批准被阻止 | 未完成。建议新补充卡（Main DEV/质量）。本卡拒绝夹带已发生事实的事前性质。仍缺从原制造与 NCR 反查并拒绝伪填日期的整场复测。 |
| AC-DEV-003 | 指定批次限定使用 | 本卡已验。政策：同批次匹配、异批次与异用途分别拒绝。 |
| AC-DEV-004 | 拆单绕过额度不允许 | 未完成。WP05-30。换申请号已拒。多个执行单各自真实 Claim 仍须合并核账。 |
| AC-PLM-LR02-001 | 同一限制跨版次保留 | 本卡已验。政策：新申请提出后继时保留 U4/H2 和旧生效余额。 |
| AC-PLM-LR02-002 | 件数不能偷换材料量 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-003 | 失败产品仍有真实暴露 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-004 | 累计回执不相加 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-DEV-005 | 条件可核验的临时接受 | 未完成。WP14-07。本卡保存限定条件。追加检验完成前后实际用途门尚待联验。 |
| AC-DEV-006 | 不可豁免要求不得让步 | 未完成。建议新补充卡（Main DEV/法规）。专业签署不可豁免已拒。原法规条款到本次拒绝的来源链仍待实际验证。 |
| AC-DEV-007 | 偏离接受仍等待基础许可 | 未完成。WP14-07。本卡执行许可始终由 REL 独立给出。生产或交付 Owner 端尚未实调。 |
| AC-DEV-008 | 许可在另一范围不能借用 | 未完成。WP14-07。已测 DEV 异站点拒绝。还缺独立 REL 原许可共同核对。 |
| AC-DEV-009 | 同事实重复不双计 | 未完成。WP05-31。实际采用、实物去向与关闭依赖后续使用原件。 |
| AC-DEV-010 | 退料不自动重开偏离额度 | 未完成。WP05-31。实际采用、实物去向与关闭依赖后续使用原件。 |
| AC-PLM-LR02-005 | 共享10并发6加6 | 未完成。WP05-30。真实意图、最大暴露、分配及不同限制须由 Claim 流程验证。 |
| AC-PLM-LR02-006 | Claim响应丢失 | 未完成。WP05-30。真实意图、最大暴露、分配及不同限制须由 Claim 流程验证。 |
| AC-PLM-LR02-007 | 改量必须新请求 | 未完成。WP05-30。真实意图、最大暴露、分配及不同限制须由 Claim 流程验证。 |
| AC-PLM-LR02-008 | 多限制部分取得 | 未完成。WP05-30。真实意图、最大暴露、分配及不同限制须由 Claim 流程验证。 |
| AC-PLM-LR02-009 | 6中4已用2未结 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-010 | 一次NOT_FOUND不足释放 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-011 | 拆批与重复不增加使用 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-012 | 返工次数依基准不同 | 未完成。WP05-30、WP05-31。WP05-30 核真实意图、最大暴露、分配及不同限制下的 Claim。WP05-31 核真实返工发生后的操作次数计量、同一实物按件去重及原操作重报。 |
| AC-DEV-011 | 到期但历史合法 | 未完成。WP05-31。需联验实际合法使用、到期和原事实回读。 |
| AC-DEV-012 | 撤销不能当已停工 | 未完成。WP05-31。停止只限制新用。MES 未知与现场后果关闭待验。 |
| AC-DEV-013 | 延期经重评仍有界限 | 本卡已验。续期草案保留旧期，工程与质量均签后仍缺客户意见时拒绝。独立客户签有版本的确认单后可接受新期。 |
| AC-DEV-014 | 多次重复不能自动永久化 | 未完成。建议新补充卡（Main DEV/ECM）。缺 ECM 对重复问题的正式受理与回执。 |
| AC-PLM-LR02-013 | 新总12不是再给12 | 未完成。WP05-30、WP05-31。已测 U4/H2 新总 12 的余额 6。原使用与真实 Claim 的追溯待接续。 |
| AC-PLM-LR02-014 | 缩限低于暴露 | 未完成。WP05-31。已测缩限负差额。U4/H6 缩至 5 并持续到原 Owner 终结的原场景待验。 |
| AC-PLM-LR02-015 | 未先Claim的真实超用 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-PLM-LR02-016 | 撤回且结果未知 | 未完成。WP05-31。计量依据已限定。取得真实使用、去重、更正、原键封闭或释放原件仍待联验。 |
| AC-DEV-015 | DEV关闭而质量案件仍开 | 未完成。WP05-31。实际采用、实物去向与关闭依赖后续使用原件。 |
| AC-DEV-016 | 未知余料阻止关闭 | 未完成。WP05-31。实际采用、实物去向与关闭依赖后续使用原件。 |
| AC-PLM-PG04-A025 | 事前事后以真实事实分流｜正常路径 | 本卡已验。让步：原不符合、真实时点与服务器提交时间共同入库。 |
| AC-PLM-PG04-A026 | 事前事后以真实事实分流｜指定边界 | 未完成。建议新补充卡（Main DEV/质量）。本卡保实际时点，需联验原制造事实对伪造事前申请的鉴别。 |
| AC-PLM-PG04-A027 | ECM批准不能代替DEV评估｜正常路径 | 未完成。建议新补充卡（Main DEV 专业分流）。缺独立请求、实际接收与后续应答的交接原件。 |
| AC-PLM-PG04-A028 | ECM批准不能代替DEV评估｜指定边界 | 未完成。建议新补充卡（Main DEV 专业分流）。缺独立请求、实际接收与后续应答的交接原件。 |
| AC-PLM-PG04-A029 | 范围可审与可执行分层｜正常路径 | 未完成。WP05-31。已有限定对象核对。全范围库存未知、父子批和在途覆盖须由实物 Owner 联验。 |
| AC-PLM-PG04-A030 | 范围可审与可执行分层｜指定边界 | 未完成。WP05-31。已有限定对象核对。全范围库存未知、父子批和在途覆盖须由实物 Owner 联验。 |
| AC-PLM-PG04-A031 | 全范围不能被筛选和拆批隐去｜正常路径 | 未完成。WP05-31。已有限定对象核对。全范围库存未知、父子批和在途覆盖须由实物 Owner 联验。 |
| AC-PLM-PG04-A032 | 全范围不能被筛选和拆批隐去｜指定边界 | 未完成。WP05-31。已有限定对象核对。全范围库存未知、父子批和在途覆盖须由实物 Owner 联验。 |
| AC-PLM-PG04-A033 | 换单号不能重置共享限制｜正常路径 | 本卡已验。政策：相同技术位置的后继草案沿用谱系，批准前维持原余额。 |
| AC-PLM-PG04-A034 | 换单号不能重置共享限制｜指定边界 | 未完成。建议新补充卡（Main DEV 页面）。已拒绝换号重开额度。重复申请时展示多源冲突和已有谱系的完整场景待验。 |
| AC-PLM-PG04-A035 | 计量含义未定不可批准可用额度｜正常路径 | 本卡已验。政策：计量政策有准确事件、原观察人、单位与新总额，决定不产生执行许可。 |
| AC-PLM-PG04-A036 | 计量含义未定不可批准可用额度｜指定边界 | 本卡已验。名义上限 10 缺计量含义时拒绝。另测已签计量和专业意见、缺截止时仍拒绝。 |
| AC-PLM-PG04-A037 | 专业意见冲突不由协调人多数决消除｜正常路径 | 未完成。建议新补充卡（Main DEV 专业分流）。意见按主体与版本留存。跨专业请求接收与未回复逐项回读待验。 |
| AC-PLM-PG04-A038 | 专业意见冲突不由协调人多数决消除｜指定边界 | 未完成。建议新补充卡（Main DEV 专业分流）。已测质量反对阻批准。仍待联验原始意见分歧与提交协调人路线。 |
| AC-PLM-PG04-A039 | 交接的是完整限制而非一个状态｜正常路径 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A040 | 交接的是完整限制而非一个状态｜指定边界 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A041 | 完整同范围依据才能关联采用｜正常路径 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A042 | 完整同范围依据才能关联采用｜指定边界 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A043 | DEV暴露来自特定真实事件｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A044 | DEV暴露来自特定真实事件｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A045 | 拆批不重计，真实超用不裁剪｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A046 | 拆批不重计，真实超用不裁剪｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A047 | 多限制全部满足和未知保护｜正常路径 | 未完成。WP05-30。多限制 Claim 与执行意图当前组合门待验。 |
| AC-PLM-PG04-A048 | 多限制全部满足和未知保护｜指定边界 | 未完成。WP05-30。多限制 Claim 与执行意图当前组合门待验。 |
| AC-PLM-PG04-A049 | 累计先核同范围和权威版本｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A050 | 累计先核同范围和权威版本｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A051 | 停止资格不是现实停止事实｜正常路径 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A052 | 停止资格不是现实停止事实｜指定边界 | 未完成。WP05-31。使用、现场后果、原结清或后继关闭的端到端事实待验。 |
| AC-PLM-PG04-A053 | 恢复按Owner逐项判断｜正常路径 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A054 | 恢复按Owner逐项判断｜指定边界 | 未完成。WP14-07。DEV 侧独立决定已实现。缺独立许可实际接收、关联或恢复原件。 |
| AC-PLM-PG04-A055 | 延期是后继评审不是改旧日期｜正常路径 | 本卡已验。后继待审同时读到旧期、新期及原 U4/H2。后继获批且起点仍在将来时，按当前实际生效政策核对。 |
| AC-PLM-PG04-A056 | 延期是后继评审不是改旧日期｜指定边界 | 本卡已验。待审时尝试修改旧批准截止命中不可变触发器 23514。未来窗口未到时禁止提前匹配。停止事件隔断旧版。 |
| AC-PLM-PG04-A057 | 反复偏离不能变成永久无条件标准｜正常路径 | 未完成。建议新补充卡（Main DEV/ECM）。须有重复偏离向 ECM 分流并取得真实处置的后继。 |
| AC-PLM-PG04-A058 | 反复偏离不能变成永久无条件标准｜指定边界 | 未完成。建议新补充卡（Main DEV/ECM）。须有重复偏离向 ECM 分流并取得真实处置的后继。 |
| AC-PLM-PG04-A059 | 新上限是总额且不能裁剪已使用｜正常路径 | 本卡已验。政策：L10 至 L12，草案期间余额 4，批准后余额 6。 |
| AC-PLM-PG04-A060 | 新上限是总额且不能裁剪已使用｜指定边界 | 本卡已验。政策：缩至 3 时保留 U4/H2 和负差额，阻止新用。 |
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
| AC-PLM-FB02-011 | 计件已得但操作额度不足 | 未完成。WP05-30。件数与次数的多限制意图待验。 |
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
| AC-PLM-FB02-058 | 限定DEV试制不循环 | 未完成。WP14-07。用途、条件与质量专业 Owner 的独立采用和最终决定待验。 |
| AC-PLM-FB02-059 | DEV硬前置不可后置 | 未完成。WP14-07。用途、条件与质量专业 Owner 的独立采用和最终决定待验。 |
| AC-PLM-FB02-060 | 观察触发后有旧在制 | 未完成。WP05-31。需真实操作、实物谱系、旧占用或未决后果的原件。 |
| AC-PLM-PG05-X012 | 多产出B缺报：各账按自己的事件，整组不假关闭 | 未完成。WP14-07、WP05-31。多产出、缺报与各 Owner 实际计量仍待联验。 |

R1 另有 PE-CP22-EXACT-PROFESSIONAL-ADOPTION-NOT-RUNTIME-POS 与 NEG。两项均未完成，由 WP14-07 接续对 17 角色中 role15 的实际部署采用及缺少合格 provider 时的封闭联验。

## 卡级验收与组合用例

下表中的后端名称均属于 `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests`。测试通过真实服务和 PostgreSQL 事务写入明确标记的模拟资料。原专业意见、观察人、用户、工程来源、时间及登录均为本轮合成数据。

| 派工验收与不变量 | 实际用例 | 核对点 |
|---|---|---|
| 正例一，后继总限额承接旧 U/H、历史截断、停止与拒绝分别留原 | `Deviation_forward_login_successor_keeps_exposure_history_and_separate_decisions` | L10/U4/H2 时余额 4。申请二待审期间仍为 4，批准 L12 后为 6，缩至 3 后为 −3。拒绝另一草案后可分别读出第 3 版接受和第 4 版拒绝。 |
| 正例二，事后让步保留真实不符合与时间 | `Deviation_concession_real_times_conflicts_missing_basis_and_permission_revocation` | 原 NCR、发生与发现时间留存。决定发生在发现后，生效起点取服务器决定时间。没有事前匹配、独立用途许可或 OA 实例。 |
| 反例一，无计量依据、期限、专业依据或跨单位映射不得批准 | 同一让步组合用例 | 草案可留原。缺依据拒绝批准，质量标记不可豁免时工程同意仍不足以批准。无原映射的单位更换被拒绝。 |
| 反例二，准确批次与版本且有余额才匹配 DEV，REL 单独裁决 | 同一后继组合用例及 `Deviation_actual_HTTP_strict_original_identity_and_no_cache_after_revocation` | 站点、批次、基线、配置、用途任一不符均不匹配。准确组合仍返回 `executionAuthorized=false`。 |
| 并发、原键和提交期 40001 | `Deviation_competing_versions_original_keys_and_serialization_retry_are_atomic` | 两笔同版本追加仅一笔提交。提交时一次 40001 完整回滚并重试成功，持续冲突耗尽返回 503 TECHNICAL_RETRY，封闭原键仍为 UNKNOWN。 |
| 对象、字段与当前主体 | `Deviation_originals_require_current_native_source_object_field_and_actor` 及 HTTP 用例 | 原工程摘要不符不能创建。来源收窄后列表、历史及封闭均受限。隐藏 Exposure 后再次读原件和同键重放均返回 403。实际 HTTP 拒绝未声明字段，撤销修订读权后原键回读返回 403 和 no-store。 |
| 数据库前滚、新对象授权 | 同一后继组合用例 | 对 8f55afde 的最后一项迁移建隔离数据库，在前滚前创建非属主业务登录并写入原工程版本。前滚后原摘要相同。该登录实际调用全部 API 对应的服务方法，检查函数 EXECUTE、PUBLIC 收回及无业务表 UPDATE。 |
| 共享派发、页面原键和撤权 | `Deviation_workflow_terminal_cannot_replace_owner_decision`、`EngineeringDeviationPolicyView.spec.ts` | 旧终态派发不能签 DEV 决定。页面覆盖加载即恢复、异身份和权限变化、锁等待期间失权、确定拒绝、未知结果、错版回执与条件性封闭。 |

## 实现范围与共享调用方

- `ApprovalDispatcher.OnInstanceFinishedAsync` 在已有专业 Owner 守卫中增加一个准确的 PLM_DEV_DECISION 值。五种原审批来源保持原分支。DEV 的申请、专业意见和决定由本卡专业入口办理。
- `OperationsOwnerV1.AuthorityCoreAsync` 增加本卡资源的三个准确字段名，原资源继续采用原字段合同。重试仅包围 DEV 的两个写入口，沿用既有已确认 40001 判断。提交未知仍走原键。工程来源不调用共享业务图锁。
- `Program.cs` 只添加本卡权限及依赖注入。路由注册仅添加偏离页面。前滚迁移新增两张不可变表、一项原命令校验函数、对应权限、菜单和动作。差异检查覆盖完整任务分支。开工时两线的已提交文件无重叠。收尾核对发现一处后来出现的共享路径 OperationsOwnerV1.cs。本卡 06:09 UTC 提交修改 AuthorityCoreAsync 第 128 行的 DEV 字段目录。WP05-12 的 08:53 UTC 提交在 ExecuteAsync 第 205 行之后新增工程基线围栏。两个修改块分属不同方法。DEV-1 工作区及其工程基线、来源检查专属文件均未写入；两线集成时须由总控核对共享文件。[两侧差异与提交时间](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/lane-overlap.json>)。

## 首轮结果、基线对照和一次修正复验

首轮候选固定 385 个方法，12 组共 409 个 .NET 测试实例，398 通过、11 失败，跳过 0。受影响 Vitest 4 个文件 88/88 通过。全量 Vitest 407 个文件共 3,741 个断言，3,738 通过、3 失败，另有一个测试文件收集失败。vue-tsc 与 Vite 退出码均为 0。

在指定基线对 11 个失败的 .NET 用例和三个失败的前端文件各做了一次对照。下面 10 个后端用例的错误及首个仓库源码位置均相同，记为 PRE_EXISTING。[原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/comparison-details.json>)

| 同败的后端用例 | 两棵源码树上的共同观察 |
|---|---|
| `NativeBrowser_actual_iteration_application_reauthorization_has_continuous_PostgreSQL_receipts` | ITERATION_REVIEW_CANDIDATE_NOT_READY，`CP6.Core/Services/Plm/IterationCandidateService.Reviews.cs:27` |
| `IterationBusinessDelegation_new_actor_requires_explicit_application_authorization_and_keeps_receipt_chain` | ITERATION_REVIEW_CANDIDATE_NOT_READY，`CP6.Core/Services/Plm/IterationCandidateService.Reviews.cs:27` |
| `Wp0520_fb01_011_submitter_manager_cannot_approve_while_an_independent_cosigner_has_a_pending_task` | ITERATION_REVIEW_CANDIDATE_NOT_READY，`CP6.Core/Services/Plm/IterationCandidateService.Reviews.cs:27` |
| `IterationApplicationAuthority_replaced_grant_requires_explicit_reauthorization` | ITERATION_REVIEW_CANDIDATE_NOT_READY，`CP6.Core/Services/Plm/IterationCandidateService.Reviews.cs:27` |
| `IterationApplicationAuthority_revised_grant_requires_explicit_reauthorization` | ITERATION_REVIEW_CANDIDATE_NOT_READY，`CP6.Core/Services/Plm/IterationCandidateService.Reviews.cs:27` |
| `IterationApplicationAuthority_delegated_to_self_requires_explicit_reauthorization` | ITERATION_REVIEW_CANDIDATE_NOT_READY，`CP6.Core/Services/Plm/IterationCandidateService.Reviews.cs:27` |
| `IterationApplicationAuthority_self_to_delegated_requires_explicit_reauthorization` | ITERATION_REVIEW_CANDIDATE_NOT_READY，`CP6.Core/Services/Plm/IterationCandidateService.Reviews.cs:27` |
| `ReturnedWithdrawal_Iteration_real_sendback_delivers_original_and_recovers_lost_response` | ITERATION_REVIEW_CANDIDATE_NOT_READY，`CP6.Core/Services/Plm/IterationCandidateService.Reviews.cs:27` |
| `EngineeringRebase_TC018_two_engineers_recover_an_occurrence_conflict_and_adopt_the_newer_frozen_baseline` | HttpClient 15 秒超时，`CP6.Tests/Erp/EngineeringRebaseFrozenPostgreSqlTests.cs:35` |
| `Operations_actual_Program_login_csrf_current_owner_and_transport_contracts` | 409 LOCATION_CONTROL_UNAVAILABLE，`CP6.Tests/Erp/OperationsOwnerHttpPostgreSqlTests.cs:67` |

前端 `main.spec.ts` 的两项权限预加载断言、`SpaceHomeView.spec.ts` 的语言缓存断言，以及 `StockQcOwner.spec.ts` 收集时模拟模块缺少 `createI18n`，均在基线得到相同结果，记为 PRE_EXISTING。菜单 23505 与 AuditAtUtc 42703 没有出现在本轮失败中。

首次候选的 `EngineeringBaseline_actual_Program_HTTP_freeze_closed_body_CSRF_reads_and_original_cancellation` 在 15 秒超时，基线同例通过。修正候选单独复验再次命中同一 15 秒客户端限时。首轮在测试第 33 行 POST /freeze，复验通过该步后在第 34 行 GET /operations/{原键} 回读时超时。该超时保留为未通过的门禁。现有三份 TRX 可证明超时位置，不能确定超时根因。本卡专属入口未出现在这两次失败堆栈中。[首轮 TRX](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-engineering/results.trx>) · [基线 TRX](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-engineering/results.trx>) · [修正复验 TRX](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-engineering/results.trx>)。

修正仅涉及偏离服务、模型、页面及其测试。从实际生效的最近政策判断当前范围和余额，停止事件阻止恢复旧版。页面按发出请求时的字段组合核对，撤销迟到结果，申请性质改变时清掉隐藏的事后字段。原键回执须能关联准确的专业版本。修正后重新运行全部 6 个 DEV 用例、前述 1 个基线 HTTP 用例、4 个受影响 Vitest 文件（含新增 2 例），以及 vue-tsc 和 Vite。与修正无关的共享调用方复用首轮固定源码上对应原件。树差仅在本卡专属路径，见 [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/corrected-diff.txt>)。

修正用例还验证了待审期间原地修改截止被数据库拒绝、未来窗口保持原生效余额、停止后新窗口尚未生效、必要客户签认、无截止、迁移前后按原件字节重算 SHA-256，以及共用原命令存在但缺少对应专业版本时原键查询拒绝给出成功。页面的组件级模拟与实际 HTTP/PostgreSQL 调用分别验收。

修正候选页面 Vitest 90/90，Vite 通过。vue-tsc 在偏离页面 spec 的第 84、101 行报 TS2532。已在提交 `1f8597a19afc8b1e10aa3006207ba654c85c4c41`（树 `ece319204b72bedb42bcb39119d7deb9d9e5b800`）为这两处已实际记录的调用补上 TypeScript 非空断言。相对复验树只有测试文件这两个字符不同。该提交未追加运行类型检查或组件用例，因此最终树的类型检查记为未验证。[原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/type-fix-source.json>)。

## 按源码树核对的本地验证

.NET 使用 SDK 10.0.404、Release 和锁文件还原，restore、build、test 共用各自源码树的 artifacts 路径。npm 使用 Node 20.19.0 和锁文件。候选源码逐 Git blob 核对后导出，包含根 Directory.Build.props。 PostgreSQL 18 仅监听回环地址，各组使用新建的 permission-consumption- 目录。所有计数取 TRX 或 Vitest JSON。筛选器与实际 TestMethod 逐项核对。

- candidate 提交 `9c81e5aaf33ac6b4f5764e503d5c95336280b015`，树 `0efdc6e9dd6ba67a3caab31622c3d89bf177cf95`，18285 个源码原件。[原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/candidate-source.json>)
- baseline 提交 `8f55afde022f547225af61a8bbbfb482f9be3b8a`，树 `fe5514f453d51917c76c23b9179ae377272799a6`，18275 个源码原件。[原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/baseline-source.json>)
- corrected 提交 `846c9f1421f3f65f0c992c21addafb84f73d7bb4`，树 `7e088168a4bb86baff97f327ab72518cd13aa8aa`，18285 个源码原件。[原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/corrected-source.json>)

| 源码树 | .NET 分组 | 方法 | 通过 / 失败 / 跳过 | TRX | TRX SHA-256 |
|---|---|---:|---:|---|---|
| baseline | base-browser | 1 | 0 / 1 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-browser/results.trx>) | `37c7e32d2a56fb21449e1c2ffc6c6a2c5673a4896ae753f3d1eb8ecccf4aee57` |
| baseline | base-engineering | 2 | 1 / 1 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-engineering/results.trx>) | `1114a43faa0499ecdd9aa66c89f751e070a22519482946de4581b854b30111b3` |
| baseline | base-iter | 6 | 0 / 6 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-iter/results.trx>) | `11538f70ab7da107f3a583e3d195d65585ac1df2f327133aa2d75aff6b32fce0` |
| baseline | base-price-owner | 1 | 0 / 1 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-price-owner/results.trx>) | `92fae803813232a0fba074308c33101c9b2f130e6958d30e123f49b57b7202be` |
| baseline | base-wf-oa | 1 | 0 / 1 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-wf-oa/results.trx>) | `43b35499ea4e29ddb10d0f16d31013a1a76a1f4241d674d08e060a0eb0863588` |
| candidate | final-browser | 4 | 3 / 1 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-browser/results.trx>) | `526bc389d17e684592e548f64af4c72278303b461efe7fab93c23494cdeeac59` |
| candidate | final-engineering | 33 | 33 / 2 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-engineering/results.trx>) | `3e6be4f37c37803ef69a5769636a183a100601433a03399264a70d08595433d9` |
| candidate | final-iter | 82 | 79 / 6 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-iter/results.trx>) | `e5079f05e5c2fb194b27ba83c3076096b99029600a5e69a2ce66f3c602ac91d4` |
| candidate | final-native-owner | 1 | 1 / 0 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-native-owner/results.trx>) | `2048b46660addff96e50ac4aaa096ca94b29227b3fe5a1754caff4df83d6b112` |
| candidate | final-oa-additions | 1 | 1 / 0 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-oa-additions/results.trx>) | `fd478e7e612b59e8f7ee10cab270746172e6d2812d7ff91935ec1b9a1d16e9d4` |
| candidate | final-permissions | 9 | 9 / 0 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-permissions/results.trx>) | `05fe2d479cf5b4e100c35f25c8631492058ab887700350dd497835504384c4bb` |
| candidate | final-policy | 6 | 6 / 0 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-policy/results.trx>) | `61014d7bf822f0f5254512ca55102e4826a41454c5e9972702b4282364f6e169` |
| candidate | final-price-owner | 35 | 38 / 1 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-price-owner/results.trx>) | `dd50d21693b06e5387489e64725d18a063ddf2ea2198f7a71459b15de7608056` |
| candidate | final-sources | 33 | 35 / 0 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-sources/results.trx>) | `fd1c99fc53740a11779df6a801a5eb54979616dc53ed4e20de49a5a6074ec879` |
| candidate | final-subflow | 1 | 1 / 0 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-subflow/results.trx>) | `3df718787369616ee07985bfc52262eb8250aedfd4b32e584b4e2096da15f8df` |
| candidate | final-wf-oa | 95 | 97 / 1 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-wf-oa/results.trx>) | `97d4487664901f005a327cc1d063e1b93139db5566a1ffa5d134753472c97322` |
| candidate | final-wp05-02 | 85 | 95 / 0 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-wp05-02/results.trx>) | `8981041281618ebea3622851d912236619fe335244ac051b3e5495035108faad` |
| corrected | fix-engineering | 1 | 0 / 1 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-engineering/results.trx>) | `af347c9190c63aba6ce1c5148edc6dea0af2357607cdf43d8dc4358dc41ba757` |
| corrected | fix-policy | 6 | 6 / 0 / 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-policy/results.trx>) | `cbbe9686c02333144daae709e9a0968a55fedd93d887bf7821d31dac480ea1c0` |

| 源码树 | 前端或构建 | 实际结果 | 命令及输出原件 | 结果文件 SHA-256 |
|---|---|---|---|---|
| baseline | base-build | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-build/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-build/output.log>) | `e7f01ff07a589af1276cd5d2a064a492ef49f2c269462b9f365b0a30f78fe580` |
| baseline | base-ci | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-ci/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-ci/output.log>) | `e3804af8bad179c50d95827b8c07ea238bf667c98ee6f6b6de0ac9b494fc1fc5` |
| baseline | base-restore | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-restore/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-restore/output.log>) | `6e03d76ea3e13cc404e252f0ea6e3950b8ba778c9aed35c299dc0633888c479e` |
| baseline | base-web | 3 个文件，8 通过、3 失败、0 跳过 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-web/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/base-web/vitest.json>) | `9b9bf4fe370a53a653b6e4767f2514fd563c877952090f7acf95919c405cd6b4` |
| candidate | final-affected-web | 4 个文件，88 通过、0 失败、0 跳过 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-affected-web/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-affected-web/vitest.json>) | `3d444708e5101eeeb9c8ef421b999cdeb5f40125eb6c5bffad9ec0354de24f33` |
| candidate | final-build | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-build/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-build/output.log>) | `0bc7c05458dbdb43f89e24849562de65447a3219d91d0c45056569165309877a` |
| candidate | final-ci | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-ci/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-ci/output.log>) | `af064e7af96467f4ae8d68889c058335617592b459d49424f936dd666082ebfd` |
| candidate | final-restore | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-restore/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-restore/output.log>) | `f670051da3ca15101b2b8699eb5ca32de3de5d7294b29832ed1e79c2d1a932cd` |
| candidate | final-type | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-type/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-type/output.log>) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| candidate | final-vite | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-vite/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-vite/output.log>) | `a8105b89008fdea2b5060d04093cf60a2de9c1740959178a0dbb888036224467` |
| candidate | final-web | 407 个文件，3738 通过、3 失败、0 跳过 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-web/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/final-web/vitest.json>) | `1cb32e3ec600a8503bd2cb75c3830d3caa4a27f43c6385fde6ad4be32a5ad6bb` |
| corrected | fix-affected-web | 4 个文件，90 通过、0 失败、0 跳过 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-affected-web/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-affected-web/vitest.json>) | `88424eea146d8ec52d02c3ff45ebb38d6138a482bd220db5cbee874a3e355fc1` |
| corrected | fix-build | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-build/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-build/output.log>) | `8b1933dbb3336cc718f670f1ac014a95404f2715ccfa64f8c8ce57bdb00ec54b` |
| corrected | fix-ci | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-ci/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-ci/output.log>) | `cb15ded05c8f8ffcd868575c880f5ab25e57e2745fb3980fefe9493c5702aafa` |
| corrected | fix-restore | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-restore/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-restore/output.log>) | `5544c11860dc67115012dbc0c31bb5731f8382fa3daa11d6742e997c5c81b417` |
| corrected | fix-type | 退出码 2 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-type/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-type/output.log>) | `130c296224754bdfbaf2b769a3630c85ed4dabd644c585394760505dcbf6d0c6` |
| corrected | fix-vite | 退出码 0 | [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-vite/run.json>) · [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/fix-vite/output.log>) | `949720970fa780092d7f1c81415c781a856bf9ad527a949f3d092c901e2305a3` |

逐方法覆盖、归属和执行后停机状态见 [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/coverage.json>)。原 AC 和工作簿定位见 [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/original-108.json>)、[原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/workbook-matches.json>)。

## 初轮交付与席位

四项卡级业务验收通过。工程冻结 HTTP 回归门禁仍未通过。测试类型标注修正后的 vue-tsc 尚未验证。卡状态 BLOCKED。PLM-DEV-01 原目录 108 项中 13 项有对应模拟运行结果，95 项未完成。两项 R1 联验亦未完成。上表逐项给出接续卡，找不到在册承接卡的条目标出建议归属。

修正产品候选 `846c9f1421f3f65f0c992c21addafb84f73d7bb4`，树 `7e088168a4bb86baff97f327ab72518cd13aa8aa`。产品候选相对派工基线共 14 个文件，新增 1,520 行、删除 2 行，含一项 PostgreSQL 前滚迁移。测试类型标注提交后，末次交付提交仅补本报告。交付 HEAD、其树、完整 `git diff --stat origin/main...HEAD`、远端和席位登记见 [原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/RECEIPT.md>)。

自 05:28:57 UTC 领取至 09:02:54 UTC 报告生成累计 12,837 秒，L 卡预算 28,800 秒。C 盘本轮临时目录已回收，端口 55471–55479 和本轮进程在回收前后均为空。[原件](<D:/CP6-test-artifacts/WP05-29/exec-20261130T052857Z/cleanup.json>)

分支 `codex/wp05-29` 留在 DEV-2，Owner 为 CP6-EXEC，保留给总控处理阻塞。恢复入口为工程冻结 HTTP 测试第 33 至 34 行及三棵树上的 TRX。派工允许的一次修正复验已执行。进一步复验需由总控确定，原 HTTP 测试继续使用 15 秒限时。最终测试源码的页面 spec 和 vue-tsc 亦保留为接续验证。交付后工作区 porcelain 输出和工作流双侧静态检查见最终回执。此次仅本地提交，派工要求保留席位，未推送、建 PR、合并、部署或 finish。

## R1 冻结 HTTP 对照与最终候选验证

总控返工卡指定的主线 A 为 `8f55afde022f547225af61a8bbbfb482f9be3b8a`（树 `fe5514f453d51917c76c23b9179ae377272799a6`）。候选 B 为 `19ffc3f05f6740c6da2c85a89fea97dc96d92207`（树 `6806762a8afdbdd7d1fb18b1e96a35196268fb16`）。B 包含测试类型修正 1f8597a19。两棵树由 Git 导出并核对全部 blob。[A 源码清单](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/baseline-source.json>) · [B 源码清单](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/candidate-source.json>)。

同机同一回环端口 55473，使用 .NET SDK 10.0.404 Release、新建 PostgreSQL 18.6 隔离实例及 SIMULATED 数据。两棵树的 .NET Release 编译均在四次测量前完成，A1、B1、A2、B2 依次执行同一个冻结 HTTP 测试。测试宿主和数据库逐轮重建，HttpClient 每次仍为 15,000 毫秒。两树的原测试夹具相同，仅在临时测试程序集链接同一个 Stopwatch 计时拷贝，原请求和断言照常执行。准备阶段首次 MSBuild 未替换原文件导致重复类型，按编译项名称选择唯一夹具后构建成功。该次编译未运行用例。[探针差异](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/probe.diff>) · [测试编译配置](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/probe.targets>)。

| 顺序 | 登录（秒） | 有效冻结提交（秒） | 原操作回读（秒） | 整例（时:分:秒） | 结果 | 整机平均 CPU / 最低可用内存 |
|---|---:|---:|---:|---|---|---|
| A1 | 6.870（200） | 15.011（超时） | 未到达 | 00:02:16.0913589 | Failed | 36.3% / 0.36 GiB |
| B1 | 5.625（200） | 15.015（超时） | 未到达 | 00:02:12.0649256 | Failed | 33.4% / 2.12 GiB |
| A2 | 4.943（200） | 15.008（超时） | 未到达 | 00:02:10.4119570 | Failed | 31.0% / 2.13 GiB |
| B2 | 6.206（200） | 15.001（超时） | 未到达 | 00:02:13.3274892 | Failed | 34.6% / 1.88 GiB |

括号为 HTTP 状态或超时。有效提交指通过 CSRF 与闭合输入检查的第三次 POST /freeze，随后查询 GET /operations/{原键}。超时值是客户端停止等待的时点。整机 CPU、可用内存、运行队列和磁盘吞吐每秒实测一次。[逐步耗时与负载](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/comparison.json>)。

四份 TRX 均为 Failed。A、B 各两次都在合法 POST /freeze 的同一调用位置达到原有时限。B1 的整例比 A1 快 4.03 秒，B2 比 A2 慢 2.92 秒。四轮测量期间的整机平均 CPU 为 31.0%–36.3%，合法冻结请求窗口内为 25.5%–39.6%。首轮曾在同一基线完整通过，此次基线两次均复现。按返工卡判定为 PRE_EXISTING、负载敏感，没有观察到候选稳定变慢。四次冻结均未收到成功回执，原操作回读的延迟没有实测值。客户端在时限处中止，服务端完成耗时和具体瓶颈仍未知。本轮保留原 15 秒时限及产品实现。

| 轮次 | TRX 原件及 SHA-256 | HTTP 与负载 |
|---|---|---|
| base-A1 | [TRX](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/base-A1/results.trx>) `a1f362d0f7a0990c9d538aa12ccc15f075175310b979a9603f910e04f7f6ea10` | [请求](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/base-A1/http.jsonl>) · [整机负载](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/base-A1-load.jsonl>) |
| product-B1 | [TRX](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/product-B1/results.trx>) `4fff06be57b0667485f6ac2b5bfe82973b766cb26ffd39053422903ef422cbc0` | [请求](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/product-B1/http.jsonl>) · [整机负载](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/product-B1-load.jsonl>) |
| base-A2 | [TRX](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/base-A2/results.trx>) `4818616123e515c73a9d72ee6411b2812f7e3eeb6a283b3665d0a78d6f7d29e3` | [请求](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/base-A2/http.jsonl>) · [整机负载](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/base-A2-load.jsonl>) |
| product-B2 | [TRX](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/product-B2/results.trx>) `fa0e6b1830a88df19368eda47b390727882d7b0fc38eff7f59a4490f85948ed3` | [请求](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/product-B2/http.jsonl>) · [整机负载](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/product-B2-load.jsonl>) |

### 最终前端验证与范围

在 B 树的锁文件依赖和 Node 20.19.0 上，`vue-tsc --build --force` 退出码 0，Vite 生产构建退出码 0，各执行一次。[类型检查](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/product-type/run.json>) · [Vite 构建](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/product-vite/run.json>)。

本轮仓内仅补交付报告。四项卡级业务验收沿用首轮 6 个后端组合和修正树 90 个受影响前端断言。原目录仍为 108 项中 13 项已验、95 项未完成，另有两项跨域联验待接续。首轮报告已逐项列出接续归属。[首轮原件索引](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/prior-evidence.json>)。

WP05-29 在 OperationsOwnerV1.AuthorityCoreAsync 增加偏离字段映射，WP05-12 在 ExecuteAsync 增加工程基线围栏。两处分属不同方法。本轮只在 DEV-2 提交报告。[两线差异](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/overlap.json>)。

报告整理时本轮 2,030 秒，计入首轮 13,048 秒后累计 15,078 秒。临时目录、实例、监听和本轮进程已清理。分支 codex/wp05-29 及 DEV-2 席位保留。最终提交、完整差异、席位和累计秒数见 [R1 本地回执](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/RECEIPT.md>)。[清理核验](<D:/CP6-test-artifacts/WP05-29/exec-20261130T090956Z-r1/cleanup.json>)。

WP05-29 READY-FOR-REVIEW
