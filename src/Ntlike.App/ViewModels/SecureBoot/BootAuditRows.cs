using Ntlike.App.Services.Source;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.SecureBoot;

namespace Ntlike.App.ViewModels.SecureBoot;

/// <summary>Couleur d'un résultat.</summary>
public enum BootStart
{
    Starts,

    /// <summary>Refusé, mais le micrologiciel ne commence pas par ce fichier.</summary>
    Refused,

    /// <summary>Le support ne démarre pas.</summary>
    Blocked,
}

/// <summary>Une famille de PC devant un fichier.</summary>
public sealed record BootStartCell(BootStart State, string Reason)
{
    public string Text => State == BootStart.Starts ? "démarre" : "refusé";
}

/// <summary>Fichiers de démarrage d'un même endroit.</summary>
public sealed class BootAuditRowViewModel(string source, BootAuditRow row)
{
    /// <summary>Titre du groupe : source lue, ou « Après construction ».</summary>
    public string Source { get; } = source;

    public BootAuditRow Row { get; } = row;

    public string Place => Row.Place.Length == 0 ? "—" : Row.Place;

    public string Names => Row.Names;

    public string SignedBy => Row.File.SignedBy;

    public string Level => Row.File.Level;

    /// <summary>Tri de la colonne « Niveau » : SVN 9.0 avant SVN 10.0.</summary>
    public NaturalText? LevelOrder => NaturalText.Of(Level);

    /// <summary>Architecture, version, empreinte et premier problème de signature.</summary>
    public string Details { get; } = string.Join('\n', new[]
    {
        row.Names,
        string.Join(" ", new[] { SourceDiagnostics.ArchitectureText(row.File.Architecture), row.File.Version?.ToString() }.Where(t => !string.IsNullOrEmpty(t))),
        "SHA-256 " + row.File.Hash,
        row.Shim is null ? null : "Ouvert par " + row.Shim,
        row.File.Signatures.Select(s => s.Problem).FirstOrDefault(p => !string.IsNullOrEmpty(p)),
    }.Where(t => !string.IsNullOrEmpty(t)));

    public BootStartCell Only2011 => Cell(0);

    public BootStartCell Both => Cell(1);

    public BootStartCell Revoked2011 => Cell(2);

    private BootStartCell Cell(int family) =>
        Row.Results[family] is { Starts: false } refused ? new(Row.IsEntry ? BootStart.Blocked : BootStart.Refused, refused.Reason) : new(BootStart.Starts, Row.Results[family].Reason);
}
