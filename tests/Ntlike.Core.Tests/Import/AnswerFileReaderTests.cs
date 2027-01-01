using System.Text;
using System.Xml.Linq;
using Ntlike.Core.Deployment.Disks;
using Ntlike.Core.Import;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Unattend;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.Import;

public sealed class AnswerFileReaderTests
{
    /// <summary>Fichier de l'Assistant Gestion d'installation, avec ce que NTLike n'a pas en champ.</summary>
    internal const string Wsim = """
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend">
            <servicing><package action="configure"><assemblyIdentity name="Microsoft-Windows-Foundation-Package" version="10.0.26100.1" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="" /></package></servicing>
            <settings pass="windowsPE">
                <component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                    <!-- Disque du parc -->
                    <DiskConfiguration>
                        <Disk wcm:action="add">
                            <ModifyPartitions>
                                <ModifyPartition wcm:action="add"><Label>Data</Label><Letter>D</Letter><Format>NTFS</Format><Order>3</Order><PartitionID>4</PartitionID></ModifyPartition>
                                <ModifyPartition wcm:action="add"><Order>1</Order><PartitionID>1</PartitionID><Format>FAT32</Format></ModifyPartition>
                                <ModifyPartition wcm:action="add"><Order>2</Order><PartitionID>3</PartitionID><Format>NTFS</Format><Letter>C</Letter></ModifyPartition>
                            </ModifyPartitions>
                            <CreatePartitions>
                                <CreatePartition wcm:action="add"><Order>1</Order><Size>260</Size><Type>EFI</Type></CreatePartition>
                                <CreatePartition wcm:action="add"><Order>2</Order><Size>16</Size><Type>MSR</Type></CreatePartition>
                                <CreatePartition wcm:action="add"><Order>3</Order><Size>102400</Size><Type>Primary</Type></CreatePartition>
                                <CreatePartition wcm:action="add"><Order>4</Order><Extend>true</Extend><Type>Primary</Type></CreatePartition>
                            </CreatePartitions>
                            <DiskID>0</DiskID><WillWipeDisk>true</WillWipeDisk>
                        </Disk>
                    </DiskConfiguration>
                    <ImageInstall><OSImage><InstallFrom><MetaData wcm:action="add"><Key>/IMAGE/NAME</Key><Value>Windows 11 Pro</Value></MetaData></InstallFrom><InstallTo><DiskID>0</DiskID><PartitionID>3</PartitionID></InstallTo></OSImage></ImageInstall>
                    <UserData><AcceptEula>true</AcceptEula><ProductKey><Key>VK7JG-NPHTM-C97JM-9MPGT-3V66T</Key><WillShowUI>Never</WillShowUI></ProductKey></UserData>
                    <RunSynchronous>
                        <RunSynchronousCommand wcm:action="add"><Order>10</Order><Path>net use Z: \\srv\img</Path><Credentials><Domain>CORP</Domain><Username>lecteur</Username><Password>Secret1!</Password></Credentials></RunSynchronousCommand>
                        <RunSynchronousCommand wcm:action="add"><Order>20</Order><Path>cmd /c ping -n 5 127.0.0.1</Path></RunSynchronousCommand>
                        <RunSynchronousCommand wcm:action="add"><Order>30</Order><Path>cmd /c ping -n 5 127.0.0.1</Path></RunSynchronousCommand>
                    </RunSynchronous>
                </component>
                <component name="Microsoft-Windows-PnpCustomizationsWinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                    <DriverPaths><PathAndCredentials wcm:action="add" wcm:keyValue="a"><Path>\\srv\drv</Path><Credentials><Username>u</Username><Password>p</Password></Credentials></PathAndCredentials></DriverPaths>
                </component>
            </settings>
            <settings pass="specialize">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
                    <ComputerName>PC-42</ComputerName><CopyProfile>true</CopyProfile><TimeZone>UTC</TimeZone>
                </component>
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="x86" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS"><ComputerName>PC-32</ComputerName></component>
            </settings>
            <settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
                    <UserAccounts>
                        <AdministratorPassword><Value>QQBkAG0AMQBBAGQAbQBpAG4AaQBzAHQAcgBhAHQAbwByAFAAYQBzAHMAdwBvAHIAZAA=</Value><PlainText>false</PlainText></AdministratorPassword>
                        <LocalAccounts>
                            <LocalAccount wcm:action="add"><Password><Value>Clair1</Value><PlainText>true</PlainText></Password><Name>alice</Name><Group>Administrators;Remote Desktop Users</Group></LocalAccount>
                            <LocalAccount wcm:action="add"><Password><Value /><PlainText>true</PlainText></Password><Name>bob</Name><Group>Users</Group></LocalAccount>
                        </LocalAccounts>
                    </UserAccounts>
                    <OOBE><HideEULAPage>true</HideEULAPage><ProtectYourPC>1</ProtectYourPC><VMModeOptimizations><SkipNotifyUILanguageChange>true</SkipNotifyUILanguageChange></VMModeOptimizations></OOBE>
                    <LogonCommands><AsynchronousCommand wcm:action="add"><Order>1</Order><CommandLine>notepad</CommandLine></AsynchronousCommand></LogonCommands>
                </component>
            </settings>
            <cpi:offlineImage cpi:source="wim:c:/images/install.wim#Windows 11 Pro" xmlns:cpi="urn:schemas-microsoft-com:cpi" />
        </unattend>
        """;

