# Linux 席位迁移

## 当前状态

四仓目前只在本机开发，由本机主总控独立核对卡号、占用和互斥资源。服务器开发和副总控暂停，恢复须由用户另行决定。[本机开发决定](../decisions/DECISION-20261224-local-only.md)

本机上限 3 开发 + 1 复核（试行期 2026-12-29 至 2027-01-05，退回后为 2 开发 + 1 复核），复核席为 INTEGRATION-2。DEV-2、DEV-3 由 Windows 派发，Linux 只保留登记。DEV-1 和 INTEGRATION-1 仅在 Linux 登记，暂停派工。DEV-4 和 INTEGRATION-2 仅在 Windows 登记。[试行决定](../decisions/DECISION-20261229-third-seat-trial.md)、[活动主机登记](REGISTRY.md#活动主机与跨主机配额)、[统一工作区政策](POLICY.md)

本页其余内容是服务器的登记资料和操作步骤，用户决定恢复服务器开发后才用于派工。

## 历史安排

以下为首次迁入服务器的历史顺序。按《DEVOPS-LINUX-03 搬迁检查单》第 2 节逐席切换，顺序为 DEV-2 → DEV-1 → INTEGRATION-1 → 总控。DEV-2 在 WP12-18 合并且 Windows 侧席位收尾后切换。DEV-1 须等用户决定 WP08-04 的处置方式，且总控确认 Windows 侧 DEV-1 已按政策收尾并释放后，才能切换：若决定合并，先核实远端已采用；若决定暂缓，先保存并回读精确的远端提交，处置好开放的 PR，再按暂缓流程释放席位。用户决定前，DEV-1 留在 Windows。两卡复核完成后迁 INTEGRATION-1。每个席位通过全部 S1–S7 冒烟检查后，才迁下一席。三席均通过冒烟且迁移准备卡第 6、7、8 项已有结论后，最后迁总控。

服务器暂停前，本机 Windows 与 `cp6dev` 按[两机决定](../decisions/DECISION-20261216-two-host.md#两机长期联合开发)联合开发，服务器负责 DEV-1、DEV-3 和 INTEGRATION-1，主副总控按 `DUAL_LANE_SERIAL` 共同核对卡号、占用和互斥资源。恢复服务器开发时，四仓跨主机合计仍最多 4 个开发席位和 2 个集成席位，切换席位主机须单独提 PR、两端同步并完成冒烟。

## 登记和端口

Linux 登记中的 `@home/` 路径从运行用户家目录解析。四仓主目录依次为 `~/CP6`、`~/CP6.CRM`、`~/CP6.Platform`、`~/CP6.AI-Handoff`。实时状态位于 CP6 Git 公共目录的 `cp6-workspaces/state.json`。`tools/worktrees/manage.sh` 默认读取其所在 CP6 检出中的登记。总控在可信主目录执行 `status`、`start`、`resume` 和其他已授权的生命周期命令。[固定工作区登记](REGISTRY.md)

席位的活动主机由登记文件中的 `active_platforms` 决定。总控完成旧主机收尾并将该席位的活动主机登记同步到两端后，即可在 Linux 上为该席位执行 `start`、`resume` 或 `bind`，并进行本席位的冒烟检查。[活动主机切换流程](REGISTRY.md#活动主机与跨主机配额)

| 席位 | 工作树 | 保留区间 | PostgreSQL socket 端口号 | 沙箱代理端口 |
| --- | --- | --- | --- | --- |
| DEV-1 | `~/CP6-worktrees/dev-1` | 55440–55464 | 55440 | 55441 |
| DEV-2 | `~/CP6-worktrees/dev-2` | 55471–55479 | 55471 | 55472 |
| DEV-3 | `/home/cp6/CP6-worktrees/dev-3` | 55850–55899 | 55850 | 55851 |
| INTEGRATION-1 | `~/CP6-worktrees/integration-1` | 55480–55499 | 55480 | 55481 |

方案 A 下，每个 PG 用户服务独占 `~/.local/share/cp6-seats/<席位>/pgdata` 和 `socket`，禁用 TCP 监听。进入沙箱后使用 `PGHOST=/cp6/pg`、该席位的 `PGPORT`、`PGUSER=cp6_seat`、`PGDATABASE=cp6_dev`。宿主授权 peer 登录到可创建数据库的普通角色，集群管理员没有席位连接入口。若需要超级用户权限的验收，须由总控在本卡范围外另行决定。

两种方案下，归还席位前都须先由总控停止本席位的派发和 PostgreSQL 服务。

Linux 宿主的系统服务例外仅适用于 systemd 分配的同一有效 UID 的 `/user.slice/user-<uid>.slice/user@<uid>.service/app.slice/ssh-agent.service`。该服务不可转储，读取 `cwd` 或 `exe` 可能被拒绝。仅当 cgroup 完全匹配、链接未缺失且可读链接未指向席位时，扫描器才按此例外跳过权限拒绝。进程名和命令行不能作为豁免依据，其他无法确认归属的进程仍报 `PROCESS_SCAN_PARTIAL`。

## 开发席与复核席的构建目录

查看 `status` 的 `workspace_checks`，先处理 `dirty` 和 `local_files`，再按[同席保留规则](POLICY.md#同席保留构建输出)区分两类目录。

- `retained_caches` 只列仓库根下的 `cp6.web/node_modules/`。开发席与复核席均可在 `start`、`resume`、`finish` 时保留本席依赖缓存，无须补登记。接收跨机交接时也可保留接收席自己的缓存。按当前锁文件核实依赖，有变化就重新安装。缓存中的 `.env`、`*.log` 等私有文件仍报 `LOCAL_FILES`。跨仓 `bind` 发现依赖缓存会报 `RETAINED_CACHE`，先核实并保全缓存，避免移除工作树时丢失。
- `build_outputs` 列出受跟踪项目的 `bin/Release/`、`obj/`。仅开发席成功 `finish` 后登记到 `retained_build`，供同主机、同仓、同席、同路径下一次领取复用。下一卡仍须按当前源码还原、编译并验证，不得拿旧目录执行 `--no-build`。时间戳或 SDK 可疑时，使用 `dotnet build -c Release --no-incremental` 强制重建受影响项目。复核席独立构建，复核、跨仓替换和换主机接收不得留下编译输出。未确认归属或仍需保留的文件先报告总控，不批量删除。

## 跨主机续接暂缓任务

服务器暂停期间不使用本节步骤。

下面以 Linux 开发席已按 `deferred` 释放的示例任务 BUG-999 交给 Windows DEV-4 为例。两端按[统一政策](POLICY.md#暂缓任务跨主机交接)先核对 `status`。将示例任务、仓库、Owner、席位和路径换成派工值，`head` 与 `$head` 均使用从原机回执独立核实的完整 `finished_head`。

```bash
# 原机总控在派工目录保存单卡交接单，命令成功后再通过已有可信通道交接
~/CP6/tools/worktrees/manage.sh handoff --repository CP6 --task BUG-999 --owner COORD \
  --head "$head" --to-slot DEV-4 > "$dispatch/handoff.json"
```

```powershell
# 接收机总控在本机读取已核对的单卡交接单
Get-Content -LiteralPath "$dispatch/handoff.json" -Raw -Encoding UTF8 |
  & D:/CP6/tools/worktrees/manage.ps1 start --repository CP6 --slot DEV-4 --task BUG-999 --owner COORD --continue-from $head
```

反向交接时，Windows 端将 `handoff` 输出用 `Set-Content -Encoding UTF8` 写入派工目录，Linux 端用 `manage.sh start ... --continue-from "$head" < "$dispatch/handoff.json"`。交接不改变活动主机映射。若远端已变、出现开放 PR、交接方向有误或本机已有登记，停止领取并由两端总控核对，禁止覆盖原记录。已有 WP08-04b 和 WP08-04b-WIN 按原安排收尾。

## 长期运行方式

2026-12-16，用户确认 `cp6dev` 长期采用方案 B。总控经 `manage.sh` 登记席位，再从该席位的工作目录用 `systemd-run --user` 直接运行 `codex exec`。开发席和需要运行测试的复核席与本机 Windows 一致，长期使用 `--sandbox danger-full-access`。只做静态阅读的复核可用 `--sandbox read-only`。派工目录提供任务输入，并保存本次回执 `RECEIPT.md`。

方案 B 缺少方案 A 的 bwrap 网络隔离、由 root 管理的可信安装和 Unix socket 出口代理。总控只使用已有且已授权的凭据，不为席位进程开放对外监听端口，并在每次派发前确认同一席位没有运行中的 Codex 进程。每个席位同一时刻只运行一个 Codex 进程。

`danger-full-access` 下 Codex 不受文件和网络沙箱限制。派工卡须写明可写路径和禁止事项，总控交付前核对工作树差异、席位外路径和本席进程。

方案 B 下，测试用的 PostgreSQL 和 HTTP 宿主可监听 `127.0.0.1` 上本席端口区间内的端口（与本机席位一致），不得监听非回环地址，不改防火墙。VSTest、testhost 等测试工具内部握手自动分配的 `127.0.0.1` 临时端口不计入本席区间，与本机 Windows 席位一致，无需编写 LD_PRELOAD 等端口垫片。这些端口同样只能在回环地址上。「登记和端口」中 PostgreSQL 禁用 TCP、沙箱内经 Unix socket 连接的规则仅适用于方案 A。

按用户 2026-12-14 指示，`cp6dev` 迁移账号的 `~/.codex/config.toml`（权限 600）全局设置 `approval_policy = "never"` 和 `sandbox_mode = "danger-full-access"`，使非交互的 `codex exec` 不因审批请求中断。该文件对迁移账号下所有 Codex 会话生效，包括交互式会话。2026-12-14 DEV-2 冒烟时，`workspace-write` 下 PostgreSQL 的 Unix socket 绑定被拒，VSTest 的回环 TCP 通道未能建立。

### Codex 入口与参数

`verification` 是 `manage.py` 为集成席记录的验证类型，不是 `linux_seat.py` 的派发模式。生命周期工具只管登记和 Git，不启动 Codex。下表区分脚本实际生成的命令与总控直接启动的方案 B；`…` 表示该次生命周期或派工参数。

| 入口 | 模式 | 实际命令或行为 | 沙盒 | 审批 |
| --- | --- | --- | --- | --- |
| Windows `manage.ps1` | 开发、`verification` 及其他子命令 | `& $taskPython -B $entry @args`，有管道时转发标准输入给 `manage.py` | 不传 | 不传 |
| Windows `manage.py`、Linux `manage.sh` → `manage.py` | 开发席 | `python -B manage.py start …` 或 `resume …`，检出任务分支，不生成 Codex 命令 | 不传 | 不传 |
| 同上 | `verification` | `python -B manage.py start … --source <SHA>`，分离检出；省略 `--source` 时取目标提交 | 不传 | 不传 |
| 同上 | `status`、`bind`、`handoff`、`record-pr`、`finish` | `python -B manage.py <子命令> …`，无 Codex 子进程 | 不传 | 不传 |
| Linux 方案 A `linux_seat.py` | `seat` | `/cp6/codex --ask-for-approval never exec --sandbox workspace-write --skip-git-repo-check --output-last-message /result/RECEIPT.md -` | `workspace-write` | `never` |
| Linux 方案 A `linux_seat.py` | `review` | `/cp6/codex --ask-for-approval never exec --sandbox read-only --skip-git-repo-check --output-last-message /result/RECEIPT.md -` | `read-only` | `never` |
| Linux 方案 A `linux_seat.py` | `verification` 或其他值 | 派发请求校验拒绝，不生成命令 | 不适用 | 不适用 |
| Linux 方案 B，总控直接启动 | 开发或需运行测试的复核 | `systemd-run --user … codex exec --sandbox danger-full-access …` | `danger-full-access` | 账号配置 `never` |
| Linux 方案 B，总控直接启动 | 仅静态复核 | 可用 `systemd-run --user … codex exec --sandbox read-only …` | 可选 `read-only` | 账号配置 `never` |

Windows 总控也在登记后另行启动 `codex exec --sandbox danger-full-access …`，审批不由 `manage.ps1` 或 `manage.py` 设置。Linux 长期运行的方案 B 不经过方案 A 的 bwrap 入口，不能据此放宽方案 A 的权限。

### cp6dev 上的 HTTP 超时复跑

先看 TRX 的异常和调用栈。若首次登录在 `api/auth/login` 达到 `HttpClient.Timeout`，在本席停止编译后用 `--jobs 1` 和 `--http-timeout-seconds 60` 串行复跑。下面的例子沿用 DEV-2 在 Linux 独占 55471–55479 时的参数，复跑时须改用本席位实际登记的区间。输出目录要短，给临时库的 Unix socket 留出空间。

```bash
root=$(mktemp -d /tmp/cp6.XXXXXX) &&
python3 eng/development/run-cp6-tests.py --output "$root/r" \
  --pg-bin /usr/lib/postgresql/18/bin --ports 55471-55479 --jobs 1 \
  --http-timeout-seconds 60 \
  --filter 'FullyQualifiedName=CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests.EngineeringProduct_actual_HTTP_creation_replay_and_current_revocation'
```

仅 Linux 提供此选项，取值为 1 至 86400 的整数秒。显式指定时覆盖本次运行的 `CP6_TEST_HTTP_TIMEOUT_SECONDS`，并在 `summary.json` 记录 `http_timeout_seconds`。省略时沿用环境变量或各宿主默认值。调用方显式指定的时限仍然优先。

分别核对 `--timeout-seconds`（单条工具命令）、`CP6_TEST_PROCESS_TIMEOUT_SECONDS`（DatabaseInit 每次启动，默认 180 秒）和 `CP6_TEST_DATABASE_WAIT_SECONDS`（等待数据库条件，默认 8 秒）。调高 HTTP 时限不会改变这三项。锁等待必须实际观察到目标查询，子进程必须达到用例要求的退出结果。保留原始失败和复跑 TRX，按相同用例比较。

DEVOPS-LINUX-04 在 cp6dev 上用 `b2986d84` 的 Release 测试副本、PostgreSQL 18.7 和临时计时日志串行对照。上例与 `OperationLog_query_first_completes_before_the_current_permission_revocation` 在默认 30 秒下均登录超时，60 和 90 秒下均通过。60 秒组中，12 个宿主首次观测到的登录耗时中位数为 32.19 秒，同期每次登录的 11 次建连合计中位数为 1.04 秒。90 秒没有消除独立的 [8 秒围栏等待](../../../CP6.Tests/Erp/StockTenantPausePostgreSqlTests.cs#L229)。这组数据只支持定向复跑，不能据此提高全局默认时限或弱化数据库认证。

## 方案 A 的可信安装和用户服务

方案 A 启用前由用户以 root 从已核实提交安装 `/opt/cp6-seat/`。安装 `linux_seat.py`、`linux_runtime.py`、`registry_config.py`、`process_scan.py` 以及登记 `registry.json`。已审查的 Codex 原生二进制固定在 `bin/codex`。入口验证文件及父目录归 root，且组和其他用户无写权限。宿主提供已有的 Python 3.10+、bwrap、cgroup v2、systemd 用户管理器和登记指定的 PostgreSQL 18。独立命名空间预检失败时服务停止。

将 `tools/worktrees/systemd/` 的模板安装到迁移账号的 `~/.config/systemd/user/`，通过 `systemctl --user daemon-reload` 读取。所有服务和定时器只使用用户管理器。模板没有自动启用，系统管理器或 root 运行会被入口拒绝。备份定时器经总控启用后仅在本机备份状态 JSON 到 `~/.local/state/cp6-seat-control/backups/`，按 UTC 02:15 触发，留存由总控复核处置。

由总控预建权限为 `0700` 的控制根、派发根、数据根及以下文件父目录。

| 路径 | 用途 |
| --- | --- |
| `~/.local/state/cp6-seat-control/requests/<席位>.json` | 总控在席位占用登记后写入派发请求 |
| `~/.local/state/cp6-seat-control/credentials/<席位>/auth.json` | 单独授权给该席位的 `0600` 认证文件，以只读方式挂载 |
| `~/.local/state/cp6-seat-control/runs/<席位>/` | 宿主每个启动实例的日志和只读 Git 快照 |
| `~/.local/state/cp6-seat-control/proxy/<席位>.sock` | 经批准的可选出口，绑定到该席位的私有回环端口 |
| `~/CP6-test-artifacts/dispatch/<席位>/<卡号>/PROMPT.md` | 总控准备的派工内容。同目录下每次启动独占一个实例目录写结果 |

请求严格包含 `task`、`mode` 和 `dispatch` 三个字段。`task` 必须等于当前活动卡号。`mode` 用 `seat` 允许写该席位文件，首轮复核用 `review` 并以只读方式挂载工作树。`dispatch` 是表中对应席位、卡号目录的绝对路径。总控先完成宿主登记并启动本席位 PG，核实 socket 出现后启动 `cp6-seat@<席位>.service`。派发入口完成全部校验后才为当次 systemd `InvocationID` 建新目录。重试生成独立结果，历史产物原样保留。

沙箱只挂载指定系统工具、任务输入和本席位资源，使用临时 `CODEX_HOME`。Git 可读取本卡 HEAD、索引及仓库对象，写入和提交由总控审查工作树后在宿主完成。宿主认证目录、共享缓存、其他工作树、Git 公共目录、systemd 用户总线以及状态和派发登记均留在宿主。Codex 内层沙箱继续以本次模式运行。最终答复保存为当次结果目录中的 `RECEIPT.md`，持续日志由宿主保存。

沙箱的网络命名空间不连接宿主网络。需要模型服务时，出口由总控另行提供，经私有 Unix socket 通往符合授权的 HTTP 代理。宿主端须按当次批准的模型服务域名限制 CONNECT 目标，拒绝本机、内网及未批准目的地。席位服务不会部署或配置宿主代理。没有批准的 socket 时，私有网络内启动的进程无法访问模型服务。所需脱机检查仍可在 Windows 运行。

值守可启用 `cp6-seat-watchdog@<席位>.timer`。它依据当前用户服务的启动实例，只检查宿主日志文件时间，拒绝符号链接、硬链接和特殊文件。超过 15 分钟未更新时写入宿主日志，由总控按派工卡的预算处理。

## 方案 A 验收

方案 B 下迁移席位仍须逐席通过 S1–S7 冒烟。若另行决定启用方案 A，须先完成可信安装，复核 Unix socket 出口代理只放行已批准的模型服务域名，并通过下述实机验收。

在 Windows 或 Linux 可先通过 `python -I -B tools/worktrees/run_tests.py` 运行席位工具单测。入口为测试子进程构造独立环境，`--scratch` 可指定临时目录。

方案 A 的实机验收使用一次性隔离夹具验证 PID、网络和其他命名空间，以及宿主回环、用户总线和他席位 socket 不可见。对宿主 `.codex`、Git 公共目录、他席位目录和派发登记做四项写入拒绝探针，先确认使用的是专用夹具。用两个席位分别验证 PG 连接和数据隔离，确认任务角色无法执行服务器程序。验证 `review` 目录只读、`seat` 工作树可写、两种模式均能保存回执、重复启动保留旧实例，以及授权代理只通往约定的目标。总控记录每项实机验收证据。
