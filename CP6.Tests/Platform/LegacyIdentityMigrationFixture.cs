using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Platform;

internal static class LegacyIdentityMigrationFixture
{
    internal static async Task InsertAsync(CP6Context db, Guid tenant, string code, string name, IReadOnlyList<Sys_User> users)
    {
        // 在迁移起点写入模拟原件，避免当前 EF 保存路径写入旧架构没有的审计列。
        await using var seed = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public."Sys_Tenants" ("Id", "TenantCode", "TenantName", "Enable", "TwoFactorMode", "CreateDate")
            VALUES ({tenant}, {code}, {name}, true, 0, LOCALTIMESTAMP)
            """);
        foreach (var user in users)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public."Sys_Users"
                    ("Id", "TenantId", "UserName", "Password", "ExternalProvider", "ExternalSubject", "Enable",
                     "FailedLoginCount", "MustChangePassword", "TwoFactorEnabled", "AuthenticationEpoch", "AllowPasswordFallback",
                     "IsPlatformAdmin", "CreateDate")
                VALUES ({user.Id}, {tenant}, {user.UserName}, {user.Password}, {user.ExternalProvider}, {user.ExternalSubject},
                        {user.Enable}, 0, false, false, {Guid.NewGuid()}, {user.AllowPasswordFallback},
                        {user.IsPlatformAdmin}, LOCALTIMESTAMP)
                """);
        await seed.CommitAsync();
    }
}
