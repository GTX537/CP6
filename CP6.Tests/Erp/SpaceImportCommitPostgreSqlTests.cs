using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Common;
using CP6.Entity.DomainModels.Sys;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public Task SpaceImportCommit_lost_ack_reads_one_committed_batch_before_checkpoint() =>
        WithImportCommit(async s =>
        {
            var before = await s.Snapshot();
            Assert.Null((await s.Read()).Result);
            var work = RunSourceMetadataWorker(s.Signals, 2);
            await SpaceArtifactWorkerFixture.ReadAsync<bool>(s.Signals, 1, "committed");
            SpaceExcelCadApplyDto first;
            try
            {
                var pending = await s.Snapshot();
                AssertAppliedExcelCadHierarchy(before, pending, s.Fixture);
                Assert.Equal(SpaceJobStatus.Running, pending.Job.Status);
                Assert.DoesNotContain(pending.Steps, x => x.CheckpointJson != null);
                var stamp = await s.Stamp();
                first = await s.Read();
                Assert.Equal("Running", first.JobStatus);
                Assert.False(first.IdempotentReplay);
                Assert.NotNull(first.Result);
                Assert.Equal(pending.Batch!.ResponseJson, JsonSerializer.Serialize(first.Result, ExcelCadJson));
                Assert.Equal(first, await s.Read());
                Assert.Equal(stamp, await s.Stamp());
            }
            finally
            {
                SpaceArtifactWorkerFixture.Write(s.Signals, 1, "release", true);
                Assert.Null((await work).Error);
            }

            var completed = await s.Snapshot();
            Assert.Equal(SpaceJobStatus.Succeeded, completed.Job.Status);
            Assert.Equal(completed.Batch!.ResponseJson, Assert.Single(completed.Steps).CheckpointJson);
            Assert.Equal(first with { JobStatus = "Succeeded" }, await s.Read());
            AssertAppliedExcelCadHierarchy(before, completed, s.Fixture);

            // 后续模板、映射升级和永久冻结都不改变那一次已经提交的结果。
            var now = DateTime.UtcNow;
            var asset = SpaceAsset.CreateTenant(s.Writer.Tenant, "UPGRADE", "Simulated template", "Rack", null, s.Writer.User, now);
            s.Db.AddRange(asset, SpaceAssetVersion.CreateReady(asset, 1, SpaceAssetFormat.Parametric, "{}", null, null,
                new string('a', 64), s.Writer.User, now), SpaceAssetVersion.CreateReady(asset, 2, SpaceAssetFormat.Parametric,
                "{}", null, null, new string('b', 64), s.Writer.User, now));
            await s.Db.SaveChangesAsync();
            s.Db.ChangeTracker.Clear();
            var mappings = new SpaceExcelMappingService(s.Db, s.Execution, new SystemSpaceClock(), new ImportAuthority(s.Writer.User));
            var standard = await mappings.GetProfileAsync(SpaceExcelMappingService.SystemStandardProfileId, 1);
            await mappings.SaveProfileAsync(new(null, "升级后的映射", standard.Definition), "upgrade");
            Assert.Equal(first.Result, (await s.Read()).Result);
            await Freezer(s.Writer).FreezeAsync(await ReadyInput(s.Writer, s.Db, s.Site, s.Fixture.VersionId));
            var frozen = await s.Stamp();
            Assert.Equal(first.Result, (await s.Read()).Result);
            Assert.Equal(frozen, await s.Stamp());
        }, loseAck: true);

    [CurrentPermissionPostgresFact]
    public Task SpaceImportCommit_uncommitted_or_rolled_back_batch_is_never_disclosed() =>
        WithImportCommit(async s =>
        {
            var before = await s.Snapshot();
            var work = RunSourceMetadataWorker(s.Signals, 2);
            await SpaceArtifactWorkerFixture.ReadAsync<Guid>(s.Signals, 1, "at-step");
            var connection = s.Writer.Db.Database.GetConnectionString()!;
            await using var business = new NpgsqlConnection(connection);
            await using var observer = new NpgsqlConnection(connection);
            await business.OpenAsync();
            await observer.OpenAsync();
            await using var deadline = new NpgsqlCommand("""
                UPDATE public."Space_EditLease" SET "ExpiresAtUtc"=clock_timestamp() + interval '10 seconds'
                WHERE "TenantId"=@tenant AND "LeaseId"=@lease RETURNING "ExpiresAtUtc"
                """, observer);
            deadline.Parameters.AddWithValue("tenant", s.Writer.Tenant);
            deadline.Parameters.AddWithValue("lease", s.Input.LeaseId);
            var expiry = Assert.IsType<DateTime>(await deadline.ExecuteScalarAsync());
            Task<HttpResponseMessage> waiting;
            await using (var held = await HoldUnderlayTable(business, "Space_ElementCommandBatch"))
            {
                SpaceArtifactWorkerFixture.Write(s.Signals, 1, "release", true);
                await WaitForFence(observer, business.ProcessID, "%INSERT%Space_ElementCommandBatch%", null, work);
                // 第二个连接看不到后台尚未提交的写入。
                await using var second = SpaceDesignContext(connection, s.Execution);
                var pending = await s.Service(second, new NoSessionAuthority()).GetAsync(
                    s.Fixture.VersionId, s.Input.MatchJobId, s.Job.Id);
                Assert.Null(pending.Result);
                Assert.Equal("Running", pending.JobStatus);
                waiting = s.Get();
                while ((await BackendObservationTime(observer)).UtcDateTime <= expiry) await Task.Delay(100);
                await held.RollbackAsync();
            }
            Assert.Null((await work).Error);
            using var response = await waiting;
            Assert.Null((await ReadExcelCadResponse<SpaceExcelCadApplyDto>(response, HttpStatusCode.OK)).Result);
            var rolledBack = await s.Snapshot();
            AssertNoExcelCadApplyEffect(before, rolledBack);
            var stamp = await s.Stamp();
            var result = await s.Read();
            Assert.Equal("Failed", result.JobStatus);
            Assert.Equal(SpaceErrorCodes.EditLeaseLost, result.LastErrorCode);
            Assert.Null(result.Result);
            Assert.Equal(stamp, await s.Stamp());

            // 已处在事务中的调用方可能带有未提交的自写，不能据此披露结果。
            await using var ambient = SpaceDesignContext(connection, s.Execution);
            await using var open = await ambient.Database.BeginTransactionAsync();
            var refused = await Assert.ThrowsAsync<SpaceProblemException>(() => s.Service(ambient, new NoSessionAuthority())
                .GetAsync(s.Fixture.VersionId, s.Input.MatchJobId, s.Job.Id));
            Assert.Equal(409, refused.StatusCode);
        }, phase: SpaceExcelCadApplyJobProcessor.ApplyConfirmedArtifact);

    // 编辑租约过期使第一次应用失败后，同一匹配可以重新确认。批次号由匹配和制品决定，因此两次作业共用一个批次号。
    [CurrentPermissionPostgresFact]
    public Task SpaceImportCommit_failed_job_never_borrows_the_batch_of_a_later_confirmation() =>
        WithImportCommit(async s =>
        {
            await MoveLease("-1 second");
            Assert.Null((await RunSourceMetadataWorker(s.Signals, 2)).Error);
            var failed = await s.Read();
            Assert.Equal("Failed", failed.JobStatus);
            Assert.Equal(SpaceErrorCodes.EditLeaseLost, failed.LastErrorCode);
            Assert.Null(failed.Result);

            await MoveLease("5 minutes");
            using var confirmed = await SendExcelCadWrite(s.Host, s.Actor, s.Fixture.Confirmation with { Key = Guid.NewGuid().ToString("N") });
            var next = await ReadExcelCadResponse<ConfirmSpaceExcelCadMatchResponse>(confirmed, HttpStatusCode.Accepted);
            Assert.NotEqual(s.Job.Id, next.ApplyJobId);
            Assert.Equal(s.Fixture.BatchId, next.CommandBatchId);
            Assert.Null((await RunSourceMetadataWorker(s.Signals, 3)).Error);
            var path = s.Path.Replace(s.Job.Id.ToString("D"), next.ApplyJobId.ToString("D"));
            var succeeded = await s.Read(path);
            Assert.Equal("Succeeded", succeeded.JobStatus);
            Assert.Equal(next.ApplyJobId, succeeded.Result!.ApplyJobId);
            Assert.Equal(failed, await s.Read());

            // 后一次的批次自身不能核实，或前一作业又留有成功检查点时，前一作业也不能当作“没有写入”。
            await using var evidence = await ImportEvidence.Capture(s);
            await evidence.Run($"""UPDATE public."Space_ElementCommandBatch" SET "AppliedBy"='{Guid.NewGuid()}' WHERE "Id"='{s.Fixture.BatchId}'""");
            await Refused(s.Path);
            await Refused(path);
            await evidence.Reset();
            var json = (await s.Snapshot()).Batch!.ResponseJson!;
            await evidence.Run($"""UPDATE public."Space_JobStep" SET "Status"={(short)SpaceJobStepStatus.Succeeded},{ImportEvidence.Checkpoint(json)} WHERE "Id"='{(await s.Snapshot()).Steps.Single().Id}'""");
            await Refused(s.Path);
            await evidence.Reset();
            Assert.Equal(failed, await s.Read());
            Assert.Equal(succeeded, await s.Read(path));

            async Task Refused(string address)
            {
                using var response = await s.Get(address);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            }

            Task MoveLease(string offset) => s.Db.Database.ExecuteSqlAsync($"""
                UPDATE public."Space_EditLease" SET "ExpiresAtUtc"=clock_timestamp()+{offset}::interval
                WHERE "TenantId"={s.Writer.Tenant} AND "LeaseId"={s.Input.LeaseId}
                """);
        });

    [CurrentPermissionPostgresFact]
    public Task SpaceImportCommit_every_record_is_reconciled_and_undo_keeps_original() =>
        WithImportCommit(async s =>
        {
            Assert.Null((await RunSourceMetadataWorker(s.Signals, 2)).Error);
            var original = await s.Read();
            var saved = await s.Snapshot();
            var json = saved.Batch!.ResponseJson!;
            Assert.Equal(json, JsonSerializer.Serialize(original.Result, ExcelCadJson));
            await using var evidence = await ImportEvidence.Capture(s);
            var wrong = new List<string>();

            // 撤销后来源不再指向原批次，按同作业的撤销记录核对原关联。
            var undo = await Compensate(SpaceExcelCadCompensationDirections.Undo, original.Result!.ResultFloorRevision,
                original.Result.ResultContentRevision);
            Assert.Equal(original, await s.Read());
            await evidence.Run($"""CREATE TEMP TABLE undone AS SELECT * FROM public."Space_ElementCommandBatch" WHERE "Id"='{undo.CommandBatchId}';""" +
                $"""DELETE FROM public."Space_ElementCommandBatch" WHERE "Id"='{undo.CommandBatchId}'""");
            await Rejected("撤销记录缺失", reset: false);
            await evidence.Reset(keepUndo: true);
            await Compensate(SpaceExcelCadCompensationDirections.Redo, undo.FloorRevision, undo.VersionContentRevision);
            Assert.Equal(original, await s.Read());

            // 从这里起只留原批次，逐项改动一处，均不得返回结果。
            await evidence.Reset();
            Assert.Equal(original, await s.Read());
            await evidence.Run(evidence.CopyStep);
            Assert.Equal(original, await s.Read());
            await evidence.Run($"""UPDATE public."Space_JobStep" SET "FinishedAtUtc"="FinishedAtUtc"-interval '1 minute',{ImportEvidence.Checkpoint(Edit(x => x["appliedAtUtc"] = "2020-01-01T00:00:00Z"))} WHERE "Id"='{evidence.Copy}'""");
            await Rejected("较早的重复检查点与原批次矛盾");

            foreach (var (name, step) in new (string, string)[]
            {
                ("检查点不是 JSON", ImportEvidence.Checkpoint("{")),
                ("检查点为空", "\"CheckpointJson\"=NULL"),
                ("检查点摘要不符", $"\"OutputHash\"='{new string('0', 64)}'"),
                ("检查点与批次时间冲突", ImportEvidence.Checkpoint(Edit(x => x["appliedAtUtc"] = "2020-01-01T00:00:00Z"))),
                ("检查点缺历史摘要", ImportEvidence.Checkpoint(Edit(x => x.Remove("historySha256")))),
                ("检查点降为旧版", ImportEvidence.Checkpoint(Legacy())),
                ("检查点属于另一作业", ImportEvidence.Checkpoint(Edit(x => x["applyJobId"] = Guid.NewGuid())))
            })
            {
                await evidence.Run($"""UPDATE public."Space_JobStep" SET {step} WHERE "Id"='{saved.Steps.Single().Id}'""");
                await Rejected(name);
            }

            await evidence.Run(evidence.DropBatch);
            await Rejected("新版检查点缺原批次");
            await evidence.Run(evidence.DropBatch + evidence.DropSteps);
            var unproven = await s.Read();
            Assert.Null(unproven.Result);
            Assert.Equal("Succeeded", unproven.JobStatus);
            await evidence.Reset();

            await evidence.Run(evidence.DropSteps);
            Assert.Equal(original, await s.Read());
            await evidence.Run($"""UPDATE public."Space_Job" SET "Status"={(short)SpaceJobStatus.DeadLetter} WHERE "Id"='{s.Job.Id}'""");
            Assert.Equal(original with { JobStatus = "DeadLetter" }, await s.Read());
            await evidence.Reset();

            var other = Guid.NewGuid();
            var hash = new string('0', 64);
            foreach (var (name, change) in new (string, string)[]
            {
                ("批次响应不是 JSON", ImportEvidence.Response("{")),
                ("批次响应属于另一作业", ImportEvidence.Response(Edit(x => x["applyJobId"] = other))),
                ("批次响应属于另一匹配", ImportEvidence.Response(Edit(x => x["matchJobId"] = other))),
                ("批次响应为另一申请人", ImportEvidence.Response(Edit(x => x["confirmedBy"] = other))),
                ("批次响应申请时间不符", ImportEvidence.Response(Edit(x => x["confirmedAtUtc"] = "2020-01-01T00:00:00Z"))),
                ("批次响应应用时间不符", ImportEvidence.Response(Edit(x => x["appliedAtUtc"] = "2020-01-01T00:00:00Z"))),
                ("批次响应制品摘要不符", ImportEvidence.Response(Edit(x => x["artifactPayloadSha256"] = hash))),
                ("批次响应计划摘要不符", ImportEvidence.Response(Edit(x => x["applyPlanSha256"] = hash))),
                ("批次响应历史摘要不符", ImportEvidence.Response(Edit(x => x["historySha256"] = hash))),
                ("批次响应历史条数不符", ImportEvidence.Response(Edit(x => x["historyCommandCount"] = 2))),
                ("批次响应缺历史条数", ImportEvidence.Response(Edit(x => x.Remove("historyCommandCount")))),
                ("批次响应缺必需字段", ImportEvidence.Response(Edit(x => x.Remove("unchangedRackCount")))),
                ("批次响应必需字段为空", ImportEvidence.Response(Edit(x => x["applyPlanSha256"] = null))),
                ("批次响应新增条数不符", ImportEvidence.Response(Edit(x => x["createdRackCount"] = 5))),
                ("批次响应楼层版不符", ImportEvidence.Response(Edit(x => x["resultFloorRevision"] = 99))),
                ("批次响应内容版不符", ImportEvidence.Response(Edit(x => x["resultContentRevision"] = 99))),
                ("新版批次配旧版响应", ImportEvidence.Response(Legacy())),
                ("批次申请人不符", $"\"AppliedBy\"='{other}'"),
                ("批次编辑租约不符", $"\"LeaseId\"='{other}'"),
                ("批次客户端不符", $"\"ClientInstanceId\"='{other}'"),
                ("批次楼层不符", $"\"FloorLogicalId\"='{other}'"),
                ("批次原楼层版不符", "\"ExpectedFloorRevision\"=\"ExpectedFloorRevision\"+1,\"ResultFloorRevision\"=\"ResultFloorRevision\"+1"),
                ("批次结果楼层版不符", "\"ResultFloorRevision\"=\"ResultFloorRevision\"+1"),
                ("批次原内容版不符", "\"ExpectedContentRevision\"=\"ExpectedContentRevision\"+1"),
                ("批次结果内容版不符", "\"ResultVersionContentRevision\"=\"ResultVersionContentRevision\"+1"),
                ("批次变更摘要不符", $"\"ChangesetSha256\"='{hash}'"),
                ("批次请求摘要不符", $"\"RequestHash\"='{hash}'"),
                ("批次没有响应", "\"ResponseJson\"=NULL,\"ResultFloorRevision\"=NULL,\"ResultVersionContentRevision\"=NULL")
            })
            {
                await evidence.Run(evidence.DropSteps +
                    $"""UPDATE public."Space_ElementCommandBatch" SET {change} WHERE "Id"='{s.Fixture.BatchId}'""");
                await Rejected(name);
            }

            var changed = JsonNode.Parse(s.Job.PayloadJson)!.AsObject();
            changed["leaseId"] = other;
            foreach (var (name, change) in new (string, string)[]
            {
                ("历史内容不符", $$"""UPDATE public."Space_ElementCommandRecord" SET "AfterJson"='{}' WHERE "Id"='{{saved.Records[0].Id}}'"""),
                ("历史缺一条", $"""DELETE FROM public."Space_ElementCommandRecord" WHERE "Id"='{saved.Records[0].Id}'"""),
                ("来源关联到另一批次", $"""UPDATE public."Space_ModelSource" SET "ImportedCommandBatchId"='{other}' WHERE "Id"='{s.Fixture.SourceId}'"""),
                ("原载荷与输入摘要不符", $"""UPDATE public."Space_Job" SET "PayloadJson"='{changed.ToJsonString()}' WHERE "Id"='{s.Job.Id}'"""),
                ("作业申请人不符", $"""UPDATE public."Space_Job" SET "RequestedBy"='{other}' WHERE "Id"='{s.Job.Id}'"""),
                ("原匹配载荷不符", $$"""UPDATE public."Space_Job" SET "PayloadJson"='{}' WHERE "Id"='{{s.Input.MatchJobId}}'"""),
                ("原制品归属不符", $"""UPDATE public."Space_Artifact" SET "SourceId"='{other}' WHERE "Id"='{s.Input.ArtifactId}'""")
            })
            {
                await evidence.Run(evidence.DropSteps + change);
                await Rejected(name);
            }

            // 载荷二代可搭配两种结果，不能用带固定证据的三代载荷伪装旧协议。
            var oldPayload = JsonNode.Parse(s.Job.PayloadJson)!.AsObject();
            oldPayload.Remove("pinned");
            oldPayload["schemaVersion"] = 2;
            var v2 = oldPayload.ToJsonString();
            var leasedJob = $"""UPDATE public."Space_Job" SET "PayloadJson"='{v2}',"InputHash"='{ExcelCadHash(Encoding.UTF8.GetBytes(v2))}' WHERE "Id"='{s.Job.Id}';""";
            await evidence.Run(leasedJob);
            Assert.Equal(original, await s.Read());
            await evidence.Reset();
            // 旧协议没有历史摘要，也没有把编辑租约和内容版写进批次。
            await evidence.Run(leasedJob + evidence.DropBatch +
                $"""UPDATE public."Space_JobStep" SET {ImportEvidence.Checkpoint(Legacy())} WHERE "Id"='{saved.Steps.Single().Id}'""");
            await Kept("旧版检查点");
            var oldBatch = $"""UPDATE public."Space_ElementCommandBatch" SET {ImportEvidence.Response(Legacy())},"ClientInstanceId"='{s.Input.MatchJobId}',"LeaseId"=NULL,"ExpectedContentRevision"=NULL,"ExpectedContentHash"=NULL,"ChangesetSha256"=NULL WHERE "Id"='{s.Fixture.BatchId}';""";
            await evidence.Run(leasedJob + evidence.DropSteps + oldBatch);
            await Kept("旧版批次");
            oldPayload["schemaVersion"] = 1;
            oldPayload.Remove("leaseId");
            oldPayload.Remove("clientInstanceId");
            var oldInput = oldPayload.ToJsonString();
            var oldJob = $"""UPDATE public."Space_Job" SET "PayloadJson"='{oldInput}',"InputHash"='{ExcelCadHash(Encoding.UTF8.GetBytes(oldInput))}' WHERE "Id"='{s.Job.Id}';""";
            await evidence.Run(oldJob + oldBatch +
                $"""UPDATE public."Space_JobStep" SET {ImportEvidence.Checkpoint(Legacy())} WHERE "Id"='{saved.Steps.Single().Id}'""");
            await Kept("旧版作业、批次和检查点");
            await evidence.Run(oldJob);
            await Rejected("旧版作业配新版结果");
            await evidence.Run(evidence.DropBatch +
                $"""UPDATE public."Space_JobStep" SET {ImportEvidence.Checkpoint(Edit(x => x["schemaVersion"] = 1))} WHERE "Id"='{saved.Steps.Single().Id}'""");
            await Rejected("旧版检查点带新版历史字段");

            var artifact = await s.Db.Artifacts.AsNoTracking().SingleAsync(x => x.Id == s.Input.ArtifactId);
            var file = await s.Db.Files.AsNoTracking().SingleAsync(x => x.Id == artifact.FileId);
            var path = Assert.Single(Directory.GetFiles(s.Files, "*", SearchOption.AllDirectories),
                x => new FileInfo(x).Length == file.SizeBytes && ExcelCadHash(File.ReadAllBytes(x)) == file.Sha256);
            var content = await File.ReadAllBytesAsync(path);
            try
            {
                await File.WriteAllBytesAsync(path, Enumerable.Reverse(content).ToArray());
                await Rejected("原制品内容损坏");
            }
            finally
            {
                await File.WriteAllBytesAsync(path, content);
            }
            Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
            Assert.Equal(original, await s.Read());

            string Edit(Action<JsonObject> change)
            {
                var value = JsonNode.Parse(json)!.AsObject();
                change(value);
                return value.ToJsonString();
            }

            string Legacy() => Edit(x =>
            {
                x["schemaVersion"] = 1;
                x.Remove("historySha256");
                x.Remove("historyCommandCount");
            });

            async Task Kept(string name)
            {
                using var response = await s.Get();
                var body = await response.Content.ReadAsStringAsync();
                var expected = original.Result! with { SchemaVersion = 1, HistorySha256 = null, HistoryCommandCount = 0 };
                if (response.StatusCode != HttpStatusCode.OK ||
                    JsonSerializer.Deserialize<SpaceExcelCadApplyDto>(body, ExcelCadJson)!.Result != expected)
                    wrong.Add($"{name}：{(int)response.StatusCode} {body}");
                await evidence.Reset();
            }

            async Task Rejected(string name, bool reset = true)
            {
                using var response = await s.Get();
                var body = await response.Content.ReadAsStringAsync();
                if (response.StatusCode != HttpStatusCode.UnprocessableEntity ||
                    !body.Contains(SpaceErrorCodes.ExcelCadApplyArtifactInvalid) || response.Headers.CacheControl?.NoStore != true ||
                    body.Contains(s.Files, StringComparison.OrdinalIgnoreCase) || body.Contains("R-001"))
                    wrong.Add($"{name}：{(int)response.StatusCode} {body}");
                if (reset) await evidence.Reset();
            }

            async Task<CompensateSpaceExcelCadApplyResponse> Compensate(string direction, long floor, long content)
            {
                var request = OperationsRequest(s.Actor, HttpMethod.Post, s.Path + ":compensate",
                    new CompensateSpaceExcelCadApplyRequest(SpaceExcelCadApplyVersions.SchemaVersion, direction, Guid.NewGuid(),
                        s.Input.ClientInstanceId, s.Input.LeaseId, floor, content, original.Result!.HistorySha256!));
                request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
                using var response = await s.Host.Send(request);
                return await ReadExcelCadResponse<CompensateSpaceExcelCadApplyResponse>(response, HttpStatusCode.OK);
            }
        });

    [CurrentPermissionPostgresFact]
    public Task SpaceImportCommit_hidden_objects_answer_alike_before_any_evidence_check() =>
        WithImportCommit(async s =>
        {
            Assert.Null((await RunSourceMetadataWorker(s.Signals, 2)).Error);
            var original = await s.Read();
            Assert.NotNull(original.Result);
            Assert.Equal(original, await s.Read(s.Path.Replace(s.Job.Id.ToString("D"), s.Job.Id.ToString("D").ToUpperInvariant())));
            var random = Guid.NewGuid();
            var absent = await Hidden("不存在的应用号", Address(apply: random));
            var wrong = new List<string>();
            await Same("不存在的版本", Address(version: random));
            await Same("不存在的匹配号", Address(match: random));
            await Same("应用号当作匹配号", Address(match: s.Job.Id));
            await Same("匹配号当作应用号", Address(apply: s.Input.MatchJobId));
            await Same("全零应用号", Address(apply: Guid.Empty));
            await using var stranger = await Seed();
            await GrantSpaceDesignActions(stranger, "model:edit", "model:read");
            var foreigner = await Login(s.Host, stranger);
            await Same("另一租户", s.Path, foreigner);

            await using var evidence = await ImportEvidence.Capture(s);
            await evidence.Run($"""UPDATE public."Space_Model" SET "SiteId"='{random}' WHERE "TenantId"='{s.Writer.Tenant}'""");
            await Same("另一站点", s.Path);
            await evidence.Run($"""UPDATE public."Space_Model" SET "SiteId"='{s.Site}' WHERE "TenantId"='{s.Writer.Tenant}'""");

            // 原件已损坏时，无权的人仍只看到不存在，有权的人才看到制品错误。
            await evidence.Run($"""UPDATE public."Space_JobStep" SET {ImportEvidence.Checkpoint("{")}""" +
                $""" WHERE "TenantId"='{s.Writer.Tenant}' AND "CheckpointJson" IS NOT NULL""");
            var db = s.Writer.Db;
            db.ChangeTracker.Clear();
            var grant = await db.Sys_RoleActions.AsNoTracking().SingleAsync(x => x.MenuId == s.Menu && x.ActionCode == "model:read"
                && x.RoleId == 72);
            await db.Sys_RoleActions.Where(x => x.MenuId == s.Menu && x.ActionCode == "model:read" && x.RoleId == 72).ExecuteDeleteAsync();
            await Same("撤销读动作", s.Path);
            db.Sys_RoleActions.Add(new Sys_RoleAction { RoleId = grant.RoleId, MenuId = grant.MenuId, ActionCode = grant.ActionCode });
            await db.SaveChangesAsync();
            var menu = await db.Sys_Menus.SingleAsync(x => x.MenuId == s.Menu);
            var enabled = menu.Enable;
            try
            {
                menu.Enable = false;
                await db.SaveChangesAsync();
                await Same("停用菜单", s.Path);
            }
            finally
            {
                menu.Enable = enabled;
                await db.SaveChangesAsync();
            }
            using (var damaged = await s.Get())
                Assert.Equal(HttpStatusCode.UnprocessableEntity, damaged.StatusCode);
            await evidence.Reset();
            Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
            Assert.Equal(original, await s.Read());

            string Address(Guid? version = null, Guid? match = null, Guid? apply = null) =>
                $"{SpaceDesignPath}/versions/{version ?? s.Fixture.VersionId:D}/excel-cad-matches/{match ?? s.Input.MatchJobId:D}" +
                $"/confirmations/{apply ?? s.Job.Id:D}";

            async Task<string> Hidden(string name, string path, Dictionary<string, string>? actor = null)
            {
                using var response = await s.Get(path, actor);
                return $"{(int)response.StatusCode} {response.Headers.CacheControl?.NoStore} {response.Content.Headers.ContentType} " +
                    Convert.ToHexString(await response.Content.ReadAsByteArrayAsync());
            }

            async Task Same(string name, string path, Dictionary<string, string>? actor = null)
            {
                Assert.StartsWith("404 True", absent);
                var actual = await Hidden(name, path, actor);
                if (actual != absent) wrong.Add($"{name}：{actual[..Math.Min(60, actual.Length)]}");
            }
        });

    [CurrentPermissionPostgresFact]
    public Task SpaceImportCommit_ordinary_group_member_reads_with_listed_grants_only() =>
        WithImportCommit(async s =>
        {
            Assert.Null((await RunSourceMetadataWorker(s.Signals, 2)).Error);
            var original = await s.Read();
            var member = "commit_" + Guid.NewGuid().ToString("N");
            var tables = await GrantImportReader(s.Db, member);
            await using var reader = SpaceDesignContext(s.Writer.Db.Database.GetConnectionString()!, s.Execution);
            await reader.Database.OpenConnectionAsync();
            using var quote = new NpgsqlCommandBuilder();
            var login = quote.QuoteIdentifier(member);
            var group = quote.QuoteIdentifier(member + "_group");
            var role = "SET ROLE " + login;
            await reader.Database.ExecuteSqlRawAsync(role);
            var service = s.Service(reader, new ImportAuthority(s.Writer.User));
            Task<SpaceExcelCadApplyDto> Read() => service.GetAsync(s.Fixture.VersionId, s.Input.MatchJobId, s.Job.Id);
            Assert.Equal(original, await Read());
            foreach (var table in tables)
            {
                var revoke = $"REVOKE SELECT ON {table} FROM {group}";
                await s.Db.Database.ExecuteSqlRawAsync(revoke);
                var denied = await Assert.ThrowsAsync<PostgresException>(Read);
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
                var grant = $"GRANT SELECT ON {table} TO {group}";
                await s.Db.Database.ExecuteSqlRawAsync(grant);
            }
            Assert.Equal(original, await Read());
            var leave = $"REVOKE {group} FROM {login}";
            await s.Db.Database.ExecuteSqlRawAsync(leave);
            var left = await Assert.ThrowsAsync<PostgresException>(Read);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, left.SqlState);
            await reader.Database.ExecuteSqlRawAsync("RESET ROLE");
        });

    // 只授原编号查回实际读取的对象。返回的空间表逐张撤权都应失败，说明清单没有多列。
    private static async Task<string[]> GrantImportReader(SpaceContext db, string member)
    {
        using var quote = new NpgsqlCommandBuilder();
        var group = quote.QuoteIdentifier(member + "_group");
        var login = quote.QuoteIdentifier(member);
        using var main = new CP6.Core.EFDbContext.CP6Context(new DbContextOptionsBuilder<CP6.Core.EFDbContext.CP6Context>()
            .UseNpgsql(db.Database.GetDbConnection()).Options, new TenantContext { CurrentTenantId = db.CurrentTenantId });
        var identity = string.Join(",", new[] { "Sys_User", "Sys_Tenant", "Sys_Dept", "Sys_Role", "Sys_UserRole", "Sys_RoleMenu",
            "Sys_Menu", "Sys_MenuAction", "Sys_RoleAction", "Sys_RoleDataScope", "Sys_RoleFieldPerm" }.Select(name =>
        {
            var entity = main.Model.GetEntityTypes().Single(e => e.ClrType.Name == name);
            return quote.QuoteIdentifier(entity.GetSchema() ?? "public") + "." + quote.QuoteIdentifier(entity.GetTableName()!);
        }));
        var space = new[] { "Space_Model", "Space_ModelVersion", "Space_ModelSource", "Space_Job", "Space_JobAttempt", "Space_JobStep",
            "Space_ElementCommandBatch", "Space_ElementCommandRecord", "Space_Artifact", "Space_File" }
            .Select(name => "public." + quote.QuoteIdentifier(name)).ToArray();
        var grants = $"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {login} NOLOGIN;
            GRANT {group} TO {login};
            GRANT USAGE ON SCHEMA public,cp6_authentication_v1,cp6_platform_admin_guard_v1 TO {group};
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire() TO {group};
            GRANT SELECT,UPDATE ON cp6_platform_admin_guard_v1.root TO {group};
            GRANT SELECT ON {identity},{string.Join(",", space)} TO {group};
            """;
        await db.Database.ExecuteSqlRawAsync(grants);
        return space;
    }

    private async Task WithImportCommit(Func<ImportCommitCase, Task> verify, bool loseAck = false, string? phase = null,
        bool template = false)
    {
        await using var writer = await Seed();
        var (site, _, _, _) = await SourceOriginal(writer);
        var menu = await GrantSpaceDesignActions(writer, "model:edit", "model:read", "model:publish");
        var execution = new SpaceDesignExecution(writer.Tenant, writer.User);
        var connection = writer.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, execution);
        await db.Database.MigrateAsync();
        var (version, floor, lease) = await SeedSpaceDesignDraft(db, execution, site);
        var root = NewUnderlayFileRoot();
        var files = Path.Combine(root, "files");
        var signals = Path.Combine(root, "signals");
        Directory.CreateDirectory(signals);
        var settings = SpaceDesignSettings(writer.Tenant, site);
        settings["Space__Files__RootPath"] = files;
        settings[ImportFixtureStartup.Flag] = "1";
        settings["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = "CP6.Tests";
        settings["DOTNET_STARTUP_HOOKS"] = typeof(SpaceSourceMetadataWorkerFixture).Assembly.Location;
        settings[SpaceSourceMetadataWorkerFixture.RootVariable] = signals;
        if (loseAck) settings[SpaceSourceMetadataWorkerFixture.FaultVariable] = "apply";
        if (phase != null) settings[SpaceSourceMetadataWorkerFixture.PhaseVariable] = phase;
        await using var host = await AuthenticationApiProcess.Start(connection, settings);
        var actor = await Login(host, writer);
        if (template)
        {
            var asset = SpaceAsset.CreateTenant(writer.Tenant, "RACK-PIN", "导入模板", "Rack", null, writer.User, DateTime.UtcNow);
            db.AddRange(asset, SpaceAssetVersion.CreateReady(asset, 1, SpaceAssetFormat.Parametric, "{}", null, null,
                new string('a', 64), writer.User, DateTime.UtcNow));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        var fixture = await PrepareExcelCadWorkerApply(host, actor, db, execution, version, floor, lease, files, signals,
            template ? "rack-pin" : null);
        var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == fixture.JobId);
        var input = JsonSerializer.Deserialize<SpaceExcelCadApplyJobPayload>(job.PayloadJson, ExcelCadJson)!;
        db.ChangeTracker.Clear();
        await verify(new(writer, site, menu, db, execution, host, actor, files, signals, fixture, job, input));
    }

    private sealed class NoSessionAuthority : ISpaceDesignWriteAuthority
    {
        public Task AuthorizeAsync(SpaceContext context, string permission, CancellationToken ct, string? additionalPermission = null)
        {
            Assert.Equal("space:model:read", permission);
            Assert.Null(additionalPermission);
            return Task.CompletedTask;
        }

        public Task ConfirmSessionAsync(SpaceContext context, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed record ImportCommitCase(Harness Writer, Guid Site, int Menu, SpaceContext Db,
        SpaceDesignExecution Execution, AuthenticationApiProcess Host, Dictionary<string, string> Actor,
        string Files, string Signals, ApplyWorkerFixture Fixture, SpaceJob Job, SpaceExcelCadApplyJobPayload Input)
    {
        internal string Path => $"{Fixture.Confirmation.Path}/{Job.Id:D}";

        internal Task<ApplyWorkerSnapshot> Snapshot() => ReadExcelCadApplySnapshot(Db, Files, Fixture);

        // 后台续租会独立更新作业租约时间，其余字段都不应因查询而变化。
        internal async Task<string> Stamp()
        {
            var value = JsonSerializer.SerializeToNode(new
            {
                State = await Snapshot(),
                Lease = await Db.EditLeases.AsNoTracking().SingleAsync(x => x.LeaseId == Input.LeaseId)
            })!;
            foreach (var name in new[] { "LockedAtUtc", "LockExpiresAtUtc", "LeaseRevision", "RowVersion" })
                value["State"]!["Job"]!.AsObject().Remove(name);
            return value.ToJsonString();
        }

        internal SpaceExcelCadApplyService Service(SpaceContext context, ISpaceDesignWriteAuthority authority) =>
            new(context, Execution, new UnderlayTestSiteAccess(Site),
                ImportFiles(new FileSystemSpaceFileStore(new SpaceFileStorageOptions { RootPath = Files })),
                new SystemSpaceClock(), authority);

        internal Task<HttpResponseMessage> Get(string? path = null, Dictionary<string, string>? actor = null) =>
            Host.Send(OperationsRequest(actor ?? Actor, HttpMethod.Get, path ?? Path));

        internal async Task<SpaceExcelCadApplyDto> Read(string? path = null)
        {
            using var response = await Get(path);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return await ReadExcelCadResponse<SpaceExcelCadApplyDto>(response, HttpStatusCode.OK);
        }
    }

    // 只在隔离库里改动已提交的原件。用独立连接绕开触发器，改完按最初抄下的整行恢复。
    private sealed class ImportEvidence(NpgsqlConnection connection, ImportCommitCase s, Guid step) : IAsyncDisposable
    {
        private static readonly string[] Tables = ["Space_ElementCommandRecord", "Space_ElementCommandBatch", "Space_JobStep",
            "Space_JobAttempt", "Space_Job", "Space_ModelSource", "Space_Artifact"];

        internal Guid Copy { get; } = Guid.NewGuid();

        internal string DropSteps => $"""DELETE FROM public."Space_JobStep" WHERE "Id"='{step}';""";

        internal string DropBatch => $"""
            DELETE FROM public."Space_ElementCommandRecord" WHERE "CommandBatchId"='{s.Fixture.BatchId}';
            DELETE FROM public."Space_ElementCommandBatch" WHERE "Id"='{s.Fixture.BatchId}';
            """;

        internal string CopyStep => $"""
            CREATE TEMP TABLE copied_step AS SELECT * FROM public."Space_JobStep" WHERE "Id"='{step}';
            CREATE TEMP TABLE copied_attempt AS SELECT * FROM public."Space_JobAttempt" WHERE "JobId"='{s.Job.Id}';
            UPDATE copied_attempt SET "Id"='{Copy}',"AttemptNo"="AttemptNo"+1;
            UPDATE copied_step SET "Id"='{Copy}',"AttemptId"='{Copy}';
            INSERT INTO public."Space_JobAttempt" SELECT * FROM copied_attempt;
            INSERT INTO public."Space_JobStep" SELECT * FROM copied_step;
            """;

        internal static string Checkpoint(string json) =>
            $"\"CheckpointJson\"='{json}',\"OutputHash\"='{ExcelCadHash(Encoding.UTF8.GetBytes(json))}'";

        internal static string Response(string json) => $"\"ResponseJson\"='{json}'";

        internal static async Task<ImportEvidence> Capture(ImportCommitCase s)
        {
            var connection = new NpgsqlConnection(s.Writer.Db.Database.GetConnectionString()!);
            await connection.OpenAsync();
            var value = new ImportEvidence(connection, s, (await s.Snapshot()).Steps.Single().Id);
            await value.Run("SET session_replication_role=replica;" + string.Concat(Tables.Select(table =>
                $"""CREATE TEMP TABLE "saved_{table}" AS SELECT * FROM public."{table}" WHERE "TenantId"='{s.Writer.Tenant}';""")));
            return value;
        }

        internal async Task Run(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        internal Task Reset(bool keepUndo = false) => Run(keepUndo
            // 撤销留下的来源状态和其余原件不动，只补回删掉的撤销批次。
            ? """INSERT INTO public."Space_ElementCommandBatch" SELECT * FROM undone"""
            : string.Concat(Tables.Select(table =>
                $"""DELETE FROM public."{table}" WHERE "TenantId"='{s.Writer.Tenant}';INSERT INTO public."{table}" SELECT * FROM "saved_{table}";""")));

        public ValueTask DisposeAsync() => connection.DisposeAsync();
    }
}
