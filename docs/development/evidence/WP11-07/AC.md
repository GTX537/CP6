# FIN-CREDIT-01 逐项验收边界

逐行取自 commercial-finance.json 的 /targets/12 和 R1 验收目录。以下为 WP11-07 与原场景的关联，探针字母对应同目录 DELIVERY 的实跑记录。104 个原场景和 6 个修订均未按原外部全链独立运行，目标级均为 NOT_RUN。没有将隔离覆盖或前置静态验收登记为目标 PASS。

| 原编号 | 场景 | 本卡适用性、实证和未覆盖范围 |
|---|---|---|
| AC-FIN-CREDIT-01-01-01 | 有效政策唯一 | 前置合同 · WP11-05 政策、可逆身份和模式用例，正式参数待 WP14-06 |
| AC-FIN-CREDIT-01-01-02 | 缺失模式必填 | 前置合同 · WP11-05 政策、可逆身份和模式用例，正式参数待 WP14-06 |
| AC-FIN-CREDIT-01-01-03 | null阻断 | 前置合同 · WP11-05 政策、可逆身份和模式用例，正式参数待 WP14-06 |
| AC-FIN-CREDIT-01-01-04 | null人工 | 前置合同 · WP11-05 政策、可逆身份和模式用例，正式参数待 WP14-06 |
| AC-FIN-CREDIT-01-01-05 | null显式无限 | 前置合同 · WP11-05 政策、可逆身份和模式用例，正式参数待 WP14-06 |
| AC-FIN-CREDIT-01-01-06 | zero零额度 | 前置合同 · WP11-05 政策、可逆身份和模式用例，正式参数待 WP14-06 |
| AC-FIN-CREDIT-01-01-07 | zero显式无限 | 前置合同 · WP11-05 政策、可逆身份和模式用例，正式参数待 WP14-06 |
| AC-FIN-CREDIT-01-01-08 | BP当前使用 | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-01-01-09 | BP冻结竞争 | 适用 · 最终重读 BP、政策、订单、切点，专项变更竞争未逐例执行，留 WP14-08 |
| AC-FIN-CREDIT-01-01-10 | AR同cut分页 | 前置合同 · WP11-06 与 AR Owner 原 Cut、吸收守恒及缺证拒绝，实际来源待 WP14-06 |
| AC-FIN-CREDIT-01-01-11 | 收款防双扣 | 前置合同 · WP11-06 与 AR Owner 原 Cut、吸收守恒及缺证拒绝，实际来源待 WP14-06 |
| AC-FIN-CREDIT-01-01-12 | 贷项防双扣 | 前置合同 · WP11-06 与 AR Owner 原 Cut、吸收守恒及缺证拒绝，实际来源待 WP14-06 |
| AC-FIN-CREDIT-01-01-13 | FX缺失 | 前置合同 · WP11-06 与 AR Owner 原 Cut、吸收守恒及缺证拒绝，实际来源待 WP14-06 |
| AC-FIN-CREDIT-01-01-14 | 过时来源 | 前置合同 · WP11-06 与 AR Owner 原 Cut、吸收守恒及缺证拒绝，实际来源待 WP14-06 |
| AC-FIN-CREDIT-01-01-15 | H09隔离 | 外部 · ATP 仅观察，物理发运、部分数量和完整 ATP 原件未联验，留 WP04-16、WP14-08 |
| AC-FIN-CREDIT-01-01-16 | QTN来源 | 外部 · 仅消费已核证的 Sales 交期，QTN 或直接新来源由 WP04-16、WP14-06 联验 |
| AC-FIN-CREDIT-01-01-17 | 订单金额 | 前置合同 · WP11-06 C05 观察与唯一后继，本卡复用同一读门 |
| AC-FIN-CREDIT-01-01-18 | 字段遮罩 | 前置合同 · WP11-06 C05 观察与唯一后继，本卡复用同一读门 |
| AC-FIN-CREDIT-01-01-19 | decimal | 适用 · 探针 H，封闭字段、精确金额与非规范值 |
| AC-FIN-CREDIT-01-01-20 | 旧服务边界 | 前置合同 · WP11-05 政策、可逆身份和模式用例，正式参数待 WP14-06 |
| AC-FIN-CREDIT-01-02-01 | check-only | 前置合同 · WP11-06 C05 观察与唯一后继，本卡复用同一读门 |
| AC-FIN-CREDIT-01-02-02 | reserve-pass | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-01-02-03 | race-A | 适用 · 探针 R，双连接竞争与胜方重放，未限定调度先后 |
| AC-FIN-CREDIT-01-02-04 | race-B | 适用 · 探针 R，双连接竞争与胜方重放，未限定调度先后 |
| AC-FIN-CREDIT-01-02-05 | unknown | 适用 · 未知敞口不签预留，未知提交按原键恢复，跨域联验留 WP14-08 |
| AC-FIN-CREDIT-01-02-06 | 超限 | 适用 · 复用 C05 精确额度判断，额度不足时拒绝，正式额度留 WP14-06 |
| AC-FIN-CREDIT-01-02-07 | 重放同体 | 适用 · 探针 R，双连接竞争与胜方重放，未限定调度先后 |
| AC-FIN-CREDIT-01-02-08 | 重放异体 | 适用 · 探针 R，双连接竞争与胜方重放，未限定调度先后 |
| AC-FIN-CREDIT-01-02-09 | 政策变化 | 适用 · 最终重读 BP、政策、订单、切点，专项变更竞争未逐例执行，留 WP14-08 |
| AC-FIN-CREDIT-01-02-10 | AR变化 | 适用 · 最终重读 BP、政策、订单、切点，专项变更竞争未逐例执行，留 WP14-08 |
| AC-FIN-CREDIT-01-02-11 | 订单变化 | 适用 · 探针 S，错误交期与有符号减值，正式取消留 WP04-16 |
| AC-FIN-CREDIT-01-02-12 | 过期 | 适用 · 状态机保留不可变后继，完整生命周期联验留 WP04-16 |
| AC-FIN-CREDIT-01-02-13 | 后继 | 适用 · A 核旧份额扣除、不同快照引用、原键回放和替换状态，完整生命周期联验留 WP04-16 |
| AC-FIN-CREDIT-01-02-14 | 释放重放 | 适用 · 探针 R，双连接竞争与胜方重放，未限定调度先后 |
| AC-FIN-CREDIT-01-02-15 | 仅final消费 | 适用 · 路由反射和写集静态核对，无公开消费或供给写入 |
| AC-FIN-CREDIT-01-02-16 | 消费后释放 | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-01-02-17 | reservation转order | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-01-02-18 | order转AR | 适用 · 探针 I，D13、身份映射、错 Owner 外围回滚与 AR 转移，正式集成留 WP11-27 |
| AC-FIN-CREDIT-01-02-19 | 未知提交 | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-01-02-20 | 安全视图 | 适用 · 探针 H，派工要求缺键及撤权均为 404 同体，未按旧 403 或部分披露判通过 |
| AC-FIN-CREDIT-01-03-01 | 请求不可变 | 适用 · 探针 X，已提交依据、独立审批及撤销先赢，实际授权留 WP14-06 |
| AC-FIN-CREDIT-01-03-02 | 批准边界 | 适用 · 探针 X，已提交依据、独立审批及撤销先赢，实际授权留 WP14-06 |
| AC-FIN-CREDIT-01-03-03 | 拒绝 | 适用 · 已实现特批资格检查，未单独执行这一原例，实际权限与竞争留 WP14-06、WP14-08 |
| AC-FIN-CREDIT-01-03-04 | 撤销先赢 | 适用 · 探针 X，已提交依据、独立审批及撤销先赢，实际授权留 WP14-06 |
| AC-FIN-CREDIT-01-03-05 | 动作先赢 | 适用 · 已实现特批资格检查，未单独执行这一原例，实际权限与竞争留 WP14-06、WP14-08 |
| AC-FIN-CREDIT-01-03-06 | 到期 | 适用 · 已实现特批资格检查，未单独执行这一原例，实际权限与竞争留 WP14-06、WP14-08 |
| AC-FIN-CREDIT-01-03-07 | useLimit | 适用 · 已实现特批资格检查，未单独执行这一原例，实际权限与竞争留 WP14-06、WP14-08 |
| AC-FIN-CREDIT-01-03-08 | 错误订单 | 适用 · 已实现特批资格检查，未单独执行这一原例，实际权限与竞争留 WP14-06、WP14-08 |
| AC-FIN-CREDIT-01-03-09 | 错误动作 | 适用 · 已实现特批资格检查，未单独执行这一原例，实际权限与竞争留 WP14-06、WP14-08 |
| AC-FIN-CREDIT-01-03-10 | 超金额 | 适用 · 已实现特批资格检查，未单独执行这一原例，实际权限与竞争留 WP14-06、WP14-08 |
| AC-FIN-CREDIT-01-03-11 | 政策换版 | 适用 · 最终重读 BP、政策、订单、切点，专项变更竞争未逐例执行，留 WP14-08 |
| AC-FIN-CREDIT-01-03-12 | 批准人撤权 | 适用 · 已实现特批资格检查，未单独执行这一原例，实际权限与竞争留 WP14-06、WP14-08 |
| AC-FIN-CREDIT-01-03-13 | 证据缺失 | 适用 · 探针 X，已提交依据、独立审批及撤销先赢，实际授权留 WP14-06 |
| AC-FIN-CREDIT-01-03-14 | 未知不可豁免 | 适用 · 未知敞口不签预留，未知提交按原键恢复，跨域联验留 WP14-08 |
| AC-FIN-CREDIT-01-03-15 | 最终权限 | 适用 · 授权终核与最小披露，真实多域角色未逐一验证，留 WP14-08 |
| AC-FIN-CREDIT-01-03-16 | 决定遮罩 | 适用 · 授权终核与最小披露，真实多域角色未逐一验证，留 WP14-08 |
| AC-FIN-CREDIT-01-03-17 | 命令重放 | 适用 · 探针 X，已提交依据、独立审批及撤销先赢，实际授权留 WP14-06 |
| AC-FIN-CREDIT-01-03-18 | 决定竞争 | 适用 · 已实现特批资格检查，未单独执行这一原例，实际权限与竞争留 WP14-06、WP14-08 |
| AC-FIN-CREDIT-01-03-19 | 不改额度 | 适用 · 探针 X，已提交依据、独立审批及撤销先赢，实际授权留 WP14-06 |
| AC-FIN-CREDIT-01-03-20 | 审计 | 适用 · 探针 X，已提交依据、独立审批及撤销先赢，实际授权留 WP14-06 |
| AC-FIN-CREDIT-01-04-01 | H07报价来源 | 外部 · 仅消费已核证的 Sales 交期，QTN 或直接新来源由 WP04-16、WP14-06 联验 |
| AC-FIN-CREDIT-01-04-02 | H07直接来源 | 外部 · 仅消费已核证的 Sales 交期，QTN 或直接新来源由 WP04-16、WP14-06 联验 |
| AC-FIN-CREDIT-01-04-03 | BP双用途 | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-01-04-04 | 冻结终门 | 适用 · 最终重读 BP、政策、订单、切点，专项变更竞争未逐例执行，留 WP14-08 |
| AC-FIN-CREDIT-01-04-05 | 同Uow证明 | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-01-04-06 | 假HTTP原子 | 适用 · 探针 I，D13、身份映射、错 Owner 外围回滚与 AR 转移，正式集成留 WP11-27 |
| AC-FIN-CREDIT-01-04-07 | 锁序 | 适用 · A、L、D、I 在目录前检查实际锁和 15 类事件，J 核同根及保存点。BP 两路见 DELIVERY 的 X39 表，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-01-04-08 | 最终重核 | 适用 · D 验逐交期双证目标、币种和同额对调，S 验错误交期与整单取消，正式取消留 WP04-16 |
| AC-FIN-CREDIT-01-04-09 | 原子回滚 | 适用 · 探针 I，D13、身份映射、错 Owner 外围回滚与 AR 转移，正式集成留 WP11-27 |
| AC-FIN-CREDIT-01-04-10 | outbox | 适用 · 探针 I，D13、身份映射、错 Owner 外围回滚与 AR 转移，正式集成留 WP11-27 |
| AC-FIN-CREDIT-01-04-11 | 前端前驱 | 适用 · 组件及浏览器恢复核 C05、逐项分片、标签和 C07/C12 当前资格，C13 历史单列。真实角色全链留 WP14-08 |
| AC-FIN-CREDIT-01-04-12 | 写权撤销 | 适用 · 授权终核与最小披露，真实多域角色未逐一验证，留 WP14-08 |
| AC-FIN-CREDIT-01-04-13 | 读权撤销 | 适用 · 探针 H，派工要求缺键及撤权均为 404 同体，未按旧 403 或部分披露判通过 |
| AC-FIN-CREDIT-01-04-14 | H09 FOUND | 外部 · ATP 仅观察，物理发运、部分数量和完整 ATP 原件未联验，留 WP04-16、WP14-08 |
| AC-FIN-CREDIT-01-04-15 | H09 UNPROVEN | 外部 · ATP 仅观察，物理发运、部分数量和完整 ATP 原件未联验，留 WP04-16、WP14-08 |
| AC-FIN-CREDIT-01-04-16 | ATP非信用 | 外部 · ATP 仅观察，物理发运、部分数量和完整 ATP 原件未联验，留 WP04-16、WP14-08 |
| AC-FIN-CREDIT-01-04-17 | SHIP门 | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-01-04-18 | 取消释放 | 适用 · 探针 S，错误交期与有符号减值，正式取消留 WP04-16 |
| AC-FIN-CREDIT-01-04-19 | 切换fence | 适用 · 探针 R，双连接竞争与胜方重放，未限定调度先后 |
| AC-FIN-CREDIT-01-04-20 | 无供给副作用 | 适用 · 路由反射和写集静态核对，无公开消费或供给写入 |
| AC-FIN-CREDIT-R1-01 | receipt-aggregate absorption | 前置合同 · WP11-06 与 AR Owner 原 Cut、吸收守恒及缺证拒绝，实际来源待 WP14-06 |
| AC-FIN-CREDIT-R1-02 | credit-aggregate absorption | 前置合同 · WP11-06 与 AR Owner 原 Cut、吸收守恒及缺证拒绝，实际来源待 WP14-06 |
| AC-FIN-CREDIT-R1-03 | correction successor | 前置合同 · WP11-06 与 AR Owner 原 Cut、吸收守恒及缺证拒绝，实际来源待 WP14-06 |
| AC-FIN-CREDIT-R1-04 | reservation disjoint formula | 适用 · A、L、J，原份额重传不重计，替换前后 32，扣除后 24 可追溯，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-R1-05 | confirm to ship | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-R1-06 | partial ship | 适用 · P2 实测两交期中仅部分发运、第二项数量超精度整笔失败。原例 10/25 及物理发运留 WP04-16、WP14-08 |
| AC-FIN-CREDIT-R1-07 | order increase | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-R1-08 | cancel after confirm | 适用 · 探针 S，错误交期与有符号减值，正式取消留 WP04-16 |
| AC-FIN-CREDIT-R1-09 | later-action race | 适用 · 最终重读 BP、政策、订单、切点，专项变更竞争未逐例执行，留 WP14-08 |
| AC-FIN-CREDIT-R1-10 | C05 loss recovery | 前置合同 · WP11-06 C05 观察与唯一后继，本卡复用同一读门 |
| AC-FIN-CREDIT-R1-11 | C05 key conflict | 前置合同 · WP11-06 C05 观察与唯一后继，本卡复用同一读门 |
| AC-FIN-CREDIT-R1-12 | C05 successor | 前置合同 · WP11-06 C05 观察与唯一后继，本卡复用同一读门 |
| AC-FIN-CREDIT-R1-13 | C05 disclosure revoke | 适用 · 探针 H，派工要求缺键及撤权均为 404 同体，未按旧 403 或部分披露判通过 |
| AC-FIN-CREDIT-R1-14 | unknown-field schema | 适用 · 探针 H，封闭字段、精确金额与非规范值 |
| AC-FIN-CREDIT-R1-15 | money schema negatives | 适用 · 探针 H，封闭字段、精确金额与非规范值 |
| AC-FIN-CREDIT-R1-16 | local revision schema | 前置合同 · WP11-05 政策、可逆身份和模式用例，正式参数待 WP14-06 |
| AC-FIN-CREDIT-R1-17 | Owner semantic version | 前置合同 · WP11-05 政策、可逆身份和模式用例，正式参数待 WP14-06 |
| AC-FIN-CREDIT-R1-18 | BP I02 lossless | 适用 · 探针 L、J，原键、当前 BP、额度转移与真实事务，正式 Sales 留 WP04-16 |
| AC-FIN-CREDIT-R1-19 | ATP subject binding | 外部 · ATP 仅观察，物理发运、部分数量和完整 ATP 原件未联验，留 WP04-16、WP14-08 |
| AC-FIN-CREDIT-R1-20 | cutover activate | 适用 · 探针 G，切换、干净回退和有新效果后的拒绝，实际排空联演留 WP14-09 |
| AC-FIN-CREDIT-R1-21 | old writer after cut | 适用 · 探针 R，双连接竞争与胜方重放，未限定调度先后 |
| AC-FIN-CREDIT-R1-22 | cutover rollback allowed | 适用 · 探针 G，切换、干净回退和有新效果后的拒绝，实际排空联演留 WP14-09 |
| AC-FIN-CREDIT-R1-23 | cutover rollback forbidden | 适用 · 探针 G，切换、干净回退和有新效果后的拒绝，实际排空联演留 WP14-09 |
| AC-FIN-CREDIT-R1-24 | old lost response | 外部 · 兼容旧信用查询无写结果，旧业务命令仍由原 Owner 恢复，实际墓碑联验留 WP14-09 |

## 必需修订

| 原编号 | 关联与未覆盖 |
|---|---|
| DR-OPS-IF-001::OPS-IF-001-POS | 适用 · I 消费可逆绑定。200 字符 alias 的前置用例 WP11-05，生产身份未验。 |
| DR-OPS-IF-001::OPS-IF-001-NEG | 适用 · I 核查原 type、用途与摘要，跨模式和重复绑定沿用 WP11-05，未重演全部向量。 |
| DR-OPS-IF-042::OPS-IF-042-POS | 非本卡写集 · MAT 封闭操作保留原责任，本卡未运行 MAT。 |
| DR-OPS-IF-042::OPS-IF-042-NEG | 非本卡写集 · MAT 的 HTTP 400 修订未运行，H 验证信用入口自身的 400 和字段路径。 |
| DR-OPS-IF-002::OPS-IF-002-POS | 适用 · H 验证 38 个 9 和 30 位整数加 8 位小数的准确往返。 |
| DR-OPS-IF-002::OPS-IF-002-NEG | 适用 · H 拒绝 39 位、指数、负零和非规范尾零。 |
