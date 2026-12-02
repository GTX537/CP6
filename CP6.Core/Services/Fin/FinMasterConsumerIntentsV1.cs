using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

/// <summary>消费方用自己的业务上下文提供进程内意图端口。登记按实现类型和具体用途解析。</summary>
public interface IFinMasterUseConsumerV1
{
    FinMasterConsumerIntentsV1 UseIntents { get; }
}

public sealed class FinMasterConsumerIntentsV1(CP6Context ownerDb)
{
    internal sealed record IntentRow(string Body, string Subject);

    internal void RequireNative(NpgsqlTransaction outer, Guid tenant)
    {
        if (ownerDb.CurrentTenantId != tenant || !ReferenceEquals(outer,FinMasterUseParticipantV1.Native(ownerDb)))
            throw Error("DIFFERENT_OUTER_TRANSACTION",409);
    }

    internal async Task<bool> StageInUow(NpgsqlTransaction outer, Guid tenant, Guid ledger, Guid actor,
        FinMasterRegistrationV1 registration, Guid id, FinMasterUseSubjectV1 subject, string body, string canonical,
        CancellationToken ct)
    {
        RequireNative(outer,tenant);
        // 两个唯一约束可分别遇到在途事务，先无等待占用相同的业务键，避免 INSERT 等待未提交的索引项。
        var prefix = $"cp6-fin-use/v1/{tenant:N}/{registration.ConsumerOwner}/";
        foreach (var key in new[] { prefix+"use/"+subject.UseKey, prefix+"effect/"+subject.Purpose+"/"+subject.BusinessEffectKey })
            if (!await ownerDb.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({key},0)) AS \"Value\"")
                .SingleAsync(ct)) throw Error("TECHNICAL_RETRY",503);
        var inserted = await ownerDb.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.use_intents
                (tenant_id,ledger_id,id,actor_id,registration_id,consumer_owner,use_key,effect_key,purpose,body,subject)
            VALUES ({tenant},{ledger},{id},{actor},{registration.Id},{registration.ConsumerOwner},{subject.UseKey},
                {subject.BusinessEffectKey},{subject.Purpose},{body},{canonical}) ON CONFLICT DO NOTHING
            """,ct);
        return inserted == 1;
    }

    internal async Task<IntentRow> ReadInUow(NpgsqlTransaction outer, Guid tenant, Guid ledger, Guid actor,
        Guid registration, Guid id, CancellationToken ct)
    {
        RequireNative(outer,tenant);
        return await ownerDb.Database.SqlQuery<IntentRow>($"""
            SELECT body AS "Body", subject AS "Subject" FROM cp6_fin_gl_v1.use_intents
            WHERE tenant_id={tenant} AND ledger_id={ledger} AND id={id} AND actor_id={actor}
                AND registration_id={registration} AND uow=pg_current_xact_id()
            """).SingleOrDefaultAsync(ct) ?? throw Error("DIFFERENT_OUTER_TRANSACTION",409);
    }
}
