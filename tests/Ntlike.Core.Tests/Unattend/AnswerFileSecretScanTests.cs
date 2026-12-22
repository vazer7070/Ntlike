using System.Text.RegularExpressions;
using Ntlike.Core.Catalog;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>Secrets reconnus dans un fichier de réponses, par NTLike et par les scripts WDS générés.</summary>
public sealed class AnswerFileSecretScanTests
{
    /// <summary>Fragments de fichiers de réponses et présence d'un mot de passe, d'un identifiant ou d'un blob.</summary>
    public static TheoryData<string, bool> Fragments { get; } = new()
    {
        { "<AdministratorPassword><Value>x</Value><PlainText>false</PlainText></AdministratorPassword>", true },
        { "<LocalAccount wcm:action=\"add\"><Password><Value>x</Value></Password></LocalAccount>", true },
        { "<Credentials><Domain>CORP</Domain><Username>svc</Username></Credentials>", true },
        { "<Identification><MachinePassword>x</MachinePassword><UnsecureJoin>true</UnsecureJoin></Identification>", true },
        { "<Provisioning><AccountData>QUJD</AccountData></Provisioning>", true },
        { "<u:Password>x</u:Password>", true },
        { "< password wcm:keyValue=\"1\">x</password>", true },
        { "<!-- <Password>ancien</Password> -->", true },
        { "<ComputerName>PC-01</ComputerName>", false },
        { "<PasswordNeverExpires>true</PasswordNeverExpires>", false },
        { "<PathAndCredentials wcm:action=\"add\"><Path>D:\\Drivers</Path></PathAndCredentials>", false },
        { "<CommandLine>cmd /c echo Password</CommandLine>", false },
    };

    [Theory]
    [MemberData(nameof(Fragments))]
    public void Credential_elements_are_recognised(string xml, bool expected) =>
        Assert.Equal(expected ? AnswerFileSecrets.Credentials : AnswerFileSecrets.None, AnswerFileSecretScan.Find(xml));

    [Theory]
    [MemberData(nameof(Fragments))]
    public void Generated_wds_scripts_apply_the_same_rule(string xml, bool expected)
    {
        var template = EmbeddedTemplates.ReadText("Deployment/Wds-ClientCommon.ps1");
        var pattern = Regex.Match(template, @"return \$Content -match '(?<pattern>[^']+)'", RegexOptions.CultureInvariant).Groups["pattern"].Value;

        // -match de PowerShell ignore la casse et utilise les expressions régulières de .NET.
        Assert.NotEmpty(pattern);
        Assert.Equal(expected, Regex.IsMatch(xml, pattern, RegexOptions.IgnoreCase));
    }

    [Theory]
    [InlineData("<ProductKey>ABCDE-FGHIJ-KLMNO-PQRST-UVWXY</ProductKey>", true)]
    [InlineData("<ProductKey><Key>abcde-fghij-klmno-pqrst-uvwxy</Key></ProductKey>", true)]
    [InlineData("<CommandLine>cscript slmgr.vbs /ipk ABCDE-FGHIJ-KLMNO-PQRST-UVWXY</CommandLine>", true)]
    [InlineData("<ProductKey>W269N-WFGWX-YVC9B-4J6C9-T83GX</ProductKey>", false)]
    [InlineData("<ProductKey><Key></Key></ProductKey>", false)]
    [InlineData("<Path>C:\\{DE94BBA4-06D1-4D40-A16A-BFD50179D6AC}</Path>", false)]
    public void Only_unpublished_product_keys_are_secrets(string xml, bool expected) =>
        Assert.Equal(expected ? AnswerFileSecrets.ProductKey : AnswerFileSecrets.None, AnswerFileSecretScan.Find(xml));

    [Fact]
    public void Several_kinds_of_secrets_are_combined() =>
        Assert.Equal(
            AnswerFileSecrets.Credentials | AnswerFileSecrets.ProductKey,
            AnswerFileSecretScan.Find("<ProductKey>ABCDE-FGHIJ-KLMNO-PQRST-UVWXY</ProductKey><Password>x</Password>"));
}
