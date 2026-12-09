using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResourceMasterPatchV1(
    JsonElement Name = default, JsonElement Manufacturer = default, JsonElement Model = default,
    JsonElement Remarks = default, JsonElement InstallDate = default, JsonElement LastMaintenanceDate = default,
    JsonElement NextMaintenanceDate = default)
{
    internal ResourceSourcePatchV1[] Changes()
    {
        var changes = new List<ResourceSourcePatchV1>(7);
        Add("name", Name);
        Add("manufacturer", Manufacturer);
        Add("model", Model);
        Add("remarks", Remarks);
        Add("installDate", InstallDate);
        Add("lastMaintenanceDate", LastMaintenanceDate);
        Add("nextMaintenanceDate", NextMaintenanceDate);
        if (changes.Count == 0) throw Error("RESOURCE_PATCH_INVALID", 400);
        return changes.ToArray();

        void Add(string field, JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Undefined) return;
            if (value.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
                throw Error("RESOURCE_PATCH_INVALID", 400);
            changes.Add(new(field, value.GetString()));
        }
    }
}

public sealed record ResourceMasterOperationV1(Guid OperationId, Guid ResourceId, string Kind, string State, ResourceSourceResultV1? Result = null);

public sealed partial class ResourceWriteGateV1
{
    private const string WriteJournal = "Main.Mes.ResourceControl.v1";
    private const string MasterContract = "Main.Mes.ResourceControl.master.v1";

    public Task<ResourceSourceResultV1> PatchMasterAsync(string kind, Guid id, Guid commandId, ResourceMasterPatchV1 input,
        string? conditionHeader, CancellationToken ct = default)
    {
        if (id == Guid.Empty || commandId == Guid.Empty || input is null) throw Error("RESOURCE_COMMAND_INVALID", 400);
        var changes = input.Changes();
        var bytes = MainOwnerOperationJournalV1.Encode(new { kind, id, changes });
        var journal = new MainOwnerOperationJournalV1(db);

        return RetryAsync(Execute, ct);

        Task<ResourceSourceResultV1> Execute()
        {
            MainOwnerOperationJournalV1.Original? original = null;
            return Authority.ExecuteAsync(Resource(kind), "edit", true, async (access, token) =>
            {
                if (original is not null)
                    return await ReadMasterOriginal(access, kind, id, commandId, original, bytes, token);

                var source = new ResourceSourceStoreV1(db);
                await source.Fence(true, token);
                await access.RequireResourceSource(db, kind, id, token);
                await RequireWriteAsync(access, kind, id, conditionHeader, token);
                var before = await source.Read(access, kind, id, null, token);
                await ResourceSourceOwnerV1.ApplyMasterPatchAsync(db, access, kind, new(commandId, before.Reference, changes), token);
                var after = await source.Read(access, kind, id, null, token);
                var result = new ResourceSourceResultV1(commandId, kind, id, after.Reference.Version, after.Reference.Digest,
                    before.Reference != after.Reference);
                await journal.Store(WriteJournal, MasterContract, commandId, access.ActorId, bytes, result, [id],
                    new { action = "patch-resource-master", before = before.Reference, after = after.Reference, result.Changed }, token);
                return result;
            }, ct, actionAtFence: async token =>
            {
                await ResourceGateLocksV1.Command(db, commandId, token);
                original = await journal.Read(WriteJournal, commandId, token);
                return original is null ? "edit" : "query";
            });
        }
    }

    public Task<ResourceMasterOperationV1> ReadMasterOperationAsync(string kind, Guid id, Guid commandId,
        CancellationToken ct = default)
        => MasterOperationAsync(kind, id, commandId, false, ct);

    public Task<ResourceMasterOperationV1> CloseMasterOperationAsync(string kind, Guid id, Guid commandId, CancellationToken ct = default)
        => MasterOperationAsync(kind, id, commandId, true, ct);

