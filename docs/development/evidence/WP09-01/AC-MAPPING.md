# WP09-01 原验收与接续责任

基线归档是 Markdown 原件，正文附连续步骤的结构化请求与响应。原件 SHA-256 为 `2772989f6f6382c7a7c20d43aceaf92c96e19646c9d606df59df0c892fb2b3ee`。下表的原请求按行定位。表中“已验”仅覆盖该断言的业务结果，原表中其他系统的接口名、域和固定号不因同义实现而取得通过。

五条直接边的台账状态为 WP09-02 PLANNED、WP14-04 PLANNED、WP14-05 PLANNED、WP14-08 PLANNED、WP14-09 PLANNED。未出现正式依赖边的工作明确标为建议新补充卡，待总控决定。所有引用的定向用例、联验组和原件见 [交付报告](DELIVERY.md)。

## 原 AC（116 条）

| 原 AC · 原件行 | 原验收 | 本次范围与证据 | 未完成出口 |
| --- | --- | --- | --- |
| AC-QAP-001 · 45130 | 空库无Policy但有合法Site/Item/技术读取能力；Q01/Q05读取；返回可选原件和Catalog1，无需先造PolicyId，Policy表不写 | 已验 · 目录。无策略查当前目录与候选、保持零业务行 | 本断言已核。 |
| AC-QAP-002 · 45131 | QAP.DRAFT作者有SiteA无SiteB权；Q04带SiteB；403且无Draft/Command成功/Policy族 | 部分 · 读权。已有原件、零范围、派生字段的两侧；原 SiteB 写请求仍需复演 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-003 · 45132 | DraftHead1、用户仍expected1，另一编辑提交2；Q06旧CAS；409附current，保1/2原文，不覆写2 | 部分 · 评审。旧 expected 拒绝并保留精确旧内容；原 409 的 current 表示仍需对接 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-004 · 45133 | 同Actor/Endpoint/requestKey首次创建已提交；同payload重放；同receipt/resource且replayed=true，族/草稿行数不增 | 部分 · 版本。同键同体原回执；原 Q04 的 replayed 呈现仍需对接 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-005 · 45134 | 同key已建nameA；换nameB同key；409 SAME_KEY_DIFFERENT_PAYLOAD，原command/result不覆盖 | 已验 · 版本。同键异体、原件保留 | 本断言已核。 |
| AC-QAP-006 · 45135 | 草稿缺PlanRef但modeREQUIRED；Q04可保存、Q07返回具体PLAN_MISSING；Q08不进IN_REVIEW | 已验 · 评审。缺 Plan 的策略可建稿，已保存版本的预检返回 PLAN_MISSING，送审保持原 DRAFT | 本断言已核。 |
| AC-QAP-007 · 45136 | 同一草稿同时PlanRef和GroundRef非空；Q06；400/422互斥失败，旧快照/Head保持 | 部分 · 规则。计划和依据互斥校验；原 Q06 两引用的 HTTP 请求待复演 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-008 · 45137 | 已送审packet绑定draft1，随后受权退回产生draft2；拿packet1批准2；409 SUBJECT_MISMATCH，不能套旧签名 | 已验 · 评审。原评审包不能批准退回后的新稿 | 本断言已核。 |
| AC-QAP-009 · 45138 | 作者也是请求审批人，即使有两个角色；Q22；403职责隔离，Approval不产生 | 已验 · 版本。作者与独立批准者分离 | 本断言已核。 |
| AC-QAP-010 · 45139 | 独立审批人Q46权限读有效但提交前撤销；T-REVIEW同决定点重核；拒绝，不靠旧options权继续签 | 部分 · 并发。外层最终授权栅栏；原 Q46 批准权在提交前撤回仍需专例 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-011 · 45140 | A10验证Catalog2，另规则激活至3且相交；Q23；重查全候选后409 RULE_OVERLAP，无半启用 | 部分 · 竞争。全目录重算；CAS 过期与相交均拒绝。原 Q23 的可披露冲突见证仍需复演 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-012 · 45141 | 两个并行规则在Site/stage/item/baseline/supplier/time/量带完全相交；同时Q23；只有一个ACTIVE，另得到具体witness | 部分 · 竞争。并行两规则单一批准结果；原接口所需冲突见证表示待补 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-013 · 45142 | 规则A时间到10:00，B从10:00；最终核半开时间；10:00只B匹配，不制造双候选 | 部分 · 范围。采用半开时间交集及选择。原交界时刻的双策略场景待复演 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-014 · 45143 | 量带单位不同且转换不可证明；Q23冲突检查；保守无法证明互斥，不以字符串单位不同当不冲突 | 部分 · 范围。未知单位换算不能排除相交；原两单位 Q23 待复演 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-015 · 45144 | 政策后继完成评审要替旧Active；T-ACTIVATE；旧Control停用、新Active与Catalog递增同commit，断电不会双Active | 已验 · 版本。同一提交停旧启新、同目录和答丢恢复 | 本断言已核。 |
| AC-QAP-016 · 45145 | withdrawn版本重放新的RESUME意图；Q09；410/422终态，恢复需真实新版本，原Use保留 | 部分 · 版本。终态受控且冻结内容保持。原撤回后 RESUME 协议待复演 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-017 · 45146 | Catalog某不可见但可能匹配规则无法排除；Q26；UNKNOWN/INCOMPLETE_RULE_SET，不把受限规则从集合剔除后选可见规则 | 已验 · 质检。隐藏可能匹配规则，不能选可见者 | 本断言已核。 |
| AC-QAP-018 · 45147 | 两有效匹配规则且hint指A；Q28；modeUNKNOWN/CONFLICT，hint不给A优先级 | 已验 · 质检。两规则与不同 hint 均为 CONFLICT | 本断言已核。 |
| AC-QAP-019 · 45148 | 没有适用规则；B03请求；原GR返回UNKNOWN与null三Ref，不得NONE | 部分 · 质检。无匹配时返回 UNKNOWN／NO_RULE。原采购 B03 由下游复演 | WP09-02、WP14-04。采购来源、准确允许范围与真实物理效果。 |
| AC-QAP-020 · 45149 | 同GR规范请求同Catalog/sourcecut重放；Q28；相同Resolution/Family，不能因无requestKey生成无限新任务族 | 未跑该跨域原场景 | WP09-02、WP14-04。采购原 GR、估价前置与实际收货／任务创建。 |
| AC-QAP-021 · 45150 | GR请求receiptQuantity100但Q59实际叶40；Q28；UNKNOWN/SOURCE_QUANTITY_MISMATCH，不签覆盖100的PolicyRef | 未跑该跨域原场景 | WP09-02、WP14-04。采购原 GR、估价前置与实际收货／任务创建。 |
| AC-QAP-022 · 45151 | GR.at被客户端改成过期前时点但原source事实发生在期外；Q28；拒绝/UNKNOWN，不能伪造早发生 | 未跑该跨域原场景 | WP09-02、WP14-04。采购原 GR、估价前置与实际收货／任务创建。 |
| AC-QAP-023 · 45152 | 缺商业估价策略当前权威；Q28；UNKNOWN而非自行选择requiresValuationBeforePhysical=false；Stock新收不放行 | 未跑该跨域原场景 | WP09-02、WP14-04。采购原 GR、估价前置与实际收货／任务创建。 |
| AC-QAP-024 · 45153 | A15为REQUIRED且真实Task创建接口不可用；物理收货如已按原协议完成；库存仍PENDING、GR Accepted不能凭空增长、QAP不签Task CREATED | 未跑该跨域原场景 | WP09-02、WP14-04。采购原 GR、估价前置与实际收货／任务创建。 |
| AC-QAP-025 · 45154 | Q30准确BaselineB1，系统另有B2最新；Q31绑定B1；保存B1/memberrefs与双摘要，不自动替换B2 | 部分 · 冻结。准确 Frozen、原生规格成员和摘要；原 Q31 完整包装仍待制造联验 | WP09-02、WP14-05。实际技术／用途／总体及制造族的采用。 |
| AC-QAP-026 · 45155 | Baseline完整清单含R1/R2，输入只映射R1且无R2不适用依据；Q31；422不完整，不能通过policy.rule删除R2 | 部分 · 冻结、版本。固定成员与独立要求并集；未覆盖要求阻止送审。原双成员 R1/R2 待联验 | WP09-02、WP14-05。实际技术／用途／总体及制造族的采用。 |
| AC-QAP-027 · 45156 | 字段technicalRef=null但SourceContext技术UNKNOWN；Q28；UNKNOWN，不能把null解释NOT_APPLICABLE | 部分 · 规则。无基线且无权威 NA 时无法取得资格；原 GR 仍待联验 | WP09-02、WP14-04。采购来源、准确允许范围与真实物理效果。 |
| AC-QAP-028 · 45157 | 合法技术NA原件存在但Quality阶段另有必检规则；Q26；仍REQUIRED，技术NA不推出检验NONE | 部分 · 版本、质检。仅 SIMULATED MASTER。真实 MES 仍保留强制标签任务要求 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04。真实签发与当前头；采购实际 source 的采用。 |
| AC-QAP-029 · 45158 | 技术内容Frozen但REL用途资格未知；REAL新用FinalGuard；UNKNOWN/PURPOSE_UNPROVEN，不把Frozen或历史功能100当用途允许 | 部分 · 冻结、用途。实际有用途引用时核 REL 原预留；独立专业编制不消费许可。原 REAL FinalGuard 待联验 | WP09-02、WP14-05。实际技术／用途／总体及制造族的采用。 |
| AC-QAP-030 · 45159 | 技术后继同名不同digest冒同Baseline版；Q30适配；CONFLICT并保持原snapshot，不改Policy原技术引用 | 部分 · 冻结。同 ID／版使用异摘要无法代入。原 Q30 CONFLICT 包待复演 | WP09-02、WP14-05。实际技术／用途／总体及制造族的采用。 |
| AC-QAP-031 · 45160 | 同Policy包含A/B两个Site，但专业批准只A；Q23；422 SITE_AUTHORITY_MISSING，不能用多Site数组扩权 | 部分 · 并发。第二绑定失败整笔回滚；原多 Site 专业批准待复演 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-032 · 45161 | Scope IQC却sourceKind OUTPUT；Q04/Q07；显式不兼容，不能凭stage字符串全局替换成立 | 部分 · 规则。IQC/IPQC/FQC/TRIAL 的阶段与源种类成对验证 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-033 · 45162 | 真实IPQC Operation和FQC Output相同Item/baseline；解析各自stage；只对应规则匹配，不混用物理Domain | 部分 · 范围。不同阶段、工序及实体域分别评估；现场 FQC/IPQC 联验待执行 | WP09-02、WP14-05。实际技术／用途／总体及制造族的采用。 |
| AC-QAP-034 · 45163 | Trial用途同Item/Baseline有量产FQC规则；D04解析；TRIAL_INSPECTION使用自身Policy/Family或UNKNOWN，不借量产资格 | 部分 · 范围。试制目的、阶段单独匹配；实际试制族归下游 | WP09-02、WP14-05。实际技术／用途／总体及制造族的采用。 |
| AC-QAP-035 · 45164 | Q61 Alias1已有Output100，Alias2合法追加C40；采用映射；原Context/Plan历史不改，当前AliasHead2、TaskOwner复用规范族 | 未跑该跨域原场景 | WP09-02、WP14-05。制造 Source/Alias 连续头、等价证明和规范任务族。 |
| AC-QAP-036 · 45165 | Alias3先到、Alias2未到；Q61当前读；UNKNOWN/GAP，不把D60拼进不存在完整链 | 未跑该跨域原场景 | WP09-02、WP14-05。制造 Source/Alias 连续头、等价证明和规范任务族。 |
| AC-QAP-037 · 45166 | 另一真实Output同lotCode、同数量；Alias适配；无有权物理等价证明不得合并Domain/Task，保独立Source | 未跑该跨域原场景 | WP09-02、WP14-05。制造 Source/Alias 连续头、等价证明和规范任务族。 |
| AC-QAP-038 · 45167 | B01完整逐项NOT_APPLICABLE；Q28；NONE、准确Ground kind与Family，不伪实测PASS | 部分 · 依据。NONE 逐项核原件，目录可激活。采购 Family 与无实测返回待接入 | WP09-02、WP14-04。采购来源、准确允许范围与真实物理效果。 |
| AC-QAP-039 · 45168 | B02完整适用项WAIVED且独立批准；Q28；EXEMPT与有效Ground，Stock只有最终Guard成功才EXPLICIT_SKIP | 部分 · 依据。EXEMPT 独立批准并激活；Stock 新用最终门待接入 | WP09-02、WP14-04。采购来源、准确允许范围与真实物理效果。 |
| AC-QAP-040 · 45169 | 要求mandatory=true且waivable=false；GroundApprove尝试EXEMPT；422 MANDATORY_NOT_WAIVABLE，不因角色高覆盖 | 已验 · 规则。技术 NA 物料必检且不可豁免；逐项检查拒绝 | 本断言已核。 |
| AC-QAP-041 · 45170 | Ground已批subjecthashA，用户改reason或scope为B；Policy引用新稿；不能沿用批准A，最终资格阻断 | 部分 · 依据。固定已批准版本与输入摘要。原 scope 修改不得沿用批准的端到端待复演 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-042 · 45171 | 专业依据“本月最多100件”却提交nonConsumptive=true；完整依据核验；UNSUPPORTED_BUDGET，不能把额度伪装无额度窗口 | 已验 · 依据。不支持累计额度，报告 UNSUPPORTED_BUDGET，未创设余额 | 本断言已核。 |
| AC-QAP-043 · 45172 | EXACT_DOMAINS豁免属于LotL100，另一LotL200同item；Q26；不匹配，不能靠qty100通用 | 部分 · 范围。准确 Domain 与授权区间包含判定。原 Lot 双场景待复演 | WP09-02、WP14-04。采购来源、准确允许范围与真实物理效果。 |
| AC-QAP-044 · 45173 | Validity.to=null且无NoEndAuthority；Q19/Q23；422；null不默认永久许可 | 部分 · 规则。当前版本要求有限有效期；永久许可的独立有权来源未交付 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-045 · 45174 | Ground许可到10:00，当前10:00且Job尚未跑；F01；到期阻断，不依赖后台置state | 部分 · 范围。当前时钟与提交最终检查。原 Stock F01 到期竞态待执行 | WP09-02、WP14-04。采购来源、准确允许范围与真实物理效果。 |
| AC-QAP-046 · 45175 | C01preview已ELIGIBLE，C02撤销先拿锁commit；C03 F01；GROUND_REVOKED，无Stock新Root/Movement/QAP Use | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-08。原 Stock 的 F01/F02 同事务效果、控制变化与原业务键恢复。 |
| AC-QAP-047 · 45176 | C04物理先持完整共同锁；F02及原Stock同commit，再撤销；Use保原receipt/当时Control，影响通知有准确范围，历史不删 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-08。原 Stock 的 F01/F02 同事务效果、控制变化与原业务键恢复。 |
| AC-QAP-048 · 45177 | C05成功后网络断、Ground后来撤销；C06查原Use；仍COMMITTED同receipt，不能重过新门再执行或改成失败 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-08。原 Stock 的 F01/F02 同事务效果、控制变化与原业务键恢复。 |
| AC-QAP-049 · 45178 | 源ENG撤销已提交但消息未到QAP；同库源锁+权威当前read；F01拒新用，证明不靠QAP缓存绿灯 | 部分 · 竞争。模拟签发方撤销在新资格决定点可见；实际 ENG 与物理事务待采用 | WP09-02、WP14-04、WP14-08。原 Stock 的 F01/F02 同事务效果、控制变化与原业务键恢复。 |
| AC-QAP-050 · 45179 | 登记仅REST读取无源writer共同hook；F01 REAL；OWNER_PROTOCOL_NOT_READY，在effects前拒，不能声称即时撤销已支持 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-08。原 Stock 的 F01/F02 同事务效果、控制变化与原业务键恢复。 |
| AC-QAP-051 · 45180 | 相同UseKey不同quantity/businessDigest；F01/F02；409，原Use不覆盖，也不第二次消费源预算 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-08。原 Stock 的 F01/F02 同事务效果、控制变化与原业务键恢复。 |
| AC-QAP-052 · 45181 | consumer receipt还未知，调用RecordUse填空或临时ID；拒绝，PolicyUse不能COMMITTED且缺原结果 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-08。原 Stock 的 F01/F02 同事务效果、控制变化与原业务键恢复。 |
| AC-QAP-053 · 45182 | F01已允许但同Uow后Stock最终Source失败；事务回滚；Guard/Use/Stock新事实均无提交，不留预消费 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-08。原 Stock 的 F01/F02 同事务效果、控制变化与原业务键恢复。 |
| AC-QAP-054 · 45183 | Stock原Canonical已成功，同新HTTP key来恢复；先查原Canonical与Use；返回原结果，不允许新policyRef重置效果身份 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-08。原 Stock 的 F01/F02 同事务效果、控制变化与原业务键恢复。 |
| AC-QAP-055 · 45184 | table bands1–9和11–100漏10，Scope含10；Plan freeze/Policy activate；422覆盖缺口，不能上线后临时兜底全检 | 已验 · 抽样。批准表的完整覆盖；缺一档不能采用 | 本断言已核。 |
| AC-QAP-056 · 45185 | table行n10但minimumPopulation5；Q15；422样本大于最小总体，不偷偷把n缩成5 | 已验 · 抽样。样本数不得超过档位最小总体 | 本断言已核。 |
| AC-QAP-057 · 45186 | N100 EA，完整成员100，A16取10；复算seed/ranks；恰10不同真成员，同输入重跑同集合，无measured/decision真值 | 已验 · 抽样。百件真实测试成员取十，不依赖分页／输入顺序，没有实测结论 | 本断言已核。 |
| AC-QAP-058 · 45187 | 成员第一页20但total100，缺后页/完整proof；Q48；UNKNOWN/INCOMPLETE_POPULATION，不能从第一页抽10宣称覆盖100 | 已验 · 抽样。缺完整成员不得抽取 | 本断言已核。 |
| AC-QAP-059 · 45188 | 同memberId重复或两个单位覆盖同range；实例化；409真实成员冲突，N不按数组长度双计 | 部分 · 抽样。重复 ID 和不完整范围拒绝；原 HTTP 409 表示尚待复演 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-060 · 45189 | EA范围0到1.5；Q48；422 UNIT_NOT_EXACT，离散总体不能半件 | 已验 · 抽样。离散总体拒绝非整数坐标 | 本断言已核。 |
| AC-QAP-061 · 45190 | 已获准精确箱→件比10，3箱对应30EA；实例化；仅原有权转换精确30；缺转换不能按单位名称猜 | 部分 · 单位。采用原生 UOM 精确换算；原箱件实例及真实源证明待复演 | WP09-02、WP14-05。实际技术／用途／总体及制造族的采用。 |
| AC-QAP-062 · 45191 | 连续测点方案MEASUREMENT_POINTS；计划实例；inferableRanges=[]，点测合格不能由POL自动签整段合格 | 已验 · 抽样。仅保留测点模板，未推断人口覆盖或合格 | 本断言已核。 |
| AC-QAP-063 · 45192 | FULL_COUNT总体30；实例化；检查任务计划涵盖30真实成员，实际只完成20时剩10仍由TaskOwner未决，POL不签PASS | 部分 · 质检、抽样。全检列真实成员，保持待检。原完成 20/30 对应任务事实由检验任务 Owner 续办 | WP09-02、WP14-05。实际技术／用途／总体及制造族的采用。 |
| AC-QAP-064 · 45193 | Q04固定完整Output100、C40/D60有完整Alias3；TaskContext；可提供同100计划与规范族，但D60范围不因C40样本被自动判合格 | 未跑该跨域原场景 | WP09-02、WP14-05。真实 Output 更正、成员与任务决定的复用证明。 |
| AC-QAP-065 · 45194 | 只有首批Output40真实存在，未来60尚未发生；实例化；总体只能40，不能预先捏成员凑100 | 部分 · 抽样。仅对已发生且经证实的人口操作；实际 OUTPUT 当期交接待执行 | WP09-02、WP14-05。真实 Output 更正、成员与任务决定的复用证明。 |
| AC-QAP-066 · 45195 | Output纠正删[40,50)，D03；新总体90为[0,40)∪[50,100)，旧实例100不改，抽样不能取删除成员 | 部分 · 抽样。可抽有洞的修正人口、原坐标保留；真实输出订正待接入 | WP09-02、WP14-05。真实 Output 更正、成员与任务决定的复用证明。 |
| AC-QAP-067 · 45196 | 旧样本恰含被删除单位；TaskOwner未给复用证明；新PlanInstance不将旧Decision自动搬过，保REASSESS_REQUIRED | 未跑该跨域原场景 | WP09-02、WP14-05。真实 Output 更正、成员与任务决定的复用证明。 |
| AC-QAP-068 · 45197 | 标准要求未实现随机/分层算法，但输入硬选CANONICAL_HASH_ORDER；Q15；UNSUPPORTED_PLAN，不把软件确定性当统计证明 | 部分 · 规则。只接受经专业原件明确同意的算法和参数；不降级未知算法 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-069 · 45198 | 计划版1已冻结，直接更新同版测量限值/抽样表；Q12；409 IMMUTABLE_VERSION，需新草稿/新批准版 | 已验 · 版本。冻结同版不准改正文，可创建后继并独立审批 | 本断言已核。 |
| AC-QAP-070 · 45199 | 旧Task Family未结，新Plan/Policy后继；Q47；列priorFamily关系和待重评，不能新policyVersion清旧Pending | 未跑该跨域原场景 | WP09-02、WP14-08。待重评族、专业处置与通知终结的不同责任。 |
| AC-QAP-071 · 45200 | F03 Owner接受责任但remainingFamily非空且newUsePermission=null；Case可通知结清，F01新skip仍阻，专业检验不被冒完成 | 未跑该跨域原场景 | WP09-02、WP14-08。待重评族、专业处置与通知终结的不同责任。 |
| AC-QAP-072 · 45201 | Impact result payloadRef不等原Notice；Q50/Q41；CONFLICT，不使用generic APPLIED推成处置完成 | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-08。专业结果 Ingress、Outbox、租约与跨域恢复。 |
| AC-QAP-073 · 45202 | 同专业result业务键换messageId同digest；Ingress；DUPLICATE原Canonical，Processing未成时继续原slot，不假已应用 | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-08。专业结果 Ingress、Outbox、租约与跨域恢复。 |
| AC-QAP-074 · 45203 | 旧worker epoch1超时新worker2接管；epoch1返回Owner成功；CAS防旧覆盖，真实成功原件可留并由现worker准确采纳 | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-08。专业结果 Ingress、Outbox、租约与跨域恢复。 |
| AC-QAP-075 · 45204 | QAP重启时本地Outbox待发、缺内存wake；启动及30秒扫描；同payload原key续办，无第二业务族 | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-08。专业结果 Ingress、Outbox、租约与跨域恢复。 |
| AC-QAP-076 · 45205 | ReleaseR1必需A/B两Target；E05 A真采用，E06 B仅收到；A四轴有据，B onlyReceived，不能R1全部READY/APPLIED | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05。发布分母、目标四轴和准确 Applied；WP14-05 只承接制造集成。 |
| AC-QAP-077 · 45206 | A目标定义POLICY_ACTIVATED而仅有Plan预览；Q37；422无真实Activation，不以READY制造Applied | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05。发布分母、目标四轴和准确 Applied；WP14-05 只承接制造集成。 |
| AC-QAP-078 · 45207 | A activation真实先到但接受证据未取得；记录真实Applied观察conformityUNKNOWN，接受轴仍NOT_OBSERVED，不伪造流程历史 | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05。发布分母、目标四轴和准确 Applied；WP14-05 只承接制造集成。 |
| AC-QAP-079 · 45208 | TargetScopeVersion2新增POL2，旧1已AppliedPOL1；当前read；不得复制旧ACK，remaining包含新义务直到有据差分采用 | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05。发布分母、目标四轴和准确 Applied；WP14-05 只承接制造集成。 |
| AC-QAP-080 · 45209 | 收到seq3缺seq2；E07；持久GAP/保护，不移动当前AppliedHead，补2续原槽 | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05。发布分母、目标四轴和准确 Applied；WP14-05 只承接制造集成。 |
| AC-QAP-081 · 45210 | TargetA已Applied，后Release被撤回；保原Applied/相符性，当前NewAdoption阻；不撤回未被撤销的UseAuthorization | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05。发布分母、目标四轴和准确 Applied；WP14-05 只承接制造集成。 |
| AC-QAP-082 · 45211 | 用户只有SiteA，在search筛选仅A；UI不能把这个页面结果当发布完整分母；B义务不得被删除 | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05。发布分母、目标四轴和准确 Applied；WP14-05 只承接制造集成。 |
| AC-QAP-083 · 45212 | 两个Target各axisRevision1；Outbox生成；唯一键含aggregateId/axis，二者各保一条不碰撞 | 未跑该跨域原场景 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05。发布分母、目标四轴和准确 Applied；WP14-05 只承接制造集成。 |
| AC-QAP-084 · 45213 | 旧Template Active/Required=true缺技术/审批；G01/G02；UNPROVEN和新Draft，老Task/Stock身份保持，不回填签名 | 未跑该跨域原场景 | WP14-09。旧导入身份、writer epoch、切换原键及禁止回退。 |
| AC-QAP-085 · 45214 | 新政策完整但旧GoodsReceipt默认PASS路径仍可写；G03 CutoverPrepare；BLOCKED，WriterEpoch不切，不能称迁移完成 | 未跑该跨域原场景 | WP14-09。旧导入身份、writer epoch、切换原键及禁止回退。 |
| AC-QAP-086 · 45215 | 完整旧writer关闭/登记证明齐，Cutover expectedEpoch1；激活后epoch2；旧worker1所有新效果拒，新writer唯一，不需重放历史Stock | 未跑该跨域原场景 | WP14-09。旧导入身份、writer epoch、切换原键及禁止回退。 |
| AC-QAP-087 · 45216 | 切换成功答丢；GET cutover和Q54；返回ACTIVE epoch2原receipt，不再递增3 | 未跑该跨域原场景 | WP14-09。旧导入身份、writer epoch、切换原键及禁止回退。 |
| AC-QAP-088 · 45217 | 想回退epoch2以恢复旧默认PASS；服务端不提供降epoch操作；需新受控方案且不能恢复危险默认 | 未跑该跨域原场景 | WP14-09。旧导入身份、writer epoch、切换原键及禁止回退。 |
| AC-QAP-089 · 45218 | DEMO序号1使用生产同名Policy/Target/source；G04；在生产Canonical/Control/Gap写前403，无生产head变化 | 部分 · 质检。登记按环境与 DEMO/REAL 隔离；生产 Canonical/Gap 情形留给切换联验 | WP14-08、WP14-09。原接口的跨环境恢复／受控切换。 |
| AC-QAP-090 · 45219 | 一个租户/环境Ref命中另环境同ID；read/resolve/finalguard；404/403，不能跨域借专业批准 | 部分 · 读权、评审。对象读取受租户、环境和当前权约束；跨域最终门由下游实施 | WP14-08、WP14-09。原接口的跨环境恢复／受控切换。 |
| AC-QAP-091 · 45220 | API重复JSON key或额外hiddenSkip字段；400，不能取最后一项导致验证执行不一致 | 已验 · 读权。新策略入口的重复或额外字段为 400；历史未登记 DTO 从基线重放 | 本断言已核。 |
| AC-QAP-092 · 45221 | 永久command已提交但短transportInbox清理；重放原业务键；仍回原结果，不再执行专业/物理动作 | 部分 · 版本。原命令独立持久，提交后答丢原键查询；短 Inbox 清理组合待恢复联验 | WP14-08、WP14-09。原接口的跨环境恢复／受控切换。 |
| AC-QAP-093 · 45222 | 证据摘要正确但Owner未授权注册；Q57/解析；拒权威采用，hash不是签名 | 部分 · 版本。移除 MASTER 读者后仅有证据摘要无法选用；正式签发缺口见治理出口 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04。真实签发与当前头；采购实际 source 的采用。 |
| AC-QAP-094 · 45223 | 有审计读但无商业价权；Policy UI和导出；不输出估价金额，仅显示requiresValuation门，不借worker转授价格读权 | 部分 · 页面。质量页面只含规格／策略／采用事实，采购估价与导出联验归下游 | WP09-02、WP14-04。采购来源、准确允许范围与真实物理效果。 |
| AC-QAP-095 · 45224 | 专业动作成功但用户当前失去写权仍保有历史读；Q54重放查原结果；可读历史，不重执行，也不因失权删已成功事实 | 已验 · 版本、读权。重放原读服务重新授权，单独撤写、仍可披露的原键可读 | 本断言已核。 |
| AC-QAP-096 · 45225 | OwnerRead NOT_OBSERVED/UNAVAILABLE；C07；不能推导no-effect，保原身份查询恢复，不自动换键 | 部分 · 恢复。技术重试与提交未知分开，未观察到的结果保留原键。跨 Owner 续办留给恢复联验 | WP14-08、WP14-09。原接口的跨环境恢复／受控切换。 |
| AC-QAP-097 · 45228 | 原Stock Canonical/Leaf和Scope已由GR/IN取得；F01合并锁计划；顺序10→20→Source30–34→Family36→QAP40→41→Stock50，执行trace无Scope<E<QAP<Scope循环 | 未跑该跨域原场景 | WP09-02、WP14-08。原 Effect 锁序、专业目录／族当前 cut、原键与外层物理决定。 |
| AC-QAP-098 · 45229 | OUTPUT更正只持Scope/E/Output源门而需通知Stock；先提交释放，再原StockCanonical续办；不得在QAP/Family后追加Stock10 | 未跑该跨域原场景 | WP09-02、WP14-08。原 Effect 锁序、专业目录／族当前 cut、原键与外层物理决定。 |
| AC-QAP-099 · 45230 | H01旧目录5且Clear，H02专业ADD_OBLIGATION先提交目录6/head4；H03 F01；锁内看到OPEN且新skip不提交，即使通知尚未送达 | 未跑该跨域原场景 | WP09-02、WP14-08。原 Effect 锁序、专业目录／族当前 cut、原键与外层物理决定。 |
| AC-QAP-100 · 45231 | C04/F01先持36/40、C05同Uow提交cut5；专业改变等待后head4；旧Use仍真实COMMITTED，生成后续影响而不改历史 | 未跑该跨域原场景 | WP09-02、WP14-08。原 Effect 锁序、专业目录／族当前 cut、原键与外层物理决定。 |
| AC-QAP-101 · 45232 | 新Task/复检在目录已有一个Clear族后创建另一族；两写者同FamilyDirectoryKey36/QAP40；FinalGuard必须读到完整新增成员，不能仅查输入FamilyRef | 未跑该跨域原场景 | WP09-02、WP14-08。原 Effect 锁序、专业目录／族当前 cut、原键与外层物理决定。 |
| AC-QAP-102 · 45233 | 旧Disposition绑定head3，专业更正至head4/撤回；F01给旧证据；STALE_FAMILY_PROOF或OPEN阻断，current:true不存在授予路径 | 未跑该跨域原场景 | WP09-02、WP14-08。原 Effect 锁序、专业目录／族当前 cut、原键与外层物理决定。 |
| AC-QAP-103 · 45234 | H02专业Hook提交答丢；H05 Q67查原requestKey；回同目录6/head4/receipt不重复义务，NOT_OBSERVED不能推未执行 | 未跑该跨域原场景 | WP09-02、WP14-08。原 Effect 锁序、专业目录／族当前 cut、原键与外层物理决定。 |
| AC-QAP-104 · 45235 | REQUIRED已解析但Task还没创建；N14F；族已OPEN REQUIRED_INSPECTION，随后新EXEMPT不能因Task空表跳过原义务 | 未跑该跨域原场景 | WP09-02、WP14-08。原 Effect 锁序、专业目录／族当前 cut、原键与外层物理决定。 |
| AC-QAP-105 · 45236 | 合法MASTER NA物品且R-LABEL强制不可豁免；N01→N14；无baseline/manifest字段但完整read/binding/plan/review/active/GR REQUIRED均可达 | 部分 · 版本、质检。模拟已签整项 NA 时无假 Baseline；真正采购 N01–N14 仍待源端与 GR 采用 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04。真实签发与当前头；采购实际 source 的采用。 |
| AC-QAP-106 · 45237 | NA证明不可读取或当前被撤销；N15/16；UNKNOWN/null grants，不创建占位Baseline、不默认NONE | 部分 · 竞争。不可读或撤销的 NA 不给新资格；采购 UNKNOWN/null 返回仍待联验 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04。真实签发与当前头；采购实际 source 的采用。 |
| AC-QAP-107 · 45238 | 已获准NA策略后独立Quality要求新增R2且head变更；F01与QualityRequirement writer共享34/40；拒旧不完整计划资格并要求后继，不拿旧NA空工程清单忽略新要求 | 部分 · 规格。独立要求当前头与固定绑定校验；原 F01、专业 writer 的共同锁待接入 | WP09-02、WP14-05。实际技术／用途／总体及制造族的采用。 |
| AC-QAP-108 · 45239 | 用户把NA快照的R-LABEL适用手改false但无有权NA适用证据；Q31；不建立遗漏mandatory的Binding，原主数据技术NA仍保留 | 部分 · 版本。作者不能省略独立必检项；原 Q31 明示 false 的 HTTP 请求待复演 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-109 · 45240 | 真实100域专业仅批[0,40)，另一请求[60,100)同量40；Ground/Policy/Resolve；准确集合不含则拒，不合成一个新40域或偷换amount band | 部分 · 范围。按准确物理域区间包含判定；来源／最终物理范围仍待下游复演 | WP09-02、WP14-04。采购来源、准确允许范围与真实物理效果。 |
| AC-QAP-110 · 45241 | D局部[0,10)对应canonical[40,50)，Resolution只[0,40)；I03；COORDINATE_NOT_AUTHORIZED，无部分裁切/误映射C | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-05。真实分段映射、修正坐标、ConsumerCommitProof 与 Stock。 |
| AC-QAP-111 · 45242 | 真实获准人口P100、量带恰100，D本次局部60；FinalGuard重算P100并允许canonical[40,100)子段，不用60换策略也不把D从0解释成canonical0 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-05。真实分段映射、修正坐标、ConsumerCommitProof 与 Stock。 |
| AC-QAP-112 · 45243 | 纠正P90=[0,40)∪[50,100)；I05/I06；D局部0..10命中删除洞拒，局部10..60准确映射50..100可继续，旧坐标不压缩 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-05。真实分段映射、修正坐标、ConsumerCommitProof 与 Stock。 |
| AC-QAP-113 · 45244 | Q65 read head3之后映射控制先变head4；F01仍expected3且无有权保留映射合同；409/UNKNOWN重读，不拿source保留量证明代替映射版本校验 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-05。真实分段映射、修正坐标、ConsumerCommitProof 与 Stock。 |
| AC-QAP-114 · 45245 | Guard核D10..60→50..100，但ConsumerCommitProof给D0..50或另一part；F02；同Uow回滚，无UseCOMMITTED和新物理提交，不按quantity50相等放行 | 未跑该跨域原场景 | WP09-02、WP14-04、WP14-05。真实分段映射、修正坐标、ConsumerCommitProof 与 Stock。 |
| AC-QAP-115 · 45246 | B01a/B02a Q16缺审批参数；返回DRAFT/control0/catalog10及null content/approval；Q17/Q46真实read后Q19才批准1/11，作者不得自批 | 部分 · 依据。Ground CREATE 只产草稿，独立批准才推进 Control 与 Catalog；原固定目录数值未照抄 | 建议新补充卡（Main 质量 Owner 原合同联验）。逐原请求、权限时间窗和规定响应的专项复演。 |
| AC-QAP-116 · 45247 | Q19已经成功；重放原Q16保持历史DRAFT，新key携旧Q19 expected0/10；EXPECTED_MISMATCH，不能把create结果改批准或重复加Control | 已验 · 依据。已批后 CREATE 重放仍 DRAFT；新键旧期望被拒 | 本断言已核。 |

