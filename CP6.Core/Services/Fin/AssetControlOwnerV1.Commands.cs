using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.Core.Services.Fin;

public sealed partial class AssetControlOwnerV1
{
    private sealed record Use(FinMasterUseParticipantV1 Member, FinMasterUseSubjectV1 Subject,
        FinancialSourceRefV1 Intent, FinancialSourceRefV1 Receipt);

    private static string ApprovalVersion(long revision)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, revision);
        return Convert.ToBase64String(bytes);
    }

    internal Task<AssetResultV1> Execute(Guid context, string kind, string action, AssetCommandV1 command,
        Func<CancellationToken, Task<Guid>> current, CancellationToken ct) => Run(context, kind, current, async (f, cancel) =>
    {
        if (command.Scope != f.Ledger.Scope(Tenant)) throw Hidden();
        if (command.Id == Guid.Empty || command.CommandId == Guid.Empty || string.IsNullOrWhiteSpace(command.Reason)
            || command.Reason.Length > 500 || command.Reason.Any(char.IsControl)) throw Error("COMMAND_INVALID", 400);
        var input = MainOwnerOperationJournalV1.Encode(command);
        if (await Original(f, action, command.CommandId, cancel) is { } saved)
            return input.AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(saved.Intent)) ? saved
                : throw Error("OPERATION_INPUT_CONFLICT", 409);
        var id = command.Id;
        var prior = action == "create" ? null : await Head(f, id, cancel);
        if (prior != null) await Disclosure(f.Actor, f.Ledger, prior.Value, cancel);
        if (command.SubmissionId is Guid sid)
        {
            var subject = await f.Approval.Submission(sid, cancel);
            if (subject?.Ledger != f.Book || subject.Root != id) throw Hidden();
            if (command.DecisionId is Guid did && (await f.Approval.CommittedDecision(sid, cancel))?.Decision != did)
                throw Hidden();
        }
        if (string.IsNullOrEmpty(command.ExpectedHead)) throw Error("HEAD_REQUIRED", 428);
        if (prior != null && command.ExpectedHead != prior.Rv) throw Error("HEAD_STALE", 412);
        if ((action is "create" or "revise") != (command.Draft != null)
            || (action == "review") != (command.Preview != null) || (action == "metadata") != (command.Metadata != null)
            || (action is "publish" or "activate" or "withdraw") != command.SubmissionId.HasValue
            || (action is "publish" or "activate") != command.DecisionId.HasValue)
            throw Error("COMMAND_INVALID", 400);
        var nodes = await Nodes(f.Book, cancel);
        var next = checked((prior?.Revision ?? 0) + 1);
        var doc = prior?.Value;
        var state = "DRAFT";
        Guid? submission = null, decision = null, receipt = null, activation = null;
        var tree = Tree(nodes);
        List<Use> uses = [];
        ApprovalSubmitCommandV2? request = null;
        var stamp = Guid.NewGuid();

        if (action is "create" or "revise")
        {
            if (prior?.State is "SUBMITTED" or "RETIRED")
                throw Error("FINANCIAL_REVISION_REQUIRED", 409);
            if (prior == null && command.ExpectedHead != Absence(f, id, nodes)) throw Error("HEAD_STALE", 412);
            doc = ValidateDraft(command.Draft, f, id, nodes);
            await Disclosure(f.Actor, f.Ledger, doc, cancel);
            if (prior != null && (prior.Code != doc.Draft.Code || prior.CategoryId != doc.Draft.Card?.CategoryId))
                throw Error("IDENTITY_IMMUTABLE");
            if (prior?.State is "IN_USE" or "FULLY_DEPRECIATED")
            {
                // 生效后的财务修订仅在原命令和 Outbox 保存提案，不推进已激活版本、余额或既有分录。
                var old = prior.Value.Draft.Card!;
                var proposed = doc.Draft.Card!;
                if (proposed.AcquisitionDate != old.AcquisitionDate || proposed.Currency != old.Currency ||
                    proposed.OriginalValue != old.OriginalValue || proposed.Registration != old.Registration ||
                    proposed.Opening != old.Opening || proposed.Recognition != old.Recognition ||
                    proposed.EffectiveDate <= old.EffectiveDate || proposed.EffectiveDate < f.Ledger.BusinessDate)
                    throw Error("FINANCIAL_PROPOSAL_INVALID");
                state = "PROPOSED";
                next = prior.Revision;
                stamp = prior.Stamp;
            }
        }
        else if (action == "metadata")
        {
            if (kind != "card" || prior!.State == "SUBMITTED" || command.Metadata is not { } m ||
                m.Location?.Length > 200 || m.Custodian?.Length > 100 || m.Remarks?.Length > 500)
                throw Error("METADATA_INVALID");
            state = prior.State;
            submission = prior.Submission;
            receipt = prior.Receipt;
            doc = doc! with { Draft = doc.Draft with { Card = doc.Draft.Card! with {
                Location = m.Location, Custodian = m.Custodian, Remarks = m.Remarks } } };
        }
        else if (action == "review")
        {
            if (prior!.State != "DRAFT") throw Error("DRAFT_REQUIRED", 409);
            var makers = await Rows(f.Book, kind).Where(x => x.Id == id && x.State == "DRAFT")
                .Select(x => x.Maker).Distinct().OrderBy(x => x).ToArrayAsync(cancel);
            if (makers.Length is 0 or > 1000 || makers.Contains(f.User)) throw Error("SEPARATION_REQUIRED", 403);
            var basis = await Basis(f, prior, nodes, cancel);
            if (Hash(new { prior.Rv, basis }) != command.Preview) throw Error("PREVIEW_STALE", 412);
            doc = doc! with { Basis = basis };
            var snapshot = new Snapshot(f.Book, id, Number(next), makers, basis, doc.Draft, prior.Rv);
            var bytes = ApprovalCanonicalV2.Bytes(snapshot);
            if (bytes.Length > 262144) throw Error("DEPENDENCY_LIMIT");
            var digest = ApprovalCanonicalV2.Digest(bytes);
            var subject = new ApprovalSubjectV2(AssetOwner, AssetBizType, f.Subject, id.ToString("D"), Number(next), digest);
            var predecessor = await f.Approval.Version(f.Book, id, null, cancel);
            request = new("oa.app/2.0", new(f.Environment.ToString("D"), Tenant), command.CommandId, Guid.NewGuid(),
                subject, basis.Policy, Guid.NewGuid().ToString("D"), predecessor?.Id, ApprovalVersion(next), f.User,
                new("IAM", f.User.ToString("D"), "1"), makers, new(AssetSnapshotSchema, Convert.ToBase64String(bytes),
                    digest, [basis.Policy.Ref]), null, command.Reason, Guid.NewGuid(), await f.Approval.Now(cancel));
            state = "SUBMITTED";
            submission = request.SubmissionId;
        }
        else if (action == "retire")
        {
            if (prior!.State != "PUBLISHED" || nodes.Any(x => x.Parent == id && !x.Retired))
                throw Error("CATEGORY_IN_USE", 409);
            state = "RETIRED";
        }
        else
        {
            if (prior!.State != "SUBMITTED" || prior.Submission != command.SubmissionId) throw Hidden();
            var frozen = await f.Approval.Submission(prior.Submission!.Value, cancel) ?? throw Hidden();
            var original = frozen.Original().Value;
            if (frozen.Ledger != f.Book || frozen.Root != id || frozen.Revision != prior.Revision ||
                original.Subject.SubjectKind != f.Subject || original.Policy != doc!.Basis?.Policy ||
                original.Scope != new ApprovalScopeV2(f.Environment.ToString("D"), Tenant)) throw Hidden();
            submission = frozen.Id;
            var fact = await f.Approval.CommittedDecision(frozen.Id, cancel);
            var withdrawn = await f.Approval.Withdrawal(frozen.Id, cancel);
            if (action == "withdraw")
            {
                if (original.StarterId != f.User) throw Hidden();
                if (withdrawn != null || fact != null) throw Error("WITHDRAW_CONFLICT", 409);
                await AssetControlGateV1.Lock(db, f.Book, cancel);
                await Withdraw(f, command, original, prior.Revision, cancel);
                state = "WITHDRAW_PENDING";
                next = prior.Revision;
                stamp = prior.Stamp;
            }
            else
            {
                if (fact == null || fact.Decision != command.DecisionId) throw Hidden();
                var envelope = fact.Original().Value;
                if (envelope.Subject != original.Subject || envelope.RoundId != original.RoundId || envelope.Policy != original.Policy
                    || envelope.ConsumerOwner != AssetOwner || envelope.Scope != original.Scope || envelope.SubmissionId != frozen.Id)
                    throw Error("SUBJECT_MISMATCH");
                var snapshot = JsonSerializer.Deserialize<Snapshot>(Convert.FromBase64String(original.Snapshot.CanonicalBytesBase64),
                    ApprovalBindingOwnerV2.Json) ?? throw Error("SUBJECT_MISMATCH");
                if (snapshot.Root != id || snapshot.Ledger != f.Book || snapshot.Revision != Number(prior.Revision) ||
                    !snapshot.Makers.SequenceEqual(original.SeparationSubjectIds) || Hash(snapshot.Draft) != Hash(doc.Draft) ||
                    Hash(snapshot.Basis) != Hash(doc.Basis)) throw Error("SUBJECT_MISMATCH");
                var previous = await f.Approval.Latest(fact.Stream, cancel);
                if (previous is { Application: "APPLIED" or "STALE" }) throw Error("ALREADY_APPLIED", 409);
                decision = fact.Decision;
                var stale = fact.Disposition == "STALE" || withdrawn != null && envelope.Decision != "WITHDRAWN";
                var blocked = !stale && envelope.Decision == "APPROVED" &&
                    ((await f.Approval.CurrentPolicy(f.Book, f.Subject, cancel))?.Reference != original.Policy ||
                      await f.Approval.BindingHead(f.Subject, cancel) != snapshot.Basis.BindingHead);
                if (blocked)
                {
                    if (previous?.Application == "BLOCKED") throw Error("APPROVAL_POLICY_STALE", 412);
                    state = "BLOCKED";
                    next = prior.Revision;
                    stamp = prior.Stamp;
                }
                else if (envelope.Decision == "APPROVED" && !stale)
                {
                    if (original.StarterId == f.User || snapshot.Makers.Contains(f.User)) throw Error("SEPARATION_REQUIRED", 403);
                    await RequireIndependent(f, envelope, cancel);
                    if (await f.Approval.BindingMode(f.Subject, cancel) != frozen.Mode) throw Error("APPROVAL_BINDING_CHANGED", 412);
                    var basis = await CurrentBasis(f, prior, nodes, cancel);
                    if (basis == null || Hash(snapshot.Basis) != Hash(basis))
                    {
                        stale = true;
                        state = "STALE";
                    }
                    else
                    {
                        uses = await Stage(f, command, basis, cancel);
                        state = kind == "category" ? "PUBLISHED" :
                            decimal.Parse(basis.Net!, CultureInfo.InvariantCulture) == decimal.Parse(basis.Residual!, CultureInfo.InvariantCulture)
                                ? "FULLY_DEPRECIATED" : "IN_USE";
                        if (kind == "card") activation = Guid.NewGuid();
                    }
                }
                else state = stale ? "STALE" : envelope.Decision is "REJECTED" or "WITHDRAWN" ? envelope.Decision
                    : throw Error("DECISION_UNPROVEN");
                await AssetControlGateV1.Lock(db, f.Book, cancel);
                var at = await f.Approval.Now(cancel);
                var reference = new ApprovalRefV2(AssetOwner, command.CommandId.ToString("D"), "1");
                var appliedState = stale ? "STALE" : blocked ? "BLOCKED" : "APPLIED";
                var effective = appliedState == "APPLIED";
                var sequence = previous == null ? 1 : checked(long.Parse(previous.ReceiptRevision, CultureInfo.InvariantCulture) + 1);
                var applied = ApprovalApplicationReceiptWireV2.Seal(new("oa.app/2.0", envelope.Scope, Guid.NewGuid(), fact.Stream,
                    Number(sequence), Guid.NewGuid(), AssetOwner, frozen.Id, fact.Instance, fact.Decision, envelope.PayloadDigest,
                    envelope.Subject, For(AssetOwner).ReceiptAction(envelope.Subject), appliedState, "ASSET_" + state,
                    effective ? at : null, f.User, null, effective ? reference : null, effective ? "1" : null, Number(next), reference,
                    previous?.ReceiptId, at, envelope.PayloadDigest));
                await f.Approval.Append(applied, cancel);
                receipt = applied.ReceiptId;
            }
        }
        var writer = await AssetControlGateV1.Lock(db, f.Book, cancel);
        if (doc == null) throw Hidden();
        if (action == "review" || uses.Count > 0)
        {
            if (doc.Basis?.Writer != writer || doc.Basis.ExpiresAt <= await f.Approval.Now(cancel))
                throw Error("PREVIEW_STALE", 412);
        }
        if (prior == null)
        {
            if (await db.AssetCards.AsNoTracking().AnyAsync(x => x.TenantId == Tenant && (x.Id == id || x.AssetNo == doc.Draft.Code), cancel)
                || await db.AssetCategories.AsNoTracking().AnyAsync(x => x.TenantId == Tenant && (x.Id == id || x.Code == doc.Draft.Code), cancel))
                throw Error("LEGACY_UNPROVEN", 409);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_asset_v1.roots(tenant_id,ledger_id,id,kind,code,category_id)
                VALUES({Tenant},{f.Book},{id},{kind},{doc.Draft.Code},{doc.Draft.Card?.CategoryId})
                """, cancel);
        }
        if (action != "withdraw" && state is not ("BLOCKED" or "PROPOSED"))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_asset_v1.revisions(tenant_id,ledger_id,root_id,revision,maker_id,rv,body,state,submission_id,receipt_id)
                VALUES({Tenant},{f.Book},{id},{next},{f.User},{stamp},{JsonSerializer.Serialize(doc)},{state},{submission},{receipt})
                """, cancel);
        if (request != null)
            await f.Approval.Add(f.Book, id, id, next, await f.Approval.BindingMode(f.Subject, cancel)
                ?? throw Error("APPROVAL_BINDING_UNAVAILABLE", 503), request, cancel);
        if (state is "PUBLISHED" or "RETIRED")
        {
            var revision = checked((nodes.Length == 0 ? 0 : nodes.Max(x => x.Tree)) + 1);
            tree = Number(revision);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_asset_v1.tree_versions(tenant_id,ledger_id,tree_revision,root_id,revision,parent_id,retired)
                VALUES({Tenant},{f.Book},{revision},{id},{next},{doc.Draft.Category!.ParentId},{state == "RETIRED"})
                """, cancel);
        }
        var refs = uses.Select(x => x.Receipt).ToArray();
        if (activation.HasValue)
            await Activate(f, id, next, activation.Value, submission!.Value, decision!.Value, receipt!.Value, doc.Basis!, refs, cancel);
        var result = new AssetResultV1(command.CommandId, kind + "/" + action, id, Number(next),
            Convert.ToBase64String(id.ToByteArray().Concat(stamp.ToByteArray()).ToArray()), state, tree, command,
            submission, decision, receipt, activation, doc.Basis, refs);
        await Persist(f, action, result, input, uses, cancel);
        return result;
    }, ct);

    private async Task RequireIndependent(Frame f, ApprovalDecisionEnvelopeV2 decision, CancellationToken ct)
    {
        var evidence = await db.Database.SqlQuery<string>($"""
            SELECT evidence_json AS "Value" FROM cp6_approval_decision_v2.decisions
            WHERE environment_id={f.Environment} AND tenant_id={Tenant} AND id={decision.DecisionId}
              AND submission_id={decision.SubmissionId} AND instance_id={decision.InstanceId}
              AND cp6_asset_approval_v1.is_committed(xmin)
            """).SingleOrDefaultAsync(ct) ?? throw Error("DECISION_UNPROVEN");
        if (ApprovalCanonicalV2.Hash(System.Text.Encoding.UTF8.GetBytes(evidence)) != decision.DecisionEvidenceDigest?.Value)
            throw Error("DECISION_UNPROVEN");
        using var proof = JsonDocument.Parse(evidence);
        var votes = proof.RootElement.GetProperty("votes").Deserialize<ApprovalVoteV2[]>(ApprovalBindingOwnerV2.Json);
        var people = votes?.Where(x => x.Approved).SelectMany(x => new[] { x.Authority.PrincipalId, x.Authority.ActualHandlerId })
            .Distinct().ToArray();
        if (people is not { Length: > 0 } || people.Contains(f.User)) throw Error("SEPARATION_REQUIRED", 403);
        foreach (var id in people)
        {
            var actor = await PostgreSqlPermissionReader.ReadAsync(db, id, ct);
            await ReadGate(actor, f.Kind, ct);
            await Require(actor, Resource(f.Kind), "review", ct);
            if (!await finance.CanUseLedgerAsync(f.Book, id, ct)) throw Hidden();
        }
    }

    private static async Task Withdraw(Frame f, AssetCommandV1 command, ApprovalSubmitCommandV2 original,
        long revision, CancellationToken ct)
    {
        var instant = await f.Approval.Now(ct);
        var reference = new ApprovalRefV2(AssetWithdrawalOwner, Guid.NewGuid().ToString("D"), "1");
        var actor = new ApprovalWithdrawalActorV2("SUBMITTER_WITHDRAWAL", command.CommandId,
            f.User, f.User, null, null, null, reference, new("IAM", command.CommandId.ToString("D"), "1"), instant);
        var withdrawal = new ApprovalWithdrawalFactV2("oa.app.withdrawal-fact/1.0", original.Scope, AssetOwner, reference, command.CommandId,
            ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(new ApprovalUserWithdrawV2(command.CommandId, command.Reason))),
            original.SubmissionId, original.Subject, original.Policy.Ref, original.BusinessSubmittedRowVersion, ApprovalVersion(-revision),
            instant, actor, command.Reason);
        await f.Approval.AddWithdrawal(new("oa.app.withdraw/2.0", original.Scope, AssetOwner, Guid.NewGuid(), Guid.NewGuid(),
            original.SubmissionId, withdrawal, ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(withdrawal))), f.User, ct);
    }

    private async Task<List<Use>> Stage(Frame f, AssetCommandV1 command, AssetBasisV1 basis, CancellationToken ct)
    {
        var uses = new List<Use>();
        await Adopt("GL_AUTO", basis.Accounts);
        if (basis.Center != null) await Adopt("COST_ATTRIBUTION", [basis.Center]);
        return uses;

        async Task Adopt(string purpose, AssetMasterV1[] refs)
        {
            var member = await masters.AssetParticipant(this, f.Context, f.Book, purpose, f.Current, async (operation, cancel) =>
            {
                var entry = await Committed(UsePrefix + f.Book.ToString("N"), operation, cancel);
                if (entry?.Actor != f.User || entry.Contract != UseContract || !entry.Objects.Contains(command.Id)) throw Hidden();
                await ReadGate(f.Actor, f.Kind, cancel);
            }, ct);
            var date = basis.Card?.EffectiveDate ?? basis.Category.EffectiveDate;
            var items = refs.Select((r, i) => new FinMasterUseItemV1(Number(i + 1), r.Version.Id, r.Version, purpose)).ToArray();
            var subject = new FinMasterUseSubjectV1(basis.Scope, $"{f.Book:N}/{f.Kind}/{command.CommandId:N}/{purpose}",
                $"{f.Book:N}/{command.Id:N}/{command.SubmissionId:N}", date, f.Ledger.Currency, purpose, items);
            var intent = await member.StageIntentAsync(subject, ct);
            var receipt = await member.EnlistAsync(intent, subject, ct);
            if (receipt.Replayed || !receipt.Items.Select(x => x.VersionRef).SequenceEqual(refs.Select(x => x.Version)))
                throw Error("MASTER_USE_CONFLICT", 409);
            uses.Add(new(member, subject, intent, receipt.ReceiptRef));
        }
    }

    private async Task Activate(Frame f, Guid root, long revision, Guid activation, Guid submission, Guid decision,
        Guid receipt, AssetBasisV1 basis, FinancialSourceRefV1[] refs, CancellationToken ct)
    {
        var card = basis.Card!;
        var original = decimal.Parse(basis.Original!, CultureInfo.InvariantCulture);
        var accumulated = decimal.Parse(basis.Accumulated!, CultureInfo.InvariantCulture);
        var residual = decimal.Parse(basis.Residual!, CultureInfo.InvariantCulture);
        var work = card.Opening?.AccumulatedWorkload is { } units ? decimal.Parse(units, CultureInfo.InvariantCulture) : (decimal?)null;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_asset_v1.activations
              (tenant_id,ledger_id,root_id,revision,id,submission_id,decision_id,receipt_id,registration,start_period,basis,master_receipts)
            VALUES({Tenant},{f.Book},{root},{revision},{activation},{submission},{decision},{receipt},{card.Registration},
              {basis.StartPeriod},{JsonSerializer.Serialize(basis)},{JsonSerializer.Serialize(refs)});
            INSERT INTO cp6_fin_asset_v1.balance_facts
              (tenant_id,ledger_id,root_id,activation_id,sequence,kind,currency,original,residual,accumulated,fulfilled,last_period,workload)
            VALUES({Tenant},{f.Book},{root},{activation},1,'OPENING',{card.Currency},{original},{residual},{accumulated},
              {card.Opening?.FulfilledPeriods ?? 0},{basis.LastPeriod},{work})
            """, ct);
    }

    private async Task Persist(Frame f, string action, AssetResultV1 result, byte[] input, List<Use> uses, CancellationToken ct)
    {
        var owner = Owner(f, action);
        var audit = new { result.OriginalRouteKey, result.Id, result.Revision, result.State, result.Intent.Reason,
            result.SubmissionId, result.DecisionId, result.ReceiptId, result.ActivationId };
        await journal.Store(owner, Contract, result.CommandId, f.User, input, result, [result.Id], audit, ct);
        if (uses.Count != 0)
        {
            var operation = Guid.NewGuid();
            await journal.Store(UsePrefix + f.Book.ToString("N"), UseContract, operation, f.User, input,
                new { Result = result, result.MasterUseReceipts }, [result.Id], audit, ct);
            foreach (var use in uses)
                await use.Member.FinalizeAsync(use.Intent, use.Subject, use.Receipt, operation, result.Id, ct);
        }
        var revision = long.Parse(result.Revision, CultureInfo.InvariantCulture);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_asset_v1.outbox(tenant_id,ledger_id,id,root_id,revision,operation_id,owner,event_kind,payload)
            VALUES({Tenant},{f.Book},{Guid.NewGuid()},{result.Id},{revision},{result.CommandId},{owner},{result.State},
                {MainOwnerOperationJournalV1.Encode(audit)})
            """, ct);
        if ((uses.Count != 0 || action == "review") && result.Basis!.ExpiresAt <= await f.Approval.Now(ct))
            throw Error("POLICY_EXPIRED", 412);
    }
}
