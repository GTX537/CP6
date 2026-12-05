using System.Numerics;
using System.Text.Json;
using static CP6.Core.Services.Wms.StockKernel.StockDirectMoveValuesV1;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockPostingConversionV1(ReturnStockCodeV1 From, ReturnStockCodeV1 To, BigInteger Numerator, BigInteger Denominator);

internal static partial class StockPostingManifestV1
{
    private static bool ValidKey(string? value,int max) => !string.IsNullOrWhiteSpace(value) && value.Length<=max &&
        !value.Any(char.IsControl);
    private static bool IsDigest(string? value) => value is { Length:64 } && value.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9');
    private static bool Evidence(FulfilmentRefV1? value) => value!=null && ValidKey(value.Owner,64) && ValidKey(value.Id,160) &&
        ValidKey(value.Version,100) && IsDigest(value.Digest);
    private static bool Code(ReturnStockCodeV1? value) => value!=null && ValidKey(value.Id,100) && ValidKey(value.Version,64);
    private static bool Source(ReturnStockWireSourceV1? value) => value!=null && ValidKey(value.Producer,64) &&
        ValidKey(value.SourceKind,40) && ValidKey(value.DocumentId,160) && ValidKey(value.LineId,160) &&
        ValidKey(value.ExecutionKey,160) && ValidKey(value.SourceVersion,100);

    private static JsonElement Field(JsonElement value,string name) => value.ValueKind==JsonValueKind.Object &&
        value.TryGetProperty(name,out var field) ? field : throw Mismatch();

    private static void Exact(JsonElement value,params string[] fields)
    {
        if (value.ValueKind!=JsonValueKind.Object) throw Mismatch();
        var names=value.EnumerateObject().Select(p=>p.Name).ToArray();
        if (names.Length!=fields.Length || !names.ToHashSet(StringComparer.Ordinal).SetEquals(fields)) throw Mismatch();
    }

