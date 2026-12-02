using CP6.Entity.DomainModels.Erp;
using CP6.Entity.DTOs;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CP6.Core.Services.Erp;

public partial class OrderService
{
    private OrderWriteOwnerV1 WriteOwner => _writeOwner?.Owns(_db)==true ? _writeOwner
        : throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE",503);

    internal static readonly FxConsumerRouteV1 OrderCreateFxRoute = new("ERP-ORD-01", "order-create", "TRANSACTION_FREEZE");

    private sealed class OrderFxRequest(FxUseCommandV1? command, Guid actor, byte[]? body, CancellationToken token)
    {
        internal FxUseCommandV1? Command { get; } = command;
        internal Guid Actor { get; } = actor;
        internal byte[]? Body { get; } = body;
        internal CancellationToken Token { get; } = token;
        internal string? Currency { get; set; }
        internal Guid? OriginalCommandId { get; set; }
    }

    private async Task<FxPublicationOwnerV1.UseStart?> PrepareOrderFxAsync(OrderDto dto, OrderFxRequest request)
    {
        if (_fxUse is null) return null;
        var currency = await _db.BusinessPartners.AsNoTracking().Where(row => row.BpCd == dto.CustomerCd && !row.IsDeleted)
            .Select(row => row.CurrencyCd).FirstOrDefaultAsync(request.Token);
        if (request.Command is null)
        {
            if (await _fxUse.IsBusinessRateRegistered(currency, request.Token))
                throw new OrderPriceCorrectionException("FX_USE_INTENT_REQUIRED", 409);
            return null;
        }
        if (string.IsNullOrWhiteSpace(dto.OrderDepartment) || dto.OrderDate is null)
            throw new OrderPriceCorrectionException("FX_USE_SCOPE_REQUIRED", 422);
        request.Currency = currency?.Trim().ToUpperInvariant();
        return await _fxUse.BeginUse(request.Command, OrderCreateFxRoute, request.Actor, dto.OrderDepartment.Trim(), request.Currency,
            DateOnly.FromDateTime(dto.OrderDate.Value), request.Body!, request.Token);
    }

    private async Task<string> CreateOwnedAsync(OrderDto dto) =>
        (await CreateOwnedCoreAsync(dto, null, CancellationToken.None)).OrderNo;

    private async Task<(string OrderNo, Guid? OriginalCommandId)> CreateOwnedCoreAsync(OrderDto dto,
        FxUseCommandV1? command, CancellationToken ct)
    {
        OrderFxRequest? request = null;
        var result=await WriteOwner.ExecuteCreateAsync(dto,command is not null,async (frozen,actor,subject) =>
        {
            request = new(command, subject, command is null ? null : MainOwnerOperationJournalV1.Encode(frozen), ct);
            foreach(var detail in frozen.Details)
            {
                detail.ApprovalStatus=0; detail.WfApprovalFlg=false; detail.McTransferFlg=false;
                detail.McOrderNo=null; detail.McOrderDetailNo=null; detail.Status=0;
            }
            return await CreateCoreAsync(frozen,actor,null,deferBridges:true,useRequest:request);
        },() => request?.OriginalCommandId.HasValue == true,ct);
        if (request?.OriginalCommandId is Guid original) return (result.Number, original);
        // Preserve the existing best-effort create hooks only after a confirmed authorized commit.
        // A hook failure cannot turn a known committed order into a retryable create failure.
        try { if(_wmsBridge is CP6.Core.Services.Wms.WmsBridgeHook wms)
                await wms.OnOrderCreatedOwnedAsync(result.Delegation!);
            else await _wmsBridge.OnOrderCreatedAsync(result.Number,result.UserName); }
        catch(Exception error) { _logger.LogError(error,"WMS create hook failed after committed order {Number}",result.Number); }
        try { if(_mesBridge is CP6.Core.Services.Mes.MesBridgeHook mes)
                await mes.OnOrderCreatedOwnedAsync(result.Delegation!);
            else await _mesBridge.OnOrderCreatedAsync(result.Number,result.UserName); }
        catch(Exception error) { _logger.LogError(error,"MES create hook failed after committed order {Number}",result.Number); }
        return (result.Number, command?.CommandId);
    }
    private async Task UpdateOwnedAsync(string number,OrderDto dto)
    {
        await WriteOwner.ExecuteAsync("edit",number,dto,async (frozen,actor) =>
        { await UpdateCoreAsync(number,frozen!,actor,preserveOwners:true); return number; });
    }
    private async Task DeleteOwnedAsync(string number,byte[]? version)
    {
        var frozen=version?.ToArray();
        await WriteOwner.ExecuteAsync("del",number,null,async (_,actor) =>
        { await DeleteCoreAsync(number,frozen,actor); return number; });
    }
    private static void PreserveOrderDetailAuthority(OrderDetail row,OrderDetail? prior)
    {
        if(prior==null)
        {
            row.Status=0; row.McOrderNo=null; row.McOrderDetailNo=null;
            row.McTransferFlg=false; row.WfApprovalFlg=false; row.ApprovalStatus=0;
            return;
        }
        // Full replacement retains the identity of each stored business line, never the request's creator/status.
        row.Id=prior.Id; row.Creator=prior.Creator; row.CreateDate=prior.CreateDate; row.IsDeleted=prior.IsDeleted;
        row.McOrderNo=prior.McOrderNo; row.McOrderDetailNo=prior.McOrderDetailNo; row.Status=prior.Status;
        row.McTransferFlg=prior.McTransferFlg; row.WfApprovalFlg=prior.WfApprovalFlg; row.ApprovalStatus=prior.ApprovalStatus;
        row.ShippedQty=prior.ShippedQty; row.ShipStatus=prior.ShipStatus; row.LastShipDate=prior.LastShipDate;
        row.LastOutboundNo=prior.LastOutboundNo; row.BackorderQty=prior.BackorderQty;
    }
}
