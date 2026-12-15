#!/usr/bin/env python3
"""按 PostgreSQL 夹具分区运行 CP6.Tests，保留发现、过滤和 TRX 证据。"""

import argparse
from collections import Counter, defaultdict
from concurrent.futures import ProcessPoolExecutor
from dataclasses import dataclass
import hashlib
import json
import multiprocessing
import os
from pathlib import Path
import re
import shutil
import signal
import socket
import subprocess
import sys
import time
import xml.etree.ElementTree as ET


REPO = Path(__file__).resolve().parents[2]
PROJECT = "CP6.Tests/CP6.Tests.csproj"
CLI_FOLDER = Path("tools/CP6.TenantStorage")
ORDER = "CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests."
SEPARATE = (
    "Business_partner_original_proof_matches_real_commands_and_denies_unverified_sources",
    "Integration_ops_exposes_authenticated_main_catalog_on_postgresql",
)
CRM_CLASSES = (
    "CrmBaselineCrossRepositoryPostgresTests",
    "CrmNativeBaselineCrossRepositoryPostgresTests",
    "CrmNativeIngressCrossRepositoryPostgresTests",
)
CRM_METHODS = (
    "Inquiry_service_context_actual_TLS_controller_to_separate_CRM_submit_transaction",
    "Inquiry_retention_actual_TLS_controller_to_CRM_current_service_transaction",
    "Inquiry_export_service_v2_actual_TLS_requires_independent_privacy_authority",
)
CRM_ENVIRONMENT = (
    "CP6_PGT017_BRIDGE",
    "CP6_CRM_CROSS_PROJECT",
    "CP6_CRM_CROSS_ARTIFACTS",
    "CP6_CRM_CROSS_RESULTS",
    "CP6_CRM_PG_SETTINGS",
    "CP6_WP0206_CRM_ASSEMBLY",
)
COLLECTION = re.compile(r'^\s*\[Collection\("([^"]*Postgres[^"]*)"\)\]', re.M)
CLASS = re.compile(r"\b(?:public|internal)\s+(?:(?:sealed|partial|abstract)\s+)*class\s+(\w+)")
NAMESPACE = re.compile(r"\bnamespace\s+([\w.]+)")
DISPLAY_NAME = re.compile(r"^ {4}([\w.+]+\.[\w]+)(?:\s*\(|\s*$)")
RUN_SETTINGS = ("RunConfiguration.MaxCpuCount=1", "xUnit.MaxParallelThreads=1",
                "xUnit.ParallelizeTestCollections=false")


@dataclass
class Group:
    name: str
    expression: str
    methods: Counter
    order: bool = False


@dataclass(frozen=True)
class Run:
    dotnet: Path
    pg_bin: Path
    output: Path
    config: str
    timeout: int
    selection: str

    def test(self, expression="", *options):
        arguments = [str(self.dotnet), "test", PROJECT, "-c", self.config, "--no-build", "--no-restore"]
        filters = [item for item in (self.selection, expression) if item]
        if filters:
            arguments.extend(("--filter", "&".join(f"({item})" for item in filters)))
        return [*arguments, *options, "--", *RUN_SETTINGS]


def executable(directory, name):
    return directory / (name + ".exe" if os.name == "nt" else name)


def write_json(path, data):
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def stop_tree(process):
    if process.poll() is not None:
        return
    if os.name == "nt":
        subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"],
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
    else:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
    if process.poll() is None:
        process.kill()
    process.wait()


def command(arguments, log_path, timeout):
    isolation = {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP} if os.name == "nt" else {
        "start_new_session": True,
    }
    with log_path.open("wb") as log:
        with subprocess.Popen(arguments, cwd=REPO, stdout=log, stderr=subprocess.STDOUT, **isolation) as process:
            try:
                return process.wait(timeout=timeout)
            except subprocess.TimeoutExpired:
                stop_tree(process)
                return "timeout"
            except BaseException:
                stop_tree(process)
                raise


def discover(run, path, expression=""):
    result = command(run.test(expression, "--list-tests"), path, run.timeout)
    if result != 0:
        raise RuntimeError(f"用例预检退出 {result}，详见 {path}")
    methods = Counter()
    in_list = False
    for line in path.read_text(encoding="utf-8-sig", errors="replace").splitlines():
        if line.strip() == "The following Tests are available:":
            in_list = True
        elif in_list and line.startswith("    "):
            match = DISPLAY_NAME.match(line)
            if match is None:
                raise RuntimeError(f"用例列表中存在无法解析的名称，详见 {path}")
            methods[match[1]] += 1
    return methods


