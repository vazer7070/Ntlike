using System.Diagnostics;

namespace Ntlike.Tests.Shared;

/// <summary>
/// Moteurs PowerShell des essais. Sous Windows, les scripts du produit sont joués par Windows PowerShell 5.1, comme chez l'utilisateur ; ailleurs, par
/// <c>pwsh</c> (PowerShell 7), le seul disponible. Les scripts de <c>tests/EndToEnd</c>, lancés par PowerShell 7, le demandent par <see cref="Seven"/>.
/// </summary>
internal static class PowerShellEngine
{
    /// <summary>Début des variables que le lanceur rétablit : Windows PowerShell 5.1 ne démarre pas sans les vrais dossiers de Windows.</summary>
    private const string Late = "NTLAPRES_";

    private static readonly string[] NeededToStart = ["SystemRoot", "windir", "SystemDrive", "ProgramFiles", "ProgramData"];

    private static readonly Lazy<string?> SevenPath = new(() =>
    {
        var name = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d, name))
            .FirstOrDefault(File.Exists);
    });

    private static readonly Lazy<string?> DesktopPath = new(() =>
    {
        var path = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        return OperatingSystem.IsWindows() && File.Exists(path) ? path : null;
    });

    /// <summary>
    /// À placer au début d'un lanceur : prépare Windows PowerShell 5.1 à un faux dossier Windows, puis rétablit les variables mises de côté par
    /// <see cref="Apply"/>. Avec un faux <c>%SystemRoot%</c>, .NET Framework ne charge plus ce qu'il n'a pas encore servi (console, écriture XML, modules),
    /// pas même le code des assemblys déjà là, qu'il ne lit qu'au premier appel à compiler (« The given assembly name or codebase … was invalid ») : une méthode
    /// des plus employés est lue avant ; le compilateur C# et les empreintes de fichiers demandent chaque fois le vrai dossier.
    /// </summary>
    public const string Prepare = """
        if ($PSVersionTable.PSEdition -eq 'Desktop') {
            $global:NtlTrueRoot = $env:SystemRoot
            & {
                $null = [Console]::Out
                $null = [Console]::Error
                $xml = New-Object System.Xml.XmlDocument
                $xml.LoadXml('<a/>')
                $writer = [System.Xml.XmlWriter]::Create((New-Object System.IO.MemoryStream), (New-Object System.Xml.XmlWriterSettings))
                $xml.Save($writer)
                $writer.Close()
                $null = Get-FileHash -LiteralPath $PSCommandPath
                [Console]::Out.Write('')
                [Console]::Error.Write('')
                foreach ($loaded in @([AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { 'mscorlib', 'System', 'System.Core', 'System.Xml' -contains $_.GetName().Name })) {
                    foreach ($token in 1..100) {
                        $body = $(try { $loaded.ManifestModule.ResolveMethod(0x06000000 + $token).GetMethodBody() } catch { $null })
                        if ($null -ne $body) { $null = $body.GetILAsByteArray(); break }
                    }
                }
            }
            function global:Add-Type { $fake = $env:SystemRoot; $env:SystemRoot = $global:NtlTrueRoot; try { Microsoft.PowerShell.Utility\Add-Type @args } finally { $env:SystemRoot = $fake } }
            function global:Get-FileHash { $fake = $env:SystemRoot; $env:SystemRoot = $global:NtlTrueRoot; try { Microsoft.PowerShell.Utility\Get-FileHash @args } finally { $env:SystemRoot = $fake } }
        }

        """ + RestoreVariables;

    /// <summary>Rétablit les variables mises de côté par <see cref="Apply"/>.</summary>
    private const string RestoreVariables =
        "foreach ($ntlLate in @([Environment]::GetEnvironmentVariables().Keys | Where-Object { $_ -like '" + Late + "*' })) { "
        + "[Environment]::SetEnvironmentVariable($ntlLate.Substring(9), [Environment]::GetEnvironmentVariable($ntlLate)); [Environment]::SetEnvironmentVariable($ntlLate, $null) }";

    /// <summary>PowerShell 7, ou null s'il n'est pas installé.</summary>
    public static string? Seven => SevenPath.Value;

    /// <summary>Windows PowerShell 5.1, ou null hors de Windows.</summary>
    public static string? Desktop => DesktopPath.Value;

    /// <summary>Moteur des scripts du produit, ou null sans PowerShell 7 : Wine, qui ne l'a pas, n'a qu'un <c>powershell.exe</c> vide.</summary>
    public static string? Product => Seven is null ? null : Desktop ?? Seven;

    /// <summary>
    /// Variables d'un script lancé par <paramref name="executable"/>. Vrai si le script doit passer par un lanceur qui commence par <see cref="Prepare"/>.
    /// </summary>
    public static bool Apply(ProcessStartInfo start, string executable, IReadOnlyDictionary<string, string>? variables)
    {
        var desktop = Path.GetFileName(executable).Equals("powershell.exe", StringComparison.OrdinalIgnoreCase);
        if (desktop)
        {
            // Hérités de pwsh, les modules de PowerShell 7 empêcheraient Windows PowerShell de charger les siens.
            start.Environment.Remove("PSModulePath");
        }

        var late = desktop;
        foreach (var (name, value) in variables ?? new Dictionary<string, string>())
        {
            var wait = desktop && NeededToStart.Contains(name, StringComparer.OrdinalIgnoreCase);
            start.Environment[wait ? Late + name : name] = value;
        }

        return late;
    }
}
