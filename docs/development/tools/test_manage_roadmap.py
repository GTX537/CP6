"""Regressions against false completion and double counting; no business tests."""
import copy
import contextlib
import io
import json
import tempfile
from pathlib import Path
import unittest
from unittest import mock

import manage_roadmap as roadmap


ROOT = Path(__file__).resolve().parents[3]


class PartialTargetTests(unittest.TestCase):
    def test_partial_requires_all_owners_and_nested_remainders_and_excludes_done(self):
        targets = {"OPEN": ["A", "B"], "CLOSED": ["B"], "EMPTY": [], "MISSING": ["X"],
                   "MIXED": ["B", "C"], "SECOND": ["B"]}
        data = {
            "targets": [{"id": tid, "delivery_state": "DONE" if tid == "CLOSED" else "PLANNED",
                         "assessment": "PENDING", "original_acceptance_inventory": {"state": "COMPLETE"}}
                        for tid in targets],
            "target_task_coverage": [{"target_id": tid, "implementation_task_ids": owners}
                                     for tid, owners in targets.items()],
            "implementation_tasks": [{"id": tid, "state": "DONE" if tid in ("A", "B", "A1") else "READY"}
                                     for tid in ("A", "B", "A1", "C", "A2")],
            "work_packages": [], "revision_acceptances": [],
        }
        definitions = {"tasks": [{"id": "A", "split_children": ["A1"]},
                                 {"id": "A1", "split_children": ["A2"]}, {"id": "A2"}]}
        before = copy.deepcopy(data)
        metrics = roadmap.metrics(data, definitions)
        self.assertEqual(metrics["targets_partial"], {"label": "部分完成", "count": 1, "target_ids": ["SECOND"]})
        self.assertEqual(metrics["targets_delivered"], 1)
        self.assertEqual(data, before)
        data["implementation_tasks"][-1]["state"] = "DONE"
        metrics = roadmap.metrics(data, definitions)
        self.assertEqual(metrics["targets_partial"]["target_ids"], ["OPEN", "SECOND"])
        self.assertEqual(metrics["targets_partial"]["count"], 2)
        self.assertEqual(metrics["targets_delivered"], 1)


class ProgressIntegrityTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.baseline = roadmap.read_json(ROOT / "docs/development/roadmap.json")

    def setUp(self):
        self.data = copy.deepcopy(self.baseline)
        # 此类把既有交付者重置为待排。拨款与拆卡守恒由 test_card_execution 独立校验，
        # 真实台账另由 CLI 完整校验。
        self.enterContext(mock.patch.object(roadmap, "validate_card_budgets", return_value=[]))
        # Reset a copy for isolated checker fixtures; live ledger progress may advance.
        for target in self.data["targets"]:
            target.update(assessment="PENDING", assessment_evidence=[], delivery_state="PLANNED", blockers=[], implementation_evidence=[], delivery_evidence=None)
            target["original_acceptance_inventory"].update(state="NOT_INVENTORIED", cases=[])
        for case in self.data["revision_acceptances"]:
            case["state"] = "NOT_RUN" if case["kind"] == "RUNTIME" else "REFERENCE_ONLY"
            case["execution_evidence"] = []
        for package in self.data["work_packages"]:
            package.update(state="ASSESSING" if package["id"] == "WP01" else "PLANNED", blockers=[], evidence=[])
        for task in self.data.get("implementation_tasks", []):
            task.update(state="PLANNED", blockers=[], validation_evidence=[], delivery_evidence=None,
                        entry_gate="NOT_CHECKED", assignment=None)

    def test_complete_baseline_is_valid(self):
        self.assertEqual(roadmap.validate(self.data, ROOT, check_pins=False), [])

    def reject(self, phrase):
        errors = roadmap.validate(self.data, ROOT, check_pins=False)
        self.assertTrue(any(phrase in e for e in errors), errors)

    def test_missing_target_rejected(self):
        self.data["targets"].pop()
        self.reject("target coverage")

    def test_duplicate_target_rejected(self):
        self.data["targets"].append(copy.deepcopy(self.data["targets"][0]))
        self.reject("duplicate id")

    def test_duplicate_package_ownership_rejected(self):
        self.data["work_packages"][0]["target_ids"].append(self.data["targets"][0]["id"])
        self.reject("exactly one owning package")

    def test_runtime_pass_without_execution_evidence_rejected(self):
        case = next(c for c in self.data["revision_acceptances"] if c["kind"] == "RUNTIME")
        case["state"] = "PASS"
        self.reject("runtime PASS lacks execution evidence")

    def test_evidenced_progress_can_advance_in_memory(self):
        # Synthetic metadata tests the registrar, never persisted as business evidence.
        evidence = {"path": "docs/development/README.md", "source_sha": self.data["main_baseline_sha"], "scope": "unit fixture only", "command": "unit fixture", "environment": "registrar test", "observed_at": "2026-10-11T00:00:00Z", "result": "PASS"}
        case = next(c for c in self.data["revision_acceptances"] if c["kind"] == "RUNTIME")
        case.update(state="PASS", execution_evidence=[evidence])
        self.assertEqual(roadmap.validate(self.data, ROOT, check_pins=False), [])
        self.assertEqual(roadmap.metrics(self.data)["runtime_states"]["PASS"], 1)

    def test_static_pass_cannot_inflate_runtime(self):
        case = next(c for c in self.data["revision_acceptances"] if c["kind"] == "HISTORICAL_STATIC")
        case["kind"] = "RUNTIME"
        self.reject("static/runtime classification")

    def test_partner_static_catalog_checks_do_not_credit_business_execution(self):
        self.enterContext(mock.patch.object(roadmap, "validate_definitions", return_value=[]))
        source = "docs/development/assessments/20261011/catalogs/commercial-finance.json"
        catalog = roadmap.read_json(ROOT / source)
        original = next(t for t in catalog["targets"] if t["id"] == "ERP-BP-01")
        scenario = copy.deepcopy(next(c for c in original["cases"] if c["source_case_id"] == "AC079"))
        target = next(t for t in self.data["targets"] if t["id"] == "ERP-BP-01")
        target["original_acceptance_inventory"].update(state="COMPLETE", cases=[scenario])
        scenario["evidence"] = [{"path": source, "source_sha": self.data["main_baseline_sha"],
                                 "scope": "仅校验原 JSON、文书及其摘要"}]
        self.assertEqual(roadmap.validate(self.data, ROOT, check_pins=False), [])
        self.assertEqual(scenario["state"], "NOT_RUN")
        self.assertEqual(roadmap.metrics(self.data)["targets_delivered"], 0)
        scenario["state"] = "PASS"
        self.reject("original acceptance PASS lacks evidence")

    def test_missing_consumer_rejected(self):
        case = self.data["revision_acceptances"][0]
        case["consumer_targets"] = []
        self.reject("immutable source mapping")

    def test_cannot_drop_required_revision_assets(self):
        target = next(t for t in self.data["targets"] if t["revision_outputs"])
        target["revision_outputs"] = []
        self.reject("required revision output mapping")

    def test_done_cannot_skip_original_module_acceptance(self):
        target = next(t for t in self.data["targets"] if not t["runtime_case_ids"])
        target["delivery_state"] = "DONE"
        self.reject("DONE requires all original acceptance cases")

    def test_blocked_needs_reason(self):
        self.data["targets"][0]["delivery_state"] = "BLOCKED"
        self.reject("BLOCKED requires a concrete blocker")

    def prepare_assessed_wp01(self):
        # In-memory metadata only; inventory completion does not mean runtime PASS.
        evidence = {"path": "docs/development/README.md", "source_sha": self.data["main_baseline_sha"], "scope": "unit fixture only"}
        package = next(p for p in self.data["work_packages"] if p["id"] == "WP01")
        package.update(state="DONE", evidence=[evidence])
        for target in self.data["targets"]:
            target.update(assessment="REUSE_CONFIRMED", assessment_evidence=[evidence])

    def test_wp01_cannot_close_without_original_inventories(self):
        self.prepare_assessed_wp01()
        self.reject("WP01: original acceptance inventory remains open")

    def test_wp01_cannot_close_with_empty_or_duplicate_inventory(self):
        self.prepare_assessed_wp01()
        for target in self.data["targets"]:
            target["original_acceptance_inventory"].update(state="COMPLETE", cases=[{"id": "fixture-ac", "state": "NOT_RUN"}])
        inventory = self.data["targets"][0]["original_acceptance_inventory"]
        for cases in ([], [{"id": "duplicate", "state": "NOT_RUN"}] * 2):
            with self.subTest(cases=cases):
                inventory["cases"] = cases
                self.reject("original acceptance inventory empty/duplicated")

    def test_wp01_inventory_completion_does_not_require_runtime_pass(self):
        self.prepare_assessed_wp01()
        for target in self.data["targets"]:
            if target['id'] in {'PLM-ITER-01', 'PLM-REL-01'}:
                continue
            target["original_acceptance_inventory"].update(state="COMPLETE", cases=[{"id": "fixture-ac", "state": "NOT_RUN"}])
        verdict = {'basis_adoption_valid': True, 'inventory_coverage_valid': True,
                   'target_runtime_valid': {'PLM-ITER-01': False, 'PLM-REL-01': False}, 'errors': []}
        with mock.patch.object(roadmap.acceptance_basis, 'evaluate', return_value=verdict):
            self.assertEqual(roadmap.validate(self.data, ROOT, check_pins=False), [])
        self.assertEqual(roadmap.metrics(self.data)["runtime_states"], {"NOT_RUN": 247})

    def test_count_each_runtime_case_once(self):
        metrics = roadmap.metrics(self.data)
        consumer_count = sum(len(t["runtime_case_ids"]) for t in self.data["targets"])
        self.assertGreater(consumer_count, metrics["revision_runtime"])
        self.assertEqual(metrics["revision_runtime"], 247)
        self.assertEqual(metrics["historical_static"], 41)

    def test_unassessed_existing_code_not_counted_as_delivered(self):
        metrics = roadmap.metrics(self.data)
        self.assertEqual(metrics["targets_assessed"], 0)
        self.assertEqual(metrics["targets_delivered"], 0)
        self.assertEqual(metrics["runtime_states"], {"NOT_RUN": 247})

    def test_render_has_distinct_business_and_static_counts(self):
        views = roadmap.render(self.data, {"tasks": []})
        self.assertIn("| 部分完成（不计入 DONE） | 0/125 |", views["03-progress.md"])
        self.assertIn("0/247", views["03-progress.md"])
        self.assertIn("41 条，不计业务运行进度", views["03-progress.md"])

    def test_render_dual_lane_serial_links_to_decision(self):
        self.data["dispatch_policy"]["card_execution_policy"]["mode"] = "DUAL_LANE_SERIAL"
        view = roadmap.render(self.data)["07-detailed-tasks.md"]
        self.assertIn(
            "Main／CRM 双线并行，每线一次一卡。"
            "仅在 CRM 线无可开工卡时，总控才可经 `bind` 将 DEV-2 借给 Main 并记日志。"
            "借位后 Main 最多 4 卡并行（等于开发席位数）。"
            "一卡只占一个开发席位，并行各卡的互斥资源（`exclusive_resources`）不得重叠。", view)
        self.assertIn("[两机席位决定](decisions/DECISION-20261216-two-host.md)", view)

    def test_render_single_chat_serial_preserves_existing_instructions(self):
        self.data["dispatch_policy"]["card_execution_policy"]["mode"] = "SINGLE_CHAT_SERIAL"
        view = roadmap.render(self.data)["07-detailed-tasks.md"]
        self.assertIn("按[单卡串行计划](planning/20261117-card-execution.md)核对完整前置并选择下一卡。", view)

    def test_overview_summarizes_long_dependencies_without_truncating_task_cards(self):
        task = self.data["implementation_tasks"][0]
        task["dependencies"] = [f"FIX-{index:02}" for index in range(13)]
        view = roadmap.render(self.data)["07-detailed-tasks.md"]
        self.assertIn("共13项，详见任务卡", view)
        self.assertNotIn(", ".join(task["dependencies"]), view)

    def test_activity_view_updates_with_package_status(self):
        self.data["work_packages"][0]["state"] = "DONE"
        self.data["work_packages"][2]["state"] = "IN_PROGRESS"
        view = roadmap.render(self.data)["03-progress.md"]
        self.assertIn("当前活动工作包：WP03 CRM客户经营（开发中）", view)

    def test_tasks_need_unique_ids_and_valid_targets(self):
        self.data["implementation_tasks"].append(copy.deepcopy(self.data["implementation_tasks"][0]))
        self.reject("tasks: duplicate id")
        self.data["implementation_tasks"].pop()
        self.data["implementation_tasks"][0]["target_ids"] = ["UNKNOWN"]
        self.reject("task target")

    def test_empty_task_inventory_rejected(self):
        self.data["implementation_tasks"] = []
        self.reject("task inventory")

    def test_unknown_task_dependency_and_cycle_rejected(self):
        first = next(t for t in self.data["implementation_tasks"] if t["id"] == "S01-01")
        first["dependencies"] = ["UNKNOWN"]
        self.reject("task dependency")
        first["dependencies"] = ["S01-02"]
        self.reject("task dependency cycle")

    def test_task_cannot_start_before_dependencies_done(self):
        next(t for t in self.data["implementation_tasks"] if t["id"] == "S01-02")["state"] = "IN_PROGRESS"
        self.reject("unfinished task dependencies")

    def test_wp_tasks_cannot_disable_definition_and_dispatch_checks(self):
        task = copy.deepcopy(self.data["implementation_tasks"][0])
        task["id"] = "WP02-999"
        self.data["implementation_tasks"].append(task)
        self.data.pop("dispatch_policy", None)
        self.reject("WP tasks require dispatch policy and definitions")

    def test_task_done_requires_validation_and_remote_receipt(self):
        self.data["implementation_tasks"][0]["state"] = "DONE"
        self.reject("task DONE lacks validation")
        self.reject("task DONE lacks audited remote-main")

    def test_task_blocked_and_missing_plan_rejected(self):
        self.data["implementation_tasks"][0].update(state="BLOCKED", plan_path="missing.md")
        self.reject("task BLOCKED needs a reason")
        self.reject("task plan missing")

    def test_task_plan_cannot_escape_repository(self):
        self.data["implementation_tasks"][0]["plan_path"] = str(ROOT.parent / "outside.md")
        self.reject("task plan missing")

    def test_evidenced_task_delivery_does_not_close_targets_or_cases(self):
        # Synthetic metadata only exercises registrar logic; it is never persisted.
        ev = {"path": "docs/development/README.md", "source_sha": self.data["main_baseline_sha"], "scope": "unit fixture only", "command": "unit fixture", "environment": "registrar test", "observed_at": "2026-10-11T00:00:00Z", "result": "PASS"}
        receipt = {**ev, "remote_main_sha": self.data["main_baseline_sha"], "pr_url": "https://github.com/example/example/pull/1"}
        next(t for t in self.data["implementation_tasks"] if t["id"] == "S01-01").update(state="DONE", validation_evidence=[ev], delivery_evidence=receipt, entry_gate="CONFIRMED", assignment={"chat_label": "unit fixture", "branch": "codex/unit-fixture", "worktree": "unit-fixture-only", "claimed_at": "2026-10-11T00:00:00Z"})
        self.assertEqual(roadmap.validate(self.data, ROOT, check_pins=False), [])
        self.assertEqual(roadmap.metrics(self.data)["targets_delivered"], 0)
        self.assertEqual(roadmap.metrics(self.data)["runtime_states"], {"NOT_RUN": 247})
        view = roadmap.render(self.data)["07-detailed-tasks.md"]
        self.assertIn("S01 已交付：1/12", view)
        self.assertIn("S02-00", view)


