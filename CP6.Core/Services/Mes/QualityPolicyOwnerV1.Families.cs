using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.QualityPolicyRules;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;

namespace CP6.Core.Services.Mes;

public sealed partial class QualityPolicyOwnerV1
{
    private void RequireParticipant(CP6Context transaction, OperationsAccessV1 caller)
    {
        if (!ReferenceEquals(transaction, db) || !caller.OwnsContext(db) || !owner.Owns(db) || !fence.Owns(db))
            throw Error("QUALITY_POLICY_CONTEXT_UNAVAILABLE", 503);
        CurrentStore().Transaction();
    }

    private static void CheckKey(QualityFamilyKeyV1 key)
    {
        if (!Evidence(key?.Domain) || key!.Stage is not ("IQC" or "IPQC" or "FQC" or "TRIAL_INSPECTION"))
            throw Error("QAP_SOURCE_MISMATCH");
    }

    private static IEnumerable<EngineeringSourceRefV1?> CutReferences(QualityFamilyCutV1 cut) =>
        cut.Heads.SelectMany(h => h.Obligations.SelectMany(o=>new[]{o.Cause,o.Disposition}).Append(h.Cause).Append(h.Disposition))
            .Append(cut.MembershipProof).Append(cut.Key.Domain)
            .Append(new(cut.Unit.Owner, cut.Unit.Id, cut.Unit.Version, cut.Unit.Digest));

    private Task ReadCutEvidence(OperationsAccessV1 caller, QualityPolicyStoreV1 store, QualityFamilyCutV1 cut, CancellationToken ct) =>
        ReadEvidence(caller, store, CutReferences(cut), ct);

    private static bool HasOpen(QualityFamilyCutV1 cut,QualityRangeV1[] ranges) => cut.Heads
        .SelectMany(h=>h.Obligations).Any(o=>o.State=="OPEN" && QualityEffectCoordinatesV1.Intersects(o.Ranges,ranges));

    private async Task<QualityFamilyCutV1> ReadDirectory(OperationsAccessV1 caller, QualityFamilyKeyV1 key,
        long? revision, CancellationToken ct)
    {
        var cut = await DirectoryOriginal(key, revision, ct);
        await ReadCutEvidence(caller, Store(), cut, ct);
        return cut;
    }

    private async Task<QualityFamilyCutV1> DirectoryOriginal(QualityFamilyKeyV1 key, long? revision, CancellationToken ct)
    {
        var row = await CurrentStore().Directory(key, revision, ct) ?? throw Error("FAMILY_CURRENT_UNAVAILABLE");
        var cut = QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(row.Body, row.Digest);
        if (cut.LegacyBackfill is not ("COMPLETE" or "NOT_REQUIRED_PROVEN") || cut.Key.Domain.Owner != key.Domain.Owner ||
            cut.Key.Domain.Id != key.Domain.Id || cut.Key.Stage != key.Stage ||
            revision != null && cut.Revision != revision) throw Error("QAP_ORIGINAL_UNAVAILABLE", 503);
        return cut;
    }

    // F03 在外层事务内按统一顺序取得目录及 QAP 门，再读取全部成员，包括逻辑待检族。
    internal async Task<QualityFamilyCutV1> ReadCurrentFamilyCutAsync(CP6Context transaction, OperationsAccessV1 caller,
        QualityFamilyKeyV1 key, CancellationToken ct)
    {
        RequireParticipant(transaction, caller);
        CurrentStore().RequireSourcePrefix();
        CheckKey(key);
        var lease = await fence.AcquireAsync(ct);
        caller.AtCommit(t => fence.ValidateAsync(lease,t));
        await EngineeringBaselineSourceFenceV1.Begin(db,ct);
        var qa = await caller.SourceAsync(OperationsOwnerV1.Quality,ct);
        await ReadEvidence(qa,Store(),[key.Domain],ct);
        await CurrentStore().HoldDirectory(key, false, ct);
        await Store().Lock(false, ct);
        return await ReadDirectory(qa, key, null, ct);
    }

