# CP6 固定工作区登记与入口

负责人 COORD。[统一政策](POLICY.md)为四仓规则来源，[registry.json](registry.json)为固定配置。实时占用以 `status` 为准。历史清理见[报告](BACKLOG-CLOSEOUT-20261020.md)。

| 用途 | 路径 | Owner |
|---|---|---|
| CP6主目录 | `D:/CP6` | COORD |
| CRM主目录 | `D:/CP6.CRM` | COORD |
| Platform主目录 | `D:/CP6/CP6.Platform` | COORD |
| Handoff主目录 | `D:/CP6.AI-Handoff` | COORD |
| DEV-2，CRM 线 | `D:/CP6-worktrees/dev-2`，端口 55471–55479，PG 55471，代理 55472；实时绑定以 `status` 为准 | COORD |
| DEV-4，Main 线 | `D:/CP6-worktrees/wave17-dispatch-20261018`，端口 55950–55999，PG 55950，代理 55951 | COORD |
| DEV-3，Main 线，试行期 2026-12-29 至 2027-01-05 | `D:/CP6-worktrees/dev-3`，端口 55850–55899，PG 55850，代理 55851 | COORD |
| INTEGRATION-2，复核 | `D:/CP6-worktrees/s02-00-20261012`，端口 55500–55519，PG 55500，代理 55501 | COORD |

上表列出 Windows 登记路径。是否可派工取决于活动主机映射，保留路径不授予派工权。登记 schema 3 按平台选择路径。Windows 的 `@windows/` 以登记文件所在卷为根，`@home/` 以当前用户家目录为根。Windows 操作方式和既有 schema 2 状态记录继续有效。

INTEGRATION-2 仅在 Windows 登记为固定集成席位，复用原 Windows INTEGRATION-1 目录。该路径已从 `retained_worktrees` 移除，计入集成配额。在 Linux 上请求 INTEGRATION-2 返回 `ACTIVE_PLATFORM`。

| Linux 用途 | 路径 |
| --- | --- |
| CP6 主目录 | `~/CP6` |
| CRM 主目录 | `~/CP6.CRM` |
| Platform 主目录 | `~/CP6.Platform` |
| Handoff 主目录 | `~/CP6.AI-Handoff` |
| DEV-1，Main 线 | `~/CP6-worktrees/dev-1` |
| DEV-2，CRM 线 | `~/CP6-worktrees/dev-2` |
| DEV-3，Main 线，试行期由 Windows 派发 | `/home/cp6/CP6-worktrees/dev-3` |
| INTEGRATION-1 | `~/CP6-worktrees/integration-1` |

