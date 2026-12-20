using System.Text;
using System.Text.Json;
using CP6.Core.Auth;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using CP6.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace CP6.WebApi.Controllers.Fin;

/// <summary>资产卡片 REST（A3 §7.2）。建档采番 FA、起折期=购置次月；启用定格；GetSchedule 前瞻计划。</summary>
[ApiController]
[Route("api/fin/asset-card")]
[Authorize]
public class AssetCardController : ControllerBase
{
    private readonly CP6Context _db;
    private readonly IFinSequenceService _seq;
    private readonly IAssetDepreciationService _dep;

    public AssetCardController(CP6Context db, IFinSequenceService seq, IAssetDepreciationService dep)
    {
        _db = db; _seq = seq; _dep = dep;
    }

    private IActionResult Ok2(object? data = null) => Ok(new { code = 0, message = "OK", data });
    private IActionResult Fin(FinResult r) => r.Ok ? Ok2() : BadRequest(new { code = 400, message = r.Code, args = r.Args });

    [HttpGet]
    [RequirePermission("fin-asset-card", "view")]
    public async Task<IActionResult> List([FromQuery] Guid? categoryId, [FromQuery] AssetStatus? status)
        => Ok2(await _db.AssetCards
            .Where(c => (categoryId == null || c.CategoryId == categoryId) && (status == null || c.Status == status))
            .OrderByDescending(c => c.AcquisitionDate).ToListAsync());

    [HttpGet("{id}")]
    [RequirePermission("fin-asset-card", "view")]
    public async Task<IActionResult> Get(Guid id) => Ok2(await _db.AssetCards.FindAsync(id));

    [HttpPost]
    [RequirePermission("fin-asset-card", "add")]
    [CurrentWriteAuthority(RollbackOnFailure = true)]
    public async Task<IActionResult> Create([FromBody] AssetCard card)
    {
        if (await AssetControlGateV1.Registered(_db)) return StatusCode(410, new { code = 410, message = AssetControlGateV1.Required });
        var cat = await _db.AssetCategories.FindAsync(card.CategoryId);
        if (cat == null) return Fin(FinResult.Fail("FA001"));
        if (_db.Database.IsNpgsql())
        {
            if (!await HasValidNewLinksAsync(card)) return Fin(FinResult.Fail("FA001"));
            card.TenantId = _db.CurrentTenantId;
        }
        card.Id = Guid.NewGuid();
        card.AssetNo = await _seq.NextAsync("FA", card.AcquisitionDate);
        if (card.UsefulLifeMonths <= 0) card.UsefulLifeMonths = cat.DefaultUsefulLifeMonths;
        if (card.Method == 0) card.Method = cat.DefaultMethod;
        if (card.SalvageRate == 0m) card.SalvageRate = cat.DefaultSalvageRate;
        card.SalvageValue = card.SalvageValue > 0m
            ? card.SalvageValue
            : Math.Round(card.OriginalValue * card.SalvageRate, 2);
        var next = new DateTime(card.AcquisitionDate.Year, card.AcquisitionDate.Month, 1).AddMonths(1);
        card.DepreciationStartPeriod = next.ToString("yyyy-MM");
        if (!card.IsOpeningImport) { card.AccumulatedDepreciation = 0m; card.DepreciatedPeriods = 0; }
        card.Status = AssetStatus.Draft;
        _db.AssetCards.Add(card);
        await _db.SaveChangesAsync();
        return Ok2(new { id = card.Id, assetNo = card.AssetNo });
    }

    [HttpPut("{id}")]
    [BufferAssetUpdate]
    [RequirePermission("fin-asset-card", "edit")]
    [CurrentWriteAuthority(RollbackOnFailure = true)]
    public async Task<IActionResult> Update(Guid id, [FromBody] AssetCard card)
    {
        if (await AssetControlGateV1.Registered(_db)) return StatusCode(410, new { code = 410, message = AssetControlGateV1.Required });
        var e = await _db.AssetCards.FindAsync(id);
        if (e == null) return Fin(FinResult.Fail("FA006"));
        if (_db.Database.IsNpgsql() && !await HasValidNewLinksAsync(card, e)) return Fin(FinResult.Fail("FA001"));
        if (e.Status == AssetStatus.Draft)
        {
            e.CostCenterId = card.CostCenterId; e.MachineId = card.MachineId; e.DeptId = card.DeptId;
            e.DeprecExpenseAccountId = card.DeprecExpenseAccountId;
        }
        else if (await ChangesFinancialFields(card, e))
            return Conflict(new { code = 409, message = "FINANCIAL_REVISION_REQUIRED" });
        e.Custodian = card.Custodian; e.Location = card.Location; e.Remarks = card.Remarks;
        await _db.SaveChangesAsync();
        return Ok2();
    }

