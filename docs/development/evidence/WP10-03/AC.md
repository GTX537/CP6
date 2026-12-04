# 原验收、修订与责任出口

登记库存原规中 114 个 STK-TC、40 个 STK-REV1-TC 和 3 个 STK-COR-AC。第一列锚定原规行号。表内“实现/证据”说明本卡触及的条件；包含跨域后继的原例仍须在其采用卡按原输入复演。用例的实际执行结果以 DELIVERY 的源码树和 TRX 为准。

| 原 AC / 原规行 | 原问题 | 本卡实现或证据 | 整例状态 | 责任出口 |
| --- | --- | --- | --- | --- |
| STK-TC-001 · 7126 | 精确维度 | 库存清单、出生维度与已登记池写者拒绝维度串账；根与 LPN 等标识不生成额外数量。见 StockPostingManifestV1、StockPostingPoolWriterV1 和 StockQuantityPostingTests。 | 部分验证 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-002 · 7127 | 技术身份不漂移 | 跨站点移出后再用同根、不同技术版本或货主申请移回，库存拒绝。PLM 实际版本发布与查询为 WP14-07 和后续查询卡场景。 | 部分验证 | WP10-03 → WP14-07（真实 PLM 版本） |
| STK-TC-003 · 7128 | 未知和N/A | 来源计划须提供 KNOWN 版本或有据 NOT_APPLICABLE；新入库、退回采用各自质量依据。全专业用途的资格判定交 WP09-06、WP14-07。 | 部分验证 | WP10-03 → WP09-06、WP14-07（专业用途资格） |
| STK-TC-004 · 7129 | 单位隔离 | 物理池登记校验原单位与维度；数量与容量度量须有相应转换。不同单位的外部可见查询按后继查询卡验。 | 部分验证 | WP10-03 → WP10-04 → WP10-05（跨单位读取） |
| STK-TC-005 · 7130 | 小数边界 | 固定 8 位小数和 BigInteger 根坐标；最大坐标 1e-8 分割另见 StockMove_maximum_root_coordinates_preserve_one_eighth_decimal_unit。 | 部分验证 | WP10-03 → WP10-13，以收货原报文复验 13 位整数、8 位小数、超精度及指数串的外层错误码 |
| STK-TC-006 · 7131 | 串号单份 | 库存来源校验串号根为 1、其合法区间为 [0,1)。实物串号专业命令及既有序列号写者见 WRITERS。 | 部分验证 | WP10-03 → WP14-09（存量串号采用） |
| STK-TC-007 · 7132 | LPN不加倍 | 改变原根 LPN 泊位/身份被拒，原根数量保持；专业 HU 包装与查询留在后继带真实包装证据的场景。 | 部分验证 | WP10-03 → WP10-10、WP14-09（处理单元与原件） |
| STK-TC-008 · 7133 | 双端守恒 | 原 MOVE 的第二腿错误使母事务回滚；通用 MOVE 写两个原生流水并保存同根两腿。StockMove_source_target_write_failure_rolls_back_root_capacity_receipt_and_parent。 | 部分验证 | WP10-03 → WP10-10，以单据指定的 10 件及真实目的仓注入错误，复演后核双腿 |
| STK-TC-009 · 7134 | 位置不是来源身份 | 来源叶身份独立于库位，双端用真实仓库和库位查找；SPACE 的专业锚点／作业映射走 WP14-07。 | 部分验证 | WP10-03 → WP14-07（SPACE 真实映射） |
| STK-TC-010 · 7135 | 跨Site保留原身份 | StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 在不同仓、不同 Site 间移动并对比原出生站点及维度。原例的 10 件和 Claim 源范围组合待跨域调拨联验。 | 部分验证 | WP10-03 → WP10-10（有占用的正式跨站调拨） |
| STK-TC-011 · 7136 | 在途不双计 | 实际在途发出和接收分别记账；目的计划供给的正式并账仍属 WP10-10、WP14-05。 | 部分验证 | WP10-03 → WP10-10、WP14-05（任务与供给） |
| STK-TC-012 · 7137 | 真实差异负值 | 已解释过账不能以负余额补足根映射。实际外部 OUT15 的 OBSERVED／Suspense、book=-5 以及查询展示由专业事实接入与对账、投影接续。 | 部分验证 | WP10-03 → WP10-04 → WP10-05（外部观察与悬账投影） |
| STK-TC-013 · 7138 | 不启用负库开关 | 只接受合法来源及准确账腿，同一根逐段移库、在途、外发、消费、增减和退回。见 StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 与 StockQuantityPostingTests。 | 部分验证 | WP10-03 → WP10-13、WP10-19，对专业数量入口提交带 allowNegativeOverride 的原报文并核历史读权 |
| STK-TC-014 · 7139 | 缺初始化来源 | 只接受合法来源及准确账腿，同一根逐段移库、在途、外发、消费、增减和退回。见 StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 与 StockQuantityPostingTests。 | 部分验证 | WP10-03 → WP10-13，以 WMS-IN 复演未初始化仓位的写门与独立历史 GET |
| STK-TC-015 · 7140 | 一次占用 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-016 · 7141 | 部分背书 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-017 · 7142 | 新增背书 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-018 · 7143 | 分配选择不是占用 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-019 · 7144 | 自己的Claim消费 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-020 · 7145 | 不得偷用别人的份额 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-021 · 7146 | 分配分项 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-022 · 7147 | 精确释放 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-023 · 7148 | 冻结后释放 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-024 · 7149 | 同需求额度 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-025 · 7150 | RSV回写失败 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-026 · 7151 | 消费和释放竞争 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-027 · 7152 | 重绑定原子 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-028 · 7153 | 需求取消不删已耗 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 部分验证 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-029 · 7154 | 跨Owner重复容量 | 库存侧登记来源动作、原根上的占用与实际原生 RSV/UNRSV 流水。确切 Claim 的需求归属、正式上游回写由后续专业卡验收。见 StockControlRangesV1。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-07 |
| STK-TC-030 · 7155 | 缺QC不PASS | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-031 · 7156 | 显式免检 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-032 · 7157 | 并集重叠 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-033 · 7158 | 第二Hold完全重叠 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-034 · 7159 | 不能猜重叠 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-035 · 7160 | 部分判定越界 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-036 · 7161 | Quality首条早到 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-037 · 7162 | 判定重复 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-038 · 7163 | 同序异义 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-039 · 7164 | 跨流不比大小 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-040 · 7165 | 应用与发货竞争 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-041 · 7166 | 已外发部分 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-042 · 7167 | 只解自己的Hold | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-043 · 7168 | 盘点冻结两端 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-044 · 7169 | 字符串不能豁免 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-045 · 7170 | 新根命中位置控制 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-046 · 7171 | 失效时点 | 收入默认待检；显式质量依据、当前已登记 Hold 和选段在数量决定点核对。见 StockReceiptQualityPostgreSqlTests 和 StockQuantityControlV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-047 · 7172 | 两层唯一 | 两个传输键和命令键均查回一份数量原件；双连接实测竞争共享余额和额度。独立操作者共收 100 的完整组合未按原输入复演。 | 部分验证 | WP10-03 → WP10-13、WP14-08（跨操作者收货） |
| STK-TC-048 · 7173 | 同请求异内容 | 不可读异体与缺键同体 404；读权恢复后同键异体冲突。实际 RMA、处置、冲正及来源重放各有定向用例。 | 部分验证 | WP10-03 → WP10-13，专业来源接入时核原命令改计划或数量的对外错误码 |
| STK-TC-049 · 7174 | 同业务异内容 | 同一个权威来源变化数量时返回 SAME_KEY_DIFFERENT_PAYLOAD，未增加额度使用或数量效果。 | 部分验证 | WP10-03 → WP10-13，核同业务换命令并改版本的对外错误码和原效果数 |
| STK-TC-050 · 7175 | 累计源额度 | 按不可变额度标识归并整批、历史及并发写入。双连接竞争与整批第二笔超额测试见 StockPostingSourcesPostgreSqlTests。 | 部分验证 | WP10-03 → WP10-13，以两次真实分批收货复演额度 100 及 60、50、40 三个请求 |
| STK-TC-051 · 7176 | 根ID后分配 | 库存根在已取得来源和额度门之后分配；经证实的同业务换键查回原根。 | 部分验证 | WP10-03 → WP10-13，以两个操作员的正式预检复核临时计划、唯一正式根和摘要 |
| STK-TC-052 · 7177 | 跨行重复跨度 | 跨行及行内重复根区间先拒绝整份清单；库存作用按半开区间复核原位置。 | 部分验证 | WP10-03 → WP10-10，以已批准调拨的两行相同 [0,10) 跨度复验整单拒绝 |
| STK-TC-053 · 7178 | 提交前崩溃 | 真实 RMA 在 Stock 写入之后失效，同事务撤回库存、入库、根及源使用；同键重试只新增一次。 | 部分验证 | WP10-03 → WP10-13，在来源持久受理后注入库存写中断，复核母命令及精确续作 |
| STK-TC-054 · 7179 | 提交后丢响应 | 真正 COMMIT 后注入回包丢失，按旧命令查回，同体重试后 outbox 和实际库存没有再次变化。 | 原输入已复演 | WP10-03 |
| STK-TC-055 · 7180 | 无法确认提交 | 已走原生 COMMIT 未知和原键恢复；回查数据库持续不可用的跨域运维场景走 WP14-08。 | 部分验证 | WP10-03 → WP14-08（跨域回查持续不可用） |
| STK-TC-056 · 7181 | Source收尾失败 | 本地 outbox 与原回执同时持久；真实 Finance/MES/Shipping 回写失败和各自可见状态归 WP11-35、WP14-05、WP10-19。 | 部分验证 | WP10-03 → WP10-19、WP11-35、WP14-05（各消费方） |
| STK-TC-057 · 7182 | 线边标准链 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 后继整例未运行 | WP10-03 → WP14-05 |
| STK-TC-058 · 7183 | 反冲同源重复 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 部分验证 | WP10-03 → WP14-05 |
| STK-TC-059 · 7184 | 同产品不同真实消费 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 部分验证 | WP10-03 → WP14-05 |
| STK-TC-060 · 7185 | 超大原子组 | 按 501 行、跨行 2001 段及超 2MiB 三组输入实测整组 413。 | 原输入已复演 | WP10-03 |
| STK-TC-061 · 7186 | 禁止直接编辑 | 登记池的无业务流水直接数量修改由 PostgreSQL 的延迟约束拒绝；旧无登记对象保持原合同。 | 部分验证 | WP10-03 → WP14-09，用正式运行角色与真实渠道复核原生数量写门及权限 |
| STK-TC-062 · 7187 | 在途接收过量 | 只接受合法来源及准确账腿，同一根逐段移库、在途、外发、消费、增减和退回。见 StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 与 StockQuantityPostingTests。 | 部分验证 | WP10-03 → WP10-10 → WP10-11，以真实在途责任人双连接从 10 件中各申请接收 8 件 |
| STK-TC-063 · 7188 | 截止向量一致 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-064 · 7189 | Known与Restated | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-065 · 7190 | 时间不作全局序 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-066 · 7191 | 历史源缺口 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-067 · 7192 | 分页权限 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-068 · 7193 | 混单位导出 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-069 · 7194 | 读模型竞争 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-070 · 7195 | 源头先变投影后变 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-071 · 7196 | 查询不造事实 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-072 · 7197 | PLANNED不假未来 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-073 · 7198 | 历史失权 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 部分验证 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-074 · 7199 | CSV防公式 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-075 · 7200 | 下载再授权 | 库存提供原生流水序列、账组和原回执。历史读取、导出、分页和跨时点重算由下游读模型验收。 | 后继整例未运行 | WP10-03 → WP10-04 → WP10-05 |
| STK-TC-076 · 7201 | 错误收货部分逆向 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-077 · 7202 | 已耗后继 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-078 · 7203 | 串号已后继 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-079 · 7204 | 两冲正重叠 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-080 · 7205 | 多腿不能选一腿 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-081 · 7206 | Claim逆向缺据 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-082 · 7207 | 正确Claim逆向 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-083 · 7208 | 源预算不自动重开 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-084 · 7209 | 批准不等应用 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-085 · 7210 | 候选修改 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-086 · 7211 | 真退货 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-087 · 7212 | 原位被停用 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-088 · 7213 | 冲正commit响应丢失 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-089 · 7214 | 对账不任意余额 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-090 · 7215 | Suspense正确重分类 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-091 · 7216 | 错事实与难解释不同 | 已登记 RMA 处置与冲正按原腿和原范围共同提交。通用解析合同固定组、原单位和已用范围。见 ReturnCorrectionStockV1、StockQuantityContinuationV1。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-092 · 7217 | 技术通知不移库 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 后继整例未运行 | WP10-03 → WP14-07 |
| STK-TC-093 · 7218 | 试制非普通供给 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 后继整例未运行 | WP10-03 → WP14-07 |
| STK-TC-094 · 7219 | 独立当前限制 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 后继整例未运行 | WP10-03 → WP14-07 |
| STK-TC-095 · 7220 | 禁止三扩展偷启 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 后继整例未运行 | WP10-03 → WP14-07 |
| STK-TC-096 · 7221 | 归档不阻正常设计 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 后继整例未运行 | WP10-03 → WP14-07 |
| STK-TC-097 · 7222 | 工单完成不等入库 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 后继整例未运行 | WP10-03 → WP14-05 |
| STK-TC-098 · 7223 | 资产不由仓位决定 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 后继整例未运行 | WP10-03 → WP14-07 |
| STK-TC-099 · 7224 | Guard首包应答丢失 | 保留登记库位、指标与真实资源合并，库存门锁住空库位容量谓词。跨阶段停用和解除由原 Guard Owner 验收。 | 部分验证 | WP10-03 → WP10-04 → WP10-06 |
| STK-TC-100 · 7225 | 准备和新写竞争 | 保留登记库位、指标与真实资源合并，库存门锁住空库位容量谓词。跨阶段停用和解除由原 Guard Owner 验收。 | 部分验证 | WP10-03 → WP10-04 → WP10-06 |
| STK-TC-101 · 7226 | 先取消墓碑 | 保留登记库位、指标与真实资源合并，库存门锁住空库位容量谓词。跨阶段停用和解除由原 Guard Owner 验收。 | 部分验证 | WP10-03 → WP10-04 → WP10-06 |
| STK-TC-102 · 7227 | 已成功不能NO_EFFECT | 保留登记库位、指标与真实资源合并，库存门锁住空库位容量谓词。跨阶段停用和解除由原 Guard Owner 验收。 | 部分验证 | WP10-03 → WP10-04 → WP10-06 |
| STK-TC-103 · 7228 | 恢复不能解新控 | 保留登记库位、指标与真实资源合并，库存门锁住空库位容量谓词。跨阶段停用和解除由原 Guard Owner 验收。 | 部分验证 | WP10-03 → WP10-04 → WP10-06 |
| STK-TC-104 · 7229 | 容量跨产品竞争 | 复用 WP10-02 已按原输入运行的跨产品容量竞争，在本卡最终回归筛选内重新运行 StockMove_two_products_in_different_pools_compete_for_one_location_metric。 | 原输入已复演 | WP10-03 |
| STK-TC-105 · 7230 | 容量义务去重 | 实存 60、同谱系未收 40，收 10 后实存 70／未收 30，总占用 100。相同任务/IN 份额只记一次。使用真实容量与库存服务、模拟上游委托。 | 原输入已复演 | WP10-03 → WP10-13（正式入库义务来源） |
| STK-TC-106 · 7231 | 同源不同流同号 | 收件续办绑定 Owner、类型、流、目标、epoch、序号和原语义。下游质量应用验收缺口接续与完整快照。 | 部分验证 | WP10-03 → WP10-04 |
| STK-TC-107 · 7232 | 完整快照跨缺口 | 收件续办绑定 Owner、类型、流、目标、epoch、序号和原语义。下游质量应用验收缺口接续与完整快照。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-TC-108 · 7233 | 真实Writer隔离 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 部分验证 | WP10-03 → WP14-09 |
| STK-TC-109 · 7234 | 库存事务与来源权限 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 部分验证 | WP10-03 → WP14-08 |
| STK-TC-110 · 7235 | 合法机器与用户撤权 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 部分验证 | WP10-03 → WP14-08 |
| STK-TC-111 · 7236 | 消费者只收到 | 同事务库存原件及事件可供消费者恢复；Finance/MES/Planning 分别 RECEIVED/APPLIED/UNKNOWN 的真实展示交 WP11-35、WP14-05、WP14-08。 | 后继整例未运行 | WP10-03 → WP11-35、WP14-05、WP14-08（各自状态展示） |
| STK-TC-112 · 7237 | 确定拒绝后来条件好 | 模拟来源的持久终局拒绝生成零效果原件；移除该拒绝条件、换合法命令键后仍返回原 REJECTED，数量和已过账事件数不变。 | 原输入已复演 | WP10-03 |
| STK-TC-113 · 7238 | 封闭与旧worker竞争 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 部分验证 | WP10-03 → WP14-08 |
| STK-TC-114 · 7239 | 传输重投不重复业务 | 提供同事务的库存原件、原始来源和读门；该行业务链路由后续采用卡运行其原输入及后继。 | 部分验证 | WP10-03 → WP14-08 |
| STK-REV1-TC-001 · 7249 | 父子来源不符 | 清单父身份绑定原请求，行身份绑定签发 part。Receipt_binds_both_sides_of_every_source_leaf_and_preserves_business_line_order 验六字段不匹配。已有收货记录或额度余量不豁免该检查。 | 部分验证 | WP10-03 → WP10-13，以真实 WMS-IN 两层来源 E1／E2 复核错误码、登记及剩余额度 |
| STK-REV1-TC-002 · 7250 | 执行种类与动作错配 | 用 SHIP/MOVE、RETURN/RECEIVE、ADJUSTMENT/RECEIVE 三种错误组合实测 ACTION_KIND_MISMATCH。 | 原输入已复演 | WP10-03 |
| STK-REV1-TC-003 · 7251 | 叶重复包装 | 真实库存过账分别验证有据整组别名返回原收货、改变数量返回冲突；独立来源交叉认领同一叶被拒。 | 原输入已复演 | WP10-03 |
| STK-REV1-TC-004 · 7252 | 真正分批有效 | 不同 leaf 可按同一个额度的准确余量分别过账；来源总量用 numeric(21,8) 合并。双连接额度案见 StockPostingSourcesPostgreSqlTests。 | 部分验证 | WP10-03 → WP10-13，带两个来源发生的实际分批，按 20＋20 和额度 100 复验 |
| STK-REV1-TC-005 · 7253 | 同Action异内容 | 动作冻结原件、目标和逐段预算。见 StockPosting_control_source_exact_claim_hold_transitions_and_cas 与 StockPosting_second_batch_overdraw_and_native_rollback_leave_no_original_or_source_usage。 | 部分验证 | WP10-03 → WP10-04，按专业释放动作原版本复核对外冲突及一次释放 |
| STK-REV1-TC-006 · 7254 | 动作重试不消费后继 | 动作冻结原件、目标和逐段预算。见 StockPosting_control_source_exact_claim_hold_transitions_and_cas 与 StockPosting_second_batch_overdraw_and_native_rollback_leave_no_original_or_source_usage。 | 部分验证 | WP10-03 → WP10-04，按原 Claim／Pool 版本及原稿重放，核 OpenBacked 与 Free 数值 |
| STK-REV1-TC-007 · 7255 | 非Posting冻存 | 动作冻结原件、目标和逐段预算。见 StockPosting_control_source_exact_claim_hold_transitions_and_cas 与 StockPosting_second_batch_overdraw_and_native_rollback_leave_no_original_or_source_usage。 | 部分验证 | WP10-03 → WP10-04，分别从专业 Claim、Hold 与纠正入口核原冻结体和自然键 |
| STK-REV1-TC-008 · 7256 | 同批累计预算 | 一个批次同额度的多行一并计量，后段不足不留原件或消费；双连接争同额度另验。 | 部分验证 | WP10-03 → WP10-13，按真实收货行与同一个额度重放原 60／50 清单 |
| STK-REV1-TC-009 · 7257 | 无operationId查未观察 | 按来源或原 command 查回终态。明确关闭和已提交共享占键，旧工作不重执。见 StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 和 RmaPhysical_two_connections_serialize_range_registration_and_commit_versus_seal。 | 部分验证 | WP10-03 → WP10-13、WP14-08，以真实发送器在观察前断连，核来源状态和操作键 |
| STK-REV1-TC-010 · 7258 | 索引不可用 | 按来源或原 command 查回终态。明确关闭和已提交共享占键，旧工作不重执。见 StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 和 RmaPhysical_two_connections_serialize_range_registration_and_commit_versus_seal。 | 部分验证 | WP10-03 → WP14-08，令来源接收方保留索引不可用，核 UNAVAILABLE 与原键 |
| STK-REV1-TC-011 · 7259 | 封闭先赢 | 原封闭键查回原墓碑；落定后新的过账尝试 410，没有实际库存或额度消费。RMA 与 REP 原有封闭/过账争用还有双连接回归。 | 部分验证 | WP10-03 → WP10-13、WP14-08，以实际来源准备和派发并发复演封闭先赢 |
| STK-REV1-TC-012 · 7260 | 提交先赢 | 按来源或原 command 查回终态。明确关闭和已提交共享占键，旧工作不重执。见 StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 和 RmaPhysical_two_connections_serialize_range_registration_and_commit_versus_seal。 | 部分验证 | WP10-03 → WP10-13、WP14-08，以来源发送器先丢确认再关闭并查原件 |
| STK-REV1-TC-013 · 7261 | 非法封闭 | 独立 operation.seal 权及权威闭合证明分别校验，未获准不插墓碑。原成功意图只能读回原成功。 | 部分验证 | WP10-03 → WP10-13，复演持其他来源单据定位符的用户请求关闭 |
| STK-REV1-TC-014 · 7262 | 旧worker与别名 | 按来源或原 command 查回终态。明确关闭和已提交共享占键，旧工作不重执。见 StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 和 RmaPhysical_two_connections_serialize_range_registration_and_commit_versus_seal。 | 部分验证 | WP10-03 → WP14-08，真实旧 epoch、封闭操作与传输别名同时争同一来源 |
| STK-REV1-TC-015 · 7263 | 已接收实际证据保留 | 按来源或原 command 查回终态。明确关闭和已提交共享占键，旧工作不重执。见 StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 和 RmaPhysical_two_connections_serialize_range_registration_and_commit_versus_seal。 | 后继整例未运行 | WP10-03 → WP14-08，按总控 2026-12-04 裁定复验跨域消息、竞态撤权与 UNKNOWN 恢复 |
| STK-REV1-TC-016 · 7264 | 封闭仍不确定 | 按来源或原 command 查回终态。明确关闭和已提交共享占键，旧工作不重执。见 StockPosting_authorized_source_all_legs_retry_same_intent_and_original_with_native_outbox 和 RmaPhysical_two_connections_serialize_range_registration_and_commit_versus_seal。 | 部分验证 | WP10-03 → WP14-08，按来源收发链注入锁等待或提交后读不到确定状态 |
| STK-REV1-TC-017 · 7265 | 先QC后Root | 提供 CanonicalInbox 续办键、受控别名与原结果读门。质量使用与实收同事务。专业质量状态机与调度在对应下游复演。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-REV1-TC-018 · 7266 | GAP补前驱 | 提供 CanonicalInbox 续办键、受控别名与原结果读门。质量使用与实收同事务。专业质量状态机与调度在对应下游复演。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-REV1-TC-019 · 7267 | 启动恢复 | 提供 CanonicalInbox 续办键、受控别名与原结果读门。质量使用与实收同事务。专业质量状态机与调度在对应下游复演。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-REV1-TC-020 · 7268 | 多worker与重传 | 提供 CanonicalInbox 续办键、受控别名与原结果读门。质量使用与实收同事务。专业质量状态机与调度在对应下游复演。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-REV1-TC-021 · 7269 | 接收与处理分层 | 提供 CanonicalInbox 续办键、受控别名与原结果读门。质量使用与实收同事务。专业质量状态机与调度在对应下游复演。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-REV1-TC-022 · 7270 | 权限中途撤销 | 提供 CanonicalInbox 续办键、受控别名与原结果读门。质量使用与实收同事务。专业质量状态机与调度在对应下游复演。 | 部分验证 | WP10-03 → WP10-04 |
| STK-REV1-TC-023 · 7271 | 同序异义与双入口 | 提供 CanonicalInbox 续办键、受控别名与原结果读门。质量使用与实收同事务。专业质量状态机与调度在对应下游复演。 | 部分验证 | WP10-03 → WP10-04 |
| STK-REV1-TC-024 · 7272 | 等待期间已经外发 | 提供 CanonicalInbox 续办键、受控别名与原结果读门。质量使用与实收同事务。专业质量状态机与调度在对应下游复演。 | 后继整例未运行 | WP10-03 → WP10-04 |
| STK-REV1-TC-025 · 7273 | 有据未收转化 | 实存 60、同谱系未收 40，收 10 后实存 70／未收 30，总占用 100。相同任务/IN 份额只记一次。使用真实容量与库存服务、模拟上游委托。 | 原输入已复演 | WP10-03 → WP10-13、WP14-04（正式入库义务） |
| STK-REV1-TC-026 · 7274 | 真正独立新增 | 总占用 100，独立新增 10。上限 105 拒绝且两侧原件回滚；上限 110 时增加 10 实存，原义务未被抵扣。 | 原输入已复演 | WP10-03 → WP10-13、WP14-04（正式入库义务） |
| STK-REV1-TC-027 · 7275 | Task/IN别名 | 先将任务与 IN 名称绑定同一个未收份额。实收重放同一原件，未收只扣一次，回执指向相同容量原件。 | 部分验证 | WP10-03 → WP10-13、WP14-04（正式入库义务） |
| STK-REV1-TC-028 · 7276 | 原份额不可再用 | 容量服务保存已消费的准确范围；Capacity_realization_consumes_exact_obligation_once_and_aliases_never_add_quantity 复核原份额的重复使用。 | 部分验证 | WP10-03 → WP10-13、WP14-04（正式入库义务） |
| STK-REV1-TC-029 · 7277 | Unknown不等None | 库位存在已登记容量域，来源未提供完整关系时 STOCK_CAPACITY_SOURCE_REQUIRED；同一事务无新增原件或数量。 | 部分验证 | WP10-03 → WP10-13、WP14-04（正式入库义务） |
| STK-REV1-TC-030 · 7278 | 关联语义变化 | 业务键比较包含关系、容量域、转换与准确区间。真实源方发布关系后继交 WP10-13。 | 部分验证 | WP10-03 → WP10-13、WP14-04（正式入库义务） |
| STK-REV1-TC-031 · 7279 | 计量对应 | 实际数量 10 EA 与度量 5 KG 用 1:2 精确证明；把 10 直接记为容量值会拒绝。 | 部分验证 | WP10-03 → WP10-13、WP14-04（正式入库义务） |
| STK-REV1-TC-032 · 7280 | 联合回滚 | 库存根和容量份额已写入后注入最终准入失败，两侧及原件回滚。丢确认按原命令恢复另有真实注入用例。 | 部分验证 | WP10-03 → WP10-13、WP14-04（正式入库义务） |
| STK-REV1-TC-033 · 7281 | MOVE部分成组 | 对账合同绑定实际事实、组的全部原腿、原申报单位区间及映射。见 StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping；专业悬账账本采用由 WP10-04 验收。 | 部分验证 | WP10-03 → WP10-04 |
| STK-REV1-TC-034 · 7282 | 不准只解一腿 | 对账合同绑定实际事实、组的全部原腿、原申报单位区间及映射。见 StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping；专业悬账账本采用由 WP10-04 验收。 | 部分验证 | WP10-03 → WP10-04 |
| STK-REV1-TC-035 · 7283 | 同地点也分原腿 | 对账合同绑定实际事实、组的全部原腿、原申报单位区间及映射。见 StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping；专业悬账账本采用由 WP10-04 验收。 | 部分验证 | WP10-03 → WP10-04 |
| STK-REV1-TC-036 · 7284 | 解决范围重叠 | 对账合同绑定实际事实、组的全部原腿、原申报单位区间及映射。见 StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping；专业悬账账本采用由 WP10-04 验收。 | 部分验证 | WP10-03 → WP10-04 |
| STK-REV1-TC-037 · 7285 | 原单位预算 | 对账合同绑定实际事实、组的全部原腿、原申报单位区间及映射。见 StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping；专业悬账账本采用由 WP10-04 验收。 | 部分验证 | WP10-03 → WP10-04 |
| STK-REV1-TC-038 · 7286 | 已入账别名 | 对账合同绑定实际事实、组的全部原腿、原申报单位区间及映射。见 StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping；专业悬账账本采用由 WP10-04 验收。 | 部分验证 | WP10-03 → WP10-04 |
| STK-REV1-TC-039 · 7287 | 部分认账占源预算 | 对账合同绑定实际事实、组的全部原腿、原申报单位区间及映射。见 StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping；专业悬账账本采用由 WP10-04 验收。 | 部分验证 | WP10-03 → WP10-04 |
| STK-REV1-TC-040 · 7288 | 零净差不闭环 | 对账合同绑定实际事实、组的全部原腿、原申报单位区间及映射。见 StockPosting_resolution_original_unit_groups_and_inbox_resume_canonical_mapping；专业悬账账本采用由 WP10-04 验收。 | 部分验证 | WP10-03 → WP10-04 |
| STK-COR-AC-01 · 7424 | 构造SourceActionDefinition时writeKind=CORRECTION_APPLY/POSTING/SOURCE_APPLICATION | 动作定义只允许八种 Claim / Hold 类型，其他来源由其专门入口签发。 | 原输入已复演 | WP10-03 |
| STK-COR-AC-02 · 7425 | 有operation.read但无operation.seal，携合法locator/digest尝试SO03a | 库存封闭核对独立关闭权及来源闭合证明。 | 原输入已复演 | WP10-03 |
| STK-COR-AC-03 · 7426 | 有stock.receipt.ingest但无stock.source.resume，或resume时改正文/Target/Sequence | 收件续办核对 source.resume、原件摘要、目标流与 epoch。 | 部分验证 | WP10-03 → WP10-04、WP14-08，按来源应用真实角色与流历元复核 resume 的专业错误及 CanonicalInbox |

