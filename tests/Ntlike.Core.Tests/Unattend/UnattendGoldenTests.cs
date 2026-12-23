using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Tests.Unattend;

/// <summary>
/// Fichiers de réponses de référence, comparés octet pour octet : toute modification de l'ordre, des valeurs ou de la mise
/// en forme est volontaire et doit être relue (exemples : docs/dev/research/unattend.md, annexe A ; wds.md).
/// </summary>
public sealed class UnattendGoldenTests
{
    [Fact]
    public void MediaInstall_matches_the_reference_file()
    {
        var document = UnattendTestData.Generate(
            UnattendScenario.MediaInstall,
            UnattendTestData.ReferenceOptions(),
            UnattendTestData.ReferenceDomain());

        Assert.Equal(Crlf(MediaGolden), document.Text);
        Assert.True(document.ContainsSecrets);
        Assert.Equal(["windowsPE", "specialize", "oobeSystem"], document.Passes);
        Assert.False(document.HasErrors);
    }

    [Fact]
    public void WdsClient_matches_the_reference_file()
    {
        var document = UnattendTestData.Generate(
            UnattendScenario.WdsClient,
            UnattendTestData.ReferenceOptions(),
            UnattendTestData.ReferenceDomain(),
            wds: new WdsClientSettings { Username = "svc-wds", Domain = "CORP", Password = "w", ImageName = "Windows 10 Pro", FileName = "install.wim" });

        Assert.Equal(Crlf(WdsGolden), document.Text);
        Assert.True(document.ContainsSecrets);
        Assert.Equal(["windowsPE"], document.Passes);
    }

    [Fact]
    public void Generation_is_deterministic()
    {
        var first = UnattendTestData.Generate(UnattendScenario.MediaInstall, UnattendTestData.ReferenceOptions(), UnattendTestData.ReferenceDomain());
        var second = UnattendTestData.Generate(UnattendScenario.MediaInstall, UnattendTestData.ReferenceOptions(), UnattendTestData.ReferenceDomain());

        Assert.Equal(first.GetBytes(), second.GetBytes());
        Assert.Equal(first.Issues, second.Issues);
    }

    private static string Crlf(string golden) => golden.ReplaceLineEndings("\r\n") + "\r\n";