    internal async Task<QualityFamilyCutV1?> OriginalFamilyChangeAsync(CP6Context transaction, OperationsAccessV1 caller,
        string signer, Guid requestKey, QualityFamilyKeyV1 key,CancellationToken ct)
    {
        try { return await ReadOriginalFamilyChange(transaction,caller,signer,requestKey,key,ct); }
        catch (CP6.Core.Services.Erp.OrderPriceCorrectionException e) when (OriginalNotVisible(e)) { return null; }
        catch (CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { return null; }
    }

    private async Task<QualityFamilyCutV1?> ReadOriginalFamilyChange(CP6Context transaction, OperationsAccessV1 caller,
        string signer, Guid requestKey, QualityFamilyKeyV1 key, CancellationToken ct)
    {
        RequireParticipant(transaction, caller);
        CheckKey(key);
        var lease=await fence.AcquireAsync(ct);
        caller.AtCommit(t=>fence.ValidateAsync(lease,t));
        var reader=await caller.SourceAsync(OperationsOwnerV1.Quality,ct);
        var store=Store();
        await ReadEvidence(reader,store,[key.Domain],ct);
        var request=requestKey.ToString("D");
        foreach (var row in await CurrentStore().FamilyHistory(key,signer,caller.ActorId,ct))
        {
            var cut = QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(row.Body,row.Digest);
            if (cut.Key!=key) continue;
            var authority=System.Text.Json.JsonSerializer.Deserialize<EngineeringSourceRefV1>(row.Authority)
                ?? throw Error("QAP_ORIGINAL_UNAVAILABLE",503);
            try
            {
                await ReadEvidence(reader,store,[authority],ct);
                await ReadCutEvidence(reader,store,cut,ct);
            }
            catch (CP6.Core.Services.Erp.OrderPriceCorrectionException e) when (OriginalNotVisible(e)) { continue; }
            catch (CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { continue; }
            catch (CP6.Core.Services.Erp.OrderPriceCorrectionException e) when (row.RequestKey!=request && e.Status==503) { continue; }
            if (row.RequestKey==request) return cut;
        }
        return null;
    }

    internal async Task<QualityFamilyCutV1> CommitFamilyControlAsync(CP6Context transaction, OperationsAccessV1 caller,
        string signer, QualityFamilyChangeV1 input, CancellationToken ct)
    {
        RequireParticipant(transaction, caller);
        CurrentStore().RequireSourcePrefix();
        CheckKey(input.Key);
        if (input.Unit == null || !Evidence(new(input.Unit.Owner,input.Unit.Id,input.Unit.Version,input.Unit.Digest)) ||
            input.ExpectedDirectory < 0 || input.LegacyBackfill is not ("COMPLETE" or "NOT_REQUIRED_PROVEN"))
            throw Error("FAMILY_PROOF_INCOMPLETE");
        var expectedSigner = input.Key.Stage == "IQC" ? "QA-IQC" : "QA-IPQC";
        if (signer != expectedSigner || input.RequestKey == Guid.Empty) throw Error("FAMILY_AUTHORITY_REQUIRED", 403);
        var reader=await caller.SourceAsync(OperationsOwnerV1.Quality,ct);
        var original = await OriginalFamilyChangeAsync(transaction, caller, signer, input.RequestKey, input.Key, ct);
        var store = CurrentStore();
        var request = input.RequestKey.ToString("D");
        var digest = Digest(input);
        if (original != null)
        {
            if ((await store.Change(signer, request, ct))!.InputDigest != digest) throw Error("SAME_KEY_DIFFERENT_PAYLOAD", 409);
            return original;
        }

        var lease = await fence.AcquireAsync(ct);
        caller.AtCommit(t => fence.ValidateAsync(lease, t));
        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        var writers = familyWriters.Where(w => w.Owner == signer).Take(2).ToArray();
        if (writers.Length != 1) throw Error("OWNER_PROTOCOL_NOT_READY");
        var proof = await writers[0].HoldAuthorizedChangeAsync(db, caller.ActorId, fence.EnvironmentId,
            runtime.EvidenceMode, input.RequestKey, ct);
        if (proof == null || !ReferenceEquals(db.Database.CurrentTransaction,proof.Transaction) || proof.Tenant!=db.CurrentTenantId ||
            proof.Environment!=fence.EnvironmentId || proof.Mode!=runtime.EvidenceMode || Digest(proof.Change) != digest ||
            !Evidence(input.Authority) || !Evidence(input.MembershipProof))
            throw Error("FAMILY_AUTHORITY_REQUIRED", 403);
        await ReadEvidence(reader, Store(), [input.Authority, input.MembershipProof], ct);
        await store.HoldDirectory(input.Key, true, ct);
        await Store().Lock(false, ct);
        if (await store.Change(signer, request, ct) is { } winner)
        {
            var saved = await OriginalFamilyChangeAsync(transaction, caller, signer, input.RequestKey, input.Key, ct) ?? throw Hidden();
            if (winner.InputDigest != digest) throw Error("SAME_KEY_DIFFERENT_PAYLOAD", 409);
            return saved;
        }
        var prior = await store.Directory(input.Key, null, ct);
        var previous = prior == null ? null : QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(prior.Body, prior.Digest);
        if (previous?.Unit != null && previous.Unit != input.Unit || (previous?.Revision ?? 0) != input.ExpectedDirectory)
            throw Error("EXPECTED_MISMATCH", 409);
        if (previous == null && input.Kind != "REGISTER") throw Error("FAMILY_CURRENT_UNAVAILABLE");
        var next = ApplyFamilyChange(previous, input);
        await ReadCutEvidence(reader, Store(), next, ct);
        await store.Append(next, caller.ActorId, signer, request, digest, MainOwnerOperationJournalV1.Encode(input.Authority), ct);
        return next;
    }

    internal static QualityFamilyCutV1 ApplyFamilyChange(QualityFamilyCutV1? previous, QualityFamilyChangeV1 change)
    {
        var next = (previous?.Heads ?? []).ToDictionary(h => h.FamilyId, StringComparer.Ordinal);
        var replacements = change.Replacements;
        if (replacements == null || replacements.Any(h => h == null || string.IsNullOrWhiteSpace(h.FamilyId)) ||
            replacements.DistinctBy(h => h.FamilyId).Count() != replacements.Length ||
            replacements.Length == 0 && (previous != null || change.Kind != "REGISTER"))
            throw Error("FAMILY_PROOF_INCOMPLETE");
        foreach (var head in replacements)
        {
            next.TryGetValue(head.FamilyId, out var old);
            if (head.Revision != (old?.Revision ?? 0) + 1 || head.PreviousDigest != (old == null ? null : Digest(old)))
                throw Error("STALE_FAMILY_PROOF", 409);
            if (!Evidence(head.Cause) || head.State is not ("REGISTERED_NO_TASK" or "OPEN" or "DISPOSED" or "WITHDRAWN") ||
                (head.State=="DISPOSED" ? !Evidence(head.Disposition) : head.Disposition!=null) || head.Obligations==null ||
                head.Obligations.Any(o=>!ValidObligation(o,head,change.Kind)) ||
                head.Obligations.DistinctBy(o=>o.Id).Count()!=head.Obligations.Length ||
                head.State=="OPEN" && !head.Obligations.Any(o=>o.State=="OPEN") ||
                head.State=="DISPOSED" && head.Obligations.Any(o=>o.State=="OPEN") ||
                head.State=="REGISTERED_NO_TASK" && head.Obligations.Length!=0 ||
                old?.Obligations.Any(prior=>!head.Obligations.Any(o=>o.Id==prior.Id && o.Cause==prior.Cause &&
                    o.Kind==prior.Kind && Covers(o.Ranges,prior.Ranges) &&
                    (prior.State!="OPEN" || o.State=="OPEN" || change.Kind is "DISPOSE" or "TRANSFER" or "REPLACE_FAMILY")))==true)
                throw Error("FAMILY_PROOF_INCOMPLETE");
            _ = Ranges(head.Ranges);
            var valid = change.Kind switch
            {
                "REGISTER" => old == null,
                "ADD_OBLIGATION" or "REOPEN" or "WITHDRAW_DISPOSITION" or "RESTRICT_AUTHORITY" =>
                    old != null && head.State == "OPEN" && Covers(head.Ranges, old.Ranges),
                "DISPOSE" => old?.State == "OPEN" && head.State == "DISPOSED" && Covers(head.Ranges, old.Ranges),
                "TRANSFER" or "REPLACE_FAMILY" => head.State == "OPEN" && (old == null || Covers(head.Ranges, old.Ranges))
                    || old?.State == "OPEN" && head.State == "WITHDRAWN" && Covers(head.Ranges, old.Ranges),
                _ => false
            };
            if (!valid) throw Error("FAMILY_CHANGE_INVALID");
            next[head.FamilyId] = head;
        }
        if (change.Kind is "TRANSFER" or "REPLACE_FAMILY")
        {
            var transfers = replacements.SelectMany(h=>h.Obligations).Where(o=>o.State=="TRANSFERRED").ToArray();
            if (transfers.Length == 0 || transfers.Any(o=>o.Successors.Any(id=>!replacements.Any(h=>h.FamilyId==id && h.State=="OPEN")) ||
                !CoversTransferred(replacements.Where(h=>o.Successors.Contains(h.FamilyId)).SelectMany(h=>h.Obligations)
                    .Where(r=>r.State=="OPEN").Select(r=>r.Ranges),o.Ranges)))
                throw Error("FAMILY_TRANSFER_INCOMPLETE");
        }
        return new(change.Key, change.Unit, checked(change.ExpectedDirectory + 1), change.MembershipProof,
            next.Values.OrderBy(h => h.FamilyId, StringComparer.Ordinal).ToArray(),change.LegacyBackfill);
    }

    private static bool ValidObligation(QualityFamilyObligationV1 o,QualityFamilyHeadV1 head,string change)
    {
        if (o==null || string.IsNullOrWhiteSpace(o.Id) || !Evidence(o.Cause) || o.Successors==null ||
            o.Kind is not ("REQUIRED_INSPECTION" or "REINSPECTION" or "SOURCE_REASSESS") || !Covers(head.Ranges,o.Ranges))
            return false;
        return o.State switch
        {
            "OPEN"=>o.Disposition==null && o.Successors.Length==0,
            "CLOSED"=>Evidence(o.Disposition) && o.Successors.Length==0,
            "TRANSFERRED"=>o.Successors.Length>0 && !o.Successors.Contains(head.FamilyId) &&
                (change is "TRANSFER" or "REPLACE_FAMILY" || head.State=="WITHDRAWN"),
            _=>false
        };
    }
}
