using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;
using static CP6.Core.Services.Fin.CreditBookingStoreV1;

namespace CP6.Core.Services.Fin;

public sealed partial class CreditExposureOwnerV1
{
    private sealed record Epoch(Guid Ledger, long Number, string State, string Manifest, DateTimeOffset Deadline, Guid Operation, long Effects);

    public Task<CreditWriteResultV1> CutoverAsync(Guid context, string step, CreditAdminV1 command, string? etag,
        CancellationToken ct)
    {
        if (step is not ("prepare" or "activate" or "rollback") || command.PartnerId == Guid.Empty)
            throw Error("CREDIT_CUTOVER_INVALID", 400);
        RequireAction(command.Action);
        return Write(context, AdminRoute + "/" + step, command.CommandId, command, etag, AdminAction,
            (_, _, _) => Task.FromResult(new Intent(command.PartnerId, null, command.Action)), async (s, token) =>
            {
                var manifest = CreditExposureDirectoryV1.Manifest(s.Sales, s.Cut.Directory);
                var tenant = db.CurrentTenantId;
                var partner = s.Partner.Id;
                var prior = await db.Database.SqlQuery<Epoch>($"""
                    SELECT ledger_id AS "Ledger",epoch AS "Number",state AS "State",manifest_digest AS "Manifest",
                        deadline AS "Deadline", operation_id AS "Operation",effect_count AS "Effects"
                    FROM cp6_fin_credit_v1.writer_epochs WHERE tenant_id={tenant} AND partner_id={partner} FOR UPDATE
                    """).SingleOrDefaultAsync(token);
                if (prior is not null && prior.Ledger != s.Ledger) throw GlSourceWireV1.Hidden();
                if (step == "rollback" && (prior is not { State: "ACTIVE", Effects: 0 } || prior.Deadline <= clock.GetUtcNow()
                    || await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT FROM cp6_fin_credit_v1.booking_events e
                        WHERE tenant_id={tenant} AND ledger_id={s.Ledger} AND partner_id={partner} AND kind<>'ADMIN'
                          AND revision>(SELECT revision FROM cp6_fin_credit_v1.booking_events
                            WHERE tenant_id={tenant} AND operation_id={prior.Operation})) AS "Value"
                        """).SingleAsync(token))) throw Error("CUTOVER_ROLLBACK_FORBIDDEN", 409);
                if (s.Cut.View.Completeness != "COMPLETE" || manifest.State != "ADOPTED"
                    || manifest.FullyAdoptedOrderCount != manifest.DistinctLegacyOrderCount || manifest.UnknownEntryCount != 0
                    || manifest.ExposureEntryCount != manifest.AdoptedExposureEntryCount || Active(s).Length != 0)
                    throw Error("CREDIT_ADOPTION_INCOMPLETE", 409);
                var fingerprint = Digest("FIN-CREDIT/1/MANIFEST", new { manifest, s.Policy.Digest, s.Cut.View.Frontiers,
                    s.Cut.Ar!.CertificateId, s.Cut.Ar.Cut.CommitSequence, s.Partner.Key });
                var epoch = checked((prior?.Number ?? 0) + 1);
                var state = step switch { "prepare" => "PREPARED", "activate" => "ACTIVE", _ => "ROLLED_BACK" };
                DateTimeOffset deadline;
                if (step == "prepare")
                {
                    if (prior is not (null or { State: "ROLLED_BACK" })) throw Error("CUTOVER_CONFLICT", 409);
                    if (!Utc(command.Deadline, out deadline) || deadline <= clock.GetUtcNow()) throw Error("CUTOVER_DEADLINE_INVALID", 400);
                }
                else
                {
                    if (prior is null || step == "activate" && prior.State != "PREPARED" || command.Deadline is not null)
                        throw Error("CUTOVER_CONFLICT", 409);
                    var saved = await bookings.Find(s.Ledger, prior.Operation, "command", token) ?? throw GlSourceWireV1.Hidden();
                    Match(etag, saved.Result.Cutover!.ETag);
                    if (prior.Manifest != fingerprint) throw Error("CREDIT_MANIFEST_CHANGED", 412);
                    deadline = prior.Deadline;
                }

                if (step == "activate")
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE cp6_fin_credit_v1.writer_epochs SET state='ACTIVATING'
                        WHERE tenant_id={tenant} AND partner_id={partner} AND state='PREPARED'
                        """, token);
                if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_fin_credit_v1.writer_epochs AS w
                        (tenant_id,partner_id,ledger_id,customer_key,epoch,state,manifest_digest,deadline,operation_id)
                    VALUES ({tenant},{partner},{s.Ledger},{s.Partner.Key},{epoch},{state},{fingerprint},{deadline},{s.Operation})
                    ON CONFLICT (tenant_id,partner_id) DO UPDATE SET epoch=EXCLUDED.epoch,state=EXCLUDED.state,
                        manifest_digest=EXCLUDED.manifest_digest,deadline=EXCLUDED.deadline,operation_id=EXCLUDED.operation_id
                    WHERE w.epoch=EXCLUDED.epoch-1 AND w.ledger_id=EXCLUDED.ledger_id AND w.customer_key=EXCLUDED.customer_key
                    """, token) != 1) throw Error("CUTOVER_CONFLICT", 409);
                var guard = new CreditCutoverV1(partner, state, RevisionText(epoch), fingerprint, UtcText(deadline),
                    Tag("CG1", partner, RevisionText(epoch), new { s.Ledger, state, fingerprint, deadline }));
                return await Save(s, state, token, admin: guard, kind: "ADMIN");
            }, ct);
    }
}