def collections():
    result = defaultdict(set)
    for path in sorted((REPO / "CP6.Tests").rglob("*.cs")):
        if {"bin", "obj"} & set(path.relative_to(REPO / "CP6.Tests").parts):
            continue
        source = path.read_text(encoding="utf-8-sig")
        for match in COLLECTION.finditer(source):
            namespace = NAMESPACE.findall(source, 0, match.start())
            declaration = CLASS.search(source, match.end())
            if not namespace or declaration is None:
                raise RuntimeError(f"无法识别 PostgreSQL 集合中的测试类，详见 {path}")
            prefix = f"{namespace[-1]}.{declaration[1]}."
            if prefix != ORDER:
                result[match[1]].add(prefix)
    return result


def order_groups(methods, max_cases):
    batch = Counter()
    cases = 0
    for method, count in sorted(methods.items()):
        if batch and cases + count > max_cases:
            yield batch
            batch, cases = Counter(), 0
        batch[method] = count
        cases += count
    if batch:
        yield batch


def plan(discovered, max_cases):
    groups = collections()
    assigned = defaultdict(Counter)
    keys = defaultdict(set)
    crm = Counter()
    separate = Counter()
    order = Counter()
    prefixes = {}
    for group, classes in groups.items():
        for prefix in classes:
            if prefix in prefixes and prefixes[prefix] != group:
                raise RuntimeError(f"{prefix} 属于多个 PostgreSQL 集合。")
            prefixes[prefix] = group

    for method, count in discovered.items():
        namespace_class, _, name = method.rpartition(".")
        prefix = f"{namespace_class}."
        if namespace_class.rsplit(".", 1)[-1] in CRM_CLASSES or name in CRM_METHODS:
            crm[method] += count
        elif name in SEPARATE:
            if separate[name]:
                raise RuntimeError(f"单列用例名称重复：{name}")
            separate[name] = count
            assigned[name][method] = count
            keys[name].add(f"FullyQualifiedName={method}")
        elif prefix == ORDER:
            order[method] = count
        elif prefix in prefixes:
            group = prefixes[prefix]
            assigned[group][method] = count
            keys[group].add(f"FullyQualifiedName~{prefix}")
        else:
            assigned["other"][method] = count

    crm_filter = "&".join(f"FullyQualifiedName!={method}" for method in sorted(crm))
    for group, methods in groups.items():
        for prefix in methods:
            if group in assigned and any(method.startswith(prefix) for method in discovered):
                keys["other"].add(f"FullyQualifiedName!~{prefix}")
    keys["other"].add(f"FullyQualifiedName!~{ORDER}")
    for name in separate:
        keys["other"].update(key.replace("Name=", "Name!=", 1) for key in keys[name])

    partitions = []
    for name, tests in sorted(assigned.items(), key=lambda item: (item[0] != "other", item[0])):
        expression = ("&" if name == "other" else "|").join(sorted(keys[name]))
        if crm_filter:
            expression = f"({expression})&{crm_filter}"
        partitions.append(Group(name, expression, tests))
    for number, batch in enumerate(order_groups(order, max_cases), 1):
        expression = "|".join(f"FullyQualifiedName={method}" for method in batch)
        partitions.append(Group(f"order-{number:03d}", expression, batch, order=True))
    if sum(sum(group.methods.values()) for group in partitions) + sum(crm.values()) != sum(discovered.values()):
        raise RuntimeError("用例分区计数不守恒。")
    return partitions, crm


def check_ports(ports):
    for port in ports:
        with socket.socket() as probe:
            if os.name == "nt":
                probe.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
            else:
                probe.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            try:
                probe.bind(("127.0.0.1", port))
            except OSError as error:
                raise RuntimeError(f"隔离端口 {port} 不可用。") from error


