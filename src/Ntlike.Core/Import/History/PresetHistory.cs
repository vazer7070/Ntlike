using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;

namespace Ntlike.Core.Import;

/// <summary>Version gardée d'un preset.</summary>
/// <param name="Number">1 = la plus récente.</param>
/// <param name="Date">Date de son enregistrement.</param>
/// <param name="File">Fichier de la version.</param>
/// <param name="Builds">Identifiants des constructions qui l'ont employée (<see cref="BuildIdentity.Id"/>).</param>
public sealed record PresetVersion(int Number, DateTimeOffset Date, string File, IReadOnlyList<string> Builds);

/// <summary>
/// Versions précédentes des presets enregistrés, dans un dossier de l'utilisateur. Un mot de passe en clair n'y est jamais écrit :
/// il est chiffré quand l'ordinateur le permet, sinon demandé à la construction.
/// </summary>
/// <remarks>Les erreurs de fichier remontent (<see cref="IOException"/>, <see cref="UnauthorizedAccessException"/>) : l'appelant enregistre quand même.</remarks>
public sealed class PresetHistory
{
    /// <summary>Versions gardées par preset.</summary>
    public const int DefaultMaximumCount = 50;

    /// <summary>Âge des versions gardées.</summary>
    public static readonly TimeSpan DefaultMaximumAge = TimeSpan.FromDays(365);

    private const string StampFormat = "yyyyMMdd'T'HHmmssfff'Z'";
    private const string IndexName = "history.json";

    private readonly string _root;
    private readonly ISecretProtector? _protector;
    private readonly int _maximumCount;
    private readonly TimeSpan _maximumAge;
    private readonly TimeProvider _time;

    /// <param name="root">Dossier des historiques ; null = celui de l'utilisateur (<see cref="DefaultRoot"/>).</param>
    /// <param name="protectors">Chiffrements de l'ordinateur ; le premier disponible sert.</param>
    /// <param name="maximumCount">Versions gardées par preset ; 0 = aucune.</param>
    /// <param name="maximumAge">Âge maximal.</param>
    /// <param name="time">Horloge.</param>
    public PresetHistory(string? root = null, IEnumerable<ISecretProtector>? protectors = null, int maximumCount = DefaultMaximumCount, TimeSpan? maximumAge = null, TimeProvider? time = null)
    {
        _root = root ?? DefaultRoot;
        _protector = protectors?.FirstOrDefault(p => p.IsAvailable);
        _maximumCount = maximumCount;
        _maximumAge = maximumAge ?? DefaultMaximumAge;
        _time = time ?? TimeProvider.System;
    }

