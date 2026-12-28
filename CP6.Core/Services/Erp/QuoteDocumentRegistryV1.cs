using System.Security.Cryptography;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

internal sealed record QuotePreviewCommandV1(Guid Tenant, Guid Actor, Guid Key, string Method, string Route,
    Guid QuoteId, long VersionNo, string IfMatch, string? Intent, string? Fact, QuotePreviewInputV1 Body);

internal sealed class QuoteDocumentRegistryV1(CP6Context db, Guid environment, QuoteIssueStoreV1 vault)
{
    private Guid Tenant => db.CurrentTenantId;
    private sealed record Original(QuotePreviewCommandV1 Command, QuoteOfferHeadersV1 Headers, byte[] Material, byte[] Mac,
        QuotePreviewV1 Plan, QuoteTemplateSpecV1 Spec, string SealDigest, long Revision);
    private sealed record Row(Guid EnvironmentId, Guid Actor, Guid Key, Guid Quote, long Number, long Revision,
        Guid? Previous, byte[] Original, int Length, string Sha, DateTimeOffset Expires, string State, byte[]? Payload);

    private static OrderPriceCorrectionException Corrupt() => Invalid("QUOTE_PREVIEW_CORRUPT", 503);
    private static byte[] Fingerprint(byte[] material, QuotePreviewCommandV1 command) =>
        HMACSHA256.HashData(material, Encode(new { contract = "QTN-PREVIEW/1", command }));

    internal sealed record Location(Guid PlanId, Guid EnvironmentId, Guid QuoteId, long VersionNo);

    internal static Task<Location?> Find(CP6Context context, Guid actor, Guid key, CancellationToken ct) =>
        context.Database.SqlQuery<Location>($"""
            SELECT plan_id AS "PlanId", environment_id AS "EnvironmentId", quote_id AS "QuoteId", version_no AS "VersionNo"
            FROM cp6_quote_v1.document_plans
            WHERE tenant_id={context.CurrentTenantId} AND actor_id={actor} AND command_key={key}
            """).SingleOrDefaultAsync(ct);

