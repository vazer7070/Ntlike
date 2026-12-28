using System.Reflection;

namespace Ntlike.Core.Utilities;

/// <summary>Version de NTLike.</summary>
public static class NtlikeVersion
{
    /// <summary>Version sans l'empreinte du dépôt (<c>0.1.0</c>).</summary>
    public static string Current { get; } =
        typeof(NtlikeVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(NtlikeVersion).Assembly.GetName().Version?.ToString()
        ?? "0.0.0";
}
