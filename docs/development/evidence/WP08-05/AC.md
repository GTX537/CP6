# WP08-05 原验收与 R1 对照

[operations.json](../../assessments/20261011/catalogs/operations.json) 的 /targets/16 共 160 项。基础原件 94de90613be08775 和增补 89826583e0cd6992 的完整 SHA 见 [模块](../../../design-handbook/modules/MES-MAT-01.md)。按原 ID 和行定位。前轮比对原文，本轮核对 ID、SHA、行号、原断言及顺序。下列“部分”只覆盖读侧或共同不变量，原完整动作仍为 NOT_RUN。

以下测试位于 CP6.Tests/Mes，方法名前缀为 Wp0805_。

|代号|用例|观察点|
|---|---|---|
|A|duplicate_transition_reuses_original_isolates_conflict_and_no_planned_double_count|20 责任重发，同版异体隔离，引用和精度|
|B|real_wo_and_stock_keep_twenty_excluded_and_protected_in_both_modes|60 与 20 得净 40，原键和当前权限|
|C|transfer_replaces_only_fifty_and_unresolved_never_releases_protection|80 转入 50 保留 30，未决与限制缺证|
|D|actual_issue_consume_return_union_and_contradictory_receipt|库存领退耗、冲回、原操作与保护|
|E|gap_recovery_late_alias_and_cross_scope_ambiguity_never_seal|缺页、重复归属、域外交叠和恢复|
|F|final_denial_rolls_back_all_created_originals|第二条分配在最后撤销|
|G|revocation_and_missing_child_share_body_original_and_final_gate|跨租户、撤权、服务身份和 404 同体|
|H|same_key_concurrency_confirmed_abort_and_unknown_recover_original|双连接、40001、40P01、提交确认丢失|
|I|savepoint_and_second_connection_see_committed_captures_only_and_reacquire_locks|暂存不可见，保存点及同根取锁|
|J|forward_preserves_rows_and_only_direct_owner_roles_receive_privileges|前滚、原行、ACL、RLS|

## 必需修订

|[验收目录](../../../design-handbook/remediation/08-acceptance-catalog.json) 正反编号|本卡证据|保留|
|---|---|---|
|DR-MRP-MAT / PLAN-IF-001-POS|B、C、D，60−20 为 40，已抵供给全部排除，保留占用。50+30 只替换一次。|WP06-07 的新 MAKE 180 和自由量 50、170→180 全例，WP06-08 正式 Seal。|
|DR-MRP-MAT / PLAN-IF-001-NEG|A、B、C、E 拒重复、非精确换算、错误范围、缺证、交叠未证明和旧向量。|正式规划对两模式跨输入去重。|
|OPS-IF-009-POS / NEG|C、E 只验未决保护和不相交证明。|WP08-14 同 EXEC-BASIS-DOMAIN 的 CAS、无缝保护与旧终态。|
|OPS-IF-012-POS / NEG|本卡只读数量，无财务写入。|WP11-42 的 GL 完成与逆向竞争、旧回执及跨库拒绝均 NOT_RUN。|
|OPS-IF-044-POS / NEG|D 按真实 Stock operationId 和原摘要回读，另号投影 UNKNOWN，不重发、不增写库存。|WP08-06 原动作和完整修订夹具联验。|

## 目录逐项定位

基础 86 项中，承接和代表替换为本卡主验。领退耗、反冲和单写切换留 WP08-06，工序执行依据留 WP08-07，后继与更正留 WP08-14。增补 20 项的 M35–M37 和 54 个补充场景的原全链均未完成。SC08 取 D 的真实库存腿，SC09 取 A、D 的身份及原操作，SC21 取 A 的冻结引用，父更正只取 D 的已确认逆向区间。

