using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptProviderV1 : IQualityPurchaseAdmissionSourceV1
{
    Task<PurchaseQualityBasisV1?> IQualityPurchaseAdmissionSourceV1.HoldPurchaseForAdmissionAsync(ReceiptAdmission admission,
        OperationsAccessV1 reader, ReturnStockWireSourceV1 source, string part, CancellationToken ct) =>
        HoldPurchaseForAdmissionAsync(admission, reader, source, part, ct);

    Task<QualityMappedSourceCutV1?> IQualityPurchaseAdmissionSourceV1.HoldMappingForAdmissionAsync(ReceiptAdmission admission,
        OperationsAccessV1 reader, EngineeringSourceRefV1 source, string part, CancellationToken ct) =>
        HoldMappingForAdmissionAsync(admission, reader, source, part, ct);

    Task<QualityPolicySourceCutV1?> IQualityPurchaseAdmissionSourceV1.ReadAuthorizedCurrentForAdmissionAsync(ReceiptAdmission admission,
        OperationsAccessV1 reader, EngineeringSourceRefV1 source, CancellationToken ct) =>
        ReadAuthorizedCurrentForAdmissionAsync(admission, reader, source, ct);
}
