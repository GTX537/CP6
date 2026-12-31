using Dapper;
using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.CrmIdentity;
using CP6.Core.Services.Platform;
using System.Data.Common;

namespace CP6.WebApi.Services;

public sealed class CrmOidcGrant
{
    public Guid Id { get; set; }
    public string CodeHash { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string RedirectUri { get; set; } = "";
    public string Challenge { get; set; } = "";
    public string Nonce { get; set; } = "";
    public Guid SubjectId { get; set; }
    public Guid OrganizationId { get; set; }
    public string SourceJti { get; set; } = "";
    public string SourceRefreshHash { get; set; } = "";
    public string SecurityStamp { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime SourceExpiresAtUtc { get; set; }
    public DateTime AccessExpiresAtUtc { get; set; }
    public bool Consumed { get; set; }
    public bool Revoked { get; set; }
}

public sealed class CrmOidcLogout
{
    public string TicketHash { get; set; } = "";
    public Guid GrantId { get; set; }
    public string RedirectUri { get; set; } = "";
    public DateTime ExpiresAtUtc { get; set; }
}

public interface ICrmOidcGrantStore
{
    Task SaveAsync(CrmOidcGrant grant);
    Task<CrmOidcGrant?> ConsumeAsync(string hash, string clientId, string redirectUri, string challenge);
    Task<CrmOidcGrant?> FindSessionAsync(Guid id);
    Task RevokeAsync(Guid id);
    Task<CrmOidcGrant?> FindForLogoutAsync(Guid id);
    Task RevokeSourceFamilyAsync(CrmOidcGrant grant);
    Task SaveLogoutAsync(CrmOidcLogout ticket);
    Task<CrmOidcLogout?> ConsumeLogoutAsync(string hash);
}

/// <summary>Durable cross-replica one-use codes. All bindings participate in the atomic SQL update.</summary>
public sealed partial class SqlCrmOidcGrantStore : ICrmOidcGrantStore
{
    private readonly DatabaseOptions _database;
    private readonly DatabaseConnectionFactory _connections;
    private readonly string _connectionString;
    private readonly CrmIdentityRuntime? _identity;
    private readonly CrmInquiryTenantPauseV1? _storeFence;
    private bool IsPostgreSql => _database.Provider == DatabaseProvider.PostgreSql;

    public SqlCrmOidcGrantStore(DatabaseOptions database, string connectionString, CrmIdentityRuntime? identity = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        if (!IsPostgreSql)
            throw new InvalidOperationException("授权存储要求使用 PostgreSQL 连接。");
        _connections = new(database);
        _connectionString = connectionString;
        _identity = identity;
        _storeFence = identity?.InquiryFence;
    }

    public SqlCrmOidcGrantStore(string connectionString, CrmIdentityRuntime? identity = null)
        : this(new(DatabaseProvider.PostgreSql), connectionString, identity) { }

    public Task SaveAsync(CrmOidcGrant grant) => SavePostgreSqlGrantAsync(grant);

    public async Task<CrmOidcGrant?> ConsumeAsync(string hash, string clientId, string redirectUri, string challenge)
    {
        await using var db = _connections.Create(_connectionString);
        // 回调地址按原始文本精确比较，包括尾部空格。
        return await db.QuerySingleOrDefaultAsync<CrmOidcGrant>("""
            UPDATE public."CrmOidcGrant" SET "Consumed"=true
            WHERE "CodeHash"=CAST(@hash AS bpchar) AND "ClientId"=CAST(@clientId AS bpchar)
              AND convert_from(pg_catalog.bpcharsend("RedirectUri"),'UTF8') COLLATE "C"=CAST(@redirectUri AS text) COLLATE "C"
              AND "Challenge"=CAST(@challenge AS bpchar)
              AND NOT "Consumed" AND NOT "Revoked"
              AND "ExpiresAtUtc">clock_timestamp() AND "SourceExpiresAtUtc">clock_timestamp()
            RETURNING *
            """, new { hash, clientId, redirectUri, challenge });
    }
    public async Task<CrmOidcGrant?> FindSessionAsync(Guid id)
    {
        await using var db = _connections.Create(_connectionString);
        return await db.QuerySingleOrDefaultAsync<CrmOidcGrant>("""
            SELECT * FROM public."CrmOidcGrant" WHERE "Id"=@id AND "Consumed" AND NOT "Revoked"
              AND "AccessExpiresAtUtc">clock_timestamp() AND "SourceExpiresAtUtc">clock_timestamp()
            """, new { id });
    }
    public async Task RevokeAsync(Guid id)
    {
        await using var db = _connections.Create(_connectionString);
        await db.OpenAsync();
        await using var transaction = await db.BeginTransactionAsync();
        var grants = await db.QueryAsync<CrmOidcGrant>(
            "UPDATE public.\"CrmOidcGrant\" SET \"Revoked\"=true WHERE \"Id\"=@id AND NOT \"Revoked\" RETURNING *", new { id }, transaction);
        await AppendRevocationsAsync(db, transaction, grants);
        await transaction.CommitAsync();
    }

    public async Task<CrmOidcGrant?> FindForLogoutAsync(Guid id)
    {
        await using var db = _connections.Create(_connectionString);
        return await db.QuerySingleOrDefaultAsync<CrmOidcGrant>(
            "SELECT * FROM public.\"CrmOidcGrant\" WHERE \"Id\"=@id AND \"Consumed\" AND \"AccessExpiresAtUtc\">clock_timestamp()-INTERVAL '24 hours'", new { id });
    }

    public async Task RevokeSourceFamilyAsync(CrmOidcGrant grant)
    {
        if (RequiresNativeFamilyLogout(grant.OrganizationId))
            throw new CrmOidcFamilyLogoutUnavailableException();

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await RevokeSourceFamilyOnceAsync(grant);
                return;
            }
            catch (Exception exception) when (attempt < 2
                && DatabaseFailureClassifier.Classify(exception).CanRetryTransaction)
            {
                // 等待行锁后快照可能过期。用新连接重试整笔操作，不在原事务中重试单条语句。
            }
        }
    }

