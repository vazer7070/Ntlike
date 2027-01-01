using System.Text.RegularExpressions;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Registry;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Tests.TestSupport;

/// <summary>Aides pour inspecter des étapes de plan.</summary>
public static class PlanAssert
{
    public static IEnumerable<PlanAction> Actions(this IEnumerable<PlanStep> steps) =>
        steps.SelectMany(s => s.Actions.Concat(s.Finally));

    public static IEnumerable<T> ActionsOf<T>(this IEnumerable<PlanStep> steps)
        where T : PlanAction => steps.Actions().OfType<T>();

    /// <summary>Lignes de commande complètes des processus (<c>fichier arguments</c>).</summary>
    public static IReadOnlyList<string> CommandLines(this IEnumerable<PlanStep> steps) =>
        steps.ActionsOf<RunProcessAction>().Select(a => a.FileName + " " + a.Arguments).ToList();

    /// <summary>Contenu du fichier écrit au chemin donné (insensible à la casse).</summary>
    public static WriteTextFileAction WrittenFile(this IEnumerable<PlanStep> steps, string path) =>
        steps.ActionsOf<WriteTextFileAction>().Single(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Vérifie les invariants communs : identifiants uniques et non vides, titres non vides, portées équilibrées, images enregistrées, ruches
    /// chargées avant d'être modifiées puis déchargées (voir <see cref="HivesAreBalanced"/>), scripts sans paramètres
    /// (voir <see cref="ScriptsTakeNoParameters"/>), messages courts (voir <see cref="ShortMessages"/>).
    /// </summary>
    public static void WellFormed(IReadOnlyCollection<PlanStep> steps, IEnumerable<ValidationIssue>? issues = null)
    {
        ShortMessages(issues ?? []);
        Assert.All(steps, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Id));
            Assert.False(string.IsNullOrWhiteSpace(s.Title));
        });
        Assert.Equal(steps.Count, steps.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count());

        var open = new Stack<PlanStep>();
        foreach (var step in steps)
        {
            if (step.OpensScope is not null)
            {
                open.Push(step);
            }

            if (step.Commits is { } saved)
            {
                // Une reprise refait l'étape d'ouverture et garde ce qui a été enregistré : elle ne doit pas remplacer l'image.
                Assert.True(open.Count > 0 && open.Peek().OpensScope!.ScopeId == saved.ScopeId, $"Image enregistrée hors de sa portée : {saved.ScopeId}");
                Assert.All(open.Peek().Actions, a => Assert.True(a is CreateDirectoryAction || (a is RunProcessAction { Arguments: var text } && text.StartsWith("/Mount-Image ", StringComparison.Ordinal)), $"{open.Peek().Id} ne fait pas que monter l'image"));
            }

            if (step.ClosesScope is { } closed)
            {
                Assert.True(open.Count > 0 && open.Peek().OpensScope!.ScopeId == closed.ScopeId, $"Portée fermée hors ordre : {closed.ScopeId}");
                open.Pop();
            }
        }

        // Une image est enregistrée, puis démontée : en une seule commande, un fichier resté ouvert ne laisserait aucun second essai.
        Assert.DoesNotContain(steps.CommandLines(), c => c.Contains("/Unmount-Image", StringComparison.OrdinalIgnoreCase) && c.Contains("/Commit", StringComparison.OrdinalIgnoreCase));

        HivesAreBalanced(steps);
        ScriptsTakeNoParameters(steps);
    }

    private static readonly Regex HereString = new(@"@(['""])\r?\n.*?\n\1@", RegexOptions.Singleline);

    private static readonly Regex RootParameters = new(@"^param\s*\(", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    /// <summary>
    /// L'exécution joue le script d'une action dans un bloc, après une autre instruction (<c>ScriptWarnings.Wrap</c>) : PowerShell y refuse des
    /// paramètres à la racine. La réparation du magasin que propose le contrôle d'une mise à jour est comprise.
    /// </summary>
    public static void ScriptsTakeNoParameters(IReadOnlyCollection<PlanStep> steps)
    {
        var repairs = steps.Actions().Select(a => a.Guard?.RepairFor(0x80073712)).OfType<PowerShellAction>();
        foreach (var action in steps.ActionsOf<PowerShellAction>().Concat(repairs).DistinctBy(a => a.Script, StringComparer.Ordinal))
        {
            Assert.False(RootParameters.IsMatch(HereString.Replace(action.Script, string.Empty)), "Script d'une action avec des paramètres : " + action.Description);
        }
    }

    private static readonly string[] WindowsNames = ["CopyProfile", "SkipRearm", "AutoLogon", "FirstLogonCommands", "ResetBase", "WillReboot"];

    /// <summary>
    /// Noms composés des propriétés du preset (<c>splitImage</c>, <c>SplitImage</c>), sauf ceux que Windows, DISM ou WDS
    /// emploient eux-mêmes.
    /// </summary>
    private static readonly Lazy<HashSet<string>> PropertyNames = new(() =>
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        Collect(typeof(Preset), names, []);
        names.ExceptWith(WindowsNames);
        return names;
    });

    /// <summary>
    /// Chaque message est une phrase d'une ligne, de 120 caractères au plus, qui nomme les réglages comme les pages : ni chemin ni
    /// nom de propriété du preset.
    /// </summary>
    public static void ShortMessages(IEnumerable<ValidationIssue> issues)
    {
        var refused = issues
            .Where(i => i.Message.Length is 0 or > 120 || i.Message.Contains('\n')
                || Regex.Matches(i.Message, @"(?<![\w\\.-])\w+(?![\w\\-])").Any(m => PropertyNames.Value.Contains(m.Value)))
            .Select(i => $"{i.Code} ({i.Message.Length}) : {i.Message}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.True(refused.Count == 0, string.Join('\n', refused));
    }

    private static void Collect(Type type, HashSet<string> names, HashSet<Type> seen)
    {
        if (type.Namespace?.StartsWith("Ntlike", StringComparison.Ordinal) != true || type.IsEnum || !seen.Add(type))
        {
            return;
        }

        foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            var json = System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(property.Name);
            if (json.Any(char.IsUpper))
            {
                names.Add(json);
                names.Add(property.Name);
            }

            foreach (var part in property.PropertyType.GetGenericArguments().Append(property.PropertyType))
            {
                Collect(part, names, seen);
            }
        }
    }

    /// <summary>
    /// Ruches hors ligne : <see cref="ApplyRegistryAction"/> et <see cref="UnhidePackagesAction"/> ne modifient que des ruches
    /// chargées (<c>reg load</c>) auparavant, et chaque étape décharge celles qu'elle a chargées : une reprise décharge toutes celles qu'elle trouve.
    /// </summary>
    public static void HivesAreBalanced(IEnumerable<PlanStep> steps)
    {
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps)
        {
            foreach (var action in step.Actions.Concat(step.Finally))
            {
                switch (action)
                {
                    case RunProcessAction process when RegCommands.LoadedMountKey(process) is { } mount:
                        Assert.True(loaded.Add(mount), $"Ruche déjà chargée : {mount} (étape {step.Id})");
                        break;
                    case RunProcessAction process when RegCommands.UnloadedMountKey(process) is { } mount:
                        loaded.Remove(mount);
                        break;
                    case ApplyRegistryAction registry:
                        Assert.All(registry.Operations, o => AssertLoaded(loaded, string.Join('\\', o.Key.Split('\\').Take(2)), step));
                        break;
                    case UnhidePackagesAction unhide:
                        var problem = CbsPackages.MountKeyProblem(unhide.SoftwareMountKey);
                        Assert.True(problem is null, $"{problem} (étape {step.Id})");
                        AssertLoaded(loaded, unhide.SoftwareMountKey, step);
                        break;
                }
            }

            Assert.True(loaded.Count == 0, $"Ruches jamais déchargées : {string.Join(", ", loaded)} (étape {step.Id})");
        }
    }

    private static void AssertLoaded(HashSet<string> loaded, string mount, PlanStep step) =>
        Assert.True(loaded.Contains(mount), $"Ruche modifiée sans avoir été chargée : {mount} (étape {step.Id})");
}