    // 沿用原 MVC 绑定和验证。仅在非草稿更新时回读字段名，区分省略、显式零和显式清空。
    private sealed class BufferAssetUpdateAttribute : Attribute, IResourceFilter
    {
        public void OnResourceExecuting(ResourceExecutingContext context) => context.HttpContext.Request.EnableBuffering();
        public void OnResourceExecuted(ResourceExecutedContext context) { }
    }

    private async Task<bool> ChangesFinancialFields(AssetCard input, AssetCard current)
    {
        Request.Body.Position = 0;
        using var reader = new StreamReader(Request.Body, Request.GetTypedHeaders().ContentType?.Encoding ?? Encoding.UTF8,
            leaveOpen: true);
        using var json = JsonDocument.Parse(await reader.ReadToEndAsync(HttpContext.RequestAborted));
        var fields = json.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Changed<T>(string name, T next, T old) => fields.Contains(name) && !EqualityComparer<T>.Default.Equals(next, old);
        return Changed(nameof(input.CostCenterId), input.CostCenterId, current.CostCenterId)
            || Changed(nameof(input.MachineId), input.MachineId, current.MachineId)
            || Changed(nameof(input.DeptId), input.DeptId, current.DeptId)
            || Changed(nameof(input.DeprecExpenseAccountId), input.DeprecExpenseAccountId, current.DeprecExpenseAccountId)
            || Changed(nameof(input.Method), input.Method, current.Method)
            || Changed(nameof(input.OriginalValue), input.OriginalValue, current.OriginalValue)
            || Changed(nameof(input.CategoryId), input.CategoryId, current.CategoryId)
            || Changed(nameof(input.UsefulLifeMonths), input.UsefulLifeMonths, current.UsefulLifeMonths)
            || Changed(nameof(input.SalvageValue), input.SalvageValue, current.SalvageValue)
            || Changed(nameof(input.SalvageRate), input.SalvageRate, current.SalvageRate)
            || Changed(nameof(input.TotalWorkload), input.TotalWorkload, current.TotalWorkload)
            || Changed(nameof(input.WorkloadUnit), input.WorkloadUnit, current.WorkloadUnit)
            || Changed(nameof(input.AcquisitionDate), input.AcquisitionDate, current.AcquisitionDate)
            || Changed(nameof(input.DepreciationStartPeriod), input.DepreciationStartPeriod, current.DepreciationStartPeriod)
            || Changed(nameof(input.IsOpeningImport), input.IsOpeningImport, current.IsOpeningImport)
            || Changed(nameof(input.AccumulatedDepreciation), input.AccumulatedDepreciation, current.AccumulatedDepreciation)
            || Changed(nameof(input.DepreciatedPeriods), input.DepreciatedPeriods, current.DepreciatedPeriods)
            || Changed(nameof(input.Status), input.Status, current.Status);
    }

    [HttpPost("{id}/activate")]
    [RequirePermission("fin-asset-card", "activate")]
    [CurrentWriteAuthority(RollbackOnFailure = true)]
    public async Task<IActionResult> Activate(Guid id)
    {
        if (await AssetControlGateV1.Registered(_db)) return StatusCode(410, new { code = 410, message = AssetControlGateV1.Required });
        var e = await _db.AssetCards.FindAsync(id);
        if (e == null) return Fin(FinResult.Fail("FA006"));
        if (e.Status != AssetStatus.Draft) return Fin(FinResult.Fail("FA009"));
        e.Status = AssetStatus.InUse;
        await _db.SaveChangesAsync();
        return Ok2();
    }

    [HttpGet("{id}/schedule")]
    [RequirePermission("fin-asset-card", "view")]
    public async Task<IActionResult> Schedule(Guid id) => Ok2(await _dep.GetScheduleAsync(id));

    private async Task<bool> HasValidNewLinksAsync(AssetCard card, AssetCard? existing = null)
    {
        if (NewLink(card.DeprecExpenseAccountId, existing?.DeprecExpenseAccountId) is Guid expenseAccount
            && !await _db.GlAccounts.AnyAsync(a => a.Id == expenseAccount)) return false;
        if (NewLink(card.CostCenterId, existing?.CostCenterId) is Guid center
            && !await _db.CostCenters.AnyAsync(c => c.Id == center)) return false;
        if (NewLink(card.DeptId, existing?.DeptId) is Guid department
            && !await _db.Sys_Depts.AnyAsync(d => d.Id == department)) return false;
        if (NewLink(card.MachineId, existing?.MachineId) is not Guid machine) return true;

        // Cost-center aliases historically supplied the machine dimension before a MES row existed.
        var alias = machine.ToString();
        return await _db.Machines.AnyAsync(m => m.Id == machine)
            || await _db.CostCenters.AnyAsync(c => c.LinkMachineId == alias);
    }

    private static Guid? NewLink(Guid? next, Guid? existing) =>
        next is Guid id && id != Guid.Empty && id != existing ? id : null;
}
