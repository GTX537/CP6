using System.Net;
using System.Text;
using System.Text.Json;
using CP6.Entity.DomainModels.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task QualityInspection_legacy_HTTP_replays_identical_open_body_and_invalid_type()
    {
        await using var h=await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        foreach(var action in new[]{"query","add","edit"})await EngineeringAction(h,"mes-quality-inspection",action);
        await EngineeringAction(h,"mes-work-order","query");
        var work=new WorkOrder{WorkOrderNo="QAP-LEGACY-HTTP",ProductCd="LEGACY",Creator="price-owner"};
        h.Db.WorkOrders.Add(work);await h.Db.SaveChangesAsync();h.Db.ChangeTracker.Clear();
        await using var host=await StartCatalogue(h);var cookies=await Login(host,h);
        const string path="api/mes/inspections";
        const string wire="""{"workOrderNo":"QAP-LEGACY-HTTP","inspectorCd":"QC","inspectionType":1,"policyRef":"unused-old-extension","items":[]}""";
        async Task<(int Status,string Body)> Submit(string text)
        {
            using var request=OperationsRequest(cookies,HttpMethod.Post,path);
            request.Content=new StringContent(text,Encoding.UTF8,"application/json");
            using var response=await host.Send(request);
            return ((int)response.StatusCode,await response.Content.ReadAsStringAsync());
        }
        Task<int> Counter() => h.Db.MesSequences.Where(x=>x.SeqKey=="QC" && x.SeqDate=="*")
            .Select(x=>x.CurrentValue).SingleOrDefaultAsync();
        var beforeFirst=await Counter();
        Assert.Equal(0,beforeFirst);
        var valid=await Submit(wire);
        Assert.Equal((int)HttpStatusCode.OK,valid.Status);
        var invalid=await Submit(wire.Replace("\"inspectionType\":1","\"inspectionType\":\"不是整数\""));
        Assert.Equal(400,invalid.Status);
        var detail=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(invalid.Body)!;
        detail.Remove("traceId");
        var inspections=await h.Db.QualityInspections.CountAsync();
        Assert.Equal(1,inspections);
        // 逐次走同一旧入口，保留全局序号在 0、1、2 时的原始回包，供不同初值的主线重放对照。
        var replays=new List<object>();
        for(var expected=1;expected<=2;expected++)
        {
            var before=await Counter();
            Assert.Equal(expected,before);
            var replay=await Submit(wire);
            Assert.Equal((int)HttpStatusCode.OK,replay.Status);
            replays.Add(new {before,replay.Status,replay.Body});
        }
        var finalCount=await h.Db.QualityInspections.CountAsync();
        Assert.Equal(3,finalCount);
        await DeviceEvidence("wp09-01-legacy-http.json",new{wire,valid.Status,valid.Body,invalidStatus=invalid.Status,invalidBody=invalid.Body,
            normalizedInvalid=JsonSerializer.Serialize(detail),inspections,beforeFirst,replays,finalCount});
    }
}
