# DEVOPS-LINUX-02 交付

| 项目 | 记录 |
| --- | --- |
| 基线 | 已核实 `origin/main` 为 `ae3468b948efae6c69c2f21a3314d0cc4f440c46` |
| 席位与分支 | `DEV-1`，`CP6-EXEC`，`codex/devops-linux-02` |
| 依据 | 派工卡 DEVOPS-LINUX-02、Linux 移植草案卡 2、PR #1404 文字复核回执 F01–F15 |
| 交付出口 | 总控复核该本地提交。Linux 实机复核试点和主机采纳由合并后独立卡验收 |

本卡重做双平台登记、Linux 派发、席位 PostgreSQL、systemd 用户服务和看门狗。Windows 保留原有工作目录、额度、生命周期命令和 schema 2 状态。Linux 联调采用严格的宿主边界，席位内可读取 Git 快照，提交由总控审查任务文件后在宿主分支完成。代码与验证范围限席位工具和治理文档。[Linux 操作说明](../../../development/worktrees/LINUX.md)

## 原验收与证据

| 项 | 处置与实现 | 本地验证 |
| --- | --- | --- |
| F01 | 临时 `CODEX_HOME`，每席位认证文件只读，内层保留沙箱。`linux_seat.sandbox_arguments`、`codex_arguments` | `test_only_seat_and_results_can_map_to_host_writes`、`test_probe_requires_four_protected_writes_to_fail` |
| F02 | Git 对象和合成的元数据只读，Git 公共目录、席位状态及派发登记留在宿主。`linux_runtime.git_view`、`linux_seat.sandbox_arguments` | 挂载写入白名单及四路径拒绝探针 |
| F03 | 先校验卡号、模式、活动租约和各目录的包含关系。每个启动实例使用新目录。`linux_seat.plan_dispatch`、`linux_runtime.launch` | `test_invalid_task_mode_and_cross_seat_dispatch_leave_existing_result_untouched`、`test_dispatch_root_config_cannot_overlap_worktrees_or_control` |
| F04 | 私有网络和明确的挂载白名单，授权出口只经本席位代理 socket，开发角色无服务器程序和服务器文件权限。`linux_seat.sandbox_arguments`、`linux_runtime.pg_access_rules` | `test_proxy_exposes_only_registered_socket_and_local_port`、`test_preflight_requires_independent_pid_and_network_before_start`、离线 PG 权限检查 |
| F05 | 比较命名空间和实际 `/proc` 视图，核对只读和可写挂载，最后执行四项保护路径探针。任何失败结束派发。`linux_seat.probe_isolation`、`linux_runtime.run_sandbox` | `test_preflight_rejects_proc_bound_to_outer_pid_view`、`test_preflight_failure_never_runs_codex_or_tries_a_weaker_command` |
| F06 | systemd 使用固定安装路径，验证源码、配置、二进制及父目录的所有权和权限，之后才导入宿主模块。`linux_seat.trusted_file`、`main` | `test_readonly_trust_check_refuses_user_writable_install_parent`、用户单元解析 |
| F07 | 备份定时器为可独立启用的用户单元，运行时核对当前用户实例，仅本地备份状态 JSON。`cp6-seat-backup.*`、`linux_runtime.backup` | `test_user_units_and_watchdog_point_to_trusted_launcher` |
| F08 | 各席位具有独立集群、socket、端口区间。沙箱挂载本席位 socket，禁用 PG TCP。`registry.json`、`linux_seat.postgres_arguments`、`linux_runtime.postgres` | 端口交叠拒绝、正确 PG 挂载、离线开发库与普通角色创建 |
| F09 | 只依据当前用户服务 `InvocationID`、`MainPID` 和实时 cgroup 归属派发及 PG 进程，核对不完整时拒绝生命周期操作。`process_scan.linux_matches`、`GitBackend.workspace_processes` | `test_managed_cgroup_requires_live_unit_and_matching_main_pid`、`test_malformed_cgroup_cannot_be_used_to_confirm_idle_seat` |
| F10 | 通过 `/proc/<pid>/status` 取有效 UID，限定 NUL 分隔参数的读取长度，结果仅输出匹配 PID 和进程名。`process_scan.process_uid`、`read_cmdline` | `test_foreign_uid_cmdline_is_never_opened_and_owned_values_are_not_returned`、`test_proc_status_supplies_uid_even_if_kernel_changes_directory_owner` |
| F11 | 看门狗依据当前服务实例，使用拒绝链接和特殊文件的打开方式检查时间。`linux_runtime.watchdog`、`linux_seat.open_protected` | `test_watchdog_rejects_link_special_file_and_hard_link` |
| F12 | `status` 仅读现有状态，Windows 只读复用既有锁，兼容无锁的旧状态。`Manager.status`、`exclusive` | 首读零写入、Windows 真实文件锁并发用例、现有状态和锁文件 SHA-256 及修改时间对照 |
| F13 | `DUAL_LANE_SERIAL` 政策同步，Windows 继续开发，Linux 单席位复核试点另行授权。`AGENTS.md`、`POLICY.md`、`LINUX.md` | Windows 五组路径与容量登记与旧版一致，台账现有双线模式复核 |
| F14 | `admission` 和 `retained_inventory` 同列 Windows 与 Linux 入口。`registry.json` | `test_windows_and_linux_resolve_independently` |
| F15 | 测试入口新建子进程环境和临时家目录，Git 读取使用具名白名单。`run_tests.py`、`inventory.git` | `test_suite_constructs_child_environment_without_host_values`、用隔离入口执行完整单测 |

## 验证和分支处置

- Windows 席位工具单测共 45 项，既有 `test_manage.py` 与 `test_inventory.py` 合计 24 项，新增 20 项双平台及隔离用例和 1 项测试环境用例。Windows 现有登记由已安装的席位工具读取，候选读取逻辑与所有持久字段一致，运行前后状态和锁文件哈希及修改时间一致。
- 本机已有的 PostgreSQL 18 以离线单用户模式核对开发库、普通角色及服务器端程序执行与文件权限。临时数据在卡片工件工作目录下产生并清理。
- Linux bwrap、用户服务、代理和 PG socket 的实机联调留给合并后的试点。Windows 用例检查参数、协议和模拟拒绝，产品测试及远端 Actions 本卡未运行。
- 本地任务分支和 DEV-1 占用留待总控复核。分支未推送，未建 PR，DEV-1 未释放。
