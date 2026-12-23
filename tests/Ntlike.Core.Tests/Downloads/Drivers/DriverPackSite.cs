using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Drivers;
using Ntlike.Core.Execution;

namespace Ntlike.Core.Tests.Downloads.Drivers;

/// <summary>Catalogues d'essai de Dell, HP et Lenovo, servis localement, et programmes simulés.</summary>
internal sealed class DriverPackSite : IAsyncDisposable
{
    public const string DellCatalog = "https://downloads.dell.com/catalog/DriverPackCatalog.cab";
    public const string HpCatalog = "https://hpia.hpcloud.hp.com/downloads/driverpackcatalog/HPClientDriverPackCatalog.cab";
    public const string LenovoCatalog = "https://download.lenovo.com/cdrt/td/catalogv2.xml";
    public const string DellPack = "https://downloads.dell.com/FOLDER11/1/latitude-5450-win11-a05.exe";
    public const string DellPE = "https://downloads.dell.com/FOLDER12/1/WinPE11.0-Drivers-A03.cab";
    public const string HpPack = "https://ftp.hp.com/pub/softpaq/sp150001-150500/sp150123.exe";
    public const string HpOldPack = "https://ftp.hp.com/pub/softpaq/sp140001-140500/sp140123.exe";
    public const string LenovoPack = "https://download.lenovo.com/pccbbs/mobiles/tp_t14_w11_23h2_202406.exe";

    public static readonly byte[] DellBytes = DownloadSandbox.RandomBytes(4000, 1);
    public static readonly byte[] DellPEBytes = [.. "MSCF"u8, .. DownloadSandbox.RandomBytes(500, 2)];
    public static readonly byte[] HpBytes = DownloadSandbox.RandomBytes(3000, 3);
    public static readonly byte[] LenovoBytes = DownloadSandbox.RandomBytes(2000, 4);

    private readonly HttpClient _http;

    public DriverPackSite()
    {
        _http = Server.CreateMirror(followRedirects: true);
        Serve(DellCatalog, Cabinet(DellXml));
        Serve(HpCatalog, Cabinet(HpXml));
        Serve(LenovoCatalog, Encoding.UTF8.GetBytes(LenovoXml));
        Serve(DellPack, DellBytes);
        Serve(DellPE, DellPEBytes);
        Serve(HpPack, HpBytes);
        Serve(LenovoPack, LenovoBytes);
        Catalog = NewCatalog();
        Store = new DriverPackStore(new FileDownloader(_http, new FileDownloaderOptions { RetryDelays = [] }), Runner) { RunsPrograms = true };
    }

    public TestHttpServer Server { get; } = new();

    public DownloadSandbox Sandbox { get; } = new();

    public ManualTime Time { get; } = new();

    public PackRunner Runner { get; } = new();

    public DriverPackCatalogClient Catalog { get; }

    public DriverPackStore Store { get; }

    public string Root => DriverPackStore.DefaultRoot(Sandbox.Folder);

