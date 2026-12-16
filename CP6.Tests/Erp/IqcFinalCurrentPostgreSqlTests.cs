using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        // 模拟 Stock 原结果签发方。隔离业务原件真实落入当前 PostgreSQL 事务，不能用请求本身代替。
        private sealed class IqcStockFixture(Harness h) : IQualityOrdinaryStockCurrentV1
        {
            public string Consumer => "SIMULATED-IQC-STOCK";
            public string EffectContract => "QA-IQC-01/R5";
            internal EngineeringSourceRefV1? Decision;
            internal bool Authorized = true;
            public Task<bool> HoldEffectWriterAsync(CP6Context transaction, Guid actor, Guid environment, string mode,
                QualityEffectIdentityV1 effect, CancellationToken ct) =>
                Task.FromResult(Authorized && ReferenceEquals(transaction, h.Db) && transaction.Database.CurrentTransaction != null &&
                    actor == h.User && transaction.CurrentTenantId == h.Tenant && environment == ScopeEnvironment &&
                    mode == "REAL" && effect.Consumer == Consumer);

            public Task<QualityStockAdmissionV1?> HoldStockAdmissionAsync(CP6Context db, Guid actor, Guid environment,
                string mode, QualityEffectIdentityV1 effect, QualityRangeV1[] local, CancellationToken ct) =>
                Task.FromResult<QualityStockAdmissionV1?>(Decision == null ? null :
                    new(db.Database.CurrentTransaction!, effect, local, Decision, [Decision]));

            public async Task<QualityConsumerResultCutV1?> ReadAuthorizedResultAsync(CP6Context db, Guid actor, Guid environment,
                string mode, QualityEffectIdentityV1 effect, CancellationToken ct)
            {
                if (!await HoldEffectWriterAsync(db, actor, environment, mode, effect, ct)) return null;
                var row = await new MainOwnerOperationJournalV1(db).Read(Consumer, Guid.Parse(effect.OwnerIntentKey), ct);
                if (row is not { State: "COMMITTED" } || row.Actor != actor) return null;
                return new(JsonSerializer.Deserialize<QualityConsumerProofV1>(row.Result)!, db.Database.CurrentTransaction!,
                    h.Tenant, environment, mode);
            }
        }

        private sealed class MissingUse : DbCommandInterceptor
        {
            internal string? Scenario;

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                var iqc = command.CommandText.Contains("INSERT INTO cp6_wms_iqc_v1.effect_uses", StringComparison.Ordinal);
                if (iqc && Scenario == "SECOND_FAILED") throw new IOException("隔离探针第二份使用索引失败");
                if (iqc && Scenario == "NO_IQC" || Scenario == "NO_QAP" &&
                    command.CommandText.Contains("INSERT INTO cp6_quality_policy_v1.effect_uses", StringComparison.Ordinal))
                    return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(1));
                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0904_IF04_final_requires_both_actual_uses_after_savepoint_or_second_failure()
        {
            var probe = new MissingUse();
            await using var f = await SubmittedLeaf(true, probe);
            var h = f.Purchase.H;
            var id = f.Task.Id;
            await Decide(f, await Approve(f, await Freeze(f)));
            var original = f.Stock.Decision = (await f.Author.DispositionAsync(id, default)).CurrentDisposition!;
            var journal = new MainOwnerOperationJournalV1(h.Db);
            var index = new IqcDispositionStoreV1(h.Db, ScopeEnvironment);
            var policy = new QualityCurrentStoreV1(h.Db, ScopeEnvironment, "REAL");
            var escaped = new List<string>();
            foreach (var scenario in new[] { "ROLLBACK_USE", "SECOND_FAILED", "NO_QAP", "NO_IQC", "OUTER_ROLLBACK", "RELEASE" })
            {
                var key = Guid.NewGuid();
                var effect = new QualityEffectIdentityV1(f.Stock.Consumer, key.ToString("D"), "ORDINARY_STOCK_USE",
                    f.Task.Source, f.Task.Part.ToString("D"), "RESERVE");
                var digest = IqcEvidenceV1.Digest(effect);
                QualityRangeV1[] local = [new("1", "2")];
                var valid = scenario is "OUTER_ROLLBACK" or "RELEASE";
                await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
                {
                    var lease = await ScopeFence(h).AcquireAsync(default);
                    var access = await Read(h, f.Authority);
                    var guard = await f.Author.FinalCurrentGuardAsync(h.Db, access, lease, id, effect, local, digest, default);
                    var proof = new QualityConsumerProofV1(effect, digest, f.Task.Context.Mapping.LocalUnit, local, local,
                        [new(effect.Consumer, key, "1", digest)]);
                    await journal.Store(effect.Consumer, "SIMULATED", key, h.User, IqcEvidenceV1.Encode(effect), proof,
                        [id], new { original }, default);
                    await tx.CreateSavepointAsync("before_use");
                    probe.Scenario = scenario;
                    Task Write() => f.Author.RecordEffectUseAsync(h.Db, access, guard, default);
                    if (scenario == "SECOND_FAILED") await Assert.ThrowsAsync<IOException>(Write);
                    else await Write();
                    probe.Scenario = null;
                    Assert.Null(await journal.ReadCommitted(effect.Consumer, key, default));
                    Assert.Empty(await index.Uses(id, default));
                    if (scenario is "ROLLBACK_USE" or "SECOND_FAILED") await tx.RollbackToSavepointAsync("before_use");
                    await tx.ReleaseSavepointAsync("before_use");
                    Assert.NotNull(await journal.Read(effect.Consumer, key, default));
                    Assert.Null(await journal.ReadCommitted(effect.Consumer, key, default));
                    Assert.Empty(await index.Uses(id, default));
                    var rejection = await Record.ExceptionAsync(() => f.Authority.ValidateFinalAuthorityAsync(access, h.User, default));
                    if (valid) Assert.Null(rejection);
                    else if (rejection == null) escaped.Add(scenario);
                    else Assert.Equal("CONSUMER_RESULT_REQUIRED", Assert.IsType<OrderPriceCorrectionException>(rejection).Message);
                    if (scenario == "RELEASE") await tx.CommitAsync();
                    else await tx.RollbackAsync();
                }
                await using var check = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                var committed = scenario == "RELEASE";
                Assert.Equal(committed, await journal.ReadCommitted(effect.Consumer, key, default) != null);
                Assert.Equal(committed, await policy.Use(effect, default) != null);
                Assert.Equal(committed, (await index.Uses(id, default)).Any(u => u.UseKey == QualityCurrentStoreV1.UseKey(effect)));
                await check.RollbackAsync();
            }
            Assert.Empty(escaped);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0904_IF03_IF04_real_result_only_and_outer_rollback_then_withdraw_blocks_reserve()
        {
            await using var f = await SubmittedLeaf();
            var h = f.Purchase.H;
            var id = f.Task.Id;
            await Decide(f, await Approve(f, await Freeze(f)));
            var view = await f.Author.DispositionAsync(id, default);
            var original = f.Stock.Decision = view.CurrentDisposition!;
            var effect = new QualityEffectIdentityV1(f.Stock.Consumer, Guid.NewGuid().ToString("D"),
                "ORDINARY_STOCK_USE", f.Task.Source, f.Task.Part.ToString("D"), "RESERVE");
            var digest = IqcEvidenceV1.Digest(effect);
            QualityRangeV1[] allowed = [new("1", "2")];
            f.Stock.Authorized = false;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Use(allowed, true, true));
            f.Stock.Authorized = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Use([new("39", "40")], true, true));
            var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Use(allowed, false, true));
            Assert.Equal("CONSUMER_RESULT_REQUIRED", missing.Message);
            await Use(allowed, true, false);
            Assert.Equal(0, (await f.Author.DispositionAsync(id, default)).Uses);
            await Use(allowed, true, true);
            Assert.Equal(1, (await f.Author.DispositionAsync(id, default)).Uses);
            effect = effect with { OwnerIntentKey = Guid.NewGuid().ToString("D"), Kind = "QUALITY_APPLY", StockAction = null };
            digest = IqcEvidenceV1.Digest(effect);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Use([new("0", "40")], true, true));
            digest = view.LastDecision!.SemanticDigest;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Use(allowed, true, true));
            await Use([new("0", "40")], true, true);
            Assert.Equal(2, (await f.Author.DispositionAsync(id, default)).Uses);
            await Decide(f, await Approve(f, await Freeze(f, "WITHDRAW", [new("0", "40", "PENDING")])));
            effect = effect with { OwnerIntentKey = Guid.NewGuid().ToString("D"), Kind = "ORDINARY_STOCK_USE", StockAction = "RESERVE" };
            digest = IqcEvidenceV1.Digest(effect);
            var blocked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Use(allowed, true, true));
            Assert.Equal("IQC_CURRENT_BLOCKED", blocked.Message);
            var after = await f.Author.DispositionAsync(id, default);
            Assert.Equal(2, after.Uses);
            Assert.Equal(1, after.Impacts);
            Assert.Null(after.CurrentDisposition);

            async Task Use(QualityRangeV1[] local, bool write, bool commit)
            {
                await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                var lease = await ScopeFence(h).AcquireAsync(default);
                var access = await Read(h, f.Authority);
                var guard = await f.Author.FinalCurrentGuardAsync(h.Db, access, lease, id, effect, local, digest, default);
                if (write)
                {
                    var key = Guid.Parse(effect.OwnerIntentKey);
                    var proof = new QualityConsumerProofV1(effect, digest, f.Task.Context.Mapping.LocalUnit, local, local,
                        [new(effect.Consumer, key, "1", digest)]);
                    await new MainOwnerOperationJournalV1(h.Db).Store(effect.Consumer, "SIMULATED", key, h.User,
                        IqcEvidenceV1.Encode(effect), proof, [id], new { original }, default);
                }
                await f.Author.RecordEffectUseAsync(h.Db, access, guard, default);
                await f.Authority.ValidateFinalAuthorityAsync(access, h.User, default);
                if (commit) await tx.CommitAsync();
                else await tx.RollbackAsync();
            }
        }
    }
}
