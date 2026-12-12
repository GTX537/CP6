using CP6.Core.Services.Plm;
using Npgsql;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;
using static CP6.Core.Services.ErpIntegration.CommercialProtectionStoreV1;

namespace CP6.Core.Services.ErpIntegration;

public sealed partial class CommercialIntakeService
{
    private sealed record Member(string Contract, string BusinessKey, IcStreamIdentityV1 Stream, string Ordinal, string BodyHash);
    private sealed record Address(Member Member, string EventId, string BusinessDigest);
    private sealed record Snapshot(IcCutQueryV1 Request, IcCutV1 Cut, string Stamp, Address[] Results);

    // 在同一 H 根锁内核实追加目录，原件和接收信任按事件唯一寻址，快照保存全部地址。
    private async Task<Address[]> Manifest(NpgsqlConnection db, NpgsqlTransaction tx, IcOriginalQueryV1 q, CancellationToken ct)
    {
        var list = new List<Address>();
        await using var results = Command(db, tx, """
            SELECT contract,business_key,producer,epoch,ordinal,body_hash,event_id,business_digest
              FROM erp_integration.ic_result_v1 WHERE tenant_id=@t AND h=@h AND v=@v
             ORDER BY contract,business_key,producer,epoch,ordinal,body_hash
            """, ("t", q.TenantId), ("h", q.Request.HandoffId), ("v", CommercialWireV1.Revision(q.Request.RequestVersion)));
        await using var read = await results.ExecuteReaderAsync(ct);
        while (await read.ReadAsync(ct))
        {
            var contract = read.GetString(0);
            var stream = new IcStreamIdentityV1(read.GetString(2), contract, read.GetString(3));
            list.Add(new(new(contract, read.GetString(1), stream, Version(read.GetInt64(4)), read.GetString(5)),
                read.GetString(6), read.GetString(7)));
        }
        return [.. list];
    }

    private IcEvidenceRefV1 SignBound(string domain, object body, IcEvidenceRefV1 proof)
    {
        var signed = Authority.Sign(domain, Data(body), proof);
        CommercialProtectionV1.CheckEvidence(signed);
        if (signed with { ProofRef = "" } != proof) throw Failure("ORIGINAL_UNPROVEN");
        return signed;
    }

    public Task<IcCutReadV1> CutAsync(EngineeringIntakeCallerV1 caller, IcCutQueryV1 query, CancellationToken ct) =>
        store.RunAsync<IcCutReadV1>(async (db, tx) =>
        {
            var q = query.Query;
            if (query.PlanId == Guid.Empty || !CommercialWireV1.IsDigest(query.QuerySetDigest) || q.PageToken != null ||
                query.ExpectedMinimumResults.Any(x => x == null || !CommercialWireV1.IsDigest(x.BusinessDigest)))
                throw Failure("CONTRACT_INVALID");
            var read = await PageWithin(db, tx, caller, q, null, ct);
            var scope = read.Access.Scope;
            if (!scope.DirectoryComplete || string.IsNullOrWhiteSpace(scope.WriterPolicy))
                return new("UNPROVEN", null, ["WRITERS_UNPROVEN"]);
            var results = await Manifest(db, tx, q, ct);
            var actual = results.Select(x => new IcMinimumV1(x.Member.Stream, x.Member.BusinessKey,
                x.Member.Ordinal, x.BusinessDigest)).ToHashSet();
            if (!actual.IsSupersetOf(query.ExpectedMinimumResults))
                return new("UNPROVEN", null, ["EXPECTED_RESULT_MISSING"]);
            var id = Guid.NewGuid();
            var generation = Version(read.Generation);
            var proof = new IcEvidenceRefV1(q.Authority, id.ToString("D"), generation, "");
            var manifest = Digest("IC-DIRECTORY-MANIFEST-1", results.Select(x => x.Member).ToArray());
            var now = await store.NowAsync(db, tx, ct);
            var cut = new IcCutV1(id.ToString("D"), q, generation, Version(results.Length), manifest, results.Length,
                true, scope.WriterPolicy, now, proof);
            cut = cut with { Proof = SignBound("IC-DIRECTORY-CUT-1", new { query, cut }, proof) };
            await SaveRead(db, tx, new(q.TenantId, q.Request.HandoffId), id, "cut",
                new Snapshot(query, cut, read.Access.Stamp, results), Minimum(now.AddHours(1), scope.ValidUntil), ct);
            await CheckDeadline(db, tx, scope.ValidUntil, ct);
            return new("PROVEN", cut, []);
        }, ct);

    private async Task<Snapshot> ReadSnapshot(NpgsqlConnection db, NpgsqlTransaction tx, IcOriginalQueryV1 q, string cutId,
        CancellationToken ct)
    {
        if (q.PageToken != null || !Guid.TryParseExact(cutId, "D", out var id)) throw Failure("CURSOR_STALE");
        var snapshot = await Load<Snapshot>(db, tx, new(q.TenantId, q.Request.HandoffId), id, "cut", ct);
        if (snapshot.Cut.Query != q || snapshot.Cut.CutId != cutId) throw Failure("CURSOR_STALE");
        return snapshot;
    }

    public Task<IcCutPageV1> PageAsync(EngineeringIntakeCallerV1 caller, IcCutPageQueryV1 query, CancellationToken ct) =>
        store.RunAsync<IcCutPageV1>(async (db, tx) =>
        {
            if (query.MaxResults != 100) throw Failure("CONTRACT_INVALID");
            var read = await PageWithin(db, tx, caller, query.Query with { PageToken = query.PageToken }, query.CutId, ct);
            var snapshot = await ReadSnapshot(db, tx, query.Query, query.CutId, ct);
            var page = read.Page;
            if (snapshot.Stamp != read.Access.Stamp || snapshot.Cut.DirectoryGeneration != Version(read.Generation) ||
                !snapshot.Results.Skip(checked((int)read.Offset)).Take(100).Select(x => x.Member.BodyHash)
                    .SequenceEqual(page.Results.Select(x => x.BodyHash))) throw Failure("CURSOR_STALE");
            return new(query.CutId, page, Version(read.Offset / 100 + 1), Digest("IC-CUT-PAGE-1", page), page.NextToken);
        }, ct);

    public Task<IcCutRecheckV1> RecheckAsync(EngineeringIntakeCallerV1 caller, IcCutRecheckQueryV1 query, CancellationToken ct) =>
        store.RunAsync<IcCutRecheckV1>(async (db, tx) =>
        {
            var cut = query.Cut;
            var q = cut.Query;
            var read = await PageWithin(db, tx, caller, q, null, ct);
            var snapshot = await ReadSnapshot(db, tx, q, cut.CutId, ct);
            if (cut != snapshot.Cut) throw Failure("CURSOR_STALE");
            var now = await store.NowAsync(db, tx, ct);
            if (snapshot.Stamp != read.Access.Stamp) return new(cut.CutId, "UNPROVEN", null, null, now, null);
            var results = await Manifest(db, tx, q, ct);
            var generation = Version(read.Generation);
            var unchanged = generation == cut.DirectoryGeneration && results.SequenceEqual(snapshot.Results);
            var answer = new IcCutRecheckV1(cut.CutId, unchanged ? "UNCHANGED" : "ADVANCED", generation,
                Version(results.Length), now, null);
            await CheckDeadline(db, tx, read.Access.Scope.ValidUntil, ct);
            return answer with { Proof = SignBound("IC-CUT-RECHECK-1", answer, new(q.Authority, cut.CutId, generation, "")) };
        }, ct);
}
