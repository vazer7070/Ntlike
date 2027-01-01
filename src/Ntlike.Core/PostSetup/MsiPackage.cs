namespace Ntlike.Core.PostSetup;

/// <summary>Ce qu'un paquet .msi dit de lui-même : sa table <c>Property</c> et le « Word Count » de son résumé.</summary>
/// <remarks>
/// Sans <c>ALLUSERS</c>, Windows Installer installe pour le compte qui l'appelle. <c>MSIINSTALLPERUSER</c> n'est lu que si <c>ALLUSERS</c> vaut 2 :
/// c'est le cas d'un paquet à deux usages, que <c>ALLUSERS=1</c> installe pour tous. Un paquet fait pour un seul utilisateur ne fixe pas
/// <c>ALLUSERS</c> et se dit installable sans élévation (bit 3 du « Word Count »). Source : learn.microsoft.com, <c>win32/msi</c>, « Single
/// package authoring » et « Word Count Summary property ».
/// </remarks>
public sealed record MsiPackage(IReadOnlyDictionary<string, string> Properties, int WordCount)
{
    private const int NoElevation = 8;

    /// <summary>Paquet qui ne se lit pas : seuls les arguments parlent.</summary>
    public static MsiPackage Unknown { get; } = new(new Dictionary<string, string>(), 0);

    /// <summary>Installé tel quel dans la session d'un utilisateur, le paquet n'est que pour lui et ne demande pas d'élévation.</summary>
    public bool IsPerUser(string? arguments) => Value("ALLUSERS", arguments) switch
    {
        "1" => false,
        "2" => Value("MSIINSTALLPERUSER", arguments) == "1",
        _ => Given("ALLUSERS", arguments) is not null || Given("MSIINSTALLPERUSER", arguments) == "1" || (WordCount & NoElevation) != 0,
    };

    /// <summary>Le paquet ne sert qu'à un utilisateur, même installé par SYSTEM : NTLike ajoute <c>ALLUSERS=1</c>, sauf si les arguments en décident.</summary>
    public bool IsOnlyPerUser(string? arguments) =>
        IsPerUser(arguments)
        && (Given("ALLUSERS", arguments) is not null || Given("MSIINSTALLPERUSER", arguments) is not null || Properties.GetValueOrDefault("ALLUSERS")?.Trim() != "2");

    private string? Value(string name, string? arguments) => Given(name, arguments) ?? Properties.GetValueOrDefault(name)?.Trim();

    private static string? Given(string name, string? arguments) =>
        (arguments ?? string.Empty).Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .LastOrDefault(a => a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)) is { } given ? given[(name.Length + 1)..].Trim('"') : null;
}