    /// <summary>Fichier d'un générateur en ligne : des scripts dans un bloc à lui, relus par ses propres commandes.</summary>
    internal const string WithScripts = """
        <?xml version="1.0" encoding="utf-8"?>
        <!-- https://generateur.exemple/ -->
        <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
        	<settings pass="offlineServicing"></settings>
        	<settings pass="windowsPE">
        		<component name="Microsoft-Windows-International-Core-WinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS"><SetupUILanguage><UILanguage>fr-FR</UILanguage></SetupUILanguage><InputLocale>040c:0000040c</InputLocale><SystemLocale>fr-FR</SystemLocale><UILanguage>fr-FR</UILanguage><UserLocale>fr-FR</UserLocale></component>
        		<component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<UserData><ProductKey><Key>00000-00000-00000-00000-00000</Key><WillShowUI>OnError</WillShowUI></ProductKey><AcceptEula>true</AcceptEula></UserData>
        			<UseConfigurationSet>false</UseConfigurationSet>
        			<RunSynchronous><RunSynchronousCommand wcm:action="add"><Order>1</Order><Path>reg.exe add "HKLM\SYSTEM\Setup\LabConfig" /v BypassTPMCheck /t REG_DWORD /d 1 /f</Path></RunSynchronousCommand></RunSynchronous>
        		</component>
        	</settings>
        	<settings pass="specialize">
        		<component name="Microsoft-Windows-Deployment" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<RunSynchronous><RunSynchronousCommand wcm:action="add"><Order>1</Order><Path>powershell.exe -Command "[xml]::new().Load('C:\Windows\Panther\unattend.xml')"</Path></RunSynchronousCommand></RunSynchronous>
        		</component>
        	</settings>
        	<Extensions xmlns="https://generateur.exemple/unattend/">
        		<ExtractScript>
        param([xml] $Document);
        foreach( $file in $Document.unattend.Extensions.File ) { 'é' }
        		</ExtractScript>
        		<File path="C:\Windows\Setup\Scripts\Specialize.ps1"><![CDATA[$x = 1 -and "a" -lt 3; # <&>
        ]]></File>
        	</Extensions>
        </unattend>
        """;

    [Fact]
    public void Wsim_KnownSettingsBecomeFields()
    {
        var import = AnswerFileReader.Read(Wsim);
        var options = import.Options;

        Assert.Empty(import.Differences);
        Assert.Equal(UnattendScenario.MediaInstall, import.Scenario);
        Assert.Equal("Windows 11 Pro", options.EditionName);
        Assert.Equal("VK7JG-NPHTM-C97JM-9MPGT-3V66T", options.ProductKey);
        Assert.Equal((ComputerNameMode.Fixed, "PC-42", "UTC"), (options.ComputerNameMode, options.ComputerName, options.TimeZone));
        Assert.Equal(["alice", "bob"], options.LocalAccounts.Select(a => a.Name));
        Assert.Equal([true, false], options.LocalAccounts.Select(a => a.IsAdministrator));
        Assert.Equal("Clair1", options.LocalAccounts[0].Password?.Data);
        Assert.Null(options.LocalAccounts[1].Password);
        Assert.Equal("Adm1", options.AdministratorPassword?.Data);
        Assert.Equal(ProtectYourPcLevel.Recommended, options.ProtectYourPc);
        Assert.Null(import.Domain);
    }