    /// <summary>Format documenté par Dell : manifeste signé, chemins relatifs à <c>baseLocation</c>.</summary>
    public static string DellXml => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <DriverPackManifest xmlns="openmanifest" baseLocation="downloads.dell.com" dateTime="2026-12-01T00:00:00-06:00" version="26.12.00">
          <DriverPackage path="FOLDER11/1/latitude-5450-win11-a05.exe" type="win" format="EXE" size="{DellBytes.Length}" hashMD5="{Md5(DellBytes)}" dateTime="2026-09-15T08:00:00-05:00" dellVersion="A05" releaseID="ABCDE">
            <Name><Display lang="en"><![CDATA[latitude-5450-win11-a05.exe]]></Display></Name>
            <Cryptography><Hash algorithm="SHA256">{Sha256(DellBytes)}</Hash><Hash algorithm="MD5">{Md5(DellBytes)}</Hash></Cryptography>
            <SupportedOperatingSystems>
              <OperatingSystem osCode="Windows11" osVendor="Microsoft" osArch="x64" majorVersion="10" minorVersion="0"><Display lang="en"><![CDATA[Windows 11 x64]]></Display></OperatingSystem>
            </SupportedOperatingSystems>
            <SupportedSystems>
              <Brand key="3" prefix="LAT"><Display lang="en"><![CDATA[Latitude]]></Display>
                <Model systemID="0CB1" name="Latitude 5450"><Display lang="en"><![CDATA[5450]]></Display></Model>
                <Model systemID="0CB2" name="Latitude 5450"><Display lang="en"><![CDATA[5450]]></Display></Model>
                <Model systemID="0CB3" name="Latitude 5550"><Display lang="en"><![CDATA[5550]]></Display></Model>
              </Brand>
            </SupportedSystems>
          </DriverPackage>
          <DriverPackage path="FOLDER10/1/latitude-5450-win11-a01.cab" type="win" hashMD5="{new string('1', 32)}" dateTime="2025-01-15T08:00:00-05:00" dellVersion="A01">
            <SupportedOperatingSystems><OperatingSystem osCode="Windows11" osArch="x64" /></SupportedOperatingSystems>
            <SupportedSystems><Brand><Model systemID="0CB1" name="Latitude 5450" /></Brand></SupportedSystems>
          </DriverPackage>
          <DriverPackage path="FOLDER12/1/WinPE11.0-Drivers-A03.cab" type="WinPE" hashMD5="{Md5(DellPEBytes)}" dateTime="2026-02-01T00:00:00" dellVersion="A03">
            <SupportedOperatingSystems><OperatingSystem osCode="WinPE11.0" osArch="x64" /></SupportedOperatingSystems>
          </DriverPackage>
        </DriverPackManifest>
        """;

    /// <summary>Format de HP : fichiers d'un côté, modèles et systèmes de l'autre.</summary>
    public static string HpXml => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <NewDataSet>
          <HPClientDriverPackCatalog>
            <ToolVersion>1.0</ToolVersion>
            <SoftPaqList>
              <SoftPaq><Id>sp150123</Id><Name>HP EliteBook 840 G11 Windows 11 24H2 Driver Pack</Name><Version>1.00 A 1</Version><Category>Manageability - Driver Pack</Category>
                <DateReleased>2026-06-11</DateReleased><Url>https://ftp.hp.com/pub/softpaq/sp150001-150500/sp150123.exe</Url><Size>{HpBytes.Length}</Size><MD5>{Md5(HpBytes)}</MD5><SHA256>{Sha256(HpBytes)}</SHA256></SoftPaq>
              <SoftPaq><Id>sp140123</Id><Name>HP EliteBook 840 G11 Windows 11 23H2 Driver Pack</Name><Version>2.00</Version><DateReleased>2025-03-02</DateReleased>
                <Url>ftp.hp.com/pub/softpaq/sp140001-140500/sp140123.exe</Url><Size>10</Size><SHA256>{new string('A', 64)}</SHA256></SoftPaq>
            </SoftPaqList>
            <ProductOSDriverPackList>
              <ProductOSDriverPack><ProductType>Laptops</ProductType><SystemId>8c26,8c27</SystemId><SystemName>HP EliteBook 840 14 inch G11 Notebook PC</SystemName><OSName>Windows 11 64-bit, 24H2</OSName><OSId>4500</OSId><SoftPaqId>sp150123</SoftPaqId></ProductOSDriverPack>
              <ProductOSDriverPack><ProductType>Laptops</ProductType><SystemId>8c26,8c27</SystemId><SystemName>HP EliteBook 840 14 inch G11 Notebook PC</SystemName><OSName>Windows 11 64-bit, 23H2</OSName><OSId>4400</OSId><SoftPaqId>sp140123</SoftPaqId></ProductOSDriverPack>
              <ProductOSDriverPack><ProductType>Laptops</ProductType><SystemId>8c26</SystemId><SystemName>HP EliteBook 860 16 inch G11 Notebook PC</SystemName><OSId>4500</OSId><SoftPaqId>sp150123</SoftPaqId></ProductOSDriverPack>
            </ProductOSDriverPackList>
            <OSList><OS><Id>4500</Id><Name>Windows 11 64-bit, 24H2</Name></OS><OS><Id>4400</Id><Name>Windows 11 64-bit, 23H2</Name></OS></OSList>
          </HPClientDriverPackCatalog>
        </NewDataSet>
        """;

