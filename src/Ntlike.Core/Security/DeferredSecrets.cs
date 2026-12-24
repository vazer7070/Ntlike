using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Security;

/// <summary>Secret que le script exporté demandera à son lancement.</summary>
/// <remarks>Classe et non enregistrement : <c>ToString</c> ne montre rien.</remarks>
public sealed class DeferredSecret
{
    /// <summary>Caractères dont un format peut changer l'écriture ; les autres, lettres, chiffres et hors ASCII, passent partout tels quels.</summary>
    internal const string Learned = " !\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~é";

    private const string Prefix = "Secret-non-resolu-";
    private const string HashPrefix = "$6$NtlikeSecret";

    internal DeferredSecret(int number, SecretValue secret, string purpose, string? path)
    {
        var digits = number.ToString("D4", CultureInfo.InvariantCulture);
        (Number, Secret, Purpose, Path) = (number, secret, purpose, path);
        Start = Prefix + digits;
        Marker = Start + string.Concat(Learned.Select((c, i) => Separator(i) + c)) + Separator(Learned.Length);
        Hash = HashPrefix + digits + "$" + string.Concat(Enumerable.Repeat("NonResolu" + digits, 8))[..86];
    }

    public int Number { get; }

    public SecretValue Secret { get; }

    /// <summary>Libellé donné par le module qui l'emploie.</summary>
    public string Purpose { get; }

    /// <summary>Chemin dans le preset ; null s'il n'est pas connu.</summary>
    public string? Path { get; }

    /// <summary>Texte qui tient lieu du secret : il montre comment chaque format écrit chaque caractère.</summary>
    internal string Marker { get; }

    /// <summary>Texte qui tient lieu de l'empreinte du mot de passe, de même forme qu'une vraie.</summary>
    internal string Hash { get; }

    internal string Start { get; }

    /// <summary>Empreinte qui tient lieu de celle de <paramref name="value"/> ; null si ce n'est pas un secret demandé plus tard.</summary>
    internal static string? HashOf(string value) =>
        value.StartsWith(Prefix, StringComparison.Ordinal) && value.Length > Prefix.Length + 4 && int.TryParse(value.AsSpan(Prefix.Length, 4), CultureInfo.InvariantCulture, out var number)
            ? new DeferredSecret(number, new SecretValue(), string.Empty, null).Hash
            : null;

    /// <summary>Une marque, ou son encodage en base64, est restée dans ce texte.</summary>
    internal static bool RemainsIn(string text) => Traces.Any(t => text.Contains(t, StringComparison.Ordinal));

    /// <summary>Séparateur placé avant le caractère <paramref name="index"/>.</summary>
    internal static string Separator(int index) => string.Create(CultureInfo.InvariantCulture, $"n{index:D2}n");

    private static readonly string[] Traces = [.. new[] { "Secret-non-resolu", "NtlikeSecret0" }.SelectMany(t => Enumerable.Range(0, 3).Select(shift => Base64(t, shift)).Prepend(t))];

    /// <summary>Partie de l'encodage en base64 qui ne dépend pas de ce qui entoure le texte, placé à ce décalage.</summary>
    private static string Base64(string text, int shift)
    {
        var encoded = Convert.ToBase64String([.. new byte[shift], .. Encoding.ASCII.GetBytes(text)]);
        var first = shift == 0 ? 0 : shift + 1;
        return encoded[first..((shift + text.Length) * 8 / 6)];
    }
}

/// <summary>
/// Résolveur d'un script exporté : chaque secret est remplacé par une marque, que l'exportateur retrouve et remplace par une question. Deux
/// secrets du preset ont deux marques, même s'ils ont le même contenu ; le même secret, employé deux fois, n'en a qu'une.
/// </summary>
public sealed class DeferredSecretResolver : ISecretResolver
{
    private readonly List<DeferredSecret> _secrets = [];
    private readonly Dictionary<string, string?> _files = new(StringComparer.Ordinal);

    /// <summary>Secrets rencontrés, dans l'ordre du plan.</summary>
    public IReadOnlyList<DeferredSecret> Secrets => _secrets;

    public string? Resolve(SecretValue? secret, string purpose) => Resolve(secret, purpose, null);

    public string? Resolve(SecretValue? secret, string purpose, string? path) => secret is null || secret.IsEmpty ? null : Find(secret, purpose, path).Marker;

    public bool IsPlaceholder(string value) => _secrets.Any(s => s.Marker == value);