    [Fact]
    public void Wsim_TheRestIsKeptAsFragments()
    {
        var import = AnswerFileReader.Read(Wsim);
        var fragments = import.Options.Fragments;

        Assert.All(fragments, f => Assert.NotNull(UnattendFragments.Parse(f, out _, out _)));
        Assert.Equal("Partitions", fragments[0].Name);
        var text = string.Concat(fragments.Select(f => f.Xml));
        foreach (var expected in new[] { "102400", "Secret1!", @"\\srv\drv", "SkipNotifyUILanguageChange", "AsynchronousCommand", "CopyProfile", "PC-32", "servicing", "offlineImage", "Remote Desktop Users" })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        // Deux commandes identiques restent deux commandes.
        var written = AnswerFileRoundTripTests.Rewrite(import);
        Assert.Equal(2, written.Commands("windowsPE").Count(c => c.Contains("ping", StringComparison.Ordinal)));
        Assert.Contains(import.Issues, i => i.Code == ImportIssueCodes.SecretKeptAsXml);
        Assert.Contains(import.Issues, i => i.Code == ImportIssueCodes.CommentsLost);
        Assert.All(import.Issues, i => Assert.DoesNotContain("Secret1!", i.ToString() + i.Detail, StringComparison.Ordinal));
    }

    /// <summary>Sans nom, Windows en choisit un au hasard ; NTLite écrit <c>[Prompt]</c> ou <c>%SERIAL%</c>, et le programme qui les remplace.</summary>
    [Theory]
    [InlineData(null, ComputerNameMode.Random, null)]
    [InlineData("*", ComputerNameMode.Random, null)]
    [InlineData("[Prompt]", ComputerNameMode.Prompt, null)]
    [InlineData("PC-%SERIAL%", ComputerNameMode.Pattern, "PC-{SERIAL}")]
    public void TheNameOfTheComputer_IsUnderstood(string? written, ComputerNameMode mode, string? name)
    {
        var import = AnswerFileReader.Read($"""
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="specialize">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64">{(written is null ? string.Empty : $"<ComputerName>{written}</ComputerName>")}<RegisteredOwner>Atelier</RegisteredOwner></component>
                <component name="Microsoft-Windows-Deployment" processorArchitecture="amd64"><RunSynchronous><RunSynchronousCommand><Order>1</Order><Path>cmd.exe /c echo un</Path></RunSynchronousCommand>{(name is null && mode == ComputerNameMode.Random ? string.Empty : "<RunSynchronousCommand><Order>2</Order><Path>cscript.exe C:\\Windows\\Setup\\NTLCompName.vbs</Path></RunSynchronousCommand>")}</RunSynchronous></component>
              </settings>
            </unattend>
            """);

        Assert.Equal((mode, name), (import.Options.ComputerNameMode, import.Options.ComputerName));
        Assert.Empty(import.Differences);
        Assert.DoesNotContain(import.Options.Fragments, f => f.Pass == UnattendPass.Specialize);
        Assert.Equal("cmd.exe /c echo un", Assert.Single(import.Options.SpecializeCommands).CommandLine);
    }

    /// <summary>Le programme de NTLite n'est pas toujours nommé dans le fichier : NTLike pose tout de même sa question.</summary>
    [Fact]
    public void AnAskedName_NeedsNoCommand()
    {
        var import = AnswerFileReader.Read("""
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="specialize">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64"><ComputerName>[Prompt]</ComputerName></component>
              </settings>
            </unattend>
            """);

        Assert.Equal(ComputerNameMode.Prompt, import.Options.ComputerNameMode);
        Assert.Empty(import.Differences);
        Assert.DoesNotContain(import.Options.Fragments, f => f.Pass == UnattendPass.Specialize);
        Assert.Empty(import.Options.SpecializeCommands);
    }

    private static string WithJoin(string name, string identification, string more = "") => $"""
        <unattend xmlns="urn:schemas-microsoft-com:unattend">
          <settings pass="specialize">
            <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64"><ComputerName>{name}</ComputerName></component>
            <component name="Microsoft-Windows-UnattendedJoin" processorArchitecture="amd64"><Identification>{identification}</Identification></component>
            {more}
          </settings>
        </unattend>
        """;

    private const string AskedCredentials = "<Credentials><Domain>CORP</Domain><Password>Jonction1!</Password><Username>svc-join</Username></Credentials><JoinDomain>corp.local</JoinDomain>";

