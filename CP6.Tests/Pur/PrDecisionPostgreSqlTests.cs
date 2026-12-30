using System.Text.Json;
using CP6.Core.Services.Pur;
using CP6.WebApi.Controllers.Pur;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_created_control_is_current_and_closed_owner_has_no_effect()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var api = RevisionController(f.Owner);
        var resource = RevisionValue(await api.Create(Element(f.Manual), default),201).GetProperty("resource");
        var pr = resource.GetProperty("id").GetGuid();
        var validation = RevisionValue(await api.Validation(pr,default));
        Assert.Equal(validation.GetProperty("rowVersion").GetString(),resource.GetProperty("rowVersion").GetString());
        Assert.False(validation.GetProperty("canSubmit").GetBoolean());
        Assert.Equal(0,await PrCount(h,"outbox"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b2_inbox_and_application_are_separate_durable_originals()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var pr = (await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var source = new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]);
        var id = Guid.NewGuid();
        var api = RevisionController(PrOwner(h,h.Db,f.Participant,approval:source),id);
        var context = RevisionValue(await api.ApprovalContext(pr,default));
        RevisionValue(await api.Submit(pr,SubmitBody(id,context),default),202);
        Assert.Equal(1,await PrCount(h,"submissions"));
        Assert.Equal(0,await PrCount(h,"decision_inbox"));
        Assert.Equal(0,await PrCount(h,"application_receipts"));
    }
}
