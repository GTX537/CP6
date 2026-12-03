using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Mes;

public partial class QualityInspectionService
{
    public Task<QualityPolicyInspectionReceiptV1> RecordPolicyAsync(QualityPolicyInspectionCommandV1 command,CancellationToken ct) =>
        RecordPolicyAsync(command,null,ct);

    public Task<QualityPolicyInspectionReceiptV1> RecordMappedPolicyAsync(QualityMappedInspectionCommandV1 command,CancellationToken ct)
    {
        if (!EngineeringProductValuesV1.ValidDigest(command?.ExpectedTaskContext)) throw Error("QAP_COMMAND_INVALID",400);
        return RecordPolicyAsync(command!.Entry,command.ExpectedTaskContext,ct);
    }

    private Task<QualityPolicyInspectionReceiptV1> RecordPolicyAsync(QualityPolicyInspectionCommandV1 command,string? expectedTaskContext,CancellationToken ct)
    {
        if (command?.Inspection == null || command.OperationId == Guid.Empty || command.Policy == null ||
            string.IsNullOrWhiteSpace(command.Inspection.WorkOrderNo) || command.ExpectedSource <= 0 || command.ExpectedCatalog <= 0)
            throw Error("QAP_COMMAND_INVALID",400);
        var policy = _policy ?? throw Error("QUALITY_POLICY_CONTEXT_UNAVAILABLE",503);
        var input = OperationsOwnerV1.Freeze(command);
        var bytes = expectedTaskContext == null ? MainOwnerOperationJournalV1.Encode(input) :
            MainOwnerOperationJournalV1.Encode(new QualityMappedInspectionCommandV1(input,expectedTaskContext));
        var action = input.InspectionNo == null ? "add" : "edit";
        return EngineeringIterationService.RetrySerialization(() => Owner.ExecuteAsync(OperationsOwnerV1.Quality,"query",true,async (a,t) =>
        {
            var dto = OperationsOwnerV1.Freeze(input.Inspection);
            var original = await policy.OriginalInspection(a,dto.WorkOrderNo,input.OperationId,bytes,t);
            if (original != null) return original;
            var writer = await a.ActionAsync(OperationsOwnerV1.Quality,action,t);
            var mes = await writer.SourceAsync(OperationsOwnerV1.Mes,t);
            await writer.RequireDefectLinks(dto.WorkOrderNo,dto.ProcessCd,null,mes,t);
            await writer.RequireActiveAssociations(null,dto.WorkOrderNo,t);
            var ticket = await policy.Enlist(_db,writer,dto.WorkOrderNo,t,expectedTaskContext);
            if (ticket.Source.EffectMapping != null && expectedTaskContext == null) throw Error("QAP_MAPPED_COMMAND_REQUIRED",409);
            var resolution = ticket.Resolution;
            if (ticket.Revision != input.ExpectedSource || resolution.Catalog != input.ExpectedCatalog) throw Error("EXPECTED_MISMATCH",409);
            if (resolution.Mode == "UNKNOWN") throw Error(resolution.Reason!);
            if (resolution.Mode != "REQUIRED" || resolution.Policy != input.Policy) throw Error("QAP_INSPECTION_NOT_AUTHORIZED");
            if (dto.ProcessCd != ticket.Source.ProcessCd || dto.InspectionType != ticket.Source.InspectionType ||
                dto.InspectionQty != Quantity(ticket.TaskContext?.Mapping.LocalExtent ?? ticket.Source.PopulationQuantity)) throw Error("QAP_SOURCE_MISMATCH");
            // 计划采用只能建立待检记录。专业实测与终判由任务 Owner 的结果合同承接。
            if (dto.OverallResult is not (null or 9) || dto.DispositionAction != null || dto.SampleQty != null ||
                dto.Items?.Count > 0) throw Error("QAP_MEASUREMENT_RECEIPT_REQUIRED");
            dto.OverallResult = 9;
            var guard = ticket.TaskContext == null ? null : await policy.BeginInspectionGuard(writer,ticket,input,t);
            var number = input.InspectionNo;
            if (number == null) number = await CreateCoreAsync(dto,writer.Actor,owned:true);
            else
            {
                await writer.RequireQualityInspection(number,mes,t);
                var old = await _db.QualityInspections.AsNoTracking().SingleAsync(q => q.InspectionNo == number,t);
                if (old.WorkOrderNo != dto.WorkOrderNo || old.OverallResult is not (null or 9) ||
                    await _db.QualityInspectionItems.AsNoTracking().AnyAsync(i => i.InspectionNo == number && !i.IsDeleted,t))
                    throw Error("QAP_PROFESSIONAL_HISTORY_PROTECTED",409);
                await UpdateCoreAsync(number,dto,writer.Actor,owned:true);
            }
            writer.AtCommit(token => writer.RequireQualityInspection(number,mes,token));
            var receipt = await policy.Record(writer,ticket,input.OperationId,number,bytes,t,expectedTaskContext);
            if (guard != null) await policy.RecordInspectionUse(writer,guard,receipt,t);
            return receipt;
        },ct),ct);
    }
}
