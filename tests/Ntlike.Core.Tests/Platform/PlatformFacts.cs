namespace Ntlike.Core.Tests.Platform;

/// <summary>Test exécuté uniquement sous Windows (DPAPI, jeton de sécurité).</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Test propre à Windows.";
        }
    }
}

/// <inheritdoc cref="WindowsFactAttribute"/>
public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "Test propre à Windows.";
        }
    }
}

/// <summary>Test du comportement hors Windows (services Windows indisponibles).</summary>
public sealed class NonWindowsFactAttribute : FactAttribute
{
    public NonWindowsFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Comportement hors Windows uniquement.";
        }
    }
}
