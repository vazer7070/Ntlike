namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Test ignoré sous Windows (chemins ou comportements propres aux autres systèmes).</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class NonWindowsFactAttribute : FactAttribute
{
    public NonWindowsFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Comportement propre aux systèmes autres que Windows.";
        }
    }
}

/// <summary>Test qui exécute un vrai script avec PowerShell 7 (<c>pwsh</c>) ; ignoré s'il n'est pas installé.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PowerShellFactAttribute : FactAttribute
{
    private static readonly Lazy<string?> Executable = new(Find);

    public PowerShellFactAttribute()
    {
        if (Executable.Value is null)
        {
            Skip = "pwsh est introuvable.";
        }
    }

    /// <summary>Chemin de <c>pwsh</c>.</summary>
    internal static string PwshPath => Executable.Value ?? throw new InvalidOperationException("pwsh est introuvable.");

    private static string? Find()
    {
        var name = OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
        return (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, name))
            .FirstOrDefault(File.Exists);
    }
}