class DispatchIntegrityTests(unittest.TestCase):
    """Small in-memory dispatch fixtures; never persisted as claims or business evidence."""
    def setUp(self):
        self.targets = {"T-A": {"package_id": "WP02", "delivery_state": "PLANNED"}, "T-B": {"package_id": "WP03", "delivery_state": "PLANNED"}}
        self.data = {"work_packages": [{"id": "WP01"}, {"id": "WP02"}, {"id": "WP03"}], "implementation_tasks": []}
        for tid, package, target in [("A", "WP02", "T-A"), ("B", "WP03", "T-B")]:
            self.data["implementation_tasks"].append({"id": tid, "package_id": package, "repository": "Main", "kind": "CODE", "coverage_role": "IMPLEMENTATION", "target_ids": [target], "state": "PLANNED", "entry_gate": "NOT_CHECKED", "assignment": None, "exclusive_resources": ["Main:"+tid], "entry_conditions": ["verify current inputs"], "dependencies": []})
        self.data["target_task_coverage"] = [{"target_id": "T-A", "implementation_task_ids": ["A"]}, {"target_id": "T-B", "implementation_task_ids": ["B"]}]

    def errors(self):
        return roadmap.validate_dispatch(self.data, self.targets)

    def activate(self, task, label):
        task.update(state="IN_PROGRESS", entry_gate="CONFIRMED", assignment={"chat_label": label, "branch": "codex/"+label, "worktree": "fixture/"+label, "claimed_at": "2026-10-11T00:00:00Z"})

    def test_complete_planned_dispatch_is_valid(self):
        self.assertEqual(self.errors(), [])

    def test_dispatch_rejects_invalid_card_execution_modes(self):
        policy = self.data["dispatch_policy"] = {"card_execution_policy": {}}
        for mode in ("UNSUPPORTED", None, ["DUAL_LANE_SERIAL"]):
            with self.subTest(mode=mode):
                policy["card_execution_policy"]["mode"] = mode
                self.assertIn(
                    "dispatch_policy.card_execution_policy.mode 必须为 SINGLE_CHAT_SERIAL 或 DUAL_LANE_SERIAL",
                    self.errors(),
                )

    def test_design_or_support_task_cannot_replace_target_implementation(self):
        for kind, role in [("DESIGN", "IMPLEMENTATION"), ("CODE", "FOUNDATION")]:
            with self.subTest(kind=kind, role=role):
                self.data["implementation_tasks"][0].update(kind=kind, coverage_role=role)
                self.assertTrue(any("no owning implementation task" in e for e in self.errors()))

    def test_wrong_package_cannot_claim_target_implementation(self):
        self.data["implementation_tasks"][0]["package_id"] = "WP03"
        self.assertTrue(any("no owning implementation task" in e for e in self.errors()))

    def test_target_coverage_cannot_drop_a_task(self):
        self.data["target_task_coverage"][0]["implementation_task_ids"] = []
        self.assertTrue(any("target task coverage differs" in e for e in self.errors()))

    def test_active_task_requires_claim_and_entry_check(self):
        self.data["implementation_tasks"][0]["state"] = "IN_PROGRESS"
        errors=self.errors()
        self.assertTrue(any("entry gate not confirmed" in e for e in errors))
        self.assertTrue(any("assignment missing" in e for e in errors))

    def test_active_tasks_cannot_share_resources(self):
        for task in self.data["implementation_tasks"]:
            self.activate(task, task["id"])
            task["exclusive_resources"] = ["Main:shared-writer"]
        self.assertTrue(any("active resource conflict" in e for e in self.errors()))

    def test_planned_tasks_can_share_future_resources(self):
        for task in self.data["implementation_tasks"]: task["exclusive_resources"] = ["Main:shared-writer"]
        self.assertEqual(self.errors(), [])

    def test_same_chat_or_worktree_cannot_hold_two_active_tasks(self):
        for task in self.data["implementation_tasks"]: self.activate(task, "same")
        self.assertTrue(any("active assignment conflict" in e for e in self.errors()))

    def test_worktree_aliases_cannot_hide_an_active_assignment_conflict(self):
        first, second = self.data["implementation_tasks"]
        self.activate(first, "first")
        self.activate(second, "second")
        first["assignment"]["worktree"] = str(ROOT / "claim-a")
        second["assignment"]["worktree"] = str(ROOT / "claim-b" / ".." / "claim-a")
        self.assertTrue(any("active assignment conflict" in e and "worktree" in e for e in self.errors()))

    def test_target_done_requires_owning_tasks_done(self):
        self.targets["T-A"]["delivery_state"] = "DONE"
        self.assertTrue(any("target DONE with unfinished implementation tasks" in e for e in self.errors()))

    def test_validation_task_does_not_replace_implementation(self):
        self.data["implementation_tasks"][0].update(kind="VALIDATION", coverage_role="VALIDATION")
        self.assertTrue(any("no owning implementation task" in e for e in self.errors()))

    def test_coordinator_can_have_no_target(self):
        self.data["implementation_tasks"].append({"id": "C", "package_id": "WP01", "repository": "Main", "kind": "DESIGN", "coverage_role": "COORDINATION", "target_ids": [], "state": "PLANNED", "entry_gate": "NOT_CHECKED", "assignment": None, "exclusive_resources": ["coordination:dispatch"], "entry_conditions": ["source audit"], "dependencies": []})
        self.assertEqual(self.errors(), [])


