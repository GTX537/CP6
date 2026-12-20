# WP11-36 原验收与修订对照

[原目录](../../assessments/20261011/catalogs/commercial-finance.json) 的 /targets/21/cases 按下标排列，修订取自 [roadmap](../../roadmap.json) 中以 FIN-INV-01 为消费者的全部 18 项。下列字母见 [证据索引](DELIVERY.md)。实测指本卡列出的行为。相同语义用隔离数据验证，未把原档整套静态向量或跨域场景记为通过。前置复用限定于 #1489 已交付的收货段，详见 [原交付](../WP11-35/DELIVERY.md)。

|下标|原 ID|状态、依据与未覆盖范围|
|---:|---|---|
|0|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-01`|实测 F 原键重放，R 收货不重记|
|1|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-02`|实测 F 改引用冲突，R 原绑定|
|2|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-03`|实测 A 并发防重，R 双命令收敛|
|3|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-04`|实测 F 丢回包后冷查|
|4|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-05`|实测 F、V 未知先查原件|
|5|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-06`|实测 I 后继版本，R 权属失效及期间门|
|6|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-07`|实测 Z 暂估和合法零分离|
|7|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-08`|实测 Z 无价无据不计零|
|8|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-09`|实测 X、U 原单位、换算、原值和尾差|
|9|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-10`|实测 V 计量状态与原件，冲正留 WP11-44|
|10|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-11`|实测 F 最终撤权与跨范围|
|11|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-01-12`|实测 F 同事务效果、审计、回执和出站|
|12|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-01`|实测 F 原键重放，R 收货不重记|
|13|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-02`|实测 F 改引用冲突，R 原绑定|
|14|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-03`|实测 A 并发防重，R 双命令收敛|
|15|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-04`|实测 F 丢回包后冷查|
|16|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-05`|实测 F、V 未知先查原件|
|17|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-06`|实测 I 后继版本，R 权属失效及期间门|
|18|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-07`|实测 Z 暂估和合法零分离|
|19|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-08`|实测 Z 无价无据不计零|
|20|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-09`|实测 X、U 原单位、换算、原值和尾差|
|21|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-10`|实测 V 计量状态与原件，冲正留 WP11-44|
|22|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-11`|实测 F 最终撤权与跨范围|
|23|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-02-12`|实测 F 同事务效果、审计、回执和出站|
|24|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-01`|共用计量段实测 F 原键重放，R 收货不重记，本 SPEC 整例未运行，WP11-37|
|25|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-02`|共用计量段实测 F 改引用冲突，R 原绑定，本 SPEC 整例未运行，WP11-37|
|26|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-03`|共用计量段实测 A 并发防重，R 双命令收敛，本 SPEC 整例未运行，WP11-37|
|27|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-04`|共用计量段实测 F 丢回包后冷查，本 SPEC 整例未运行，WP11-37|
|28|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-05`|共用计量段实测 F、V 未知先查原件，本 SPEC 整例未运行，WP11-37|
|29|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-06`|共用计量段实测 I 后继版本，R 权属失效及期间门，本 SPEC 整例未运行，WP11-37|
|30|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-07`|共用计量段实测 Z 暂估和合法零分离，本 SPEC 整例未运行，WP11-37|
|31|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-08`|共用计量段实测 Z 无价无据不计零，本 SPEC 整例未运行，WP11-37|
|32|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-09`|共用计量段实测 X、U 原单位、换算、原值和尾差，本 SPEC 整例未运行，WP11-37|
|33|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-10`|共用计量段实测 V 计量状态与原件，冲正留 WP11-44，本 SPEC 整例未运行，WP11-37|
|34|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-11`|共用计量段实测 F 最终撤权与跨范围，本 SPEC 整例未运行，WP11-37|
|35|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-03-12`|共用计量段实测 F 同事务效果、审计、回执和出站，本 SPEC 整例未运行，WP11-37|
|36|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-01`|共用计量段实测 F 原键重放，R 收货不重记，本 SPEC 整例未运行，WP11-38|
|37|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-02`|共用计量段实测 F 改引用冲突，R 原绑定，本 SPEC 整例未运行，WP11-38|
|38|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-03`|共用计量段实测 A 并发防重，R 双命令收敛，本 SPEC 整例未运行，WP11-38|
|39|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-04`|共用计量段实测 F 丢回包后冷查，本 SPEC 整例未运行，WP11-38|
|40|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-05`|共用计量段实测 F、V 未知先查原件，本 SPEC 整例未运行，WP11-38|
|41|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-06`|共用计量段实测 I 后继版本，R 权属失效及期间门，本 SPEC 整例未运行，WP11-38|
|42|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-07`|共用计量段实测 Z 暂估和合法零分离，本 SPEC 整例未运行，WP11-38|
|43|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-08`|共用计量段实测 Z 无价无据不计零，本 SPEC 整例未运行，WP11-38|
|44|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-09`|共用计量段实测 X、U 原单位、换算、原值和尾差，本 SPEC 整例未运行，WP11-38|
|45|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-10`|共用计量段实测 V 计量状态与原件，冲正留 WP11-44，本 SPEC 整例未运行，WP11-38|
|46|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-11`|共用计量段实测 F 最终撤权与跨范围，本 SPEC 整例未运行，WP11-38|
|47|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-04-12`|共用计量段实测 F 同事务效果、审计、回执和出站，本 SPEC 整例未运行，WP11-38|
|48|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-01`|共用计量段实测 F 原键重放，R 收货不重记，本 SPEC 整例未运行，WP11-43|
|49|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-02`|共用计量段实测 F 改引用冲突，R 原绑定，本 SPEC 整例未运行，WP11-43|
|50|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-03`|共用计量段实测 A 并发防重，R 双命令收敛，本 SPEC 整例未运行，WP11-43|
|51|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-04`|共用计量段实测 F 丢回包后冷查，本 SPEC 整例未运行，WP11-43|
|52|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-05`|共用计量段实测 F、V 未知先查原件，本 SPEC 整例未运行，WP11-43|
|53|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-06`|共用计量段实测 I 后继版本，R 权属失效及期间门，本 SPEC 整例未运行，WP11-43|
|54|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-07`|共用计量段实测 Z 暂估和合法零分离，本 SPEC 整例未运行，WP11-43|
|55|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-08`|共用计量段实测 Z 无价无据不计零，本 SPEC 整例未运行，WP11-43|
|56|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-09`|共用计量段实测 X、U 原单位、换算、原值和尾差，本 SPEC 整例未运行，WP11-43|
|57|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-10`|共用计量段实测 V 计量状态与原件，冲正留 WP11-44，本 SPEC 整例未运行，WP11-43|
|58|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-11`|共用计量段实测 F 最终撤权与跨范围，本 SPEC 整例未运行，WP11-43|
|59|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-05-12`|共用计量段实测 F 同事务效果、审计、回执和出站，本 SPEC 整例未运行，WP11-43|
|60|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-01`|共用计量段实测 F 原键重放，R 收货不重记，本 SPEC 整例未运行，WP11-45|
|61|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-02`|共用计量段实测 F 改引用冲突，R 原绑定，本 SPEC 整例未运行，WP11-45|
|62|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-03`|共用计量段实测 A 并发防重，R 双命令收敛，本 SPEC 整例未运行，WP11-45|
|63|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-04`|共用计量段实测 F 丢回包后冷查，本 SPEC 整例未运行，WP11-45|
|64|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-05`|共用计量段实测 F、V 未知先查原件，本 SPEC 整例未运行，WP11-45|
|65|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-06`|共用计量段实测 I 后继版本，R 权属失效及期间门，本 SPEC 整例未运行，WP11-45|
|66|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-07`|共用计量段实测 Z 暂估和合法零分离，本 SPEC 整例未运行，WP11-45|
|67|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-08`|共用计量段实测 Z 无价无据不计零，本 SPEC 整例未运行，WP11-45|
|68|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-09`|共用计量段实测 X、U 原单位、换算、原值和尾差，本 SPEC 整例未运行，WP11-45|
|69|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-10`|共用计量段实测 V 计量状态与原件，冲正留 WP11-44，本 SPEC 整例未运行，WP11-45|
|70|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-11`|共用计量段实测 F 最终撤权与跨范围，本 SPEC 整例未运行，WP11-45|
|71|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-06-12`|共用计量段实测 F 同事务效果、审计、回执和出站，本 SPEC 整例未运行，WP11-45|
|72|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X01`|逐行保留六组原编号，整例未运行，WP11-45|
|73|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X02`|未运行发货与应收链，WP11-38|
|74|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X03`|复用 R 收货一次，清算未运行，WP11-37|
|75|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X04`|未运行成本采用，WP11-43|
|76|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X05`|未运行 H30，WP11-63|
|77|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X06`|未运行退货与退款，WP11-44、WP14-06|
|78|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X07`|未运行 GL 各腿，WP11-43/44/45|
|79|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X08`|实测 R 60 × 5，未运行 C03，WP11-37|
|80|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X09`|实测 X 取层、Z 待定，未运行真实发货链，WP11-38|
|81|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X10`|未运行成本结果采用，WP11-43|
|82|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X11`|未运行发退货连续链，WP11-38/44|
|83|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X12`|未运行收退货连续链，WP11-37/44|
|84|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X13`|复用并回归 R 权属与实际到货|
|85|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X14`|实测 U、X、S、I 精度、单位与汇率|
|86|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X15`|复用 B 旧桥，切换留 WP14-09|
|87|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X16`|实测 F、R 当前与历史分离|
|88|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X17`|实测 F 后版重查同一业务效果，稳定键不含政策|
|89|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X18`|实测 F 标记待更正，后继写入留 WP11-44|
|90|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X19`|实测 F、X 稳定前缀和消耗|
|91|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X20`|实测 A、U、P 精确池与空池|
|92|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X21`|实测 S、X 标准与独立差异|
|93|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X22`|实测 I、X 份额全集与拒绝|
|94|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X23`|实测 Z、I、X 负库存三分支|
|95|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X24`|实测 Z、R 四种缺值政策|
|96|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X25`|未运行对账，WP11-45|
|97|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X26`|复用 WP02-13/13b 租约，未重演接管，WP11-45、WP14-09|
|98|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X27`|未运行会计腿续办，WP11-43/45|
|99|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X28`|实测 F、A 原生连接整笔回滚、提交和重试|
|100|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X29`|实测 F、R 真实 GR、Stock、C01、C02，不增上游端点|
|101|`FIN-INV-01/c9d7ce48b1b68c52/AC-FIN-INV-X30`|未改原始验收状态，本地结论仅见本卡报告|
|102|`FIN-INV-01/72ba69312a04f2bb//Scenarios/SC12`|R 收货段复用与回归，未运行 C03，WP11-37|
|103|`FIN-INV-01/72ba69312a04f2bb//Scenarios/SC14`|F、A 分层计量，未运行发货全链，WP11-38|
|104|`FIN-INV-01/72ba69312a04f2bb//Scenarios/SC15`|未运行 WP11-43 成本采用|
|105|`FIN-INV-01/72ba69312a04f2bb//Scenarios/SC19`|未运行 WP11-38/44 销售退货|
|106|`FIN-INV-01/72ba69312a04f2bb//Scenarios/SC20`|未运行 WP11-37/44 采购退货|
|107|`FIN-INV-01/72ba69312a04f2bb//Scenarios/SC06`|未运行 WP11-45 对账|
|108|`FIN-INV-01/72ba69312a04f2bb//AlgorithmFixtures/MovingAverageOneThird`|实测 U 三分之一分子分母、18 位与余数|
|109|`FIN-INV-01/72ba69312a04f2bb//AlgorithmFixtures/RoundingLargestRemainder`|实测 U 三行舍入尾差|
|110|`FIN-INV-01/72ba69312a04f2bb//AlgorithmFixtures/ProvisionalPolicy`|实测 Z 暂估限额和依据|
|111|`FIN-INV-01/72ba69312a04f2bb//AlgorithmFixtures/LegalZero`|实测 Z 合法零依据|
|112|`FIN-INV-01/72ba69312a04f2bb//AlgorithmFixtures/MovingAverageExhaustion`|实测 U、A 清池均价及余数为空|
|113|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/0`|未运行 H30 资格与恢复，WP11-63/44|
|114|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/1`|未运行 H30 资格与恢复，WP11-63/44|
|115|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/2`|未运行 H30 资格与恢复，WP11-63/44|
|116|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/3`|未运行 H30 资格与恢复，WP11-63/44|
|117|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/4`|未运行 H30 资格与恢复，WP11-63/44|
|118|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/5`|未运行 H30 资格与恢复，WP11-63/44|
|119|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/6`|未运行 H30 资格与恢复，WP11-63/44|
|120|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/7`|未运行 H30 资格与恢复，WP11-63/44|
|121|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/8`|未运行 H30 资格与恢复，WP11-63/44|
|122|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/9`|未运行 H30 资格与恢复，WP11-63/44|
|123|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/10`|未运行 H30 资格与恢复，WP11-63/44|
|124|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/11`|未运行 H30 资格与恢复，WP11-63/44|
|125|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/12`|未运行 H30 资格与恢复，WP11-63/44|
|126|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/13`|未运行 H30 资格与恢复，WP11-63/44|
|127|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/14`|未运行 H30 资格与恢复，WP11-63/44|
|128|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/15`|未运行 H30 资格与恢复，WP11-63/44|
|129|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/16`|未运行 H30 资格与恢复，WP11-63/44|
|130|`FIN-INV-01/72ba69312a04f2bb//H30OwnerRecoveryFixtures/17`|未运行 H30 资格与恢复，WP11-63/44|
|131|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/8`|实测 X、Z 数量不足禁止|
|132|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/9`|实测 Z 缺价禁止|
|133|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/0`|未运行 H30 资格与恢复，WP11-63/44|
|134|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/1`|未运行 H30 资格与恢复，WP11-63/44|
|135|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/2`|未运行 H30 资格与恢复，WP11-63/44|
|136|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/3`|未运行 H30 资格与恢复，WP11-63/44|
|137|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/4`|未运行 H30 资格与恢复，WP11-63/44|
|138|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/5`|未运行 H30 资格与恢复，WP11-63/44|
|139|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/6`|未运行 H30 资格与恢复，WP11-63/44|
|140|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/7`|未运行 H30 资格与恢复，WP11-63/44|
|141|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/8`|未运行 H30 资格与恢复，WP11-63/44|
|142|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/9`|未运行 H30 资格与恢复，WP11-63/44|
|143|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/10`|未运行 H30 资格与恢复，WP11-63/44|
|144|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/11`|未运行 H30 资格与恢复，WP11-63/44|
|145|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/12`|未运行 H30 资格与恢复，WP11-63/44|
|146|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/13`|未运行 H30 资格与恢复，WP11-63/44|
|147|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/14`|未运行 H30 资格与恢复，WP11-63/44|
|148|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/15`|未运行 H30 资格与恢复，WP11-63/44|
|149|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/16`|未运行 H30 资格与恢复，WP11-63/44|
|150|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/17`|未运行 H30 资格与恢复，WP11-63/44|
|151|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/18`|未运行 H30 资格与恢复，WP11-63/44|
|152|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/19`|未运行 H30 资格与恢复，WP11-63/44|
|153|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/20`|未运行 H30 资格与恢复，WP11-63/44|
|154|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/21`|未运行 H30 资格与恢复，WP11-63/44|
|155|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/22`|未运行 H30 资格与恢复，WP11-63/44|
|156|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SemanticCases/23`|未运行 H30 资格与恢复，WP11-63/44|
|157|`FIN-INV-01/72ba69312a04f2bb//AlgorithmExecutionCases/0`|实测 A、U 耗尽|
|158|`FIN-INV-01/72ba69312a04f2bb//AlgorithmExecutionCases/1`|实测 U 活动池三分之一|
|159|`FIN-INV-01/72ba69312a04f2bb//AlgorithmExecutionCases/2`|实测 X 原量 3 × 5/2|
|160|`FIN-INV-01/72ba69312a04f2bb//AlgorithmExecutionCases/3`|实测 U 尾差顺序，X 稳定层序|
|161|`FIN-INV-01/72ba69312a04f2bb//AlgorithmExecutionCases/4`|实测 I、X 指定层实时容量|
|162|`FIN-INV-01/72ba69312a04f2bb//AlgorithmExecutionCases/5`|实测 Z 批准、限额、期限及更正责任|
|163|`FIN-INV-01/72ba69312a04f2bb//AlgorithmExecutionCases/6`|实测 X 40+20 先进先出|
|164|`FIN-INV-01/72ba69312a04f2bb//AlgorithmExecutionCases/7`|实测 X 34.00 和差异 1.00，S 真实两层|
|165|`FIN-INV-01/72ba69312a04f2bb//AlgorithmExecutionCases/8`|实测 S、X 10 × 7 汇率|
|166|`FIN-INV-01/72ba69312a04f2bb//AlgorithmExecutionCases/9`|实测 Z 证实零价|
|167|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/0`|实测 U 空池输出，读取时重算核对，未重放原声明篡改|
|168|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/1`|实测 U 零量非零值拒绝|
|169|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/2`|实测 X 1/3 不能在 12 位表达|
|170|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/3`|实测 U 比对三行赢家|
|171|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/4`|实测 I、X 指定数量与范围不符|
|172|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/5`|实测 X 错币种|
|173|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/6`|实测 X 错单位|
|174|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/7`|实测 Z 受信任成本原件生成引用，前端无任意引用入口，未重放外部关系表|
|175|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/8`|实测 Z 按批准原件校验，原 FK 注入未运行|
|176|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/9`|实测 X 到期汇率拒绝|
|177|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/10`|实测 I、X 当前汇率版本不一致|
|178|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/11`|实测 X 汇率原件摘要不一致|
|179|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/12`|实测 X 层单位与区间，未运行原关系表变异|
|180|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/13`|实测 X 来源和区间集摘要|
|181|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmSemanticCases/14`|实测 F 可信范围、Z 原行绑定，未重放原专业表自签变异|
|182|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/0`|未运行 H30 资格与恢复，WP11-63/44|
|183|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/1`|未运行 H30 资格与恢复，WP11-63/44|
|184|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/2`|未运行 H30 资格与恢复，WP11-63/44|
|185|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/3`|未运行 H30 资格与恢复，WP11-63/44|
|186|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/4`|未运行 H30 资格与恢复，WP11-63/44|
|187|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/5`|未运行 H30 资格与恢复，WP11-63/44|
|188|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/6`|未运行 H30 资格与恢复，WP11-63/44|
|189|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/7`|未运行 H30 资格与恢复，WP11-63/44|
|190|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/8`|未运行 H30 资格与恢复，WP11-63/44|
|191|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/9`|未运行 H30 资格与恢复，WP11-63/44|
|192|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/10`|未运行 H30 资格与恢复，WP11-63/44|
|193|`FIN-INV-01/72ba69312a04f2bb//NegativeH30DigestCases/11`|未运行 H30 资格与恢复，WP11-63/44|
|194|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/0`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（TRUSTED_SCOPE_WRONG）|
|195|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/1`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|196|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/2`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（REQUIRED_CAPABILITY_MISSING）|
|197|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/3`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（REQUIRED_CAPABILITY_WRONG）|
|198|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/4`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WIRE_PRINCIPAL_SELF_CLAIM）|
|199|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/5`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（NEW_PORTION_SOURCE_REF_DIGEST）|
|200|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/6`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（NEW_PORTION_REQUEST_EXPECTED_VERSION_SELF_PROOF）|
|201|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/7`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（TRUSTED_SCOPE_WRONG）|
|202|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/8`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|203|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/9`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（REQUIRED_CAPABILITY_MISSING）|
|204|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/10`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（REQUIRED_CAPABILITY_WRONG）|
|205|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/11`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WIRE_PRINCIPAL_SELF_CLAIM）|
|206|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/12`|未运行 INV-C03 整例，WP11-37（TRUSTED_SCOPE_WRONG）|
|207|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/13`|未运行 INV-C03 整例，WP11-37（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|208|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/14`|未运行 INV-C03 整例，WP11-37（REQUIRED_CAPABILITY_MISSING）|
|209|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/15`|未运行 INV-C03 整例，WP11-37（REQUIRED_CAPABILITY_WRONG）|
|210|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/16`|未运行 INV-C03 整例，WP11-37（WIRE_PRINCIPAL_SELF_CLAIM）|
|211|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/17`|未运行 INV-C03 整例，WP11-37（MULTIPLE_PORTIONS_EXPLICITLY_UNSUPPORTED）|
|212|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/18`|未运行 INV-C04-B1 整例，WP11-38（TRUSTED_SCOPE_WRONG）|
|213|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/19`|未运行 INV-C04-B1 整例，WP11-38（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|214|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/20`|未运行 INV-C04-B1 整例，WP11-38（REQUIRED_CAPABILITY_MISSING）|
|215|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/21`|未运行 INV-C04-B1 整例，WP11-38（REQUIRED_CAPABILITY_WRONG）|
|216|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/22`|未运行 INV-C04-B1 整例，WP11-38（WIRE_PRINCIPAL_SELF_CLAIM）|
|217|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/23`|未运行 INV-C04-B2 整例，WP11-38（TRUSTED_SCOPE_WRONG）|
|218|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/24`|未运行 INV-C04-B2 整例，WP11-38（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|219|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/25`|未运行 INV-C04-B2 整例，WP11-38（REQUIRED_CAPABILITY_MISSING）|
|220|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/26`|未运行 INV-C04-B2 整例，WP11-38（REQUIRED_CAPABILITY_WRONG）|
|221|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/27`|未运行 INV-C04-B2 整例，WP11-38（WIRE_PRINCIPAL_SELF_CLAIM）|
|222|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/28`|未运行 INV-C04-B3 整例，WP11-38（TRUSTED_SCOPE_WRONG）|
|223|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/29`|未运行 INV-C04-B3 整例，WP11-38（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|224|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/30`|未运行 INV-C04-B3 整例，WP11-38（REQUIRED_CAPABILITY_MISSING）|
|225|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/31`|未运行 INV-C04-B3 整例，WP11-38（REQUIRED_CAPABILITY_WRONG）|
|226|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/32`|未运行 INV-C04-B3 整例，WP11-38（WIRE_PRINCIPAL_SELF_CLAIM）|
|227|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/33`|未运行 INV-C08-B2 整例，WP11-45（TRUSTED_SCOPE_WRONG）|
|228|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/34`|未运行 INV-C08-B2 整例，WP11-45（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|229|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/35`|未运行 INV-C08-B2 整例，WP11-45（REQUIRED_CAPABILITY_MISSING）|
|230|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/36`|未运行 INV-C08-B2 整例，WP11-45（REQUIRED_CAPABILITY_WRONG）|
|231|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/37`|未运行 INV-C08-B2 整例，WP11-45（WIRE_PRINCIPAL_SELF_CLAIM）|
|232|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/38`|未运行 INV-C05 整例，WP11-43（TRUSTED_SCOPE_WRONG）|
|233|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/39`|未运行 INV-C05 整例，WP11-43（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|234|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/40`|未运行 INV-C05 整例，WP11-43（REQUIRED_CAPABILITY_MISSING）|
|235|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/41`|未运行 INV-C05 整例，WP11-43（REQUIRED_CAPABILITY_WRONG）|
|236|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/42`|未运行 INV-C05 整例，WP11-43（WIRE_PRINCIPAL_SELF_CLAIM）|
|237|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/43`|未运行 INV-C08 整例，WP11-45（TRUSTED_SCOPE_WRONG）|
|238|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/44`|未运行 INV-C08 整例，WP11-45（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|239|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/45`|未运行 INV-C08 整例，WP11-45（REQUIRED_CAPABILITY_MISSING）|
|240|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/46`|未运行 INV-C08 整例，WP11-45（REQUIRED_CAPABILITY_WRONG）|
|241|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/47`|未运行 INV-C08 整例，WP11-45（WIRE_PRINCIPAL_SELF_CLAIM）|
|242|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/48`|未运行 INV-C07 整例，WP11-44（TRUSTED_SCOPE_WRONG）|
|243|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/49`|未运行 INV-C07 整例，WP11-44（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|244|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/50`|未运行 INV-C07 整例，WP11-44（REQUIRED_CAPABILITY_MISSING）|
|245|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/51`|未运行 INV-C07 整例，WP11-44（REQUIRED_CAPABILITY_WRONG）|
|246|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/52`|未运行 INV-C07 整例，WP11-44（WIRE_PRINCIPAL_SELF_CLAIM）|
|247|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/53`|未运行 INV-C03 整例，WP11-37（TRUSTED_SCOPE_WRONG）|
|248|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/54`|未运行 INV-C03 整例，WP11-37（WIRE_SCOPE_AND_PARTITION_MOVED_WITH_UNCHANGED_CONTEXT）|
|249|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/55`|未运行 INV-C03 整例，WP11-37（REQUIRED_CAPABILITY_MISSING）|
|250|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/56`|未运行 INV-C03 整例，WP11-37（REQUIRED_CAPABILITY_WRONG）|
|251|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/57`|未运行 INV-C03 整例，WP11-37（WIRE_PRINCIPAL_SELF_CLAIM）|
|252|`FIN-INV-01/72ba69312a04f2bb//NegativeExpectedVectorLockCases/58`|未运行 INV-C03 整例，WP11-37（MULTIPLE_PORTIONS_EXPLICITLY_UNSUPPORTED）|
|253|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/0`|未运行 AP 或成本采用，WP11-37/43/44|
|254|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/1`|未运行 AP 或成本采用，WP11-37/43/44|
|255|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/2`|未运行 AP 或成本采用，WP11-37/43/44|
|256|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/3`|未运行 AP 或成本采用，WP11-37/43/44|
|257|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/4`|未运行 AP 或成本采用，WP11-37/43/44|
|258|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/5`|未运行 AP 或成本采用，WP11-37/43/44|
|259|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/6`|未运行 AP 或成本采用，WP11-37/43/44|
|260|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/7`|未运行 AP 或成本采用，WP11-37/43/44|
|261|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/8`|未运行 AP 或成本采用，WP11-37/43/44|
|262|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/9`|未运行 AP 或成本采用，WP11-37/43/44|
|263|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/10`|未运行 AP 或成本采用，WP11-37/43/44|
|264|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/11`|未运行 AP 或成本采用，WP11-37/43/44|
|265|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/12`|未运行 AP 或成本采用，WP11-37/43/44|
|266|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/13`|未运行 AP 或成本采用，WP11-37/43/44|
|267|`FIN-INV-01/72ba69312a04f2bb//NegativeAdoptionCases/14`|未运行 AP 或成本采用，WP11-37/43/44|
|268|`FIN-INV-01/72ba69312a04f2bb//NegativeH30ResultDigestCases/0`|未运行 H30 资格与恢复，WP11-63/44|
|269|`FIN-INV-01/72ba69312a04f2bb//NegativeH30ResultDigestCases/1`|未运行 H30 资格与恢复，WP11-63/44|
|270|`FIN-INV-01/72ba69312a04f2bb//NegativeH30ResultDigestCases/2`|未运行 H30 资格与恢复，WP11-63/44|
|271|`FIN-INV-01/72ba69312a04f2bb//NegativeH30ResultDigestCases/3`|未运行 H30 资格与恢复，WP11-63/44|
|272|`FIN-INV-01/72ba69312a04f2bb//NegativeH30ResultDigestCases/4`|未运行 H30 资格与恢复，WP11-63/44|
|273|`FIN-INV-01/72ba69312a04f2bb//NegativeH30ResultDigestCases/5`|未运行 H30 资格与恢复，WP11-63/44|
|274|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/0`|未运行 H30 资格与恢复，WP11-63/44|
|275|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/1`|未运行 H30 资格与恢复，WP11-63/44|
|276|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/2`|未运行 H30 资格与恢复，WP11-63/44|
|277|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/3`|未运行 H30 资格与恢复，WP11-63/44|
|278|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/4`|未运行 H30 资格与恢复，WP11-63/44|
|279|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/5`|未运行 H30 资格与恢复，WP11-63/44|
|280|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/6`|未运行 H30 资格与恢复，WP11-63/44|
|281|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/7`|未运行 H30 资格与恢复，WP11-63/44|
|282|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/8`|未运行 H30 资格与恢复，WP11-63/44|
|283|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/9`|未运行 H30 资格与恢复，WP11-63/44|
|284|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/10`|未运行 H30 资格与恢复，WP11-63/44|
|285|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/11`|未运行 H30 资格与恢复，WP11-63/44|
|286|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/12`|未运行 H30 资格与恢复，WP11-63/44|
|287|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/13`|未运行 H30 资格与恢复，WP11-63/44|
|288|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/14`|未运行 H30 资格与恢复，WP11-63/44|
|289|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/15`|未运行 H30 资格与恢复，WP11-63/44|
|290|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/16`|未运行 H30 资格与恢复，WP11-63/44|
|291|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/17`|未运行 H30 资格与恢复，WP11-63/44|
|292|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/18`|未运行 H30 资格与恢复，WP11-63/44|
|293|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/19`|未运行 H30 资格与恢复，WP11-63/44|
|294|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/20`|未运行 H30 资格与恢复，WP11-63/44|
|295|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/21`|未运行 H30 资格与恢复，WP11-63/44|
|296|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/22`|未运行 H30 资格与恢复，WP11-63/44|
|297|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/23`|未运行 H30 资格与恢复，WP11-63/44|
|298|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/24`|未运行 H30 资格与恢复，WP11-63/44|
|299|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/25`|未运行 H30 资格与恢复，WP11-63/44|
|300|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/26`|未运行 H30 资格与恢复，WP11-63/44|
|301|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/27`|未运行 H30 资格与恢复，WP11-63/44|
|302|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/28`|未运行 H30 资格与恢复，WP11-63/44|
|303|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/29`|未运行 H30 资格与恢复，WP11-63/44|
|304|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/30`|未运行 H30 资格与恢复，WP11-63/44|
|305|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/31`|未运行 H30 资格与恢复，WP11-63/44|
|306|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/32`|未运行 H30 资格与恢复，WP11-63/44|
|307|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/33`|未运行 H30 资格与恢复，WP11-63/44|
|308|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/34`|未运行 H30 资格与恢复，WP11-63/44|
|309|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/35`|未运行 H30 资格与恢复，WP11-63/44|
|310|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/36`|未运行 H30 资格与恢复，WP11-63/44|
|311|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/37`|未运行 H30 资格与恢复，WP11-63/44|
|312|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/38`|未运行 H30 资格与恢复，WP11-63/44|
|313|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/39`|未运行 H30 资格与恢复，WP11-63/44|
|314|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/40`|未运行 H30 资格与恢复，WP11-63/44|
|315|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/41`|未运行 H30 资格与恢复，WP11-63/44|
|316|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/42`|未运行 H30 资格与恢复，WP11-63/44|
|317|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/43`|未运行 H30 资格与恢复，WP11-63/44|
|318|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/44`|未运行 H30 资格与恢复，WP11-63/44|
|319|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/45`|未运行 H30 资格与恢复，WP11-63/44|
|320|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/46`|未运行 H30 资格与恢复，WP11-63/44|
|321|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/47`|未运行 H30 资格与恢复，WP11-63/44|
|322|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/48`|未运行 H30 资格与恢复，WP11-63/44|
|323|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/49`|未运行 H30 资格与恢复，WP11-63/44|
|324|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/50`|未运行 H30 资格与恢复，WP11-63/44|
|325|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/51`|未运行 H30 资格与恢复，WP11-63/44|
|326|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/52`|未运行 H30 资格与恢复，WP11-63/44|
|327|`FIN-INV-01/72ba69312a04f2bb//NegativeH30SixStateCases/53`|未运行 H30 资格与恢复，WP11-63/44|
|328|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/7`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（CONTEXT_DIGEST_MISMATCH）|
|329|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/8`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WRONG_REQUIRED_CAPABILITY）|
|330|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/9`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（TRUSTED_SCOPE_CHANGED）|
|331|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/10`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（TRUSTED_PRINCIPAL_CHANGED）|
|332|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/18`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（CONTEXT_DIGEST_MISMATCH）|
|333|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/19`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WRONG_REQUIRED_CAPABILITY）|
|334|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/20`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（TRUSTED_SCOPE_CHANGED）|
|335|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/21`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（TRUSTED_PRINCIPAL_CHANGED）|
|336|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/29`|未运行 INV-C03 整例，WP11-37（CONTEXT_DIGEST_MISMATCH）|
|337|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/30`|未运行 INV-C03 整例，WP11-37（WRONG_REQUIRED_CAPABILITY）|
|338|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/31`|未运行 INV-C03 整例，WP11-37（TRUSTED_SCOPE_CHANGED）|
|339|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/32`|未运行 INV-C03 整例，WP11-37（TRUSTED_PRINCIPAL_CHANGED）|
|340|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/40`|未运行 INV-C04-B1 整例，WP11-38（CONTEXT_DIGEST_MISMATCH）|
|341|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/41`|未运行 INV-C04-B1 整例，WP11-38（WRONG_REQUIRED_CAPABILITY）|
|342|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/42`|未运行 INV-C04-B1 整例，WP11-38（TRUSTED_SCOPE_CHANGED）|
|343|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/43`|未运行 INV-C04-B1 整例，WP11-38（TRUSTED_PRINCIPAL_CHANGED）|
|344|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/51`|未运行 INV-C04-B2 整例，WP11-38（CONTEXT_DIGEST_MISMATCH）|
|345|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/52`|未运行 INV-C04-B2 整例，WP11-38（WRONG_REQUIRED_CAPABILITY）|
|346|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/53`|未运行 INV-C04-B2 整例，WP11-38（TRUSTED_SCOPE_CHANGED）|
|347|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/54`|未运行 INV-C04-B2 整例，WP11-38（TRUSTED_PRINCIPAL_CHANGED）|
|348|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/62`|未运行 INV-C04-B3 整例，WP11-38（CONTEXT_DIGEST_MISMATCH）|
|349|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/63`|未运行 INV-C04-B3 整例，WP11-38（WRONG_REQUIRED_CAPABILITY）|
|350|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/64`|未运行 INV-C04-B3 整例，WP11-38（TRUSTED_SCOPE_CHANGED）|
|351|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/65`|未运行 INV-C04-B3 整例，WP11-38（TRUSTED_PRINCIPAL_CHANGED）|
|352|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/73`|未运行 INV-C08-B2 整例，WP11-45（CONTEXT_DIGEST_MISMATCH）|
|353|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/74`|未运行 INV-C08-B2 整例，WP11-45（WRONG_REQUIRED_CAPABILITY）|
|354|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/75`|未运行 INV-C08-B2 整例，WP11-45（TRUSTED_SCOPE_CHANGED）|
|355|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/76`|未运行 INV-C08-B2 整例，WP11-45（TRUSTED_PRINCIPAL_CHANGED）|
|356|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/84`|未运行 INV-C05 整例，WP11-43（CONTEXT_DIGEST_MISMATCH）|
|357|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/85`|未运行 INV-C05 整例，WP11-43（WRONG_REQUIRED_CAPABILITY）|
|358|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/86`|未运行 INV-C05 整例，WP11-43（TRUSTED_SCOPE_CHANGED）|
|359|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/87`|未运行 INV-C05 整例，WP11-43（TRUSTED_PRINCIPAL_CHANGED）|
|360|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/95`|未运行 INV-C08 整例，WP11-45（CONTEXT_DIGEST_MISMATCH）|
|361|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/96`|未运行 INV-C08 整例，WP11-45（WRONG_REQUIRED_CAPABILITY）|
|362|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/97`|未运行 INV-C08 整例，WP11-45（TRUSTED_SCOPE_CHANGED）|
|363|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/98`|未运行 INV-C08 整例，WP11-45（TRUSTED_PRINCIPAL_CHANGED）|
|364|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/106`|未运行 INV-C03 整例，WP11-37（CONTEXT_DIGEST_MISMATCH）|
|365|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/107`|未运行 INV-C03 整例，WP11-37（WRONG_REQUIRED_CAPABILITY）|
|366|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/108`|未运行 INV-C03 整例，WP11-37（TRUSTED_SCOPE_CHANGED）|
|367|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/109`|未运行 INV-C03 整例，WP11-37（TRUSTED_PRINCIPAL_CHANGED）|
|368|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/117`|未运行 INV-C07 整例，WP11-44（CONTEXT_DIGEST_MISMATCH）|
|369|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/118`|未运行 INV-C07 整例，WP11-44（WRONG_REQUIRED_CAPABILITY）|
|370|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/119`|未运行 INV-C07 整例，WP11-44（TRUSTED_SCOPE_CHANGED）|
|371|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/120`|未运行 INV-C07 整例，WP11-44（TRUSTED_PRINCIPAL_CHANGED）|
|372|`FIN-INV-01/72ba69312a04f2bb//NegativeNewPortionAuthorityCases/0`|复用并回归 R 首建份额和来源摘要拒绝|
|373|`FIN-INV-01/72ba69312a04f2bb//NegativeNewPortionAuthorityCases/1`|复用并回归 R 首建份额和来源摘要拒绝|
|374|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmRelationalCases/0`|实测 Z 专业快照整体存储，未重放原 FK 变异|
|375|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmRelationalCases/1`|实测 I 已提交最高版和撤销，原关系表变异未运行|
|376|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmRelationalCases/2`|实测 I 份额重复与争用，未重放原 PK 变异|
|377|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmRelationalCases/3`|实测 X 汇率原件与摘要|
|378|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmRelationalCases/4`|实测 F 异账套、X 异范围，未运行原自签关系表|
|379|`FIN-INV-01/72ba69312a04f2bb//NegativeAlgorithmRelationalCases/5`|实测 X 份额与摘要|
|380|`FIN-INV-01/72ba69312a04f2bb//C01IsolatedFailedRecoveryHistory`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|381|`FIN-INV-01/72ba69312a04f2bb//SpecificFxExecutionCase`|实测 X 指定层 USD 2 × 5 × 7 加 CNY 3 × 5 得 85，I 真实层汇率头|
|382|`FIN-INV-01/70af5fe2921cbede/SLOT_STATE_COMMITTED`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|383|`FIN-INV-01/70af5fe2921cbede/TERMINAL_STATE_COMMITTED`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|384|`FIN-INV-01/70af5fe2921cbede/BOTH_STATES_COMMITTED`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|385|`FIN-INV-01/70af5fe2921cbede/FAILURE_STATE_COMMITTED`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|386|`FIN-INV-01/70af5fe2921cbede/SLOT_UOW`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|387|`FIN-INV-01/70af5fe2921cbede/TERMINAL_UOW`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|388|`FIN-INV-01/70af5fe2921cbede/FAILURE_UOW`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|389|`FIN-INV-01/70af5fe2921cbede/TERMINAL_TIME`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|390|`FIN-INV-01/70af5fe2921cbede/SLOT_TIME`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|391|`FIN-INV-01/70af5fe2921cbede/RECEIPT_KIND`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|392|`FIN-INV-01/70af5fe2921cbede/RECEIPT_ID`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|393|`FIN-INV-01/70af5fe2921cbede/FAILURE_TERMINAL_TIME`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|394|`FIN-INV-01/70af5fe2921cbede/REQUEST_SCOPE_DIGEST`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|395|`FIN-INV-01/70af5fe2921cbede/QUERY_IDENTITY_DIGEST`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|396|`FIN-INV-01/70af5fe2921cbede/FAILURE_OBJECT_ID`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|397|`FIN-INV-01/70af5fe2921cbede/FAILURE_INTERNAL_ID`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|398|`FIN-INV-01/70af5fe2921cbede/TERMINAL_RESULT_OBJECT`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|399|`FIN-INV-01/70af5fe2921cbede/OBJECT_IDENTITY_LINK`|复用并回归 R 冷查六份记录和 18 个变异，未运行全命令，WP11-45|
|400|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/0`|实测 F FIFO，完整原 schema 未运行|
|401|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/1`|实测 A、U 移动平均|
|402|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/2`|实测 S 标准及差异政策|
|403|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/3`|实测 I 个别计价|
|404|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/4`|实测 R 原单位无损，X 分数换算|
|405|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/5`|实测 X 非整除拒绝，未逐字重放原 schema|
|406|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/6`|实测 U 空池不生成 ACTIVE|
|407|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/7`|实测 Z 暂估与合法零互斥|
|408|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/10`|实测 U 正尾差|
|409|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/11`|实测 Z 暂估|
|410|`FIN-INV-01/72ba69312a04f2bb//AlgorithmMethodCases/12`|实测 Z 合法零|
|411|`FIN-INV-01/72ba69312a04f2bb//NegativeSchemaCases/0`|未运行 C06 对账，WP11-45|
|412|`FIN-INV-01/72ba69312a04f2bb//NegativeSchemaCases/1`|未运行 C06 对账，WP11-45|
|413|`FIN-INV-01/72ba69312a04f2bb//NegativeSchemaCases/2`|未运行 H30 资格与恢复，WP11-63/44|
|414|`FIN-INV-01/72ba69312a04f2bb//NegativeSchemaCases/3`|未运行 H30 资格与恢复，WP11-63/44|
|415|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/0`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（GRANTED_CAPABILITIES_STRING）|
|416|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/1`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WRITER_MISSING）|
|417|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/2`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（EXTRA_TOP_LEVEL_PROPERTY）|
|418|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/3`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WRITER_EPOCH_STRING）|
|419|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/4`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WRITER_EXTRA_PROPERTY）|
|420|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/5`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（INVALID_AUTHN_OUTCOME）|
|421|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/6`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（INVALID_UTC_INSTANT）|
|422|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/11`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（GRANTED_CAPABILITIES_STRING）|
|423|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/12`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WRITER_MISSING）|
|424|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/13`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（EXTRA_TOP_LEVEL_PROPERTY）|
|425|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/14`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WRITER_EPOCH_STRING）|
|426|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/15`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（WRITER_EXTRA_PROPERTY）|
|427|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/16`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（INVALID_AUTHN_OUTCOME）|
|428|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/17`|复用 R 收货门，F 实测授权与原键，未重放独立封套变异（INVALID_UTC_INSTANT）|
|429|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/22`|未运行 INV-C03 整例，WP11-37（GRANTED_CAPABILITIES_STRING）|
|430|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/23`|未运行 INV-C03 整例，WP11-37（WRITER_MISSING）|
|431|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/24`|未运行 INV-C03 整例，WP11-37（EXTRA_TOP_LEVEL_PROPERTY）|
|432|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/25`|未运行 INV-C03 整例，WP11-37（WRITER_EPOCH_STRING）|
|433|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/26`|未运行 INV-C03 整例，WP11-37（WRITER_EXTRA_PROPERTY）|
|434|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/27`|未运行 INV-C03 整例，WP11-37（INVALID_AUTHN_OUTCOME）|
|435|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/28`|未运行 INV-C03 整例，WP11-37（INVALID_UTC_INSTANT）|
|436|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/33`|未运行 INV-C04-B1 整例，WP11-38（GRANTED_CAPABILITIES_STRING）|
|437|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/34`|未运行 INV-C04-B1 整例，WP11-38（WRITER_MISSING）|
|438|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/35`|未运行 INV-C04-B1 整例，WP11-38（EXTRA_TOP_LEVEL_PROPERTY）|
|439|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/36`|未运行 INV-C04-B1 整例，WP11-38（WRITER_EPOCH_STRING）|
|440|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/37`|未运行 INV-C04-B1 整例，WP11-38（WRITER_EXTRA_PROPERTY）|
|441|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/38`|未运行 INV-C04-B1 整例，WP11-38（INVALID_AUTHN_OUTCOME）|
|442|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/39`|未运行 INV-C04-B1 整例，WP11-38（INVALID_UTC_INSTANT）|
|443|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/44`|未运行 INV-C04-B2 整例，WP11-38（GRANTED_CAPABILITIES_STRING）|
|444|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/45`|未运行 INV-C04-B2 整例，WP11-38（WRITER_MISSING）|
|445|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/46`|未运行 INV-C04-B2 整例，WP11-38（EXTRA_TOP_LEVEL_PROPERTY）|
|446|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/47`|未运行 INV-C04-B2 整例，WP11-38（WRITER_EPOCH_STRING）|
|447|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/48`|未运行 INV-C04-B2 整例，WP11-38（WRITER_EXTRA_PROPERTY）|
|448|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/49`|未运行 INV-C04-B2 整例，WP11-38（INVALID_AUTHN_OUTCOME）|
|449|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/50`|未运行 INV-C04-B2 整例，WP11-38（INVALID_UTC_INSTANT）|
|450|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/55`|未运行 INV-C04-B3 整例，WP11-38（GRANTED_CAPABILITIES_STRING）|
|451|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/56`|未运行 INV-C04-B3 整例，WP11-38（WRITER_MISSING）|
|452|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/57`|未运行 INV-C04-B3 整例，WP11-38（EXTRA_TOP_LEVEL_PROPERTY）|
|453|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/58`|未运行 INV-C04-B3 整例，WP11-38（WRITER_EPOCH_STRING）|
|454|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/59`|未运行 INV-C04-B3 整例，WP11-38（WRITER_EXTRA_PROPERTY）|
|455|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/60`|未运行 INV-C04-B3 整例，WP11-38（INVALID_AUTHN_OUTCOME）|
|456|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/61`|未运行 INV-C04-B3 整例，WP11-38（INVALID_UTC_INSTANT）|
|457|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/66`|未运行 INV-C08-B2 整例，WP11-45（GRANTED_CAPABILITIES_STRING）|
|458|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/67`|未运行 INV-C08-B2 整例，WP11-45（WRITER_MISSING）|
|459|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/68`|未运行 INV-C08-B2 整例，WP11-45（EXTRA_TOP_LEVEL_PROPERTY）|
|460|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/69`|未运行 INV-C08-B2 整例，WP11-45（WRITER_EPOCH_STRING）|
|461|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/70`|未运行 INV-C08-B2 整例，WP11-45（WRITER_EXTRA_PROPERTY）|
|462|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/71`|未运行 INV-C08-B2 整例，WP11-45（INVALID_AUTHN_OUTCOME）|
|463|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/72`|未运行 INV-C08-B2 整例，WP11-45（INVALID_UTC_INSTANT）|
|464|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/77`|未运行 INV-C05 整例，WP11-43（GRANTED_CAPABILITIES_STRING）|
|465|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/78`|未运行 INV-C05 整例，WP11-43（WRITER_MISSING）|
|466|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/79`|未运行 INV-C05 整例，WP11-43（EXTRA_TOP_LEVEL_PROPERTY）|
|467|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/80`|未运行 INV-C05 整例，WP11-43（WRITER_EPOCH_STRING）|
|468|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/81`|未运行 INV-C05 整例，WP11-43（WRITER_EXTRA_PROPERTY）|
|469|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/82`|未运行 INV-C05 整例，WP11-43（INVALID_AUTHN_OUTCOME）|
|470|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/83`|未运行 INV-C05 整例，WP11-43（INVALID_UTC_INSTANT）|
|471|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/88`|未运行 INV-C08 整例，WP11-45（GRANTED_CAPABILITIES_STRING）|
|472|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/89`|未运行 INV-C08 整例，WP11-45（WRITER_MISSING）|
|473|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/90`|未运行 INV-C08 整例，WP11-45（EXTRA_TOP_LEVEL_PROPERTY）|
|474|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/91`|未运行 INV-C08 整例，WP11-45（WRITER_EPOCH_STRING）|
|475|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/92`|未运行 INV-C08 整例，WP11-45（WRITER_EXTRA_PROPERTY）|
|476|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/93`|未运行 INV-C08 整例，WP11-45（INVALID_AUTHN_OUTCOME）|
|477|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/94`|未运行 INV-C08 整例，WP11-45（INVALID_UTC_INSTANT）|
|478|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/99`|未运行 INV-C03 整例，WP11-37（GRANTED_CAPABILITIES_STRING）|
|479|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/100`|未运行 INV-C03 整例，WP11-37（WRITER_MISSING）|
|480|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/101`|未运行 INV-C03 整例，WP11-37（EXTRA_TOP_LEVEL_PROPERTY）|
|481|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/102`|未运行 INV-C03 整例，WP11-37（WRITER_EPOCH_STRING）|
|482|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/103`|未运行 INV-C03 整例，WP11-37（WRITER_EXTRA_PROPERTY）|
|483|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/104`|未运行 INV-C03 整例，WP11-37（INVALID_AUTHN_OUTCOME）|
|484|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/105`|未运行 INV-C03 整例，WP11-37（INVALID_UTC_INSTANT）|
|485|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/110`|未运行 INV-C07 整例，WP11-44（GRANTED_CAPABILITIES_STRING）|
|486|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/111`|未运行 INV-C07 整例，WP11-44（WRITER_MISSING）|
|487|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/112`|未运行 INV-C07 整例，WP11-44（EXTRA_TOP_LEVEL_PROPERTY）|
|488|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/113`|未运行 INV-C07 整例，WP11-44（WRITER_EPOCH_STRING）|
|489|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/114`|未运行 INV-C07 整例，WP11-44（WRITER_EXTRA_PROPERTY）|
|490|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/115`|未运行 INV-C07 整例，WP11-44（INVALID_AUTHN_OUTCOME）|
|491|`FIN-INV-01/72ba69312a04f2bb//HandlerExecutionContextNegativeCases/116`|未运行 INV-C07 整例，WP11-44（INVALID_UTC_INSTANT）|