## 必需连续步骤（97 条）

下列每条已核原请求、响应和原始行号。目录内原件保留完整 JSON。本次 PostgreSQL／MES 用例没有按归档原顺序重放所有 97 个请求，未执行的端到端链条继续由对应 Owner 承接。

| 步骤 · 原件行 | 原步骤 | 本次对应段与剩余出口 |
| --- | --- | --- |
| A01 · 706 | 空白页面取得环境、Site和能力 | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A02 · 760 | 首建不依赖现有Work的准确可选前驱 | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A03 · 1291 | 独立批准权读取 | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A04 · 1359 | 准确技术绑定而不改ENG | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A05 · 1578 | 建立完整计数计划草稿 | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A06 · 1771 | 计划SUBMIT | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A07 · 1894 | 计划APPROVE | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A08 · 2029 | 计划FREEZE | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A09 · 2248 | 建立REQUIRED策略 | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A10 · 2509 | 预检返回准确Catalog和内容 | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A11 · 2556 | 送审后准确读取不可变包 | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A12 · 2875 | 独立签批 | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A13 · 3170 | 最终启用与Catalog3 | 目录、送审、批准、冻结及启用的定向覆盖；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| A14 · 3466 | 真实源/采购字段前驱读取 | WP09-02、WP14-04。原采购 source、抽样及 Task 采用。 |
| A15 · 3699 | 原采购resolve字段完全保留 | WP09-02、WP14-04。原采购 source、抽样及 Task 采用。 |
| A16 · 3766 | 固定100总体并给计划样本10 | WP09-02、WP14-04。原采购 source、抽样及 Task 采用。 |
| A17 · 3947 | 实际Task消费者读取策略上下文 | WP09-02、WP14-04。原采购 source、抽样及 Task 采用。 |
| B01a · 4263 | NONE独立依据草稿 | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B01a-read · 4541 | 实际Q17草稿前驱与独立批准权读取 | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B01b · 4751 | NONE独立审批与策略采用前置 | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B01c · 5051 | NONE真实激活状态读取 | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B01d · 5305 | NONE原采购成功返回 | WP09-02、WP14-04。按原 GR 响应核采购联验。 |
| B02a · 5377 | EXEMPT独立依据草稿 | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B02a-read · 5665 | 实际Q17草稿前驱与独立批准权读取 | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B02b · 5880 | EXEMPT独立审批与策略采用前置 | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B02c · 6190 | EXEMPT真实激活状态读取 | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B02d · 6444 | EXEMPT原采购成功返回 | WP09-02、WP14-04。按原 GR 响应核采购联验。 |
| B03 · 6516 | 准确不放行分支 NO_RULE | WP09-02、WP14-04。按原 GR 响应核采购联验。 |
| B04 · 6575 | 准确不放行分支 CONFLICT | WP09-02、WP14-04。按原 GR 响应核采购联验。 |
| B05 · 6634 | 准确不放行分支 EXPIRED | WP09-02、WP14-04。按原 GR 响应核采购联验。 |
| B06 · 6693 | 准确不放行分支 UNSUPPORTED_BUDGET | WP09-02、WP14-04。按原 GR 响应核采购联验。 |
| C00 · 6754 | 最终执行前实际映射与族当前头读取 | WP09-02、WP14-04、WP14-08。物理最终门、撤销、并发及原键。 |
| C01 · 6970 | 豁免preview后仍需最终门 | WP09-02、WP14-04、WP14-08。物理最终门、撤销、并发及原键。 |
| C02 · 7055 | 撤销先提交 | WP09-02、WP14-04、WP14-08。物理最终门、撤销、并发及原键。 |
| C03 · 7364 | Stock最终事务阻旧preview | WP09-02、WP14-04、WP14-08。物理最终门、撤销、并发及原键。 |
| C04 · 7446 | 相反分支物理先持锁 | WP09-02、WP14-04、WP14-08。物理最终门、撤销、并发及原键。 |
| C05 · 7571 | 原消费者真实结果同Uow登记使用 | WP09-02、WP14-04、WP14-08。物理最终门、撤销、并发及原键。 |
| C06 · 7750 | 提交后响应丢失与后来的撤销 | WP09-02、WP14-04、WP14-08。物理最终门、撤销、并发及原键。 |
| C07 · 7940 | 查询暂不可用不是未执行 | WP09-02、WP14-04、WP14-08。物理最终门、撤销、并发及原键。 |
| D01 · 7987 | 制造完整100总体解析 | WP09-02、WP14-05。制造的实际总体、别名和任务采用。 |
| D01C · 8064 | 有权别名读取后继 C | WP09-02、WP14-05。制造的实际总体、别名和任务采用。 |
| D01D · 8177 | 有权别名读取后继 D | WP09-02、WP14-05。制造的实际总体、别名和任务采用。 |
| D02 · 8326 | C40与D60准确原坐标关系 | WP09-02、WP14-05。制造的实际总体、别名和任务采用。 |
| D03 · 8640 | 纠正后的90有洞新总体 | WP09-02、WP14-05。制造的实际总体、别名和任务采用。 |
| D04 · 8833 | TRIAL不复用正式FQC | WP09-02、WP14-05。制造的实际总体、别名和任务采用。 |
| D05 · 9147 | 过程检验20件全检的独立真实总体 | WP09-02、WP14-05。制造的实际总体、别名和任务采用。 |
| D06 · 9224 | 全检计划不是全检完成 | WP09-02、WP14-05。制造的实际总体、别名和任务采用。 |
| E01 · 9396 | 两目标独立完整读取 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05 接收其制造侧采用证据。 |
| E02 · 9549 | A目标独立轴 Q34 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05 接收其制造侧采用证据。 |
| E03 · 9723 | A目标独立轴 Q35 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05 接收其制造侧采用证据。 |
| E04 · 9909 | A目标独立轴 Q36 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05 接收其制造侧采用证据。 |
| E05 · 10101 | A目标独立轴 Q37 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05 接收其制造侧采用证据。 |
| E06 · 10298 | B仅收到，原发布不能全完成 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05 接收其制造侧采用证据。 |
| E07 · 10438 | 同轴重复、缺前驱与补洞 | 建议新补充卡（Main 质量发布目标四轴与专业影响事实）；WP14-05 接收其制造侧采用证据。 |
| F01 · 10572 | 策略后继保旧待定，不另造已清Family | WP09-02、WP14-08。族义务或专业回执与影响续办。 |
| F02 · 10910 | 用可读Delivery2查原结果 | WP09-02、WP14-08。族义务或专业回执与影响续办。 |
| F03 · 11014 | 本域通知责任结清，专业义务仍在 | WP09-02、WP14-08。族义务或专业回执与影响续办。 |
| F04 · 11119 | 未决专业族阻止新豁免消费 | WP09-02、WP14-08。族义务或专业回执与影响续办。 |
| G01 · 11203 | 原模板不是获准策略 | WP14-09。旧模板、状态迁移、writer 登记及跨环境演练。 |
| G02 · 11294 | 受控草稿导入仍缺证 | WP14-09。旧模板、状态迁移、writer 登记及跨环境演练。 |
| G03 · 11482 | 实际旧默认PASS写路径未关闭则切换受阻 | WP14-09。旧模板、状态迁移、writer 登记及跨环境演练。 |
| G04 · 11578 | 模拟重放进入REAL在所有头写前拒绝 | WP14-09。旧模板、状态迁移、writer 登记及跨环境演练。 |
| B01-REPLAY · 11710 | 已批准之后重放原创建仍只回原DRAFT | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B01-STALE · 11988 | 新批准意图使用旧0/10前驱失败 | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B02-REPLAY · 12028 | 已批准之后重放原创建仍只回原DRAFT | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| B02-STALE · 12316 | 新批准意图使用旧0/10前驱失败 | 逐要求依据、草稿、独立审批、重放和过时 CAS 的 PostgreSQL 用例；建议新补充卡（Main 质量 Owner 原合同联验）复演原 Q 接口 |
| H01 · 12358 | 旧目录5/CLEAR的可读观察 | WP09-02、WP14-08。专业族目录与 F01 的同库共同门。 |
| H02 · 12468 | 专业新未决先赢同Family36/QAP40 | WP09-02、WP14-08。专业族目录与 F01 的同库共同门。 |
| H03 · 12704 | 通知未到也从权威目录6拒旧skip | WP09-02、WP14-08。专业族目录与 F01 的同库共同门。 |
| H04 · 12786 | 反向顺序物理先持36/40并提交cut5 | WP09-02、WP14-08。专业族目录与 F01 的同库共同门。 |
| H05 · 12976 | 专业提交回应丢失只找原Hook请求 | WP09-02、WP14-08。专业族目录与 F01 的同库共同门。 |
| H06 · 13109 | 当前专业头不可读时禁止该源新skip | WP09-02、WP14-08。专业族目录与 F01 的同库共同门。 |
| I00 · 13140 | 实际有权坐标范围候选读取 | WP09-02、WP14-04、WP14-05。局部到原始域的映射与最终物理采用。 |
| I01 · 13745 | 准确批准范围0..40的策略原件 | WP09-02、WP14-04、WP14-05。局部到原始域的映射与最终物理采用。 |
| I02 · 14061 | D局部0..60到原Output40..100完整读取 | WP09-02、WP14-04、WP14-05。局部到原始域的映射与最终物理采用。 |
| I03 · 14174 | 拒绝等数字却不等物理坐标的D10 | WP09-02、WP14-04、WP14-05。局部到原始域的映射与最终物理采用。 |
| I04 · 14256 | 完整100已批准人口允许D60子段 | WP09-02、WP14-04、WP14-05。局部到原始域的映射与最终物理采用。 |
| I05 · 14381 | 纠正后P90有洞，D局部0..10命中删除段 | WP09-02、WP14-04、WP14-05。局部到原始域的映射与最终物理采用。 |
| I06 · 14463 | 保留D局部10..60准确映射为50..100 | WP09-02、WP14-04、WP14-05。局部到原始域的映射与最终物理采用。 |
| N01 · 14590 | 空白页无需虚构Baseline即可选择NA和独立质量要求 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N02 · 15027 | 准确NA技术/质量快照读取 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N03 · 15193 | NA分支正常建立准确Binding | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N04 · 15394 | NA物品照常建立REQUIRED全检计划 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N05 · 15541 | 计划SUBMIT | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N06 · 15641 | 计划APPROVE | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N07 · 15753 | 计划FREEZE | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N08 · 15926 | NA物品REQUIRED策略草稿 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N09 · 16169 | NA完整预检读取 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N10 · 16216 | NA策略送审 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N10R · 16383 | 准确评审包与独立权限 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N11 · 16578 | NA策略独立批准 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N12 · 16855 | NA正常激活 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N13 · 17133 | 原采购技术null有真正NA前驱 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N14 · 17351 | NA物品仍成功解析REQUIRED | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N15 · 17414 | NA证明当前不可核的失败分支 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N16 · 17463 | 缺NA证明时原采购明确UNKNOWN | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
| N14F · 17518 | REQUIRED解析已经登记未建Task的检验义务 | 建议新补充卡（Main MASTER／ENG 整项技术 NA 签发及当前头）；WP09-02、WP14-04 接续真实 GR。现有模拟覆盖只证明 NA 下独立要求仍完整。 |