Linux 席位长期采用[方案 B](LINUX.md#长期运行方式)，端口仍以 [Linux 登记](LINUX.md#登记和端口)为准。

## 活动主机与跨主机配额

四仓目前只在本机开发，由本机主总控独立核对卡号、占用和互斥资源。服务器开发和副总控暂停，恢复须由用户另行决定。[本机开发决定](../decisions/DECISION-20261224-local-only.md)

四仓跨主机合计最多 4 个开发席位和 2 个集成席位。本机上限 3 开发 + 1 复核（试行期 2026-12-29 至 2027-01-05，退回后为 2 开发 + 1 复核），复核席为 INTEGRATION-2。禁止一卡多席。[两机决定](../decisions/DECISION-20261216-two-host.md)、[试行决定](../decisions/DECISION-20261229-third-seat-trial.md)

`DUAL_LANE_SERIAL` 下 Main 用 DEV-1、DEV-3、DEV-4，CRM 用 DEV-2，每线一次一卡。试行期本机 Main 用 DEV-3、DEV-4，每席一次一卡，DEV-3 只派与其他在途卡没有同文件、同互斥资源的卡。仅在 CRM 线无可开工卡时，总控才可经 `bind` 将 DEV-2 借给 Main 并记日志。借位后 Main 并行卡数不超过本机开发席位数，试行期最多 3 卡。一卡只占一个开发席位，并行各卡的互斥资源（`exclusive_resources`）不得重叠。实际写入任务须经 `start` 领取。恢复服务器开发后，跨主机续接已暂缓的原分支时，按[交接步骤](LINUX.md#跨主机续接暂缓任务)使用 `handoff` 和 `start --continue-from`。满额排队，超额按[统一政策](POLICY.md)申请。

schema 3 的顶层 `active_platforms` 为每个固定席位指定唯一的活动主机，值使用小写 `windows` 或 `linux`。DEV-1 和 INTEGRATION-1 只在 Linux 登记，DEV-4 和 INTEGRATION-2 只在 Windows 登记。DEV-2、DEV-3 在两端保留路径，活动主机为 `windows`。Windows 默认最多启用 2 个开发席位，仅当 DEV-3 的活动主机为 `windows` 时允许 3 个，改回 `linux` 即恢复原上限。旧登记缺少整个 `active_platforms` 时按 `windows` 处理，以保留既有 Windows 席位并避免 Linux 自动取得席位。映射须覆盖全部固定席位，且席位须在其活动主机上有路径登记，缺项或无效值返回 `ACTIVE_PLATFORM_CONFIG`。

加载时核对两端所有已登记的端口，含非活动主机。不同席位的闭区间不能相交，共用端点也算重叠。同一编号在两端的区间须相同或一端完全包含另一端，实际只用活动主机登记的区间、PG 和代理端口。Windows 旧席位可以尚未分配端口；DEV-3、DEV-4 和已配端口的席位必须完整登记，Windows 区间不得包含 5432。

`start` 和 `bind` 使用指定的席位编号，`resume`、`record-pr`、`finish` 和 `handoff` 从已有任务取得编号，`resume --to-slot` 和 `handoff` 另核对接收席位。各入口先查全局 `active_platforms`。未知编号（如 DEV-5）返回 `SLOT`。已登记但活动主机在另一端时，即使没有本机路径也返回 `ACTIVE_PLATFORM`。Linux 上请求 DEV-4 即属此例。Windows 已退役的 DEV-1 和 INTEGRATION-1 仍在 Linux 活动，因此在 Windows 上请求这两个编号也返回 `ACTIVE_PLATFORM`。只有在活动主机上才继续核对本机席位状态与路径。

`status` 在每个席位的 `active_platform` 列显示登记值。若本机仍有非活动席位的登记任务或未完成的跨仓替换，`status` 在该席位下显示 `active_platform_error`，供总控核对。每台主机的状态只记录本机占用，活动主机以版本化登记为准。

DEV-4 和 INTEGRATION-2 分别复用原 Windows DEV-1 和 INTEGRATION-1 的 CP6 工作树，不新建、不移动，同一路径不得登记给两个席位。宿主总控先核对原任务已释放、仓库和路径相符、无未完成的跨仓替换。新版工具按 `previous_slot` 识别旧 DEV-1 和 INTEGRATION-1，发现不符时以 `SLOT_STATE` 停止，先核对并处理原占用。只读 `status` 不改写状态，下一次正常持锁写入才更新席位清单，保留历史任务和 DEV-2 的原绑定。实体席位工作树缺失时会报告布局错误。

恢复服务器开发后，每次迁移一个席位。总控按[统一政策](POLICY.md)完成旧主机的任务收尾，停止该席位的派发与 PostgreSQL 服务，核对两端占用，再提交只改 `active_platforms` 中该席位值的小 PR。合并后先让两台主机的可信工具和登记同步到采用提交，核对两侧 `status`，再在新主机领取席位。

## 开工、状态、收尾

```powershell
# 按活动主机选用。本机 DEV-2、DEV-3、DEV-4 和 INTEGRATION-2 用 manage.ps1，服务器席位用 manage.sh。
# 每次开工先看实时占用、Git目录、改动和进程
& D:/CP6/tools/worktrees/manage.ps1 status
& D:/CP6/tools/worktrees/manage.ps1 status --capacity
# 从所属仓最新远端main领取空闲席位，建立唯一任务分支
& D:/CP6/tools/worktrees/manage.ps1 start --repository CP6 --slot DEV-4 --task BUG-999 --owner COORD --target main
# 实施/修复持续使用返回的workspace和分支，PR按原项目流程审查合并
& D:/CP6/tools/worktrees/manage.ps1 record-pr --repository CP6 --task BUG-999 --owner COORD --pr <PR编号>
# 下列尖括号必须换成实际值；HEAD是最终源提交，不是合并后的main SHA
& D:/CP6/tools/worktrees/manage.ps1 finish --repository CP6 --task BUG-999 --owner COORD --head <完整源SHA> --outcome merged --pr <PR编号> --validation '实际验证/有效复用范围' --review '集中审查结果' --report <永久报告或PR链接> --dependencies-reviewed
# 暂缓：准确源HEAD已推送、开放PR已处置后可释放目录并保留分支
& D:/CP6/tools/worktrees/manage.ps1 finish --repository CP6 --task BUG-999 --owner COORD --head <完整源SHA> --outcome deferred --validation '已验证及未运行范围' --review '实际结果' --report <永久报告链接> --reason '具体缺失的合同决定' --next-action '决定后从origin/codex/bug-999恢复' --dependencies-reviewed
& D:/CP6/tools/worktrees/manage.ps1 resume --repository CP6 --task BUG-999 --owner COORD --head <已核实任务SHA> --reason '原阻塞已解除'
# 空闲席位跨仓替换；先remove后add，不占额外目录
& D:/CP6/tools/worktrees/manage.ps1 bind --slot DEV-2 --repository CP6.CRM --owner COORD
```

恢复服务器开发后，服务器集成验证在 Bash 中使用已保存到 `origin` 的候选 SHA，保持 detached，不为验证另建功能分支。

```bash
~/CP6/tools/worktrees/manage.sh start --repository CP6 --slot INTEGRATION-1 --task BUG-999-CHECK --owner COORD --source <远端已保存源SHA> --depends-on CP6:BUG-999
~/CP6/tools/worktrees/manage.sh finish --repository CP6 --task BUG-999-CHECK --owner COORD --head <同一源SHA> --outcome verified --validation '实际相关验证结果' --review '本任务检查结论' --report <原任务报告链接> --dependencies-reviewed
```

入口选用现有Python≥3.10（本机离线uv管理的3.13），不联网安装或建虚拟环境。Git和gh需已可用/认证。start可带`--baseline <完整SHA>`核实预期基线，`--depends-on CP6:任务编号`登记依赖；省略target使用所属仓配置，Handoff实际为`codex/t02c-entry-handoff-20260921`，没有main。

finish成功返回分支处置、目录状态和席位释放；失败保留占用。合并收尾按准确旧SHA定向删除本任务远端/本地分支，远端发生新提交则拒绝。本机主总控按政策核实并处置 GitHub 远端分支，再核对远端和收尾。中断finish核对记录可重试；中断bind须总控核对remove/add阶段，不自动重放删除。有价值依赖缓存阻止bind删除，先安排保留策略。没有强删或超额绕过开关。

每台主机的实时记录位于本机 CP6 Git 公共目录下的 `cp6-workspaces/state.json`。Windows 登记位置为 `D:/CP6/.git/cp6-workspaces/state.json`。OS 锁及原子替换保护本机四仓共同领取，禁止清空或复制来抢占。`--registry` 仅供候选验证或经审查的策略变更，状态仍由配置中的 CP6 主目录确定。验证候选工具时使用隔离的临时状态。任务记录含 PR、保存证明、原因和下一步。PR 在创建前为 null，由 `record-pr` 登记，`finish` 再次核实。

两平台的普通 `status` 仅读取登记，不创建状态文件、锁文件或目录。`--capacity` 额外扫描大小，`--output` 写指定报告。`start` 与 `finish` 会更新目标引用以核实远端。[inventory.py](../../../tools/worktrees/inventory.py)可通过 `--output <报告.json>` 出具详细盘点，它向已核实的 origin 查询已发布引用。没有 Git 元数据的目录仍需人工核实来源。

## 本机保全操作

按[本机保全暂缓](POLICY.md#本机保全暂缓)逐卡执行。以下变量均由主总控核实后提供，`$manage` 指向可信的 `manage.ps1`。普通远端暂缓、换席和跨机交接沿用原入口。

### 准备与批准

1. 核对 `status`、原 Owner、原开发席、任务、基线和完整分支头。先核实本机保存的 `origin/main` 与实际远端目标相同。另行处置开放 PR，检查未登记消费者和本机资料，停止相关进程。写入口会查询远端和 PR，无法确认时停止。
2. 主总控在本机固定磁盘上为每卡准备一个全新专用目录，位于所有仓库和工作树之外。用 `git bundle create <全新绝对路径.bundle> refs/heads/<原短分支名>` 保存完整历史。只列这一条引用，不给范围、过滤或前置提交。先确认包文件与同目录的 `cold.git` 均不存在，禁止覆盖。另存非空回执。路径不得经过链接、重解析点或网络盘，文件不得共用硬链接。
3. 主总控在 CP6 公共 Git 目录的 `cp6-workspaces/local-approvals/` 下独立保管逐单批准。文件名为批准 JSON 原始字节的小写 SHA256 加 `.json`，编码 UTF-8。限制目录写权限，仅允许主总控签发。摘要用于核对原件，权限来自宿主对批准目录和登记的管理。不要把批准、回执、备份或登记副本放入版本库。

| 批准字段 | 必填内容 |
| --- | --- |
| `authority`、`approved`、`action` | `cp6-local-lead`、布尔值 `true`、本次命令名 `defer-local` 或 `resume-local` |
| `repository`、`task`、`owner`、`slot`、`branch` | `CP6` 和原登记的任务、负责人、席位、短分支名 |
| `lease_updated_at`、`base`、`head`、`target_head` | 任务记录当前 `updated_at`、原基线、任务头、核准的当前目标头。Git 提交均为 40 位小写 SHA |
| `remote_head` | 无同名远端时显式填 `null`，否则填已核准的严格祖先 SHA |
| `bundle`、`bundle_sha256`、`receipt`、`receipt_sha256` | 包和回执的本机绝对路径及各自原始字节的 SHA256 |
| `review_interrupted`、`publish` | 按实际审核中断情况填布尔值，发布固定为 `false` |
| `defer_approval_sha256` | 仅恢复时必填，指向原暂缓批准的摘要 |

### 暂缓与只读演练

```powershell
$identity = @('--repository', 'CP6', '--task', $task, '--owner', $owner, '--head', $head)
& $manage defer-local @identity --approval-sha256 $approval --reason $reason --validation $validation --next-action $next --dependencies-reviewed
```

工具从空裸库在 `cold.git` 独立还原，核对单一引用、提交、树、祖先和对象完整性。成功后复核 `status` 中的 `status=outcome=deferred`、`seat_released=true`、`branch_disposition=retained-local-bundle`、`review=BLOCKED` 和原席空闲。单卡 `proof` 含 `method=local-bundle-v1`、`ref`、`head`、`tree`、`base`、`bundle`、`bundle_sha256`、`cold`、`remote_head`、`receipt_sha256`、`approval_sha256`、`publish=false`。在仓外留存该任务完整 JSON 对象供演练，不复制整份状态库。

新记录写入短值 `BLOCKED`。以下两种 `verify-local` 用法还兼容一类旧记录。其 `review` 必须逐字等于 `BLOCKED，未通过独立复核，不得推送、重投或合并。`，没有 `local_resume_eligible` 字段，`proof.independently_restored` 为布尔值 `true`，且包与裸库为同一目录下的 `<名称>.bundle` 和 `<名称>.restore.git`。只读演练检查批准与回执的摘要格式，仍须从包独立还原。保留原记录，不据此恢复、换席、交接、重投或发布。

1. 原仓可用时运行 `& $manage verify-local @identity`。原仓不可用时，使用独立的可信工具、策略副本和单卡记录执行下列命令，保持包与裸库的登记路径。无需连接远端或借用原仓对象。
2. 核对退出码为 0、返回的分支、提交、树与独立留存值一致且 `publish=false`。工具检查原裸库，再在全新临时空裸库中离线验包、还原并运行完整 `fsck`。可按已知提交核对所需文件。演练不改登记、原件或工作区，不证明已获恢复授权。

```powershell
& $manage --registry $policyCopy verify-local @identity --record $recordCopy
git --git-dir=$cold rev-parse "$head^{tree}"
git --git-dir=$cold show "${head}:$trackedFile"
```

保全范围仅为 Git 提交可达的历史、树和文件。Git LFS 指针不含外部大文件，子模块引用不含其仓库内容。依赖外部对象时须另行核实保全，不能据此宣称完整业务环境可恢复。工作区改动、未跟踪和忽略资料、数据库、运行配置及缓存均不作为备份内容。

### 限定恢复与中断

暂缓和恢复在切换后核对 PR、依赖和保全包，再查询远端目标、原分支及同任务变体。最后一次远端查询返回后，工具在本机复核独立裸库、保全包、索引、工作区与进程，回读已保存的目标和本地分支，按原批准比对本地与远端引用，再核对批准、回执及登记。全部相符才清除 `local_pending`，期间不再等待远端。失联或不符时保留中间状态、原席占用和保全文件。登记锁只保护本机登记，各项最后一次核对与落盘之间仍可能发生变化。

只允许 `local_resume_eligible=true` 且原批准和新批准均明确未中断审核的任务。原开发席须仍绑定同仓、空闲、分离在核准目标头，原分支仍精确指向暂缓提交。以新批准调用 `& $manage resume-local @identity --approval-sha256 $newApproval --reason $reason --dependencies-reviewed`。工具复验原批准、回执、包和裸库，只检出原分支，保留 `BLOCKED` 和保全历史，不自动派工。没有资格、原件缺失或分支漂移时停止，不重建或覆盖分支。

文件操作或登记中断后先由主总控核对 `status`、实际检出和所有原件。最终登记已生效时不重复执行。若仍有 `local_pending`，原席保持占用，仅由主总控按完全相同的批准、参数和证据人工复核原操作，已完成的切换不重放。尚未写入占用标记但已留下裸库时保留原件，另备新目录并重新逐单批准。自动审核中断一律停止交回，禁止续投或换路重试。

## 本机换席续接

不带 `--to-slot` 的 `resume` 仍在原席续接。换席前按[换席准入](POLICY.md#暂缓任务本机换席)核实两端占用、实例和保存证明。例如 BUG-999 在 Windows DEV-2 暂缓，原席仍绑定 CP6，改由空闲且已绑定 CP6 的 DEV-4 续接：

```powershell
& D:/CP6/tools/worktrees/manage.ps1 resume --repository CP6 --task BUG-999 --owner COORD --head $head --reason '原阻塞已解除，改由 DEV-4 续接' --to-slot DEV-4 --old-instance-dir $oldData
```

`$head` 是暂缓时回读的完整任务 SHA。按原派工和运行记录逐个传 `--old-instance-dir <绝对路径>`，例如测试运行输出下各分区及恢复副本的实际 `data` 目录，不传整个证据目录。只有确认未使用外部隔离实例才改传 `--no-old-instance`。Linux 用 `manage.sh` 和同样的参数，在本机两个活动开发席之间换席。

Codex 会话可能记住旧工作树和 `/tmp` 路径。总控须把以下三项写入续跑派工卡并通知执行方，不能让执行方沿用旧会话猜测：

1. 新席位及 `workspace` 的绝对路径，切换到此目录后再执行。
2. 新席位的 `port_range`、`pg_port`、`proxy_port`。本例为 55950–55999、55950、55951。
3. 旧 `/tmp` 证据是否仍可用。可用时列出已核实的路径与适用范围；不可用时列出重取或复跑步骤。

## 容量提醒

当前范围基线51.156 GiB，包含四主目录及嵌套资料、CP6容器、发现的其他CP6 Git树、C盘既有CP6规划报告/归档及检查点；嵌套去重，链接不跟随而报告。**总量≥60 GiB、单席位≥8 GiB、C盘空闲<25 GiB或D盘空闲<50 GiB**提醒，先定位增长原因，不按数字删成果。C/D卷实际空闲另列，受其他进程影响，不冒充任务释放量。不能移到C盘/其他容器/归档来绕过统计。

## 客户端需要手动设置

只读核实本机 **OpenAI.Codex 26.1013.3656.0** 安装代码：新聊天有 **Worktree / New worktree** 开关，文案说明先创建树再开始聊天；设置包含 **Automatically delete old worktrees** 和 **Auto-delete limit**。AGENTS无法在代理开工前拦截客户端创建。

1. 将已有固定席位路径作为 **Local** 项目打开，新聊天前关闭 **Worktree / New worktree** 开关，移除已选中的`/worktree`模式；不要选择创建新工作树。
2. **Settings → Worktrees → Automatically delete old worktrees** 开启，**Auto-delete limit** 填6，移开焦点或按Enter保存。固定席位作为项目根保留；重要受管聊天可Pin。客户端代码保护项目根及已固定/运行中聊天。
3. 客户端保留6个不等于CP6可以额外开6个，也不接管所有手工Git目录；其删除前快照机制不能替代本项目Git保存与容量检查。

本轮无界面控制工具，未修改客户端设置。脚本会拒绝配额/占用/仓库/基线/未保存文件/未证实采用等错误，但原生Git、文件复制、改名隐藏的重复任务、未知外部写入者仍依赖任务遵守与总控检查，不是系统级拦截器。
