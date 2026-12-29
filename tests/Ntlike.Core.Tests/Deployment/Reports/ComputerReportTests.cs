using Ntlike.Core.Deployment.Reports;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Tests.Execution;
using static Ntlike.Tests.Shared.ComputerReportSamples;

namespace Ntlike.Core.Tests.Deployment.Reports;

/// <summary>Lecture, comparaison et mise en page des rapports d'ordinateurs.</summary>
public class ComputerReportTests
{
    [Fact]
    public void Report_IsReadBack_AndAnythingElseIsRefused()
    {
        var report = Report();
        Assert.Equal(report.ToJson(), ComputerReport.Parse(report.ToJson())!.ToJson());
        Assert.Equal(report.ToJson(), ComputerReport.ParseOutput("bruit\n" + Output(report))!.ToJson());

        Assert.Null(ComputerReport.Parse(null));
        Assert.Null(ComputerReport.Parse("{"));
        Assert.Null(ComputerReport.Parse("""{"format":1,"kind":"autre"}"""));
        Assert.Null(ComputerReport.Parse(report.ToJson().Replace("\"format\": 1", "\"format\": 99", StringComparison.Ordinal)));
        Assert.Null(ComputerReport.ParseOutput("PC-01 - conforme"));
        Assert.Null(ComputerReport.ParseOutput("NTLIKE-RAPPORT:1:AAAA:FIN"));

        // Début perdu : FOG ne garde que la fin d'une sortie.
        Assert.Null(ComputerReport.ParseOutput(Output(report)[40..]));
    }

    [Fact]
    public void Report_WithNulls_IsUsable()
    {
        var report = ComputerReport.Parse("""{"format":1,"kind":"ntlike-computer","reasons":[null,"","Raison"],"image":null,"computer":{"addresses":null},"devices":[null,{"code":28}],"software":null}""")!;
        Assert.Equal(["Raison"], report.Reasons);
        Assert.Equal(string.Empty, report.Image.Preset);
        Assert.True(Assert.Single(report.Devices).IsDriverMissing);
        Assert.NotEmpty(ComputerReportExport.Html(ComputerReportEntry.Of(report)));
    }

    [Fact]
    public void Latest_KeepsTheLastReportOfEachComputer_InNaturalOrder()
    {
        var old = Report("ANCIEN") with { Key = "a", Written = DateTimeOffset.UnixEpoch };
        var entries = ComputerReportEntry.Latest([ComputerReportEntry.Of(old), ComputerReportEntry.Of(Report("PC-10") with { Key = "a" }), ComputerReportEntry.Of(Report("PC-2"))]);
        Assert.Equal(["PC-2", "PC-10"], entries.Select(e => e.Name));
    }

