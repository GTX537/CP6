using System.Net;
using System.Text;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task QualityFinal_old_closed_policy_entry_rejects_extra_mapping_before_writing()
    {
        await using var h=await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        foreach(var action in new[]{"query","add"}) await EngineeringAction(h,"mes-quality-inspection",action);
        await using var host=await StartCatalogue(h);
        var cookies=await Login(host,h);
        const string path="api/mes/inspections/policy/entries";
        const string wire="""{"operationId":"AB733D35-A647-4310-A930-998C6A1C00BA","expectedTaskContext":"extra-to-closed-contract"}""";
        using var req=OperationsRequest(cookies,HttpMethod.Post,path);
        req.Content=new StringContent(wire,Encoding.UTF8,"application/json");
        using var res=await host.Send(req);
        var bytes=await res.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.BadRequest,res.StatusCode);
        Assert.Contains("QAP_COMMAND_INVALID",Encoding.UTF8.GetString(bytes));
        Assert.Equal(0,await h.Db.QualityInspections.CountAsync());
        await DeviceEvidence("wp09-02-legacy-strict.json",new {path,wire,status=(int)res.StatusCode,bodyHex=Convert.ToHexString(bytes),effects=0});
    }
}
