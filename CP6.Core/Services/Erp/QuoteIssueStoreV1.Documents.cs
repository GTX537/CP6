using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

internal sealed partial class QuoteIssueStoreV1
{
    private const string IssueOwner = "Main.Erp.QuoteIssue.v1";
    private const string IssueContract = "QTN-ISSUE/1";
    private sealed record IssueCommand(Guid Tenant, Guid Environment, Guid Actor, string Method, string Route,
        QuoteIssueAttemptV1 Attempt, string? Intent, string? Fact);
    private sealed record IssueEnvelope(Guid Version, byte[] Material, IssueCommand Command, QuoteOfferHeadersV1 Headers, byte[] Mac);
    private sealed record FileRow(Guid Actor, Guid Key, Guid Quote, long Number, Guid Plan, Guid Use, Guid Id, byte[] Original);
    internal static OrderPriceCorrectionException NotRegistered() => Invalid("DOCUMENT_NOT_REGISTERED", 409);
    private IssueCommand Command(Guid actor, QuoteIssuedV1 result) => new(Tenant, environment, actor, "POST",
        $"/api/main/v1/quotations/{result.QuoteId:D}/versions/{result.VersionNo}/issues",
        new(result.QuoteId, result.VersionNo, result.ControlTag, result.CommandKey, result.Request), null, null);

    private static byte[] IssueMac(Guid version, byte[] material, IssueCommand command) =>
        HMACSHA256.HashData(material, Encode(new { domain = IssueContract, version, command }));

    internal async Task Register(QuoteIssueManifestV1 manifest, QuoteOfferHeadersV1 headers, byte[] pdf, CancellationToken ct)
    {
        var r = manifest.Issue;
        var actor = manifest.Actor;
        var operation = Address(actor, r.CommandKey);
        var doc = Seal($"issued/{r.DocumentId:D}", manifest);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quote_v1.issued_documents(tenant_id,environment_id,actor_id,command_key,quote_id,version_no,
                revision,document_id,plan_id,use_key,original,payload)
            VALUES({Tenant},{environment},{actor},{r.CommandKey},{r.QuoteId},{r.VersionNo},2,{r.DocumentId},
                {r.Request.PlanId},{manifest.UseKey},{doc},{pdf})
            """, ct);
        var command = Command(actor, r);
        var version = Guid.NewGuid();
        var material = RandomNumberGenerator.GetBytes(32);
        try
        {
            var input = new IssueEnvelope(version, material, command, headers, IssueMac(version, material, command));
            var reply = new Protected(Seal($"issue-result/{operation:D}", r));
            await new MainOwnerOperationJournalV1(db).Store(IssueOwner, IssueContract, operation, actor,
                Seal($"issue-command/{operation:D}", input), reply, [r.QuoteId, environment, r.DocumentId, manifest.UseKey],
                new { action = "ISSUE", r.Status, r.VersionNo, r.CommandKey, r.DocumentId, manifest.UseKey, version,
                    manifest.ReceiptHash, manifest.EvidenceDigest, digest = FormalQuoteRulesV1.Digest(reply) }, ct);
        }
        finally { CryptographicOperations.ZeroMemory(material); }
    }

    internal async Task<QuoteIssuedV1?> OriginalIssue(Guid actor, Guid key, CancellationToken ct, bool ownWrite = false)
    {
        var operation = Address(actor, key);
        var journal = new MainOwnerOperationJournalV1(db);
        var row = ownWrite ? await journal.Read(IssueOwner, operation, ct) : await journal.ReadCommitted(IssueOwner, operation, ct);
        if (row == null) return null;
        if (row.Actor != actor || row.Objects.Length != 4 || row.Objects[1] != environment) throw Missing();
        if (row.State != "COMMITTED" || row.Contract != IssueContract || row.Input == null ||
            row.Digest != MainOwnerOperationJournalV1.Digest(row.Input)) throw Corrupt();
        var input = Open<IssueEnvelope>($"issue-command/{operation:D}", row.Input);
        try
        {
            var payload = JsonSerializer.Deserialize<Protected>(row.Result) ?? throw Corrupt();
            var result = Open<QuoteIssuedV1>($"issue-result/{operation:D}", payload.Bytes);
            var (received, tag) = FormalQuoteOwnerV1.DocumentHeaders(input.Headers);
            if (received != key || tag != result.ControlTag || input.Version == Guid.Empty || input.Material.Length != 32 ||
                !CryptographicOperations.FixedTimeEquals(input.Mac, IssueMac(input.Version, input.Material, input.Command)) ||
                input.Command != Command(actor, result) || result.CommandKey != key || result.QuoteId != row.Objects[0] ||
                result.DocumentId != row.Objects[2] || result.Status != "ISSUED" || row.Objects[3] == Guid.Empty) throw Corrupt();
            return result;
        }
        catch (JsonException) { throw Corrupt(); }
        finally { CryptographicOperations.ZeroMemory(input.Material); }
    }

    internal async Task<QuoteIssueManifestV1?> Manifest(Guid root, Guid? document, long? version, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<FileRow>($"""
            SELECT actor_id AS "Actor", command_key AS "Key",quote_id AS "Quote",version_no AS "Number",
                   plan_id AS "Plan",use_key AS "Use",document_id AS "Id",original AS "Original"
            FROM cp6_quote_v1.issued_documents WHERE tenant_id={Tenant} AND environment_id={environment}
              AND quote_id={root} AND ({document.HasValue}=false OR document_id={document.GetValueOrDefault()})
              AND ({version.HasValue}=false OR version_no={version.GetValueOrDefault()})
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var m = Open<QuoteIssueManifestV1>($"issued/{row.Id:D}", row.Original);
        var r = m.Issue;
        var p = m.Plan;
        var d = m.Document;
        if (m.Tenant != Tenant || m.Environment != environment || m.Actor != row.Actor || m.UseKey != row.Use ||
            r.DocumentId != row.Id || r.CommandKey != row.Key || r.QuoteId != row.Quote || r.VersionNo != row.Number ||
            r.Status != "ISSUED" || r.ControlTag != ControlTag(root, row.Number, 1) || r.IssuedTag != ControlTag(root, row.Number, 2) ||
            p.PlanId != row.Plan || p.ControlTag != r.ControlTag || p.QuoteId != root || p.VersionNo != row.Number ||
            p.Request.Template.TemplateDigest != FormalQuoteRulesV1.Digest(m.Template) || p.Request.SubmitEstimate ||
            r.Request.MappingRenewalId == Guid.Empty ||
            r.Request != new QuoteIssueInputV1(row.Plan, p.Request.Template, p.Sha256, p.ByteLength, r.Request.MappingRenewalId) ||
            d.DocumentId != r.DocumentId || d.QuoteId != root || d.VersionNo != row.Number || d.IssuedAt != r.IssuedAt ||
            d.ByteLength != p.ByteLength || d.Sha256 != p.Sha256 || !Hash(m.SealDigest) || !Hash(m.EvidenceDigest))
            throw Corrupt();
        return m;
    }