    /// <summary><c>%LOCALAPPDATA%\NTLike\Historique</c>.</summary>
    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "NTLike", "Historique");

    /// <summary>Garde le contenu actuel d'un fichier qui va être remplacé.</summary>
    /// <returns>Version gardée ; null si le fichier n'existe pas, n'est pas un preset ou n'a pas changé depuis la dernière.</returns>
    public PresetVersion? Keep(string presetPath)
    {
        var path = Path.GetFullPath(presetPath);
        if (_maximumCount <= 0 || !File.Exists(path))
        {
            return null;
        }

        Preset preset;
        try
        {
            preset = PresetSerializer.LoadFile(path).Preset;
        }
        catch (PresetFormatException)
        {
            return null;
        }

        return Add(path, preset, new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero));
    }

    /// <summary>Note qu'une construction emploie le preset tel qu'il est ; la version courante est gardée si elle ne l'est pas encore.</summary>
    public void Record(string presetPath, Preset preset, BuildIdentity build)
    {
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(build);
        var path = Path.GetFullPath(presetPath);
        if (_maximumCount <= 0)
        {
            return;
        }

        var version = Add(path, preset, _time.GetUtcNow()) ?? List(path)[0];
        var index = ReadIndex(path);
        var name = Path.GetFileName(version.File);
        index.Builds[name] = [.. index.Builds.GetValueOrDefault(name, []), build.Id];
        WriteIndex(path, index);
    }

    /// <summary>Versions gardées, de la plus récente à la plus ancienne.</summary>
    public IReadOnlyList<PresetVersion> List(string presetPath)
    {
        var path = Path.GetFullPath(presetPath);
        var folder = FolderOf(path);
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var builds = ReadIndex(path).Builds;
        return Directory.EnumerateFiles(folder, "*" + PresetSerializer.FileExtension)
            .Select(f => (File: f, Date: DateOf(f)))
            .Where(f => f.Date is not null)
            .OrderByDescending(f => f.File, StringComparer.Ordinal)
            .Select((f, i) => new PresetVersion(i + 1, f.Date!.Value, f.File, builds.GetValueOrDefault(Path.GetFileName(f.File), [])))
            .ToList();
    }

    /// <summary>Lit une version.</summary>
    /// <exception cref="PresetFormatException">Le fichier de la version a été abîmé.</exception>
    public static Preset Load(PresetVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return PresetSerializer.LoadFile(version.File).Preset;
    }

    /// <summary>Oublie toutes les versions d'un preset.</summary>
    public void Clear(string presetPath)
    {
        var folder = FolderOf(Path.GetFullPath(presetPath));
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private PresetVersion? Add(string path, Preset preset, DateTimeOffset date)
    {
        var versions = List(path);
        var hidden = HideSecrets(preset, _protector);
        var text = PresetSerializer.Save(hidden);
        if (versions.Count > 0 && SameContent(hidden, versions[0].File))
        {
            return null;
        }

        var folder = FolderOf(path);
        CreatePrivate(folder);

        // Deux enregistrements dans la même milliseconde, ou une horloge reculée, gardent leur ordre.
        if (versions.Count > 0 && date <= versions[0].Date)
        {
            date = versions[0].Date.AddMilliseconds(1);
        }

        var file = Path.Combine(folder, date.UtcDateTime.ToString(StampFormat, CultureInfo.InvariantCulture) + PresetSerializer.FileExtension);
        File.WriteAllText(file, text);
        if (!File.Exists(Path.Combine(folder, IndexName)))
        {
            WriteIndex(path, new Index { Preset = path });
        }

        Prune(path);
        return List(path) is [var latest, ..] ? latest : null;
    }

    private void Prune(string path)
    {
        var oldest = _time.GetUtcNow() - _maximumAge;
        foreach (var version in List(path).Where(v => v.Number > _maximumCount || (v.Number > 1 && v.Date < oldest)))
        {
            File.Delete(version.File);
        }
    }

    /// <summary>
    /// Compare un preset sans mot de passe lisible à une version. Le même mot de passe chiffré deux fois donne deux textes : ils sont
    /// déchiffrés ; deux textes qui ne peuvent pas l'être sont deux mots de passe.
    /// </summary>
    private bool SameContent(Preset preset, string file)
    {
        try
        {
            var version = PresetSerializer.LoadFile(file).Preset;
            return Text(preset) == Text(version) && PresetSecrets.Find(preset).Zip(PresetSecrets.Find(version)).All(p => SameSecret(p.First.Secret, p.Second.Secret));
        }
        catch (PresetFormatException)
        {
            return false;
        }

        static string Text(Preset source)
        {
            var copy = PresetTree.FromJson(PresetTree.ToJson(source));
            (copy.CreatedAt, copy.ModifiedAt) = (null, null);
            foreach (var secret in PresetSecrets.Find(copy).Select(s => s.Secret).Where(s => s.Storage != SecretStorage.Environment))
            {
                (secret.Storage, secret.Data, secret.Protector) = (SecretStorage.Prompt, null, null);
            }

            return PresetSerializer.Save(copy);
        }
    }

    private bool SameSecret(SecretValue first, SecretValue second)
    {
        if ((first.Storage, first.Data, first.Protector) == (second.Storage, second.Data, second.Protector))
        {
            return true;
        }

        return first.Storage == SecretStorage.Protected && second.Storage == SecretStorage.Protected && Read(first) is { } text && text == Read(second);

        string? Read(SecretValue secret)
        {
            try
            {
                return secret.Protector == _protector?.Id && secret.Data is { } data ? _protector?.Unprotect(data) : null;
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or InvalidOperationException or FormatException)
            {
                return null;
            }
        }
    }

    /// <summary>Copie sans mot de passe lisible.</summary>
    internal static Preset HideSecrets(Preset preset, ISecretProtector? protector)
    {
        var copy = PresetTree.FromJson(PresetTree.ToJson(preset));
        foreach (var secret in PresetSecrets.Find(copy).Select(s => s.Secret).Where(s => s.Storage == SecretStorage.Plain && !s.IsEmpty))
        {
            string? payload = null;
            try
            {
                payload = protector?.Protect(secret.Data!);
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or InvalidOperationException)
            {
                // Pas de chiffrement : le secret sera redemandé.
            }

            (secret.Storage, secret.Data, secret.Protector) = payload is null ? (SecretStorage.Prompt, null, null) : (SecretStorage.Protected, payload, protector!.Id);
        }

        return copy;
    }

    internal static void CreatePrivate(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(folder);
        }
        else
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private string FolderOf(string path)
    {
        var key = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
        var name = Path.GetFileName(path);
        name = name.EndsWith(PresetSerializer.FileExtension, StringComparison.OrdinalIgnoreCase) ? name[..^PresetSerializer.FileExtension.Length] : Path.GetFileNameWithoutExtension(name);
        return Path.Combine(_root, $"{(name.Length > 60 ? name[..60] : name).TrimEnd('.', ' ')}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12]}");
    }

    private Index ReadIndex(string path)
    {
        try
        {
            var file = Path.Combine(FolderOf(path), IndexName);
            return File.Exists(file) && NtlikeJson.Deserialize<Index>(File.ReadAllText(file)) is { } index ? index : new Index { Preset = path };
        }
        catch (System.Text.Json.JsonException)
        {
            return new Index { Preset = path };
        }
    }

    private void WriteIndex(string path, Index index) => File.WriteAllText(Path.Combine(FolderOf(path), IndexName), NtlikeJson.Serialize(index));

    private static DateTimeOffset? DateOf(string file)
    {
        var name = Path.GetFileName(file)[..^PresetSerializer.FileExtension.Length];
        return DateTimeOffset.TryParseExact(name, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date) ? date : null;
    }

    private sealed class Index
    {
        public string Preset { get; set; } = string.Empty;

        public Dictionary<string, List<string>> Builds { get; set; } = new(StringComparer.Ordinal);
    }
}
