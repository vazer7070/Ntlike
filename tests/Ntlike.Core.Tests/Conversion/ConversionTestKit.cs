using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Ntlike.Core.Conversion;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Tests.Conversion;

/// <summary>Test avec le remplaçant de DISM : hors Windows, avec <c>pwsh</c> et wimtools (jamais livré avec le produit).</summary>
public sealed class WimToolsFactAttribute : FactAttribute
{
    public WimToolsFactAttribute() => Skip = Reason;

    /// <summary>Ce qui manque ici, ou null.</summary>
    internal static string? Reason { get; } = OperatingSystem.IsWindows() || !PwshRunner.IsAvailable || !Has("wimlib-imagex") ? "Demande pwsh et wimtools, hors Windows." : null;

    private static bool Has(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Any(d => File.Exists(Path.Combine(d, name)));
}

/// <inheritdoc cref="WimToolsFactAttribute"/>
public sealed class WimToolsTheoryAttribute : TheoryAttribute
{
    public WimToolsTheoryAttribute() => Skip = WimToolsFactAttribute.Reason;
}

/// <summary>Images d'essai et exécution d'un plan de conversion.</summary>
internal static partial class ConversionTestKit
{
    public static string Data(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "TestData", "Conversion", .. parts]);

    /// <summary>Source fictive, pour les plans.</summary>
    public static ConversionSource Source(string path, InstallImageFormat format = InstallImageFormat.Wim, ConversionSourceKind kind = ConversionSourceKind.Image, params ConversionImage[] images) => new()
    {
        Path = path,
        Kind = kind,
        Format = kind == ConversionSourceKind.VirtualDisk ? null : format,
        MediaImage = kind is ConversionSourceKind.Iso or ConversionSourceKind.MediaFolder ? "install" + ConversionNames.ExtensionOf(format) : null,
        Parts = kind is ConversionSourceKind.Iso or ConversionSourceKind.MediaFolder ? ["install" + ConversionNames.ExtensionOf(format)] : [path],
        Images = images.Length > 0 ? images : [Image(1, "Windows 11 Famille", "Core"), Image(2, "Windows 11 Professionnel", "Professional")],
        ImageBytes = 5L << 30,
        OtherBytes = 1L << 30,
        Setup = kind is ConversionSourceKind.Iso or ConversionSourceKind.MediaFolder ? new SetupVersion(ImageArchitecture.Amd64, 26100, 1742) : null,
    };

    public static ConversionImage Image(int index, string name, string edition = "Professional", int build = 26100, string language = "fr-FR", ImageArchitecture architecture = ImageArchitecture.Amd64, string type = "Client") =>
        new(new WimImageInfo
        {
            Index = index,
            Name = name,
            Description = name,
            Architecture = architecture,
            Build = build,
            EditionId = edition,
            InstallationType = type,
            DefaultLanguage = language,
            Languages = [language],
            SizeBytes = 16L << 30,
            HasDetails = true,
        }) { Flags = edition };