    private const string MediaGolden = """
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
        	<settings pass="windowsPE">
        		<component name="Microsoft-Windows-International-Core-WinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<SetupUILanguage>
        				<UILanguage>fr-FR</UILanguage>
        			</SetupUILanguage>
        			<InputLocale>040c:0000040c</InputLocale>
        			<SystemLocale>fr-FR</SystemLocale>
        			<UILanguage>fr-FR</UILanguage>
        			<UserLocale>fr-FR</UserLocale>
        		</component>
        		<component name="Microsoft-Windows-PnpCustomizationsWinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<DriverPaths>
        				<PathAndCredentials wcm:action="add" wcm:keyValue="1">
        					<Path>D:\Drivers</Path>
        				</PathAndCredentials>
        			</DriverPaths>
        		</component>
        		<component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<RunSynchronous>
        				<RunSynchronousCommand wcm:action="add">
        					<Order>1</Order>
        					<Path>reg.exe add "HKLM\SYSTEM\Setup\LabConfig" /v BypassTPMCheck /t REG_DWORD /d 1 /f</Path>
        					<Description>Contournement de la v&#xE9;rification du TPM (LabConfig)</Description>
        				</RunSynchronousCommand>
        				<RunSynchronousCommand wcm:action="add">
        					<Order>2</Order>
        					<Path>reg.exe add "HKLM\SYSTEM\Setup\LabConfig" /v BypassSecureBootCheck /t REG_DWORD /d 1 /f</Path>
        					<Description>Contournement de la v&#xE9;rification du d&#xE9;marrage s&#xE9;curis&#xE9; (LabConfig)</Description>
        				</RunSynchronousCommand>
        				<RunSynchronousCommand wcm:action="add">
        					<Order>3</Order>
        					<Path>reg.exe add "HKLM\SYSTEM\Setup\LabConfig" /v BypassRAMCheck /t REG_DWORD /d 1 /f</Path>
        					<Description>Contournement de la v&#xE9;rification de la m&#xE9;moire vive (LabConfig)</Description>
        				</RunSynchronousCommand>
        				<RunSynchronousCommand wcm:action="add">
        					<Order>4</Order>
        					<Path>reg.exe add "HKLM\SYSTEM\Setup\LabConfig" /v BypassStorageCheck /t REG_DWORD /d 1 /f</Path>
        					<Description>Contournement de la v&#xE9;rification du stockage (LabConfig)</Description>
        				</RunSynchronousCommand>
        				<RunSynchronousCommand wcm:action="add">
        					<Order>5</Order>
        					<Path>reg.exe add "HKLM\SYSTEM\Setup\LabConfig" /v BypassCPUCheck /t REG_DWORD /d 1 /f</Path>
        					<Description>Contournement de la v&#xE9;rification du processeur (LabConfig)</Description>
        				</RunSynchronousCommand>
        			</RunSynchronous>
        			<DiskConfiguration>
        				<WillShowUI>OnError</WillShowUI>
        				<Disk wcm:action="add">
        					<DiskID>0</DiskID>
        					<WillWipeDisk>true</WillWipeDisk>
        					<CreatePartitions>
        						<CreatePartition wcm:action="add">
        							<Order>1</Order>
        							<Type>Primary</Type>
        							<Size>1024</Size>
        						</CreatePartition>
        						<CreatePartition wcm:action="add">
        							<Order>2</Order>
        							<Type>EFI</Type>
        							<Size>300</Size>
        						</CreatePartition>
        						<CreatePartition wcm:action="add">
        							<Order>3</Order>
        							<Type>MSR</Type>
        							<Size>16</Size>
        						</CreatePartition>
        						<CreatePartition wcm:action="add">
        							<Order>4</Order>
        							<Type>Primary</Type>
        							<Extend>true</Extend>
        						</CreatePartition>
        					</CreatePartitions>
        					<ModifyPartitions>
        						<ModifyPartition wcm:action="add">
        							<Order>1</Order>
        							<PartitionID>1</PartitionID>
        							<Format>NTFS</Format>
        							<Label>Recovery</Label>
        							<TypeID>DE94BBA4-06D1-4D40-A16A-BFD50179D6AC</TypeID>
        						</ModifyPartition>
        						<ModifyPartition wcm:action="add">
        							<Order>2</Order>
        							<PartitionID>2</PartitionID>
        							<Format>FAT32</Format>
        							<Label>System</Label>
        						</ModifyPartition>
        						<ModifyPartition wcm:action="add">
        							<Order>3</Order>
        							<PartitionID>4</PartitionID>
        							<Format>NTFS</Format>
        							<Label>Windows</Label>
        							<Letter>C</Letter>
        						</ModifyPartition>
        					</ModifyPartitions>
        				</Disk>
        			</DiskConfiguration>
        			<ImageInstall>
        				<OSImage>
        					<InstallFrom>
        						<MetaData wcm:action="add">
        							<Key>/IMAGE/INDEX</Key>
        							<Value>6</Value>
        						</MetaData>
        					</InstallFrom>
        					<InstallTo>
        						<DiskID>0</DiskID>
        						<PartitionID>4</PartitionID>
        					</InstallTo>
        					<WillShowUI>OnError</WillShowUI>
        				</OSImage>
        			</ImageInstall>
        			<UserData>
        				<AcceptEula>true</AcceptEula>
        				<FullName>IT</FullName>
        				<Organization>Contoso &#xC9;quipe</Organization>
        				<ProductKey>
        					<Key />
        				</ProductKey>
        			</UserData>
        		</component>
        	</settings>
        	<settings pass="specialize">
        		<component name="Microsoft-Windows-Deployment" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<RunSynchronous>
        				<RunSynchronousCommand wcm:action="add">
        					<Order>1</Order>
        					<Path>powershell.exe -NoProfile -NonInteractive -Command "Get-Partition|?{$_.GptType -eq '{de94bba4-06d1-4d40-a16a-bfd50179d6ac}'}|%{('select disk '+$_.DiskNumber),('select partition '+$_.PartitionNumber),'gpt attributes=0x8000000000000001'|diskpart.exe}"</Path>
        					<Description>Attributs GPT de la partition de r&#xE9;cup&#xE9;ration</Description>
        				</RunSynchronousCommand>
        			</RunSynchronous>
        		</component>
        		<component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<ComputerName>PC-0001</ComputerName>
        			<RegisteredOrganization>Contoso &#xC9;quipe</RegisteredOrganization>
        			<RegisteredOwner>IT</RegisteredOwner>
        			<TimeZone>Romance Standard Time</TimeZone>
        		</component>
        		<component name="Microsoft-Windows-SQMApi" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<CEIPEnabled>0</CEIPEnabled>
        		</component>
        		<component name="Microsoft-Windows-TerminalServices-LocalSessionManager" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<fDenyTSConnections>false</fDenyTSConnections>
        		</component>
        		<component name="Microsoft-Windows-TerminalServices-RDP-WinStationExtensions" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<UserAuthentication>1</UserAuthentication>
        		</component>
        		<component name="Microsoft-Windows-UnattendedJoin" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<Identification>
        				<Credentials>
        					<Domain>corp.contoso.local</Domain>
        					<Password>J0in!</Password>
        					<Username>svc-join</Username>
        				</Credentials>
        				<JoinDomain>corp.contoso.local</JoinDomain>
        				<MachineObjectOU>OU=Postes,DC=corp,DC=contoso,DC=local</MachineObjectOU>
        			</Identification>
        		</component>
        		<component name="Networking-MPSSVC-Svc" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<FirewallGroups>
        				<FirewallGroup wcm:action="add" wcm:keyValue="RemoteDesktop">
        					<Active>true</Active>
        					<Group>@FirewallAPI.dll,-28752</Group>
        					<Profile>all</Profile>
        				</FirewallGroup>
        			</FirewallGroups>
        		</component>
        	</settings>
        	<settings pass="oobeSystem">
        		<component name="Microsoft-Windows-International-Core" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<InputLocale>040c:0000040c</InputLocale>
        			<SystemLocale>fr-FR</SystemLocale>
        			<UILanguage>fr-FR</UILanguage>
        			<UserLocale>fr-FR</UserLocale>
        		</component>
        		<component name="Microsoft-Windows-Shell-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<UserAccounts>
        				<DomainAccounts>
        					<DomainAccountList wcm:action="add">
        						<DomainAccount wcm:action="add">
        							<Name>Support</Name>
        							<Group>Administrators</Group>
        						</DomainAccount>
        						<Domain>CORP</Domain>
        					</DomainAccountList>
        				</DomainAccounts>
        				<LocalAccounts>
        					<LocalAccount wcm:action="add">
        						<Name>itadmin</Name>
        						<DisplayName>IT Admin</DisplayName>
        						<Group>Administrators</Group>
        						<Password>
        							<Value>UABAAHMAcwBQAGEAcwBzAHcAbwByAGQA</Value>
        							<PlainText>false</PlainText>
        						</Password>
        					</LocalAccount>
        				</LocalAccounts>
        			</UserAccounts>
        			<AutoLogon>
        				<Username>itadmin</Username>
        				<Enabled>true</Enabled>
        				<LogonCount>1</LogonCount>
        				<Password>
        					<Value>UABAAHMAcwBQAGEAcwBzAHcAbwByAGQA</Value>
        					<PlainText>false</PlainText>
        				</Password>
        			</AutoLogon>
        			<OOBE>
        				<HideEULAPage>true</HideEULAPage>
        				<HideLocalAccountScreen>true</HideLocalAccountScreen>
        				<HideOEMRegistrationScreen>true</HideOEMRegistrationScreen>
        				<HideOnlineAccountScreens>true</HideOnlineAccountScreens>
        				<HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE>
        				<ProtectYourPC>3</ProtectYourPC>
        			</OOBE>
        			<FirstLogonCommands>
        				<SynchronousCommand wcm:action="add">
        					<Order>1</Order>
        					<CommandLine>cmd.exe /d /s /c "reg query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon" /v NTLikeAutoLogonCount &amp; if errorlevel 1 reg add "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon" /v AutoLogonCount /t REG_DWORD /d 0 /f"</CommandLine>
        					<Description>Fin de la connexion automatique apr&#xE8;s la premi&#xE8;re ouverture de session</Description>
        				</SynchronousCommand>
        				<SynchronousCommand wcm:action="add">
        					<Order>2</Order>
        					<CommandLine>cmd.exe /c echo hello</CommandLine>
        					<Description>Test</Description>
        				</SynchronousCommand>
        			</FirstLogonCommands>
        			<TimeZone>Romance Standard Time</TimeZone>
        		</component>
        	</settings>
        </unattend>
        """;