    /// <summary>Secret du script ; ajouté s'il n'a pas encore été rencontré.</summary>
    /// <param name="secret">Secret du preset.</param>
    /// <param name="purpose">Libellé.</param>
    /// <param name="path">Chemin dans le preset ; null s'il n'est pas connu.</param>
    public DeferredSecret Find(SecretValue secret, string purpose, string? path)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var found = _secrets.Find(s => ReferenceEquals(s.Secret, secret)
            || (path is not null && s.Path is not null && string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase))
            || (secret.Storage == SecretStorage.Environment && s.Secret.Storage == SecretStorage.Environment && s.Secret.Data == secret.Data)
            || ((path is null || s.Path is null) && s.Purpose == purpose && s.Secret.Storage == secret.Storage && s.Secret.Data == secret.Data && s.Secret.Protector == secret.Protector));
        if (found is null)
        {
            _secrets.Add(found = new DeferredSecret(_secrets.Count + 1, secret, purpose, path));
        }

        return found;
    }

    /// <summary>Déclare un secret lu dans un fichier de l'ordinateur.</summary>
    /// <param name="content">Contenu donné à l'étape.</param>
    /// <param name="path">Fichier dont <paramref name="content"/> est l'encodage en base64 ; null s'il en est calculé.</param>
    internal void AddFile(string content, string? path) => _files[content] = path;

    /// <summary>Fichier dont ce contenu est l'encodage en base64.</summary>
    internal bool TryGetFile(string content, [NotNullWhen(true)] out string? path) => _files.TryGetValue(content, out path) && path is not null;
}

/// <summary>Morceau d'un texte qui contient des secrets à demander.</summary>
/// <param name="Text">Texte à garder, quand <paramref name="Secret"/> est null.</param>
/// <param name="Secret">Secret à insérer.</param>
/// <param name="IsHash">C'est son empreinte.</param>
/// <param name="Written">Caractères que le format de ce texte écrit autrement, et leur écriture.</param>
internal sealed record DeferredPart(string Text, DeferredSecret? Secret, bool IsHash, IReadOnlyList<(char Character, string Written)> Written);

/// <summary>Retrouve les marques d'un texte, et l'écriture qu'y a chaque caractère.</summary>
internal static partial class DeferredText
{
    /// <summary>Morceaux du texte ; null si une marque n'y est pas reconnue.</summary>
    public static IReadOnlyList<DeferredPart>? Split(string text, IReadOnlyList<DeferredSecret> secrets)
    {
        var parts = new List<DeferredPart>();
        var position = 0;
        foreach (Match match in Mark().Matches(text))
        {
            if (match.Index < position)
            {
                return null;
            }

            var number = int.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture);
            if (secrets.FirstOrDefault(s => s.Number == number) is not { } secret)
            {
                return null;
            }

            AddText(match.Index);
            if (match.Value.StartsWith('$'))
            {
                if (string.CompareOrdinal(text, match.Index, secret.Hash, 0, secret.Hash.Length) != 0)
                {
                    return null;
                }

                parts.Add(new DeferredPart(string.Empty, secret, true, []));
                position = match.Index + secret.Hash.Length;
            }
            else if (Read(text, match.Index + secret.Start.Length, out position) is { } written)
            {
                parts.Add(new DeferredPart(string.Empty, secret, false, written));
            }
            else
            {
                return null;
            }
        }

        AddText(text.Length);
        return parts;

        void AddText(int end)
        {
            if (end > position)
            {
                parts.Add(new DeferredPart(text[position..end], null, false, []));
            }
        }
    }

    private static List<(char, string)>? Read(string text, int start, out int end)
    {
        end = start;
        var written = new List<(char, string)>();
        for (var i = 0; ; i++)
        {
            var separator = DeferredSecret.Separator(i);
            var found = i == 0 ? (string.CompareOrdinal(text, end, separator, 0, separator.Length) == 0 ? end : -1) : text.IndexOf(separator, end, StringComparison.Ordinal);
            if (found < 0)
            {
                return null;
            }

            if (i > 0)
            {
                var (character, value) = (DeferredSecret.Learned[i - 1], text[end..found]);

                // Plus long que tout échappement : la fin de la marque a été perdue, et c'est celle d'une autre.
                if (value.Length is 0 or > 40)
                {
                    return null;
                }

                if (value != character.ToString())
                {
                    if (character == 'é')
                    {
                        return null;
                    }

                    written.Add((character, value));
                }
            }

            end = found + separator.Length;
            if (i == DeferredSecret.Learned.Length)
            {
                return written;
            }
        }
    }

    [GeneratedRegex(@"Secret-non-resolu-(?<n>\d{4})|\$6\$NtlikeSecret(?<n>\d{4})")]
    private static partial Regex Mark();
}