    /// <summary>
    /// Remplaçant de dism.exe, fait avec wimtools : comme le vrai, ajoute à la suite, retire le nom affiché d'une édition exportée sous un autre
    /// nom (<c>/DestinationName</c>) et refuse de découper une image qui tient dans une partie (87) ; <c>NTL_PART_MB</c> découpe une petite image, comme
    /// une grande. Plus strict que lui (10.0.15063 et 10.0.26100) : refuse un nom déjà présent (183), une compression « recovery » hors d'un
    /// .esd et le découpage d'un ESD (87), et ne marque l'édition de démarrage que sur demande (<c>/Bootable</c>).
    /// </summary>
    private const string Dism = """
        #!/bin/bash
        log=""; op=""; declare -A o
        for a in "$@"; do
          case "$a" in
            /*:*) k="${a%%:*}"; k="${k#/}"; o[${k,,}]="${a#*:}";;
            /*) k="${a#/}"; o[${k,,}]=1; [ -z "$op" ] && op="${k,,}";;
          esac
        done
        echo "$*" >> "$NTL_DISM_LOG"
        p() { echo "${1//\\//}"; }
        check=""; [ -n "${o[checkintegrity]}" ] && check="--check"
        case "$op" in
          export-image)
            src=$(p "${o[sourceimagefile]}"); dst=$(p "${o[destinationimagefile]}"); ref=()
            [ -n "${o[swmfile]}" ] && ref=(--ref="$(p "${o[swmfile]}")")
            comp=()
            case "${o[compress]}" in
              recovery) [[ "$dst" == *.esd ]] || { echo "Error: 87"; exit 87; }; comp=(--solid --compress=LZMS);;
              max) comp=(--compress=LZX);; fast) comp=(--compress=XPRESS);; none) comp=(--compress=none);;
            esac
            [ -f "$dst" ] && comp=()
            boot=(); [ -n "${o[bootable]}" ] && boot=(--boot)
            name="${o[destinationname]}"
            [ -z "$name" ] && name=$(wimlib-imagex info "$src" "${o[sourceindex]}" | sed -n 's/^Name: *//p')
            if [ -f "$dst" ] && wimlib-imagex info "$dst" | grep -qxE "Name: +$(printf %s "$name" | sed 's/[][().*^$+?{}|\\]/\\&/g')"; then echo "Error: 183"; exit 183; fi
            echo "[==========================50.0%                          ]"
            wimlib-imagex export "$src" "${o[sourceindex]}" "$dst" "$name" "${ref[@]}" "${comp[@]}" "${boot[@]}" $check >/dev/null || exit 13
            if [ -n "${o[destinationname]}" ]; then
              last=$(wimlib-imagex info "$dst" | sed -n 's/^Image Count: *//p')
              wimlib-imagex info "$dst" "$last" --image-property DISPLAYNAME= $check >/dev/null || exit 13
            fi
            [ -n "$NTL_DISM_FAIL_AFTER" ] && [ "$(wc -l < "$NTL_DISM_LOG")" -ge "$NTL_DISM_FAIL_AFTER" ] && { echo "Error: 112"; exit 112; }
            exit 0;;
          split-image)
            src=$(p "${o[imagefile]}"); [[ "$src" == *.esd ]] && { echo "Error: 87"; exit 87; }
            [ -z "$NTL_PART_MB" ] && [ "$(wc -c < "$src")" -le $((${o[filesize]} * 1048576)) ] && { echo "Error: 87"; exit 87; }
            wimlib-imagex split "$src" "$(p "${o[swmfile]}")" "${NTL_PART_MB:-${o[filesize]}}" $check >/dev/null || exit 13;;
          capture-image)
            [ "${o[compress]}" = recovery ] && { echo "Error: 87"; exit 87; }
            wimlib-imagex capture "$(p "${o[capturedir]}")" "$(p "${o[imagefile]}")" "${o[name]}" --compress=LZX $check >/dev/null 2>&1 || exit 13;;
          *) echo "Error: 87"; exit 87;;
        esac
        """;

    /// <summary>Compte ce que la mise en place déplace et efface, et l'arrête net au moment voulu.</summary>
    private const string Cut = """
        $NtlCutAt = #CUT#
        $global:NtlCount = 0
        function Step-NtlikeCut { $global:NtlCount++; if ($global:NtlCount -eq $NtlCutAt) { Write-Host 'coupure'; [Console]::Out.Flush(); [System.Diagnostics.Process]::GetCurrentProcess().Kill() } }
        function Move-Item { [CmdletBinding()] param($LiteralPath, $Destination, [switch]$Force) Step-NtlikeCut; Microsoft.PowerShell.Management\Move-Item @PSBoundParameters }
        function Remove-Item { [CmdletBinding()] param($LiteralPath, [switch]$Recurse, [switch]$Force) Step-NtlikeCut; Microsoft.PowerShell.Management\Remove-Item @PSBoundParameters }

        """;

