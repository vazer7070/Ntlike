using System.Text.Json.Nodes;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Deployment.Fog;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Deployment.Fog;

/// <summary>Import d'hôtes depuis un fichier CSV.</summary>
public sealed class FogHostImportTests : IDisposable
{
    private readonly FogServerModel _server = new();
    private readonly FogApiClient _client;

    public FogHostImportTests() => _client = _server.Client();

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
    }

    [Theory]
    [InlineData("Nom;Adresse MAC;Salle\nPC-1;02:00:00:00:00:01;A\n", ';', true, 0, 1)]
    [InlineData("\uFEFF\"primac\",\"name\"\r\n\"02:00:00:00:00:01\",\"PC-1\"\r\n", ',', true, 1, 0)]
    [InlineData("PC-1\t02-00-00-00-00-01\n", '\t', false, 0, 1)]
    [InlineData("PC-1;02:00:00:00:00:01|02:00:00:00:00:02|02:00:00:00:00:03\n", ';', false, 0, 1)]
    [InlineData("PC-1;02:00:00:00:00:01,02:00:00:00:00:02,02:00:00:00:00:03;Salle 1\n", ';', false, 0, 1)]
    [InlineData("02:00:00:00:00:01 020000000002,PC-1,Accueil; rez-de-chaussée\n", ',', false, 1, 0)]
    [InlineData("\"PC-1\",\"02:00:00:00:00:01,02:00:00:00:00:02\"\n", ',', false, 0, 1)]
    [InlineData("nom;mac\nPC-1;02:00:00:00:00:01|02:00:00:00:00:02|02:00:00:00:00:03\n", ';', true, 0, 1)]
    public void Csv_IsUnderstoodFromItsContent(string text, char separator, bool header, int name, int mac)
    {
        var csv = FogHostCsv.Parse(text);
        var mapping = csv.SuggestMapping();

        Assert.Equal((separator, header, 1), (csv.Separator, csv.HasHeader, csv.Rows.Count));
        Assert.Equal((name, mac), (mapping[FogHostField.Name], mapping[FogHostField.Macs]));
    }

    [Theory]
    [InlineData("PC-1,02:00:00:00:00:01,Salle 1,Accueil\nPC-2,02:00:00:00:00:02\nPC-3,02:00:00:00:00:03,Salle 1,Bureau\n", ',')]
    [InlineData("Postes\nPC-1,02:00:00:00:00:01\nPC-2,02:00:00:00:00:02\nPC-3,02:00:00:00:00:03\n", ',')]
    public void Csv_AShortLineDoesNotChangeTheSeparator(string text, char separator)
    {
        var csv = FogHostCsv.Parse(text);

        Assert.Equal((separator, 3), (csv.Separator, csv.Rows.Count));
        Assert.Equal(1, csv.SuggestMapping()[FogHostField.Macs]);
    }

    [Fact]
    public async Task Csv_WithAddressesOnly_NamesTheHostsAfterThem()
    {
        var rows = await CheckAsync("02:00:00:00:00:01;02:00:00:00:00:02\n02:00:00:00:00:03\n");

        Assert.Equal(["020000000001", "020000000003"], rows.Select(r => r.Name));
        Assert.Equal(["02:00:00:00:00:01", "02:00:00:00:00:02"], rows[0].Macs);
    }

    /// <summary>Un CSV d'adresses, importé pour ajouter un groupe, ne change aucun nom.</summary>
    [Fact]
    public async Task Update_WithoutAName_KeepsTheNameOfTheHost()
    {
        var host = _server.Add("host", new JsonObject { ["name"] = "UCA4BBCC010203", ["macs"] = new JsonArray("02:00:00:00:00:01") });
        _server.Add("macaddressassociation", new JsonObject { ["mac"] = "02:00:00:00:00:01", ["hostID"] = host });

        var rows = await CheckAsync("mac;groupe\n02:00:00:00:00:01;Salle 1\n02:00:00:00:00:02;Salle 1\n", update: true);

        Assert.Equal([(FogHostImportAction.Update, "UCA4BBCC010203"), (FogHostImportAction.Create, "020000000002")], rows.Select(r => (r.Action, r.Name)));
        Assert.Null(rows[0].ExistingName);
        await FogHostImporter.ApplyAsync(_client, rows);
        Assert.Equal(["020000000002", "UCA4BBCC010203"], _server.All("host").Select(h => h["name"]!.ToString()).Order(StringComparer.Ordinal));
    }

    /// <summary>Le dock, écrit en premier dans l'inventaire, ne nomme pas l'hôte ; partagé, il n'est donné qu'une fois.</summary>
    [Fact]
    public async Task Docks_ComeLastAndAreIgnoredByFog()
    {
        var csv = FogHostCsv.Parse("mac\n00:50:b6:00:00:09|a4:00:00:00:00:01\n00:50:b6:00:00:09|a4:00:00:00:00:02\n00:50:b6:00:00:09\n");
        var rows = await FogHostImporter.CheckAsync(_client, csv, new FogHostImportOptions { Mapping = csv.SuggestMapping(), MacNamePrefix = "UC", IgnoredAddresses = ["00-50-B6"] });

        Assert.Equal(["UCA40000000001", "UCA40000000002"], rows.Take(2).Select(r => r.Name));
        Assert.Equal(["a4:00:00:00:00:01", "00:50:b6:00:00:09"], rows[0].Macs);
        Assert.Equal(["a4:00:00:00:00:02"], rows[1].Macs);
        Assert.Contains("docks", rows[2].Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PC-1;02:00:00:00:00:01|02:00:00:00:00:02;Salle 1\nPC-2;02:00:00:00:00:03;Salle 1\n")]
    [InlineData("PC-1;02:00:00:00:00;Salle 1\nPC-2;02:00:00:00:00:03;Salle 1\n")]
    public async Task FirstHost_IsNeverTakenForTitles(string text)
    {
        var rows = await CheckAsync(text);

        Assert.Equal(["PC-1", "PC-2"], rows.Select(r => r.Name));
        Assert.Equal(text.Contains('|', StringComparison.Ordinal) ? FogHostImportAction.Create : FogHostImportAction.Invalid, rows[0].Action);
        Assert.Equal(FogHostImportAction.Create, rows[1].Action);
    }

    [Fact]
    public async Task ExportOfFog_IsReadAsItIs()
    {
        _server.Add("image", new JsonObject { ["name"] = "W11" }, id: 3);
        _server.Add("snapin", new JsonObject { ["name"] = "7-Zip" }, id: 5);
        _server.Add("snapin", new JsonObject { ["name"] = "a|b;c:d" }, id: 6);
        var rows = await CheckAsync(
            "\uFEFFprimac,name,description,ip,imageID,building,useAD,ADDomain,ADOU,productKey,associations\n"
            + "02:00:00:00:00:01,PC-1,\"Accueil, rez\",,W11,0,1,corp.example,\"OU=Postes,DC=corp,DC=example\",,\"groups:Salle 1|Salle 2;snapins:7-Zip|a\\|b\\;c\\:d;printers:HP\"\n"
            + "02:00:00:00:00:02,PC-2,,,,0,0,corp.example,,,modules:1|2\n"
            + "02:00:00:00:00:03,PC-3,,,3,0,,,,,snapins:5\n");

        Assert.All(rows, r => Assert.Null(r.Problem));
        Assert.Equal(["Salle 1", "Salle 2"], rows[0].Groups);
        Assert.Equal([5, 6], rows[0].SnapinIds);
        Assert.Equal((3, "corp.example", true, "OU=Postes,DC=corp,DC=example"), (rows[0].ImageId, rows[0].Domain, rows[0].JoinsDomain, rows[0].OrganizationalUnit));
        Assert.Equal((null, "corp.example", false), (rows[1].ImageId, rows[1].Domain, rows[1].JoinsDomain));
        Assert.Empty(rows[1].Groups);
        Assert.Equal(3, rows[2].ImageId);
        Assert.Null(rows[2].JoinsDomain);
        Assert.Equal([5], rows[2].SnapinIds);
    }

    /// <summary>Colonnes de l'export d'hôtes de FOG 1.8.1, dans l'ordre.</summary>
    private const string ExportHeader =
        "primac,name,description,ip,imageID,building,createdTime,deployed,createdBy,useAD,ADDomain,ADOU,ADUser,printerLevel,kernelArgs,kernel,kernelDevice,init,"
        + "pending,pingstatus,pingmethod,lastping,lastcheckin,archID,sbstate,sbstatetime,sbenrolled,sbenrollcert,sbenrollvia,biosexit,efiexit,enforce,tokenlock,"
        + "tokenlocktime,agentFingerprint,agentNotAfter,agentVersion,agentDesiredVersion,agentUpdateRing,agentCheckin,agentUpdateState,authFailSince,authFailCode,"
        + "authFailCount,authFailIP,softwareLevel,hardwareModelID,hardwareModelManual,siteScopeID,associations\n";

    private const string ExportedHost =
        "02:00:00:00:00:01,PC-1,,10.0.0.9,,3,2024-01-02 03:04:05,,ancien,1,corp.example,,CORP\\joindre,1,nomodeset,bzImage,/dev/sda,init.xz,"
        + "0,111,icmp,2026-01-01 00:00:00,2026-01-01 00:00:00,1,enabled,2026-01-01 00:00:00,2024-05-06 07:08:09,ab12,manual,grub,exit,1,,"
        + "0,cd34,2027-01-01 00:00:00,1.2,1.3,0,2026-01-01 00:00:00,idle,,,0,,exclusive,OptiPlex 7010,1,,printers:HP;modules:Snapins|Task Reboot\n";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportOfFog_KeepsEverySettingOfTheHost(bool update)
    {
        _server.Add("printer", new JsonObject { ["name"] = "HP" }, id: 4);
        _server.Add("module", new JsonObject { ["name"] = "Snapins" }, id: 6);
        _server.Add("module", new JsonObject { ["name"] = "Task Reboot" }, id: 11);
        _server.Add("architecture", new JsonObject { ["name"] = "i386" }, id: 1);
        _server.Add("hardwaremodel", new JsonObject { ["name"] = "OptiPlex 7010" }, id: 21);
        if (update)
        {
            _server.Add("host", new JsonObject { ["name"] = "PC-1", ["createdBy"] = "nouveau" });
        }

        var rows = await CheckAsync(ExportHeader + ExportedHost, update);
        var result = Assert.Single(await FogHostImporter.ApplyAsync(_client, rows));

        Assert.Null(result.Error);
        Assert.Null(FogHostImporter.DescribeIgnored(rows));
        var host = Assert.Single(_server.All("host"));
        foreach (var (name, value) in new Dictionary<string, string>
        {
            ["ip"] = "10.0.0.9", ["building"] = "3", ["useAD"] = "1", ["ADDomain"] = "corp.example", ["ADUser"] = "CORP\\joindre", ["printerLevel"] = "1", ["kernelArgs"] = "nomodeset",
            ["kernel"] = "bzImage", ["kernelDevice"] = "/dev/sda", ["init"] = "init.xz", ["archID"] = "1", ["sbenrolled"] = "2024-05-06T07:08:09Z", ["sbenrollcert"] = "ab12",
            ["sbenrollvia"] = "manual", ["biosexit"] = "grub", ["efiexit"] = "exit", ["enforce"] = "1", ["agentDesiredVersion"] = "1.3", ["agentUpdateRing"] = "0", ["softwareLevel"] = "exclusive",
            ["hardwareModelID"] = "21", ["hardwareModelManual"] = "1", ["printers"] = "[4]", ["modules"] = "[6,11]", ["createdBy"] = update ? "nouveau" : "ancien",
        })
        {
            Assert.Equal((name, value), (name, host[name] is JsonArray list ? list.ToJsonString() : host[name]?.ToString()));
        }

        Assert.Equal(update ? null : "2024-01-02T03:04:05Z", host["createdTime"]?.ToString());
        Assert.All(new[] { "lastping", "agentFingerprint", "agentVersion", "sbstate", "deployed" }, n => Assert.False(host.ContainsKey(n), n));
    }

    [Fact]
    public async Task Import_NamesWhatItDoesNotKeep()
    {
        var rows = await CheckAsync(
            "primac,name,useAD,hardwareModelID,hardwareModelManual,siteScopeID,inconnue,vide,deployed,associations\n"
            + "02:00:00:00:00:01,PC-1,1,OptiPlex 7010,1,Siège,x,,0000-00-00 00:00:00,site:Paris;printers:HP\n"
            + "02:00:00:00:00:02,PC-2,0,,1,Siège,y,,,site:Lyon\n");

        Assert.All(rows, r => Assert.Equal(FogHostImportAction.Create, r.Action));
        Assert.Equal(
            "Non repris : siteScopeID, inconnue, printers « HP », site, useAD, hardwareModelID « OptiPlex 7010 », deployed « 0000-00-00 00:00:00 ».",
            FogHostImporter.DescribeIgnored(rows));
        Assert.All(await FogHostImporter.ApplyAsync(_client, rows), r => Assert.Null(r.Error));
        Assert.Equal([null, "1"], _server.All("host").Select(h => h["hardwareModelManual"]?.ToString()));
    }

    [Fact]
    public async Task Disk_ComesFromTheFile_OrFromTheRuleOfThePreset()
    {
        _server.Add("host", new JsonObject { ["name"] = "PC-6", ["kernelArgs"] = "acpi=off diskselect=1", ["kernelDevice"] = "/dev/sdb" });
        _server.Add("host", new JsonObject { ["name"] = "PC-7", ["kernelDevice"] = "/dev/sdb" });
        var csv = FogHostCsv.Parse("""
            nom;mac;disque
            PC-1;02:00:00:00:00:01;plus petit
            PC-2;02:00:00:00:00:02;Le plus grand
            PC-3;02:00:00:00:00:03;/dev/nvme0n1
            PC-4;02:00:00:00:00:04;S64DNF0R1, ZN1A2
            PC-5;02:00:00:00:00:05;
            PC-6;02:00:00:00:00:06;seul
            PC-7;02:00:00:00:00:07;
            PC-8;02:00:00:00:00:08;petit
            """);
        var rows = await FogHostImporter.CheckAsync(_client, csv, new FogHostImportOptions
        {
            Mapping = csv.SuggestMapping(),
            UpdateExisting = true,
            DefaultDisk = FogTargetDisk.From(new TargetDiskOptions { Choice = TargetDiskChoice.Largest }),
        });

        Assert.Equal(FogHostImportAction.Invalid, rows[7].Action);
        Assert.Contains("« petit »", rows[7].Problem, StringComparison.Ordinal);
        Assert.Equal(["le plus petit", "le plus grand", "/dev/nvme0n1", "S64DNF0R1,ZN1A2", "le plus grand", "le seul", null, null], rows.Select(r => r.Disk));
        Assert.All(await FogHostImporter.ApplyAsync(_client, rows), r => Assert.Null(r.Error));

        (string, string?, string?) Saved(string name) => (name, _server.Named("host", name)["kernelArgs"]?.ToString(), _server.Named("host", name)["kernelDevice"]?.ToString());
        Assert.Equal(("PC-1", "smallsize=1", null), Saved("PC-1"));
        Assert.Equal(("PC-2", "largesize=1", null), Saved("PC-2"));
        Assert.Equal(("PC-3", null, "/dev/nvme0n1"), Saved("PC-3"));
        Assert.Equal(("PC-4", null, "S64DNF0R1,ZN1A2"), Saved("PC-4"));
        Assert.Equal(("PC-5", "largesize=1", null), Saved("PC-5"));
        Assert.Equal(("PC-6", "acpi=off diskselect=multi", string.Empty), Saved("PC-6"));
        Assert.Equal(("PC-7", null, "/dev/sdb"), Saved("PC-7"));
    }

    [Fact]
    public void Csv_KeepsQuotedSeparatorsAndLineNumbers()
    {
        var csv = FogHostCsv.Parse("nom,mac,description\n\"PC-1\",020000000001,\"Accueil, \"\"rez\"\"\nde chaussée\"\n\nPC-2,020000000002,\n");

        Assert.Equal([2, 5], csv.Rows.Select(r => r.Line));
        Assert.Equal("Accueil, \"rez\"\nde chaussée", csv.Rows[0].Cells[2]);
        Assert.Empty(FogHostCsv.Parse(string.Empty).Rows);
    }

    [Fact]
    public async Task Check_ReportsEveryUnusableLine_WithoutWriting()
    {
        _server.Add("image", new JsonObject { ["name"] = "W11" }, id: 3);
        var rows = await CheckAsync("""
            nom;mac;image
            PC-1;02:00:00:00:00:01;W11
            PC-1;02:00:00:00:00:02;
            PC-3;02:00:00:00:00:01;
            PC-4;02:00:00:00:00;
            NOM-DE-POSTE-TROP-LONG;02:00:00:00:00:05;
            PC-6;02:00:00:00:00:06;W12
            PC-7;;
            ;02:00:00:00:00:08;
            """);

        Assert.Equal(FogHostImportAction.Create, rows[0].Action);
        Assert.Equal(3, rows[0].ImageId);
        Assert.All(rows.Take(7).Skip(1), r => Assert.Equal(FogHostImportAction.Invalid, r.Action));
        string[] problems = ["à la ligne 2", "à la ligne 2", "Adresse MAC invalide", "dépasse 15", "« W12 »", "Aucune adresse"];
        Assert.Equal(problems, rows.Take(7).Skip(1).Zip(problems, (r, t) => r.Problem!.Contains(t, StringComparison.Ordinal) ? t : r.Problem));
        Assert.Equal("020000000008", rows[7].Name);
        Assert.Empty(_server.Writes);
    }

    [Fact]
    public async Task Import_CreatesTheHostsAndTheirGroups_ThenLeavesThemAlone()
    {
        const string text = "nom;mac;groupe\nPC-1;02:00:00:00:00:01;Salle 1\nPC-2;02:00:00:00:00:02;Salle 1\n";
        var seen = new List<FogHostImportResult>();

        var results = await FogHostImporter.ApplyAsync(_client, await CheckAsync(text), new Recorder(seen));

        Assert.All(results, r => Assert.Null(r.Error));
        Assert.Equal(results, seen);
        Assert.Single(_server.All("group"));
        Assert.Equal(2, _server.All("host").Count);
        Assert.All(await CheckAsync(text), r => Assert.Equal(FogHostImportAction.Skip, r.Action));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Check_RefusesAMacOwnedBySeveralHosts(bool fromAssociation)
    {
        var a = _server.Add("host", new JsonObject { ["name"] = "PC-A" });
        var b = _server.Add("host", new JsonObject { ["name"] = "PC-B" });
        _server.Add("macaddressassociation", new JsonObject { ["mac"] = "a4:bb:cc:01:02:03", ["hostID"] = a });
        if (fromAssociation)
        {
            _server.Add("macaddressassociation", new JsonObject { ["mac"] = "A4BBCC010203", ["hostID"] = b });
        }
        else
        {
            _server.Named("host", "PC-B")["primac"] = "A4-BB-CC-01-02-03";
        }

        var rows = await CheckAsync("nom;mac\nBUREAU;A4BB.CC01.0203", update: true);

        Assert.Equal(FogHostImportAction.Invalid, Assert.Single(rows).Action);
        Assert.Contains("plusieurs hôtes", rows[0].Problem, StringComparison.Ordinal);
        Assert.Empty(await FogHostImporter.ApplyAsync(_client, rows));
        Assert.Empty(_server.Writes);
    }

    [Theory]
    [InlineData("a4:bb:cc:01:02:03")]
    [InlineData("A4BB.CC01.0203")]
    [InlineData("A4-BB-CC-01-02-03")]
    [InlineData("a4bbcc010203")]
    public async Task MacPrefix_TwoHostsKeepTheirIdentityOnReimport(string mac)
    {
        var csv = $"mac\n{mac}\n02:00:00:00:00:02";
        var first = await CheckAsync(csv, prefix: "uc");

        Assert.Equal(["UCA4BBCC010203", "UC020000000002"], first.Select(r => r.Name));
        Assert.All(first, r => Assert.Equal(FogHostImportAction.Create, r.Action));
        Assert.Empty(_server.Writes);
        Assert.All(await FogHostImporter.ApplyAsync(_client, first), r => Assert.Null(r.Error));
        Assert.Equal(2, _server.All("host").Count);
        Assert.All(await CheckAsync(csv, prefix: "UC"), r => Assert.Equal(FogHostImportAction.Skip, r.Action));
        Assert.All(await CheckAsync(csv, true, "UC"), r => Assert.Equal(FogHostImportAction.Update, r.Action));
    }

    [Fact]
    public async Task MacPrefix_RefusesAllCopiesOfASharedDockAndInvalidAddresses()
    {
        var rows = await CheckAsync("""
            nom;mac
            ;A4:BB:CC:01:02:03
            ;a4bb.cc01.0203
            ;020000000001|a4bbcc010203
            ;000000000000
            ;010000000001
            ;ffffffffffff
            PC-7;020000000007
            ;020000000009|010000000001
            ;020000000008
            """, true, "UC");

        Assert.Equal(9, rows.Count);
        Assert.All(rows.Take(8), r => Assert.Equal(FogHostImportAction.Invalid, r.Action));
        Assert.All(rows.Take(3), r => Assert.Contains("plusieurs lignes", r.Problem, StringComparison.Ordinal));
        var result = Assert.Single(await FogHostImporter.ApplyAsync(_client, rows));
        Assert.Equal("UC020000000008", result.Row.Name);
        Assert.Equal("UC020000000008", Assert.Single(_server.All("host"))["name"]!.ToString());
    }

    [Theory]
    [InlineData("UC020000000001", "020000000002", null)]
    [InlineData("ACCUEIL", "020000000001", "pending")]
    [InlineData("ACCUEIL", "020000000001", "primary")]
    [InlineData("UC020000000001", "020000000001", "pending")]
    [InlineData("UC020000000001", "020000000001", "imageIgnore")]
    [InlineData("UC020000000001", "020000000001", "clientIgnore")]
    [InlineData("UC020000000001", "020000000001", "primary")]
    public async Task MacPrefix_UpdateDoesNotChangeAnUnconfirmedIdentity(string name, string address, string? flag)
    {
        var id = _server.Add("host", new JsonObject { ["name"] = name });
        var association = new JsonObject { ["mac"] = address, ["hostID"] = id };
        if (flag is not null)
        {
            association[flag] = flag != "primary";
        }

        _server.Add("macaddressassociation", association);
        var rows = await CheckAsync("mac\n020000000001", true, "UC");
        Assert.Equal(FogHostImportAction.Invalid, Assert.Single(rows).Action);
        Assert.Empty(await FogHostImporter.ApplyAsync(_client, rows));
        Assert.Empty(_server.Writes);
    }

    [Theory]
    [InlineData("ACCUEIL")]
    [InlineData("020000000001")]
    public async Task MacPrefix_RenamesTheOnlyOwnerOfTheMainAddress_WhenUpdatingOnly(string name)
    {
        var id = _server.Add("host", new JsonObject { ["name"] = name, ["primac"] = "02:00:00:00:00:01" });
        _server.Add("macaddressassociation", new JsonObject { ["mac"] = "02:00:00:00:00:01", ["hostID"] = id, ["primary"] = true });

        var kept = Assert.Single(await CheckAsync("mac\n020000000001", prefix: "UC"));
        Assert.Equal((FogHostImportAction.Skip, id, name), (kept.Action, kept.ExistingId, kept.ExistingName));
        var row = Assert.Single(await CheckAsync("mac\n020000000001", true, "UC"));
        Assert.Equal((FogHostImportAction.Update, id, name), (row.Action, row.ExistingId, row.ExistingName));

        Assert.Null(Assert.Single(await FogHostImporter.ApplyAsync(_client, [row])).Error);
        Assert.Equal("UC020000000001", Assert.Single(_server.All("host"))["name"]!.ToString());
    }

    [Theory]
    [InlineData("020000000002", "avec une autre adresse MAC")]
    [InlineData("020000000001", "est à un autre hôte")]
    public async Task MacPrefix_DoesNotTakeANameAlreadyUsed(string otherAddress, string problem)
    {
        var used = _server.Add("host", new JsonObject { ["name"] = "UC020000000001" });
        _server.Add("macaddressassociation", new JsonObject { ["mac"] = "020000000003", ["hostID"] = used, ["primary"] = true });
        var host = _server.Add("host", new JsonObject { ["name"] = "PC-1" });
        _server.Add("macaddressassociation", new JsonObject { ["mac"] = otherAddress, ["hostID"] = host, ["primary"] = true });

        var row = Assert.Single(await CheckAsync("mac\n020000000001", true, "UC"));

        Assert.Equal(FogHostImportAction.Invalid, row.Action);
        Assert.Contains(problem, row.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MacPrefix_TheFirstAddressNamesTheHost_AndTheOthersAreAdded()
    {
        var known = _server.Add("host", new JsonObject { ["name"] = "UC020000000003", ["primac"] = "02:00:00:00:00:03", ["macs"] = new JsonArray("02:00:00:00:00:03", "02:00:00:00:00:04") });
        _server.Add("macaddressassociation", new JsonObject { ["mac"] = "02:00:00:00:00:03", ["hostID"] = known, ["primary"] = true });
        _server.Add("macaddressassociation", new JsonObject { ["mac"] = "02:00:00:00:00:04", ["hostID"] = known, ["primary"] = false });

        var rows = await CheckAsync("""
            mac
            020000000001|020000000002
            020000000003|020000000004|020000000005
            """, true, "UC");
        var secondary = Assert.Single(await CheckAsync("mac\n020000000006|020000000004", true, "UC"));

        Assert.Equal([FogHostImportAction.Create, FogHostImportAction.Update], rows.Select(r => r.Action));
        Assert.Equal(["UC020000000001", "UC020000000003"], rows.Select(r => r.Name));
        Assert.Equal(FogHostImportAction.Invalid, secondary.Action);
        Assert.All(await FogHostImporter.ApplyAsync(_client, rows), r => Assert.Null(r.Error));
        Assert.Equal(["02:00:00:00:00:01", "02:00:00:00:00:02"], Macs("UC020000000001"));
        Assert.Equal(["02:00:00:00:00:03", "02:00:00:00:00:04", "02:00:00:00:00:05"], Macs("UC020000000003"));

        IEnumerable<string> Macs(string name) => _server.Named("host", name)["macs"]!.AsArray().Select(m => m!.ToString());
    }

    [Theory]
    [InlineData("UC-", true)]
    [InlineData("P1", true)]
    [InlineData("1a", true)]
    [InlineData("A-1", true)]
    [InlineData("", false)]
    [InlineData("123", false)]
    [InlineData("-UC", false)]
    [InlineData("1-", false)]
    [InlineData("U@", false)]
    [InlineData("É", false)]
    [InlineData("SITE", false)]
    public async Task MacPrefix_GivesAValidWindowsName(string prefix, bool valid)
    {
        Assert.Equal(valid, FogHostImportOptions.IsValidMacNamePrefix(prefix));
        if (!valid)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => CheckAsync("mac\n020000000001", prefix: prefix));
            return;
        }

        var row = Assert.Single(await CheckAsync("mac\n020000000001", prefix: prefix));
        Assert.Equal((FogHostImportAction.Create, prefix.ToUpperInvariant() + "020000000001"), (row.Action, row.Name));
        Assert.Null(ComputerNameRules.Check(row.Name));
    }

    [Fact]
    public async Task MacPrefix_RefusesASecondaryAddressEvenWhenTheAssociationOmitsItsRole()
    {
        var id = _server.Add("host", new JsonObject { ["name"] = "UC020000000001", ["primac"] = "02:00:00:00:00:02" });
        _server.Add("macaddressassociation", new JsonObject { ["mac"] = "020000000001", ["hostID"] = id });

        var row = Assert.Single(await CheckAsync("mac\n020000000001", true, "UC"));

        Assert.Equal(FogHostImportAction.Invalid, row.Action);
        Assert.Contains("principale", row.Problem, StringComparison.Ordinal);
        Assert.Empty(_server.Writes);
    }

    [Fact]
    public async Task Update_AddsTheNewAddressesAndGroups()
    {
        var host = _server.Add("host", new JsonObject { ["name"] = "PC-1", ["macs"] = new JsonArray("02:00:00:00:00:01") });
        _server.Add("macaddressassociation", new JsonObject { ["mac"] = "02:00:00:00:00:01", ["hostID"] = host });

        var rows = await CheckAsync("nom;mac;description;groupe\nACCUEIL;02:00:00:00:00:01 02:00:00:00:00:0A;Bureau;Salle 1\n", update: true);
        Assert.Equal((FogHostImportAction.Update, host), (rows[0].Action, rows[0].ExistingId));
        Assert.Null(Assert.Single(await FogHostImporter.ApplyAsync(_client, rows)).Error);

        var saved = Assert.Single(_server.All("host"));
        Assert.Equal(("ACCUEIL", "Bureau"), (saved["name"]!.ToString(), saved["description"]!.ToString()));
        Assert.Equal(["02:00:00:00:00:01", "02:00:00:00:00:0a"], saved["macs"]!.AsArray().Select(m => m!.ToString()));
        Assert.Equal(host, (int)Assert.Single(_server.All("groupassociation"))["hostID"]!);
    }

    [Fact]
    public async Task OneRefusedHost_DoesNotStopTheOthers()
    {
        var rows = await CheckAsync("PC-1;02:00:00:00:00:01\nPC-2;02:00:00:00:00:02\n");
        var first = true;
        _server.Intercept = r =>
        {
            if (r.Method != HttpMethod.Post || !first)
            {
                return null;
            }

            first = false;
            return FakeFogServer.Problem(System.Net.HttpStatusCode.Conflict, "resource.duplicate", "Conflict");
        };

        var results = await FogHostImporter.ApplyAsync(_client, rows);

        Assert.Contains("existe déjà", results[0].Error, StringComparison.Ordinal);
        Assert.Null(results[1].Error);
    }

    [Fact]
    public async Task Check_NamesTheGroupThatFogCannotHold()
    {
        var name = new string('g', 51);

        var rows = await CheckAsync($"nom;mac;groupe\nPC-1;02:00:00:00:00:01;Salle 1\nPC-2;02:00:00:00:00:02;{name}\nPC-3;02:00:00:00:00:03;{name[..50]}\n");

        Assert.Equal([FogHostImportAction.Create, FogHostImportAction.Invalid, FogHostImportAction.Create], rows.Select(r => r.Action));
        Assert.Contains($"« {name} » dépasse 50", rows[1].Problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"id":0}""")]
    [InlineData("""{"id":-1}""")]
    public async Task Import_InvalidGroupIdStopsOnlyDependentRows(string response)
    {
        var rows = await CheckAsync("nom;mac;groupe\nPC-1;02:00:00:00:00:01;Salle 1\nPC-2;02:00:00:00:00:02;Salle 1\nPC-3;02:00:00:00:00:03;\n");
        _server.Intercept = r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath.EndsWith("/group", StringComparison.Ordinal)
            ? FakeFogServer.Json(response, System.Net.HttpStatusCode.Created)
            : null;
        var seen = new List<FogHostImportResult>();

        var results = await FogHostImporter.ApplyAsync(_client, rows, new Recorder(seen));

        Assert.Equal(results, seen);
        Assert.All(results.Take(2), row => Assert.Contains("Salle 1", row.Error, StringComparison.Ordinal));
        Assert.Null(results[2].Error);
        Assert.Equal("PC-3", Assert.Single(_server.All("host"))["name"]!.ToString());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"id":0}""")]
    public async Task Import_UnconfirmedHostCreationIsNotReportedAsSuccessOrRetried(string response)
    {
        var rows = await CheckAsync("PC-1;02:00:00:00:00:01\nPC-2;02:00:00:00:00:02\n");
        var posts = 0;
        _server.Intercept = r => r.Method == HttpMethod.Post && ++posts == 1
            ? FakeFogServer.Json(response, System.Net.HttpStatusCode.Created)
            : null;

        var results = await FogHostImporter.ApplyAsync(_client, rows);

        Assert.Contains("identifiant", results[0].Error, StringComparison.Ordinal);
        Assert.Null(results[0].HostId);
        Assert.Null(results[1].Error);
        Assert.True(results[1].HostId > 0);
        Assert.Equal(2, posts);
        Assert.Equal("PC-2", Assert.Single(_server.All("host"))["name"]!.ToString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Import_WrongUpdateIdStopsBeforeAttachingTheGroup(int wrongReply)
    {
        _server.Add("group", new JsonObject { ["name"] = "Salle 1" });
        var id = _server.Add("host", new JsonObject { ["name"] = "PC-1", ["macs"] = new JsonArray("02:00:00:00:00:01") });
        var rows = await CheckAsync("nom;mac;groupe\nPC-1;02:00:00:00:00:01 02:00:00:00:00:02;Salle 1\n", update: true);
        var updates = 0;
        _server.Intercept = r => r.Method == HttpMethod.Put && r.RequestUri!.AbsolutePath.EndsWith("/host/" + id, StringComparison.Ordinal) && ++updates == wrongReply
            ? FakeFogServer.Json("""{"id":4567,"macs":["02:00:00:00:00:12"]}""")
            : null;

        var result = Assert.Single(await FogHostImporter.ApplyAsync(_client, rows));

        Assert.Equal(id, result.HostId);
        Assert.Contains("identifiant", result.Error, StringComparison.Ordinal);
        Assert.Equal(wrongReply, updates);
        Assert.Empty(_server.All("groupassociation"));
    }

    [Fact]
    public async Task OneRefusedGroup_StopsOnlyItsHosts()
    {
        var rows = await CheckAsync("nom;mac;groupe\nPC-1;02:00:00:00:00:01;Salle 1\nPC-2;02:00:00:00:00:02;Salle 2\nPC-3;02:00:00:00:00:03;\n");
        var groups = 0;
        _server.Intercept = r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath.EndsWith("/group", StringComparison.Ordinal) && ++groups == 2
            ? FakeFogServer.Problem(System.Net.HttpStatusCode.Forbidden, "auth.forbidden", "Forbidden")
            : null;

        var results = await FogHostImporter.ApplyAsync(_client, rows);

        Assert.Equal([true, false, true], results.Select(r => r.Error is null));
        Assert.StartsWith("groupe « Salle 2 » : ", results[1].Error, StringComparison.Ordinal);
        Assert.Equal(["PC-1", "PC-3"], _server.All("host").Select(h => h["name"]!.ToString()));
    }

    private Task<IReadOnlyList<FogHostImportRow>> CheckAsync(string text, bool update = false, string? prefix = null)
    {
        var csv = FogHostCsv.Parse(text);
        return FogHostImporter.CheckAsync(_client, csv, new FogHostImportOptions { Mapping = csv.SuggestMapping(), UpdateExisting = update, MacNamePrefix = prefix });
    }

    private sealed class Recorder(List<FogHostImportResult> results) : IProgress<FogHostImportResult>
    {
        public void Report(FogHostImportResult value) => results.Add(value);
    }
}