    [Fact]
    public void Preset_IsComparedToTheReport()
    {
        var preset = new Preset { Name = "Postes" };
        Assert.Empty(ComputerReportReview.Compare(Report(), preset));
        preset.Domain.Mode = DomainJoinMode.PostSetup;
        preset.Domain.Domain = "corp.example";
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "7-Zip" });
        preset.Unattend.Enabled = true;
        preset.Unattend.ComputerNameMode = ComputerNameMode.Fixed;
        preset.Unattend.ComputerName = "PC-02";
        Assert.Equal(["Nom PC-01 au lieu de PC-02", "Non joint au domaine corp.example du preset", "Absent de l'image : 7-Zip"], ComputerReportReview.Compare(Report(), preset));

        // Un preset Linux garde parfois ses sections de Windows, sans effet.
        preset.System = PresetSystem.Linux;
        Assert.Empty(ComputerReportReview.Compare(Report(), preset));
        preset.System = PresetSystem.Windows;

        // Une autre image n'est comparée à rien ; un ordinateur en échec le reste.
        Assert.Empty(ComputerReportReview.Compare(Report(preset: "Serveurs"), preset));
        Assert.Equal(ComputerVerdict.Review, ComputerReportEntry.Of(Report()).With(["x"]).Verdict);
        Assert.Equal(ComputerVerdict.Failed, ComputerReportEntry.Of(Report(verdict: ComputerVerdict.Failed)).With(["x"]).Verdict);
    }

    [Fact]
    public void FogHost_IsComparedToTheReport()
    {
        var host = new FogReportHost { Name = "PC-07", UseAd = "1", AdDomain = "corp", AdOu = "OU=A,DC=corp,DC=example" };
        Assert.Equal(["Nom PC-01, PC-07 dans FOG", "Non joint au domaine corp demandé par FOG"], ComputerReportReview.Compare(Report(), null, host));

        var joined = Report() with { Name = new() { Current = "PC-01", Next = "PC-07" }, Domain = new() { Joined = true, Name = "corp.example", Unit = "OU=B,DC=corp,DC=example" } };
        Assert.Equal(["Unité OU=B,DC=corp,DC=example, OU=A,DC=corp,DC=example dans FOG"], ComputerReportReview.Compare(joined, null, host));
        host.AdDomain = "autre.example";
        Assert.Equal(["Domaine corp.example, autre.example dans FOG"], ComputerReportReview.Compare(joined, null, host));

        // Nom complet d'un poste Linux ; FOG n'a que le nom court.
        Assert.Empty(ComputerReportReview.Compare(Report("poste-01.corp.example"), null, new FogReportHost { Name = "POSTE-01" }));
        Assert.Single(ComputerReportReview.Compare(Report("poste-01.corp.example"), null, new FogReportHost { Name = "poste-02" }));
        Assert.Single(ComputerReportReview.Compare(Report("poste-01.corp.example"), null, new FogReportHost { Name = "poste-01.autre.example" }));

        // FOG a envoyé l'image du preset, l'ordinateur en a une autre.
        Assert.Equal(["Image Serveurs au lieu de Postes"], ComputerReportReview.Compare(Report(preset: "Serveurs"), new Preset { Name = "Postes" }, new FogReportHost { Name = "PC-01", ImageName = "Postes" }, "Postes"));
    }

    [Fact]
    public void Folder_IsRead_OneLinePerComputer()
    {
        using var temp = new TempDirectory();
        void Write(string name, string content) => File.WriteAllText(Path.Combine(temp.FullName, name), content);
        Write("PC-1.json", Report("PC-1").ToJson());
        Write("PC-2.json", Report("PC-2", ComputerVerdict.Failed, "Serveurs").ToJson());
        Write("notes.json", "{}");
        Write("PC-3.json.tmp", "x");

        var reports = FolderReports.Read(temp.FullName);
        Assert.Equal([("PC-1", ComputerVerdict.Right), ("PC-2", ComputerVerdict.Failed)], reports.Entries.Select(e => (e.Name, e.Verdict)));
        Assert.Equal(["notes.json"], reports.Unreadable);
        Assert.Equal(["PC-2"], FolderReports.Read(temp.FullName, new Preset { Name = "Serveurs" }, onlyPreset: true).Entries.Select(e => e.Name));
        Assert.ThrowsAny<IOException>(() => FolderReports.Read(Path.Combine(temp.FullName, "absent")));
    }

    [Fact]
    public void Csv_IsSafeForASpreadsheet()
    {
        var report = Report("=CMD()") with { Software = [new() { Name = "A" }, new() { Name = "B", State = ReportedSoftwareState.Failed }], Reasons = ["B : échec ; \"code 5\""] };
        var lines = ComputerReportExport.Csv([ComputerReportEntry.Of(report)]).Split("\r\n");
        Assert.StartsWith("Verdict;Nom;", lines[0], StringComparison.Ordinal);
        Assert.Contains(";'=CMD();", lines[1], StringComparison.Ordinal);
        Assert.Contains(";1 sur 2;", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(";\"B : échec ; \"\"code 5\"\"\"", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Html_EscapesWhatComputersSay()
    {
        var report = Report("<script>") with
        {
            Verdict = ComputerVerdict.Failed,
            Reasons = ["<b>7-Zip</b>"],
            Devices = [new() { Name = "Carte réseau", Id = @"PCI\VEN_8086&DEV_15F3", Code = 28 }],
            Software = [new() { Name = "7-Zip", State = ReportedSoftwareState.Failed, Message = "Code 1603", Seconds = 65 }],
            Phases = [new() { Name = "PostSetup", Seconds = 120, Restarts = 2 }],
            Journal = ["ERREUR <x>"],
            Notes = ["Microprogramme absent : iwlwifi-so-a0.ucode"],
        };
        var entry = ComputerReportEntry.Of(report);
        foreach (var html in new[] { ComputerReportExport.Html(entry), ComputerReportExport.Html([entry]) })
        {
            Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<b>7-Zip", html, StringComparison.Ordinal);
            Assert.Contains("&lt;b&gt;7-Zip&lt;/b&gt;", html, StringComparison.Ordinal);
        }

        var details = ComputerReportText.Details(entry).ToDictionary(s => s.Title, s => s.Lines);
        Assert.Equal(new ComputerReportLine("Carte réseau", @"PCI\VEN_8086&DEV_15F3, pilote manquant", true), Assert.Single(details["Périphériques en erreur"]));
        Assert.Equal(new ComputerReportLine("7-Zip", "échec, Code 1603, 1 min 05 s", true), Assert.Single(details["Logiciels"]) with { Value = Assert.Single(details["Logiciels"]).Value.Replace('\u00a0', ' ') });
        Assert.Equal(new ComputerReportLine("Microprogramme absent", "iwlwifi-so-a0.ucode"), Assert.Single(details["Remarques"]));
        Assert.Contains("<td>Microprogramme absent : iwlwifi-so-a0.ucode</td>", ComputerReportExport.Html(entry), StringComparison.Ordinal);
        Assert.DoesNotContain("Remarques", ComputerReportExport.Html(ComputerReportEntry.Of(Report())), StringComparison.Ordinal);
        Assert.Contains("2 redémarrages", Assert.Single(details["Étapes"]).Value, StringComparison.Ordinal);
    }

    [Fact]
    public void ImageReport_IsFoundByIdentifier_AndNothingElse()
    {
        var files = new InMemoryFileSystem();
        var folder = @"C:\NTLike\Constructions\20261228-090000-AB12CD\";
        files.CreateDirectory(folder);
        files.WriteAllText(folder + BuildReportWriter.HtmlName, "<html>", Core.Planning.TextFileEncoding.Utf8);
        Assert.Equal(folder + BuildReportWriter.HtmlName, ImageReports.Find(files, @"C:\NTLike", "20261228-090000-AB12CD"));
        Assert.Null(ImageReports.Find(files, @"C:\NTLike", "20261228-090000-ABSENT"));
        Assert.Null(ImageReports.Find(files, @"C:\NTLike", @"..\Constructions\20261228-090000-AB12CD"));
        Assert.Null(ImageReports.Find(files, @"C:\NTLike", string.Empty));
    }
}