    private const string Robocopy = """
        #!/bin/bash
        from="$1"; to="$2"; mkdir -p "$to"; cp -r "$from/." "$to/"; shift 2; x=0
        for a in "$@"; do
          if [ "$x" = 1 ]; then rm -f "$to${a#"${from%/}"}"; fi
          [ "$a" = /XF ] && x=1
        done
        exit 1
        """;

    /// <summary>Exécute les actions du plan ; s'arrête au premier échec, puis joue les retours arrière, comme le moteur.</summary>
    /// <param name="plan">Plan.</param>
    /// <param name="folder">Dossier de l'essai.</param>
    /// <param name="mounted">Contenu montré à la place d'un ISO ou d'un disque monté, par rang de source.</param>
    /// <param name="environment">Réglages du remplaçant de DISM.</param>
    /// <param name="cut">Coupe la mise en place juste avant ce déplacement ou cet effacement (1 : le premier) ; les sources ne sont alors pas fermées.</param>
    /// <param name="crash">Coupure de courant : rien ne revient en arrière.</param>
    /// <param name="only">Seule étape jouée, sans son préfixe ; null : toutes.</param>
    /// <param name="windows">Fonctions PowerShell qui remplacent celles du Windows simulé.</param>
    /// <returns>Sortie, et message d'erreur ou null.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1416", Justification = "Essais hors Windows.")]
    public static (string Output, string? Error) Run(BuildPlan plan, string folder, IReadOnlyDictionary<string, string>? mounted = null, IReadOnlyDictionary<string, string>? environment = null, int cut = 0, bool crash = false, string? only = null, string windows = "")
    {
        Assert.False(plan.HasErrors, string.Join('\n', plan.Issues));
        var tools = Directory.CreateDirectory(Path.Combine(folder, "outils", "System32")).FullName;
        foreach (var (name, text) in new[] { ("dism.exe", Dism), ("robocopy.exe", Robocopy) })
        {
            var file = Path.Combine(tools, name);
            File.WriteAllText(file, text.ReplaceLineEndings("\n"));
            MakeExecutable(file);
        }

        var variables = new Dictionary<string, string>(environment ?? new Dictionary<string, string>())
        {
            ["SystemRoot"] = Path.GetDirectoryName(tools)!,
            ["NTL_DISM_LOG"] = Path.Combine(folder, "dism.txt"),
        };
        var output = new StringBuilder();
        IReadOnlyList<PlanAction> rollback = [];
        foreach (var step in plan.Steps)
        {
            rollback = step.OpensScope?.Rollback ?? rollback;
            if (only is not null && step.Id != "convert:" + only)
            {
                continue;
            }

            foreach (var action in step.Actions)
            {
                if (Execute(action) is { } error)
                {
                    foreach (var undo in crash ? [] : rollback)
                    {
                        Execute(undo);
                    }

                    return (output.ToString(), error);
                }
            }
        }

        return (output.ToString(), null);

        string? Execute(PlanAction action)
        {
            switch (action)
            {
                case CreateDirectoryAction create:
                    Directory.CreateDirectory(Local(create.Path));
                    return null;
                case DeletePathAction delete:
                    var path = Local(delete.Path);
                    if (Directory.Exists(path))
                    {
                        Directory.Delete(path, recursive: true);
                    }

                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }

                    return null;
                case WriteTextFileAction write:
                    Directory.CreateDirectory(Path.GetDirectoryName(Local(write.Path))!);
                    File.WriteAllText(Local(write.Path), write.Content);
                    return null;
                case PowerShellAction { Description: var description } when cut > 0 && description!.StartsWith("Fermer", StringComparison.Ordinal):
                    return null;
                case PowerShellAction script:
                    var text = Prepare(script.Script, Path.Combine(tools, "dism.exe"), mounted, windows);
                    if (cut > 0 && script.Description!.StartsWith("Mettre en place", StringComparison.Ordinal))
                    {
                        text = Cut.Replace("#CUT#", cut.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) + text;
                    }

                    var result = PwshRunner.Run(text, variables);
                    output.AppendLine(result.Output);
                    return result.Succeeded ? null : result.Output;
                default:
                    return null;
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "CA1416", Justification = "Essais hors Windows.")]
    public static void MakeExecutable(string file) => File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    public static string Local(string path) => path.Replace('\\', '/');