    internal Task<Guid?> Latest(Guid actor, Guid root, long number, CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>($"""
            SELECT p.plan_id AS "Value" FROM cp6_quote_v1.document_plans p
            WHERE p.tenant_id={Tenant} AND p.environment_id={environment} AND p.actor_id={actor}
              AND p.quote_id={root} AND p.version_no={number}
              AND NOT EXISTS (SELECT FROM cp6_quote_v1.document_plans newer WHERE newer.tenant_id=p.tenant_id
                AND newer.environment_id=p.environment_id AND newer.actor_id=p.actor_id AND newer.quote_id=p.quote_id
                AND newer.version_no=p.version_no AND newer.previous_plan_id=p.plan_id)
            """).SingleOrDefaultAsync(ct);

    private static async Task Hold(CP6Context context, Guid plan, CancellationToken ct)
    {
        if (context.Database.CurrentTransaction == null) throw Invalid("QUOTE_TRANSACTION_MISMATCH", 503);
        await OwnerAdmissionLocksV1.Hold(context, $"quote-document/{context.CurrentTenantId:D}/{plan:D}",
            () => context.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT plan_id FROM cp6_quote_v1.document_plans
                WHERE tenant_id={context.CurrentTenantId} AND plan_id={plan} FOR UPDATE
                """, ct), ct);
    }

    // 仅作字节复核。签发还须在同一行锁内核实受保护的计划及当前版。
    internal static async Task<byte[]?> HoldUsable(CP6Context context, Guid plan, CancellationToken ct)
    {
        await Hold(context, plan, ct);
        var row = await context.Database.SqlQuery<Bytes>($"""
            SELECT payload AS "Payload",byte_length AS "Length",sha256 AS "Sha"
            FROM cp6_quote_v1.document_plans WHERE tenant_id={context.CurrentTenantId} AND plan_id={plan}
              AND state='STAGED' AND expires_at>clock_timestamp()
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        VerifyBytes(row.Payload, row.Length, row.Sha);
        return row.Payload;
    }

    private sealed record Bytes(byte[] Payload, int Length, string Sha);
    private static void VerifyBytes(byte[]? bytes, int length, string sha)
    {
        if (bytes == null || bytes.Length != length || QuotePdfV1.Sha(bytes) != sha) throw Corrupt();
    }

    internal async Task<QuotePreviewCheckV1> Read(Guid plan, Guid actor, Guid root, long number, string digest,
        QuotePreviewCommandV1? command, CancellationToken ct, QuoteControlV1? expected = null)
    {
        await Hold(db, plan, ct);
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT environment_id AS "EnvironmentId",actor_id AS "Actor",command_key AS "Key",quote_id AS "Quote",
              version_no AS "Number",revision AS "Revision",previous_plan_id AS "Previous",original AS "Original",
              byte_length AS "Length",sha256 AS "Sha",expires_at AS "Expires",state AS "State",payload AS "Payload"
            FROM cp6_quote_v1.document_plans WHERE tenant_id={Tenant} AND plan_id={plan}
            """).SingleOrDefaultAsync(ct) ?? throw Corrupt();
        if (row.Actor != actor || row.EnvironmentId != environment || row.Quote != root || row.Number != number)
            throw Missing();
        var record = vault.Open<Original>($"preview/{plan:D}", row.Original);
        try
        {
            var p = record.Plan;
            var c = record.Command;
            if (record.Material.Length != 32 || !CryptographicOperations.FixedTimeEquals(record.Mac, Fingerprint(record.Material, c)) ||
                c.Actor != actor || c.Key != row.Key || c.Tenant != Tenant || c.QuoteId != root || c.VersionNo != number ||
                p.PlanId != plan || p.QuoteId != root || p.VersionNo != number || p.CommandKey != row.Key ||
                p.ControlTag != c.IfMatch || p.Request != c.Body || p.Request.PreviousPlanId != row.Previous ||
                record.SealDigest != digest || record.Revision != row.Revision || p.Request.Template.TemplateDigest != FormalQuoteRulesV1.Digest(record.Spec) ||
                p.ExpiresAt != row.Expires || p.Sha256 != row.Sha || p.ByteLength != row.Length) throw Corrupt();
            if (expected != null && (expected.Revision != row.Revision || expected.ETag != p.ControlTag ||
                c.Method != "POST" || c.Route != $"/api/main/v1/quotations/{root:D}/versions/{number}/issue-preview" ||
                c.Intent != null || c.Fact != null || c.Body.SubmitEstimate || p.DocumentType != "QUOTATION" ||
                c.Body.Template.TemplateId != record.Spec.TemplateId || c.Body.Template.Version != record.Spec.Version ||
                c.Body.Template.Locale != record.Spec.Locale)) throw Corrupt();
            if (command != null && command != c) throw Invalid("COMMAND_KEY_REUSED", 409);
            if (row.State != "STAGED" || row.Expires <= await db.Database.SqlQueryRaw<DateTimeOffset>(
                """SELECT clock_timestamp() AS "Value" """).SingleAsync(ct)) return new("EXPIRED", p);
            VerifyBytes(row.Payload, row.Length, row.Sha);
            return new("REGISTERED", p);
        }
        finally { CryptographicOperations.ZeroMemory(record.Material); }
    }

    // 原号核对只读本人的固定期限。清理仅释放字节，不删除期限，也不在报价根之前获取计划行锁。
    internal Task<bool> PastIssueGrace(Guid actor, QuoteControlV1 control, QuoteIssueInputV1 input,
        DateTimeOffset at, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.document_plans
              WHERE tenant_id={Tenant} AND environment_id={environment} AND actor_id={actor}
                AND quote_id={control.QuoteId} AND version_no={control.VersionNo} AND revision={control.Revision}
                AND plan_id={input.PlanId} AND sha256={input.Sha256} AND byte_length={input.ByteLength}
                AND expires_at <= {at.AddMinutes(-1)}) AS "Value"
            """).SingleAsync(ct);

    internal async Task<(QuotePreviewV1 Plan, byte[] Bytes)> ForIssue(Guid actor, QuoteControlV1 control,
        QuoteIssueInputV1 request, CancellationToken ct)
    {
        var id = request.PlanId;
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.document_plans WHERE tenant_id={Tenant} AND environment_id={environment}
            AND actor_id={actor} AND plan_id={id} AND quote_id={control.QuoteId} AND version_no={control.VersionNo}) AS "Value"
            """).SingleAsync(ct)) throw Missing();
        var result = await Read(id, actor, control.QuoteId, control.VersionNo, control.Digest, null, ct, control);
        if (result is not { Knowledge: "REGISTERED", Plan: { } plan }) throw Invalid("QUOTE_PREVIEW_EXPIRED", 409);
        if (plan.Request.Template != request.Template || plan.Sha256 != request.Sha256 || plan.ByteLength != request.ByteLength ||
            await Latest(actor, control.QuoteId, control.VersionNo, ct) != id) throw Invalid("QUOTE_PREVIEW_CHANGED", 409);
        var pdf = await HoldUsable(db, id, ct) ?? throw Invalid("QUOTE_PREVIEW_EXPIRED", 409);
        VerifyBytes(pdf, plan.ByteLength, plan.Sha256);
        return (plan, pdf);
    }

    internal async Task Reference(QuotePreviewV1 plan, CancellationToken ct)
    {
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.document_plans SET state='REFERENCED'
            WHERE tenant_id={Tenant} AND environment_id={environment} AND plan_id={plan.PlanId}
              AND state='STAGED' AND expires_at>clock_timestamp() AND byte_length={plan.ByteLength} AND sha256={plan.Sha256}
            """, ct) != 1) throw Invalid("QUOTE_PREVIEW_EXPIRED", 409);
    }

    internal async Task<QuotePreviewCheckV1> Stage(QuotePreviewCommandV1 command, QuoteOfferHeadersV1 headers,
        QuoteControlV1 control, QuoteTemplateSpecV1 spec, byte[] pdf, DateTimeOffset expires, CancellationToken ct)
    {
        var plan = Guid.NewGuid();
        var result = new QuotePreviewV1(command.QuoteId, command.VersionNo, control.ETag, command.Key, command.Body,
            plan, "QUOTATION", pdf.Length, QuotePdfV1.Sha(pdf), expires.AddTicks(-(expires.Ticks % 10)));
        var material = RandomNumberGenerator.GetBytes(32);
        byte[] original;
        try
        {
            original = vault.Seal($"preview/{plan:D}", new Original(command, headers, material, Fingerprint(material, command),
                result, spec, control.Digest, control.Revision));
        }
        finally { CryptographicOperations.ZeroMemory(material); }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quote_v1.document_plans(tenant_id,environment_id,actor_id,command_key,plan_id,quote_id,
                version_no,revision,previous_plan_id,original,byte_length,sha256,expires_at,payload)
            VALUES({Tenant},{environment},{command.Actor},{command.Key},{plan},{command.QuoteId},{command.VersionNo},
                {control.Revision},{command.Body.PreviousPlanId},{original},{pdf.Length},{result.Sha256},{result.ExpiresAt},{pdf})
            """, ct);
        var verified = await Read(plan, command.Actor, command.QuoteId, command.VersionNo, control.Digest, command, ct);
        if (verified.Knowledge != "REGISTERED" || verified.Plan != result) throw Corrupt();
        return verified;
    }

    // 显式维护以单条 SQL 取得稳定行，等待后重新核对状态。只释放字节，保留原编号和不可变审计。
    internal Task<int> Clean(int limit, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH candidates AS (
              SELECT plan_id FROM cp6_quote_v1.document_plans
              WHERE tenant_id={Tenant} AND environment_id={environment} AND state='STAGED' AND expires_at<=clock_timestamp()
              ORDER BY expires_at,plan_id LIMIT {limit} FOR UPDATE
            )
            UPDATE cp6_quote_v1.document_plans p SET state='CLEARED',payload=NULL FROM candidates c
            WHERE p.tenant_id={Tenant} AND p.environment_id={environment} AND p.plan_id=c.plan_id
              AND p.state='STAGED' AND p.expires_at<=clock_timestamp()
            """, ct);
}