    private static readonly string OwnQuestion = $"""
        <component name="Microsoft-Windows-Deployment" processorArchitecture="amd64"><RunSynchronous><RunSynchronousCommand><Order>1</Order><Path>{System.Security.SecurityElement.Escape(ComputerNamePrompt.Command)}</Path></RunSynchronousCommand></RunSynchronous></component>
        """;

    /// <summary>
    /// Nom demandé, ou calculé d'après l'ordinateur, et jonction : le preset joint l'ordinateur après l'installation, sous ce nom. Une jonction
    /// restée en XML le joindrait avant, une seconde fois, avec son mot de passe en clair.
    /// </summary>
    [Theory]
    [InlineData("[Prompt]", ComputerNameMode.Prompt)]
    [InlineData("*", ComputerNameMode.Prompt)]
    [InlineData("PC-%SERIAL%", ComputerNameMode.Pattern)]
    public void ANameKnownLate_JoinsTheDomainOnce(string name, ComputerNameMode mode)
    {
        var x86 = $"""
            <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="x86"><ComputerName>{name}</ComputerName></component>
            <component name="Microsoft-Windows-Deployment" processorArchitecture="x86"><RunSynchronous><RunSynchronousCommand><Order>1</Order><Path>cscript.exe C:\Windows\Setup\NTLCompName.vbs</Path></RunSynchronousCommand></RunSynchronous></component>
            """;
        const string accounts = "<UserAccounts><DomainAccounts><DomainAccountList><Domain>CORP</Domain><DomainAccount><Name>Tech</Name><Group>Administrators</Group></DomainAccount></DomainAccountList></DomainAccounts></UserAccounts>";
        var text = WithJoin(
            name,
            AskedCredentials + "<MachineObjectOU>OU=Postes,DC=corp,DC=local</MachineObjectOU>",
            (name == "*" ? OwnQuestion : x86) + $"""
                <component name="Microsoft-Windows-UnattendedJoin" processorArchitecture="x86"><Identification>{AskedCredentials}<MachineObjectOU>OU=Postes,DC=corp,DC=local</MachineObjectOU></Identification></component>
                </settings><settings pass="oobeSystem">
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64">{accounts}<OOBE><ProtectYourPC>3</ProtectYourPC></OOBE></component>
                <component name="Microsoft-Windows-Shell-Setup" processorArchitecture="x86">{accounts}</component>
                """);
        var import = AnswerFileReader.Read(text, new AnswerFileImportOptions { Secret = t => SecretValue.FromProtected("essai", "x" + t.Length) });

        Assert.Equal(mode, import.Options.ComputerNameMode);
        Assert.Equal((DomainJoinMode.PostSetup, "corp.local", "svc-join", "CORP", "OU=Postes,DC=corp,DC=local"), (import.Domain!.Mode, import.Domain.Domain, import.Domain.Username, import.Domain.CredentialDomain, import.Domain.OrganizationalUnit));
        Assert.Equal([@"CORP\Tech"], import.Domain.LocalAdministrators);
        Assert.Equal("x10", import.Domain.Password!.Data);
        Assert.Empty(import.Options.Fragments);
        Assert.DoesNotContain(import.Issues, i => i.Severity != IssueSeverity.Info);
        Assert.Empty(import.Differences);

        var preset = new Preset();
        import.ApplyTo(preset);
        Assert.DoesNotContain("Jonction1!", PresetSerializer.Save(preset), StringComparison.Ordinal);
        Assert.DoesNotContain("UnattendedJoin", UnattendTestData.Generate(import.Scenario, import.Options, domain: import.Domain).Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// Un fichier sans dernière passe reste sans elle ; ce que le preset y ajoute ensuite, un compte ou une page masquée, n'est pas retiré avec
    /// ce que NTLike écrit de lui-même.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("<settings pass=\"oobeSystem\"><component name=\"Microsoft-Windows-Shell-Setup\" processorArchitecture=\"amd64\"><RegisteredOwner>Parc</RegisteredOwner></component></settings>")]
    public void AFileWithoutPages_KeepsWhatThePresetAddsLater(string lastPass)
    {
        var import = AnswerFileReader.Read($"""
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="specialize"><component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64"><ComputerName>PC-1</ComputerName></component></settings>{lastPass}
            </unattend>
            """);
        XElement? Shell()
        {
            var root = XElement.Parse(UnattendTestData.Generate(import.Scenario, import.Options).Text);
            return root.Elements().FirstOrDefault(s => (string?)s.Attribute("pass") == "oobeSystem")?.Elements().Single(c => (string?)c.Attribute("name") == "Microsoft-Windows-Shell-Setup");
        }

        Assert.Empty(import.Differences);
        Assert.Null(Shell()?.Element(UnattendXml.Ns + "OOBE")?.Element(UnattendXml.Ns + "ProtectYourPC"));

        import.Options.LocalAccounts.Add(new LocalAccount { Name = "Atelier", IsAdministrator = true, Password = SecretValue.FromPlain("Essai-123!") });
        import.Options.HideEulaPage = true;
        var shell = Shell()!;
        Assert.Contains("Atelier", shell.Element(UnattendXml.Ns + "UserAccounts")!.Value, StringComparison.Ordinal);
        Assert.Equal("true", shell.Element(UnattendXml.Ns + "OOBE")!.Element(UnattendXml.Ns + "HideEULAPage")!.Value);
        Assert.Null(shell.Element(UnattendXml.Ns + "OOBE")!.Element(UnattendXml.Ns + "ProtectYourPC"));
        Assert.DoesNotContain("remove", shell.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Ce que la jonction après l'installation ne sait pas reprendre est dit, sans valeur secrète.</summary>
    [Fact]
    public void AMovedJoin_SaysWhatIsLost()
    {
        const string accounts = """
            </settings><settings pass="oobeSystem"><component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64"><UserAccounts>
              <DomainAccounts><DomainAccountList><Domain>CORP</Domain>
                <DomainAccount><Name>Techniciens</Name><Group>Administrators</Group></DomainAccount>
                <DomainAccount><Name>Visiteurs</Name><Group>Remote Desktop Users</Group></DomainAccount>
              </DomainAccountList></DomainAccounts>
            </UserAccounts></component>
            """;
        var import = AnswerFileReader.Read(WithJoin("[Prompt]", AskedCredentials.Replace("svc-join", "a/b", StringComparison.Ordinal) + "<MachineObjectOU>Postes</MachineObjectOU>", accounts));

        Assert.Equal(DomainJoinMode.PostSetup, import.Domain!.Mode);
        Assert.Equal([@"CORP\Techniciens"], import.Domain.LocalAdministrators);
        Assert.DoesNotContain(import.Options.Fragments, f => f.Xml.Contains("Jonction1!", StringComparison.Ordinal) || f.Xml.Contains("DomainAccount", StringComparison.Ordinal));
        var lost = import.Issues.Where(i => i.Code == ImportIssueCodes.NotEquivalent).Select(i => i.Detail!).ToList();
        foreach (var expected in new[] { "MachineObjectOU : Postes", "Credentials/Username : a/b", "Credentials/Password : •••", "Visiteurs" })
        {
            Assert.Contains(lost, l => l.Contains(expected, StringComparison.Ordinal));
        }

        Assert.DoesNotContain(lost, l => l.Contains("Techniciens", StringComparison.Ordinal) || l.Contains("JoinDomain", StringComparison.Ordinal));
        Assert.All(import.Issues, i => Assert.DoesNotContain("Jonction1!", i.ToString() + i.Detail, StringComparison.Ordinal));
    }

    /// <summary>Groupe de travail, compte créé d'avance, fichier de jonction hors ligne : le fichier de réponses les porte toujours, une seule fois.</summary>
    [Theory]
    [InlineData("<JoinWorkgroup>ATELIER</JoinWorkgroup>", DomainJoinMode.Workgroup, false)]
    [InlineData("<JoinDomain>corp.local</JoinDomain><MachinePassword>Poste1!</MachinePassword><UnsecureJoin>true</UnsecureJoin>", DomainJoinMode.Unattend, false)]
    [InlineData("<Provisioning><AccountData>ARAIAMzMzMyg</AccountData></Provisioning>", null, true)]
    public void AnAskedName_LeavesTheOtherJoins(string identification, DomainJoinMode? mode, bool isFragment)
    {
        var import = AnswerFileReader.Read(WithJoin("[Prompt]", identification));
        Assert.Equal((ComputerNameMode.Prompt, mode), (import.Options.ComputerNameMode, import.Domain?.Mode));
        Assert.Empty(import.Differences);
        Assert.Equal(isFragment, import.Options.Fragments.Any(f => f.Pass == UnattendPass.Specialize));
        Assert.Single(XDocument.Parse(UnattendTestData.Generate(import.Scenario, import.Options, domain: import.Domain).Text).Descendants(), e => e.Name.LocalName == "Identification");
    }

    [Fact]
    public void ScriptsOfAnotherGenerator_SurviveUnchanged()
    {
        var import = AnswerFileReader.Read(WithScripts);
        Assert.Empty(import.Differences);
        Assert.Contains("BypassTPMCheck", Assert.Single(import.Options.WinPECommands).CommandLine, StringComparison.Ordinal);
        Assert.False(import.Options.BypassHardwareRequirements);

        var original = XDocument.Parse(WithScripts).Root!.Elements().Last();
        var written = AnswerFileRoundTripTests.Rewrite(import).ToXDocument().Root!.Elements().Last();
        Assert.Equal(original.Name, written.Name);
        Assert.Equal(original.Elements().Select(e => e.Value), written.Elements().Select(e => e.Value));
        Assert.Equal((string?)original.Elements().Last().Attribute("path"), (string?)written.Elements().Last().Attribute("path"));
    }

    [Fact]
    public void Secrets_TakeTheRequestedForm()
    {
        var import = AnswerFileReader.Read(Wsim, new AnswerFileImportOptions { Secret = text => SecretValue.FromProtected("essai", "x" + text.Length) });
        Assert.Equal((SecretStorage.Protected, "x6"), (import.Options.LocalAccounts[0].Password!.Storage, import.Options.LocalAccounts[0].Password!.Data));
        Assert.Equal("essai", import.Options.AdministratorPassword!.Protector);
    }

    [Fact]
    public void PasswordsErasedByWindows_AreReportedAndNotUsed()
    {
        var import = AnswerFileReader.Read(Wsim.Replace("Clair1", "*SENSITIVE*DATA*DELETED*", StringComparison.Ordinal));
        Assert.Null(import.Options.LocalAccounts[0].Password);
        Assert.Contains(import.Issues, i => i.Code == ImportIssueCodes.PasswordErased);
    }

    [Fact]
    public void PartsWindowsIgnores_AreReported()
    {
        var import = AnswerFileReader.Read("""
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <component name="Microsoft-Windows-Shell-Setup"><OOBE /></component>
              <settings pass="oobeSysteme"><component name="X"><Y>1</Y></component></settings>
            </unattend>
            """);
        Assert.Equal(["Microsoft-Windows-Shell-Setup", "settings pass=\"oobeSysteme\""], import.Issues.Where(i => i.Code == ImportIssueCodes.NotReadByWindows).Select(i => i.Message.Split(" : ")[1].TrimEnd('.')));
        Assert.All(import.Issues.Where(i => i.Code == ImportIssueCodes.NotReadByWindows), i => Assert.Equal(IssueSeverity.Warning, i.Severity));
    }

    /// <summary>La commande qui active le compte Administrateur a changé : celle des fichiers écrits avant est encore reconnue.</summary>
    [Theory]
    [InlineData(UnattendGenerator.EnableAdministratorCommand)]
    [InlineData(UnattendGenerator.FormerEnableAdministratorCommand)]
    public void BuiltInAdministrator_IsRecognizedUnderBothCommands(string command)
    {
        var import = AnswerFileReader.Read($"""
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="specialize"><component name="Microsoft-Windows-Deployment" processorArchitecture="amd64"><RunSynchronous>
                <RunSynchronousCommand><Order>1</Order><Path>{System.Security.SecurityElement.Escape(command)}</Path></RunSynchronousCommand>
              </RunSynchronous></component></settings>
            </unattend>
            """);

        Assert.True(import.Options.EnableBuiltInAdministrator);
        Assert.Empty(import.Options.SpecializeCommands);
        Assert.Empty(import.Differences);
    }

    /// <summary>Des partitions gardées en XML font ajouter à NTLike la commande des attributs de récupération : elle n'est pas dans le fichier lu.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("""<settings pass="specialize"><component name="Microsoft-Windows-Deployment" processorArchitecture="amd64"><RunSynchronous><RunSynchronousCommand><Order>1</Order><Path>cmd.exe /c ver</Path></RunSynchronousCommand></RunSynchronous></component></settings>""")]
    public void RecoveryPartition_DoesNotBringACommand(string specialize)
    {
        var import = AnswerFileReader.Read($"""
            <unattend xmlns="urn:schemas-microsoft-com:unattend">
              <settings pass="windowsPE">
                <component name="Microsoft-Windows-Setup" processorArchitecture="amd64">
                  <DiskConfiguration>
                    <Disk>
                      <DiskID>0</DiskID>
                      <WillWipeDisk>true</WillWipeDisk>
                      <CreatePartitions>
                        <CreatePartition><Order>1</Order><Type>EFI</Type><Size>200</Size></CreatePartition>
                        <CreatePartition><Order>2</Order><Type>Primary</Type><Size>90000</Size></CreatePartition>
                        <CreatePartition><Order>3</Order><Type>Primary</Type><Extend>true</Extend></CreatePartition>
                      </CreatePartitions>
                      <ModifyPartitions>
                        <ModifyPartition><Order>1</Order><PartitionID>1</PartitionID><Format>FAT32</Format></ModifyPartition>
                        <ModifyPartition><Order>2</Order><PartitionID>2</PartitionID><Format>NTFS</Format></ModifyPartition>
                        <ModifyPartition><Order>3</Order><PartitionID>3</PartitionID><Format>NTFS</Format><TypeID>{UnattendDiskLayout.RecoveryGptTypeId.ToLowerInvariant()}</TypeID></ModifyPartition>
                      </ModifyPartitions>
                    </Disk>
                  </DiskConfiguration>
                  <ImageInstall><OSImage><InstallTo><DiskID>0</DiskID><PartitionID>2</PartitionID></InstallTo></OSImage></ImageInstall>
                </component>
              </settings>
              {specialize}
            </unattend>
            """);
        Assert.Empty(import.Differences);
        Assert.DoesNotContain("gpt attributes", AnswerFileRoundTripTests.Rewrite(import).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<a/>")]
    [InlineData("pas du xml")]
    [InlineData("<unattend xmlns=\"urn:autre\"/>")]
    [InlineData("<unattend xmlns=\"urn:schemas-microsoft-com:unattend\">")]
    public void OtherContent_IsRefused(string text)
    {
        Assert.Throws<ImportException>(() => AnswerFileReader.Read(text));
        Assert.False(AnswerFileReader.IsAnswerFile(text));
    }

    /// <summary>Un fichier aux éléments emboîtés sans fin est refusé, comme tout contenu illisible : il ne ferme pas le programme.</summary>
    [Fact]
    public void EndlessNesting_IsRefused()
    {
        static string Nested(int levels) => string.Concat(Enumerable.Repeat("<a>", levels)) + string.Concat(Enumerable.Repeat("</a>", levels));
        static string AnswerFile(int levels) => $"""<unattend xmlns="urn:schemas-microsoft-com:unattend"><settings pass="specialize"><component name="Microsoft-Windows-Fictif">{Nested(levels)}</component></settings></unattend>""";
        Assert.Contains("256", Assert.Throws<ImportException>(() => AnswerFileReader.Read(AnswerFile(20_000))).Message, StringComparison.Ordinal);
        Assert.Throws<ImportException>(() => PresetImporter.Read(Encoding.UTF8.GetBytes(AnswerFile(20_000)), "a.xml"));
        Assert.Throws<ImportException>(() => PresetImporter.Read(Encoding.UTF8.GetBytes($"""<Preset xmlns="urn:schemas-nliteos-com:pn.v1">{Nested(20_000)}</Preset>"""), "a.xml"));
        Assert.Null(UnattendFragments.Parse(new UnattendFragment { Name = "X", Xml = $"<component name=\"Microsoft-Windows-Fictif\">{Nested(20_000)}</component>" }, out var error, out _));
        Assert.Contains("256", error, StringComparison.Ordinal);
        Assert.Empty(AnswerFileReader.Read(AnswerFile(100)).Differences);
    }

    [Theory]
    [InlineData("utf-8", true)]
    [InlineData("utf-16", true)]
    [InlineData("iso-8859-1", false)]
    public void Encoding_IsTheOneOfTheFile(string name, bool withMark)
    {
        var encoding = Encoding.GetEncoding(name);
        var text = $"<?xml version=\"1.0\" encoding=\"{name}\"?><unattend xmlns=\"urn:schemas-microsoft-com:unattend\"><settings pass=\"specialize\"><component name=\"Microsoft-Windows-Shell-Setup\"><RegisteredOwner>Équipe été</RegisteredOwner></component></settings></unattend>";
        byte[] bytes = [.. withMark ? encoding.GetPreamble() : [], .. encoding.GetBytes(text)];
        Assert.Equal("Équipe été", AnswerFileReader.Read(bytes).Options.RegisteredOwner);
    }

    [Fact]
    public void HandChangedDiskRule_IsKeptAsWritten()
    {
        var (options, _) = AnswerFileSamples.Create(1);
        options.DiskLayout = DiskLayoutKind.UefiGpt;
        options.TargetDisk = new() { Choice = TargetDiskChoice.Smallest };
        options.Fragments = [];
        var text = UnattendTestData.Generate(UnattendScenario.MediaInstall, options).Text;
        Assert.Equal(TargetDiskChoice.Smallest, AnswerFileReader.Read(text).Options.TargetDisk.Choice);

        var changed = AnswerFileReader.Read(text.Replace("Debut de l'installation", "Mon installation", StringComparison.Ordinal));
        Assert.Equal(DiskLayoutKind.None, changed.Options.DiskLayout);
        Assert.Empty(changed.Differences);
        Assert.Contains(changed.Options.Fragments, f => f.Xml.Contains("Mon installation", StringComparison.Ordinal));
    }

    /// <summary>Le client WDS reçoit de NTLike une image nommée, et son compte seulement si le preset l'accepte : le reste est dit.</summary>
    [Fact]
    public void WdsClientFile_SaysWhatNtlikeWillWriteOtherwise()
    {
        static string Client(string services) => $"""
            <unattend xmlns="urn:schemas-microsoft-com:unattend"><settings pass="windowsPE"><component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
              <WindowsDeploymentServices>{services}</WindowsDeploymentServices>
            </component></settings></unattend>
            """;
        const string login = "<Login><WillShowUI>OnError</WillShowUI><Credentials><Username>svc-wds</Username><Domain>CORP</Domain><Password>TopSecret1</Password></Credentials></Login>";
        var import = PresetImporter.Read(Encoding.UTF8.GetBytes(Client(login)), "client.xml");
        var wds = import.Preset.Deployment.Wds;
        Assert.Equal(("NTLike", null, "svc-wds", "TopSecret1"), (wds.ImageGroup, wds.InstallImageName, wds.ClientUsername, wds.ClientPassword?.Data));
        Assert.DoesNotContain(PresetValidator.Validate(import.Preset), i => i.Code == "NTL-WDS-101");
        var warnings = import.Issues.Where(i => i.Code == ImportIssueCodes.NotEquivalent).Select(i => i.Detail).ToList();
        Assert.Contains(warnings, w => w!.Contains("Login/Credentials/Username : svc-wds -> absent", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w!.Contains("ImageSelection/InstallImage/ImageName : absent -> ", StringComparison.Ordinal));
        Assert.DoesNotContain(warnings, w => w!.Contains("TopSecret1", StringComparison.Ordinal));
        Assert.Empty(import.Preset.Unattend.Fragments);

        var complete = AnswerFileReader.Read(Client("<ImageSelection><WillShowUI>OnError</WillShowUI><InstallImage><ImageName>Poste</ImageName><ImageGroup>Parc</ImageGroup></InstallImage></ImageSelection>"));
        Assert.Equal(("Parc", "Poste"), (complete.Wds!.ImageGroup, complete.Wds.InstallImageName));
        Assert.Empty(complete.Differences);
    }

    [Fact]
    public void Comparer_SeesEveryChange()
    {
        // Chaque valeur du fichier, changée ou retirée, doit être vue ; sinon l'équivalence annoncée ne prouve rien.
        var source = AnswerFileRoundTripTests.Rewrite(AnswerFileReader.Read(Wsim)).Text;
        var count = XDocument.Parse(source).Descendants().Count(IsSetting);
        Assert.True(count > 60, $"{count} valeurs");
        for (var i = 0; i < count; i++)
        {
            var changed = XDocument.Parse(source);
            var element = changed.Descendants().Where(IsSetting).ElementAt(i);
            var name = string.Join('/', element.AncestorsAndSelf().Reverse().Select(e => e.Name.LocalName));

            // Les numéros d'une liste ne comptent que par leur ordre.
            if (element.Name.LocalName == "Order")
            {
                continue;
            }

            element.Value = element.Value switch { "true" => "false", "false" => "true", var v when int.TryParse(v, out var n) => (n + 7).ToString(System.Globalization.CultureInfo.InvariantCulture), "Never" => "Always", "OnError" => "Never", var v => v + "x" };
            if (element.Name.LocalName == "PlainText")
            {
                continue;
            }

            Assert.True(AnswerFileComparer.Compare(source, changed.ToString()).Count > 0, name + " changé");
        }
    }

    private static bool IsSetting(XElement element) => !element.HasElements && element.Value.Length > 0;
}
