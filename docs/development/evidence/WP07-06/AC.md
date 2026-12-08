# PUR-GR-01 原验收定位及 WP07-06 采用

引用主线 `operations.json` 的 199 条原条目，包含 111 个直接验收和 88 个补充条目。目录链接落在原枚举条目，原行指该条目引用的归档版本。表中“本卡片段”指本卡验证的提供者语义。原目标整条场景的业务状态统一保持 `NOT_RUN`。

| 修订决定 | WP07-06 采用和剩余出口 |
| --- | --- |
| COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION | 本卡固定逐叶 Domain、有效原 RangeSet、原申请和非前缀 VOID。WP07-07、WP10-14 接续完整 Quality／Stock／PO 后继组合。 |
| OPS-IF-013 | 采购采用本次叶的精确数量和原单位。IQC 实际签发和应用由 WP09-03、WP07-07。 |
| COM-MATCH-MRX-AND-ORIGINAL-OBLIGATION | 真实归因的中段收货更正可更新当前有效范围。退货和库存后续变化的原义务及财务联验归 WP14-06。 |
| COM-SUB-COST-RECEIPT-VS-ACCEPTANCE | 保留商业、实收和质量轴。WP11-35 采用完整原收货及估价，WP07-07 承担商业验收应用。 |

| 原目录条目 | 原行 | 原条件或场景摘录 | 本卡片段或剩余出口 |
| --- | ---: | --- | --- |
| [GR-AC001](../../assessments/20261011/catalogs/operations.json#L32944) | 6418 | 有权PO100，保存完整DRAFT | 纯草稿和保存权限待 WP10-14 |
| [GR-AC002](../../assessments/20261011/catalogs/operations.json#L32957) | 6419 | 草稿缺到货凭证、Lot或Quality策略 | 本卡未知质量阻授权，草稿缺项预览待 WP10-14 |
| [GR-AC003](../../assessments/20261011/catalogs/operations.json#L32970) | 6420 | 两个HTTP键引用同一可信到货事件及同区间 | 联测同事件、同范围只保留一原商业根 |
| [GR-AC004](../../assessments/20261011/catalogs/operations.json#L32983) | 6421 | 到货份额[0,60)与[50,100)竞争 | 隔离库核半开区间交叠，生产并发归 WP10-14 |
| [GR-AC005](../../assessments/20261011/catalogs/operations.json#L32996) | 6422 | 同送货单号但真实两次不同到货事件 | 本卡按可信生产者和事件固定身份，双车同单号待 WP14-04 |
| [GR-AC006](../../assessments/20261011/catalogs/operations.json#L33009) | 6423 | 修改同Draft旧version或跨行借用lineId | 正式原件不可改，草稿版本及跨行编辑待 WP10-14 |
| [GR-AC007](../../assessments/20261011/catalogs/operations.json#L33022) | 6424 | 冻结后改数量/目的地/原Source并同键执行 | 同键异体先查读门再拒，冻结目的地的 Stock 变体待 WP10-14 |
| [GR-AC008](../../assessments/20261011/catalogs/operations.json#L33035) | 6425 | 同Command同完整body两实例保存 | 注入提交回包丢失后还原原效果，多实例 HTTP 待 WP14-08 |
| [GR-AC009](../../assessments/20261011/catalogs/operations.json#L33048) | 6426 | 同Command换path/body | 同键换动作或异体经同一读门再判冲突 |
| [GR-AC010](../../assessments/20261011/catalogs/operations.json#L33061) | 6427 | 日期未提供而要求实际到货时间 | 本卡保可信到货原时点，未填时间的草稿归 WP10-14 |
| [GR-AC011](../../assessments/20261011/catalogs/operations.json#L33074) | 6428 | 用户无商业读权访问原PO金额/估价 | 采购披露复用 PO 权限，财务估价和导出待 WP11-35、WP14-04 |
| [GR-AC012](../../assessments/20261011/catalogs/operations.json#L33087) | 6429 | 条目实际数量超过200或请求超2MiB | 新入口限 200 行和 2 MiB，正式原子大载荷回归待 WP10-14 |
| [GR-AC013](../../assessments/20261011/catalogs/operations.json#L33100) | 6430 | 序列物料一串号收数量2或重复串号 | Stock 精确序列策略和实体业务归 WP10-14 |
| [GR-AC014](../../assessments/20261011/catalogs/operations.json#L33113) | 6431 | 有权原SourceRef与伪造Supplier/Site不一致 | 原 PO、供应商、现场、到货和可信租户绑定 |
| [GR-AC015](../../assessments/20261011/catalogs/operations.json#L33126) | 6432 | 弃置纯Draft再查看原PO/RFQ | 保持原 PO／RFQ 原件，纯草稿弃置待 WP10-14 |
| [GR-AC016](../../assessments/20261011/catalogs/operations.json#L33139) | 6433 | 真实物理事实晚于用户失权到达 | 原键重核当前读权，迟到机器物理事实待 WP10-14、WP14-08 |
| [GR-AC017](../../assessments/20261011/catalogs/operations.json#L33152) | 6434 | 同PO行两个GR行各60，总可收100 | 隔离联测按交期和份额聚合，整笔拒超量 |
| [GR-AC018](../../assessments/20261011/catalogs/operations.json#L33165) | 6435 | PoLineId正确但Schedule属于别的PO | 逐叶校验原采购行、交期、来源份额和原商品 |
| [GR-AC019](../../assessments/20261011/catalogs/operations.json#L33178) | 6436 | Item代码相同但技术/货权/来源用途不同 | 技术版本、货权和用途的真实组合归 WP10-14 |
| [GR-AC020](../../assessments/20261011/catalogs/operations.json#L33191) | 6437 | 输入10BOX、1BOX=10EA、源100EA | 原单位独立保留，正式跨单位精确换算归 WP10-14 |
| [GR-AC021](../../assessments/20261011/catalogs/operations.json#L33204) | 6438 | 单位换算结果无法无损6位或8位表示 | PO 六位数量拒绝舍入，高精度专业投影归 WP10-14、WP07-07 |
| [GR-AC022](../../assessments/20261011/catalogs/operations.json#L33217) | 6439 | 一个Schedule由两个SourcePortion供给 | 按份额聚合且范围互斥，真实组合匹配归 WP10-14 |
| [GR-AC023](../../assessments/20261011/catalogs/operations.json#L33230) | 6440 | 只提供PO号/LineNo且稳定ID尚未读到 | 本卡要求原件 ID，采购查询和前置搜索接线归 WP07-05、WP10-14 |
| [GR-AC024](../../assessments/20261011/catalogs/operations.json#L33243) | 6441 | 同一到货范围换Preparation/Operation包装 | 固定原到货区间和 Stock Occurrence |
| [GR-AC025](../../assessments/20261011/catalogs/operations.json#L33256) | 6442 | PO当前Supplier回复后继拒绝导致确认争议 | 确认缺口阻新登记，补链后用原键恢复 |
| [GR-AC026](../../assessments/20261011/catalogs/operations.json#L33269) | 6443 | HELD_NOT_STARTED后ECO技术Hold先到 | 技术 Hold 与正式 Permit START 屏障待 WP07-05、WP10-14 |
| [GR-AC027](../../assessments/20261011/catalogs/operations.json#L33282) | 6444 | Permit已IN_FLIGHT而技术Hold在最终commit前到 | 本卡 IN 终点重核授权，技术硬停晚到归 WP10-14 |
| [GR-AC028](../../assessments/20261011/catalogs/operations.json#L33295) | 6445 | Cancel/Close屏障在start之前成立 | 取消关闭与 HELD 屏障归 WP07-05、WP10-14 |
| [GR-AC029](../../assessments/20261011/catalogs/operations.json#L33308) | 6446 | 已IN_FLIGHT列在PO准确drain名单，后软Cancel请求 | 软取消的 drain 名单与排空归 WP07-05、WP10-14 |
| [GR-AC030](../../assessments/20261011/catalogs/operations.json#L33321) | 6447 | 最终Cancel/Receiving Close已经成立 | 最终关闭和合法历史漏报归 WP07-05、WP10-14 |
| [GR-AC031](../../assessments/20261011/catalogs/operations.json#L33334) | 6448 | Permit或Work lease到期且可能已经到WMS | 原键持有未知提交，正式 Permit／Work 接管归 WP10-14、WP14-08 |
| [GR-AC032](../../assessments/20261011/catalogs/operations.json#L33347) | 6449 | Source/PO/GR实际非同库而没有采用等价协议 | 本卡要求同连接原生事务和真实依据，异库合同采用归 WP10-14 |
| [GR-AC033](../../assessments/20261011/catalogs/operations.json#L33360) | 6450 | 正常SC10一次完整物理接收100 | 隔离 IN 采用两批并落首批物理事实，整批生产和待检链待 WP10-14、WP07-07 |
| [GR-AC034](../../assessments/20261011/catalogs/operations.json#L33373) | 6451 | WMS事务执行一行后GR写入失败但尚未commit | IN、Stock、GR 参加同一事务，逐行回滚和正式原子链待 WP10-14 |
| [GR-AC035](../../assessments/20261011/catalogs/operations.json#L33386) | 6452 | 最终commit成功但应用HTTP响应丢失 | 采购原请求丢包已测，Stock 回执的生产恢复待 WP10-14、WP14-08 |
| [GR-AC036](../../assessments/20261011/catalogs/operations.json#L33399) | 6453 | 同Stock source+leaf改数量再次Posting | 原叶身份及商业范围固定，Stock 异量重试归 WP10-14 |
| [GR-AC037](../../assessments/20261011/catalogs/operations.json#L33412) | 6454 | 同SourceAllowance允许100但伪两不同leaf共120 | 全行合量已测，独立 Stock Allowance 最终裁决归 WP10-14 |
| [GR-AC038](../../assessments/20261011/catalogs/operations.json#L33425) | 6455 | 返回completeForIntent但缺一part或数量不等 | 本卡核准确逐叶 Manifest，真实 Stock 部件漏报归 WP10-14 |
| [GR-AC039](../../assessments/20261011/catalogs/operations.json#L33438) | 6456 | 计划缺Capacity映射或UNKNOWN | 缺专业证据拒授予，真实容量映射和目标约束归 WP10-14 |
| [GR-AC040](../../assessments/20261011/catalogs/operations.json#L33451) | 6457 | 已有未收容量40，本次实现10 | 容量占用及域内转移归 Stock 和 WP10-14 |
| [GR-AC041](../../assessments/20261011/catalogs/operations.json#L33464) | 6458 | 真实Lot不详但用户选择NOT_TRACKED | 真实批次政策和 NOT_TRACKED 资格归 WP10-14 |
| [GR-AC042](../../assessments/20261011/catalogs/operations.json#L33477) | 6459 | 原价CUA/费用CUB，估价未齐 | 原币和正式估价接线归 WP11-35、WP10-14 |
| [GR-AC043](../../assessments/20261011/catalogs/operations.json#L33490) | 6460 | 不同质量决定导致WMS可用更新 | 本卡保存质量和实收分轴，库存质量变动归 WP07-07、WP10-14 |
| [GR-AC044](../../assessments/20261011/catalogs/operations.json#L33503) | 6461 | WMS Stock SO01无operationId查原locator/digest | 本卡提供原命令恢复，Stock locator／digest 恢复归 WP10-14 |
| [GR-AC045](../../assessments/20261011/catalogs/operations.json#L33516) | 6462 | 尝试以Stock源流新sourceVersion重做同arrival叶 | 原叶、Occurrence 与 IN 采用同源 |
| [GR-AC046](../../assessments/20261011/catalogs/operations.json#L33529) | 6463 | GR草稿/preview已保存，读取Status | 登记显示未收及未知质量，草稿／预览状态归 WP10-14 |
| [GR-AC047](../../assessments/20261011/catalogs/operations.json#L33542) | 6464 | 需库存反向修复，但操作者只有GR恢复权 | 授权更正须原 Stock 证明及合规强标签，真实纠错归 WP10-14 |
| [GR-AC048](../../assessments/20261011/catalogs/operations.json#L33555) | 6465 | Stock已SEALED，收到原旧worker或另一HTTP别名 | SEALED 和历史事实的正式 Stock 路径归 WP10-14、WP14-08 |
| [GR-AC049](../../assessments/20261011/catalogs/operations.json#L33568) | 6466 | REQUIRED策略，Quality task服务器不可用 | 本卡区分待检和免检，服务中断后的任务、普通可用及恢复归 WP09-03、WP10-14 |
| [GR-AC050](../../assessments/20261011/catalogs/operations.json#L33581) | 6467 | Quality NONE有真实不适用政策与无政策两组 | 隔离库核未知质检阻授权及有据免检，真实策略归 WP09-03 |
| [GR-AC051](../../assessments/20261011/catalogs/operations.json#L33594) | 6468 | EXEMPT在preview后被撤销/生效区间改变 | 最终重读专业证据，撤免检后的质量风险归 WP09-03、WP07-07 |
| [GR-AC052](../../assessments/20261011/catalogs/operations.json#L33607) | 6469 | 检验只抽样10，没有覆盖100整批证明 | 逐叶 Population 已证，抽样覆盖整批的判断归 WP09-03、WP07-07 |
| [GR-AC053](../../assessments/20261011/catalogs/operations.json#L33620) | 6470 | SC10 Quality90/10完整决定 | 四分区和普通可用更新归 WP07-07、WP10-14 |
| [GR-AC054](../../assessments/20261011/catalogs/operations.json#L33633) | 6471 | 同QualityMessage重传或换消息ID同业务序列 | 质量消息 Canonical 去重与单次应用归 WP09-03、WP07-07 |
| [GR-AC055](../../assessments/20261011/catalogs/operations.json#L33646) | 6472 | Quality同序不同分量内容 | 同序异体保留冲突证据归 WP09-03、WP07-07 |
| [GR-AC056](../../assessments/20261011/catalogs/operations.json#L33659) | 6473 | Quality区间[0,90)和[80,100)重叠 | 质量四分区重叠拒绝归 WP07-07 |
| [GR-AC057](../../assessments/20261011/catalogs/operations.json#L33672) | 6474 | Quality v3先于v2或Root尚不存在 | 本卡验证采购缺口，Quality 先行与待唤醒归 WP09-03、WP07-07 |
| [GR-AC058](../../assessments/20261011/catalogs/operations.json#L33685) | 6475 | Quality明确90/10，GR应用先成功Stock未应用 | GR 质量已用、Stock 待用的闭环归 WP07-07、WP10-14 |
| [GR-AC059](../../assessments/20261011/catalogs/operations.json#L33698) | 6476 | Stock质量先应用，GR处理器崩溃 | Stock 质量先用、GR 补写归 WP07-07、WP14-08 |
| [GR-AC060](../../assessments/20261011/catalogs/operations.json#L33711) | 6477 | 90/10更正85/15，重复新决定 | 商业验收更正、完整 PO 后继归 WP07-07 |
| [GR-AC061](../../assessments/20261011/catalogs/operations.json#L33724) | 6478 | 质量决定对已发20的[0,25)HOLD | 已发货量、非现存量的质量影响归 WP07-07、WP10-14 |
| [GR-AC062](../../assessments/20261011/catalogs/operations.json#L33737) | 6479 | Quality对另一批次/技术/InspectionSource宣称有效 | 本卡绑定准确 IQC 原叶，规则 Family 正式复核归 WP09-03、WP07-07 |
| [GR-AC063](../../assessments/20261011/catalogs/operations.json#L33750) | 6480 | 质量0.00000001基本量无法映射PO六位 | 质量八位与 PO 六位精度投影归 WP07-07 |
| [GR-AC064](../../assessments/20261011/catalogs/operations.json#L33763) | 6481 | 现场除拒绝10还有独立预留/技术Hold | 本卡维持分轴，现场联合库存可用量归 WP07-07、WP10-14 |
| [GR-AC065](../../assessments/20261011/catalogs/operations.json#L33776) | 6482 | SC11 Stock100成功而PUR商业写失败 | 本卡正常路径原子提交，历史分离和补商业归 WP10-14、WP14-08 |
| [GR-AC066](../../assessments/20261011/catalogs/operations.json#L33789) | 6483 | 两个恢复Worker同时接管C01 | 并发恢复 Worker 接管归 WP10-14、WP14-08 |
| [GR-AC067](../../assessments/20261011/catalogs/operations.json#L33802) | 6484 | Work在PERMIT或WMS准备请求发出后重启 | 本卡固定原键，正式 Permit 和 Stock 代理重启归 WP10-14 |
| [GR-AC068](../../assessments/20261011/catalogs/operations.json#L33815) | 6485 | 原查询暂不可用/NOT_OBSERVED | 注入未知提交并按原键回读，待确定前保留占用 |
| [GR-AC069](../../assessments/20261011/catalogs/operations.json#L33828) | 6486 | PO事实出站丢失/重复/乱序 | PO 实收事实出站、迟到、重复及缺链归 WP10-14、WP14-08 |
| [GR-AC070](../../assessments/20261011/catalogs/operations.json#L33841) | 6487 | 其它GR已经收过同PO，当前GR只回自己的100 | 本卡给出本原收货的准确授权，PO 实收投影归 WP10-14 |
| [GR-AC071](../../assessments/20261011/catalogs/operations.json#L33854) | 6488 | 到货总100，WMS合法历史事实只确认40另60未知 | 本卡保 40／60 原区间，部分真实漏报和保护归 WP10-14 |
| [GR-AC072](../../assessments/20261011/catalogs/operations.json#L33867) | 6489 | Withdraw时已曾start且Stock结果未知 | 已开始后撤回、未知效果和封派发归 WP10-14、WP14-08 |
| [GR-AC073](../../assessments/20261011/catalogs/operations.json#L33880) | 6490 | Stock先成功，后收到seal请求 | 原 Stock 已提交再封存的业务排空归 WP10-14 |
| [GR-AC074](../../assessments/20261011/catalogs/operations.json#L33893) | 6491 | 原100/已收40，另10先IN_FLIGHT，再取消60 | 额外在途与取消量裁决归 WP07-05、WP10-14 |
| [GR-AC075](../../assessments/20261011/catalogs/operations.json#L33906) | 6492 | 取消60截止先完成，后来新10试start | 已取消截止之后的新 START 归 WP07-05、WP10-14 |
| [GR-AC076](../../assessments/20261011/catalogs/operations.json#L33919) | 6493 | 取消后真实漏报10到达 | 真实迟到与超额、取消原件和来源风险归 WP07-05、WP10-14 |
| [GR-AC077](../../assessments/20261011/catalogs/operations.json#L33932) | 6494 | 签截止时只查询一个路径，其它委托在途未知 | 截止路径完整性和缺失证明归 WP07-05、WP10-14 |
| [GR-AC078](../../assessments/20261011/catalogs/operations.json#L33945) | 6495 | Quantity消息缺完整ReceiptAllocationManifest | 本卡给出原 Manifest，PO 数量消息缺分配的路径归 WP10-14 |
| [GR-AC079](../../assessments/20261011/catalogs/operations.json#L33958) | 6496 | Commercial已收，Quality验收更正依赖Finance未定 | MATCH 异常和财务正账分离归 WP07-07、WP14-06 |
| [GR-AC080](../../assessments/20261011/catalogs/operations.json#L33971) | 6497 | 纯REFERENCE_REPAIR指原StockReceipt却换另一个PO | 本卡固定原到货和 PO，正式 Stock 引用修复归 WP10-14 |
| [GR-AC081](../../assessments/20261011/catalogs/operations.json#L33984) | 6498 | 实收记录更正需要WMS纠错但无原Movement凭证 | 无准确原 Stock 证明拒后继，待补流程归 WP10-14 |
| [GR-AC082](../../assessments/20261011/catalogs/operations.json#L33997) | 6499 | 原[0,100)接受90/拒10，有权VOID[20,40)后有效80 | 中段 VOID 后保历史和质量冲突，正式质量后继及 MATCH 解锁归 WP07-07、WP14-06 |
| [GR-AC083](../../assessments/20261011/catalogs/operations.json#L34010) | 6500 | 未来MATCH读取HandoffBasis | 提供原叶和区间，Handoff、原币与 MATCH 归 WP07-07、WP11-35、WP14-06 |
| [GR-AC084](../../assessments/20261011/catalogs/operations.json#L34023) | 6501 | 已收100、拒10、真实退10 | 保留原实收量，实物退回和库存联验归 WP14-06 |
| [GR-AC085](../../assessments/20261011/catalogs/operations.json#L34036) | 6502 | 只有Finance信用10而无实物退回 | 财务贷项和无实物退回归 WP14-06 |
| [GR-AC086](../../assessments/20261011/catalogs/operations.json#L34049) | 6503 | PO未到量已减少、Stock待检量存在，Planning消息乱序 | 本卡给出原叶，计划供给在多个目录的接续与去重归 WP14-04 |
| [GR-AC087](../../assessments/20261011/catalogs/operations.json#L34062) | 6504 | 无已知Source Lineage或PO回执尚未应用 | 缺原 Lineage 及 PO 回执的计划待补归 WP14-04 |
| [GR-AC088](../../assessments/20261011/catalogs/operations.json#L34075) | 6505 | Quality合格90但是Finance尚未确认/估价未知 | 分轴已交付，验收后财务待定和估价归 WP07-07、WP11-35 |
| [GR-AC089](../../assessments/20261011/catalogs/operations.json#L34088) | 6506 | 分页History/列表在新事件加入时读取 | 读同一提交切点，历史列表分页和排序归 WP10-14 |
| [GR-AC090](../../assessments/20261011/catalogs/operations.json#L34101) | 6507 | 导出当前筛选100条但页面20条 | 导出完整选集和上限归 WP14-04 |
| [GR-AC091](../../assessments/20261011/catalogs/operations.json#L34114) | 6508 | 下载申请有权、实际下载时被撤权 | 当前原键重核读权，撤下载及机器晚到归 WP14-04、WP14-08 |
| [GR-AC092](../../assessments/20261011/catalogs/operations.json#L34127) | 6509 | 外部文本含公式开头/恶意URL/未知DTO字段 | 新入口固定 DTO 和路由，文件及导出安全归 WP14-04 |
| [GR-AC093](../../assessments/20261011/catalogs/operations.json#L34140) | 6510 | 旧GR接入没有ReceiptOperationId、Qty21,8或默认PASS | 旧写者和新原件独立，存量映射和切换归 WP14-09 |
| [GR-AC094](../../assessments/20261011/catalogs/operations.json#L34153) | 6511 | 同Tenant机器有Quality权限却冒发Physical或AP | 本卡核可信租户与 REAL 原件，专业机器跨类型拒绝归 WP10-14、WP14-08 |
| [GR-AC095](../../assessments/20261011/catalogs/operations.json#L34166) | 6512 | 真实模式载荷引用DEMO合同/例子hash/模拟角色 | 产品无模拟原件注册，真实运行身份验证归 WP14-09 |
| [GR-AC096](../../assessments/20261011/catalogs/operations.json#L34179) | 6513 | 完成GR主文后查看项目边界 | 前滚探针保历史原件摘要，各 Owner 接续完整项目边界 |
| [GR-AC097](../../assessments/20261011/catalogs/operations.json#L34192) | 6515 | 原100，Owner原Movement明确VOID中段[20,40) | 中段 VOID 完整列原区间、有效和排除范围 |
| [GR-AC098](../../assessments/20261011/catalogs/operations.json#L34205) | 6516 | scope2完整Quality为Accepted[0,20)+[40,90)、Rejected[90,100) | 本卡保有效范围，ACCEPTANCE 70 及拒收分区后继归 WP07-07 |
| [GR-AC099](../../assessments/20261011/catalogs/operations.json#L34218) | 6517 | 旧scope1 Quality晚到或新消息将旧decision绑scope2 | VOID 后拒旧全域质量原件，迟到决定和后继归 WP09-03、WP07-07 |
| [GR-AC100](../../assessments/20261011/catalogs/operations.json#L34231) | 6518 | 同WMS纠正identity同digest用另Command重复提交 | 同原更正按同范围后继回读，正式 Stock 重复投递归 WP10-14 |
| [GR-AC101](../../assessments/20261011/catalogs/operations.json#L34244) | 6519 | Correction事务commit响应丢失后重启 | 更正沿原命令机制，单独更正丢回包的生产路径归 WP14-08 |
| [GR-AC102](../../assessments/20261011/catalogs/operations.json#L34257) | 6520 | 原条目可定位，细节参阅受控原件 | 按原目录定位，受控内容待复核。更正恢复的联验见 WP10-14、WP14-08 |
| [GR-AC103](../../assessments/20261011/catalogs/operations.json#L34270) | 6521 | Handoff读或MATCH最终验证遇requiredSet2/projectedSet1 | 保留范围后继并标质量冲突，MATCH 最终门归 WP07-07、WP14-06 |
| [GR-AC104](../../assessments/20261011/catalogs/operations.json#L34283) | 6522 | 一Operation两行100EA及20KG，仅EA中段VOID | 逐叶显示数量和单位，混单位的真实 Stock 更正归 WP10-14 |
| [GR-AC105](../../assessments/20261011/catalogs/operations.json#L34296) | 6523 | 纠正只给replacementQty80，无原区间证明；或错误Root/part/UOM映射 | 缺精确范围、实收或原更正证明时拒更新 |
| [GR-AC106](../../assessments/20261011/catalogs/operations.json#L34309) | 6524 | newscope2收到跨洞[10,50)或FULL_SNAPSHOT漏[0,20) | 本卡维护原有效集合，质量跨洞或缺覆盖拒绝归 WP07-07 |
| [GR-AC107](../../assessments/20261011/catalogs/operations.json#L34322) | 6525 | newscope2第一份消息为对旧scope1的DELTA | 本卡保存原范围及后继，首个质量快照与 DELTA 门归 WP07-07 |
| [GR-AC108](../../assessments/20261011/catalogs/operations.json#L34335) | 6526 | 新scope Quality先于Correction到达 | 质量先于范围后继及同槽唤醒归 WP09-03、WP07-07 |
| [GR-AC109](../../assessments/20261011/catalogs/operations.json#L34348) | 6527 | 有权纠正完整VOID原[0,100) | 本卡留有据空范围，真实 EMPTY_SCOPE 质量应用归 WP07-07、WP10-14 |
| [GR-AC110](../../assessments/20261011/catalogs/operations.json#L34361) | 6528 | 原条目可定位，细节参阅受控原件 | 按原目录定位，受控内容待复核。真实范围更正和质量应用归 WP07-07、WP10-14 |
| [GR-AC111](../../assessments/20261011/catalogs/operations.json#L34374) | 6529 | 原Stock已发/已退/被消费20但无收货VOID证明 | 范围只受真实更正后继支配，发运、退货和非现存量归 WP10-14、WP14-06 |
| [SOURCE::cc20531bdcc61959::line-748](../../assessments/20261011/catalogs/operations.json#L34387) | 748 | 14.1 夹具不是生产实例 | 本卡仅在隔离夹具登记模拟专业端，真实取证和采用在 WP10-14、WP09-03 |
| [SOURCE::cc20531bdcc61959::line-758](../../assessments/20261011/catalogs/operations.json#L34406) | 758 | E01 · Options · GET /api/pur/gr/v1/options → 200 | 正式 options、可收查询和查找下拉归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-811](../../assessments/20261011/catalogs/operations.json#L34425) | 811 | E01a · Page〈ReceivableRow〉 · POST /receivable/search → 当前有权PO/行/交期/源份额，非本次新生成 | 正式 options、可收查询和查找下拉归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-912](../../assessments/20261011/catalogs/operations.json#L34444) | 912 | E01b · LookupOption · POST /lookups的已选合法项；既有Pool元数据revision0，不预知新RootId | 正式 options、可收查询和查找下拉归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-993](../../assessments/20261011/catalogs/operations.json#L34463) | 993 | E02 · ArrivalInput · POST /arrivals；独立CommandId | 本卡采用到货定位和可信签署原件，原示例线格式和生产签发归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1008](../../assessments/20261011/catalogs/operations.json#L34482) | 1008 | E03 · ArrivalView · E02 → 201，原事件已核，不是实收 | 本卡原到货查询独立于实收，生产场景待 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1038](../../assessments/20261011/catalogs/operations.json#L34501) | 1038 | E04 · DraftInput · POST /receipts；PO/行ID由已接受PO夹具的GET取得 | 纯草稿、预览和 Freeze 的正式连续业务归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1143](../../assessments/20261011/catalogs/operations.json#L34520) | 1143 | E05 · DraftView · E04 → 201，只保存登记 | 纯草稿、预览和 Freeze 的正式连续业务归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1271](../../assessments/20261011/catalogs/operations.json#L34539) | 1271 | E06 · PreviewRequest · POST /receipts/b0000000-0000-4000-8000-000000000001/preview | 纯草稿、预览和 Freeze 的正式连续业务归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1280](../../assessments/20261011/catalogs/operations.json#L34558) | 1280 | E07 · PreviewResult · E06 → 200，准确匹配/策略，不取得库存 | 纯草稿、预览和 Freeze 的正式连续业务归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1390](../../assessments/20261011/catalogs/operations.json#L34577) | 1390 | E08 · FreezeRequest · POST /receipts/b0000000-0000-4000-8000-000000000001/freeze | 纯草稿、预览和 Freeze 的正式连续业务归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1405](../../assessments/20261011/catalogs/operations.json#L34596) | 1405 | E09 · DraftView · E08 → 200 FROZEN，无PO/Stock数量效果 | 纯草稿、预览和 Freeze 的正式连续业务归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1533](../../assessments/20261011/catalogs/operations.json#L34615) | 1533 | E10 · PreparationRequest · POST /receipts/b0000000-0000-4000-8000-000000000001/prepare | 本卡提供原授权和入库参与者，生产准备、Work 与 START 归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1543](../../assessments/20261011/catalogs/operations.json#L34634) | 1543 | E11 · WorkView · E10 → 202 原Work，尚无假Permit ID | 本卡提供原授权和入库参与者，生产准备、Work 与 START 归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1566](../../assessments/20261011/catalogs/operations.json#L34653) | 1566 | E12 · WorkView · GET原Work → READY；Permit HELD_NOT_STARTED，计划无数量效果 | 本卡提供原授权和入库参与者，生产准备、Work 与 START 归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1705](../../assessments/20261011/catalogs/operations.json#L34672) | 1705 | E13 · GrStartRequest · POST /receipts/b0000000-0000-4000-8000-000000000001/start | 本卡提供原授权和入库参与者，生产准备、Work 与 START 归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1716](../../assessments/20261011/catalogs/operations.json#L34691) | 1716 | E14 · WorkView · E13 → 200；ReceiptStartIntent/PO start同事务，登记根版本不变 | 本卡提供原授权和入库参与者，生产准备、Work 与 START 归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1863](../../assessments/20261011/catalogs/operations.json#L34710) | 1863 | E15 · GrCommitRequest · POST /receipts/b0000000-0000-4000-8000-000000000001/commit | WP10-13 隔离采用两批并落首批原回执，整套 SC10 生产调用归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1874](../../assessments/20261011/catalogs/operations.json#L34729) | 1874 | E16 · WmsReceiptResult · E15内部WMS参与结果；只有外层同事务commit后才可见成功 | WP10-13 隔离采用两批并落首批原回执，整套 SC10 生产调用归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-1981](../../assessments/20261011/catalogs/operations.json#L34748) | 1981 | E17 · ReceiptStatus · E15 → 200：Physical100，商业100，待检100，普通可用0 | 本卡已持久区分登记、实收和质量，完整业务页面归 WP10-14、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-2154](../../assessments/20261011/catalogs/operations.json#L34767) | 2154 | E18 · QualityTaskRequest · Outbox调用Quality POST /purchase-inspections | 本卡证 IQC 原叶及 Population 提供，真实任务、通知和接收归 WP09-03 |
| [SOURCE::cc20531bdcc61959::line-2224](../../assessments/20261011/catalogs/operations.json#L34786) | 2224 | E19 · QualityTaskResult · 原键Quality任务已持久；不是检验PASS | 本卡证 IQC 原叶及 Population 提供，真实任务、通知和接收归 WP09-03 |
| [SOURCE::cc20531bdcc61959::line-2251](../../assessments/20261011/catalogs/operations.json#L34805) | 2251 | E20 · QualityNotice · Quality POST /internal/pur/gr/v1/quality-notices；Stock同业务决定独立送达 | 本卡证 IQC 原叶及 Population 提供，真实任务、通知和接收归 WP09-03 |
| [SOURCE::cc20531bdcc61959::line-2368](../../assessments/20261011/catalogs/operations.json#L34824) | 2368 | E21 · IngressAck · E20 → 202仅持久接收 | 本卡证 IQC 原叶及 Population 提供，真实任务、通知和接收归 WP09-03 |
| [SOURCE::cc20531bdcc61959::line-2380](../../assessments/20261011/catalogs/operations.json#L34843) | 2380 | E22 · AcceptanceApply · POST /receipts/b0000000-0000-4000-8000-000000000001/acceptance/apply；也可由原Reducer自动应用 | 质量商业应用和四分区归 WP07-07 |
| [SOURCE::cc20531bdcc61959::line-2397](../../assessments/20261011/catalogs/operations.json#L34862) | 2397 | E23 · AcceptanceView · E22 → 200：GR90/10成立，Stock应用仍PENDING | 质量商业应用和四分区归 WP07-07 |
| [SOURCE::cc20531bdcc61959::line-2480](../../assessments/20261011/catalogs/operations.json#L34881) | 2480 | E24 · STK.QualityApplicationResult · Quality送Stock后的真实模拟应用查询；物理Delta0 | 实际库存质量应用和来源通知归 WP10-14、WP09-03 |
| [SOURCE::cc20531bdcc61959::line-2569](../../assessments/20261011/catalogs/operations.json#L34900) | 2569 | E25 · StockQualityNotice · Stock POST /internal/pur/gr/v1/stock-quality-results | 实际库存质量应用和来源通知归 WP10-14、WP09-03 |
| [SOURCE::cc20531bdcc61959::line-2669](../../assessments/20261011/catalogs/operations.json#L34919) | 2669 | E26 · ReceiptStatus · GET status；原Stock真实可用查询为90，无第二次入库 | 状态各轴的完整闭环、PO 事实、分配与消费者回执归 WP07-07、WP10-14 |
| [SOURCE::cc20531bdcc61959::line-2876](../../assessments/20261011/catalogs/operations.json#L34938) | 2876 | E27 · PO.PoFulfillmentFact · GR Outbox向PO /facts/receipt；可早于E18发送，本文展示完整载荷 | 状态各轴的完整闭环、PO 事实、分配与消费者回执归 WP07-07、WP10-14 |
| [SOURCE::cc20531bdcc61959::line-2937](../../assessments/20261011/catalogs/operations.json#L34957) | 2937 | E28 · PO.PoFulfillmentFact · GR Outbox向PO /facts/acceptance；PO只Accepted90，无自造Rejected事实类型 | 状态各轴的完整闭环、PO 事实、分配与消费者回执归 WP07-07、WP10-14 |
| [SOURCE::cc20531bdcc61959::line-3004](../../assessments/20261011/catalogs/operations.json#L34976) | 3004 | E29 · ReceiptAllocationManifest · PO读取E28配套完整分量清单，不从Item或数组序号猜 | 状态各轴的完整闭环、PO 事实、分配与消费者回执归 WP07-07、WP10-14 |
| [SOURCE::cc20531bdcc61959::line-3067](../../assessments/20261011/catalogs/operations.json#L34995) | 3067 | E30 · ConsumerReceipt · POST consumer-results；PO已按E28原事实应用，不能反推Finance完成 | 状态各轴的完整闭环、PO 事实、分配与消费者回执归 WP07-07、WP10-14 |
| [SOURCE::cc20531bdcc61959::line-3087](../../assessments/20261011/catalogs/operations.json#L35014) | 3087 | 14.3 SC11：Stock100已提交，GR落账前故障 | 原 SC11 分离故障的真实路径归 WP10-14、WP14-08。本卡正常路径原子落账 |
| [SOURCE::cc20531bdcc61959::line-3091](../../assessments/20261011/catalogs/operations.json#L35033) | 3091 | C01 · WorkView · 故障恢复读取原Work，尚未确认GR商业提交 | 正式 Work、Stock 原查询和补链／重启归 WP10-14、WP14-08 |
| [SOURCE::cc20531bdcc61959::line-3240](../../assessments/20261011/catalogs/operations.json#L35052) | 3240 | C02 · WmsQueryRequest · Worker调用原WMS query，绝非重新execute | 正式 Work、Stock 原查询和补链／重启归 WP10-14、WP14-08 |
| [SOURCE::cc20531bdcc61959::line-3255](../../assessments/20261011/catalogs/operations.json#L35071) | 3255 | C03 · WmsQueryResult · query找到与E16相同Stock业务成功 | 正式 Work、Stock 原查询和补链／重启归 WP10-14、WP14-08 |
| [SOURCE::cc20531bdcc61959::line-3366](../../assessments/20261011/catalogs/operations.json#L35090) | 3366 | C04 · ReceiptStatus · 显示WMS100／商业待补，库存不是0 | 正式 Work、Stock 原查询和补链／重启归 WP10-14、WP14-08 |
| [SOURCE::cc20531bdcc61959::line-3476](../../assessments/20261011/catalogs/operations.json#L35109) | 3476 | C05 · ResumeRequest · POST原Work/resume，仅安排RECORD_COMMERCIAL步骤 | 正式 Work、Stock 原查询和补链／重启归 WP10-14、WP14-08 |
| [SOURCE::cc20531bdcc61959::line-3485](../../assessments/20261011/catalogs/operations.json#L35128) | 3485 | C06 · ReceiptStatus · 原Commercial版本唯一提交后，库存仍100 | 正式 Work、Stock 原查询和补链／重启归 WP10-14、WP14-08 |
| [SOURCE::cc20531bdcc61959::line-3658](../../assessments/20261011/catalogs/operations.json#L35147) | 3658 | C07 · WmsQueryResult · 另一异常分支：原结果未观察，不能推断无效果 | 正式 Work、Stock 原查询和补链／重启归 WP10-14、WP14-08 |
| [SOURCE::cc20531bdcc61959::line-3669](../../assessments/20261011/catalogs/operations.json#L35166) | 3669 | C08 · WorkView · C07后仍UNKNOWN且原身份/保护不变 | 正式 Work、Stock 原查询和补链／重启归 WP10-14、WP14-08 |
| [SOURCE::cc20531bdcc61959::line-3818](../../assessments/20261011/catalogs/operations.json#L35185) | 3818 | C09 · Problem · 试图为未知原到货片另建收货，409 | 本卡验证原键及撤权的隐藏同体，原 SC11 错误原件归 WP14-08 |
| [SOURCE::cc20531bdcc61959::line-3844](../../assessments/20261011/catalogs/operations.json#L35204) | 3844 | A01 · STK.ExecutionManifest · GR权威登记完整源清单；GR既有业务权限/PO许可条件由真实Source适配最终验证 | 本卡用真实 WP10-13 端口构建准确 IN／Stock 计划，正式专业计划与 Posting 归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-3909](../../assessments/20261011/catalogs/operations.json#L35223) | 3909 | A02 · STK.PostingPlanRequest · WMS-IN SP01输入，与A01逐part相等，无提前RootId | 本卡用真实 WP10-13 端口构建准确 IN／Stock 计划，正式专业计划与 Posting 归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4049](../../assessments/20261011/catalogs/operations.json#L35242) | 4049 | A03 · STK.PostingRequest · SP02精确采用E12.nextPosting | 本卡用真实 WP10-13 端口构建准确 IN／Stock 计划，正式专业计划与 Posting 归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4062](../../assessments/20261011/catalogs/operations.json#L35261) | 4062 | A04 · PO.PoReceivingRequest · prepare内部向PO取得本操作原Permit | 本卡按原 PO 交期及份额核预算，正式 Receiving START、commit 归 WP07-05、WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4086](../../assessments/20261011/catalogs/operations.json#L35280) | 4086 | A05 · PO.PoReceivingStart · start内部按E12的Permit当前版本调用，ownerStartIntentRef在同事务先持久 | 本卡按原 PO 交期及份额核预算，正式 Receiving START、commit 归 WP07-05、WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4119](../../assessments/20261011/catalogs/operations.json#L35299) | 4119 | A06 · PO.PoReceivingCommitInput · 最终同DbTransaction Owner方法，不是另一个HTTP API | 本卡按原 PO 交期及份额核预算，正式 Receiving START、commit 归 WP07-05、WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4174](../../assessments/20261011/catalogs/operations.json#L35318) | 4174 | A07 · InspectionPolicyResult · 独立反例：没有策略，不是NONE | 本卡拒绝无原质量依据且保有据免检，正式政策结果和通知归 WP09-03 |
| [SOURCE::cc20531bdcc61959::line-4197](../../assessments/20261011/catalogs/operations.json#L35337) | 4197 | A08 · InspectionPolicyResult · 独立合法豁免夹具；不是未查到Task | 本卡拒绝无原质量依据且保有据免检，正式政策结果和通知归 WP09-03 |
| [SOURCE::cc20531bdcc61959::line-4233](../../assessments/20261011/catalogs/operations.json#L35356) | 4233 | A09 · QualityNotice · 后继完整85/15，原90/10历史保留，不增加Physical | 本卡拒绝无原质量依据且保有据免检，正式政策结果和通知归 WP09-03 |
| [SOURCE::cc20531bdcc61959::line-4355](../../assessments/20261011/catalogs/operations.json#L35375) | 4355 | A10 · CorrectionInput · 仅附加原商业事实注释，不改原数量/Stock | 本卡应用有据非前缀更正，原始完整生产更正归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4385](../../assessments/20261011/catalogs/operations.json#L35394) | 4385 | A11 · HandoffBasis · 未来MATCH/RETURN只读基准，非可开票/可退许可 | Handoff 取实际商业验收后继及估价，归 WP07-07、WP11-35、WP14-06 |
| [SOURCE::cc20531bdcc61959::line-4548](../../assessments/20261011/catalogs/operations.json#L35413) | 4548 | A12 · SupplyTransition · 交Planning仅关联同源转换，不增加GR100供给 | Planning 供给接续和真实退货通知分别归 WP14-04、WP14-06 |
| [SOURCE::cc20531bdcc61959::line-4609](../../assessments/20261011/catalogs/operations.json#L35432) | 4609 | A13 · ReturnNotice · 独立已发生退货证据10；只是留链接，不在GR发起RETURN | Planning 供给接续和真实退货通知分别归 WP14-04、WP14-06 |
| [SOURCE::cc20531bdcc61959::line-4643](../../assessments/20261011/catalogs/operations.json#L35451) | 4643 | A14 · Problem · Quality数量110超过本100；拒应用不裁剪 | 本卡建立普通原件同体读门，原流程错误总表归 WP14-08 |
| [SOURCE::cc20531bdcc61959::line-4665](../../assessments/20261011/catalogs/operations.json#L35470) | 4665 | A15 · PO.PoCutoffRequest · 独立100/已收40取消60夹具，由PO原CancellationWork要求截止 | 截止与 drain 请求、结果归 WP07-05、WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4691](../../assessments/20261011/catalogs/operations.json#L35489) | 4691 | A16 · PO.PoCutoffResult · 有原在途10尚未定，不能签完整截止 | 截止与 drain 请求、结果归 WP07-05、WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4709](../../assessments/20261011/catalogs/operations.json#L35508) | 4709 | A17 · GrReceiptEffectResult · 原在途10查询，不能因GR累计未到就返回NO_EFFECT | 本卡仅提供原范围和原回执基准，正式有／无效果证明归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4726](../../assessments/20261011/catalogs/operations.json#L35527) | 4726 | A18 · GrNoEffectEvidence · 独立从未生效且全路径封闭样本；实际接口必须先验证Stock/PO永久fence | 本卡仅提供原范围和原回执基准，正式有／无效果证明归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4752](../../assessments/20261011/catalogs/operations.json#L35546) | 4752 | A19 · ReceiptSearch · POST /receipts/search完整筛选 | 搜索、导出、撤权下载的完整业务归 WP14-04 |
| [SOURCE::cc20531bdcc61959::line-4769](../../assessments/20261011/catalogs/operations.json#L35565) | 4769 | A20 · ExportInput · POST /exports，仅生成有权查看用CSV | 搜索、导出、撤权下载的完整业务归 WP14-04 |
| [SOURCE::cc20531bdcc61959::line-4790](../../assessments/20261011/catalogs/operations.json#L35584) | 4790 | A21 · DownloadInput · POST /attachments/download-tickets，不能用于Supplier披露 | 搜索、导出、撤权下载的完整业务归 WP14-04 |
| [SOURCE::cc20531bdcc61959::line-4804](../../assessments/20261011/catalogs/operations.json#L35603) | 4804 | A22 · FrozenContent · 完整GR冻结摘要输入：actual policy/valuation及源映射纳入，不只有提示Ref | 本卡固化原叶、来源与区间。全量 FrozenContent 采用与请求绑定归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-4978](../../assessments/20261011/catalogs/operations.json#L35622) | 4978 | 14.5 请求绑定表 | 本卡固化原叶、来源与区间。全量 FrozenContent 采用与请求绑定归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-5055](../../assessments/20261011/catalogs/operations.json#L35641) | 5055 | 14.6 REV1 非前缀VOID的连续原坐标夹具 | 本卡正式前滚及隔离范围对抗探针覆盖中段 VOID，完整 REV1 跨 Owner 夹具待 WP10-14、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-5061](../../assessments/20261011/catalogs/operations.json#L35660) | 5061 | R00 · ConsumerReceipt · REV1设计夹具，NOT_RUN | 生产消费者回执由 WP10-14 接续 |
| [SOURCE::cc20531bdcc61959::line-5079](../../assessments/20261011/catalogs/operations.json#L35679) | 5079 | R01 · ReceiptCoordinateDomain · REV1设计夹具，NOT_RUN | 原坐标域、当前有效和排除区间及完整集合由本卡交付 |
| [SOURCE::cc20531bdcc61959::line-5130](../../assessments/20261011/catalogs/operations.json#L35698) | 5130 | R02 · ReceiptEffectiveScope · REV1设计夹具，NOT_RUN | 原坐标域、当前有效和排除区间及完整集合由本卡交付 |
| [SOURCE::cc20531bdcc61959::line-5166](../../assessments/20261011/catalogs/operations.json#L35717) | 5166 | R03 · ReceiptScopeSet · REV1设计夹具，NOT_RUN | 原坐标域、当前有效和排除区间及完整集合由本卡交付 |
| [SOURCE::cc20531bdcc61959::line-5198](../../assessments/20261011/catalogs/operations.json#L35736) | 5198 | R04 · OwnerRangeResolution · REV1设计夹具，NOT_RUN | 本卡按有权的专业更正及原 Stock 操作校验施用范围后继，实际 Owner 签发归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-5258](../../assessments/20261011/catalogs/operations.json#L35755) | 5258 | R05 · CorrectionInput · REV1设计夹具，NOT_RUN | 本卡按有权的专业更正及原 Stock 操作校验施用范围后继，实际 Owner 签发归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-5301](../../assessments/20261011/catalogs/operations.json#L35774) | 5301 | R06 · CorrectionView · REV1设计夹具，NOT_RUN | 本卡按有权的专业更正及原 Stock 操作校验施用范围后继，实际 Owner 签发归 WP10-14 |
| [SOURCE::cc20531bdcc61959::line-5368](../../assessments/20261011/catalogs/operations.json#L35793) | 5368 | R07 · ReceiptEffectiveScope · REV1设计夹具，NOT_RUN | 本卡保留有效集合及原实收量，质量后继仅在后续应用中改变商业验收 |
| [SOURCE::cc20531bdcc61959::line-5427](../../assessments/20261011/catalogs/operations.json#L35812) | 5427 | R08 · ReceiptScopeSet · REV1设计夹具，NOT_RUN | 本卡保留有效集合及原实收量，质量后继仅在后续应用中改变商业验收 |
| [SOURCE::cc20531bdcc61959::line-5464](../../assessments/20261011/catalogs/operations.json#L35831) | 5464 | R09 · AcceptanceView · REV1设计夹具，NOT_RUN | 质量原范围证明、版本化后继及商业应用归 WP09-03、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-5547](../../assessments/20261011/catalogs/operations.json#L35850) | 5547 | R10 · QualityScopeProof · REV1设计夹具，NOT_RUN | 质量原范围证明、版本化后继及商业应用归 WP09-03、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-5596](../../assessments/20261011/catalogs/operations.json#L35869) | 5596 | R11 · QualityNotice · REV1设计夹具，NOT_RUN | 质量原范围证明、版本化后继及商业应用归 WP09-03、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-5742](../../assessments/20261011/catalogs/operations.json#L35888) | 5742 | R12 · AcceptanceApply · REV1设计夹具，NOT_RUN | 质量原范围证明、版本化后继及商业应用归 WP09-03、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-5759](../../assessments/20261011/catalogs/operations.json#L35907) | 5759 | R13 · AcceptanceView · REV1设计夹具，NOT_RUN | 质量原范围证明、版本化后继及商业应用归 WP09-03、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-5853](../../assessments/20261011/catalogs/operations.json#L35926) | 5853 | R14 · PO.PoFulfillmentFact · REV1设计夹具，NOT_RUN | PO 实收与验收分别产出完整 Fact／Manifest，归 WP10-14、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-5938](../../assessments/20261011/catalogs/operations.json#L35945) | 5938 | R15 · ReceiptAllocationManifest · REV1设计夹具，NOT_RUN | PO 实收与验收分别产出完整 Fact／Manifest，归 WP10-14、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-6034](../../assessments/20261011/catalogs/operations.json#L35964) | 6034 | R16 · PO.PoFulfillmentFact · REV1设计夹具，NOT_RUN | PO 实收与验收分别产出完整 Fact／Manifest，归 WP10-14、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-6125](../../assessments/20261011/catalogs/operations.json#L35983) | 6125 | R17 · ReceiptAllocationManifest · REV1设计夹具，NOT_RUN | PO 实收与验收分别产出完整 Fact／Manifest，归 WP10-14、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-6221](../../assessments/20261011/catalogs/operations.json#L36002) | 6221 | R18 · HandoffBasis · REV1设计夹具，NOT_RUN | 完整修订 Handoff、MATCH 读门及最终采用归 WP07-07、WP14-06 |
| [SOURCE::cc20531bdcc61959::line-6400](../../assessments/20261011/catalogs/operations.json#L36021) | 6400 | 14.6.1 精确结果及恢复断言 | 本卡探针测试原坐标、范围守恒及原键，完整 REV1 原场景归 WP10-14、WP07-07 |
| [SOURCE::cc20531bdcc61959::line-6412](../../assessments/20261011/catalogs/operations.json#L36040) | 6412 | 15. 直接验收设计：全部NOT_RUN | 原验收目标保留 NOT_RUN，逐项提供者验证及剩余出口见上表 |