    private static bool Original(JsonElement value) => value.ValueKind==JsonValueKind.Object &&
        Evidence(value.Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json));
    private static void CheckPlace(JsonElement place)
    {
        var kind=RequiredString(place,"kind");
        if (kind=="LOCATION") { Exact(place,"kind","warehouseId","locationId"); return; }
        var field=kind switch { "TRANSIT"=>"transitAccountRef","EXTERNAL"=>"custodyReceiptRef",
            "CONSUMED"=>"consumptionRef","VOID"=>"correctionRef",_=>throw Mismatch() };
        Exact(place,"kind",field);
        if (!Original(Field(place,field))) throw Mismatch();
    }

    private static void Dimensions(JsonElement value,ReturnStockCodeV1 unit)
    {
        Exact(value,"siteId","productRef","technicalIdentity","owner","originPurposeRef","baseUomRef","precisionPolicyRef",
            "lot","serialRef","handlingUnitRef");
        var d=value.Deserialize<ReturnStockDimensionsV1>(RmaFormalStoreV1.Json);
        if (d==null || d.SiteId==Guid.Empty || d.BaseUomRef!=unit || !Evidence(d.ProductRef) || !Code(d.OriginPurposeRef) ||
            !Code(d.PrecisionPolicyRef) || d.Owner?.Kind is not ("SELF" or "CUSTOMER") || !Evidence(d.Owner.Reference) ||
            d.SerialRef!=null && !Evidence(d.SerialRef) || d.HandlingUnitRef!=null && !Evidence(d.HandlingUnitRef)) throw Mismatch();
        if (d.TechnicalIdentity is not {} technical || !(technical.Kind switch
            { "KNOWN"=>Evidence(technical.RevisionRef) && technical.ApplicabilityRef==null,
              "NOT_APPLICABLE"=>technical.RevisionRef==null && Evidence(technical.ApplicabilityRef),_=>false })) throw Mismatch();
        if (d.Lot is not {} lot || !(lot.Kind switch
            { "TRACKED"=>ValidKey(lot.LotId,160) && ValidKey(lot.LotCode,160) && lot.PolicyRef==null,
              "NOT_TRACKED"=>lot.LotId==null && lot.LotCode==null && Evidence(lot.PolicyRef),_=>false })) throw Mismatch();
    }

    private static void RequireBusinessLine(string kind,JsonElement line,ReturnStockPartV1 part)
    {
        string[] fields=kind switch
        {
            "RECEIPT"=>["dimensions","destination","qualityBasis"],
            "ADJUSTMENT"=>["direction","dimensions","place","spans","countOrDisposalDecision"],
            "SHIP" or "CONSUME"=>["spans","sourcePlace","destination","reservationMode","claimSpends","freeIssueAuthority"],
            "RETURN"=>["spans","sourcePlace","destination","retainedClaimIds","returnQuality"],
            _=>["spans","sourcePlace","destination","retainedClaimIds"]
        };
        Exact(line,["clientLineKey","inputQuantity","sourceUse",..fields]);
        Exact(Field(line,"sourceUse"),"source","allowanceRef","inputUomRef","conversionRef");
        if (line.TryGetProperty("sourcePlace",out var from)) CheckPlace(from);
        if (line.TryGetProperty("destination",out var to)) CheckPlace(to);
        if (line.TryGetProperty("place",out var place)) CheckPlace(place);
        if (line.TryGetProperty("dimensions",out var dimensions))
        {
            if (kind=="ADJUSTMENT" && RequiredString(line,"direction")=="LOSS")
            { if (dimensions.ValueKind!=JsonValueKind.Null) throw Mismatch(); }
            else Dimensions(dimensions,part.BaseUomRef);
        }
        if (line.TryGetProperty("qualityBasis",out var quality))
        {
            Exact(quality,"kind","policyRef");
            if (!Original(Field(quality,"policyRef"))) throw Mismatch();
        }
        if (line.TryGetProperty("returnQuality",out var returned))
        {
            Exact(returned,"kind","basisRef");
            if (!Original(Field(returned,"basisRef")) || RequiredString(Field(line,"sourcePlace"),"kind") is not ("EXTERNAL" or "TRANSIT"))
                throw Mismatch();
        }
        if (line.TryGetProperty("countOrDisposalDecision",out var decision) && !Original(decision)) throw Mismatch();
        if (line.TryGetProperty("retainedClaimIds",out var retained))
        {
            if (retained.ValueKind!=JsonValueKind.Array) throw Mismatch();
            var ids=new HashSet<Guid>();
            foreach(var id in retained.EnumerateArray())
                if (id.ValueKind!=JsonValueKind.String || !id.TryGetGuid(out var key) || key==Guid.Empty || !ids.Add(key)) throw Mismatch();
        }
        if (kind is "SHIP" or "CONSUME") RequireClaimSpend(line);
    }

    private static void RequireClaimSpend(JsonElement line)
    {
        var claims=Field(line,"claimSpends");
        if (claims.ValueKind!=JsonValueKind.Array) throw Mismatch();
        var basis=Field(line,"freeIssueAuthority");
        if (RequiredString(line,"reservationMode")=="AUTHORIZED_FREE")
        {
            if (claims.GetArrayLength()!=0 || !Original(basis)) throw Mismatch();
            return;
        }
        if (RequiredString(line,"reservationMode")!="CONSUME_OWN_CLAIM" || claims.GetArrayLength() is 0 or >500 ||
            basis.ValueKind!=JsonValueKind.Null) throw Mismatch();
        var used=new List<ReturnStockSpanV1>();
        var bindings=new HashSet<(Guid,Guid)>();
        foreach(var claim in claims.EnumerateArray())
        {
            Exact(claim,"claimId","expectedClaimRevision","bindingId","spans");
            if (!Guid.TryParseExact(RequiredString(claim,"claimId"),"D",out var id) || id==Guid.Empty ||
                !Guid.TryParseExact(RequiredString(claim,"bindingId"),"D",out var binding) || binding==Guid.Empty || !bindings.Add((id,binding)) ||
                !long.TryParse(RequiredString(claim,"expectedClaimRevision"),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out var revision) || revision<1)
                throw Mismatch();
            var ranges=Field(claim,"spans").Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json);
            if (ranges==null || ranges.Length==0 || ranges.Length+used.Count>2000) throw Mismatch();
            used.AddRange(ranges);
        }
        static IEnumerable<(Guid Root,BigInteger From,BigInteger To)> Union(IEnumerable<ReturnStockSpanV1> spans)
        {
            foreach(var root in spans.GroupBy(s=>s.RootId).OrderBy(g=>g.Key))
            {
                BigInteger first=-1,last=-1;
                foreach(var s in root.OrderBy(s=>Number(s.From)))
                {
                    var start=Number(s.From); var end=Number(s.To);
                    if (root.Key==Guid.Empty || end<=start || start<last) throw Mismatch();
                    if (last!=start)
                    {
                        if (first>=0) yield return (root.Key,first,last);
                        first=start;
                    }
                    last=end;
                }
                if (first>=0) yield return (root.Key,first,last);
            }
        }
        var selected=Field(line,"spans").Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json) ?? throw Mismatch();
        if (!Union(used).SequenceEqual(Union(selected))) throw Mismatch();
    }
}
