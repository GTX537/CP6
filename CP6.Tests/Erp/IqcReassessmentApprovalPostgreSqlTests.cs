using System.Data;
using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        // 隔离专业来源仅签发精确选择适用的复用规则，不提供内部业务结果。
        private sealed partial class SimulatedIqcObservations : IIqcReassessmentSourceV1
        {
            internal bool RequireFirstNew;
            internal string[] RequireNewFrom = [];
            internal bool RuleUnavailable;
            internal bool WrongRuleOwner;
            public string RuleOwner => "SIMULATED_IQC_REUSE";

            public Task<IqcReuseCutV1?> HoldReuseAsync(CP6Context db, Guid actor, Guid environment,
                IqcReuseRequestV1 request, CancellationToken ct)
            {
                if (RuleUnavailable || !ReferenceEquals(db, h.Db) || db.CurrentTenantId != h.Tenant ||
                    environment != ScopeEnvironment || actor != h.User && actor != AdditionalReader ||
                    request.Task != request.Snapshot.TaskId || request.Range.Part != request.Range.Current.PartId ||
                    request.Program.Reference != source || request.Program.Plan != request.Policy.Plan ||
                    request.Range.Source != GoodsReceiptWireV1.Source(request.Range.Receipt, request.Range.Part) ||
                    request.InputDigest != IqcEvidenceV1.Digest(new { Id = request.Task, range = request.Range,
                        request.Snapshot.Digest, original = request.Original, program = request.Program,
                        policy = request.Policy, slots = request.Selection }))
                    return Task.FromResult<IqcReuseCutV1?>(null);
                var rule = new EngineeringSourceRefV1(WrongRuleOwner ? "OTHER" : RuleOwner, source.Id, "1",
                    IqcEvidenceV1.Digest(new { source, request.InputDigest, RequireFirstNew }));
                return Task.FromResult<IqcReuseCutV1?>(new(h.Tenant, environment, "REAL", actor,
                    db.Database.CurrentTransaction!, request.InputDigest, rule, RequireFirstNew ? [request.Selection[0].Id] :
                        request.Selection.Where(s => RequireNewFrom.Contains(s.MemberRange!.From)).Select(s => s.Id).ToArray()));
            }
        }

        private static IqcInspectionOwnerV1 ReassessmentPeer(DecisionFixture f, CP6Context db, bool reviewer)
        {
            var h = f.Purchase.H with { Db = db };
            var person = reviewer ? DecisionActor(h, f.Professional.First) : h;
            var (_, _, gr) = Owners(person, db, f.Purchase.Catalog, f.Purchase.Professional);
            var authority = IqcAuthority(person);
            var sequence = new WmsSequenceService(db);
            var inbound = new InboundService(db, sequence, new StockMovementService(db, sequence, owner: authority),
                owner: authority, receiptSources: new([gr])).ReceiptProtocol;
            var family = new IqcFamilyEvidence(h, f.Family.Domain, f.Family.Registration) { AdditionalReader = f.Professional.First };
            var evidence = new SimulatedIqcObservations(h, f.Professional.Document.Reference) { AdditionalReader = f.Professional.First };
            var qap = IqcPolicyOwner(person, f.Professional, gr, family, new IqcQualityResultReaderV1(db, authority, [evidence]),
                new StockIqcResultSourceV1(db, authority, ScopeFence(person)));
            return new(db, authority, ScopeFence(person), gr, inbound, qap, evidence);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_rejects_incomplete_members_drift_unknown_rule_and_wrong_leaf()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Id;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Author.ReassessmentOptionsAsync(id, default));
            await CorrectLeaf(f, "40", "100");
            var evidence = f.Purchase.Professional;
            var original = evidence.IqcEvidence!;
            async Task Refuse(Func<QualityPopulationV1, QualityPopulationV1> alter, string reason)
            {
                evidence.IqcEvidence = value =>
                {
                    var old = original(value);
                    return old with { Population = old.Population with { Population = alter(old.Population.Population) } };
                };
                var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Author.ReassessmentOptionsAsync(id, default));
                Assert.Equal(reason, error.Message);
            }
            await Refuse(p => p with { Members = p.Members[..20] }, "INCOMPLETE_POPULATION");
            foreach (var duplicate in new[] { true, false })
                await Refuse(p =>
                {
                    var members = p.Members.ToArray();
                    members[1] = duplicate ? members[1] with { MemberId = members[0].MemberId }
                        : members[1] with { Range = members[0].Range };
                    return p with { Members = members, Membership = QualityPolicyOwnerV1.Membership(members) };
                }, "MEMBER_SET_CONFLICT");
            evidence.IqcEvidence = value => original(value) with { Part = Guid.NewGuid() };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Author.ReassessmentOptionsAsync(id, default));
            evidence.IqcEvidence = original;
            f.Evidence.RuleUnavailable = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Author.ReassessmentOptionsAsync(id, default));
            f.Evidence.RuleUnavailable = false;
            f.Evidence.WrongRuleOwner = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Author.ReassessmentOptionsAsync(id, default));
            f.Evidence.WrongRuleOwner = false;
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var basis = options.Basis;
            var altered = basis.Program.Requirements[0] with { Method = basis.Program.Reference with { Version = "2" } };
            Assert.Throws<OrderPriceCorrectionException>(() => IqcInspectionOwnerV1.ReassessmentLines(f.Task,
                basis with { Program = basis.Program with { Requirements = [altered] } }));
            var range = basis.Range;
            Assert.Throws<OrderPriceCorrectionException>(() => QualityPolicyOwnerV1.LocalEffective(range with
                { Current = range.Current with { Effective = [new("0","1.5")] } }, f.Task));
            Assert.Throws<OrderPriceCorrectionException>(() => QualityPolicyOwnerV1.LocalEffective(range with
                { Current = range.Current with { Effective = [] } }, f.Task));
            Assert.Throws<OrderPriceCorrectionException>(() => QualityPolicyOwnerV1.LocalEffective(range with
                { Physical = range.Physical with { OriginalPhysicalQuantity = null } }, f.Task));
            var crossed = basis.Slots[0] with { MemberRange = new("19","41") };
            Assert.Throws<OrderPriceCorrectionException>(() => IqcInspectionOwnerV1.ReassessmentLines(f.Task,
                basis with { Slots = [crossed, ..basis.Slots.Skip(1)] }));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_H2_H4_lists_content_and_read_gate_cover_keys_versions_and_conflicts()
        {
            await using var f = await InspectedPurchase();
            await CorrectLeaf(f, "40", "100");
            var id = f.Task.Id;
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var lines = options.Lines;
            var fail = lines.Old.First(l => l.Evaluation == "FAIL");
            var input = new IqcReassessmentInputV1(0, options.BasisDigest, lines, "逐件核对原检验依据");
            var key = Guid.NewGuid();
            async Task Rejected(IqcReassessmentLinesV1 wrong)
            {
                var request = input with { Lines = wrong };
                var refused = await f.Author.CheckReassessmentAsync("DRAFT", key, id, options.Etag, request, default);
                Assert.Equal("REJECTED_BEFORE_REGISTRATION", refused.State);
                Assert.Equal(422, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    f.Author.DraftReassessmentAsync(key, id, options.Etag, request, default))).Status);
            }
            await Rejected(lines with { Old = lines.Old[..^1] });
            await Rejected(lines with { New = [lines.New[1], ..lines.New.Skip(1)] });
            await Rejected(lines with { Old = lines.Old.Where(l => l.Evaluation != "FAIL").ToArray() });
            await Rejected(lines with { Old = lines.Old.Select(l => l == fail ? l with { Evaluation = "PASS" } : l).ToArray() });
            await Rejected(lines with { New = [lines.New[0] with { OldSlot = lines.Old.First(l => l.Action == "EXCLUDE").OldSlot },
                ..lines.New.Skip(1)] });
            foreach (var bad in new EngineeringSourceRefV1?[] { null, fail.Measurement with { Owner = "" },
                fail.Measurement with { Owner = "OTHER" }, fail.Measurement with { Id = Guid.Empty },
                fail.Measurement with { Digest = "" }, fail.Measurement with { Version = "" } })
                await Rejected(lines with { Old = lines.Old.Select(l => l == fail ? l with { Measurement = bad! } : l).ToArray() });
            var tag = options.Etag.Replace(id.ToString("D"), Guid.NewGuid().ToString("D"));
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.DraftReassessmentAsync(key, id, tag, input, default))).Status);
            Assert.Equal("NOT_REGISTERED", (await f.Author.CheckReassessmentAsync("DRAFT", key, id, options.Etag, input, default)).State);
            var draft = await f.Author.DraftReassessmentAsync(key, id, options.Etag, input, default);
            Assert.Equal(draft, (await f.Author.CheckReassessmentAsync("DRAFT", key, id, options.Etag, input, default)).Receipt);
            var changed = input with { Reason = "另一份正文" };
            Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.DraftReassessmentAsync(key, id, options.Etag, changed, default))).Status);
            Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.ValidateReassessmentAsync(Guid.NewGuid(), id, draft.Etag, changed with { ExpectedRevision = 1 }, default))).Status);

            var controller = new QcInspectionController(null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            async Task<byte[]> Denied(Task<IActionResult> call)
            {
                var result = Assert.IsType<NotFoundObjectResult>(await call);
                Assert.Equal(404, result.StatusCode);
                Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
                return JsonSerializer.SerializeToUtf8Bytes(result.Value);
            }
            var missing = await Denied(controller.QueryReassessment(f.Author, Guid.NewGuid(), default));
            Assert.Equal(missing, await Denied(controller.ReadReassessment(f.Author, id, 999, default)));
            Assert.Equal(missing, await Denied(controller.ReassessmentOptions(f.Author, Guid.NewGuid(), default)));
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            controller.Request.Headers["Idempotency-Key"] = "AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA";
            Assert.Equal(400, Assert.IsType<ObjectResult>(await controller.DraftReassessment(f.Author, id,
                JsonSerializer.SerializeToElement(input, json), default)).StatusCode);
            controller.Request.Headers["Idempotency-Key"] = key.ToString("D");
            controller.Request.Headers.IfMatch = options.Etag;
            Assert.Equal(400, Assert.IsType<ObjectResult>(await controller.DraftReassessment(f.Author, id,
                JsonSerializer.SerializeToElement(new { input.ExpectedRevision, input.BasisDigest, input.Lines, input.Reason, extra = true }, json), default))
                .StatusCode);
            f.Evidence.HideDisposition = true;
            Assert.Equal(missing, await Denied(controller.QueryReassessment(f.Author, key, default)));
            Assert.Equal(missing, await Denied(controller.ReadReassessment(f.Author, id, 1, default)));
            Assert.Equal(missing, await Denied(controller.DraftReassessment(f.Author, id, JsonSerializer.SerializeToElement(changed, json), default)));
            f.Evidence.HideDisposition = false;
            var h = f.Purchase.H;
            await using var other = server.ContextForDatabase(h.Db.Database.GetDbConnection().Database,
                new CP6.Core.Services.Common.TenantContext { CurrentTenantId = Guid.NewGuid() });
            Assert.Null(await new IqcReassessmentStoreV1(other, ScopeEnvironment).Read(id, 1, default));
            Assert.Null(await new IqcReassessmentStoreV1(h.Db, Guid.NewGuid()).Read(id, 1, default));
            await using var peer = PeerContext(f);
            Assert.Equal(draft, await ReassessmentPeer(f, peer, false).QueryReassessmentAsync(key, default));
            await h.Db.Sys_Menus.Where(m => m.MenuKey == "wms-qc-inspection").ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false));
            Assert.Equal(missing, await Denied(controller.QueryReassessment(f.Author, key, default)));
            Assert.Equal(missing, await Denied(controller.ReadReassessment(f.Author, id, 1, default)));
        }

        private sealed class AbortReassessmentJournal : DbCommandInterceptor
        {
            internal bool Armed;
            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (Armed && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal))
                {
                    Armed = false;
                    throw new IOException("隔离探针拒绝第二次写入");
                }
                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_H1_H3_approval_is_committed_once_and_staged_sources_never_qualify()
        {
            var reject = new AbortReassessmentJournal();
            var locks = new QapLockCommands();
            var admission = new IqcDiscoverySql();
            await using var f = await SubmitMeasuredLeaf(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90, reject, locks, admission);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","90","ACCEPTED"),new("90","100","REJECTED")])));
            await CorrectLeaf(f, "40", "100");
            var id = f.Task.Id;
            var h = f.Purchase.H;
            var db = h.Db;
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var frozen = await FreezeList(f, options);
            var input = Approval(options, frozen);
            var key = Guid.NewGuid();
            Task<IqcReassessmentReceiptV1> ApproveOnce() =>
                f.Reviewer.ApproveReassessmentAsync(key, id, frozen.Etag, input, default);
            f.Evidence.ChangedDecisionAuthority = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(ApproveOnce);
            f.Evidence.ChangedDecisionAuthority = false;
            f.Evidence.ChangeFinalOnce = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(ApproveOnce);
            reject.Armed = true;
            await Assert.ThrowsAsync<IOException>(ApproveOnce);
            Assert.False(reject.Armed);
            Assert.Equal("NOT_REGISTERED", (await f.Reviewer.CheckReassessmentAsync("APPROVED", key, id,
                frozen.Etag, input, default)).State);
            var store = new IqcReassessmentStoreV1(db, ScopeEnvironment);
            Assert.Equal(frozen, (await store.Read(id, null, default))!.Receipt);
            await using var peer = PeerContext(f);
            var oldReader = new IqcReassessmentStoreV1(peer, ScopeEnvironment);
            await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var original = (await store.Read(id, null, default))!;
                var staged = original with { Approver = f.Professional.First, Receipt = frozen with
                    { Revision = 4, State = "APPROVED", RequestKey = key } };
                await tx.CreateSavepointAsync("stage");
                await store.Append(staged, f.Professional.First, [1], default);
                Assert.Null(await store.Read(id, 4, default));
                Assert.Null(await oldReader.Read(id, 4, default));
                await tx.RollbackToSavepointAsync("stage");
                Assert.False(await store.Staged(id, default));
                await store.Append(staged, f.Professional.First, [1], default);
                await tx.ReleaseSavepointAsync("stage");
                Assert.True(await store.Staged(id, default));
                Assert.Null(await store.Read(id, 4, default));
                await tx.RollbackAsync();
            }
            Assert.Null(await store.Read(id, 4, default));
            await using var snapshotDb = PeerContext(f);
            await using var snapshot = await snapshotDb.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
            var earlier = new IqcReassessmentStoreV1(snapshotDb, ScopeEnvironment);
            Assert.Null(await earlier.Read(id, 4, default));
            var another = ReassessmentPeer(f, peer, true);
            var results = await Task.WhenAll(ApproveOnce(), another.ApproveReassessmentAsync(key, id, frozen.Etag, input, default));
            Assert.Equal(results[0], results[1]);
            var approved = results[0];
            Assert.Equal(4, approved.Revision);
            Assert.Equal(approved, await another.QueryReassessmentAsync(key, default));
            Assert.Null(await earlier.Read(id, 4, default));
            await snapshot.RollbackAsync();
            Assert.Equal(approved, (await earlier.Read(id, null, default))!.Receipt);
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), id, frozen.Etag, input, default))).Status);

            async Task Verify(bool selfWrite, bool released)
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                var lease = await ScopeFence(h).AcquireAsync(default);
                var caller = await Read(h, f.Authority);
                var gr = new GoodsReceiptStoreV1(db);
                await tx.CreateSavepointAsync("prior");
                if (selfWrite)
                {
                    await gr.HoldReceipt(f.Task.Receipt, default);
                    await gr.AddFact(f.Task.Receipt, "VOID", 3, new { options.Basis.Range.Correction,
                        Scope = new[] { options.Basis.Range.Current } }, default);
                    if (released) await tx.ReleaseSavepointAsync("prior");
                    await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Hold());
                }
                else
                {
                    var root = $"cp6-iqc/{h.Tenant:D}/{ScopeEnvironment:D}/{f.Task.Part:D}";
                    var first = new IqcInspectionStoreV1(db, ScopeEnvironment);
                    var count = locks.Roots.GetValueOrDefault(root);
                    admission.Active = true;
                    await first.HoldTask(f.Task.Part, default);
                    Assert.Equal(approved, (await Hold()).Receipt);
                    await gr.HoldReceipt(f.Task.Receipt, default);
                    var inbound = new InboundReceiptStoreV1(db);
                    await inbound.HoldRequest((await inbound.ByPurchase(f.Task.Receipt, default))!.Id, default);
                    AssertLocks(1);
                    Assert.Equal(count + 1, locks.Roots[root]);
                    await tx.RollbackToSavepointAsync("prior");
                    caller = await Read(h, f.Authority);
                    Assert.Equal(approved, (await Hold()).Receipt);
                    await first.HoldTask(f.Task.Part, default);
                    AssertLocks(2);
                    admission.Active = false;
                    Assert.Equal(count + 2, locks.Roots[root]);
                    await f.Authority.ValidateFinalAuthorityAsync(caller, h.User, default);

                    void AssertLocks(int times)
                    {
                        foreach (var part in new[] { "cp6_pur_gr_v1.hold_arrival(", "cp6_pur_gr_v1.hold_receipt(",
                            "cp6_inbound_receipt_v1.hold_source(", "cp6_inbound_receipt_v1.hold_request(" })
                            Assert.Equal(times, admission.Commands.Count(s => s.Contains("SELECT " + part, StringComparison.Ordinal)));
                    }
                }
                await tx.RollbackAsync();

                Task<IqcReassessmentVersionV1> Hold() => f.Author.HoldApprovedReassessmentAsync(db, caller, lease, id,
                    approved.Revision, approved.ContentDigest, default);
            }
            await Verify(true, false);
            await Verify(true, true);
            await Verify(false, false);
            f.Evidence.ChangedDecisionAuthority = true;
            await using var outer = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var bound = await ScopeFence(h).AcquireAsync(default);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(async () => await f.Author.HoldApprovedReassessmentAsync(
                db, await Read(h, f.Authority), bound, id, 4, approved.ContentDigest, default));
            await outer.RollbackAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_migration_preserves_real_originals_and_follows_only_direct_roles()
        {
            var database = await server.CreateIsolatedDatabaseAsync("20261223140000_ReportAnalyticsActionsV1");
            await using var f = await SubmitMeasuredLeaf(database, "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","90","ACCEPTED"),new("90","100","REJECTED")])));
            await CorrectLeaf(f, "40", "100");
            var db = f.Purchase.H.Db;
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var writer = "iqcr_writer_" + suffix;
            var member = "iqcr_member_" + suffix;
            var reader = "iqcr_reader_" + suffix;
            var limited = "iqcr_limited_" + suffix;
            await db.Database.OpenConnectionAsync();
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using (var setup = new NpgsqlCommand($"""
                CREATE ROLE {writer} NOLOGIN;
                CREATE ROLE {reader} NOLOGIN;
                CREATE ROLE {limited} NOLOGIN;
                CREATE ROLE {member} LOGIN;
                GRANT {writer} TO {member};
                GRANT USAGE ON SCHEMA cp6_wms_iqc_v1 TO {writer},{reader},{limited};
                GRANT SELECT,INSERT ON cp6_wms_iqc_v1.tasks,cp6_wms_iqc_v1.observation_events,cp6_wms_iqc_v1.dispositions TO {writer};
                GRANT SELECT ON cp6_wms_iqc_v1.tasks,cp6_wms_iqc_v1.observation_events,cp6_wms_iqc_v1.dispositions TO {reader};
                GRANT SELECT ON cp6_wms_iqc_v1.tasks,cp6_wms_iqc_v1.observation_events TO {limited};
                ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO PUBLIC,{member};
                """, connection)) await setup.ExecuteNonQueryAsync();
            var before = await Originals();
            Assert.True(before.Length >= 300);
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Equal(before, await Originals());
            Assert.Equal(0, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.oid='cp6_wms_iqc_v1.reassessments'::regclass AND (a.grantee=0 OR a.grantee=to_regrole({member}))
                """).SingleAsync());
            Assert.False(await Can(limited, "SELECT"));
            Assert.True(await Can(reader, "SELECT"));
            Assert.False(await Can(reader, "INSERT"));
            Assert.True(await Can(member, "INSERT"));
            Assert.True(await Can(member, "SELECT"));
            Assert.False(await Can(member, "UPDATE"));
            Assert.False(await Can(member, "DELETE"));
            var options = await f.Author.ReassessmentOptionsAsync(f.Task.Id, default);
            var draft = await f.Author.DraftReassessmentAsync(Guid.NewGuid(), f.Task.Id, options.Etag,
                new(0, options.BasisDigest, options.Lines, "核对直接授权"), default);
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                var saved = await new IqcReassessmentStoreV1(db, ScopeEnvironment).Read(f.Task.Id, 1, default);
                await using var enter = new NpgsqlCommand($"SET LOCAL ROLE {member}", connection);
                await enter.ExecuteNonQueryAsync();
                Assert.Equal(draft, (await new IqcReassessmentStoreV1(db, ScopeEnvironment).Read(f.Task.Id, 1, default))!.Receipt);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_wms_iqc_v1.reassessments
                      (tenant_id,environment_id,task_id,revision,scope_version,actor_id,operation_id,author_id,state,body,digest)
                    SELECT tenant_id,environment_id,task_id,2,scope_version,actor_id,{Guid.NewGuid()},author_id,state,body,digest
                    FROM cp6_wms_iqc_v1.reassessments WHERE task_id={saved!.Receipt.TaskId}
                    """);
                await tx.RollbackAsync();
            }
            await using var revoke = new NpgsqlCommand($"REVOKE {writer} FROM {member}", connection);
            await revoke.ExecuteNonQueryAsync();
            Assert.False(await Can(member, "SELECT"));
            Assert.False(await Can(member, "INSERT"));

            Task<bool> Can(string role, string verb) => db.Database.SqlQuery<bool>(
                $"SELECT has_table_privilege({role},'cp6_wms_iqc_v1.reassessments',{verb}) AS \"Value\"").SingleAsync();
            Task<string[]> Originals() => db.Database.SqlQueryRaw<string>("""
                SELECT digest AS "Value" FROM (
                    SELECT md5(to_jsonb(t)::text) digest FROM cp6_wms_iqc_v1.tasks t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.observation_events t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.dispositions t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.deliveries t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_pur_gr_v1.facts t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_quality_policy_v1.task_contexts t
                ) old ORDER BY digest
                """).ToArrayAsync();
        }

        private static async Task CorrectLeaf(DecisionFixture f, string to, string end, long version = 1)
        {
            var task = f.Task;
            var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
            var before = await f.Purchase.Gr.ReadReceiptAsync(task.Receipt, default);
            f.Purchase.Professional.Correction = new(f.Purchase.H.Tenant, ScopeEnvironment, "REAL", null!, task.Receipt,
                version, task.StockOperation, correction, [new(task.Part, [new("0","20"), new(to,end)], [new("20",to)])]);
            await f.Purchase.Gr.ApplyVoidAsync(Guid.NewGuid(), task.Receipt, before.ScopeTag, new(correction), default);
        }

        private static async Task<IqcReassessmentReceiptV1> FreezeList(DecisionFixture f, IqcReassessmentOptionsV1 options)
        {
            var id = f.Task.Id;
            var input = new IqcReassessmentInputV1(options.Revision, options.BasisDigest, options.Lines, "逐件核对原检验依据");
            var draft = await f.Author.DraftReassessmentAsync(Guid.NewGuid(), id, options.Etag, input, default);
            Assert.Equal("DRAFT", draft.State);
            var valid = await f.Author.ValidateReassessmentAsync(Guid.NewGuid(), id, draft.Etag,
                input with { ExpectedRevision = draft.Revision }, default);
            Assert.Equal("VALIDATED", valid.State);
            var frozen = await f.Author.FreezeReassessmentAsync(Guid.NewGuid(), id, valid.Etag,
                input with { ExpectedRevision = valid.Revision }, default);
            Assert.Equal("FROZEN", frozen.State);
            Assert.Equal(draft.ContentDigest, frozen.ContentDigest);
            return frozen;
        }

        private static IqcReassessmentInputV1 Approval(IqcReassessmentOptionsV1 options, IqcReassessmentReceiptV1 frozen) =>
            new(frozen.Revision, options.BasisDigest, options.Lines, "逐件核对原检验依据");

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_P80_preserves_every_measurement_and_recovers_independent_approval()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Id;
            var previous = (await f.Author.DispositionAsync(id, default)).LastDecision!;
            var gr = await f.Author.DeliveryAsync(id, previous.GrKey, default);
            var stock = await f.Author.DeliveryAsync(id, previous.StockKey, default);
            await CorrectLeaf(f, "40", "100");
            var before = await RegistrationCounts(f.Purchase.H);
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            Assert.Equal("80", options.Basis.Population.PopulationQuantity);
            Assert.Equal("100", options.Basis.Context.Mapping.LocalExtent);
            Assert.Equal(new QualityRangeV1[] { new("0","20"), new("40","100") }, options.Basis.Context.LocalRanges);
            Assert.Equal(80, Assert.Single(options.Basis.Policy.Sampling!).Members.Length);
            Assert.Equal(100, options.Lines.Old.Length);
            Assert.Equal(80, options.Lines.New.Length);
            Assert.Equal(70, options.Lines.Old.Count(l => l.Action == "REUSE" && l.ReuseEvaluation == "PASS"));
            Assert.Equal(10, options.Lines.Old.Count(l => l.Action == "REUSE" && l.ReuseEvaluation == "FAIL"));
            foreach (var old in options.Lines.Old)
            {
                var entry = options.Basis.Snapshot.SlotEntries.Single(s => s.Slot.Id == old.OldSlot);
                var number = int.Parse(entry.Slot.MemberRange!.From) + 1;
                Assert.Equal(number is >= 21 and <= 40 ? "EXCLUDE" : "REUSE", old.Action);
                Assert.Equal((entry.Sample!.Id, entry.Head!.Reference, entry.CurrentReview!.Id, entry.Head.Evaluation),
                    (old.Sample, old.Measurement, old.Review, old.Evaluation));
                if (old.Action == "REUSE")
                    Assert.Equal(old.NewSlot, options.Lines.New.Single(n => n.OldSlot == old.OldSlot).Slot);
            }
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Author.RegisterAsync(
                Guid.NewGuid(), new(f.Task.Receipt, f.Task.Part, f.Task.Source, f.Task.ScopeTag), default))).Status);
            var frozen = await FreezeList(f, options);
            var input = Approval(options, frozen);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.ApproveReassessmentAsync(Guid.NewGuid(), id, frozen.Etag, input, default));
            var key = Guid.NewGuid();
            f.Commit.Aborts.Enqueue("40001");
            f.Commit.Aborts.Enqueue("40P01");
            f.Commit.Armed = true;
            var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Reviewer.ApproveReassessmentAsync(key, id, frozen.Etag, input, default));
            Assert.Equal("IQC_OUTCOME_UNKNOWN", lost.Message);
            Assert.Equal(2, f.Commit.Aborted);
            var receipt = await f.Reviewer.QueryReassessmentAsync(key, default);
            Assert.Equal("APPROVED", receipt.State);
            Assert.Equal(receipt, await f.Reviewer.ApproveReassessmentAsync(key, id, frozen.Etag, input, default));
            var approved = await f.Author.ReadReassessmentAsync(id, receipt.Revision, default);
            Assert.Equal(frozen.ContentDigest, approved.Receipt.ContentDigest);
            Assert.NotEqual(approved.Author, approved.Approver);
            Assert.Equal(IqcEvidenceV1.Digest(options.Lines), IqcEvidenceV1.Digest(approved.Input.Lines));
            Assert.Equal(before, await RegistrationCounts(f.Purchase.H));
            Assert.Equal("REOPEN", (await f.Author.DispositionAsync(id, default)).State);
            Assert.Equal(gr.Body, (await f.Author.DeliveryAsync(id, gr.Key, default)).Body);
            Assert.Equal(stock.Body, (await f.Author.DeliveryAsync(id, stock.Key, default)).Body);
            Assert.Null((await Acceptance(f).ReadAsync(f.Task.Receipt, default)).Accepted);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_only_D_changes_and_pending_slots_have_no_fabricated_observation()
        {
            var batch = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [], "40");
            await using var c = batch.Single(f => f.Task.BaseSlots.Length == 40);
            var d = batch.Single(f => f.Task.BaseSlots.Length == 60);
            await Decide(c, await Approve(c, await Freeze(c)));
            await Decide(d, await Approve(d, await Freeze(d, split:
                [new("0","59","ACCEPTED"), new("59","60","REJECTED")])));
            async Task<byte[]> Unaffected()
            {
                var view = await c.Author.DispositionAsync(c.Task.Id, default);
                var task = await c.Author.ReadAsync(c.Task.Id, default);
                var gr = await c.Author.DeliveryAsync(task.Id, view.LastDecision!.GrKey, default);
                var stock = await c.Author.DeliveryAsync(task.Id, view.LastDecision.StockKey, default);
                return IqcEvidenceV1.Encode(new { task, view, gr, stock });
            }
            var before = await Unaffected();
            await CorrectLeaf(d, "30", "60");
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => c.Author.ReassessmentOptionsAsync(c.Task.Id, default));
            d.Evidence.RequireFirstNew = true;
            var options = await d.Author.ReassessmentOptionsAsync(d.Task.Id, default);
            Assert.Equal("50", options.Basis.Population.PopulationQuantity);
            var offset = int.Parse(d.Purchase.Receipt.Parts.Single(p => p.Id == d.Task.Part).ArrivalRange.From.Split('.')[0]);
            Assert.Equal(Enumerable.Range(41,20).Concat(Enumerable.Range(71,30)),
                options.Basis.Slots.Select(s => offset + int.Parse(s.MemberRange!.From) + 1));
            var pending = Assert.Single(options.Lines.New, n => n.Action == "NEW_MEASUREMENT");
            Assert.Null(pending.OldSlot);
            var frozen = await FreezeList(d, options);
            var approved = await d.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), d.Task.Id, frozen.Etag,
                Approval(options, frozen), default);
            Assert.Equal("APPROVED", approved.State);
            Assert.Equal(before, await Unaffected());
        }

        private static FulfilmentRefV1 IssueLeafVoid(DecisionFixture f, long prior, FulfilmentRangeV1[] kept, FulfilmentRangeV1[] excluded)
        {
            var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
            f.Purchase.Professional.VerifiedCorrections.Add(correction, new(f.Purchase.H.Tenant, ScopeEnvironment,
                "REAL", null!, f.Task.Receipt, prior, f.Task.StockOperation, correction, [new(f.Task.Part, kept, excluded)]));
            return correction;
        }

        private static async Task ApplyLeafVoid(DecisionFixture f, long prior, FulfilmentRangeV1[] kept, FulfilmentRangeV1[] excluded)
        {
            var gr = f.Purchase.Gr;
            var before = await gr.ReadReceiptAsync(f.Task.Receipt, default);
            Assert.Equal(prior.ToString(), before.ScopeVersion);
            var reference = IssueLeafVoid(f, prior, kept, excluded);
            await gr.ApplyVoidAsync(Guid.NewGuid(), f.Task.Receipt, before.ScopeTag, new(reference), default);
        }

        private static async Task HoldReassessment(DecisionFixture f, IqcReassessmentReceiptV1 approved)
        {
            var h = f.Purchase.H;
            await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var lease = await ScopeFence(h).AcquireAsync(default);
            var caller = await Read(h, f.Authority);
            var held = await f.Author.HoldApprovedReassessmentAsync(h.Db, caller, lease, f.Task.Id,
                approved.Revision, approved.ContentDigest, default);
            Assert.Equal(approved, held.Receipt);
            await f.Authority.ValidateFinalAuthorityAsync(caller, h.User, default);
            await tx.RollbackAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_RepeatedAdjacentAndSeparatedVoidsInvalidatePreviousApproval()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Id;
            await ApplyLeafVoid(f, 1, [new("0","20"), new("40","100")], [new("20","40")]);
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var frozen = await FreezeList(f, options);
            var approved = await f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), id, frozen.Etag,
                Approval(options, frozen), default);
            await HoldReassessment(f, approved);
            await ApplyLeafVoid(f, 2, [new("0","20"), new("45","68"), new("76","100")],
                [new("20","40"), new("40","45"), new("68","76")]);
            var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => HoldReassessment(f, approved));
            Assert.Equal((409,"IQC_REASSESSMENT_CHANGED"), (stale.Status, stale.Message));
            Assert.Equal(approved, await f.Reviewer.QueryReassessmentAsync(approved.RequestKey, default));
            var next = await f.Author.ReassessmentOptionsAsync(id, default);
            Assert.Equal((3L,3L,"67"), (next.Basis.Range.ScopeVersion, next.Basis.Range.ChangedAt, next.Basis.Population.PopulationQuantity));
            Assert.Equal(2, next.Basis.Range.Current.Excluded.Length);
            Assert.Equal(IqcEvidenceV1.Digest(options.Basis.Range.Current), IqcEvidenceV1.Digest(next.Basis.Range.Previous));
            Assert.Equal(Enumerable.Range(0,100).Where(n => n<20 || n>=45 && n<68 || n>=76),
                next.Basis.Slots.Select(s => int.Parse(s.MemberRange!.From)));
            Assert.Equal(33, next.Lines.Old.Count(l => l is { Action: "EXCLUDE", Reason: "VOID", NewSlot: null }));
            Assert.Equal(10, next.Lines.Old.Count(l => l is { Action: "REUSE", ReuseEvaluation: "FAIL" }));
            Assert.Equal(67, next.Lines.New.Select(n => n.OldSlot).Distinct().Count());
            // 仅重算 QAP 选择，核对从上一个抽样档降到下一个档。不作统计处置。
            var standard = f.Professional.Document.Reference;
            var table = new QualityCharacteristicV1("LABEL", "COUNT_TABLE", standard, "CANONICAL_HASH_ORDER",
                [new(40,69,8,0,1),new(70,100,12,1,2)], null, standard, standard);
            QualitySamplingInstructionV1 Select(QualityPopulationV1 pop) =>
                Assert.Single(QualityPolicyOwnerV1.Sample(pop, options.Basis.Policy.Plan!, [table]));
            Assert.Equal(12, Select(options.Basis.Population).Members.Length);
            var selected = Select(next.Basis.Population);
            Assert.Equal(8, selected.Members.Length);
            Assert.All(selected.Members, m => Assert.Contains(m, next.Basis.Population.Members));
            Assert.False(selected.MeasuredFactsPresent || selected.DecisionPresent);
            var updated = await FreezeList(f, next);
            var again = await f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), id, updated.Etag, Approval(next, updated), default);
            Assert.Equal(8, again.Revision);
            await HoldReassessment(f, again);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => HoldReassessment(f, approved));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_AllVoidedHasNoPopulationAndCannotUseFrozenInput()
        {
            await using var f = await InspectedPurchase();
            await CorrectLeaf(f, "40", "100");
            var id = f.Task.Id;
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var frozen = await FreezeList(f, options);
            await ApplyLeafVoid(f, 2, [], [new("0","100")]);
            var current = await f.Purchase.Gr.ReadReceiptAsync(f.Task.Receipt, default);
            Assert.Empty(Assert.Single(current.Scope).Effective);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.ReassessmentOptionsAsync(id, default))).Status);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), id, frozen.Etag, Approval(options, frozen), default))).Status);
            Assert.Equal(frozen, (await new IqcReassessmentStoreV1(f.Purchase.H.Db, ScopeEnvironment).Read(id, null, default))!.Receipt);
            Assert.Equal("REOPEN", (await f.Author.DispositionAsync(id, default)).State);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_TwoConnectionsCompeteForSameScopeAndDifferentCorrections()
        {
            await using var f = await InspectedPurchase();
            var p = f.Purchase;
            var id = f.Task.Receipt;
            var initial = await p.Gr.ReadReceiptAsync(id, default);
            var first = IssueLeafVoid(f, 1, [new("0","18"),new("53","100")], [new("18","53")]);
            var second = IssueLeafVoid(f, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            await using var peer = PeerContext(f);
            await peer.Database.OpenConnectionAsync();
            await p.H.Db.Database.OpenConnectionAsync();
            Assert.NotEqual(await peer.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync(),
                await p.H.Db.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync());
            var (_, _, gr) = Owners(p.H with { Db = peer }, peer, p.Catalog, p.Professional);
            async Task<string> Attempt(GoodsReceiptProviderV1 writer, FulfilmentRefV1 correction)
            {
                try
                {
                    await writer.ApplyVoidAsync(Guid.NewGuid(), id, initial.ScopeTag, new(correction), default);
                    return "OK";
                }
                catch (OrderPriceCorrectionException e) when (e.Status == 412 && e.Message == "GR_SCOPE_STALE") { return "STALE"; }
            }
            var result = await Task.WhenAll(Attempt(p.Gr, first), Attempt(gr, second));
            Assert.Equal(new[] { "OK", "STALE" }, result.Order());
            var options = await f.Author.ReassessmentOptionsAsync(f.Task.Id, default);
            Assert.Equal(2, options.Basis.Range.ScopeVersion);
            Assert.Equal(result[0] == "OK" ? first : second, options.Basis.Range.Correction);
            Assert.Equal(result[0] == "OK" ? 65 : 80, options.Lines.New.Length);
            Assert.Equal(1, await peer.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM cp6_pur_gr_v1.facts WHERE root_id={id} AND kind='VOID'").SingleAsync());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_DifferentApprovalNumbersCompeteAndChangedRuleIsRejected()
        {
            await using var f = await InspectedPurchase();
            await CorrectLeaf(f, "40", "100");
            var id = f.Task.Id;
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var frozen = await FreezeList(f, options);
            var request = Approval(options, frozen);
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            f.Evidence.RequireFirstNew = true;
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Reviewer.ApproveReassessmentAsync(first, id, frozen.Etag, request, default))).Status);
            f.Evidence.RequireFirstNew = false;
            var altered = request with { Lines = request.Lines with { Old = request.Lines.Old.Where(o => o.Evaluation!="FAIL").ToArray() } };
            Assert.Equal(422, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Reviewer.ApproveReassessmentAsync(first, id, frozen.Etag, altered, default))).Status);
            await using var peer = PeerContext(f);
            await peer.Database.OpenConnectionAsync();
            await f.Purchase.H.Db.Database.OpenConnectionAsync();
            Assert.NotEqual(await peer.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync(),
                await f.Purchase.H.Db.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync());
            var secondWriter = ReassessmentPeer(f, peer, true);
            async Task<IqcReassessmentReceiptV1?> Attempt(IqcInspectionOwnerV1 writer, Guid number)
            {
                try { return await writer.ApproveReassessmentAsync(number, id, frozen.Etag, request, default); }
                catch (OrderPriceCorrectionException e) when (e.Status is 412 or 409 && e.Message == "IQC_REASSESSMENT_CHANGED") { return null; }
            }
            var pair = await Task.WhenAll(Attempt(f.Reviewer, first), Attempt(secondWriter, second));
            var approved = Assert.Single(pair.OfType<IqcReassessmentReceiptV1>());
            Assert.Equal(4, approved.Revision);
            Assert.Equal(approved, await secondWriter.QueryReassessmentAsync(approved.RequestKey, default));
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Reviewer.QueryReassessmentAsync(approved.RequestKey == first ? second : first, default))).Status);
            Assert.Equal(1, await peer.Database.SqlQuery<int>($"SELECT COUNT(*)::int AS \"Value\" FROM cp6_wms_iqc_v1.reassessments WHERE task_id={id} AND state='APPROVED'").SingleAsync());
            await HoldReassessment(f, approved);
            f.Evidence.RequireFirstNew = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => HoldReassessment(f, approved));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_MissingAndZeroScopeHaveSameBytesAndNoNewRegistration()
        {
            await using var f = await InspectedPurchase();
            await CorrectLeaf(f, "40", "100");
            var id = f.Task.Id;
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var input = new IqcReassessmentInputV1(0, options.BasisDigest, options.Lines, "独立复核范围");
            var draft = await f.Author.DraftReassessmentAsync(Guid.NewGuid(), id, options.Etag, input, default);
            var controller = new QcInspectionController(null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            async Task<byte[]> Denied(Task<IActionResult> call)
            {
                var response = Assert.IsType<NotFoundObjectResult>(await call);
                Assert.Equal(404, response.StatusCode);
                Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
                return JsonSerializer.SerializeToUtf8Bytes(response.Value);
            }
            var missing = await Denied(controller.QueryReassessment(f.Author, Guid.NewGuid(), default));
            Assert.Equal(missing, await Denied(controller.ReadReassessment(f.Author, id, 0, default)));
            Assert.Equal(missing, await Denied(controller.QueryReassessment(f.Reviewer, draft.RequestKey, default)));
            var db = f.Purchase.H.Db;
            var scope = db.Sys_RoleDataScopes.Where(r => r.RoleId == 72 && r.ResourceKey == "wms-qc-inspection");
            Assert.Equal(1, await scope.ExecuteUpdateAsync(s => s.SetProperty(r => r.ScopeType, 4)));
            Assert.Equal(missing, await Denied(controller.QueryReassessment(f.Author, draft.RequestKey, default)));
            Assert.Equal(missing, await Denied(controller.QueryReassessment(f.Author, Guid.NewGuid(), default)));
            Assert.Equal(missing, await Denied(controller.ReadReassessment(f.Author, id, 1, default)));
            Assert.Equal(missing, await Denied(controller.ReassessmentOptions(f.Author, id, default)));
            controller.Request.Headers["Idempotency-Key"] = draft.RequestKey.ToString("D");
            controller.Request.Headers.IfMatch = options.Etag;
            var changed = JsonSerializer.SerializeToElement(input with { Reason = "改稿" }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.Equal(missing, await Denied(controller.CheckReassessment(f.Author, id, "DRAFT", changed, default)));
            controller.Request.Headers["Idempotency-Key"] = Guid.NewGuid().ToString("D");
            Assert.Equal(missing, await Denied(controller.CheckReassessment(f.Author, id, "DRAFT", changed, default)));
            Assert.Equal(1, await scope.ExecuteUpdateAsync(s => s.SetProperty(r => r.ScopeType, 5)));
            Assert.Equal(draft, await f.Author.QueryReassessmentAsync(draft.RequestKey, default));
            Assert.Equal(draft, (await new IqcReassessmentStoreV1(db, ScopeEnvironment).Read(id, null, default))!.Receipt);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_PreviousFailureCannotBeReusedAsOnlyPassAfterOrdinaryCorrection()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Id;
            var view = await f.Author.ReadAsync(id, default);
            var prior = view.Snapshot.SlotEntries.Single(e => e.Slot.MemberRange!.From == "90").Head!;
            Assert.Equal("FAIL", prior.Evaluation);
            await f.Author.MeasureAsync(Guid.NewGuid(), id, view.Etag, prior.Original with {
                ExpectedSlotRevision = 1, Previous = prior.Reference, MeasurementId = prior.Reference.Id,
                Value = "MATCH", Reason = "独立复核标签更正，未作失效裁决" }, default);
            view = await f.Reviewer.ReadAsync(id, default);
            var revised = view.Snapshot.SlotEntries.Single(s => s.Slot.Id == prior.SlotId).Head!;
            Assert.Equal("PASS", revised.Evaluation);
            await f.Reviewer.ReviewAsync(Guid.NewGuid(), id, view.Etag, new(prior.SlotId, revised.Reference, "VERIFIED", "复核修订读数"), default);
            view = await f.Author.ReadAsync(id, default);
            await f.Author.SubmitAsync(Guid.NewGuid(), id, view.Etag, new(view.Snapshot.Digest), default);
            var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(f, split:
                [new("0","91","ACCEPTED"), new("91","100","REJECTED")]));
            Assert.Equal("IQC_PARTITION_UNPROVEN", rejected.Message);
            await Decide(f, await Approve(f, await Freeze(f, split: [new("0","90","ACCEPTED"),new("90","100","REJECTED")])));
            await CorrectLeaf(f, "40", "100");
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var corrected = Assert.Single(options.Lines.Old, l => l.OldSlot == prior.SlotId);
            var original = options.Basis.Snapshot.SlotEntries.Single(s => s.Slot.Id == prior.SlotId);
            var priorReview = original.Reviews.Single(r => r.Measurement == prior.Reference);
            Assert.Equal("VERIFIED", priorReview.Disposition);
            Assert.Equal(new IqcPriorFailureV1(prior.Reference, priorReview.Id), Assert.Single(corrected.PriorFailures!));
            Assert.Equal((revised.Reference, original.CurrentReview!.Id, "PASS", "FAIL"),
                (corrected.Measurement, corrected.Review, corrected.Evaluation, corrected.ReuseEvaluation));

            // 不得借旧格式、缺证或篡改原件回到 71/9。核对和真实写入应在登记前拒绝。
            var input = new IqcReassessmentInputV1(options.Revision, options.BasisDigest, options.Lines, "逐件核对原检验依据");
            IqcReassessmentInputV1 Change(long revision, IqcOldSlotChoiceV1 line) => input with
            {
                ExpectedRevision = revision,
                Lines = options.Lines with { Old = options.Lines.Old.Select(l => l.OldSlot == prior.SlotId ? line : l).ToArray() }
            };
            var draft = await f.Author.DraftReassessmentAsync(Guid.NewGuid(), id, options.Etag, input, default);
            var valid = await f.Author.ValidateReassessmentAsync(Guid.NewGuid(), id, draft.Etag,
                input with { ExpectedRevision = draft.Revision }, default);
            var lost = corrected with { ReuseEvaluation = "PASS", PriorFailures = null };
            foreach (var bad in new EngineeringSourceRefV1?[] { null, prior.Reference with { Owner = "" },
                prior.Reference with { Owner = "OTHER" }, prior.Reference with { Id = Guid.Empty },
                prior.Reference with { Version = "" }, prior.Reference with { Digest = "" } })
                Assert.False(options.Lines.Matches(Change(valid.Revision, corrected with
                    { PriorFailures = [new(bad!, priorReview.Id)] }).Lines));
            var freezeKey = Guid.NewGuid();
            var wrong = Change(valid.Revision, lost);
            var check = await f.Author.CheckReassessmentAsync("FROZEN", freezeKey, id, valid.Etag, wrong, default);
            Assert.Equal(("REJECTED_BEFORE_REGISTRATION", "IQC_REASSESSMENT_INCOMPLETE"), (check.State, check.Reason));
            Assert.Equal(422, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.FreezeReassessmentAsync(freezeKey, id, valid.Etag, wrong, default))).Status);
            var frozen = await f.Author.FreezeReassessmentAsync(freezeKey, id, valid.Etag,
                input with { ExpectedRevision = valid.Revision }, default);
            var approvalKey = Guid.NewGuid();
            foreach (var altered in new[]
            {
                lost, lost with { ReuseEvaluation = null }, corrected with { ReuseEvaluation = "PASS" },
                corrected with { Evaluation = "FAIL" },
                corrected with { PriorFailures = [] }, corrected with { PriorFailures = null },
                corrected with { PriorFailures = [new(prior.Reference, Assert.IsType<Guid>(corrected.Review))] },
                corrected with { PriorFailures = [new(revised.Reference, priorReview.Id)] }
            })
                Assert.Equal("IQC_REASSESSMENT_INCOMPLETE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    f.Reviewer.ApproveReassessmentAsync(approvalKey, id, frozen.Etag, Change(frozen.Revision, altered), default))).Message);
            var receipt = await f.Reviewer.ApproveReassessmentAsync(approvalKey, id, frozen.Etag, Approval(options, frozen), default);
            var approved = await f.Author.ReadReassessmentAsync(id, receipt.Revision, default);
            await HoldReassessment(f, receipt);
            Assert.Equal(new[] { "FAIL", "PASS" }, original.History.Select(m => m.Evaluation));
            Assert.Empty(approved.Basis.Snapshot.Rulings);
            var reused = approved.Input.Lines.Old.Where(l => l.Action == "REUSE").ToArray();
            Assert.Equal(80, reused.Length);
            Assert.Equal(71, reused.Count(l => l.Evaluation == "PASS"));
            Assert.Equal(9, reused.Count(l => l.Evaluation == "FAIL"));
            Assert.DoesNotContain(reused, l => l.Measurement == prior.Reference);
            Assert.Equal(80, reused.Select(l => l.NewSlot).Distinct().Count());
            Assert.All(reused, l => Assert.Equal(l.NewSlot, Assert.Single(approved.Input.Lines.New, n => n.OldSlot == l.OldSlot).Slot));
            Assert.Equal(70, reused.Count(l => l.ReuseEvaluation == "PASS"));
            Assert.Equal(10, reused.Count(l => l.ReuseEvaluation == "FAIL"));
            Assert.Equal(IqcEvidenceV1.Digest(options.Lines), IqcEvidenceV1.Digest(approved.Input.Lines));
            var incomplete = original with { Reviews = [original.CurrentReview!] };
            var snapshot = options.Basis.Snapshot with
            {
                SlotEntries = options.Basis.Snapshot.SlotEntries.Select(e => e.Slot.Id == prior.SlotId ? incomplete : e).ToArray()
            };
            // 已签发说明当前头已经复核，不代表被更正的旧失败也曾复核。按实际状态列明，不能借当前复核或抹去失败。
            var unreviewed = IqcInspectionOwnerV1.ReassessmentLines(f.Task, options.Basis with { Snapshot = snapshot });
            var reusedFailure = Assert.Single(unreviewed.Old, l => l.OldSlot == prior.SlotId);
            Assert.Equal("FAIL", reusedFailure.ReuseEvaluation);
            Assert.Equal(new IqcPriorFailureV1(prior.Reference, null, "UNREVIEWED"), Assert.Single(reusedFailure.PriorFailures!));
            foreach (var invalid in new[] { original with { Reviews = [priorReview with { Id = Guid.Empty }, original.CurrentReview!] },
                original with { CurrentReview = null, Reviews = [priorReview] } })
                Assert.Throws<OrderPriceCorrectionException>(() => IqcInspectionOwnerV1.ReassessmentLines(f.Task,
                    options.Basis with { Snapshot = snapshot with { SlotEntries = snapshot.SlotEntries.Select(e =>
                        e.Slot.Id == prior.SlotId ? invalid : e).ToArray() } }));
            foreach (var bad in new[] { prior.Reference with { Owner = "OTHER" }, prior.Reference with { Id = Guid.Empty },
                prior.Reference with { Version = "2" }, prior.Reference with { Digest = revised.Reference.Digest } })
            {
                var tampered = incomplete with { History = [prior with { Reference = bad }, revised] };
                Assert.Throws<OrderPriceCorrectionException>(() => IqcInspectionOwnerV1.ReassessmentLines(f.Task,
                    options.Basis with { Snapshot = snapshot with { SlotEntries = snapshot.SlotEntries.Select(e =>
                        e.Slot.Id == prior.SlotId ? tampered : e).ToArray() } }));
            }
        }

        // 从隔离库的真实任务取连续两槽，用观察内核逐格生成测量、复核和裁决。
        // 第 1 件恒合格，第 2 件分别保留或作废。矩阵只调用规则，不写回合成的任务。
        [CurrentPermissionPostgresFact]
        public async Task Wp0913_HistoryMatrix_matches_original_partition_and_rejects_unrepresentable_retests()
        {
            await using var f = await InspectedPurchase();
            await CorrectLeaf(f, "40", "100");
            var basis = (await f.Author.ReassessmentOptionsAsync(f.Task.Id, default)).Basis;
            var first = basis.Snapshot.SlotEntries.Single(e => e.Slot.MemberRange!.From == "0");
            var second = basis.Snapshot.SlotEntries.Single(e => e.Slot.MemberRange!.From == "1");
            var task = f.Task with
            {
                BaseSlots = [first.Slot, second.Slot],
                Context = f.Task.Context with { CanonicalRanges = [new("0", "2")] }
            };
            var h = f.Purchase.H;
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var reviewer = f.Professional.First;
            var source = f.Professional.Document.Reference;
            var authorCut = new IqcProfessionalCutV1(h.Tenant, ScopeEnvironment, h.User, tx, source.Digest,
                source, null, null, true, null, null);
            var reviewCut = authorCut with { Actor = reviewer, ContentAuthor = h.User, ContentApprover = reviewer };
            var secondId = second.Slot.Id;
            foreach (var (history, expected) in new[]
            {
                ("P", "PASS"), ("PP", "PASS"), ("PF", "FAIL"), ("F", "FAIL"), ("FP", "FAIL"),
                ("FF", "FAIL"), ("PFP", "FAIL"), ("FFP", "FAIL")
            })
            {
                var state = new IqcObservationStateV1(task, [new(Sample: first.Sample), new(Measurement: first.Head),
                    new(Review: first.CurrentReview), new(Sample: second.Sample)]);
                foreach (var result in history) Observe(secondId, result);
                Check(state.Snapshot(), expected);
                var activation = state.CreateEpisode(new(secondId, state.Snapshot().Digest, source),
                    state.Slot(secondId), reviewer, reviewCut);
                var beforeRetest = state.Append(activation);
                var episode = activation.Episode!;
                foreach (var accepted in new[] { true, false })
                {
                    state = beforeRetest;
                    foreach (var id in episode.SlotIds) Observe(id, accepted ? 'P' : 'F');
                    Check(state.Snapshot(), null);
                    var ruling = state.RuleEpisode(new(episode.Id, state.Snapshot().Digest, source, null),
                        episode, reviewer, reviewCut);
                    Assert.Equal(accepted ? "ACCEPTABLE" : "UNACCEPTABLE", ruling.Ruling!.Outcome);
                    Check(state.Append(ruling).Snapshot(), accepted ? "PASS" : "FAIL");
                }

                void Observe(Guid id, char result)
                {
                    var slot = state.Slot(id);
                    var input = second.Head!.Original with
                    {
                        SlotId = id, Value = result == 'P' ? "MATCH" : "MISMATCH",
                        ExpectedSlotRevision = slot.HeadRevision, MeasurementId = slot.Head?.Reference.Id,
                        Previous = slot.Head?.Reference, Reason = "判定表测量"
                    };
                    state = state.Append(state.Measure(slot, input, h.User, authorCut));
                    slot = state.Slot(id);
                    state = state.Append(state.Review(slot, new(id, slot.Head!.Reference, "VERIFIED", "判定表复核"),
                        reviewer, reviewCut));
                }
            }

            void Check(IqcObservationSnapshotV1 snapshot, string? result)
            {
                Assert.Equal(result switch { null => "INCONCLUSIVE", "PASS" => "REVIEWED", _ => "FAIL" }, snapshot.State);
                IqcSegmentV1[] Resolve(string quality) => IqcPartitionV1.Resolve(new(0, snapshot.Digest, "FULL_SNAPSHOT",
                    [new("0", "1", "ACCEPTED"), new("1", "2", quality)], [], "判定表核对", null), new([]), task, snapshot);
                if (result != null) Assert.Equal(2, Resolve(result == "PASS" ? "ACCEPTED" : "REJECTED").Length);
                Assert.Throws<OrderPriceCorrectionException>(() => Resolve(result == "PASS" ? "REJECTED" : "ACCEPTED"));
                foreach (var retain in new[] { true, false })
                {
                    var end = retain ? "2" : "1";
                    var selection = basis with
                    {
                        Snapshot = snapshot, Context = basis.Context with { CanonicalRanges = [new("0", end)] },
                        Slots = basis.Slots.Where(s => s.MemberRange!.From == "0" || retain && s.MemberRange!.From == "1").ToArray()
                    };
                    if (snapshot.Episodes.Length != 0 && retain)
                    {
                        Assert.Equal(result == null ? "IQC_RETEST_INCOMPLETE" : "IQC_RETEST_REUSE_UNSUPPORTED",
                            Assert.Throws<OrderPriceCorrectionException>(() =>
                            IqcInspectionOwnerV1.ReassessmentLines(task, selection)).Message);
                        continue;
                    }
                    // 未裁决不能作为已签发前驱。用未签发周期核对整件作废后的排除，无需补裁决。
                    if (result == null)
                    {
                        var interrupted = task with { Cycle = new(2, Guid.NewGuid(), null!, source, source,
                            basis.HeadDigest, basis.Range, basis.PreviousDecision, [], default, default) };
                        var removed = IqcInspectionOwnerV1.ReassessmentLines(interrupted, selection with
                        {
                            IssuedTask = new(interrupted.Cycle!.Root, 1, 1, 1, Guid.NewGuid(), snapshot.Digest)
                        });
                        Assert.Equal("VOID", Assert.Single(removed.ExcludedRetests!).Reason);
                        Assert.Equal(3, removed.Old.Count(l => l is { Reason: "VOID", Action: "EXCLUDE" }));
                        continue;
                    }
                    var lines = IqcInspectionOwnerV1.ReassessmentLines(task, selection);
                    if (snapshot.Episodes.Length > 0)
                    {
                        Assert.Equal(4, lines.Old.Length);
                        Assert.Single(lines.New);
                        Assert.Equal(3, lines.Old.Count(l => l is { Action: "EXCLUDE", Reason: "VOID", NewSlot: null }));
                    }
                    var line = Assert.Single(lines.Old, l => l.OldSlot == secondId);
                    Assert.Equal(retain ? ("REUSE", result) : ("EXCLUDE", null), (line.Action, line.ReuseEvaluation));
                    var entry = snapshot.SlotEntries.Single(s => s.Slot.Id == secondId);
                    Assert.Equal((entry.Head!.Reference, entry.CurrentReview!.Id, entry.Head.Evaluation),
                        (line.Measurement, line.Review, line.Evaluation));
                    if (!retain)
                    {
                        Assert.Equal("VOID", line.Reason);
                        Assert.Null(line.NewSlot);
                        continue;
                    }
                    var failures = entry.History.SkipLast(1).Where(m => m.Evaluation == "FAIL").ToArray();
                    Assert.Equal(failures.Select(m => new IqcPriorFailureV1(m.Reference,
                        entry.Reviews.Single(r => r.Measurement == m.Reference).Id)), line.PriorFailures ?? []);
                    if (result == "FAIL")
                        Assert.Equal("IQC_FAILED_OBSERVATION_REQUIRED", Assert.Throws<OrderPriceCorrectionException>(() =>
                            IqcInspectionOwnerV1.ReassessmentLines(task, selection with { RequireNew = [line.NewSlot!.Value] })).Message);
                }
            }
        }

        private static async Task CorrectReassessmentReading(DecisionFixture f, string start, string value, string disposition = "VERIFIED")
        {
            var view = await f.Author.ReadAsync(f.Task.Id, default);
            var entry = view.Snapshot.SlotEntries.Single(e => e.Slot.MemberRange!.From == start);
            var head = entry.Head!;
            await f.Author.MeasureAsync(Guid.NewGuid(), f.Task.Id, view.Etag, head.Original with {
                ExpectedSlotRevision = entry.HeadRevision, Previous = head.Reference, MeasurementId = head.Reference.Id,
                Value = value, Reason = "核对仪器原始记录后更正录入" }, default);
            view = await f.Reviewer.ReadAsync(f.Task.Id, default);
            var changed = view.Snapshot.SlotEntries.Single(e => e.Slot.Id == entry.Slot.Id).Head!;
            await f.Reviewer.ReviewAsync(Guid.NewGuid(), f.Task.Id, view.Etag,
                new(head.SlotId, changed.Reference, disposition, "核对实测单据和修订版本"), default);
        }

        private static async Task IssueReassessmentPredecessor(DecisionFixture f, string boundary = "90")
        {
            var view = await f.Author.ReadAsync(f.Task.Id, default);
            await f.Author.SubmitAsync(Guid.NewGuid(), f.Task.Id, view.Etag, new(view.Snapshot.Digest), default);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0",boundary,"ACCEPTED"),new(boundary,"100","REJECTED")])));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_TwoFailedRevisionsThenPass_onePiece_twoExactReviews()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Id;
            await CorrectReassessmentReading(f, "90", "MISMATCH");
            await CorrectReassessmentReading(f, "90", "MATCH");
            await IssueReassessmentPredecessor(f);
            await CorrectLeaf(f, "40", "100");
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var entry = options.Basis.Snapshot.SlotEntries.Single(e => e.Slot.MemberRange!.From == "90");
            var line = options.Lines.Old.Single(l => l.OldSlot == entry.Slot.Id);
            Assert.Equal(new[] { "FAIL", "FAIL", "PASS" }, entry.History.Select(m => m.Evaluation));
            var refs = entry.History.Take(2).Select(m => new IqcPriorFailureV1(m.Reference,
                entry.Reviews.Last(r => r.Measurement == m.Reference).Id)).ToArray();
            Assert.NotEqual(refs[0].Review, refs[1].Review);
            Assert.Equal(refs, line.PriorFailures);
            Assert.Equal(("PASS","FAIL"), (line.Evaluation,line.ReuseEvaluation));
            var input = new IqcReassessmentInputV1(0, options.BasisDigest, options.Lines with {
                Old = options.Lines.Old.Select(l => l.OldSlot == line.OldSlot ? l with { PriorFailures = [refs[1]] } : l).ToArray()
            }, "遗漏最初复核");
            Assert.Equal("IQC_REASSESSMENT_INCOMPLETE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.DraftReassessmentAsync(Guid.NewGuid(), id, options.Etag, input, default))).Message);
            var frozen = await FreezeList(f, options);
            var receipt = await f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), id, frozen.Etag, Approval(options, frozen), default);
            var final = await f.Author.ReadReassessmentAsync(id, receipt.Revision, default);
            Assert.Equal(10, final.Input.Lines.Old.Count(l => l.ReuseEvaluation == "FAIL"));
            Assert.Equal(refs, final.Input.Lines.Old.Single(l => l.OldSlot == line.OldSlot).PriorFailures);
            await HoldReassessment(f, receipt);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_CorrectedFailedUnitItselfVoided_keepsHistory_outOfDenominator()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Id;
            await CorrectReassessmentReading(f, "90", "MATCH");
            await IssueReassessmentPredecessor(f);
            await ApplyLeafVoid(f, 1, [new("0","90"),new("91","100")], [new("90","91")]);
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var frozen = await FreezeList(f, options);
            var approved = await f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), id, frozen.Etag, Approval(options, frozen), default);
            await HoldReassessment(f, approved);
            var version = await f.Author.ReadReassessmentAsync(id, approved.Revision, default);
            var entry = version.Basis.Snapshot.SlotEntries.Single(e => e.Slot.MemberRange!.From == "90");
            var line = Assert.Single(version.Input.Lines.Old, l => l.Action == "EXCLUDE");
            Assert.Equal((entry.Slot.Id, "VOID", "PASS"), (line.OldSlot, line.Reason, line.Evaluation));
            Assert.Null(line.NewSlot);
            Assert.Null(line.ReuseEvaluation);
            Assert.Equal(new[] { "FAIL","PASS" }, entry.History.Select(m => m.Evaluation));
            Assert.Equal(99, version.Input.Lines.New.Length);
            Assert.Equal(90, version.Input.Lines.Old.Count(l => l.ReuseEvaluation == "PASS"));
            Assert.Equal(9, version.Input.Lines.Old.Count(l => l.ReuseEvaluation == "FAIL"));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_RetestRulingThenVoid_realOptionsAndExcludedEpisode()
        {
            await using var f = await SubmitMeasuredLeaf(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90);
            var id = f.Task.Id;
            var source = f.Professional.Document.Reference;
            var view = await f.Author.ReadAsync(id, default);
            var first = view.Snapshot.SlotEntries.Single(e => e.Slot.MemberRange!.From == "90").Head!;
            await f.Reviewer.ActivateEpisodeAsync(Guid.NewGuid(), id, view.Etag, new(first.SlotId, view.Snapshot.Digest, source), default);
            view = await f.Author.ReadAsync(id, default);
            var episode = Assert.Single(view.Snapshot.Episodes);
            var slots = view.Snapshot.SlotEntries.Where(e => e.Slot.EpisodeId == episode.Id).ToArray();
            Assert.Equal(2, slots.Length);
            await f.Author.MeasureBatchAsync(Guid.NewGuid(), id, view.Etag, new(slots.Select(e => first.Original with
            {
                SlotId = e.Slot.Id, SampleId = e.Sample!.Id, Value = "MATCH"
            }).ToArray()), default);
            foreach (var slot in slots)
            {
                view = await f.Reviewer.ReadAsync(id, default);
                var measurement = view.Snapshot.SlotEntries.Single(e => e.Slot.Id == slot.Slot.Id).Head!;
                await f.Reviewer.ReviewAsync(Guid.NewGuid(), id, view.Etag, new(slot.Slot.Id, measurement.Reference,
                    "VERIFIED", "复测记录核对"), default);
            }
            view = await f.Reviewer.ReadAsync(id, default);
            await f.Reviewer.RuleEpisodeAsync(Guid.NewGuid(), id, view.Etag, new(episode.Id, view.Snapshot.Digest, source, null), default);
            view = await f.Author.ReadAsync(id, default);
            Assert.Equal("ACCEPTABLE", Assert.Single(view.Snapshot.Rulings).Outcome);
            Assert.Equal(102, view.Snapshot.TotalSlots);
            await IssueReassessmentPredecessor(f, "91");
            await CorrectLeaf(f, "40", "100");
            await Rejected();
            await ApplyLeafVoid(f, 2, [new("0","20"),new("40","90"),new("91","100")], [new("20","40"),new("90","91")]);
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            Assert.Equal(102, options.Lines.Old.Length);
            Assert.Equal(23, options.Lines.Old.Count(l => l.Action == "EXCLUDE" && l.Reason == "VOID"));
            Assert.Equal(79, options.Lines.New.Length);
            Assert.Equal(79, options.Lines.Old.Count(l => l.Action == "REUSE"));
            Assert.All(options.Lines.New, line => Assert.Equal(line.Slot,
                Assert.Single(options.Lines.Old, old => old.OldSlot == line.OldSlot && old.Action == "REUSE").NewSlot));
            Assert.Equal(70, options.Lines.Old.Count(l => l.ReuseEvaluation == "PASS"));
            Assert.Equal(9, options.Lines.Old.Count(l => l.ReuseEvaluation == "FAIL"));
            var snapshot = options.Basis.Snapshot;
            Assert.Equal(view.Snapshot.Digest, snapshot.Digest);
            foreach (var slot in episode.SlotIds.Append(first.SlotId))
            {
                var original = snapshot.SlotEntries.Single(e => e.Slot.Id == slot);
                var line = Assert.Single(options.Lines.Old, l => l.OldSlot == slot);
                Assert.Equal(("EXCLUDE", "VOID", original.Sample!.Id, original.Head!.Reference, original.CurrentReview!.Id),
                    (line.Action, line.Reason, line.Sample, line.Measurement, line.Review));
                Assert.Null(line.NewSlot);
                Assert.Null(line.ReuseEvaluation);
            }
            // 真实复测槽与基础槽共用原坐标。在规则入口分别注入半件残留、一个复测槽错落到有效件和不完整归属。
            void Refuse(IqcObservationSnapshotV1 altered)
            {
                Assert.Equal("IQC_RETEST_INCOMPLETE", Assert.Throws<OrderPriceCorrectionException>(() =>
                    IqcInspectionOwnerV1.ReassessmentLines(f.Task, options.Basis with { Snapshot = altered })).Message);
            }
            var partial = options.Basis.Context with { CanonicalRanges = [new("0","20"), new("40","90.5"), new("91","100")] };
            Assert.Equal("IQC_RETEST_REUSE_UNSUPPORTED", Assert.Throws<OrderPriceCorrectionException>(() =>
                IqcInspectionOwnerV1.ReassessmentLines(f.Task, options.Basis with { Context = partial })).Message);
            Refuse(snapshot with { SlotEntries = snapshot.SlotEntries.Select(e => e.Slot.Id == episode.SlotIds[0]
                ? e with { Slot = e.Slot with { MemberRange = new("91", "92") } } : e).ToArray() });
            Refuse(snapshot with { Episodes = [episode with { SlotIds = [episode.SlotIds[0], episode.SlotIds[0]] }] });
            Refuse(snapshot with { Episodes = [episode with { BaseSlotId = Guid.NewGuid() }] });
            Refuse(snapshot with { SlotEntries = snapshot.SlotEntries.Where(e => e.Slot.Id != episode.SlotIds[1]).ToArray() });
            Refuse(snapshot with { Episodes = [] });
            foreach (var absent in new[] { snapshot with { Rulings = [] },
                snapshot with { Rulings = [snapshot.Rulings[0] with { Reviews = [] }] } })
            {
                var removed = IqcInspectionOwnerV1.ReassessmentLines(f.Task, options.Basis with { Snapshot = absent });
                Assert.All(removed.Old.Where(l => episode.SlotIds.Contains(l.OldSlot)), line => Assert.Equal("VOID", line.Reason));
            }
            Refuse(snapshot with { Rulings = [..snapshot.Rulings, snapshot.Rulings[0] with { EpisodeId = Guid.NewGuid() }] });
            var frozen = await FreezeList(f, options);
            var receipt = await f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), id, frozen.Etag, Approval(options, frozen), default);
            var approved = await f.Author.ReadReassessmentAsync(id, 4, default);
            Assert.Equal(receipt, approved.Receipt);
            Assert.Equal(IqcEvidenceV1.Encode(snapshot), IqcEvidenceV1.Encode(approved.Basis.Snapshot));
            Assert.True(options.Lines.Matches(approved.Input.Lines));
            await HoldReassessment(f, receipt);

            async Task Rejected()
            {
                var controller = new QcInspectionController(null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
                var result = Assert.IsType<ObjectResult>(await controller.ReassessmentOptions(f.Author, id, default));
                Assert.Equal(422, result.StatusCode);
                var body = JsonSerializer.SerializeToElement(result.Value);
                Assert.Equal("IQC_RETEST_REUSE_UNSUPPORTED", body.GetProperty("code").GetString());
                Assert.Equal(slots[0].Slot.MemberId, body.GetProperty("memberId").GetString());
                Assert.Contains("有效", body.GetProperty("message").GetString());
                Assert.Contains("质量负责人", body.GetProperty("message").GetString());
                Assert.DoesNotContain("原检验任务", body.GetProperty("message").GetString());
                var absent = Assert.IsType<NotFoundObjectResult>(await controller.ReassessmentOptions(f.Author, Guid.NewGuid(), default));
                f.Evidence.HideDisposition = true;
                var hidden = Assert.IsType<NotFoundObjectResult>(await controller.ReassessmentOptions(f.Author, id, default));
                f.Evidence.HideDisposition = false;
                Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(absent.Value), JsonSerializer.SerializeToUtf8Bytes(hidden.Value));
                Assert.Equal("REOPEN", (await f.Author.DispositionAsync(id, default)).State);
                Assert.Null(await new IqcReassessmentStoreV1(f.Purchase.H.Db, ScopeEnvironment).Read(id, null, default));
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_LegacyEightFieldApproval_historyOnly_immutableBytes()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Id;
            var h = f.Purchase.H;
            await CorrectReassessmentReading(f, "90", "MATCH");
            await IssueReassessmentPredecessor(f);
            await CorrectLeaf(f, "40", "100");
            var options = await f.Author.ReassessmentOptionsAsync(id, default);
            var store = new IqcReassessmentStoreV1(h.Db, ScopeEnvironment);
            var lines = options.Lines with { Old = options.Lines.Old.Select(l => l with {
                ReuseEvaluation = null, PriorFailures = null }).ToArray() };
            var wire = new { Old = lines.Old.Select(l => new {
                l.OldSlot, l.Sample, l.Measurement, l.Review, l.Evaluation, l.Action, l.NewSlot, l.Reason }).ToArray(), lines.New };
            Assert.Equal(IqcEvidenceV1.Encode(wire), IqcEvidenceV1.Encode(lines));
            var author = h.User;
            var source = f.Professional.Document.Reference;
            var tag = options.Etag;
            long revision = 0;
            var originals = new List<byte[]>();
            IqcReassessmentReceiptV1 receipt = null!;
            // 按上轮八字段合同构造四份已提交原件和原键日志，保留真实的已签发前驱和当前范围。
            foreach (var state in new[] { "DRAFT", "VALIDATED", "FROZEN", "APPROVED" })
            {
                var actor = state == "APPROVED" ? f.Professional.First : author;
                var input = new IqcReassessmentInputV1(revision, options.BasisDigest, lines, "旧版原件读取核验");
                var oldInput = new { input.ExpectedRevision, input.BasisDigest, Lines = wire, input.Reason };
                var digest = IqcEvidenceV1.Digest(new { author, input.BasisDigest, Lines = wire, input.Reason });
                revision++;
                receipt = new(Guid.NewGuid(), id, revision, state, digest, IqcReassessmentStoreV1.Tag(id, revision, digest));
                var body = IqcEvidenceV1.Encode(new { state, task = id, tag, input = oldInput });
                var version = new IqcReassessmentVersionV1(receipt, input, options.Basis, author,
                    state == "APPROVED" ? actor : null, source, IqcEvidenceV1.Digest(oldInput), "1", tag);
                var original = IqcEvidenceV1.Encode(new { version.Receipt, Input = oldInput, version.Basis,
                    version.Author, version.Approver, version.Authority, version.AuthorityDigest,
                    version.PermissionVersion, version.PreviousTag });
                Assert.Equal(original, IqcEvidenceV1.Encode(version));
                originals.Add(original);
                await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                await store.Append(version, actor, body, default);
                await tx.CommitAsync();
                tag = receipt.Etag;
            }
            Task<byte[][]> Bytes() => h.Db.Database.SqlQuery<byte[]>($"""
                SELECT body AS "Value" FROM cp6_wms_iqc_v1.reassessments WHERE task_id={id} ORDER BY revision
                """).ToArrayAsync();
            var before = await Bytes();
            Assert.Equal(4, before.Length);
            for (var n=0; n<4; n++)
            {
                Assert.Equal(originals[n], before[n]);
                var found = await f.Author.ReadReassessmentAsync(id, n+1, default);
                Assert.Equal(before[n], IqcEvidenceV1.Encode(found));
                Assert.All(found.Input.Lines.Old, l => { Assert.Null(l.PriorFailures); Assert.Null(l.ReuseEvaluation); });
                Assert.Equal(found.Receipt, await (n == 3 ? f.Reviewer : f.Author).QueryReassessmentAsync(found.Receipt.RequestKey, default));
            }
            var live = await f.Author.ReassessmentOptionsAsync(id, default);
            Assert.Equal((receipt.Revision, receipt.Etag, options.BasisDigest), (live.Revision, live.Etag, live.BasisDigest));
            Assert.False(live.Lines.Matches(lines));
            Assert.Equal("IQC_REASSESSMENT_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                HoldReassessment(f, receipt))).Message);
            var after = await Bytes();
            Assert.Equal(4, after.Length);
            for (var n=0; n<4; n++) Assert.Equal(before[n], after[n]);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0913_RolesBeforeEntry_realReadWriteAndCommit()
        {
            var database = await server.CreateIsolatedDatabaseAsync("20261223140000_ReportAnalyticsActionsV1");
            var sql = new IqcDiscoverySql();
            await using var f = await SubmitMeasuredLeaf(database, "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90, sql);
            await Decide(f, await Approve(f, await Freeze(f, split: [new("0","90","ACCEPTED"),new("90","100","REJECTED")])));
            await CorrectLeaf(f, "40", "100");
            var db = f.Purchase.H.Db;
            var id = f.Task.Id;
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var read = "iqcr_read_" + suffix;
            var write = "iqcr_write_" + suffix;
            var member = "iqcr_member_" + suffix;
            var reader = "iqcr_read_member_" + suffix;
            await db.Database.OpenConnectionAsync();
            var conn = (NpgsqlConnection)db.Database.GetDbConnection();
            async Task Sql(string text)
            {
                await using var cmd = new NpgsqlCommand(text, conn);
                await cmd.ExecuteNonQueryAsync();
            }
            await Sql($"""
                CREATE ROLE {read} NOLOGIN NOSUPERUSER NOBYPASSRLS;
                CREATE ROLE {write} NOLOGIN NOSUPERUSER NOBYPASSRLS;
                CREATE ROLE {member} NOLOGIN NOSUPERUSER NOBYPASSRLS INHERIT;
                GRANT {write} TO {member};
                CREATE ROLE {reader} NOLOGIN NOSUPERUSER NOBYPASSRLS INHERIT;
                GRANT {read} TO {reader};
                GRANT USAGE ON SCHEMA cp6_wms_iqc_v1 TO {read},{write};
                GRANT SELECT ON ALL TABLES IN SCHEMA cp6_wms_iqc_v1 TO {read},{write};
                GRANT INSERT ON cp6_wms_iqc_v1.tasks,cp6_wms_iqc_v1.observation_events,cp6_wms_iqc_v1.dispositions TO {write};
                """);
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            // 仅补齐既有跨模块入口依赖。重评表完全依赖候选迁移赋权，不在此授权。
            await Sql($"""
                DO $setup$
                DECLARE s text;
                BEGIN
                  FOR s IN SELECT nspname FROM pg_namespace
                      WHERE (nspname LIKE 'cp6_%' OR nspname='public') AND nspname<>'cp6_wms_iqc_v1'
                  LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA %I TO {read},{write}',s);
                    EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {read},{write}',s);
                    EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {read},{write}',s);
                  END LOOP;
                END $setup$;
                REVOKE EXECUTE ON FUNCTION cp6_inbound_receipt_v1.hold_request(uuid,uuid),
                    cp6_inbound_receipt_v1.hold_source(uuid,text),cp6_pur_gr_v1.hold_arrival(uuid,uuid),
                    cp6_pur_gr_v1.hold_receipt(uuid,uuid) FROM {read};
                GRANT UPDATE ON cp6_platform_admin_guard_v1.root,cp6_scope_authorization_v1.fences TO {read},{write};
                GRANT UPDATE ON public."T_Stock" TO {write};
                GRANT INSERT ON {string.Join(",",StockProfileRegistryV1.PostingTables)} TO {write};
                GRANT INSERT ON cp6_main_owner_v1.operations,cp6_inbound_receipt_v1.source_roots TO {write};
                """);
            async Task AssertRole(string expected, bool writing)
            {
                Assert.Equal(expected, await db.Database.SqlQueryRaw<string>("SELECT current_user::text AS \"Value\"").SingleAsync());
                Assert.True(await db.Database.SqlQueryRaw<bool>("""
                    SELECT NOT rolsuper AND NOT rolbypassrls AND NOT rolcreaterole AND
                        has_table_privilege('cp6_wms_iqc_v1.reassessments','SELECT') AND
                        NOT has_table_privilege('cp6_wms_iqc_v1.reassessments','UPDATE,DELETE,TRUNCATE')
                        AS "Value" FROM pg_roles WHERE rolname=current_user
                    """).SingleAsync());
                Assert.Equal(writing, await db.Database.SqlQueryRaw<bool>("""
                    SELECT has_table_privilege('cp6_wms_iqc_v1.reassessments','INSERT') AS "Value"
                    """).SingleAsync());
                if (!writing)
                    Assert.True(await db.Database.SqlQueryRaw<bool>("""
                        SELECT NOT EXISTS (
                            SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                            WHERE c.relkind IN ('r','p') AND (n.nspname LIKE 'cp6_%' OR n.nspname='public')
                              AND c.oid NOT IN ('cp6_platform_admin_guard_v1.root'::regclass,'cp6_scope_authorization_v1.fences'::regclass)
                              AND has_table_privilege(c.oid,'INSERT,UPDATE,DELETE,TRUNCATE'))
                          AND NOT has_function_privilege('cp6_inbound_receipt_v1.hold_source(uuid,text)','EXECUTE')
                          AND NOT has_function_privilege('cp6_inbound_receipt_v1.hold_request(uuid,uuid)','EXECUTE') AS "Value"
                        """).SingleAsync());
            }
            async Task Hidden(Func<Task> attempt)
            {
                var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(attempt);
                Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (error.Status, error.Message));
            }
            try
            {
                await Sql($"SET ROLE {reader}");
                await AssertRole(reader, false);
                sql.Active = true;
                var options = await f.Author.ReassessmentOptionsAsync(id, default);
                sql.Active = false;
                Assert.Contains(sql.Commands, s => s.Contains("cp6_inbound_receipt_v1.source_roots"));
                Assert.DoesNotContain(sql.Commands, s => s.Contains("cp6_inbound_receipt_v1.hold_") ||
                    s.Contains("cp6_pur_gr_v1.hold_") || s.Contains("LOCK TABLE public.\"T_Stock\"") || s.Contains("INSERT INTO"));
                var draft = new IqcReassessmentInputV1(0, options.BasisDigest, options.Lines, "逐件核对原检验依据");
                await Hidden(() => f.Author.DraftReassessmentAsync(Guid.NewGuid(), id, options.Etag, draft, default));
                await Hidden(() => f.Author.CheckReassessmentAsync("DRAFT", Guid.NewGuid(), id, options.Etag, draft, default));
                await AssertRole(reader, false);
                await Sql($"RESET ROLE; SET ROLE {member}");
                await AssertRole(member, true);
                var writable = await f.Author.ReassessmentOptionsAsync(id, default);
                Assert.Equal(options.BasisDigest, writable.BasisDigest);
                var saved = await f.Author.DraftReassessmentAsync(Guid.NewGuid(), id, writable.Etag, draft, default);
                var validate = Approval(options, saved);
                await Sql($"RESET ROLE; SET ROLE {reader}");
                await Hidden(() => f.Author.ValidateReassessmentAsync(Guid.NewGuid(), id, saved.Etag, validate, default));
                await Sql($"RESET ROLE; SET ROLE {member}");
                var validated = await f.Author.ValidateReassessmentAsync(Guid.NewGuid(), id, saved.Etag, validate, default);
                var freeze = Approval(options, validated);
                await Sql($"RESET ROLE; SET ROLE {reader}");
                await Hidden(() => f.Author.FreezeReassessmentAsync(Guid.NewGuid(), id, validated.Etag, freeze, default));
                await Sql($"RESET ROLE; SET ROLE {member}");
                var frozen = await f.Author.FreezeReassessmentAsync(Guid.NewGuid(), id, validated.Etag, freeze, default);
                var approve = Approval(options, frozen);
                await Sql($"RESET ROLE; SET ROLE {reader}");
                await Hidden(() => f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), id, frozen.Etag, approve, default));
                await Sql($"RESET ROLE; SET ROLE {member}");
                var approved = await f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), id, frozen.Etag, approve, default);
                Assert.Equal(4L, approved.Revision);
                await HoldReassessment(f, approved);
                Assert.Equal(approved, (await f.Author.ReadReassessmentAsync(id, 4, default)).Receipt);
                Assert.Equal(approved, await f.Reviewer.QueryReassessmentAsync(approved.RequestKey, default));
                await AssertRole(member, true);
                await Sql($"RESET ROLE; SET ROLE {reader}");
                Assert.Equal(approved, (await f.Author.ReadReassessmentAsync(id, 4, default)).Receipt);
                Assert.Equal(approved, await f.Reviewer.QueryReassessmentAsync(approved.RequestKey, default));
                Assert.Equal(4, (await f.Author.ReassessmentOptionsAsync(id, default)).Revision);
                await Hidden(() => HoldReassessment(f, approved));
                await AssertRole(reader, false);

                // 隔离库用空表替代来源根，不删除原件。查询不得补登记或改变重评和操作原件。
                await Sql($"""
                    RESET ROLE;
                    ALTER TABLE cp6_inbound_receipt_v1.source_roots RENAME TO saved_source_roots;
                    CREATE TABLE cp6_inbound_receipt_v1.source_roots (LIKE cp6_inbound_receipt_v1.saved_source_roots INCLUDING ALL);
                    GRANT SELECT ON cp6_inbound_receipt_v1.source_roots TO {read};
                    SET ROLE {reader};
                    """);
                Task<string> Counts() => db.Database.SqlQueryRaw<string>("""
                    SELECT concat_ws('/', (SELECT count(*) FROM cp6_inbound_receipt_v1.source_roots),
                        (SELECT count(*) FROM cp6_wms_iqc_v1.reassessments),
                        (SELECT count(*) FROM cp6_main_owner_v1.operations)) AS "Value"
                    """).SingleAsync();
                var before = await Counts();
                Assert.StartsWith("0/4/", before);
                sql.Active = true;
                await Hidden(() => f.Author.ReassessmentOptionsAsync(id, default));
                sql.Active = false;
                Assert.DoesNotContain(sql.Commands, s => s.Contains("INSERT INTO"));
                Assert.Equal(before, await Counts());
                await Sql($"RESET ROLE; REVOKE {write} FROM {member}; REVOKE {read} FROM {reader}");
                foreach (var revoked in new[] { member, reader })
                {
                    Assert.False(await db.Database.SqlQuery<bool>($"""
                        SELECT has_table_privilege({revoked},'cp6_wms_iqc_v1.reassessments','SELECT,INSERT') AS "Value"
                        """).SingleAsync());
                    await Sql($"SET ROLE {revoked}");
                    await Hidden(() => f.Author.ReassessmentOptionsAsync(id, default));
                    await Hidden(() => f.Author.ReadReassessmentAsync(id, 4, default));
                    await Hidden(() => f.Reviewer.QueryReassessmentAsync(approved.RequestKey, default));
                    await Hidden(() => f.Author.DraftReassessmentAsync(Guid.NewGuid(), id, options.Etag, draft, default));
                    await Sql("RESET ROLE");
                }
            }
            finally { await Sql("RESET ROLE"); }
        }
    }
}
