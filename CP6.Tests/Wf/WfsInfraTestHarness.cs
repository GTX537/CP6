using System;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Entity.DomainModels.Sys;
using CP6.Entity.DomainModels.Wf;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests;

/// <summary>租户上下文桩（E-T2 TenantClock 测试用）：直接持一个可设定的 CurrentTenantId。</summary>
internal sealed class StubTenantContext : ITenantContext
{
    public Guid CurrentTenantId { get; set; }
}

internal static class WfsInfraTestHarness
{
    internal sealed class SqliteCP6Context : CP6Context
    {
        public SqliteCP6Context(DbContextOptions<CP6Context> o) : base(o) { }
        protected override void OnModelCreating(ModelBuilder mb)
        {
            base.OnModelCreating(mb);
            mb.Entity<Wf_Connector>().ToTable(t => t.HasTrigger("trg_Wf_Connector_RowVersion"));
        }
    }

    public static SqliteCP6Context Ctx(SqliteConnection c)
        => new(new DbContextOptionsBuilder<CP6Context>().UseSqlite(c).Options);

    public static SqliteConnection NewSqliteWithSchema()
        => WorkflowSqliteSchema.Open(Ctx, "Wf_Connector");
}
