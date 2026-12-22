using System.Text;
using Ntlike.Core.Downloads;
using Ntlike.Core.Imaging;

namespace Ntlike.Core.Tests.Downloads;

public sealed class EvaluationReaderTests
{
    [Theory]
    [InlineData("https://x.microsoft.com/pr/20348.169.210806-2348.fe_release_svc_refresh_SERVER_EVAL_x64FRE_fr-fr.iso", "fr-FR")]
    [InlineData("https://x.microsoft.com/pr/SERVER_EVAL_x64FRE_ja-jp.iso", "ja-JP")]
    [InlineData("https://x.microsoft.com/pr/SERVER_EVAL_x64FRE_jp-jp.iso", "ja-JP")]
    [InlineData("https://x.microsoft.com/pr/SERVER_EVAL_x64FRE_cn-tw.iso", "zh-TW")]
    [InlineData("https://x.microsoft.com/pr/SERVER_EVAL_x64FRE_frfr.iso", "fr-FR")]
    [InlineData("https://x.microsoft.com/dbazure/pt-br/SERVER_EVAL_x64FRE.iso", "pt-BR")]
    [InlineData("https://x.microsoft.com/en-us/SERVER_EVAL_x64FRE_de-de.iso", "de-DE")]
    [InlineData("https://x.microsoft.com/a/9600.17050.WINBLUE_REFRESH.140317-1640_X64FRE_SERVER_EVAL_FR-FR-IR3_SSS_X64FREE_FR-FR_DV9.ISO", "fr-FR")]
    [InlineData("https://x.microsoft.com/a/x_VL_es-es.iso", "es-ES")]
    [InlineData("https://x.microsoft.com/a/SERVER_EVAL_x64FRE.iso", null)]
    public void Language_comes_from_the_address(string address, string? expected) =>
        Assert.Equal(expected, EvaluationReader.LanguageIn(new Uri(address)));

    [Theory]
    [InlineData("windows-11-enterprise", "26200.6584.250915-1905.25h2_ge_release_svc_refresh_CLIENTENTERPRISEEVAL_OEMRET_x64FRE_fr-fr.iso", "windows11-25h2-enterprise-fr-fr", "Entreprise (90 jours)", "26200.6584")]
    [InlineData("windows-11-enterprise", "26300.1000.260915-1905.26h2_ge_release_svc_refresh_CLIENTENTERPRISEEVAL_OEMRET_A64FRE_fr-fr.iso", "windows11-26h2-enterprise-arm64-fr-fr", "Entreprise (90 jours)", "26300.1000")]
    [InlineData("windows-11-enterprise", "26100.1742.240906-0331.ge_release_svc_refresh_CLIENT_LTSC_EVAL_x64FRE_fr-fr.iso", "windows11-24h2-ltsc-fr-fr", "Entreprise LTSC 2024 (90 jours)", "26100.1742")]
    [InlineData("windows-11-iot-enterprise-ltsc-eval", "26100.1742.240906-0331.ge_release_svc_refresh_CLIENT_IOT_LTSC_EVAL_A64FRE_en-us.iso", "windows11-24h2-iot-ltsc-arm64-fr-fr", "IoT Entreprise LTSC 2024 (90 jours)", "26100.1742")]
    [InlineData("windows-10-enterprise", "19045.2006.220908-0225.22h2_release_svc_refresh_CLIENTENTERPRISEEVAL_OEMRET_x86FRE_fr-fr.iso", "windows10-22h2-enterprise-x86-fr-fr", "Entreprise (90 jours)", "19045.2006")]
    [InlineData("windows-server-2022", "SERVER_EVAL_x64FRE_fr-fr.iso", "server-2022-fr-fr", "Standard, Datacenter (180 jours)", null)]
    [InlineData("windows-server-2016", "Windows_Server_2016_Datacenter_EVAL_fr-fr_14393_refresh.ISO", "server-2016-fr-fr", "Standard, Datacenter (180 jours)", "14393")]
    [InlineData("windows-server-2012-r2", "9600.17050.WINBLUE_REFRESH.140317-1640_X64FRE_SERVER_EVAL_FR-FR-IR3_SSS_X64FREE_FR-FR_DV9.ISO", "server-2012r2-fr-fr", "Standard, Datacenter (180 jours)", "9600.17050")]
    [InlineData("hyper-v-server-2019", "17763.557.190612-0019.rs5_release_svc_refresh_SERVERHYPERCORE_OEM_x64FRE_fr-fr.ISO", "server-2019-hyperv-fr-fr", "Hyper-V Server 2019", "17763.557")]
    public void File_name_gives_the_product(string page, string file, string id, string edition, string? build)
    {
        var source = DownloadSources.Default.Evaluations.Single(e => e.Id == page);
        var image = EvaluationReader.ToImage(
            new EvaluationFile { Language = "fr-FR", FileName = file, Address = "https://x.microsoft.com/" + file }, source, DownloadSources.Default.IsoImagesOf(source.Family));
        Assert.Equal((id, edition, build, DownloadFormat.Iso), (image.Id, image.EditionText, image.Build, image.Format));
        Assert.False(image.HasChecksum);
        Assert.Equal(source.Page, image.PageAddress);
    }

    /// <summary>Le même fichier que celui de downloads.json garde son identifiant, sa taille et son empreinte.</summary>
    [Fact]
    public void Known_files_keep_their_identity()
    {
        foreach (var known in Enum.GetValues<WindowsFamily>().SelectMany(DownloadSources.Default.IsoImagesOf).Where(i => i is { EvaluationDays: not null, IsDownloadable: true } && i.Version != "2008 R2 SP1"))
        {
            var source = DownloadSources.Default.EvaluationsOf(known.Family).First(e => e.Page == known.PageAddress);
            var file = Uri.UnescapeDataString(new Uri(known.Address!).Segments[^1]);
            var image = EvaluationReader.ToImage(new EvaluationFile { Language = known.Language, FileName = file, Address = known.Address! }, source, DownloadSources.Default.IsoImagesOf(known.Family));
            Assert.Equal((known.Id, known.Sha256, known.Size, known.Version, known.EditionText), (image.Id, image.Sha256, image.Size, image.Version, image.EditionText));
        }
    }

    [Fact]
    public async Task Page_with_thousands_of_links_gives_a_bounded_number_of_requests()
    {
        await using var server = new TestHttpServer();
        using var http = server.CreateMirror(followRedirects: true);
        using var direct = server.CreateMirror(followRedirects: false);
        var source = DownloadSources.Default.Evaluations.Single(e => e.Id == "windows-server-2025");
        server.Serve(source.Address, new StringBuilder().AppendJoin('\n', Enumerable.Range(0, 5000).Select(i => $"<a href='https://go.microsoft.com/fwlink/?linkid={i}&amp;culture=en-us'>x</a>")).ToString());
        await Assert.ThrowsAsync<DownloadException>(() => new EvaluationReader(http, direct, _ => true).ReadAsync(source, CancellationToken.None));
        Assert.InRange(server.Requests.Count, 2, 151);
        Assert.All(server.Requests.Skip(1), r => Assert.Equal("HEAD", r.Method));
    }
}
