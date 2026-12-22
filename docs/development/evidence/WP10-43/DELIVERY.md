# WP10-43 遥测来源、迟到读数和版本化告警

DEV-4 在 `codex/wp10-43` 从已核本地 `origin/main` 的 `9ba10337757293a756b01412148d1b9ad606278b` 开工。仅交付 WMS-AUTO-01 遥测部分。未修改台账、原验收或历史证据。范围依据 [任务定义](../../task-definitions.json#L21017)、[WP10 计划](../../task-plans/WP10.md#wp10-43)、[设计手册](../../../design-handbook/modules/WMS-AUTO-01.md)及 [验收目录](../../assessments/20261011/catalogs/operations.json#L161200) 的 /targets/48。

## 已采用的入口和依赖

| 前置 | 本卡使用及界限 |
|---|---|
| S01-02、S01-05、S02-00 | 主控已核前置。Main 的原生 PostgreSQL 18 事务，保留 TenantId，专用 schema 以 tenant、environment、stream 关联，未切换现行租户存储。 |
| WP02-10 | `ScopeAuthorizationFenceV1.AcquireAsync` 先持有原生认证根和范围行锁，业务写入及 `MainOwnerOperationJournalV1.Store` 共用外层连接。每次恢复从无环境事务的公开入口新开事务，只调 ReadCommitted。 |
| WP02-12 | 主控核定 Platform #73 已采用至 4f115eba254436b9b651b90c4f297d3201bef664。Main 的 CP6.Core.csproj 第13–14行、CP6.WebApi.csproj 第12行和锁文件固定 Messaging、EntityFramework、AspNetCore 0.11.0。批次走已登记服务 HTTP，读数唯一键及原结果同事务充当收件凭据，未新增跨域消息、Kafka/Dapr 发送或通知。没有获得通知、放行或库存消费的授权。 |
| WP02-13、13b | 操作原件含 actor、合同、原输入及摘要、结果、对象、政策和审计。人类动作使用 AuditEvidenceV1.PermissionDecisionVersion，普通 HTTP 日志不决定是否提交。 |
| WP02-19、19b | 人类使用 TenantAdministrationHttpV1 当前会话。采集通过独立 TelemetryAdapters 登记复用现行服务认证、租户绑定和撤销复核。设备按 T_ClientDevice 与 cp6_authentication_v1.device_versions 原登记核租户、仓、启用状态及版本。客户端激活本身不授予上传权。 |

### 写者与披露

| 入口 | 结论 |
|---|---|
| IotService.cs:29–149、IotService.Authority.cs:24–74、IotMonitorController.cs:22–96 | 原资料、人工读数、随机模拟、历史和旧告警只读写既有 T_IotSensor、T_IotSensorReading。未改变旧 API 正文或行为。旧观察统一标为 LEGACY_ORIGIN_UNPROVEN，历史不套用当前单位。没有按 Creator、名称或手工输入推断真实来源。 |
| WcsService.cs:30、53、77、WcsService.Authority.cs:24–46、WcsTaskController.cs:21–79、WcsTaskView.vue:191–258 | 旧人工任务没有登记读数、确认告警或库存应用交集。原控制器和服务不变。WmsDeviceQuery.cs:5–15 仍报告设备数据源不可用。 |
| TelemetryIngestionController、TelemetryAuthorityV1、TelemetryOwnerV1.Ingestion | 只有独立服务登记产生可信主体与模式。封闭正文不接受租户和模式。以环境、租户、站点、模式、适配器、传感器确定不可变流，再以已登记会话和源事件去重。最多 1000 条，一项一结果。异义保留于批原件，不覆盖事实。 |
| TelemetryController、TelemetryOwnerV1、TelemetryStoreV1 | 复核启用菜单、动作定义及授予、字段、仓级范围、当前会话、租户及环境。读数与告警均要求 read 和 history，原操作另需 recover 和匹配的原主体。ack 与 close 分权。未配置或不具备证据时不产生新效果。新增动作只登记，不自动授予角色。 |
| IotMonitorView、TelemetryPanel、telemetry.ts | 登记设备、隔离模拟、未证旧流分别读取，切换或卸载使旧请求失效。30 秒刷新，失联保留旧快照并禁操作。确认和关闭只发送原操作标识、原因及对象强标签。 |

### 来源和决定

专业发行方负责不可变 streams 及递增 profiles 的登记、校准、设备会话、时钟允许偏差、单位和政策批准。业务角色不能发行。没有提供现场接入、配置或代审通道。服务登记默认关闭，开发 DEMO 只映射 SIMULATION。隔离库的两个合同都以标明模拟的设备、专业资料和服务身份驱动，REAL 用例只验证真实模式下的合同。测试替身不注册到生产。读数、判定、审计、去重、回执和事务均在 Main 实际服务及 PostgreSQL 执行。

读数为原文十进制串，精度上限 18,4，SHELF 只取 0 或 1。未批准的异单位读数只保留原值，校准缺失、缺测和时钟可疑均不证明正常。迟到越界保留业务时刻的政策和越界标记，不回写当前 episode。相同时刻只有同登记会话的序号可排序。历史以已提交末条读数确定上界，按采集时刻、读数标识倒序，半开时间区间，默认 200 条，最大 1000 条。新鲜度按采集、接收两时刻都未过期判定。

信号和处理分别保留，超严格外侧才触发。只用同政策下合格、新鲜的后继观察累计滞回区内的连续正常次数。策略切换不自动清旧 episode。确认只说明已看见。关闭只接受已解除且有解除读数的告警，没有误报裁定时不提供强制关闭。任何状态均不证明设备安全、QA 合格或实际库存变化。

## 原验收与剩余出口

登记原件 `65c512abcd614f27__WMS-AUTO-01_仓储设备任务与遥测_完整详设_R2_CANDIDATE.md` 摘要为 `65c512abcd614f27267119b199b33355bcbb7207e6ebf7515e7eb2a3d501023a`。已与派工和目录核对。R1 没有本模块新增强制修订。原件第 141、143、145 行对应以下 18 条，补充场景独立计数。

| 编号 | 验收内容与责任 |
|---|---|
| AC01 | 未执行。任务创建零效果归 WP10-42。 |
| AC02 | 未执行。MOVE 原位置、数量及源 StockReceipt 归 WP10-42 与原作业 Owner。 |
| AC03 | 未执行。COUNT 观察及 PICK 不伪造移动归 WP10-42。 |
| AC04 | 未执行。源取消与派发竞争归 WP10-42。 |
| AC05 | 未执行。原设备指令失联恢复归 WP10-42。 |
| AC06 | 未执行。完工观察去重及乱序归 WP10-42，读数去重由 AC09 单独验证。 |
| AC07 | 未执行。部分物理效果及取消确认归 WP10-42。 |
| AC08 | 原验核同版迟到、固定分页范围、当前投影和疑似未来点。独立复核发现启用换版后首次迟到漏记，R1 已补验原版有效、切换边界及中间版本覆盖，见文末。 |
| AC09 | 本卡核原批和源事件重复、异值、跨会话及并发。 |
| AC10 | 本卡核异单位、校准、有效零、缺测和科学计数法拒绝。 |
| AC11 | 本卡核示例 8、8.1、确认、连续清除和关闭。示例不能作为现实阈值。 |
| AC12 | 本卡核失联、原告警和政策改版追溯。 |
| AC13 | 本卡核切换历史、30 秒轮询迟返、失联和卸载。 |
| AC14 | 未执行。任务列表分页和任务未知页归 WP10-42。 |
| AC15 | 本卡核服务绑定、模拟与登记读数及告警隔离。任务根、应用回执及来源腿归 WP10-42。 |
| AC16 | 本卡核旧流不升格及迁移保留。旧任务完工含义归 WP10-42。 |
| AC17 | 本卡核服务与人类动作隔离、撤权和当前原件披露。撤派发权与业务任务创建归 WP10-42。 |
| AC18 | 本卡核批次逐项和原键恢复。未决设备指令保留归 WP10-42。 |
| 补充 104 | 未执行。源腿、事件命名域和实际执行身份归 WP10-42。 |
| 补充 147 | 未执行。正常链与失联后确证部分执行的异常链归 WP10-42 和源作业 Owner。 |

直接依赖本卡的 WP13-14 负责运营事实来源、量纲及完整 cut。WP14-04 采购、WP14-05 制造、WP14-06 财务、WP14-07 工程、WP14-08 撤权和迟到恢复、WP14-09 迁移演练分别保留其端到端验证。未关闭 WMS-AUTO-01。

## 回执匹配盘点

| 路径 | 对照字段和规则 | 缺字段处理 |
|---|---|---|
| 来源读数与原批 | 先核服务登记、环境、租户、模式和流归属。批操作核原主体、合同、流、原输入字节和摘要，逐事件核会话、事件及含绑定版的完整原正文。 | 未登记或不可披露统一隐藏，必填字段不全拒绝或逐项标错，明确缺测保留空值。 |
| 提交与原键读回 | 先核当前 read、history、recover 与仓级范围。原操作核主体、合同、对象、原正文摘要。新动作额外核当前动作权和唯一强标签，原件不因写权撤销而重写。 | 对象、子键或原操作不存在与不可读同为 404。已提交原件缺关键引用拒绝输出。 |
| 浏览器 | `telemetry.ts:101–116` 对照 operationId、stream、alarmId、triggerReading、action、mode、tag、reason、policyId、policyRevision、signal。结果还要符合 COMMITTED、期望 workflow、准确后继标签、合法 actor 和 UTC 时间。 | 双侧 Object.hasOwn、非空字符串和规范化 UUID，日期须有限，计数用十进制串。两侧同缺或任一侧缺失都保留原键。 |

`TelemetryPanel.vue` 中取消、另选告警、编辑原因和版本失效通过 `attempts.replace` 处理可替换草稿。切换身份丢弃旧身份记录。切换模式、卸载和刷新使旧响应失效，未决写在发出前同步保存 UNKNOWN、身份、原键、原文及强标签。确定回滚后同体同键，改稿换键。写前拒绝提示原因，真正异体冲突保留原键核对。未知、失联、一次未查到或回执不完整均不重发。

## 验收证据

仓外原件位于 `D:/CP6-test-artifacts/WP10-43/exec-20261220T210100Z/`。所有重步骤经独占守卫，Release /m:2，PG18 使用 55970–55981，按方法过滤、--no-build、--jobs 1，每组上限 900 秒。

| 原件 | 结果和场景 |
|---|---|
| build.log、cli.log、build-utc.log | 初始构建 9 项目及单独的 TenantStorage 第 10 项目，均无错误。初轮 314 与 1 项警告，夹具改动后仅编译测试项目，236 项警告，未见本卡路径编译警告。 |
| owner/logs/p001.test.log → owner-utc/results/p001.trx | 首次六项同因隔离设备 ActivatedAt 使用本地时刻被 PG 转换器拒绝。改为 UTC 后 6/6，零跳过。 |
| WP1043_Batch_source_identity_late_cut_and_mode | AC08–11、15、16、18。原批重查、同事件单事实、异义、会话变更、非法数字、0 与缺测、页界、双模式隔离和旧表、库存无写入。 |
| WP1043_Alarm_ack_quality_disconnect_clear_and_policy_history | AC08、10–12。严格边界、未来点、异单位、无校准、失联、确认、连续清除、强标签、关闭及历史政策。 |
| WP1043_Lost_commit_retry_final_authority_and_no_orphans | AC17–18。原生 40001、40P01，采集与确认各注入一次提交回包丢失。最终复核撤权整组回滚，撤写权后原结果可读，设备禁用保持历史。 |
| WP1043_Http_disclosure_original_and_absent_keys_are_indistinguishable | AC15、17。Main 实际 HTTP，关闭采集服务登记拒绝普通会话，确认及原键读取、跨租户、仓权清空、字段与动作撤销、错误 cut、未知键同体。 |
| WP1043_Cut_before_commit_and_savepoint_cannot_publish_staged_sources | AC08。双连接、保存点未释放/已释放、回滚及外层回滚。旧界不见另一连接后加的迟到点。 |
| WP1043_Concurrent_event_strong_tag_and_session_order | AC08–09、11、12、15。并发同事件、同刻序号、不可判序、跨对象同版本强标签、停用后归档。 |
| catalog/results/p001.trx、p002.trx | 两项目录门和 WP1043_Forward_preserves_legacy_observations_and_direct_acl 共 3/3，零跳过。前滚保留三份旧原件摘要，校验直接授权和退出组后的读权。 |
| legacy/results/p001.trx、p002.trx | 10/10，零跳过。权限登记、WMS 路由反射和动作互锁、旧 IoT 三项、旧迟到投影与人工读数 HTTP 循环。 |
| spec.log、spec-recovery.log | AC13 及恢复。首轮 4 项通过，1 项将另一传感器合法的确认按钮也判为失败。改按对象分别断言后仅补验失败项 1/1，过滤的 4 项复用首轮。 |
| types.log、types.start、types.end | vue-tsc --build 退出 0，无诊断。 |
| replay.mjs、replay.log、replay.png | Edge 无头隔离加载实际 TelemetryPanel，使用本地模拟服务和身份。查看历史、切模式、确认在途刷新后查回，只一次 POST，处理为 ACKNOWLEDGED 且信号仍 ACTIVE。独立 Vite 夹具扫描其他页面别名时跳过预打包，目标组件加载及全部交互断言通过。 |

本次 19 项 .NET、5 项组件断言用例、类型检查及一次隔离交互回放通过。端口复查见 ports.txt。没有重复同输入成功项。首次失败原件保留。浏览器回放验证组件交互，未连接实际设备、真实账号、外部服务、通知或真实数据库。专业服务的现场签发与网络端到端成功未测，服务未配置时的拒绝通过实际 Main HTTP 验证。无业务级计时侧信道统计结论。未跑夜间全量、远端 CI、发布、部署和真实迁移。分支交主控复核，本席不推送、不释放席位。

## R1 增量复验（AC08）

独立复核在 `05a0bd96370e934adc25f178aa514939a860837e` 静态判定失败。旧逻辑仅在最新版停用后接受旧版归档。已登记的 A 在版本 1 采集，版本 2 启用且 B 先入库时，首次到达的 A 被误判为 `BINDING_MISMATCH`。原件见 `D:/CP6-test-artifacts/WP10-43-VERIFY/business/business-review.md` 第 5–19 行。未将静态失败计为一次测试。

普通合并 `705990dd4e1cc7293bb3ee924bad729c8a5c0630` 的第二父提交为本地已核主线 `4c9eb50d6a2616e4a860961e8438a553866bc1fc`。按时间保留双方迁移，核对触发器、服务和动作登记。摄取仍先核当前来源、登记会话、适配器及设备版本，提交前保留终检。旧版须在采集时启用、在线且处于有效期内。若更高修订在当时已生效，旧版即使名义有效期重叠也不能使用。有效旧点标为迟到，沿用按采集时刻选策略、按源事件去重和固定分页上界的逻辑，不推进当前读数或实时告警。

仅新增 `WP1043_Enabled_revision_archives_first_late_reading_only_at_original_time`。隔离 SIMULATION 夹具按 A 采集、换版、B 先入、A 首到及重送的顺序调用实际 Owner。历史仅有 A、B。A 保留原会话、序号、采集时刻、原文 `7.0000`、单位 C、绑定和策略 1，接收时刻在两次数据库取时之间。重送返回同一读数标识。当前 B、版本 2 的活动告警、旧分页结果不变，REAL 列表为空。早于版本 1 起点、恰在版本 2 起点、版本 3 发布后仍用版本 1 报送版本 2 期间的读数均被拒绝。

本轮原件在 `D:/CP6-test-artifacts/WP10-43/r1-20261221T034848Z/`。一次离线 Release 构建 10 项目，314 条警告、0 错误，未见本卡改动路径警告。PG18 使用 55984–55991，按方法全名选取，发现、执行、通过各 1，失败和跳过均为 0。见 `build-input.txt`、`build.log`、`pg/summary.json`、`pg/results/p001.trx`、`ports.txt`。运行器记录的是修复提交前的合并头，两个源码文件的构建输入按 Git 对象核对。其余行为、页面和门禁按上节原件复用，未重跑或重复计数。未做身份接口探测、现场或真实设备验证，未改变其他验收出口及未覆盖项。