|原编号或场景行|原行|本卡观察或剩余责任|
|---|---:|---|
|MAT-AC-001|519|A，同版重发两次，唯一收件和回执|
|MAT-AC-002|520|A，异量隔离不覆盖|
|MAT-AC-003|521|部分 F，最终撤权回滚，保留 WO 五域|
|MAT-AC-004|522|NOT_RUN，WP08-06|
|MAT-AC-005|523|NOT_RUN，WP08-06|
|MAT-AC-006|524|部分 F，同料双位置，保留分别消费|
|MAT-AC-007|525|NOT_RUN，WP08-06|
|MAT-AC-008|526|部分 B，预留与保护不重扣，保留分配 12 原例|
|MAT-AC-009|527|NOT_RUN，WP08-06|
|MAT-AC-010|528|NOT_RUN，WP08-06|
|MAT-AC-011|529|NOT_RUN，WP08-06|
|MAT-AC-012|530|NOT_RUN，WP08-06|
|MAT-AC-013|531|部分 D，库存 MOVE 20|
|MAT-AC-014|532|NOT_RUN，WP08-06|
|MAT-AC-015|533|NOT_RUN，WP08-06|
|MAT-AC-016|534|NOT_RUN，WP08-06|
|MAT-AC-017|535|部分 A/H，原结果恢复|
|MAT-AC-018|536|NOT_RUN，WP08-06|
|MAT-AC-019|537|NOT_RUN，WP08-06|
|MAT-AC-020|538|NOT_RUN，WP08-06|
|MAT-AC-021|539|部分 D，消费 12、线边 8|
|MAT-AC-022|540|部分 D，退 8、消费仍为 12|
|MAT-AC-023|541|NOT_RUN，WP08-06|
|MAT-AC-024|542|NOT_RUN，WP08-06|
|MAT-AC-025|543|部分 C/E，未知不填零|
|MAT-AC-026|544|NOT_RUN，WP08-06|
|MAT-AC-027|545|NOT_RUN，WP08-06|
|MAT-AC-028|546|NOT_RUN，WP08-06|
|MAT-AC-029|547|部分 G，原件保留与当前披露|
|MAT-AC-030|548|部分 F/G，终检回滚|
|MAT-AC-031|549|部分 D/H，原回执与恢复|
|MAT-AC-032|550|部分 H，未知按原键|
|MAT-AC-033|551|部分 A/B，异体拒绝|
|MAT-AC-034|552|NOT_RUN，WP08-06|
|MAT-AC-035|553|NOT_RUN，WP08-06|
|MAT-AC-036|554|部分 E，缺页与补齐|
|MAT-AC-037|555|部分 A，单份额单回执|
|MAT-AC-038|556|部分 A，异体隔离|
|MAT-AC-039|557|部分 A/B，冻结发生及摘要|
|MAT-AC-040|558|部分 A，精确换算与拒绝近似|
|MAT-AC-041|559|NOT_RUN，WP08-14|
|MAT-AC-042|560|部分 D，逆向后净耗|
|MAT-AC-043|561|部分 D，目录滞后禁封装|
|MAT-AC-044|562|NOT_RUN，WP08-14|
|MAT-AC-045|563|NOT_RUN，WP08-14|
|MAT-AC-046|564|部分 B/G，用途和环境|
|MAT-AC-047|565|部分 C，限制缺证|
|MAT-AC-048|566|部分 F/I，原事务及未提交证据|
|MAT-AC-049|567|部分 B，只读无物理写|
|MAT-AC-050|568|NOT_RUN，WP08-06|
|MAT-AC-051|569|NOT_RUN，WP08-06|
|MAT-AC-052|570|NOT_RUN，WP08-06|
|MAT-AC-053|571|NOT_RUN，WP08-06|
|MAT-AC-054|572|部分 B，专业后继阻旧向量|
|MAT-AC-055|573|C，50+30 保持 80|
|MAT-AC-056|574|部分 C，未决禁止关闭，保留 WO 关闭与待办原例|
|MAT-AC-057|575|部分 G/J，租户、同体及隔离|
|MAT-AC-058|576|部分 A，非指数 21,8 精确量|
|MAT-AC-059|577|NOT_RUN，WP08-06|
|MAT-AC-060|578|旧写者见 WRITERS.md，WP08-06 物理单写切换未跑|
|MAT-AC-061|579|部分 E，缺口禁正式使用|
|MAT-AC-062|580|部分 B/G，历史与当前分开|
|MAT-AC-063|581|部分 A，换算不得近似|
|MAT-AC-064|582|部分 B，向量识别后继|
|MAT-AC-065|8306|NOT_RUN，WP08-06|
|MAT-AC-066|8307|NOT_RUN，WP08-06|
|MAT-AC-067|8308|NOT_RUN，WP08-06|
|MAT-AC-068|8309|NOT_RUN，WP08-14|
|MAT-AC-069|8310|NOT_RUN，WP08-14|
|MAT-AC-070|8311|NOT_RUN，WP08-14|
|MAT-AC-071|8312|部分 F，两个位置分别指认|
|MAT-AC-072|8313|部分 A/E，绑定不符拒绝|
|MAT-AC-073|8314|NOT_RUN，WP08-06|
|MAT-AC-074|8315|NOT_RUN，WP08-14|
|MAT-AC-075|8316|NOT_RUN，WP08-14|
|MAT-AC-076|8317|NOT_RUN，WP08-14|
|MAT-AC-077|8318|部分 G，环境错配拒绝|
|MAT-AC-078|8319|部分 G，服务主体和环境核对|
|MAT-AC-079|8320|NOT_RUN，生产入站联验|
|MAT-AC-080|9894|NOT_RUN，WP08-14|
|MAT-AC-081|9970|NOT_RUN，WP08-14|
|MAT-AC-082|9971|NOT_RUN，WP08-14|
|MAT-AC-083|9972|NOT_RUN，WP08-14|
|MAT-AC-084|9973|NOT_RUN，WP08-14|
|MAT-AC-085|9974|NOT_RUN，WP08-14|
|MAT-AC-086|9975|NOT_RUN，WP08-14|
|MATS-AC-01|139|NOT_RUN，WP08-14|
|MATS-AC-02|140|NOT_RUN，WP08-14|
|MATS-AC-03|141|NOT_RUN，WP08-14|
|MATS-AC-04|142|NOT_RUN，WP08-14|
|MATS-AC-05|143|NOT_RUN，WP08-14|
|MATS-AC-06|144|NOT_RUN，WP08-14|
|MATS-AC-07|145|NOT_RUN，WP08-14|
|MATS-AC-08|146|NOT_RUN，WP08-14|
|MATS-AC-09|147|NOT_RUN，WP08-14|
|MATS-AC-10|148|NOT_RUN，WP08-14|
|MATS-AC-11|149|NOT_RUN，WP08-14|
|MATS-AC-12|150|NOT_RUN，WP08-14|
|MATS-AC-13|151|NOT_RUN，WP08-14|
|MATS-AC-14|152|NOT_RUN，WP08-14|
|MATS-AC-15|153|NOT_RUN，WP08-14|
|MATS-AC-16|154|NOT_RUN，WP08-14|
|MATS-AC-17|155|NOT_RUN，WP08-14|
|MATS-AC-18|156|NOT_RUN，WP08-14|
|MATS-AC-19|157|NOT_RUN，WP08-14|
|MATS-AC-20|158|NOT_RUN，WP08-14|
|19 SC08 从仓100到线边20再耗12退8|646|NOT_RUN，见上方场景边界|
|19.1 取得领料选择|818|NOT_RUN，见上方场景边界|
|19.2 建立原Issue动作|933|NOT_RUN，见上方场景边界|
|19.3 准备原Issue|1075|NOT_RUN，见上方场景边界|
|19.4 提交MOVE|1151|NOT_RUN，见上方场景边界|
|19.5 读取当前与消费依据|1212|NOT_RUN，见上方场景边界|
|19.5a 通过M26选择真实显式依据|1358|NOT_RUN，见上方场景边界|
|19.6 取得消费选择|1612|NOT_RUN，见上方场景边界|
|19.7 建立消费动作|1727|NOT_RUN，见上方场景边界|
|19.8 准备消费|1910|NOT_RUN，见上方场景边界|
|19.9 提交CONSUME|1986|NOT_RUN，见上方场景边界|
|19.10 获取唯一可退范围|2047|NOT_RUN，见上方场景边界|
|19.11 获取退料选择和质量依据|2151|NOT_RUN，见上方场景边界|
|19.12 建立退料动作|2274|NOT_RUN，见上方场景边界|
|19.13 准备退料|2425|NOT_RUN，见上方场景边界|
|19.14 提交RETURN|2501|NOT_RUN，见上方场景边界|
|19.15 原退料重试与新退料反例|2562|NOT_RUN，见上方场景边界|
|20 SC09 同料不同Occurrence 互斥与原回执恢复|2624|NOT_RUN，见上方场景边界|
|20.0 A的真实依据和选择前驱|2848|NOT_RUN，见上方场景边界|
|20.1 A selection与依据已读后创建|3209|NOT_RUN，见上方场景边界|
|20.2 A准备|3383|NOT_RUN，见上方场景边界|
|20.3 A提交|3459|NOT_RUN，见上方场景边界|
|20.4 A同范围反冲被阻|3520|NOT_RUN，见上方场景边界|
|该事件的既有权威目标绑定|3675|NOT_RUN，见上方场景边界|
|20.5 接收B真实累计基数|3746|NOT_RUN，见上方场景边界|
|20.6 读取B持久工作|3891|NOT_RUN，见上方场景边界|
|20.7 取得发送前locator|4059|NOT_RUN，见上方场景边界|
|20.8 查原Stock执行 不需要预知operationId|4119|NOT_RUN，见上方场景边界|
|20.8a 刷新原Action的允许恢复步骤|4202|NOT_RUN，见上方场景边界|
|20.9 补原B确认事实|4223|NOT_RUN，见上方场景边界|
|20.10 换MessageId重发原B事件|4284|NOT_RUN，见上方场景边界|
|21 SC21 RevB不能污染旧RevA|4434|NOT_RUN，见上方场景边界|
|该事件的既有权威目标绑定|4667|NOT_RUN，见上方场景边界|
|21.1 旧WO basis5|4738|NOT_RUN，见上方场景边界|
|21.2 读取旧WO已结算结果|4883|NOT_RUN，见上方场景边界|
|21.3 Master已RevB后旧WO basis6|5048|NOT_RUN，见上方场景边界|
|21.4 旧WO仍RevA已结算|5200|NOT_RUN，见上方场景边界|
|该事件的既有权威目标绑定|5368|NOT_RUN，见上方场景边界|
|21.5 新WO基于RevB独立basis6|5439|NOT_RUN，见上方场景边界|
|21.6 两条历史并存|5584|NOT_RUN，见上方场景边界|
|22 摘要域与更正请求补充|5743|NOT_RUN，见上方场景边界|
|23 三链内的完整Stock准备与原提交|5753|NOT_RUN，见上方场景边界|
|SC08/issue 内部原物理调用|5757|NOT_RUN，见上方场景边界|
|SC08/consume 内部原物理调用|6110|NOT_RUN，见上方场景边界|
|SC08/return 内部原物理调用|6480|NOT_RUN，见上方场景边界|
|SC09-B/bf 内部原物理调用|6847|NOT_RUN，见上方场景边界|
|SC21-old/C1 内部原物理调用|7180|NOT_RUN，见上方场景边界|
|SC21-old/C2 内部原物理调用|7513|NOT_RUN，见上方场景边界|
|SC21-new/C1 内部原物理调用|7846|NOT_RUN，见上方场景边界|
|BC1 读取已创建父Case及批准映射|8327|NOT_RUN，见上方场景边界|
|BC2 完整父计划|8556|NOT_RUN，见上方场景边界|
|BC3 仅提交原计划|8870|NOT_RUN，见上方场景边界|
|BC4 一腿成功 一腿未知|9197|NOT_RUN，见上方场景边界|
|BC5 重启只查原未知组件|9515|NOT_RUN，见上方场景边界|
