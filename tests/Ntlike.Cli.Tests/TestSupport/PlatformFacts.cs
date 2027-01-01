using Ntlike.Tests.Shared;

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

/// <summary>Test qui exécute un vrai script avec PowerShell ; ignoré si <c>pwsh</c> n'est pas installé.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class PowerShellFactAttribute : FactAttribute
{
    public PowerShellFactAttribute()
    {
        if (PowerShellEngine.Seven is null)
        {
            Skip = "pwsh est introuvable.";
        }
    }
}