## 必需修订

依据原目录及 WP10-02 的修订登记继续核对。采用方和直接依赖边见 DELIVERY。

| 修订 ID | 本卡承接 | 后续专业采用 |
| --- | --- | --- |
| DR-COM-RETURN-CHILD-ALLOWANCE-QUANTITY::AC-W5-COM-03-R | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-06 |
| DR-OPS-IF-003::OPS-IF-003-POS | 复用原组合执行器。来源消费、根片段、原生余额、原件与证据同一事务。 | WP10-03 |
| DR-OPS-IF-003::OPS-IF-003-NEG | 复用原组合执行器。来源消费、根片段、原生余额、原件与证据同一事务。 | WP10-03 |
| DR-OPS-IF-005::OPS-IF-005-POS | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-08 |
| DR-OPS-IF-005::OPS-IF-005-NEG | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-08 |
| DR-OPS-IF-010::OPS-IF-010-POS | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-05 |
| DR-OPS-IF-010::OPS-IF-010-NEG | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-05 |
| DR-OPS-IF-011::OPS-IF-011-POS | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-05 |
| DR-OPS-IF-011::OPS-IF-011-NEG | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-05 |
| DR-COM-RETURN-CURRENT-KNOWLEDGE-CUT::COM-RETURN-CURRENT-KNOWLEDGE-CUT-POS | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-06 |
| DR-COM-RETURN-CURRENT-KNOWLEDGE-CUT::COM-RETURN-CURRENT-KNOWLEDGE-CUT-NEG | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-06 |
| DR-COM-RETURN-H31-COMPOSITE-RESOURCES::COM-RETURN-H31-COMPOSITE-RESOURCES-POS | 复用原组合执行器。来源消费、根片段、原生余额、原件与证据同一事务。 | WP10-03 |
| DR-COM-RETURN-H31-COMPOSITE-RESOURCES::COM-RETURN-H31-COMPOSITE-RESOURCES-NEG | 复用原组合执行器。来源消费、根片段、原生余额、原件与证据同一事务。 | WP10-03 |
| DR-OPS-IF-043::OPS-IF-043-POS | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-05 |
| DR-OPS-IF-043::OPS-IF-043-NEG | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-05 |
| DR-OPS-IF-044::OPS-IF-044-POS | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-05 |
| DR-OPS-IF-044::OPS-IF-044-NEG | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-05 |
| DR-COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION::COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION-POS | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-04 |
| DR-COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION::COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION-NEG | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-04 |
| DR-OPS-IF-014::OPS-IF-014-POS | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-04 |
| DR-OPS-IF-014::OPS-IF-014-NEG | 提供数量根、原始消费和本地回执；保留专业 Owner 的原合同与时序。 | WP14-04 |