    private const string WdsGolden = """
        <?xml version="1.0" encoding="utf-8"?>
        <unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
        	<settings pass="windowsPE">
        		<component name="Microsoft-Windows-International-Core-WinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<SetupUILanguage>
        				<UILanguage>fr-FR</UILanguage>
        			</SetupUILanguage>
        			<InputLocale>040c:0000040c</InputLocale>
        			<SystemLocale>fr-FR</SystemLocale>
        			<UILanguage>fr-FR</UILanguage>
        			<UserLocale>fr-FR</UserLocale>
        		</component>
        		<component name="Microsoft-Windows-PnpCustomizationsWinPE" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<DriverPaths>
        				<PathAndCredentials wcm:action="add" wcm:keyValue="1">
        					<Path>D:\Drivers</Path>
        				</PathAndCredentials>
        			</DriverPaths>
        		</component>
        		<component name="Microsoft-Windows-Setup" processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS">
        			<DiskConfiguration>
        				<WillShowUI>OnError</WillShowUI>
        				<Disk wcm:action="add">
        					<DiskID>0</DiskID>
        					<WillWipeDisk>true</WillWipeDisk>
        					<CreatePartitions>
        						<CreatePartition wcm:action="add">
        							<Order>1</Order>
        							<Type>Primary</Type>
        							<Size>1024</Size>
        						</CreatePartition>
        						<CreatePartition wcm:action="add">
        							<Order>2</Order>
        							<Type>EFI</Type>
        							<Size>300</Size>
        						</CreatePartition>
        						<CreatePartition wcm:action="add">
        							<Order>3</Order>
        							<Type>MSR</Type>
        							<Size>16</Size>
        						</CreatePartition>
        						<CreatePartition wcm:action="add">
        							<Order>4</Order>
        							<Type>Primary</Type>
        							<Extend>true</Extend>
        						</CreatePartition>
        					</CreatePartitions>
        					<ModifyPartitions>
        						<ModifyPartition wcm:action="add">
        							<Order>1</Order>
        							<PartitionID>1</PartitionID>
        							<Format>NTFS</Format>
        							<Label>Recovery</Label>
        							<TypeID>DE94BBA4-06D1-4D40-A16A-BFD50179D6AC</TypeID>
        						</ModifyPartition>
        						<ModifyPartition wcm:action="add">
        							<Order>2</Order>
        							<PartitionID>2</PartitionID>
        							<Format>FAT32</Format>
        							<Label>System</Label>
        						</ModifyPartition>
        						<ModifyPartition wcm:action="add">
        							<Order>3</Order>
        							<PartitionID>4</PartitionID>
        							<Format>NTFS</Format>
        							<Label>Windows</Label>
        							<Letter>C</Letter>
        						</ModifyPartition>
        					</ModifyPartitions>
        				</Disk>
        			</DiskConfiguration>
        			<WindowsDeploymentServices>
        				<Login>
        					<WillShowUI>OnError</WillShowUI>
        					<Credentials>
        						<Username>svc-wds</Username>
        						<Domain>CORP</Domain>
        						<Password>w</Password>
        					</Credentials>
        				</Login>
        				<ImageSelection>
        					<WillShowUI>OnError</WillShowUI>
        					<InstallImage>
        						<ImageName>Windows 10 Pro</ImageName>
        						<ImageGroup>NTLike</ImageGroup>
        						<Filename>install.wim</Filename>
        					</InstallImage>
        					<InstallTo>
        						<DiskID>0</DiskID>
        						<PartitionID>4</PartitionID>
        					</InstallTo>
        				</ImageSelection>
        			</WindowsDeploymentServices>
        			<UserData>
        				<AcceptEula>true</AcceptEula>
        				<FullName>IT</FullName>
        				<Organization>Contoso &#xC9;quipe</Organization>
        			</UserData>
        		</component>
        	</settings>
        </unattend>
        """;
}