def set_partition_environment(run, label, ports, order=False):
    permission_port = ports[0]
    restore_port, *http_ports = ports[1 if order else 2:]
    permission_root = run.output / "work" / f"permission-consumption-{label}"
    tenancy_root = run.output / "work" / f"tenant-connections-{label}"
    os.environ.update({
        "CP6_PERMISSION_PG_BIN": str(run.pg_bin),
        "CP6_PERMISSION_PG_ROOT": str(permission_root),
        "CP6_PERMISSION_PG_PORT": str(permission_port),
        "CP6_PERMISSION_PG_RESTORE_PORT": str(restore_port),
        "CP6_TEST_OWNED_HTTP_PORTS": f"{http_ports[0]}-{http_ports[-1]}",
        "CP6_PGT017_MAIN_HTTP_PORT": str(http_ports[-1]),
        "CP6_JOURNAL_APPROVAL_HTTP_PORT": str(http_ports[-1]),
        "CP6_PURCHASE_MATCH_HTTP_PORT": str(http_ports[-1]),
        "CP6_LEGACY_TIMEOUT_HTTP_PORT": str(http_ports[-1]),
        "CP6_LEGACY_TIMEOUT_CONNECTOR_PORT": str(http_ports[0]),
    })
    roots = [(permission_root, permission_port),
             (permission_root / "permission-consumption-restore-peer", restore_port)]
    if order:
        # 订单定价集合只启动权限库及其恢复副本，剩余端口留给实际 HTTP 宿主。
        for variable in ("CP6_TENANCY_PG_BIN", "CP6_TENANCY_PG_ROOT", "CP6_TENANCY_PG_PORT"):
            os.environ.pop(variable, None)
    else:
        os.environ.update({
            "CP6_TENANCY_PG_BIN": str(run.pg_bin),
            "CP6_TENANCY_PG_ROOT": str(tenancy_root),
            "CP6_TENANCY_PG_PORT": str(ports[1]),
        })
        roots.append((tenancy_root, ports[1]))
    return roots


def clean_postgres(run, roots, label):
    for index, (root, port) in enumerate(reversed(roots)):
        data = root / "data"
        if not data.is_dir():
            continue
        proof = (root / "ownership.txt").read_text(encoding="utf-8-sig").splitlines()
        if proof != [str(root), str(data), str(port)] or data.resolve() != data:
            raise RuntimeError(f"无法核实 PostgreSQL 目录归属，保留 {data}")
        pid_file = data / "postmaster.pid"
        if pid_file.exists():
            server = pid_file.read_text(encoding="utf-8").splitlines()
            if len(server) < 4 or Path(server[1]).resolve() != data or server[3] != str(port):
                raise RuntimeError(f"运行中的 PostgreSQL 身份不符，保留 {data}")
            result = command([str(executable(run.pg_bin, "pg_ctl")), "-D", str(data),
                              "-m", "fast", "-w", "stop"],
                             run.output / "logs" / f"{label}-pg-stop-{index}.log", 60)
            if result != 0:
                raise RuntimeError(f"所有者 PostgreSQL 进程未停止，保留 {data}")
        shutil.rmtree(data)


def trx_summary(path):
    counters = ET.parse(path).find("{*}ResultSummary/{*}Counters")
    if counters is None:
        raise RuntimeError(f"TRX 缺少结果计数，详见 {path}")
    counts = {name: int(counters.get(name, "0")) for name in
              ("total", "executed", "passed", "failed", "notExecuted")}
    digest = hashlib.sha256()
    with path.open("rb") as source:
        for block in iter(lambda: source.read(65536), b""):
            digest.update(block)
    return counts, digest.hexdigest()


def execute_group(run, index, group, ports):
    label = f"p{index:03d}"
    log = run.output / "logs" / label
    started = time.monotonic()
    record = {"group": group.name, "ports": list(ports), "expected": sum(group.methods.values())}
    roots = ()
    try:
        check_ports(ports)
        roots = set_partition_environment(run, label, ports, group.order)
        listed = discover(run, log.with_suffix(".list.log"), group.expression)
        record["listed"] = sum(listed.values())
        if listed != group.methods:
            write_json(log.with_suffix(".list-diff.json"),
                       {"missing": group.methods - listed, "extra": listed - group.methods})
            raise RuntimeError("预检与计划不符。")
        path = run.output / "results" / f"{label}.trx"
        record["exit"] = command(run.test(group.expression, "--logger", f"trx;LogFileName={path.name}",
                                         "--results-directory", str(path.parent)),
                                 log.with_suffix(".test.log"), run.timeout)
        if path.is_file():
            record["trx"] = path.name
            record["counts"], record["sha256"] = trx_summary(path)
        else:
            raise RuntimeError("用例进程未生成 TRX。")
    except (RuntimeError, OSError, ET.ParseError) as error:
        record["error"] = str(error)
    finally:
        try:
            clean_postgres(run, roots, label)
        except (RuntimeError, OSError) as error:
            record["cleanup_error"] = str(error)
        record["seconds"] = round(time.monotonic() - started, 1)
        write_json(log.with_suffix(".json"), record)
    return record


