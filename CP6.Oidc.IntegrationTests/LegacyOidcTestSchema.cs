namespace CP6.Oidc.IntegrationTests;

// 两个独立测试夹具共用的非 EF 表定义，生产程序集不引用。
internal static class LegacyOidcTestSchema
{
    internal const string CreateGrantTables = """
        CREATE TABLE dbo.CrmOidcGrant (
            Id uniqueidentifier NOT NULL CONSTRAINT PK_CrmOidcGrant PRIMARY KEY,
            CodeHash varchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
            ClientId varchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL,
            RedirectUri nvarchar(2048) COLLATE Latin1_General_100_BIN2 NOT NULL,
            Challenge varchar(43) COLLATE Latin1_General_100_BIN2 NOT NULL,
            Nonce nvarchar(256) COLLATE Latin1_General_100_BIN2 NOT NULL,
            SubjectId uniqueidentifier NOT NULL,
            OrganizationId uniqueidentifier NOT NULL,
            SourceJti varchar(100) COLLATE Latin1_General_100_BIN2 NOT NULL,
            SourceRefreshHash nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            SecurityStamp varchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
            ExpiresAtUtc datetime2 NOT NULL,
            SourceExpiresAtUtc datetime2 NOT NULL,
            AccessExpiresAtUtc datetime2 NOT NULL,
            Consumed bit NOT NULL,
            Revoked bit NOT NULL,
            CONSTRAINT UX_CrmOidcGrant_CodeHash UNIQUE (CodeHash)
        );
        CREATE INDEX IX_CrmOidcGrant_AccessExpiresAtUtc ON dbo.CrmOidcGrant(AccessExpiresAtUtc);
        CREATE TABLE dbo.CrmOidcLogout (
            TicketHash varchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL CONSTRAINT PK_CrmOidcLogout PRIMARY KEY,
            GrantId uniqueidentifier NOT NULL,
            RedirectUri nvarchar(2048) COLLATE Latin1_General_100_BIN2 NOT NULL,
            ExpiresAtUtc datetime2 NOT NULL
        );
        """;
}