class CrossRepositoryAdoptionTests(unittest.TestCase):
    def setUp(self):
        self.source, self.remote = "a" * 40, "b" * 40
        self.record = dict(status="MERGED", crm_source_sha=self.source,
            crm_remote_main_sha=self.remote, crm_pull_request="https://github.com/GTX537/CP6.CRM/pull/129",
            report=f"https://github.com/GTX537/CP6.CRM/blob/{self.remote}/docs/evidence/DELIVERY.md")

    def test_pinned_crm_product_report_can_supply_its_actual_repository(self):
        self.assertTrue(roadmap.adopted_delivery(self.record, "CRM", ROOT))

    def test_main_coordination_receipt_cannot_replace_crm_product_adoption(self):
        self.record["main_delivery"] = dict(repository="CP6", source=self.source,
            remote_target=self.remote, pr="https://github.com/GTX537/CP6/pull/514")
        self.assertTrue(roadmap.adopted_delivery(self.record, "CRM", ROOT))
        del self.record["crm_source_sha"]
        self.assertFalse(roadmap.adopted_delivery(self.record, "CRM", ROOT))

    def test_wrong_repository_mutable_or_unrelated_report_ref_is_rejected(self):
        for repo, ref in [("CP6", self.remote), ("CP6.CRM", "main"), ("CP6.CRM", "c" * 40)]:
            with self.subTest(repo=repo, ref=ref):
                self.record["report"] = f"https://github.com/GTX537/{repo}/blob/{ref}/docs/evidence/DELIVERY.md"
                self.assertFalse(roadmap.adopted_delivery(self.record, "CRM", ROOT))

    def test_candidate_or_missing_product_sha_is_not_an_adoption(self):
        self.record["status"] = "VERIFYING"
        self.assertFalse(roadmap.adopted_delivery(self.record, "CRM", ROOT))
        self.record["status"] = "MERGED"
        self.record["crm_source_sha"] = ""
        self.assertFalse(roadmap.adopted_delivery(self.record, "CRM", ROOT))


