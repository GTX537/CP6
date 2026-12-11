using System.Text;
using CP6.Core.Services.Erp;
using CP6.Entity.DomainModels.Erp;
using Microsoft.Extensions.Configuration;

namespace CP6.Tests.Erp;

public sealed class FscChecklistDownloadTests
{
    [Fact]
    public async Task DownloadTextFallbackUsesCrLf()
    {
        using var db = TestHelper.CreateInMemoryContext();
        db.FscChecklists.Add(new FscChecklist
        {
            FscManagementNo = "FSC20261211-001",
            QtnNo = "QTN001",
            QtnCalcNo = "QC001",
        });
        await db.SaveChangesAsync();

        var service = new FscChecklistService(db, new ConfigurationBuilder().Build());
        var download = await service.DownloadAsync("FSC20261211-001");
        Assert.NotNull(download);
        var text = Encoding.UTF8.GetString(download.Value.Content);
        Assert.StartsWith("FSC製品化チェックシート\r\nFSC管理NO : FSC20261211-001\r\n", text);
        Assert.EndsWith("\r\n", text);
    }
}
