using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        // 收货应用先用可串行化快照读取，再以读已提交隔离写入。各回调只触发一次，落在两个事务之间或提交之前。
        private sealed class AcceptanceGap : DbTransactionInterceptor
        {
            internal Func<Task>? BeforeWrite { get; set; }
            internal Func<Task>? BeforeCommit { get; set; }
            internal RecordProbe Record { get; } = new();

            public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
                TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
            {
                if (eventData.IsolationLevel == IsolationLevel.ReadCommitted && BeforeWrite is { } action)
                {
                    BeforeWrite = null;
                    await action();
                }
                return result;
            }

            public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
                TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            {
                if (BeforeCommit is { } action)
                {
                    BeforeCommit = null;
                    await action();
                }
                return result;
            }

            internal sealed class RecordProbe : DbCommandInterceptor
            {
                internal Action? Next { get; set; }

                public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                    CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
                {
                    if (Next is { } action && command.CommandText.Contains("INSERT INTO cp6_pur_gr_v1.acceptance_commands", StringComparison.Ordinal))
                    {
                        Next = null;
                        action();
                    }
                    return ValueTask.FromResult(result);
                }
            }
        }

        private static async Task TaskScope(DecisionFixture f, int scope) =>
            Assert.Equal(1, await f.Purchase.H.Db.Sys_RoleDataScopes
                .Where(s => s.RoleId == 72 && s.ResourceKey == "wms-qc-inspection")
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.ScopeType, scope)));

        private static Task<int> AcceptanceCommands(DecisionFixture f) => f.Purchase.H.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_pur_gr_v1.acceptance_commands WHERE receipt_id={f.Task.Receipt}
            """).SingleAsync();

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_second_reader_is_rechecked_before_recording_the_same_acceptance()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Receipt;
            var first = Acceptance(f);
            await first.IngestAsync(await GrNotice(f), default);
            var gap = new AcceptanceGap();
            await using var db = PeerContext(f, gap, gap.Record);
            var (second, evidence) = AcceptancePeer(f, db, f.Professional.First);
            var view = await second.ReadAsync(id, default);
            Assert.Equal("READY", view.Commercial);
            Task<GrAcceptanceResultV1> Apply(GoodsReceiptAcceptanceV1 owner, Guid key) =>
                owner.ApplyAsync(id, key, view.Tag, new(view.Heads), default);
            async Task<(int, string)> Refusal(Func<Task> call)
            {
                var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(call);
                return (error.Status, error.Message);
            }
            var missing = await Refusal(() => second.ReadAsync(Guid.NewGuid(), default));
            Assert.Equal((404, "GR_ORIGINAL_NOT_FOUND"), missing);

            // 第二人读完之后，第一人先应用，第二人的检验范围收窄到本人。
            var firstKey = Guid.NewGuid();
            GrAcceptanceResultV1 applied = null!;
            gap.BeforeWrite = async () =>
            {
                applied = await Apply(first, firstKey);
                await TaskScope(f, 1);
            };
            Assert.Equal(missing, await Refusal(() => Apply(second, Guid.NewGuid())));
            Assert.Equal(1, await AcceptanceCommands(f));
            Assert.Equal(applied, await first.QueryAsync(id, firstKey, default));
            Assert.Equal(missing, await Refusal(() => second.ReadAsync(id, default)));

            await TaskScope(f, 5);
            var again = await Apply(second, Guid.NewGuid());
            Assert.Equal(applied.ApplicationId, again.ApplicationId);
            Assert.Equal(2, await AcceptanceCommands(f));

            // 写锁内核过一次之后，专业原件在提交前变为不可读，整笔回滚。
            gap.Record.Next = () => evidence.HideDisposition = true;
            Assert.Equal(missing, await Refusal(() => Apply(second, Guid.NewGuid())));
            evidence.HideDisposition = false;
            Assert.Equal(2, await AcceptanceCommands(f));

            // 等写锁期间同一人的同编号已由另一连接登记，按原编号的读门决定能否看到原结果。
            foreach (var scope in new[] { 5, 1, 3 })
            {
                var key = Guid.NewGuid();
                GrAcceptanceResultV1 original = null!;
                gap.BeforeWrite = async () =>
                {
                    await using var other = PeerContext(f);
                    original = await Apply(AcceptancePeer(f, other, f.Professional.First).Owner, key);
                    await TaskScope(f, scope);
                };
                if (scope == 5) Assert.Equal(await Apply(second, key), original);
                else Assert.Equal(scope == 1 ? missing : (503, "OWNER_SCOPE_MAPPING_UNAVAILABLE"), await Refusal(() => Apply(second, key)));
                await TaskScope(f, 5);
                Assert.Equal(original, await second.QueryAsync(id, key, default));
                Assert.Equal(applied.ApplicationId, original.ApplicationId);
            }
            Assert.Equal(5, await AcceptanceCommands(f));
            Assert.Equal(1, (await first.SupplyAsync(id, default)).Fact!.Revision);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_scope_outage_states_no_write_and_the_original_key_can_continue()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Receipt;
            var owner = Acceptance(f);
            await owner.IngestAsync(await GrNotice(f), default);
            var view = await owner.ReadAsync(id, default);
            var key = Guid.NewGuid();
            var input = new GrApplyV1(view.Heads);

            await TaskScope(f, 3);
            var rejected = await Call((c, t) => c.ApplyAcceptance(id, owner, input, t));
            Assert.Equal((503, "OWNER_SCOPE_MAPPING_UNAVAILABLE"), (rejected.Status, rejected.Text("message")));
            Assert.Equal("REJECTED_BEFORE_REGISTRATION", rejected.Text("registration"));
            foreach (var pending in new[] { await Call((c, t) => c.AcceptanceCommand(id, key, owner, t)),
                await Call((c, t) => c.ResolveAcceptance(id, owner, input, t)) })
            {
                Assert.Equal((503, "OWNER_SCOPE_MAPPING_UNAVAILABLE"), (pending.Status, pending.Text("message")));
                Assert.False(pending.Body.TryGetProperty("registration", out _));
            }
            Assert.Equal(0, await AcceptanceCommands(f));

            await TaskScope(f, 5);
            var missing = await Call((c, t) => c.AcceptanceCommand(id, key, owner, t));
            Assert.Equal(404, missing.Status);
            Assert.False(missing.Body.TryGetProperty("registration", out _));
            var absent = await Call((c, t) => c.ResolveAcceptance(id, owner, input, t));
            Assert.Equal((200, "NOT_REGISTERED"), (absent.Status, absent.Text("registration")));
            Assert.Equal((key, id, view.Tag, view.Heads), (absent.Body.GetProperty("requestKey").GetGuid(),
                absent.Body.GetProperty("receiptId").GetGuid(), absent.Text("tag"), absent.Text("heads")));
            Assert.Equal(JsonValueKind.Null, absent.Body.GetProperty("result").ValueKind);
            Assert.Equal(0, await AcceptanceCommands(f));
            Assert.Equal(missing.Raw, (await Call((c, t) => c.ResolveAcceptance(Guid.NewGuid(), owner, input, t))).Raw);

            f.Commit.Armed = true;
            var lost = await Call((c, t) => c.ApplyAcceptance(id, owner, input, t));
            Assert.Equal((503, "GR_OUTCOME_UNKNOWN"), (lost.Status, lost.Text("message")));
            Assert.False(lost.Body.TryGetProperty("registration", out _));
            var found = await owner.ResolveAsync(id, key, view.Tag, input, default);
            Assert.Equal("REGISTERED", found.Registration);
            Assert.Equal(await owner.QueryAsync(id, key, default), found.Result);
            Assert.Equal(view.TargetApplicationId, found.Result!.ApplicationId);
            Assert.Equal(409, (await Call((c, t) => c.ResolveAcceptance(id, owner, new(new string('a', 64)), t))).Status);
            Assert.Equal(400, (await Call((c, t) => c.ResolveAcceptance(id, owner, input, t), tag: null)).Status);
            await TaskScope(f, 4);
            Assert.Equal(missing.Raw, (await Call((c, t) => c.ResolveAcceptance(id, owner, input, t))).Raw);
            await TaskScope(f, 5);

            // 同编号的写入正在提交时，核对必须等它结束，不能先答复没有登记。
            var gap = new AcceptanceGap();
            await using var db = PeerContext(f, gap);
            var writer = AcceptancePeer(f, db).Owner;
            var late = Guid.NewGuid();
            Task<GrAcceptanceRegistrationV1> checking = null!;
            gap.BeforeCommit = async () =>
            {
                checking = owner.ResolveAsync(id, late, view.Tag, input, default);
                await Task.WhenAny(checking, Task.Delay(TimeSpan.FromSeconds(1)));
                Assert.False(checking.IsCompleted);
            };
            var result = await writer.ApplyAsync(id, late, view.Tag, input, default);
            Assert.Equal(new GrAcceptanceRegistrationV1(late, id, view.Tag, view.Heads, "REGISTERED", result), await checking);
            Assert.Equal(2, await AcceptanceCommands(f));

            async Task<Reply> Call(Func<GoodsReceiptController, CancellationToken, Task<IActionResult>> call, string? tag = "")
            {
                var context = new DefaultHttpContext();
                context.Request.Headers["Idempotency-Key"] = key.ToString("D");
                if (tag != null) context.Request.Headers.IfMatch = view.Tag;
                var controller = new GoodsReceiptController(null!) { ControllerContext = new() { HttpContext = context } };
                var response = Assert.IsAssignableFrom<ObjectResult>(await call(controller, default));
                Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
                return new(response.StatusCode ?? 200,
                    JsonSerializer.Serialize(response.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            }
        }

        private sealed record Reply(int Status, string Raw)
        {
            internal JsonElement Body { get; } = JsonSerializer.Deserialize<JsonElement>(Raw);
            internal string? Text(string name) => Body.GetProperty(name).GetString();
        }
    }
}