class TaskDefinitionTests(unittest.TestCase):
    """Real files in an isolated directory; no workflow or business state changes."""

    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.targets = {"T-A": {"package_id": "WP02", "delivery_state": "PLANNED"}}
        self.definition = {
            "id": "WP02-01", "package_id": "WP02", "title": "Exact owner input",
            "repository": "Main", "kind": "CODE", "target_ids": ["T-A"],
            "relative_size": "M", "dependencies": ["S01-01"],
            "scope": ["Preserve all original source bytes."],
            "outputs": ["A durable owner receipt."],
            "code_paths": ["CP6.Core/Services/A Long Original Path.cs"],
            "new_paths": ["CP6.Tests/NewOwnerTests.cs"],
            "acceptance_positive": ["An identical retry returns the original receipt."],
            "acceptance_negative": ["Changed source bytes produce no new effect."],
            "external_prerequisites": ["A real owner receipt is required for adoption."],
            "exclusive_resources": ["Main:owner-transaction"],
            "notes": ["Approval and owner application are separate facts."],
            "prerequisite_bindings": [
                {"requirement": "Use the exact-value foundation", "task_ids": ["S01-01"],
                 "mode": "TASK_DELIVERY", "condition": "Before implementation"},
                {"requirement": "Actual provider adoption", "task_ids": [],
                 "mode": "EXTERNAL_EVIDENCE", "condition": "Before enabling real effects"},
            ],
            "source_refs": ["docs/design-handbook/source with spaces.md"],
        }
        self.definitions = {"schema_version": 1, "tasks": [self.definition]}
        old = {"id": "S01-01", "title": "Existing foundation", "repository": "Main",
               "kind": "DESIGN", "target_ids": ["T-A"], "relative_size": "M",
               "package_id": "WP02", "coverage_role": "FOUNDATION", "dependencies": [],
               "plan_path": "docs/superpowers/plans/existing-plan.md", "state": "PLANNED",
               "entry_gate": "NOT_CHECKED", "entry_conditions": ["Check current inputs"],
               "exclusive_resources": ["Main:foundation"], "blockers": []}
        metadata = ("id", "package_id", "title", "repository", "kind", "target_ids",
                    "relative_size", "dependencies", "exclusive_resources")
        new = {key: copy.deepcopy(self.definition[key]) for key in metadata}
        new.update(plan_path="docs/development/task-plans/WP02.md", card_anchor="wp02-01",
                   state="PLANNED", coverage_role="IMPLEMENTATION", entry_gate="NOT_CHECKED",
                   entry_conditions=["Check current inputs"], blockers=[])
        self.data = {
            "work_packages": [{"id": f"WP{i:02}", "title": f"Package {i}"} for i in range(1, 15)],
            "implementation_tasks": [old, new],
            "target_task_coverage": [{"target_id": "T-A", "implementation_task_ids": ["WP02-01"]}],
            "dispatch_policy": {
                "definition_path": "docs/development/task-definitions.json",
                "package_plans": {f"WP{i:02}": f"docs/development/task-plans/WP{i:02}.md" for i in range(1, 15)},
            },
        }
        for path in (self.definition["source_refs"][0], old["plan_path"], new["plan_path"]):
            target = self.root / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text("Fixture content\n", encoding="utf-8")
        self.save_definitions()

    def save_definitions(self):
        path = self.root / "docs/development/task-definitions.json"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(self.definitions), encoding="utf-8")

    def errors(self):
        self.save_definitions()
        return roadmap.validate_tasks(self.data, self.root, self.targets)

    def reject(self, phrase):
        errors = self.errors()
        self.assertTrue(any(phrase in error for error in errors), errors)

    def test_definition_matches_metadata_and_external_evidence_need_not_be_a_task(self):
        self.assertEqual(self.errors(), [])

    def adopt_partial_foundation(self):
        provider, consumer = self.data["implementation_tasks"]
        provider["fixture_delivery"] = {
            "status": "MERGED", "report": provider["plan_path"],
            "source_candidate_sha": "a" * 40, "remote_main_sha": "b" * 40,
            "pull_request": "https://github.com/GTX537/CP6/pull/1",
        }
        consumer.update(state="READY", entry_gate="CONFIRMED", assignment={
            "chat_label": "fixture", "branch": "fixture", "worktree": "fixture",
            "claimed_at": "2026-11-02T00:00:00Z"})
        consumer["prerequisite_adoptions"] = [{
            "task_id": provider["id"],
            "requirement": self.definition["prerequisite_bindings"][0]["requirement"],
            "deliveries": ["fixture_delivery"], "scope": "Exact-value provider only",
        }]
        return provider, consumer

    def test_scoped_adoption_allows_consumer_without_closing_provider_or_target(self):
        provider, consumer = self.adopt_partial_foundation()
        self.assertEqual(self.errors(), [])
        self.assertEqual(provider["state"], "PLANNED")
        self.assertEqual(self.targets["T-A"]["delivery_state"], "PLANNED")
        consumer["state"] = "DONE"
        self.reject("task DONE lacks validation evidence")
        self.reject("task DONE lacks audited remote-main")

    def test_adoption_must_match_direct_task_delivery_requirement(self):
        _, consumer = self.adopt_partial_foundation()
        adoption = consumer["prerequisite_adoptions"][0]
        adoption["requirement"] = "Unrelated report"
        self.reject("invalid prerequisite adoption")
        self.reject("unfinished task dependencies")
        adoption["requirement"] = self.definition["prerequisite_bindings"][0]["requirement"]
        self.definition["prerequisite_bindings"][0]["mode"] = "CONDITIONAL_CONSUMER"
        self.reject("invalid prerequisite adoption")

    def test_all_requirements_for_partial_dependency_must_be_adopted(self):
        self.adopt_partial_foundation()
        second = copy.deepcopy(self.definition["prerequisite_bindings"][0])
        second["requirement"] = "Another required provider behavior"
        self.definition["prerequisite_bindings"].append(second)
        self.reject("unfinished task dependencies")

    def test_candidate_missing_report_or_wrong_repository_cannot_supply_adoption(self):
        provider, _ = self.adopt_partial_foundation()
        original = copy.deepcopy(provider["fixture_delivery"])
        for changes in ({"status": "CANDIDATE"}, {"report": "docs/missing.md"},
                        {"report": "../outside.md"}, {"remote_main_sha": ""},
                        {"pull_request": "https://github.com/GTX537/CP6.Platform/pull/1"}):
            with self.subTest(changes=changes):
                provider["fixture_delivery"] = {**original, **changes}
                self.reject("prerequisite delivery is not adopted")
                self.reject("unfinished task dependencies")

    def test_unknown_duplicate_or_malformed_adoption_is_rejected(self):
        _, consumer = self.adopt_partial_foundation()
        original = copy.deepcopy(consumer["prerequisite_adoptions"])
        for value in (None, {}, [None], original * 2,
                      [{**original[0], "task_id": "UNKNOWN"}],
                      [{**original[0], "deliveries": ["missing"]}],
                      [{**original[0], "scope": ""}]):
            with self.subTest(value=value):
                consumer["prerequisite_adoptions"] = value
                self.assertTrue(self.errors())

    def test_existing_closed_main_delivery_can_be_referenced(self):
        provider, _ = self.adopt_partial_foundation()
        provider["fixture_delivery"] = {
            "status": "CLOSED", "report": provider["plan_path"],
            "main_delivery": {"repository": "CP6", "source": "a" * 40,
                              "remote_target": "b" * 40,
                              "pr": "https://github.com/GTX537/CP6/pull/1"},
        }
        self.assertEqual(self.errors(), [])

    def test_adoption_never_bypasses_entry_confirmation(self):
        _, consumer = self.adopt_partial_foundation()
        consumer["entry_gate"] = "NOT_CHECKED"
        self.reject("entry gate not confirmed")

    def test_definitions_must_cover_exactly_the_new_wp_tasks(self):
        self.definitions["tasks"] = []
        self.reject("definition task IDs differ")

    def test_existing_s01_task_must_not_be_redefined(self):
        self.definitions["tasks"].append({**copy.deepcopy(self.definition), "id": "S01-01"})
        self.reject("definition task IDs differ")

    def test_all_shared_metadata_must_match(self):
        for field, value in [("title", "Drifted"), ("repository", "CRM"),
                             ("dependencies", []), ("exclusive_resources", ["Main:other"])]:
            with self.subTest(field=field):
                original = copy.deepcopy(self.definition[field])
                self.definition[field] = value
                self.reject("definition metadata differs: " + field)
                self.definition[field] = original

    def test_scope_outputs_and_both_acceptance_sides_cannot_be_empty(self):
        for field in ("scope", "outputs", "acceptance_positive", "acceptance_negative"):
            with self.subTest(field=field):
                original = self.definition[field]
                self.definition[field] = ["  "]
                self.reject("definition requires nonempty " + field)
                self.definition[field] = original

    def test_source_references_must_be_existing_repository_inputs(self):
        for path in ("docs/missing.md", "../outside.md", "CP6.Core/Outside.cs"):
            with self.subTest(path=path):
                self.definition["source_refs"] = [path]
                self.reject("invalid definition source reference")

    def test_normalized_repository_fixture_generator_is_a_valid_source(self):
        path = self.root / "tools/build_fixture.py"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text("# fixture source only\n", encoding="utf-8")
        self.definition["source_refs"].append("tools/build_fixture.py")
        self.assertEqual(self.errors(), [])

    def test_task_delivery_binding_must_be_a_direct_dependency(self):
        self.definition["dependencies"] = []
        self.data["implementation_tasks"][1]["dependencies"] = []
        self.reject("TASK_DELIVERY binding missing dependency")

    def test_all_binding_modes_reject_unknown_task_references(self):
        for mode in ("TASK_DELIVERY", "CONDITIONAL_CONSUMER", "EXTERNAL_EVIDENCE"):
            with self.subTest(mode=mode):
                self.definition["prerequisite_bindings"][0].update(mode=mode, task_ids=["WP99-99"])
                self.reject("invalid prerequisite task reference")

    def test_conditional_consumer_does_not_create_unconditional_dependency(self):
        self.definition["dependencies"] = []
        self.data["implementation_tasks"][1]["dependencies"] = []
        self.definition["prerequisite_bindings"][0].update(mode="CONDITIONAL_CONSUMER")
        self.assertEqual(self.errors(), [])

    def test_binding_requires_supported_mode_and_condition(self):
        binding = self.definition["prerequisite_bindings"][0]
        binding["mode"] = "WAIT_FOR_WHOLE_PACKAGE"
        self.reject("invalid prerequisite binding")
        binding.update(mode="TASK_DELIVERY", condition="")
        self.reject("invalid prerequisite binding")

    def test_task_anchor_and_plan_must_match_the_generated_card(self):
        task = self.data["implementation_tasks"][1]
        task["card_anchor"] = "another-task"
        self.reject("definition card locator differs")
        task.update(card_anchor="wp02-01", plan_path="docs/superpowers/plans/existing-plan.md")
        self.reject("definition card locator differs")

    def test_malformed_definition_file_reports_validation_error(self):
        path = self.root / "docs/development/task-definitions.json"
        path.write_text("{broken", encoding="utf-8")
        errors = roadmap.validate_tasks(self.data, self.root, self.targets)
        self.assertTrue(any("cannot read task definitions" in error for error in errors), errors)

    def test_invalid_definition_schema_is_rejected(self):
        self.definitions["schema_version"] = 2
        self.reject("unsupported task definition schema")

    def test_duplicate_definition_ids_are_rejected(self):
        self.definitions["tasks"].append(copy.deepcopy(self.definition))
        self.reject("duplicate definition ID")

    def test_generated_card_can_be_bootstrapped_without_an_existing_file(self):
        (self.root / self.data["implementation_tasks"][1]["plan_path"]).unlink()
        self.assertEqual(self.errors(), [])

    def test_absent_definition_path_skips_helper_but_cannot_bypass_wp_guard(self):
        self.data["dispatch_policy"].pop("definition_path")
        self.definitions["tasks"] = []
        self.assertEqual(roadmap.validate_definitions(self.data, self.root, self.targets), [])
        self.reject("WP tasks require dispatch policy and definitions")

    def test_render_all_package_cards_without_repeating_ledger_state(self):
        self.assertTrue(callable(getattr(roadmap, "render_cards", None)), "render_cards is required")
        cards = roadmap.render_cards(self.definitions, self.data)
        self.assertEqual(set(cards), {f"task-plans/WP{i:02}.md" for i in range(1, 15)})
        card = cards["task-plans/WP02.md"]
        self.assertIn('<a id="wp02-01"></a>', card)
        self.assertIn("../../../docs/design-handbook/source%20with%20spaces.md", card)
        self.assertIn(self.definition["code_paths"][0], card)
        self.assertIn("../../../docs/superpowers/plans/existing-plan.md", card)
        self.assertIn("EXTERNAL_EVIDENCE", card)
        self.assertIn("Before enabling real effects", card)
        self.assertNotIn("PLANNED", card)
        self.assertNotIn("NOT_CHECKED", card)
        self.data["implementation_tasks"][1].update(state="DONE", assignment={"chat_label": "private-state"})
        self.assertEqual(roadmap.render_cards(self.definitions, self.data), cards)

    def test_definition_cannot_be_a_second_state_ledger(self):
        for field in ("state", "assignment", "validation_evidence", "delivery_evidence", "entry_gate"):
            with self.subTest(field=field):
                self.definition[field] = "copied ledger state"
                self.reject("mutable ledger field in definition")
                self.definition.pop(field)

    def invoke_main(self, *, write=False, report_args=()):
        # Full source/target auditing is covered above. Keep this fixture focused
        # on the real definition validator, renderer and CLI filesystem behavior.
        self.data["revision_acceptances"] = []
        self.data["targets"] = [{"id": "T-A", "assessment": "PENDING", "delivery_state": "PLANNED",
                                  "original_acceptance_inventory": {"state": "NOT_INVENTORIED"}}]
        ledger = self.root / "docs/development/roadmap.json"
        ledger.write_text(json.dumps(self.data), encoding="utf-8")
        args = ["manage_roadmap.py", "--root", str(self.root), *report_args] + (["--write"] if write else [])
        output = io.StringIO()
        with mock.patch("sys.argv", args), contextlib.redirect_stdout(output), \
             mock.patch.object(roadmap, "validate", side_effect=lambda data, root, **kwargs: roadmap.validate_tasks(data, root, self.targets)), \
             mock.patch.object(roadmap, "render", return_value={}):
            result = roadmap.main()
        return result, json.loads(output.getvalue())

    def test_cli_report_with_and_without_path_shows_partial_count(self):
        result, report = self.invoke_main(write=True, report_args=["--report"])
        self.assertFalse(result, report)
        self.assertEqual(report["metrics"]["targets_partial"], {"label": "部分完成", "count": 0, "target_ids": []})
        path = self.root / "report.json"
        result, saved = self.invoke_main(report_args=["--report", str(path)])
        self.assertFalse(result, saved)
        self.assertEqual(report, saved)
        self.assertEqual(report, roadmap.read_json(path))

    def test_cli_write_bootstraps_cards_and_check_detects_manual_drift(self):
        (self.root / self.data["implementation_tasks"][1]["plan_path"]).unlink()
        result, report = self.invoke_main(write=True)
        self.assertFalse(result, report)
        directory = self.root / "docs/development/task-plans"
        self.assertEqual(len(list(directory.glob("WP*.md"))), 14)
        result, report = self.invoke_main()
        self.assertFalse(result, report)
        card = directory / "WP02.md"
        card.write_text(card.read_text(encoding="utf-8") + "Manual drift\n", encoding="utf-8")
        result, report = self.invoke_main()
        self.assertTrue(result)
        self.assertTrue(any("task-plans/WP02.md" in error for error in report["errors"]), report)

    def test_cli_invalid_definition_does_not_generate_cards(self):
        self.definition["scope"] = []
        self.save_definitions()
        result, report = self.invoke_main(write=True)
        self.assertTrue(result)
        self.assertTrue(any("nonempty scope" in error for error in report["errors"]), report)
        self.assertFalse((self.root / "docs/development/task-plans/WP01.md").exists())

    def test_card_content_changes_when_definition_changes(self):
        self.assertTrue(callable(getattr(roadmap, "render_cards", None)), "render_cards is required")
        old = roadmap.render_cards(self.definitions, self.data)
        self.definition["acceptance_negative"].append("Revocation prevents a late worker effect.")
        new = roadmap.render_cards(self.definitions, self.data)
        self.assertNotEqual(old["task-plans/WP02.md"], new["task-plans/WP02.md"])
        self.assertIn("Revocation prevents a late worker effect.", new["task-plans/WP02.md"])