    private async Task<ResourceMasterOperationV1> MasterOperationAsync(string kind, Guid id, Guid commandId, bool close,
        CancellationToken ct)
    {
        if (id == Guid.Empty || commandId == Guid.Empty) throw ResourceGateStoreV1.NotFound();
        try
        {
            return await Authority.ExecuteAsync(Resource(kind), "query", close, async (access, token) =>
            {
                if (close) await ResourceGateLocksV1.Command(db, commandId, token);
                await RequireMasterRead(access, kind, id, token);
                var journal = new MainOwnerOperationJournalV1(db);
                var original = await journal.Read(WriteJournal, commandId, token);
                if (original is null)
                {
                    if (!close) throw ResourceGateStoreV1.NotFound();
                    var closed = new ResourceMasterOperationV1(commandId, id, kind, "CLOSED");
                    await journal.Store(WriteJournal, MasterContract, commandId, access.ActorId, null, closed, [id],
                        new { action = "close-uncommitted-resource-master-patch", kind, id }, token);
                    return closed;
                }
                if (original.State == "CLOSED")
                {
                    RequireMasterOwner(access, id, original);
                    return ReadClosedMaster(kind, id, commandId, original);
                }
                return new ResourceMasterOperationV1(commandId, id, kind, "COMMITTED",
                    await ReadMasterOriginal(access, kind, id, commandId, original, null, token));
            }, ct, readOnlyAuthorityFence: !close);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw ResourceGateStoreV1.NotFound();
        }
    }

    private async Task<ResourceSourceResultV1> ReadMasterOriginal(OperationsAccessV1 access, string kind, Guid id, Guid commandId,
        MainOwnerOperationJournalV1.Original original, byte[]? input, CancellationToken ct)
    {
        RequireMasterOwner(access, id, original);
        await RequireMasterRead(access, kind, id, ct);
        if (original.State == "CLOSED")
        {
            ReadClosedMaster(kind, id, commandId, original);
            throw Error("ORIGINAL_OPERATION_CLOSED", 409);
        }
        if (original.State != "COMMITTED") throw ResourceGateStoreV1.NotFound();
        var result = JsonSerializer.Deserialize<ResourceSourceResultV1>(original.Result);
        if (result is null || result.OperationId != commandId || result.Kind != kind || result.ObjectId != id)
            throw ResourceGateStoreV1.NotFound();

        if (input is not null && !MainOwnerOperationJournalV1.Matches(original, input))
            throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
        return result;
    }

    private static void RequireMasterOwner(OperationsAccessV1 access, Guid id, MainOwnerOperationJournalV1.Original original)
    {
        if (original.Actor != access.ActorId || original.Contract != MasterContract || !original.Objects.SequenceEqual(new[] { id }))
            throw ResourceGateStoreV1.NotFound();
    }

    private static ResourceMasterOperationV1 ReadClosedMaster(string kind, Guid id, Guid commandId,
        MainOwnerOperationJournalV1.Original original)
    {
        var result = JsonSerializer.Deserialize<ResourceMasterOperationV1>(original.Result);
        if (result is null || result.OperationId != commandId || result.ResourceId != id || result.Kind != kind || result.State != "CLOSED")
            throw ResourceGateStoreV1.NotFound();
        return result;
    }

    private async Task RequireMasterRead(OperationsAccessV1 access, string kind, Guid id, CancellationToken ct)
    {
        try
        {
            var source = new ResourceSourceStoreV1(db);
            await source.FenceReadWithinOwnerAsync(ct);
            var latest = await source.Read(access, kind, id, null, ct);
            if (!latest.SourcePresent || latest.Source.GetProperty("control").GetProperty("isDeleted").GetBoolean())
                throw ResourceGateStoreV1.NotFound();
            await ResourceGateLocksV1.Root(db, kind, id, ct);
            var effect = await new ResourceGateStoreV1(db).Effect(kind, id, null, ct);
            if (effect is not null) await RequireSite(access, effect.Site, ct, requireCurrent: false);
            access.AtCommit(last => access.RequireResourceSource(db, kind, id, last));
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw ResourceGateStoreV1.NotFound();
        }

    }
}
