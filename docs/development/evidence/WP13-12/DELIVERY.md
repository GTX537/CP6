# WP13-12a 旧创建回归与兼容查询阻塞记录

2027-01-01，DEV-3，Main 基线 `3fbede40680925b9cfc71f629c894e411f45160c`。本段 **BLOCKED**，只新增旧创建回归用例和本记录。没有修改产品代码、合同、SDK、权限表、台账或迁移。WP13-12 保持原状态。

## 合同生成的既有差异

在工作树干净时，按 `tools/generate-space-design-sdk.ps1` 第 251–253 行的入口分步离线构建并运行同一 OpenAPI 生成器。签入合同有 125 条路径、151 个操作。基线原样生成有 132 条路径、159 个操作。按 JSON 结构比对有 16 处新增，全部早于本卡改动。

| 既有差异 | 基线位置 |
| --- | --- |
| 三个属性 reviews、review、importPreview，四个导入类型和两个主数据类型 | CP6.Space.Contracts/SpaceExcelCadApplyContracts.cs:71、SpaceExcelCadMatchArtifactContracts.cs:20,73、SpaceImportPreviewContracts.cs:6–45、SpaceDesignCodingContracts.cs:3–8 |
| 两条审核及文件路径，五条主数据及命令批路径，登记路径含两个动词 | CP6.WebApi/Controllers/Space/SpaceExcelCadMatchController.cs:111,119、SpaceDesignCodingController.cs:46–84 |
| 签入路径全表及 151 个唯一操作的断言，OpenAPI、C# 和 TypeScript 三份产物一起更新 | CP6.Tests/Space/SpaceDesignV1OpenApiTests.cs:156–169、tools/generate-space-design-sdk.ps1:246–308 |

WP13-07/DELIVERY.md 第 262、317 行把 reviews 的合同生成留给该卡后段。依本轮简案第 22、46 行停下接线，交本机主总控核对既有差异归属、串行窗口和 C# SDK 写入范围。待确定可用基线后先重核生成差异，再续接兼容 GET、当前披露、来源投影、入口页、直达编辑器与合同联验。未手工裁剪生成物或放宽断言。

## 旧创建回归

依据 task-definitions.json:34898 起第三项范围，SPACE-DES-01:27,31,41,45 和 SPACE-PUB-01:49,96,98。主线创建入口保持四种输入，先核模型、权限和指定源，原键重放仍按原逻辑。真实占槽在 EfSpaceVersionClone.cs:311–362 再核空槽、当前发布指针、Published 状态和内容。冻结释放草稿槽的事实由 SpaceFrozenWriteGateService.cs:184–187 写入。

新增 `CP6.Tests/Erp/SpaceVersionCompatibilityPostgreSqlTests.cs:13–83` 的 `Compatibility_LegacyCreate_requires_current_published_and_replays_only_the_original_reservation`。隔离站点和初始发布版复用领域夹具，规则、能力及发布预留输入为模拟数据。空白创建和从发布版创建走真实 HTTP，冻结走正式服务。用大写站点 UUID 路由，核冻结 Ready、别的模型发布版、随机版本均返回 409，两种后继来源及未知创建模式均返回 400。比对模型、版本、作业、尝试、回执、楼层、租约及批次未变。当前发布版创建后占用活动槽，原键同体返回同一版本和作业，换键不能覆盖，再查原冻结结果不变。未模拟 WMS 采纳。

证据目录为 `D:/CP6-test-artifacts/WP13-12/a-20270101T080906Z/`。每步单独经 heavy-guard。生成器及十项目离线 Release 构建用 /m:2 并关闭编译服务，分别为 79、245 个警告，均为 0 错误。PostgreSQL 18 隔离端口 55850–55859，--no-build、--jobs 1、单组上限 900 秒。输入摘要见 inputs.sha256。

| 证据 | 结果与限制 |
| --- | --- |
| build-baseline.log、build-openapi-baseline.log、baseline.openapi.json、compare.py、compare-baseline.log:7–22、contract-operations.txt | 构建与生成均成功，比对退出 1。既有差异阻止继续生成 SDK。 |
| pg-legacy | 4 通过。新增旧创建用例与主线封存保存点、冻结后原命令及底图历史回归。保存点只证明原冻结门。 |
| pg-reservation | 4 通过。SpaceVersionWriteAuthorityPostgreSqlTests.cs:17–133，Blank 和 PublishedVersion 各验业务先、租户停用先及同键恢复。 |
| pg-templates | 2 通过。同文件第 140–234 行，系统模板和租户模板在楼层提交后、租约取得前中断，恢复沿用同一草稿和作业。 |
| web-legacy.log | 现有 designProject.spec.ts 和 SpaceDesignStartView.spec.ts 共 13 通过。使用 HTTP 或页面服务替身，仅证明旧行为。 |

三个数据库组各见组内 summary.json 与 results/p001.trx。verified-results.json 记录逐组核对过的 TRX 摘要和用例结果，共 10 通过、0 失败、0 跳过。旧创建负例检验已有拒绝，无产品修复的红转绿。未运行全量、Actions、发布、部署或真实库迁移。

## 原验收与剩余出口

| 原要求 | 本段证据与待验项 |
| --- | --- |
| 旧创建只接受真 Published，未知来源只读 | 已核旧创建。新 GET 和现行读权、跨租户与撤权同体、三轴已提交快照、未知来源保留、换站换版、迟到响应与重获租约均未实现或未验。未执行浏览器验收。 |
| 冻结拒绝、未交付、UNKNOWN 均可隔离克隆，旧源永久不变 | 待专用后继固定 Binding、内容、frontier 和活动槽，保留原身份与历史。 |
| UNKNOWN 的新草稿可编辑，旧未决仍挡交付和晋升 | 待独立初始化、恢复与交付及晋升联验。 |
| 已有草稿不得覆盖，新后继不得继承批准或 WMS | 仅证旧创建的占槽拒绝。后继双人争槽及不继承尚未验证。 |
| undo/redo 不能撤回 WMS，缺模板原版不得取最新 | 底图旧门回归不能代替原版几何、校准、历史、文件保留和来源全链。XD02、03、07–09 仍依 WP13-02/DELIVERY.md:45–53 分工。 |

直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13 及 13b、WP02-14 及 14b、WP13-02、WP13-08 已核 DONE 和本地目标祖先。以下为 task-definitions.json 中全部直接下游，均不解锁。

| 下游 | 仍需联验 |
| --- | --- |
| WP13-13 | 布局情景分支、仿真比较与受控采用 |
| WP13-17 | AI 逐项审阅与设计原子应用 |
| WP14-07 | 工程许可、OA 决定与 SPACE 实际采用 |
| WP14-08 | 跨域撤权、未知结果、迟到与恢复 |
| WP14-09 | PostgreSQL 旧写者兼容及迁移回退 |