class FormalAcceptanceRouteTests(unittest.TestCase):
    """Synthetic injected adapter verdicts isolate manager routing, never adoption."""

    setUpClass = classmethod(ProgressIntegrityTests.setUpClass.__func__)
    setUp = ProgressIntegrityTests.setUp
    prepare_assessed_wp01 = ProgressIntegrityTests.prepare_assessed_wp01

    def new_result(self, runtime=False):
        return {'basis_adoption_valid': True, 'inventory_coverage_valid': True,
                'target_runtime_valid': {'PLM-ITER-01': runtime, 'PLM-REL-01': runtime}, 'errors': []}

    def routed_validate(self, result):
        self.assertTrue(hasattr(roadmap, 'acceptance_basis'), 'manager must wire the independent adapter')
        self.data['acceptance_basis'] = {'manifest': {'path': 'synthetic only'}}
        with mock.patch.object(roadmap.acceptance_basis, 'evaluate', return_value=result):
            return roadmap.validate(self.data, ROOT, check_pins=False)

    def test_wp01_123_originals_plus_two_new_bases(self):
        self.prepare_assessed_wp01()
        for target in self.data['targets']:
            if target['id'] not in {'PLM-ITER-01', 'PLM-REL-01'}:
                target['original_acceptance_inventory'].update(state='COMPLETE', cases=[{'id': 'fixture', 'state': 'NOT_RUN'}])
        self.assertEqual(self.routed_validate(self.new_result()), [])
        self.assertEqual(roadmap.metrics(self.data)['original_inventories_complete'], 123)

    def test_other_123_keep_original_gate(self):
        for target in self.data['targets']:
            if target['id'] in {'PLM-ITER-01', 'PLM-REL-01'}:
                continue
            target['delivery_state'] = 'DONE'
        errors = self.routed_validate(self.new_result(True))
        self.assertEqual(sum('DONE requires all original acceptance cases' in e for e in errors), 123)

    def test_iter_rel_route_preserves_all_noninventory_and_task_gates(self):
        for target in self.data['targets']:
            if target['id'] in {'PLM-ITER-01', 'PLM-REL-01'}:
                target['delivery_state'] = 'DONE'
        errors = self.routed_validate(self.new_result(True))
        self.assertFalse(any('DONE requires all original acceptance cases' in e for e in errors), errors)
        for phrase in ['DONE with required revision cases', 'DONE lacks implementation', 'DONE lacks audited remote-main', 'target DONE with unfinished']:
            self.assertTrue(any(phrase in e for e in errors), (phrase, errors))

    def test_adoption_inventory_alone_cannot_close_target(self):
        next(t for t in self.data['targets'] if t['id'] == 'PLM-ITER-01')['delivery_state'] = 'DONE'
        errors = self.routed_validate(self.new_result())
        self.assertTrue(any('acceptance basis runtime remains unverified' in e for e in errors), errors)

    def test_unadopted_candidate_leaves_all_original_states_unchanged(self):
        before = copy.deepcopy(self.data)
        # routed_validate installs this isolated selection before calling validate;
        # the real baseline may already select an adopted manifest.
        before['acceptance_basis'] = {'manifest': {'path': 'synthetic only'}}
        result = self.new_result()
        result.update(basis_adoption_valid=False, inventory_coverage_valid=False)
        self.assertEqual(self.routed_validate(result), [])
        self.assertEqual(self.data, before)

    def test_cli_report_does_not_label_coverage_as_adoption(self):
        result = self.new_result()
        result['basis_adoption_valid'] = False
        with tempfile.TemporaryDirectory() as temporary:
            output = Path(temporary) / 'basis-report.json'
            args = ['manage_roadmap.py', '--root', str(ROOT), '--basis-report', str(output)]
            with mock.patch('sys.argv', args), contextlib.redirect_stdout(io.StringIO()), \
                 mock.patch.object(roadmap.acceptance_basis, 'evaluate', return_value=result), \
                 mock.patch.object(roadmap, 'validate', return_value=['isolated CLI report fixture']):
                roadmap.main()
            self.assertIn('unverified', json.loads(output.read_text())['inventory_route'])

    def test_cli_report_and_gate_use_one_independent_observation(self):
        with tempfile.TemporaryDirectory() as temporary:
            output = Path(temporary) / 'basis-report.json'
            args = ['manage_roadmap.py', '--root', str(ROOT), '--basis-report', str(output)]
            with mock.patch('sys.argv', args), contextlib.redirect_stdout(io.StringIO()), \
                 mock.patch.object(roadmap.acceptance_basis, 'evaluate', return_value=self.new_result()) as evaluate, \
                 mock.patch.object(roadmap, 'render', return_value={}), \
                 mock.patch.object(roadmap, 'render_cards', return_value={}):
                roadmap.main()
            self.assertEqual(evaluate.call_count, 1)

    def test_known_missing_originals_cannot_be_fabricated_to_bypass_basis(self):
        for target in self.data['targets']:
            if target['id'] in {'PLM-ITER-01', 'PLM-REL-01'}:
                target['original_acceptance_inventory'].update(state='COMPLETE', cases=[{'id': 'invented', 'state': 'NOT_RUN'}])
        errors = self.routed_validate(self.new_result())
        self.assertEqual(sum('known missing original inventory cannot be relabelled' in e for e in errors), 2)

    def test_real_ledger_keeps_recovered_rows_without_claiming_original_completeness(self):
        actual = copy.deepcopy(self.baseline)
        inventories = [t['original_acceptance_inventory'] for t in actual['targets'] if t['id'] in {'PLM-ITER-01', 'PLM-REL-01'}]
        self.assertEqual([len(i['cases']) for i in inventories], [99, 122])
        self.assertTrue(all(i['state'] == 'NOT_INVENTORIED' for i in inventories))
        self.assertEqual(roadmap.validate(actual, ROOT, check_pins=False), [])


if __name__ == "__main__":
    unittest.main()
