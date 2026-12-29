namespace Ntlike.Core.SecureBoot;

/// <summary>Fichiers de démarrage d'un même endroit que Secure Boot traite de la même façon.</summary>
public sealed record BootAuditRow
{
    /// <summary>Image et dossier : « boot.wim #1-2 · Windows/Boot/EFI ».</summary>
    public required string Place { get; init; }

    /// <summary>Fichiers ; le premier vaut pour tous.</summary>
    public required IReadOnlyList<BootFile> Files { get; init; }

    /// <summary>Chargeur shim qui ouvre ces fichiers ; null si c'est le micrologiciel.</summary>
    public string? Shim { get; init; }

    /// <summary>Le micrologiciel commence par lui : s'il est refusé, le support ne démarre pas.</summary>
    public bool IsEntry { get; init; }

    /// <summary>Un résultat par famille de <see cref="BootAudit.Families"/>, dans le même ordre.</summary>
    public required IReadOnlyList<StartResult> Results { get; init; }

    public BootFile File => Files[0];

    public string Names => string.Join(", ", Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase));
}

/// <summary>Ce qu'un support, une image, un dossier ou un serveur démarre, et sur quels PC.</summary>
public sealed record BootAudit
{
    /// <summary>Ce qui a été lu.</summary>
    public required string Source { get; init; }

    public required IReadOnlyList<FirmwareTrust> Families { get; init; }

    public IReadOnlyList<BootAuditRow> Rows { get; init; } = [];

    /// <summary>Ce qui n'a pas pu être lu.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Premiers chargeurs que cette famille de PC refuse ; vide si tout démarre.</summary>
    public IReadOnlyList<BootAuditRow> Blocked(FirmwareTrust family)
    {
        var index = Families.ToList().IndexOf(family);
        return index < 0 ? [] : [.. Rows.Where(r => r.IsEntry && !r.Results[index].Starts)];
    }
}
