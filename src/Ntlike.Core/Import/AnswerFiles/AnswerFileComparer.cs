using System.Xml.Linq;
using Ntlike.Core.Unattend;

namespace Ntlike.Core.Import;

/// <summary>Nature d'une différence entre deux fichiers de réponses.</summary>
public enum AnswerFileDifferenceKind
{
    /// <summary>Réglage du premier fichier absent du second.</summary>
    Missing,

    /// <summary>Réglage du second fichier absent du premier.</summary>
    Added,

    /// <summary>Valeurs différentes.</summary>
    Changed,
}

/// <summary>Différence entre deux fichiers de réponses.</summary>
/// <param name="Path">Emplacement : <c>passe/composant/élément</c>.</param>
/// <param name="Expected">Valeur du premier fichier ; un secret est masqué.</param>
/// <param name="Actual">Valeur du second fichier ; un secret est masqué.</param>
public sealed record AnswerFileDifference(AnswerFileDifferenceKind Kind, string Path, string? Expected, string? Actual)
{
    public override string ToString() => Kind switch
    {
        AnswerFileDifferenceKind.Missing => $"{Path} : {Expected} -> absent",
        AnswerFileDifferenceKind.Added => $"{Path} : absent -> {Actual}",
        _ => $"{Path} : {Expected} -> {Actual}",
    };
}

/// <summary>
/// Compare ce que deux fichiers de réponses font, et non leur texte : passes, composants, éléments, attributs et rang des
/// commandes. Voir <see cref="AnswerFileCanon"/> pour ce qui ne compte pas.
/// </summary>
public static class AnswerFileComparer
{
    private const string Hidden = "•••";

    /// <summary>Réglages répétés par plusieurs passes : la même valeur à un endroit de plus ne change rien.</summary>
    private static readonly (string Pass, string Path)[][] Repeats =
    [
        [("specialize", "Microsoft-Windows-Shell-Setup/TimeZone"), ("oobeSystem", "Microsoft-Windows-Shell-Setup/TimeZone")],
        [("windowsPE", "Microsoft-Windows-Setup/UserData/FullName"), ("specialize", "Microsoft-Windows-Shell-Setup/RegisteredOwner"), ("oobeSystem", "Microsoft-Windows-Shell-Setup/RegisteredOwner")],
        [("windowsPE", "Microsoft-Windows-Setup/UserData/Organization"), ("specialize", "Microsoft-Windows-Shell-Setup/RegisteredOrganization"), ("oobeSystem", "Microsoft-Windows-Shell-Setup/RegisteredOrganization")],
    ];

    /// <summary>Langue et région de la passe specialize : la passe oobeSystem, plus tardive, les remplace.</summary>
    private static readonly string[] Locales = ["InputLocale", "SystemLocale", "UILanguage", "UserLocale"];

    /// <summary>Différences de <paramref name="actual"/> par rapport à <paramref name="expected"/> ; aucune = les deux fichiers font la même chose.</summary>
    /// <exception cref="System.Xml.XmlException">XML mal formé.</exception>
    /// <exception cref="ImportException">Un des textes n'est pas un fichier de réponses.</exception>
    public static IReadOnlyList<AnswerFileDifference> Compare(string expected, string actual) =>
        Compare(AnswerFileModel.Parse(expected), AnswerFileModel.Parse(actual));

    internal static IReadOnlyList<AnswerFileDifference> Compare(AnswerFileModel expected, AnswerFileModel actual)
    {
        (expected, actual) = Relax(expected, actual);
        var left = AnswerFileCanon.Flatten(expected);
        var right = AnswerFileCanon.Flatten(actual);
        var differences = new List<AnswerFileDifference>();
        foreach (var path in left.Keys.Union(right.Keys).Order(StringComparer.Ordinal))
        {
            var hasLeft = left.TryGetValue(path, out var before);
            var hasRight = right.TryGetValue(path, out var after);
            if (hasLeft && hasRight && before == after)
            {
                continue;
            }

            if (!hasLeft && AnswerFileCanon.IsAddedDescription(path))
            {
                continue;
            }

            differences.Add(new AnswerFileDifference(
                !hasRight ? AnswerFileDifferenceKind.Missing : hasLeft ? AnswerFileDifferenceKind.Changed : AnswerFileDifferenceKind.Added,
                path,
                hasLeft ? Mask(path, before!) : null,
                hasRight ? Mask(path, after!) : null));
        }

        return differences;
    }

    /// <summary>Copies sans les valeurs que l'un des fichiers répète dans une autre passe.</summary>
    internal static (AnswerFileModel Expected, AnswerFileModel Actual) Relax(AnswerFileModel expected, AnswerFileModel actual)
    {
        expected = expected.Clone();
        actual = actual.Clone();
        foreach (var places in Repeats)
        {
            var left = places.Select(p => Element(expected, p.Pass, p.Path)).OfType<XElement>().ToList();
            var right = places.Select(p => Element(actual, p.Pass, p.Path)).OfType<XElement>().ToList();
            if (left.Count > 0 && right.Count > 0 && left.Concat(right).Select(e => e.Value.Trim()).Distinct(StringComparer.Ordinal).Count() == 1)
            {
                left.Concat(right).ToList().ForEach(e => e.Remove());
            }
        }

        foreach (var name in Locales)
        {
            var path = "Microsoft-Windows-International-Core/" + name;
            foreach (var (one, other) in new[] { (expected, actual), (actual, expected) })
            {
                if (Element(one, "specialize", path) is { } early && Element(other, "specialize", path) is null
                    && Element(one, "oobeSystem", path) is { } late && Element(other, "oobeSystem", path) is { } same
                    && early.Value.Trim().Equals(late.Value.Trim(), StringComparison.OrdinalIgnoreCase) && same.Value.Trim().Equals(late.Value.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    early.Remove();
                }
            }
        }

        return (expected, actual);
    }

    internal static string Mask(string path, string value)
    {
        var last = path[(path.LastIndexOf('/') + 1)..];
        return last.EndsWith("Password", StringComparison.Ordinal) || last is "AccountData" or "PlainText" || path.EndsWith("ProductKey/Key", StringComparison.Ordinal) || last == "ProductKey"
            || AnswerFileSecretScan.Find(value) != AnswerFileSecrets.None
                ? Hidden
                : Files.ShortText.Cut(value.ReplaceLineEndings(" "), 200);
    }

    private static XElement? Element(AnswerFileModel model, string pass, string path)
    {
        var parts = path.Split('/');
        var element = model.Component(pass, parts[0]);
        foreach (var part in parts.Skip(1))
        {
            element = element?.Element(UnattendXml.Ns + part);
        }

        return element;
    }
}
