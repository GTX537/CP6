# WP05-39 执行自查

| 项 | 规则和探针 |
| --- | --- |
| A1 | [原生 HTTP 读门](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs) 中 `Wp0539_H2_http_missing_children_cross_tenant_and_revoked_source_are_identical` 对不存在根、目录子版本、原键、选择子键和撤权响应比较状态与正文。 |
| A2 | [原键路径](../../../../CP6.Core/Services/Plm/ConfigurationSubstitutionService.cs#L169) 在访问原日志前核配置范围。GET、同键同体和异体复用同一披露。复权后完整回读见 H2。 |
| A3 | [来源读门](../../../../CP6.Core/Services/Plm/ConfigurationSubstitutionService.Sources.cs) 复用原 CFG、BOM、ERP 客户、Site、UOM 的 Owner 读权。R1 按同一 PostgreSQL 切点读取业务事实，CFG 根及各来源读权仍由当前权限和最终授权围栏确认。 |
| A4 | [权限反射用例](../../../../CP6.Tests/Plm/ConfigurationSubstitutionTests.cs) 按 HTTP 动词与完整模板检验全部新增入口及登录要求。 |
| B1 | [入口改动](../../../../CP6.WebApi/Program.cs) 为独立服务注册。R1 只从 `ResolveOwned` 启用切点读法，既有 BOM、配置和 ProductService 调用走原 Owner 读取。 |
| B2 | N/A。既有业务请求类型及其严格 JSON 属性未修改。受影响既有工程和经营产品组纳入验证。 |
| B3 | N/A。配置页加独立按钮与面板。既有规则动作和接口保持原合同。 |
| C1 | [跨原件比较](../../../../CP6.Core/Services/Plm/ConfigurationSubstitutionService.Sources.cs) 由原服务生成引用。类型化 UUID 按值比较，前端统一严格比较。 |
| C2 | [输入校验](../../../../CP6.Core/Services/Plm/ConfigurationSubstitutionValuesV1.cs) 沿原字段 Owner、版本、摘要和精确单位规范。 |
| C3 | `Wp0539_H5_exact_source_link_gap_then_native_approval_and_original_recovery` 用大小写 UUID 对照同原键。 |
| D1 | [迁移授权](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261208021500_ConfigurationSubstitutionsV1.cs) 按原表直授和原 schema USAGE 派生。 |
| D2 | 新表保存版本目录。业务意图及原回执使用既有 Main Owner 受保护日志，查询复用对象读门。 |
| D3 | `Wp0539_forward_preserves_owner_originals_and_derives_only_direct_grants` 核 PUBLIC、纯成员及无原 schema USAGE 直授为零，撤组后失权。R1 还核写事务登记函数只有 Owner 权限。 |
| D4 | 同迁移探针从历史迁移点前滚，逐份比较原 BOM 审批和 CFG 原文字节，随后用迁移前的原件发布目录并解析为 MATCH。 |
| E1 | [前端状态](../../../../cp6.web/src/stores/configurationSubstitution.ts) 保存原键、原正文和 `identityStamp`。换身份按本人记录清理。 |
| E2 | [视图用例](../../../../cp6.web/src/views/plm/ConfigurationSubstitutionView.spec.ts) 核 TECHNICAL_RETRY 同键同体、改稿换键和 UNKNOWN 查原键，确认关闭后释放编辑。 |
| E3 | 同视图用例核切页后的迟到回执丢弃，原文和原键可恢复。 |
| E4 | 文本输入、载入规则、从规则准备解析及审批说明更新共同走 `replaceDraft` 或显式开始新操作。未知态留原记录，已回滚态作废旧键。 |
| E5 | [视图错误翻译](../../../../cp6.web/src/views/plm/ConfigurationSubstitutionView.vue) 区分已确认回滚、未知提交和业务条件缺失。 |
| E6 | `matchesSubstitutionReceipt` 要求固定字段自有且非空。`配置替代规则原操作` Vitest 核两侧同缺、单侧缺、空字段和继承字段。 |
| F1 | [业务事务](../../../../CP6.Core/Services/Plm/ConfigurationSubstitutionService.cs) 复用 Main Owner 执行器，目录、日志、审计和最终权限共一事务。 |
| F2 | `Wp0539_confirmed_abort_retries_original_and_lost_commit_recovers_original` 注入真实 PostgreSQL 40001、40P01，另注入提交回包丢失，核原键恢复和关闭后拒绝迟到。 |
| F3 | `Wp0539_second_unproven_rule_rolls_back_publication_and_short_second_member_prevents_match` 核后续规则失败整版零写，第二供给成员数量不足时无 MATCH。 |
| G1 | [原 AC 和下游](AC.md) 对应任务定义直接依赖。 |
| G2 | [工程规则页](../../../../cp6.web/src/views/plm/ConfigurationRulesView.vue) 接入正常页面。[原生 HTTP 用例](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs) 经实际 Main API 写和回读。 |
| H1 | [目录切点探针](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs#L252) 核原目录。R1 的[同事务撤回](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs#L275)、[双连接迟到提交](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs#L312) 与 [Site、客户、材料、BOM、UOM 和单位绑定](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs#L349) 核同一切点。分组结果见交付报告。 |
| H2 | [Wp0539_H2_http_missing_children_cross_tenant_and_revoked_source_are_identical](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs#L492)，覆盖目录撤权、缺版本、缺选择、缺原键、跨租户及冲突／未知前的读门。[Wp0539_H2_commands_gate_unreadable_root_before_querying_the_original_key](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs#L533) 核原日志查询次数。预审版发生一次查询，修正将配置范围门前置。 |
| H3 | [Wp0539_H3_same_root_lock_once_and_reacquired_after_savepoint](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs#L468)，同根两个参加者实际 FOR UPDATE 只一次，保存点回滚后为两次。 |
| H4 | [Wp0539_native_alternatives_choice_tag_binding_and_exact_half_open_windows](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs#L103)，两个真实根同版标签交叉替换得到 412。 |
| H5 | [Wp0539_H5_exact_source_link_gap_then_native_approval_and_original_recovery](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs#L149)，先缺原批准，补链后同键获准，并从原键读取相同配置、源版本及回执。 |
| H6 | [完整套件和原工单](../../../../CP6.Tests/Erp/Wp0539ConfigurationSubstitutionPostgreSqlTests.cs#L65)及 H4 分别核方向、半开边界、多备选、完整组件和损耗。[A094 首项选择探针](../../../../CP6.Tests/Plm/ConfigurationSubstitutionTests.cs#L52)核互斥冲突与保留候选证据。实际库存转移和用量由原执行 Owner 验收。 |
| H7 | N/A。WP05-39 为 CODE 卡。 |

首轮 H1–H6 的配置替代分组 15 项通过。H2 的预审红态中，配置根不可见返回 404，但原日志被读取一次。修正后同一探针实测读取零次，并保持原 HTTP 同体测试通过。R1 的定向复验见 [DELIVERY 的 R1 小节](DELIVERY.md#r1-上游生效版本使用同一已提交切点)。[H2 红态 TRX](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/red-original-scope/tests.trx>) · [首轮绿态 TRX](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/final-cfg/tests.trx>)

## 回执绑定字段

| 比较项 | 缺字段处理 |
| --- | --- |
| 原操作 UUID、命令种类、准确配置 Owner／UUID／版本／摘要 | 意图和回执的必需成员缺失、空串和格式不符均拒绝，包括两侧都缺。 |
| 目录引用及解析目录引用 | 显式 null 只允许不依赖目录的解析。字段省略拒绝。两侧有值时按准确身份和版本比较。 |
| 已选择的规则 UUID | MATCH 要求有效非空 UUID。显式选择时核准确目录与规则原值。其余业务状态要求显式 null。 |
| 原键查询状态和原结果 | 当前原操作 UUID。COMMITTED 要完整匹配原结果；CLOSED 要明确空结果。 |
| 精确工艺用量与原件版本 | 量值、小数和版本保持字符串。回执匹配未使用浮点数。 |

## 原键读门对照

| 路径 | 读门 |
| --- | --- |
| GET 原键 | 当前 CFG query 后查原日志。核本人、完整原对象、目录历史和本次选择历史，以及需求、Site、客户、物料和单位的普通读门。 |
| 同键同体重放 | 与 GET 使用同一披露函数及结果。 |
| 同键异体 | 先完成与 GET 相同的披露授权，再比较原输入摘要和字节，核准后才返回 409。 |
| 关闭原键 | 当前 CFG query 和准确配置读门。已提交时返回原结果；未提交时在同一事务写关闭原件。 |
