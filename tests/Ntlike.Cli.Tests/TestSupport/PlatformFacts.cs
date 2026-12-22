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
