# WP10-07 基线旧入口与库存写者

核对 75902bec68e7b64a26810636254cf6323cadf2e4。表内行号和行为均来自开工基线。C1 的采用范围和验证另见 [交付说明](DELIVERY.md)。

|范围|基线文件与行号|行为与边界|
|---|---|---|
|出库业务入口|CP6.WebApi/Controllers/Wms/OutboundOrderController.cs:88–134，144、157|取消、分配、开始拣货、发运及工单和订单来源。不能以按钮可见代替来源准入。|
|PostgreSQL 分配|CP6.Core/Services/Wms/OutboundService.Owner.cs:85–103|原有 Owner.ExecuteAsync、对象/价格/关联校验、库存事务继承及提交复核，提交后发布旁路效果。不能沿用历史切片推断没有外层事务。|
|单行候选|CP6.Core/Services/Wms/OutboundService.cs:376–407、421–459|找单行 AvailableQty 足以覆盖 needed 的自有库存。排召回、失败、Hold、盘点，传入 pendingPurchasePools 时排已定位采购待检池，并按当前库位检查。按到期、收货和批次取第一行，没有完整多根分配。|
|原出库占用|CP6.Core/Services/Wms/OutboundService.cs:461–537|原材料缺货分支可登记后继续。找到候选后复核库位与库存读权，按 OUTBOUND 写 RSV，回填单一仓、批、位和流水。不能将新多腿结果压成第一行。|
|原取消、拣货、发运|CP6.Core/Services/Wms/OutboundService.Owner.cs:59–84、105–125、167–186 与 OutboundService.cs:300–332、350–365、551–588|原校验以单据行和库存行聚合量为准。取消按 AllocatedQty 减 ShippedQty 生成 UNRSV，发运写 OUT。未证明所有 Use 已登记或具备 NoFurtherUse。|
|原路由及维护|CP6.WebApi/Controllers/Wms/OutboundRoutingController.cs:26–31、36–99，CP6.Core/Services/Wms/OutboundRoutingService.cs:17–34、47–79、86–132、161–169，OutboundRoutingOwnerV1.cs:35–39|已有 Owner 规则查询。PostgreSQL 拒绝旧公开列表、预览和增改删。受托旧解析器仍按匹配规则、其余仓和头仓回退，NoOp 仅头仓。不可当作已批准的新策略。|
|现有界面|cp6.web/src/views/wms/OutboundRoutingView.vue:48–85|规则列表和明细查询，检查路由和仓库读权。C1 另按库存和预留读权显示独立操作区，旧规则读写不转入新链。|
|旧回归例|CP6.Tests/StockQc_AllocateE2ETests.cs:69–131|失败批、通过批、待检批顺序下断言已选通过批和原流水。未证明所有待检根都排除，也未覆盖同批两位合量。未运行。|
|移动任务|CP6.Core/Services/Wms/MobileTaskV2Service.cs:241–269、391–416、1128–1135、1198|移动任务有单独预留、调整和解除路径。仅登记潜在重叠，不推断已在新域运行。|
|库存通路|CP6.Core/Services/Wms/StockMovementService.Owner.cs:85–99、107–111，StockMovementService.cs:95–125、350–380|要求相同父事务，部分动作核采购待检。库存按仓、位、产品、批定位，旧 OUT/MOVE 及 UNRSV 有截零逻辑。库存行聚合量不能替代具体 Claim/Binding。|
|原生 Claim|CP6.Core/Services/Wms/StockMovementService.SourceControl.cs:39–46、78–105、111–164，StockKernel/StockPostingPoolWriterV1.cs:18–24、60–63，StockKernel/StockControlRangesV1.cs:55–74|真实库存按各位置 Stock.Id 记录 pool_id。CREATE 只接单一 poolId，BACK 和 ALLOCATE 接 expectedPools。实际范围按真实根分录定位，不接受客户端将两位改标为单行。|

用 git grep 核对 CP6.Core 内 WmsTxnType.RSV 和 WmsTxnType.UNRSV 命中上述出库、移动与库存文件。对 CP6.Core、CP6.WebApi 核对 ApplySourceActionWithinOwnerAsync，仅见 StockMovementService.SourceControl.cs 声明。此盘点限定本卡入口，不主张排除其他进程或数据库写者。按原规范第 1156–1164 行，未证明同一范围单写和旧入口围栏前，不启用新链或回退旧写入。

## C1 变更

新增消费者为 ReservationOwnerV1.cs 内的 Commit。它只从已登记动作和冻结准备进入 StockMovementService.SourceControl.cs。StockReservationPoolV1.cs 复核逻辑数量域、真实行、根与版本。Stock 仍是数量唯一写者。ReservationStoreV1.cs 追加原件、需求映射和消息，不维护另一份库存余额。库存新用要求专业来源出具当前独占范围依据。原路由控制器通过独立文件挂载绝对路径，不复用旧仓库回退。生产没有本卡模拟提供者。

## 启动操作目录和授权写者

- Program.cs 第 1988、2006–2007 行依次运行 WmsMenuSeed、WmsPermissionSeed 和 WmsStandardRoleSeed。WmsMenuSeed.cs 第 44 行固定菜单 403 为 `wms-stock`。WmsPermissionSeed.cs 的 OwnerActions 逐租户只补缺少的 Sys_MenuAction。原有 Actions 及其默认角色登记分支不变。WmsStandardRoleSeed.cs 第 17、64–90 行的标准角色仅绑定移动菜单 461。
- IamRolePolicyAdministrationV1.cs 第 98–112 行读取当前租户的菜单和操作选项，第 114–129 行另行验证并保存角色选择。IamMenuActionAdministrationV1.cs 第 18–55 行可由有权人员按当前目录版本维护定义，不会为新租户自动填入缺失的库存操作。原有名称、排序和明确授权不被启动种子替换。
- PostgreSqlPermissionReader.cs 第 37–44、57–63 行按当前主角色及附加角色取操作并集。OperationsOwnerV1.cs 第 156–165 行还要求启用菜单上的对应操作定义。若本次新增操作已有孤立角色记录，自动补定义可能改变其实际效力。WmsPermissionSeed.cs 第 153–163 行保留此类未定义状态，交由既有 IAM 流程显式核对。未创建任何新的库存写入入口、授权旁路或外部提供者。
