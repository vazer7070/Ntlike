using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Security;
using Ntlike.Core.Serialization;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

/// <summary>
/// Empreinte de ce que fait une étape : la même tant que ses commandes, ses fichiers et ses scripts sont les mêmes. Un secret n'y entre pas,
/// sinon l'empreinte permettrait de l'essayer hors ligne : la reprise ne voit donc pas qu'un mot de passe a changé.
/// </summary>
public static partial class StepFingerprint
{
    public static string Of(PlanStep step, SecretMasker? masker = null) => Of(step, masker, null);

    /// <param name="normalize">Remplace ce qui change d'une construction à l'autre sans changer ce que fait l'étape.</param>
    internal static string Of(PlanStep step, SecretMasker? masker, Func<string, string>? normalize)
    {
        ArgumentNullException.ThrowIfNull(step);
        masker ??= SecretMasker.Default;
        var text = new StringBuilder();
        Add(step.OnFailure.ToString(), step.OpensScope?.ScopeId, step.ClosesScope?.ScopeId, step.Commits?.ToString());
        foreach (var action in step.Actions.Append(null).Concat(step.Finally))
        {
            Add(action?.GetType().Name);
            Add([.. Parts(action)]);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..32];

        void Add(params string?[] parts)
        {
            foreach (var part in parts)
            {
                // Le commit du programme est écrit dans l'image : un autre programme reprend quand même la construction.
                var value = part is null ? "-" : masker.Apply(part).Replace(NtlikeVersion.Current, NtlikeVersion.Number, StringComparison.Ordinal);
                value = normalize?.Invoke(value) ?? value;
                text.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append('\n');
            }
        }
    }

    /// <summary>Commandes, scripts et chemins d'une action.</summary>
    internal static IEnumerable<string> Texts(PlanAction action) => Parts(action).OfType<string>();

    /// <summary>Étapes comparables d'un plan à l'autre : l'identifiant sans le numéro d'ordre, qui change dès qu'une étape s'ajoute.</summary>
    internal static string Name(string stepId) => Sequence().Replace(stepId, string.Empty);

    /// <summary>Fichiers et dossiers de l'ordinateur que lit une étape, hors du dossier de travail que la construction remplit elle-même.</summary>
    internal static IReadOnlyList<string> Inputs(PlanStep step, WorkspaceLayout layout) =>
        [.. step.Actions.SelectMany(a => a switch
            {
                CopyAction copy => [copy.Source],
                PowerShellAction script => script.Reads,
                LinuxScriptAction linux => linux.Script.Inputs.Select(i => i.HostPath),
                RunProcessAction { Arguments: { } arguments } => FileOption().Matches(arguments).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value),
                HostedAction hosted => hosted.Reads,
                _ => Enumerable.Empty<string>(),
            })
            .Where(p => WinPath.IsRooted(p) && !Working(layout).Any(f => WinPath.IsUnder(p, f)))
            .Select(WithItsFiles)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Un pilote donné par son .inf a ses autres fichiers à côté : son dossier compte en entier, sauf la racine d'un disque.</summary>
    internal static string WithItsFiles(string path) =>
        path.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) && WinPath.GetDirectoryName(path) is { Length: > 3 } folder ? folder : path;

    /// <summary>Réglages en texte, sans leurs secrets, pour <see cref="HostedAction.Definition"/>.</summary>
    internal static string Describe(object? settings) => JsonSerializer.Serialize(settings, WithoutSecrets);

    private static JsonSerializerOptions WithoutSecrets { get; } = new(NtlikeJson.CompactOptions) { Converters = { new SecretEraser() } };

    /// <summary>Dossiers que la construction écrit.</summary>
    private static string[] Working(WorkspaceLayout layout) =>
        [layout.MediaDirectory, layout.MountDirectory, layout.ScratchDirectory, layout.TempDirectory, layout.LogDirectory, layout.OutputDirectory];

    private static IEnumerable<string?> Parts(PlanAction? action) => action switch
    {
        null => [],
        RunProcessAction p => [p.FileName, p.Arguments, p.WorkingDirectory, p.AllowFailure.ToString(), string.Join(',', p.SuccessExitCodes)],
        PowerShellAction p => [p.Script],
        WriteTextFileAction f => [f.Path, f.Encoding.ToString(), f.Sensitive ? null : f.Content],
        CopyAction c => [c.Source, c.Destination, c.Recurse.ToString(), c.Overwrite.ToString()],
        CreateDirectoryAction d => [d.Path],
        DeletePathAction d => [d.Path, d.Recurse.ToString()],
        MessageAction m => [m.Message],
        ApplyRegistryAction r => r.Operations.Select(Text),
        DismPatternAction d => [d.ImagePath, d.ContinueOnItemError.ToString(), (d as DisableFeaturesAction)?.RemovePayload.ToString(), .. d.Patterns],
        HostedAction h => h.Definition,
        _ => [action.ToString()],
    };

    private static string Text(RegistryOperation operation)
    {
        var shown = operation;
        if (operation.HidesData)
        {
            shown = NtlikeJson.Clone(operation);
            shown.Data = null;
        }

        return NtlikeJson.Serialize(shown, indented: false);
    }

    private sealed class SecretEraser : JsonConverter<SecretValue>
    {
        public override SecretValue? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, SecretValue value, JsonSerializerOptions options) => writer.WriteStringValue(value.IsEmpty ? "vide" : "secret");
    }

    [GeneratedRegex(@":\d+\z", RegexOptions.CultureInvariant)]
    private static partial Regex Sequence();

    [GeneratedRegex("""/(?:PackagePath|Driver|LicensePath|DependencyPackagePath|CustomDataPath|Source|Apply-Unattend|Import-DefaultAppAssociations):(?:"([^"]+)"|([^\s"]+))""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FileOption();
}
