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
                    db.Database.CurrentTransaction!, request.InputDigest, rule, RequireFirstNew ? [request.Selection[0].Id] : []));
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
            await using var f = await SubmitMeasuredLeaf(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90, reject, locks);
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
                    await first.HoldTask(f.Task.Part, default);
                    Assert.Equal(approved, (await Hold()).Receipt);
                    Assert.Equal(count + 1, locks.Roots[root]);
                    await tx.RollbackToSavepointAsync("prior");
                    caller = await Read(h, f.Authority);
                    Assert.Equal(approved, (await Hold()).Receipt);
                    await first.HoldTask(f.Task.Part, default);
                    Assert.Equal(count + 2, locks.Roots[root]);
                    await f.Authority.ValidateFinalAuthorityAsync(caller, h.User, default);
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
            Assert.Equal(70, options.Lines.Old.Count(l => l.Action == "REUSE" && l.Evaluation == "PASS"));
            Assert.Equal(10, options.Lines.Old.Count(l => l.Action == "REUSE" && l.Evaluation == "FAIL"));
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
            var pending = Assert.Single(options.Lines.New.Where(n => n.Action == "NEW_MEASUREMENT"));
            Assert.Null(pending.OldSlot);
            var frozen = await FreezeList(d, options);
            var approved = await d.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), d.Task.Id, frozen.Etag,
                Approval(options, frozen), default);
            Assert.Equal("APPROVED", approved.State);
            Assert.Equal(before, await Unaffected());
        }
    }
}