    /// <summary>Format de Lenovo : MD5 dans <c>crc</c>, date en année et mois.</summary>
    public static string LenovoXml => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <ModelList version="2.0">
          <Model name="ThinkPad T14 Gen 5 Type 21ML 21MM">
            <Types><Type>21ML</Type><Type>21MM</Type></Types>
            <SCCM os="win11" version="23H2" date="202406" crc="{Md5(LenovoBytes).ToUpperInvariant()}">https://download.lenovo.com/pccbbs/mobiles/tp_t14_w11_23h2_202406.exe</SCCM>
            <SCCM os="win10" version="22H2" date="202401" crc="{new string('2', 32)}">https://download.lenovo.com/pccbbs/mobiles/tp_t14_w10_22h2_202401.exe</SCCM>
          </Model>
          <Model name="ThinkPad T14 Gen 4 Type 21HD">
            <Types><Type>21HD</Type></Types>
            <SCCM os="win11" version="*" date="202309" crc="">https://download.lenovo.com/pccbbs/mobiles/tp_t14g4_w11.exe</SCCM>
          </Model>
        </ModelList>
        """;

    /// <summary>CAB d'essai : la signature du format, puis le contenu, que <see cref="PackRunner"/> sait rendre.</summary>
    public static byte[] Cabinet(string xml) => [.. "MSCF"u8, .. Encoding.UTF8.GetBytes(xml)];

    public static string Sha256(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public static string Md5(byte[] data) => Convert.ToHexStringLower(MD5.HashData(data));

    public void Serve(string address, byte[] content) => Server.Files[TestHttpServer.PathOf(address)] = new ServedFile { Content = content };

    public DriverPackCatalogClient NewCatalog() => new(_http, Runner, Path.Combine(Sandbox.Folder, "Catalogues"), time: Time);

    public async Task<DriverPack> PackAsync(string address) => (await Catalog.LoadAsync()).Packs.First(p => p.Address == address);

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await Server.DisposeAsync();
        Sandbox.Dispose();
    }
}

/// <summary>Programmes simulés : extraction d'un CAB, lecture d'une signature, extraction d'un pack.</summary>
internal sealed partial class PackRunner : IProcessRunner
{
    public List<ProcessRequest> Requests { get; } = [];

    /// <summary>Programmes de constructeur lancés.</summary>
    public IEnumerable<ProcessRequest> Programs => Requests.Where(r => IsPack(r.FileName));

    public string SignatureStatus { get; set; } = "Valid";

    /// <summary>Organisation du certificat ; null = celle qu'annonce l'adresse du pack.</summary>
    public string? Signer { get; set; }

    public int ExitCode { get; set; }

    public bool TimesOut { get; set; }

    public bool WritesInf { get; set; } = true;

    public Task<ProcessResult> RunAsync(ProcessRequest request, Action<string>? outputLine = null, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        if (request.Arguments.Contains("Get-AuthenticodeSignature", StringComparison.Ordinal))
        {
            // Le nom du dossier temporaire est tiré au hasard et peut contenir « HP » : seul le dossier du constructeur compte.
            var signer = Signer ?? Manufacturer().Match(request.Arguments).Groups[1].Value switch { "Dell" => "Dell Inc", "HP" => "HP Inc.", _ => "Lenovo" };
            return Result(0, $"status:{SignatureStatus}\r\ncertificate:{Certificate(signer)}\r\n");
        }

        if (IsPack(request.FileName))
        {
            var folder = PackFolder().Match(request.Arguments);
            Extract(folder.Groups[1].Success ? folder.Groups[1].Value : folder.Groups[2].Value);
            return Task.FromResult(new ProcessResult(TimesOut ? -1 : ExitCode, string.Empty, string.Empty, TimeSpan.Zero) { TimedOut = TimesOut });
        }

        var paths = Quoted().Matches(request.Arguments).Select(m => m.Groups[1].Value).ToList();
        var cabinet = paths.Single(File.Exists);
        var output = paths.Single(Directory.Exists);
        if (cabinet.EndsWith("products.cab", StringComparison.Ordinal))
        {
            File.WriteAllBytes(Path.Combine(output, "catalogue.xml"), File.ReadAllBytes(cabinet)[4..]);
        }
        else
        {
            Extract(output);
        }

        return Result(0, string.Empty);
    }

    public static string Certificate(string organization)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var name = new X500DistinguishedNameBuilder();
        name.AddCommonName("Signature");
        name.AddOrganizationName(organization);
        name.AddCountryOrRegion("US");
        using var certificate = new CertificateRequest(name.Build(), key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(80));
        return Convert.ToBase64String(certificate.RawData);
    }

    private static Task<ProcessResult> Result(int code, string output) => Task.FromResult(new ProcessResult(code, output, string.Empty, TimeSpan.Zero));

    private static bool IsPack(string program) => program.Contains("Drivers", StringComparison.Ordinal);

    private void Extract(string folder)
    {
        var target = Directory.CreateDirectory(Path.Combine(folder, "network")).FullName;
        File.WriteAllText(Path.Combine(target, "lisez-moi.txt"), "x");
        if (WritesInf)
        {
            File.WriteAllText(Path.Combine(target, "e1d.inf"), "[Version]\r\nSignature=\"$Windows NT$\"\r\nCatalogFile=e1d.cat\r\n[Manufacturer]\r\n%I%=Intel,NTamd64\r\n[Intel.NTamd64]\r\n");
        }
    }

    [GeneratedRegex(@"[\\/](Dell|HP|Lenovo)[\\/]")]
    private static partial Regex Manufacturer();

    [GeneratedRegex(@"(?:/e=|/f |/DIR=)(?:""([^""]+)""|(\S+))")]
    private static partial Regex PackFolder();

    [GeneratedRegex(@"""([^""]+)""")]
    private static partial Regex Quoted();
}