## 必需修订

|原修订|本卡范围与证据|
|---|---|
|`DR-OPS-IF-017::OPS-IF-017-POS`|未运行退回与后继资格，WP11-44/63|
|`DR-OPS-IF-017::OPS-IF-017-NEG`|未运行退回与后继资格，WP11-44/63|
|`DR-OPS-IF-026::OPS-IF-026-POS`|未运行 AR 与 COGS 退出，WP11-38|
|`DR-OPS-IF-026::OPS-IF-026-NEG`|未运行 AR 与 COGS 退出，WP11-38|
|`DR-OPS-IF-029::OPS-IF-029-POS`|复用并回归 R 失败原件及 18 个变异，F 新命令冷查。全命令留 WP11-45|
|`DR-OPS-IF-029::OPS-IF-029-NEG`|复用并回归 R 失败原件及 18 个变异，F 新命令冷查。全命令留 WP11-45|
|`DR-OPS-IF-038::OPS-IF-038-POS`|实测 V 状态与原因分离，未运行原页面整套 schema|
|`DR-OPS-IF-038::OPS-IF-038-NEG`|实测 V 状态与原因分离，未运行原页面整套 schema|
|`DR-OPS-IF-039::OPS-IF-039-POS`|复用并回归 R 收货原绑定与结果。未运行 C03，WP11-37|
|`DR-OPS-IF-039::OPS-IF-039-NEG`|复用并回归 R 收货原绑定与结果。未运行 C03，WP11-37|
|`DR-OPS-IF-040::OPS-IF-040-POS`|未运行逆向消耗，WP11-44|
|`DR-OPS-IF-040::OPS-IF-040-NEG`|未运行逆向消耗，WP11-44|
|`DR-OPS-IF-041::OPS-IF-041-POS`|未运行 AP 更正，WP11-37/44|
|`DR-OPS-IF-041::OPS-IF-041-NEG`|未运行 AP 更正，WP11-37/44|
|`DR-OPS-IF-049::OPS-IF-049-POS`|未运行 H30 排他资格，WP11-63/44|
|`DR-OPS-IF-049::OPS-IF-049-NEG`|未运行 H30 排他资格，WP11-63/44|
|`DR-OPS-IF-030::OPS-IF-030-POS`|实测 U、A、R 大整数、原文本、精确分数与空池|
|`DR-OPS-IF-030::OPS-IF-030-NEG`|实测 U、A、R 大整数、原文本、精确分数与空池|