    internal async Task<byte[]> Download(QuotePublicDocumentV1 document, CancellationToken ct)
    {
        var payload = await db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_quote_v1.issued_documents
            WHERE tenant_id={Tenant} AND environment_id={environment} AND document_id={document.DocumentId}
              AND quote_id={document.QuoteId} AND version_no={document.VersionNo}
            """).SingleOrDefaultAsync(ct);
        if (payload == null || payload.Length != document.ByteLength || QuotePdfV1.Sha(payload) != document.Sha256)
            throw Invalid("UNAVAILABLE", 503);
        return payload;
    }

    internal async Task VerifyIssue(QuoteIssueManifestV1 manifest, CancellationToken ct)
    {
        var i = manifest.Issue;
        var actual = await Manifest(i.QuoteId, i.DocumentId, i.VersionNo, ct) ?? throw NotRegistered();
        if (FormalQuoteRulesV1.Digest(actual) != FormalQuoteRulesV1.Digest(manifest) ||
            await OriginalIssue(manifest.Actor, i.CommandKey, ct, ownWrite: true) != i ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_quote_v1.document_plans p
                JOIN cp6_quote_v1.issued_documents d USING(tenant_id,plan_id)
                JOIN cp6_main_owner_v1.operations o ON o.tenant_id=d.tenant_id
                  AND o.owner={IssueOwner} AND o.operation_id={Address(manifest.Actor, i.CommandKey)}
                WHERE p.tenant_id={Tenant} AND p.plan_id={i.Request.PlanId} AND p.state='REFERENCED'
                  AND p.environment_id={environment} AND p.actor_id={manifest.Actor} AND p.quote_id={i.QuoteId}
                  AND p.version_no={i.VersionNo} AND p.revision=1 AND p.command_key={manifest.Plan.CommandKey}
                  AND p.byte_length={i.Request.ByteLength} AND p.sha256={i.Request.Sha256}
                  AND p.expires_at={manifest.Plan.ExpiresAt} AND p.payload=d.payload
                  AND o.audit_json->>'action'='ISSUE' AND o.audit_json->>'ReceiptHash'={manifest.ReceiptHash}
                  AND o.audit_json->>'EvidenceDigest'={manifest.EvidenceDigest}
                  AND o.audit_json->>'UseKey'={manifest.UseKey.ToString("D")}
                  AND o.audit_json->>'DocumentId'={i.DocumentId.ToString("D")}) AS "Value"
                """).SingleAsync(ct)) throw Corrupt();
        await Download(actual.Document, ct);
    }
}