def port_range(value):
    match = re.fullmatch(r"(\d+)-(\d+)", value)
    if match is not None:
        first, last = map(int, match.groups())
        if 1024 <= first <= last <= 65535 and last - first >= 3:
            return range(first, last + 1)
    raise argparse.ArgumentTypeError("端口范围须为起始端口-结束端口，且至少含四个用户端口。")


def positive(value):
    number = int(value)
    if number <= 0:
        raise argparse.ArgumentTypeError("请输入正整数。")
    return number


def http_timeout_seconds(value):
    if re.fullmatch(r"[0-9]+", value):
        seconds = int(value)
        if 1 <= seconds <= 86400:
            return seconds
    raise argparse.ArgumentTypeError("HTTP 请求时限须为 1 至 86400 的整数秒。")


def configure(run, http_timeout=None):
    if http_timeout is not None:
        os.environ["CP6_TEST_HTTP_TIMEOUT_SECONDS"] = str(http_timeout)
    os.environ.update({
        "DOTNET_ROOT": str(run.dotnet.parent),
        "DOTNET_CLI_UI_LANGUAGE": "en-US",
        "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
        "DOTNET_CLI_USE_MSBUILD_SERVER": "0",
        "MSBUILDDISABLENODEREUSE": "1",
        "CI": "1",
    })
    for variable in CRM_ENVIRONMENT:
        os.environ.pop(variable, None)


def build(run, no_build):
    cli_project = str(CLI_FOLDER / "CP6.TenantStorage.csproj")
    for name, project in (("tests", PROJECT), ("cli", cli_project)):
        if no_build:
            break
        switches = ("--disable-build-servers",)
        restore_log = run.output / "logs" / f"{name}-restore.log"
        code = command([str(run.dotnet), "restore", project, f"-p:Configuration={run.config}", *switches],
                       restore_log, run.timeout)
        if re.search(rb"\b401\b", restore_log.read_bytes()):
            raise RuntimeError("NUGET-401")
        if code != 0:
            raise RuntimeError(f"还原退出 {code}，详见 {restore_log}")
        log = run.output / "logs" / f"{name}-build.log"
        code = command([str(run.dotnet), "build", project, "-c", run.config, "--no-restore",
                        "-p:UseSharedCompilation=false", *switches], log, run.timeout)
        if code != 0:
            raise RuntimeError(f"编译退出 {code}，详见 {log}")

    cli_dir = REPO / CLI_FOLDER / "bin" / run.config / "net10.0"
    apphost = executable(cli_dir, "CP6.TenantStorage")
    dll = cli_dir / "CP6.TenantStorage.dll"
    if not apphost.is_file() or not dll.is_file():
        raise RuntimeError(f"缺少已构建的租户存储 CLI，详见 {cli_dir}")
    os.environ.update({
        "CP6_DIRECTORY_CLI": str(apphost),
        "CP6_TENANT_CONTROL_CLI": str(apphost),
        "CP6_TENANCY_CLI": str(dll),
    })