    private async Task RevokeSourceFamilyOnceAsync(CrmOidcGrant grant)
    {
        await using var db = _connections.Create(_connectionString);
        await db.OpenAsync();
        // The token-to-family association is immutable. Resolve it without locking a refresh row.
        var familyId = await db.QuerySingleOrDefaultAsync<Guid?>("""
            SELECT "BrowserSessionId" FROM public."Sys_RefreshTokens"
            WHERE "TokenHash"=CAST(@SourceRefreshHash AS bpchar) AND "UserId"=@SubjectId
              AND "TenantId"=@OrganizationId AND "ClientKind"=CAST('Web' AS bpchar)
            """, grant);
        if (familyId == null) throw new InvalidOperationException("Missing original browser authentication family.");
        await using var transaction = await db.BeginTransactionAsync(IsolationLevel.Serializable);
        try
        {
            // Match refresh: authentication root, then family row, then refresh rows.
            await db.ExecuteScalarAsync<long>("SELECT cp6_authentication_v1.acquire()", transaction: transaction);
            var boundFamily = await db.QuerySingleOrDefaultAsync<Guid?>("""
                SELECT "Id" FROM public."Sys_BrowserSessions"
                WHERE "Id"=@familyId AND "UserId"=@SubjectId AND "TenantId"=@OrganizationId
                FOR UPDATE
                """, new { familyId, grant.SubjectId, grant.OrganizationId }, transaction);
            if (boundFamily == null) throw new InvalidOperationException("Invalid original browser authentication family.");
            if (await db.ExecuteScalarAsync<bool>("""
                SELECT EXISTS(SELECT 1 FROM cp6_authentication_v1.crm_oidc_family_logouts_v1
                WHERE tenant_id=@OrganizationId AND family_id=@familyId AND completed_at_utc IS NULL)
                """, new { familyId, grant.OrganizationId }, transaction)) throw new CrmOidcFamilyLogoutUnavailableException();
            await db.ExecuteAsync("""
                UPDATE public."Sys_BrowserSessions"
                SET "LoggedOutAtUtc"=COALESCE("LoggedOutAtUtc",clock_timestamp()) WHERE "Id"=@familyId;
                UPDATE public."Sys_RefreshTokens" SET "RevokedAt"=COALESCE("RevokedAt",clock_timestamp()::timestamp)
                WHERE "BrowserSessionId"=@familyId AND "UserId"=@SubjectId AND "TenantId"=@OrganizationId;
                """, new { familyId, grant.SubjectId, grant.OrganizationId }, transaction);
            var revoked = await db.QueryAsync<CrmOidcGrant>("""
                UPDATE public."CrmOidcGrant" g SET "Revoked"=true
                FROM public."Sys_RefreshTokens" r
                WHERE g."SourceRefreshHash"=r."TokenHash" COLLATE "C"
                    AND r."BrowserSessionId"=@familyId AND r."UserId"=@SubjectId AND r."TenantId"=@OrganizationId
                    AND g."SubjectId"=@SubjectId AND g."OrganizationId"=@OrganizationId AND NOT g."Revoked"
                RETURNING g.*;
                """, new { familyId, grant.SubjectId, grant.OrganizationId }, transaction);
            await AppendRevocationsAsync(db, transaction, revoked);
            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    private async Task AppendRevocationsAsync(DbConnection connection, DbTransaction transaction, IEnumerable<CrmOidcGrant> revoked)
    {
        if (_identity is null) return;
        await using var context = await DatabaseSharedContext.CreateAsync<CP6Context>(_database,
            connection, transaction, DatabaseContextKind.Core, options => new(options));
        var writer = new IdentitySnapshotWriter(context, _identity);
        foreach (var grant in revoked.OrderBy(x => x.OrganizationId).ThenBy(x => x.Id))
            await writer.RevokeTokenAsync(grant.OrganizationId, grant.Id.ToString("D"), $"user:{grant.SubjectId:D}",
                new DateTimeOffset(DateTime.SpecifyKind(grant.AccessExpiresAtUtc, DateTimeKind.Utc)));
        await context.SaveChangesAsync();
    }

    public async Task SaveLogoutAsync(CrmOidcLogout ticket)
    {
        await using var db = _connections.Create(_connectionString);
        await db.ExecuteAsync(PgCleanupTickets + """
            INSERT INTO public."CrmOidcLogout"("TicketHash","GrantId","RedirectUri","ExpiresAtUtc")
            VALUES(@TicketHash,@GrantId,@RedirectUri,@ExpiresAtUtc)
            """, ticket);
    }

    public async Task<CrmOidcLogout?> ConsumeLogoutAsync(string hash)
    {
        await using var db = _connections.Create(_connectionString);
        return await db.QuerySingleOrDefaultAsync<CrmOidcLogout>("""
            DELETE FROM public."CrmOidcLogout"
            WHERE "TicketHash"=CAST(@hash AS bpchar) AND "ExpiresAtUtc">clock_timestamp()
            RETURNING *
            """, new { hash });
    }

}
