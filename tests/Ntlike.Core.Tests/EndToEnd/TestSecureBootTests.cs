using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Catalog;
using Ntlike.Core.SecureBoot;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Presets;
using Ntlike.Core.Tests.TestSupport;
using Ntlike.Tests.Shared;

namespace Ntlike.Core.Tests.EndToEnd;

/// <summary>
/// <c>tests/EndToEnd/Test-SecureBoot.ps1</c> ne se lance que sur un vrai Windows. Sa syntaxe est contrôlée ici, et ce qu'il lit et décide sans NTLike
/// y est comparé avec ce que NTLike lit et décide : une règle changée d'un seul côté ferait échouer l'essai après une heure de machine.
/// </summary>
public sealed class TestSecureBootTests
{
    private static readonly string ScriptPath = PresetTestFiles.InRepo("tests", "EndToEnd", "Test-SecureBoot.ps1");

    /// <summary>Fonctions et variables du script, prises dans son texte : celles qu'on charge ne touchent ni Windows ni NTLike.</summary>
    private const string Load = """
        $ErrorActionPreference = 'Stop'
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($env:SCRIPT, [ref]$null, [ref]$null)
        function Get-ScriptFunction([string] $Name) {
            $found = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $Name }, $true))
            if ($found.Count -ne 1) { throw "$Name : $($found.Count) définition(s) dans le script." }
            $found[0].Extent.Text
        }
        function Get-ScriptVariable([string] $Name) {
            $found = @($ast.FindAll({ param($node) $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and $node.Left.Extent.Text -eq "`$$Name" }, $true))
            if ($found.Count -ne 1) { throw "`$$Name : $($found.Count) affectation(s) dans le script." }
            $found[0].Extent.Text
        }

        """;

    [Fact]
    public void Script_is_valid_in_powershell_51()
    {
        Assert.True(File.ReadAllBytes(ScriptPath) is [0xEF, 0xBB, 0xBF, ..], "Windows PowerShell 5.1 lit les accents d'un script seulement avec un BOM.");
        ScriptChecks.AssertPowerShell51(File.ReadAllText(ScriptPath));
    }

    /// <summary>
    /// L'état de Secure Boot est lu par Windows PowerShell 5.1, à qui <c>Invoke-Windows</c> passe tout le bloc sur sa ligne de commande, en UTF-16
    /// puis en base64 : Windows refuse une ligne de plus de 32 767 caractères, et l'essai ne le verrait que sur une vraie machine.
    /// </summary>
    [Fact]
    public void State_block_fits_the_command_line_of_windows()
    {
        var text = File.ReadAllText(ScriptPath);
        var start = text.IndexOf("$readState = {", StringComparison.Ordinal);
        Assert.True(start > 0, "$readState = { … } n'est plus dans le script.");
        var block = text[start..text.IndexOf("\n}", start, StringComparison.Ordinal)];

        Assert.InRange(Convert.ToBase64String(Encoding.Unicode.GetBytes(block)).Length, 4_000, 28_000);
    }