def run_all(run, partitions, ports, jobs, summary):
    summary_path = run.output / "summary.json"

    def save(record):
        summary["groups"].append(record)
        write_json(summary_path, summary)
        print(f"{record['group']} {record.get('exit', 'error')}", flush=True)

    order = []
    for index, group in enumerate(partitions, 1):
        if group.order:
            order.append((index, group))
        else:
            save(execute_group(run, index, group, ports))

    workers = min(jobs, len(order))
    if workers == 1:
        for index, group in order:
            save(execute_group(run, index, group, ports))
    elif workers > 1:
        width = len(ports) // workers
        with ProcessPoolExecutor(max_workers=workers, mp_context=multiprocessing.get_context("spawn")) as pool:
            # 一批完成后才复用通道，确保每批端口区间互斥。
            for start in range(0, len(order), workers):
                futures = []
                for lane, (index, group) in enumerate(order[start:start + workers]):
                    lane_ports = ports[lane * width:(lane + 1) * width if lane + 1 < workers else len(ports)]
                    futures.append(pool.submit(execute_group, run, index, group, lane_ports))
                for future in futures:
                    save(future.result())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", required=True, type=Path, help="新建运行证据目录")
    parser.add_argument("--pg-bin", required=True, type=Path, help="本机 PostgreSQL 18 的 bin 目录")
    parser.add_argument("--dotnet", default="dotnet", help="dotnet 路径或命令名")
    parser.add_argument("--configuration", choices=("Debug", "Release"), default="Release")
    parser.add_argument("--ports", default="55471-55479", type=port_range, help="本次运行独占的端口范围")
    parser.add_argument("--jobs", default=2, type=positive, help="OrderPriceCorrection 的并行分段数")
    parser.add_argument("--order-cases", default=72, type=positive, help="每段目标用例数，同一理论方法保持在一段")
    parser.add_argument("--timeout-seconds", default=10800, type=positive, help="单次命令的时间上限")
    if sys.platform == "linux":
        parser.add_argument("--http-timeout-seconds", type=http_timeout_seconds,
                            help="设置测试宿主的 HTTP 请求时限（秒），覆盖 CP6_TEST_HTTP_TIMEOUT_SECONDS")
    parser.add_argument("--filter", default="", help="可选 VSTest 过滤条件，定向冒烟使用")
    parser.add_argument("--no-build", action="store_true", help="复用默认 bin/obj 中已构建的测试和 CLI")
    args = parser.parse_args()
    dotnet = shutil.which(args.dotnet)
    if dotnet is None:
        parser.error("找不到 dotnet。")
    pg_bin = args.pg_bin.resolve()
    if not all(executable(pg_bin, name).is_file() for name in ("initdb", "pg_ctl")):
        parser.error("PG bin 缺少 initdb 或 pg_ctl。")
    run = Run(Path(dotnet).resolve(), pg_bin, args.output.resolve(), args.configuration,
              args.timeout_seconds, args.filter)
    summary = {"done": False, "groups": []}
    try:
        run.output.mkdir(parents=True, exist_ok=False)
    except OSError as error:
        parser.error(str(error))
    for folder in ("logs", "results", "work"):
        (run.output / folder).mkdir()
    try:
        http_timeout = getattr(args, "http_timeout_seconds", None)
        configure(run, http_timeout)
        if http_timeout is not None:
            summary["http_timeout_seconds"] = http_timeout
        check_ports(args.ports)
        summary["head"] = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=REPO, text=True).strip()
        build(run, args.no_build)
        set_partition_environment(run, "discovery", args.ports)
        discovered = discover(run, run.output / "logs" / "discovery.log")
        if not discovered:
            raise RuntimeError("未发现任何用例。")
        partitions, crm = plan(discovered, args.order_cases)
        if not args.filter and sum(not g.order and g.name in SEPARATE for g in partitions) != len(SEPARATE):
            raise RuntimeError("完整发现缺少应单独运行的用例。")
        if min(args.jobs, sum(group.order for group in partitions)) * 4 > len(args.ports):
            raise RuntimeError("每个订单定价分段至少需要两个 PostgreSQL 端口和两个 HTTP 端口。")
        summary["discovered"] = sum(discovered.values())
        summary["crm_skipped"] = sum(crm.values())
        write_json(run.output / "partitions.json",
                   {"groups": [vars(group) for group in partitions], "crm_skipped": crm})
        run_all(run, partitions, args.ports, args.jobs, summary)
        totals = Counter()
        for group in summary["groups"]:
            totals.update(group.get("counts", {}))
        summary.update(done=True, totals=dict(totals))
    except (RuntimeError, OSError, subprocess.SubprocessError) as error:
        summary["error"] = str(error)
        print(str(error), file=sys.stderr)
    finally:
        write_json(run.output / "summary.json", summary)
    return int(not summary["done"] or any(group.get("exit") != 0 or "error" in group or "cleanup_error" in group
                                          for group in summary["groups"]))


if __name__ == "__main__":
    sys.exit(main())