    /// <summary>Le script d'une vraie conversion, avec des chemins de cet ordinateur et des montages simulés.</summary>
    private static string Prepare(string script, string dism, IReadOnlyDictionary<string, string>? mounted, string windows)
    {
        var text = LocalLiteral().Replace(script.ReplaceLineEndings("\n"), m => m.Value.Replace('\\', '/')).Replace("$NtlDism = 'dism.exe'", $"$NtlDism = '{dism}'", StringComparison.Ordinal);
        if (mounted is null)
        {
            return text;
        }

        var stubs = new StringBuilder("$NtlContents = @{\n");
        foreach (var (image, content) in mounted)
        {
            stubs.Append("'").Append(image).Append("' = '").Append(content).Append("'\n");
        }

        stubs.Append("""
            }
            $NtlMounts = Join-Path $env:SystemRoot 'mounts.txt'
            function Get-DiskImage { param($ImagePath) [pscustomobject]@{ ImagePath = $ImagePath; Attached = ($env:NTL_FAKE_OFFLINE -eq 'attaché') -or ((Test-Path $NtlMounts) -and @(Get-Content $NtlMounts) -contains $ImagePath) } }
            function Mount-DiskImage { param($ImagePath, $Access, [switch]$PassThru) if ($Access -ne 'ReadOnly') { throw 'ecriture' }; Add-Content $NtlMounts $ImagePath }
            function Dismount-DiskImage { param($ImagePath) Set-Content $NtlMounts @(Get-Content $NtlMounts | Where-Object { $_ -ne $ImagePath }) }
            function Get-Volume { [CmdletBinding()] param([Parameter(ValueFromPipeline = $true)]$Image) process { [pscustomobject]@{ DriveLetter = 'Z'; Path = 'x' } } }
            $NtlOffline = [bool]$env:NTL_FAKE_OFFLINE
            function Get-Disk { [CmdletBinding()] param([Parameter(ValueFromPipeline = $true)]$Image, $Number) process { [pscustomobject]@{ Number = 7; IsOffline = $script:NtlOffline } } }
            function Set-Disk { [CmdletBinding()] param($Number, $IsOffline) if ($env:NTL_FAKE_OFFLINE -eq 'refus') { throw 'Le support est protégé en écriture.' }; $script:NtlOffline = $IsOffline }
            function Get-Partition { [CmdletBinding()] param($DiskNumber, $PartitionNumber) if ($script:NtlOffline) { return }; [pscustomobject]@{ Type = 'System'; DriveLetter = 'S'; PartitionNumber = 1 }; [pscustomobject]@{ Type = 'Basic'; DriveLetter = 'W'; PartitionNumber = 3 } }

            """);
        text = text.Replace("$letter + ':\\'", "$NtlContents[$Source.Path] + '/'", StringComparison.Ordinal)
            .Replace("$letter + ':\\Windows", "$NtlContents[$Source.Path] + '\\Windows", StringComparison.Ordinal);
        return stubs + windows + text;
    }

    /// <summary>Vérifie tout le contenu d'un fichier image avec wimtools : « ok », ou ce qu'ils disent.</summary>
    public static string Verify(string path) => WimLib(["verify", path, .. path.EndsWith(".swm", StringComparison.Ordinal) ? [$"--ref={Path.ChangeExtension(path, null)}*.swm"] : Array.Empty<string>()]);

    /// <summary>Lance wimtools : « ok », ou ce qu'ils disent.</summary>
    public static string WimLib(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("wimlib-imagex", arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var text = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0 ? "ok" : text.Result + errors;
    }

    [GeneratedRegex(@"'\\(?:tmp|root|home|var|dev)\\[^']*'")]
    private static partial Regex LocalLiteral();
}