    /// <summary>
    /// « Certificats de 2023 en place » et « prête pour la révocation » : le script en décide d'après Windows seul, pour juger le code que rend
    /// <c>secureboot prepare</c>. Les deux règles doivent rester celles de NTLike, état par état.
    /// </summary>
    [PowerShellFact]
    public void Deployment_and_revocation_are_judged_as_the_product_judges_them()
    {
        var run = Run("""
            foreach ($name in 'Get-List', 'ConvertTo-Year', 'Get-ManagerYear', 'Test-Deployed', 'Test-RevocationReady', 'Test-Refusal') { . ([scriptblock]::Create((Get-ScriptFunction $name))) }
            . ([scriptblock]::Create((Get-ScriptVariable 'new')))
            . (Join-Path $env:FILES 'Prepare.ps1')
            $old = 'Microsoft Windows Production PCA 2011'
            $first = 'Microsoft Corporation KEK CA 2011'
            $second = 'Microsoft Corporation KEK 2K CA 2023'
            $ids = @{ $old = 'E8E95F0733A55E8B'; $new = '076F1FEA90AC2915'; $first = 'A1117F516A32CEFC'; $second = '3CD3F0309EDAE228' }
            # Nom ; db ; KEK ; UEFICA2023Status ; AvailableUpdates ; année de l'autorité du gestionnaire de démarrage ; événements, du plus récent au plus ancien.
            $rows = @(
                , @('neuf', @($old), @($first), 'NotStarted', 0, '2011', @())
                , @('demande', @($old, $new), @($first), 'InProgress', 0x4104, '2011', @(1795))
                , @('fini', @($old, $new), @($first, $second), 'Updated', 0x4000, '2023', @(1808))
                , @('refus-apres-la-reussite', @($old, $new), @($first, $second), 'Updated', 0x4000, '2023', @(1795, 1808))
                , @('reussite-apres-le-refus', @($old, $new), @($first, $second), 'Updated', 0x4000, '2023', @(1808, 1795))
                , @('micrologiciel-connu-pour-refuser', @($old, $new), @($first, $second), 'Updated', 0x4000, '2023', @(1802))
                , @('fini-mais-gestionnaire-de-2011', @($old, $new), @($first, $second), 'Updated', 0x4000, '2011', @(1808))
                , @('fini-sans-2023-dans-db', @($old), @($first, $second), 'Updated', 0x4000, '2023', @(1808))
                , @('sans-etat-fini', @($old, $new), @($first, $second), '', 0x4000, '2023', @())
                , @('sans-etat-sans-kek', @($old, $new), @($first), '', 0, '2023', @())
                , @('sans-etat-en-attente', @($old, $new), @($first, $second), '', 0x4100, '2023', @())
                , @('sans-etat-gestionnaire-de-2011', @($old, $new), @($first, $second), '', 0, '2011', @())
                , @('gestionnaire-illisible', @($old, $new), @($first, $second), 'Updated', 0x4000, '', @(1808))
            )
            foreach ($row in $rows) {
                $events = @($row[6])
                # Ce que le script lit de Windows.
                $windows = & {
                    Set-StrictMode -Version Latest
                    $issuer = $(if ($row[5] -eq '2023') { $new } elseif ($row[5]) { $old } else { '' })
                    $state = [pscustomobject]@{ Db = $row[1] -join '|'; Kek = $row[2] -join '|'; Status = $row[3]; Pending = $row[4]; Issuer = $issuer; Blocked = (Test-Refusal $events) }
                    [pscustomobject]@{ Deployed = (Test-Deployed $state); Ready = (Test-RevocationReady $state) }
                }
                # Ce que NTLike lit du même ordinateur : le dernier événement de chaque numéro, avec sa date.
                $seen = @{}
                $dated = @(for ($i = 0; $i -lt $events.Count; $i++) {
                        if (-not $seen.ContainsKey($events[$i])) { $seen[$events[$i]] = $true; [pscustomobject]@{ id = $events[$i]; date = ([datetime]'2026-12-01').AddMinutes(-$i).ToString('s') } }
                    })
                $product = [pscustomobject]@{
                    trusted = @($row[1] | ForEach-Object { [pscustomobject]@{ id = $ids[$_] } }); keyExchange = @($row[2] | ForEach-Object { [pscustomobject]@{ id = $ids[$_] } }); revoked = @()
                    bootManager = $(if ($row[5] -eq '2023') { 'Windows UEFI CA 2023' } elseif ($row[5]) { 'Windows Production PCA 2011' } else { '' })
                    status = $row[3]; pending = $row[4]; events = $dated; svn = @{}
                }
                $ready = $true
                try { Assert-NtlikeSbReady -State $product -Action 'Revoke' } catch { $ready = $false }
                '{0};{1};{2};{3};{4}' -f $row[0], $windows.Deployed, [bool](Test-NtlikeSbDone -State $product -Action 'Deploy'), $windows.Ready, $ready
            }
            """, new() { ["Prepare.ps1"] = Encoding.UTF8.GetBytes(EmbeddedTemplates.ReadText("SecureBoot/Prepare.ps1")) });

        var rows = run.Select(line => line.Split(';')).ToDictionary(p => p[0], p => (Script: (Deployed: p[1], Ready: p[3]), Product: (Deployed: p[2], Ready: p[4])));

        Assert.Equal(13, rows.Count);
        Assert.All(rows, row => Assert.Equal(row.Value.Product.Deployed, row.Value.Script.Deployed));
        // Sans l'année du gestionnaire de démarrage, le script ne juge pas un refus de NTLike : il ne dit ni oui ni non.
        Assert.Equal(string.Empty, rows["gestionnaire-illisible"].Script.Ready);
        Assert.All(rows.Where(r => r.Key != "gestionnaire-illisible"), row => Assert.Equal(row.Value.Product.Ready, row.Value.Script.Ready));
        Assert.Equal(["fini", "fini-mais-gestionnaire-de-2011", "gestionnaire-illisible", "micrologiciel-connu-pour-refuser", "refus-apres-la-reussite", "reussite-apres-le-refus", "sans-etat-fini"],
            rows.Where(r => r.Value.Script.Deployed == "True").Select(r => r.Key).Order(StringComparer.Ordinal));
        Assert.Equal(["fini", "reussite-apres-le-refus", "sans-etat-fini"], rows.Where(r => r.Value.Script.Ready == "True").Select(r => r.Key).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// Le code de <c>secureboot prepare deploy</c> doit dire ce que Windows a fait. Un micrologiciel qui refuse la KEK finit par 4, et ce code n'est
    /// juste que si Windows a écrit pourquoi : ailleurs, il cacherait un défaut de NTLike.
    /// </summary>
    [PowerShellFact]
    public void The_code_of_the_deployment_is_judged_by_what_Windows_wrote()
    {
        var run = Run("""
            foreach ($name in 'Get-List', 'Get-Obstacle', 'Test-DeployCode') { . ([scriptblock]::Create((Get-ScriptFunction $name))) }
            Set-StrictMode -Version Latest
            $rows = @(
                , @('fini', $true, '1808 08:00')
                , @('en-cours', $false, '1800 08:01|1043 08:00')
                , @('refus', $false, '1799 08:06|1803 08:05')
            )
            foreach ($row in $rows) {
                $name, $done, $events = $row
                $obstacle = Get-Obstacle ([pscustomobject]@{ Events = $events; Error = ''; Old = $false; Build = '26200.7462'; Task = 'Ready' })
                '{0};{1}' -f $name, (@(0, 11, 4, 10, 1 | Where-Object { Test-DeployCode $_ $done $obstacle }) -join ',')
            }
            """, new());

        Assert.Equal(["fini;0", "en-cours;11", "refus;11,4"], run);
    }

    /// <summary>
    /// Le script lit db, KEK et dbx sans NTLike : les noms des certificats de Microsoft en clair dans la variable, et le SVN minimal par ses octets.
    /// Sur les certificats du catalogue et sur un dbx écrit comme Windows l'écrit, il doit trouver ce que <c>secureboot host</c> trouve.
    /// </summary>
    [PowerShellFact]
    public void Firmware_variables_are_read_as_the_product_reads_them()
    {
        var bootManager = new Guid("9d132b61-59d5-4388-ab1c-185c3cb2eb92");
        var certificates = BootAuthorities.Certificates;
        byte[] Hash(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var forbidden = (byte[])[
            .. TestSignatureList.Hashes(Hash("a"), TestSignatureList.SecurityVersion(bootManager, 2, 0), Hash("b"), TestSignatureList.SecurityVersion(Guid.Parse("e8f82e9d-e127-4158-a488-4c18abe2f284"), 9, 1),
                TestSignatureList.SecurityVersion(bootManager, 7, 3)),
            .. TestSignatureList.Certificates(certificates[BootAuthority.WindowsPca2011])];
        var files = new Dictionary<string, byte[]>
        {
            ["State.ps1"] = Encoding.UTF8.GetBytes(ComputerSecureBoot.Script),
            ["db.bin"] = TestSignatureList.Certificates(certificates[BootAuthority.WindowsPca2011], certificates[BootAuthority.MicrosoftUefiCa2011], certificates[BootAuthority.WindowsUefiCa2023],
                certificates[BootAuthority.MicrosoftUefiCa2023], certificates[BootAuthority.MicrosoftOptionRomCa2023]),
            ["KEK.bin"] = TestSignatureList.Certificates(certificates[BootAuthority.MicrosoftKek2011], certificates[BootAuthority.MicrosoftKek2023]),
            ["dbx.bin"] = forbidden,
            ["PK.bin"] = TestSignatureList.Hashes(Hash("c")),
        };

        var run = Run("""
            foreach ($name in 'Get-Svn', 'Get-Name') { . ([scriptblock]::Create((Get-ScriptFunction $name))) }
            . ([scriptblock]::Create((Get-ScriptVariable 'authorities')))
            . (Join-Path $env:FILES 'State.ps1')
            function Get-SecureBootUEFI { [CmdletBinding()] param([string] $Name) [pscustomobject]@{ Bytes = [IO.File]::ReadAllBytes((Join-Path $env:FILES "$Name.bin")) } }
            foreach ($variable in 'db', 'KEK', 'dbx', 'PK') {
                $bytes = (Get-SecureBootUEFI -Name $variable).Bytes
                $product = Read-NtlikeSbDatabase -Bytes $bytes
                $seen = @($product.certificates | ForEach-Object { $_.name })
                '{0};{1};{2};{3};{4}' -f $variable, (& { Set-StrictMode -Version Latest; Get-Name $variable }), (@($authorities | Where-Object { $seen -contains $_ }) -join '|'),
                    (& { Set-StrictMode -Version Latest; Get-Svn $bytes }), "$($product.svn['bootmgr'])"
            }
            """, files);

        var rows = run.Select(line => line.Split(';')).ToDictionary(p => p[0], p => (Script: (Names: p[1], Svn: p[3]), Product: (Names: p[2], Svn: p[4])));

        Assert.All(rows, row => Assert.Equal(row.Value.Product, row.Value.Script));
        Assert.Equal("Microsoft Windows Production PCA 2011|Windows UEFI CA 2023|Microsoft Corporation UEFI CA 2011|Microsoft UEFI CA 2023|Microsoft Option ROM UEFI CA 2023", rows["db"].Script.Names);
        Assert.Equal("Microsoft Corporation KEK CA 2011|Microsoft Corporation KEK 2K CA 2023", rows["KEK"].Script.Names);
        Assert.Equal(("Microsoft Windows Production PCA 2011", "7.3"), rows["dbx"].Script);
        Assert.Equal((string.Empty, string.Empty), rows["PK"].Script);
        // Le lecteur de NTLike en C#, celui de « secureboot check », lit le même minimum dans les mêmes octets.
        Assert.Equal("7.3", SignatureDatabase.Read(forbidden).SecurityVersions.Where(v => v.Kind == BootManagerKind.BootManager).Max(v => v.Version).ToString());
    }

    /// <summary>
    /// <c>bootmgr.efi</c> est à la racine de chaque support de Windows, mais aucun micrologiciel ne l'ouvre : NTLike ne le cite pas, et l'essai ne
    /// doit pas l'attendre.
    /// </summary>
    [PowerShellFact]
    public void A_program_that_no_firmware_opens_is_told_from_the_others()
    {
        ushort[] subsystems = [1, 3, 10, 11, 12, 13, 16];
        var files = subsystems.ToDictionary(s => $"{s}.efi", s => new TestBootFile { Subsystem = s }.ToArray());

        var run = Run("""
            . ([scriptblock]::Create((Get-ScriptFunction 'Get-Subsystem')))
            Get-ChildItem -LiteralPath $env:FILES -Filter '*.efi' | ForEach-Object { '{0};{1}' -f $_.BaseName, (Get-Subsystem $_.FullName) }
            """, files);

        Assert.Equal(subsystems.Select(s => $"{s};{s}").Order(StringComparer.Ordinal), run.Order(StringComparer.Ordinal));
        Assert.All(subsystems, s => Assert.Equal(s is >= 10 and <= 13, new BootFileReader().Read(files[$"{s}.efi"], "bootmgr.efi")!.IsEfi));
    }

    /// <summary>
    /// Les fichiers communs sont chargés dans la portée du script, et PowerShell ignore la casse : une variable du script qui prend le nom d'une des
    /// leurs (<c>$script:Checks</c>, <c>$script:Clock</c>) la remplace, et le compte des échecs ou l'heure des parties sont perdus sans un mot.
    /// </summary>
    [PowerShellFact]
    public void No_variable_takes_the_name_of_one_of_the_shared_files()
    {
        var run = Run("""
            function Test-InFunction($node) {
                for ($parent = $node.Parent; $parent; $parent = $parent.Parent) { if ($parent -is [System.Management.Automation.Language.FunctionDefinitionAst]) { return $true } }
                $false
            }
            # Tout ce qui reçoit une valeur : affectations, variables de boucle, paramètres.
            function Get-Target($tree) {
                $found = $tree.FindAll({ param($n) $n -is [System.Management.Automation.Language.AssignmentStatementAst] -or $n -is [System.Management.Automation.Language.ForEachStatementAst] -or
                        $n -is [System.Management.Automation.Language.ParameterAst] }, $true)
                foreach ($node in $found) {
                    $left = switch ($node.GetType().Name) { 'AssignmentStatementAst' { $node.Left } 'ForEachStatementAst' { $node.Variable } default { $node.Name } }
                    while ($left -is [System.Management.Automation.Language.AttributedExpressionAst]) { $left = $left.Child }
                    if ($left -is [System.Management.Automation.Language.VariableExpressionAst]) {
                        [pscustomobject]@{ Name = ($left.VariablePath.UserPath -replace '^\w+:', ''); Line = $left.Extent.StartLineNumber; InFunction = (Test-InFunction $node) }
                    }
                }
            }
            # Les fichiers que le script charge, et leurs variables de la portée du script : écrites avec « script: », ou affectées hors de toute fonction.
            $files = @([regex]::Matches($ast.Extent.Text, '(?m)^\. \(Join-Path \$PSScriptRoot ''([^'']+)''\)') | ForEach-Object { $_.Groups[1].Value })
            $shared = @{}
            foreach ($file in $files) {
                $tree = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path (Split-Path -Parent $env:SCRIPT) $file), [ref]$null, [ref]$null)
                foreach ($node in $tree.FindAll({ param($n) $n -is [System.Management.Automation.Language.VariableExpressionAst] -and $n.VariablePath.IsScript }, $true)) {
                    $shared[($node.VariablePath.UserPath -replace '^\w+:', '')] = $file
                }
                foreach ($target in Get-Target $tree) { if (-not $target.InFunction) { $shared[$target.Name] = $file } }
            }
            'files;{0}' -f ($files -join ',')
            'shared;{0}' -f (($shared.Keys | Sort-Object) -join ',')
            # Les préférences de PowerShell se règlent exprès dans une fonction.
            foreach ($target in Get-Target $ast) {
                if (-not $shared.ContainsKey($target.Name) -or $target.Name -match 'Preference$|^OutputEncoding$') { continue }
                'taken;${0} ligne {1}, de {2}' -f $target.Name, $target.Line, $shared[$target.Name]
            }
            """, new());

        var rows = run.Select(line => line.Split(';', 2)).ToLookup(p => p[0], p => p[1]);

        Assert.Equal("Common.ps1,Image.ps1", rows["files"].Single());
        var shared = rows["shared"].Single().Split(',');
        Assert.Contains("Checks", shared, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Clock", shared, StringComparer.OrdinalIgnoreCase);
        Assert.Empty(rows["taken"]);
    }

    /// <summary>Lance un fragment après les fonctions de lecture du script ; <paramref name="files"/> sont posés dans le dossier <c>$env:FILES</c>.</summary>
    private static string[] Run(string script, Dictionary<string, byte[]> files)
    {
        var folder = Directory.CreateTempSubdirectory("ntlike-secureboot-");
        try
        {
            foreach (var (name, content) in files)
            {
                File.WriteAllBytes(Path.Combine(folder.FullName, name), content);
            }

            var run = PwshRunner.RunSeven(Load + script, new Dictionary<string, string> { ["SCRIPT"] = ScriptPath, ["FILES"] = folder.FullName });

            Assert.True(run.Succeeded, run.Output);
            return run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
