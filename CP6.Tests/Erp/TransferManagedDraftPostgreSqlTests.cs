using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.Transfer;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1010_B2A_legacy_closed_contract_replay()
    {
        await using var h = await Seed();
        await ManagedSetup(h);
        var settings = await DocumentHostSettings(new());
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        settings["TransferEnvironment__Mode"] = "SIMULATION";
        settings["TransferEnvironment__SandboxScopeId"] = TransferSandbox.ToString();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, settings);
        var cookies = await Login(host, h);
        var op = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var body = new { operationId = op, draftKey = "旧合同", departmentId = (Guid?)null,
            lines = Array.Empty<object>(), reason = "原样重放", expectedVersion = "1" };
        foreach (var route in new[] { "/api/wms/transfer/native-requests-v1", "/api/wms/transfer/v1/requests" })
        {
            using var message = OperationsRequest(cookies, HttpMethod.Post, route, body);
            message.Headers.Add("Idempotency-Key", op.ToString("D"));
            using var response = await host.Send(message);
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            var stable = doc.RootElement.EnumerateObject().Where(p => p.Name != "traceId")
                .ToDictionary(p => p.Name, p => p.Value);
            Assert.NotEmpty(stable);
            output.WriteLine($"{route} 400 {MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(stable))}");
        }
    }

    private static TransferManagedLineInputV1 Portion(TransferManagedLineInputV1 input, int quantity, int offset = 0) =>
        input with
        {
            Request = input.Request with { InputQuantity = $"{quantity}.00000000" },
            Route = input.Route with { DemandFrom = $"{80 + offset}.00000000", RootFrom = $"{50 + offset}.00000000" }
        };

    private static TransferManagedLineInputV1 Reissue(ManagedFixture f, string version, int amount = 30)
    {
        var line = f.Command.Lines[0];
        var route = line.Route with { SourceRef = line.Route.SourceRef with { Version = version, Digest = new string('b', 64) } };
        f.Rules.Rules[route.SourceRef.Id] = f.Rules.Rules[route.SourceRef.Id] with { Route = route, Quantity = $"{amount}.00000000",
            PreviousVersion = (int.Parse(version, System.Globalization.CultureInfo.InvariantCulture) - 1).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        return line with { Route = route };
    }

    private static Task<string[]> DraftEvidence(Harness h) => h.Db.Database.SqlQuery<string>($"""
        SELECT to_jsonb(b)::text AS "Value" FROM cp6_transfer_local_v1.budgets b WHERE tenant_id={h.Tenant}
        UNION ALL SELECT to_jsonb(d)::text FROM cp6_transfer_local_v1.demand_versions d WHERE tenant_id={h.Tenant}
        UNION ALL SELECT to_jsonb(x)::text FROM cp6_transfer_local_v1.bindings x WHERE tenant_id={h.Tenant}
        UNION ALL SELECT to_jsonb(m)::text FROM cp6_transfer_request_v1.managed_versions m WHERE tenant_id={h.Tenant}
        UNION ALL SELECT to_jsonb(e)::text FROM cp6_transfer_request_v1.events e WHERE tenant_id={h.Tenant}
        """).OrderBy(s => s).ToArrayAsync();

    [CurrentPermissionPostgresFact]
    public async Task WP1010_B2A_035_equal_edit_replays_without_business_revision()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h, 2);
        var o = f.Service(h);
        var created = await o.CreateManagedAsync(f.Command);
        var v = created.Request;
        var before = await DraftEvidence(h);
        var op = Guid.NewGuid();
        await using (var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant }))
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var store = new TransferManagedStoreV1(h.Db, v.Deployment);
            var observer = new TransferManagedStoreV1(other, v.Deployment);
            var staged = new TransferManagedResultV1(op, v, "NO_CHANGE");
            await tx.CreateSavepointAsync("before_edit");
            await new MainOwnerOperationJournalV1(h.Db).Store(TransferManagedStoreV1.JournalOwner, TransferManagedStoreV1.JournalContract,
                op, h.User, MainOwnerOperationJournalV1.Encode(EditDraft(v, f.Command.Lines)), staged, [v.Id],
                new { permission = "edit", v.Revision, staged.Outcome, writerXid = await store.WriterXid(default) }, default);
            Assert.False(await store.Committed(staged, default));
            await tx.ReleaseSavepointAsync("before_edit");
            Assert.False(await store.Committed(staged, default));
            Assert.False(await observer.Committed(staged, default));
            await tx.RollbackAsync();
        }
        var line = f.Command.Lines[0];
        var point = line.Route.Origin;
        var upper = point with { Unit = point.Unit with { Id = point.Unit.Id.ToUpperInvariant() } };
        var command = EditDraft(v, f.Command.Lines[1], line with { Route = line.Route with { Origin = upper } }) with { OperationId = op };
        var same = await o.EditManagedAsync(v.Id, command);
        Assert.Equal("NO_CHANGE", same.Outcome);
        Assert.Equal(TransferJson(v), TransferJson(same.Request));
        Assert.Equal(before, await DraftEvidence(h));
        Assert.Equal(TransferJson(same), TransferJson(await o.ManagedOperationAsync(op)));
        Assert.Equal(TransferJson(same), TransferJson(await o.EditManagedAsync(v.Id, command with { Lines = f.Command.Lines })));
        var changed = await o.EditManagedAsync(v.Id, EditDraft(v, Portion(line, 20)));
        Assert.Equal("CHANGED", changed.Outcome);
        Assert.Equal(TransferJson(same), TransferJson(await o.ManagedOperationAsync(op)));
        Assert.Equal(TransferJson(same), TransferJson(await o.EditManagedAsync(v.Id, command)));
        await ManagedFailure("ORIGINAL_OPERATION_INPUT_CONFLICT", () => o.EditManagedAsync(v.Id, command with { Reason = "异体" }));
        Assert.Equal(TransferJson(created), TransferJson(await o.CreateManagedAsync(f.Command)));
        Assert.Equal(TransferJson(created), TransferJson(await o.CreateManagedAsync(f.Command with { OperationId = Guid.NewGuid() })));
        await RevokeTransferAction(h, "wms-transfer-request", "edit");
        Assert.Equal(TransferJson(same), TransferJson(await o.ManagedOperationAsync(op)));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.EditManagedAsync(v.Id, EditDraft(changed.Request, line)));
        await RevokeTransferAction(h, "wms-transfer-request", "query");
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.EditManagedAsync(v.Id, command with { Reason = "异体" }));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(op));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_B2A_withdraw_only_before_approval_and_without_stages()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var o = f.Service(h);
        var v = (await o.CreateManagedAsync(f.Command)).Request;
        foreach (var submit in new[] { false, true })
        {
            if (submit) v = (await o.DecideManagedAsync(v.Id, "SUBMIT", ManagedCommand(v))).Request;
            var command = ManagedCommand(v);
            var result = await o.DecideManagedAsync(v.Id, "WITHDRAW", command);
            Assert.Equal("CLOSED", result.Request.State);
            Assert.Equal(TransferJson(result), TransferJson(await o.ManagedOperationAsync(command.OperationId)));
            Assert.Equal(TransferJson(result), TransferJson(await o.DecideManagedAsync(v.Id, "WITHDRAW", command)));
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_transfer_local_v1.bindings WHERE tenant_id={h.Tenant} AND state='ACTIVE') AS "Value"
                """).SingleAsync());
            v = (await o.CreateManagedAsync(f.Command with { DraftKey = Guid.NewGuid().ToString(), OperationId = Guid.NewGuid() })).Request;
        }
        v = (await o.DecideManagedAsync(v.Id, "SUBMIT", ManagedCommand(v))).Request;
        v = (await f.Approver.DecideManagedAsync(v.Id, "APPROVE", ManagedCommand(v))).Request;
        await ManagedFailure("TRANSFER_STATE_CONFLICT", () => o.DecideManagedAsync(v.Id, "WITHDRAW", ManagedCommand(v)));
        v = (await o.DecideManagedAsync(v.Id, "ALLOCATE", ManagedCommand(v, null, SelectRange(v, 0, 0, 20)))).Request;
        await ManagedFailure("TRANSFER_STATE_CONFLICT", () => o.DecideManagedAsync(v.Id, "WITHDRAW", ManagedCommand(v)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_B2A_099_successors_keep_unknown_and_protected_ranges()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        var o = f.Service(h);
        var v = await ApprovedManaged(o, f);
        v = (await o.DecideManagedAsync(v.Id, "ALLOCATE", ManagedCommand(v, null, SelectRange(v, 0, 0, 20)))).Request;
        v = (await o.DecideManagedAsync(v.Id, "MARK_UNKNOWN", ManagedCommand(v, v.Stages.Single().Id))).Request;
        v = (await o.DecideManagedAsync(v.Id, "STOP", ManagedCommand(v))).Request;
        Task<TransferManagedResultV1> New(TransferManagedLineInputV1 line) => o.CreateManagedAsync(f.Command with
            { OperationId = Guid.NewGuid(), DraftKey = Guid.NewGuid().ToString(), Lines = [line] });
        var before = await DraftEvidence(h);
        await ManagedFailure("TRANSFER_SOURCE_STALE", () => New(Portion(Reissue(f, "3", 40), 10, 30)));
        await ManagedFailure("SOURCE_BUDGET_CONFLICT", () => New(Portion(Reissue(f, "2", 10), 10)));
        Assert.Equal(before, await DraftEvidence(h));
        var second = Reissue(f, "2", 40);
        var tail = (await New(Portion(second, 10, 30))).Request.Lines.Single().Request;
        Assert.Equal("2", tail.DemandRef.Version);
        Assert.Equal(v.Lines[0].Request.BudgetKey, tail.BudgetKey);
        await ManagedFailure("SOURCE_BUDGET_CONFLICT", () => New(Portion(second, 1)));
        await ManagedFailure("SOURCE_BUDGET_CONFLICT", () => New(Portion(second, 1, 20)));
        await ManagedFailure("TRANSFER_SOURCE_VERSION_CONFLICT", () => New(Portion(Reissue(f, "2", 41), 1, 40)));
        Assert.Equal("20.00000000", (await o.ReadManagedAsync(v.Id)).Unknown);
        var route = second.Route with { DemandFrom = "1000.00000000", RootFrom = "90.00000000",
            SourceRef = second.Route.SourceRef with { Id = Guid.NewGuid(), Version = "1" } };
        f.Rules.Rules[route.SourceRef.Id] = f.Rules.Rules[second.Route.SourceRef.Id] with
            { Route = route, PreviousVersion = "0", Quantity = "16.00000000" };
        var exact = second with { Route = route, Request = second.Request with { InputQuantity = "16.00000000" } };
        var mapped = (await New(exact)).Request;
        var binding = mapped.Lines.Single().Request.BindingOriginalJson;
        Assert.Contains("1000.00000000", binding);
        Assert.Contains("1016.00000000", binding);
        var replacement = route with { SourceRef = route.SourceRef with { Version = "2" } };
        f.Rules.Rules[route.SourceRef.Id] = f.Rules.Rules[route.SourceRef.Id] with { Route = replacement, PreviousVersion = "1" };
        await ManagedFailure("SOURCE_BUDGET_CONFLICT", () => New(exact with { Route = replacement }));
        Assert.Equal(binding, (await o.ReadManagedAsync(mapped.Id)).Lines.Single().Request.BindingOriginalJson);
    }

    private static TransferManagedEditV1 EditDraft(TransferManagedViewV1 v, params TransferManagedLineInputV1[] lines) =>
        new(Guid.NewGuid(), v.Version, v.Revision, v.Etag, v.ContentDigest, v.DepartmentId, lines, "完整改稿");

    [CurrentPermissionPostgresFact]
    public async Task WP1010_B2A_edit_cas_author_and_last_line_failure_are_atomic()
    {
        var fault = new CommitFault();
        var hook = new StartWriteHook();
        await using var h = await Seed(hook, fault);
        var f = await ManagedSetup(h, 2);
        var o = f.Service(h);
        var a = f.Command.Lines[0];
        var b = f.Command.Lines[1];
        var original = await o.CreateManagedAsync(f.Command with { Lines = [a] });
        var v = original.Request;
        var other = (await o.CreateManagedAsync(f.Command with { OperationId = Guid.NewGuid(), DraftKey = "另稿", Lines = [b] })).Request;
        var c = EditDraft(v, Portion(a, 20));
        var before = await DraftEvidence(h);
        foreach (var tag in new[] { other.Etag, "*", "W/" + v.Etag, v.Etag + "," + v.Etag })
            await ManagedFailure("TRANSFER_REQUEST_CHANGED", () => o.EditManagedAsync(v.Id, c with { Etag = tag }));
        await ManagedFailure("TRANSFER_REQUEST_CHANGED", () => o.EditManagedAsync(v.Id, c with { ExpectedVersion = "2" }));
        await ManagedFailure("TRANSFER_CONTENT_CHANGED", () => o.EditManagedAsync(v.Id, c with { ContentDigest = other.ContentDigest }));
        await ManagedFailure("TRANSFER_LINES_INVALID", () => o.EditManagedAsync(v.Id, c with { Lines = [] }));
        await ManagedFailure("TRANSFER_LINES_INVALID", () => o.EditManagedAsync(v.Id, c with { Lines = Enumerable.Repeat(a, 51).ToArray() }));
        await ManagedFailure("SOURCE_BUDGET_CONFLICT", () => o.EditManagedAsync(v.Id, c with { Lines = [Portion(a, 20), b] }));
        Assert.Equal(before, await DraftEvidence(h));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(c.OperationId));
        var attempts = 0;
        hook.Before = async command =>
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_transfer_request_v1.managed_versions", StringComparison.Ordinal)
                || ++attempts != 1) return;
            await using var abort = command.Connection!.CreateCommand();
            abort.Transaction = command.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE EXCEPTION USING ERRCODE='40P01'; END $$";
            await abort.ExecuteNonQueryAsync();
        };
        fault.Armed = true;
        await ManagedFailure("OPERATIONS_OUTCOME_UNKNOWN", () => f.Approver.EditManagedAsync(v.Id, c));
        Assert.Equal(2, attempts);
        var saved = await f.Approver.ManagedOperationAsync(c.OperationId);
        Assert.Equal(TransferJson(saved), TransferJson(await f.Approver.EditManagedAsync(v.Id, c)));
        var changed = saved.Request;
        Assert.Equal(("2", "2", f.Native.Reviewer.User), (changed.Version, changed.Revision, changed.AuthorId!.Value));
        Assert.Equal(v.Lines[0].Request.Id, changed.Lines[0].Request.Id);
        Assert.NotEqual(v.Lines[0].Request.BindingId, changed.Lines[0].Request.BindingId);
        Assert.NotEqual(v.ContentDigest, changed.ContentDigest);
        await ManagedFailure("TRANSFER_REQUEST_CHANGED", () => o.EditManagedAsync(v.Id, EditDraft(v, a)));
        var submitted = (await o.DecideManagedAsync(v.Id, "SUBMIT", ManagedCommand(changed))).Request;
        await ManagedFailure("TRANSFER_INDEPENDENT_APPROVER_REQUIRED", () =>
            f.Approver.DecideManagedAsync(v.Id, "APPROVE", ManagedCommand(submitted)));
        await ManagedFailure("TRANSFER_STATE_CONFLICT", () => o.EditManagedAsync(v.Id, EditDraft(submitted, a)));
        await ManagedFailure("TRANSFER_NOT_FOUND", () => o.ManagedOperationAsync(c.OperationId));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_B2A_023_concurrent_whole_demands_and_successor_edits_have_one_winner()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var first = f.Service(h);
        var second = f.Service(h with { Db = other });
        static async Task<TransferManagedViewV1?> Attempt(Task<TransferManagedResultV1> call, string code)
        {
            try { return (await call).Request; }
            catch (OrderPriceCorrectionException ex) when (ex.Message == code) { return null; }
        }
        var results = await Task.WhenAll(Attempt(first.CreateManagedAsync(f.Command), "SOURCE_BUDGET_CONFLICT"),
            Attempt(second.CreateManagedAsync(f.Command with { OperationId = Guid.NewGuid(), DraftKey = "并发申请" }), "SOURCE_BUDGET_CONFLICT"));
        var v = Assert.Single(results.OfType<TransferManagedViewV1>());
        var next = Reissue(f, "2");
        var edits = await Task.WhenAll(Attempt(first.EditManagedAsync(v.Id, EditDraft(v, Portion(next, 20))), "TRANSFER_REQUEST_CHANGED"),
            Attempt(second.EditManagedAsync(v.Id, EditDraft(v, Portion(next, 10))), "TRANSFER_REQUEST_CHANGED"));
        var winner = Assert.Single(edits.OfType<TransferManagedViewV1>());
        Assert.Equal("2", winner.Version);
        Assert.Equal("2", winner.Lines.Single().Request.DemandRef.Version);
        Assert.Equal("2", (await first.ReadManagedAsync(v.Id)).Revision);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_transfer_local_v1.bindings WHERE tenant_id={h.Tenant} AND state='ACTIVE'
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_B2A_036_full_edit_rechecks_entire_source_and_rejects_stale_predecessor()
    {
        await using var h = await Seed();
        var f = await ManagedSetup(h, 2);
        var o = f.Service(h);
        var original = f.Command.Lines[0];
        var id = original.Route.SourceRef.Id;
        var v = (await o.CreateManagedAsync(f.Command with { Lines = [original] })).Request;
        var before = await DraftEvidence(h);
        var shrink = Reissue(f, "2", 10);
        await ManagedFailure("SOURCE_BUDGET_CONFLICT", () => o.EditManagedAsync(v.Id, EditDraft(v, Portion(shrink, 10))));
        var renewed = Reissue(f, "2");
        var issued = f.Rules.Rules[id];
        f.Rules.Rules[id] = issued with { PreviousVersion = "0" };
        await ManagedFailure("TRANSFER_SOURCE_STALE", () => o.EditManagedAsync(v.Id, EditDraft(v, renewed)));
        Assert.Equal(before, await DraftEvidence(h));
        f.Rules.Rules[id] = issued;
        var next = (await o.EditManagedAsync(v.Id, EditDraft(v, Portion(renewed, 10)))).Request;
        var third = Reissue(f, "3", 10);
        var b = Portion(third, 7, 3);
        b = b with { Request = b.Request with { ClientLineKey = "第二行" } };
        await ManagedFailure("SOURCE_BUDGET_CONFLICT", () => o.EditManagedAsync(v.Id, EditDraft(next, Portion(third, 4), b)));
        var changed = (await o.EditManagedAsync(v.Id, EditDraft(next, Portion(third, 4), f.Command.Lines[1]))).Request;
        Assert.Equal("3", changed.Version);
        Assert.Equal(2, changed.Lines.Length);
        var removed = (await o.EditManagedAsync(v.Id, EditDraft(changed, f.Command.Lines[1]))).Request;
        Assert.Single(removed.Lines);
        var free = await o.CreateManagedAsync(f.Command with { OperationId = Guid.NewGuid(), DraftKey = "释放后", Lines = [Portion(third, 10)] });
        Assert.Equal("3", free.Request.Lines.Single().Request.DemandRef.Version);
    }
}
