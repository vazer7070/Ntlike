using System.Globalization;
using Ntlike.Core.Files;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Linux.Scripts;

/// <summary>Scripts de l'utilisateur (<c>linux.scripts</c>), à chaque moment de la vie d'une image.</summary>
public sealed class LinuxScriptModule : LinuxModule
{
    private const string SecretMark = "{secret}";

    public override string Section => "scripts";

    public override IEnumerable<string> Describe(LinuxOptions options) => LinuxModules.Count(options.Scripts.Items.Count(i => i.Enabled), "script", "scripts");

    public override string? DescribeSecret(LinuxOptions options, string path)
    {
        for (var i = 0; i < options.Scripts.Items.Count; i++)
        {
            if (path.StartsWith(PresetPath.Index("linux.scripts.items", i) + ".", StringComparison.Ordinal))
            {
                return $"Arguments secrets du script « {Name(options.Scripts.Items[i], i)} »";
            }
        }

        return null;
    }

    public override void Check(LinuxCheckContext context)
    {
        for (var i = 0; i < context.Options.Scripts.Items.Count; i++)
        {
            var item = context.Options.Scripts.Items[i];
            if (!item.Enabled)
            {
                continue;
            }

            var path = PresetPath.Index("linux.scripts.items", i);
            var name = Name(item, i);
            if (string.IsNullOrWhiteSpace(item.Content) && string.IsNullOrWhiteSpace(item.Path))
            {
                context.Error("NTL-LSCR-101", path + ".path", $"Script « {name} » vide.");
            }

            if (LinuxArguments.Split(item.Arguments) is null)
            {
                context.Error("NTL-LSCR-102", path + ".arguments", $"Script « {name} » : guillemet non fermé dans les arguments.");
            }

            if (item.SecretArguments is not null && item.Moment == LinuxScriptMoment.FirstLogin)
            {
                context.Warn("NTL-LSCR-103", path + ".secretArguments", $"Script « {name} » : secret lisible par chaque utilisateur du poste.", "Il reste aussi dans l'image et sur le support qu'elle produit.");
            }

            if (item.Conditions is not null && item.Moment is not (LinuxScriptMoment.Install or LinuxScriptMoment.FirstBoot))
            {
                context.Warn("NTL-LSCR-104", path + ".conditions", $"Script « {name} » : conditions sans effet à ce moment.", "Elles sont évaluées sur le poste, à la fin de l'installation ou au premier démarrage.");
            }

            if (item.Conditions is { MinimumBuild: not null } or { MaximumBuild: not null })
            {
                context.Warn("NTL-LSCR-110", path + ".conditions", $"Script « {name} » : condition sur le numéro de build ignorée, propre à Windows.");
            }

            if (item.RestartAfter != RestartBehavior.AtEnd && item.Moment != LinuxScriptMoment.FirstBoot)
            {
                context.Warn("NTL-LSCR-105", path + ".restartAfter", $"Script « {name} » : redémarrage sans effet à ce moment.", "Seul le premier démarrage peut être suivi d'un autre.");
            }

            if (item.TimeoutMinutes < 0)
            {
                context.Error("NTL-LSCR-106", path + ".timeoutMinutes", $"Script « {name} » : délai négatif.");
            }

            if (item.Moment == LinuxScriptMoment.Build && context.Image is { } image && !HasRoot(image))
            {
                context.Warn("NTL-LSCR-107", path + ".moment", $"Script « {name} » non exécuté : l'image n'a pas de système racine.");
            }

            for (var c = 0; c < item.SuccessExitCodes.Count; c++)
            {
                if (item.SuccessExitCodes[c] is < 0 or > 255 and not (3010 or 1641))
                {
                    context.Error("NTL-LSCR-108", PresetPath.Index(path + ".successExitCodes", c), $"Script « {name} » : code {item.SuccessExitCodes[c]} impossible.", "Un code de sortie va de 0 à 255.");
                }
            }

            if (item.SecretArguments is null && item.Arguments?.Contains(SecretMark, StringComparison.Ordinal) == true)
            {
                context.Warn("NTL-LSCR-109", path + ".arguments", $"Script « {name} » : « {SecretMark} » sans arguments secrets.");
            }
        }
    }

    public override IEnumerable<LinuxStep> Plan(LinuxPlanContext context)
    {
        var login = new List<(string Body, LinuxInput? Input, string Line)>();
        var loginSecrets = new Dictionary<string, string>(StringComparer.Ordinal);
        var loginSecretNames = new List<string>();
        for (var i = 0; i < context.Options.Scripts.Items.Count; i++)
        {
            var item = context.Options.Scripts.Items[i];
            if (!item.Enabled || (item.Moment == LinuxScriptMoment.Build && !HasRoot(context.Image)))
            {
                continue;
            }

            var number = (i + 1).ToString("D2", CultureInfo.InvariantCulture);
            var name = Name(item, i);
            var (source, input) = Source(context, item, i, number);
            var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
            var arguments = Arguments(context, item, i, item.Moment == LinuxScriptMoment.FirstLogin ? $"SECRET_{number}_" : "SECRET_", secrets);
            var codes = string.Join(' ', (item.SuccessExitCodes.Count == 0 ? [0] : item.SuccessExitCodes).Select(c => (c & 0xFF).ToString(CultureInfo.InvariantCulture)).Distinct());
            var minutes = item.TimeoutMinutes.ToString(CultureInfo.InvariantCulture);
            var file = number + "-" + FileName(item);
            var line = (item.Content is { Length: > 0 } ? "Texte du preset" : item.Path) + (string.IsNullOrWhiteSpace(item.Arguments) ? string.Empty : " " + item.Arguments.ReplaceLineEndings(" "));
            if (item.Moment == LinuxScriptMoment.FirstLogin)
            {
                login.Add(($"{source}\nntl_script_login {LinuxShell.Quote(file)} {minutes} '{codes}' '{(item.ContinueOnError ? "1" : string.Empty)}'{arguments}", input, $"{name} : {line}"));
                if (secrets.Count > 0)
                {
                    loginSecretNames.Add($"Script « {name} »");
                }

                foreach (var (variable, value) in secrets)
                {
                    loginSecrets.Add(variable, value);
                }

                continue;
            }

            yield return new LinuxStep
            {
                Name = "script-" + number,
                Title = $"Script « {name} »",
                Phase = PlanPhase.Commands,
                Place = item.Moment == LinuxScriptMoment.Build ? LinuxPlace.Host : LinuxPlace.Root,
                Moment = item.Moment switch
                {
                    LinuxScriptMoment.Install => LinuxMoment.Install,
                    LinuxScriptMoment.FirstBoot => LinuxMoment.FirstBoot,
                    _ => LinuxMoment.Image,
                },
                Stage = item.Moment == LinuxScriptMoment.ImageStart ? LinuxStage.Start : LinuxStage.Scripts,
                Body = $"{source}\n{(arguments.Contains("${NTL_WORDS[@]}", StringComparison.Ordinal) ? "ntl_script_words \"$SECRET_1\"\n" : string.Empty)}ntl_script_run {LinuxShell.Quote(file)} {minutes} '{codes}'{arguments}",
                Lines = [line],
                Effect = item.Content is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text)
                    ? new UserProgramEffect(name, "script Linux", text, IsFile: false, item.Arguments)
                    : new UserProgramEffect(name, "script Linux", item.Path ?? string.Empty, IsFile: true, item.Arguments),
                Inputs = input is null ? [] : [input],
                Secrets = secrets,
                NeedsNetwork = item.NeedsNetwork,
                ContinueOnError = item.ContinueOnError,
                IsLongRunning = true,
                Conditions = item.Moment is LinuxScriptMoment.Install or LinuxScriptMoment.FirstBoot ? item.Conditions : null,
                Restart = item.Moment == LinuxScriptMoment.FirstBoot ? item.RestartAfter : RestartBehavior.AtEnd,
            };
        }

        if (login.Count > 0)
        {
            yield return new LinuxStep
            {
                Name = "scripts-first-login",
                Title = "Scripts de la première session",
                Phase = PlanPhase.Commands,
                Stage = LinuxStage.Scripts,
                Body = string.Join('\n', login.Select(l => l.Body).Append("ntl_script_login_enable")),
                Lines = login.Select(l => l.Line).ToList(),
                Inputs = login.Select(l => l.Input).OfType<LinuxInput>().ToList(),
                Secrets = loginSecrets,
                SecretNames = loginSecretNames,
            };
        }
    }

    /// <summary>L'image contient un système racine, ouvert pendant la construction.</summary>
    private static bool HasRoot(LinuxImageInfo image) => image.Kind is not (LinuxImageKind.DebianInstaller or LinuxImageKind.Anaconda or LinuxImageKind.SuseInstaller);

    private static string Name(LinuxScriptItem item, int index) => string.IsNullOrWhiteSpace(item.Name) ? (index + 1).ToString(CultureInfo.InvariantCulture) : item.Name;

    /// <summary>Nom du fichier exécuté : celui du script, réduit aux caractères sûrs.</summary>
    private static string FileName(LinuxScriptItem item)
    {
        var name = string.IsNullOrWhiteSpace(item.Content) && item.Path is { Length: > 0 } path ? path[(path.LastIndexOfAny(['/', '\\']) + 1)..] : item.Name;
        var safe = string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-')).Trim('-');
        return safe.Length == 0 ? "script" : safe[..Math.Min(safe.Length, 60)];
    }

    private static (string Body, LinuxInput? Input) Source(LinuxPlanContext context, LinuxScriptItem item, int index, string number)
    {
        if (!string.IsNullOrWhiteSpace(item.Content))
        {
            return ($"ntl_script_text {number} {LinuxShell.Quote(item.Content.Replace("\r\n", "\n", StringComparison.Ordinal))}", null);
        }

        var path = context.HostPath(item.Path ?? string.Empty);
        if (context.IsFirstTarget && HostInputs.IsMissing(context.Common, path))
        {
            context.Common.AddIssue(IssueSeverity.Error, "NTL-LSCR-001", $"Introuvable : {path}", PresetPath.Index("linux.scripts.items", index) + ".path");
        }

        return ($"NTL_SOURCE=$NTL_DIR/inputs/script-{number}", new LinuxInput("script-" + number, path));
    }

    /// <summary>Arguments en mots bash ; un secret n'y est que le nom d'une variable reçue par l'entrée standard.</summary>
    /// <param name="prefix">Début du nom des variables : les scripts de première session partagent une étape.</param>
    private static string Arguments(LinuxPlanContext context, LinuxScriptItem item, int index, string prefix, Dictionary<string, string> secrets)
    {
        var words = (LinuxArguments.Split(item.Arguments) ?? []).ToList();
        if (item.SecretArguments is null)
        {
            return string.Concat(words.Select(w => " " + LinuxShell.Quote(w)));
        }

        var secret = context.Secret(item.SecretArguments, $"Script « {Name(item, index)} »", PresetPath.Index("linux.scripts.items", index) + ".secretArguments") ?? string.Empty;
        if (words.Any(w => w.Contains(SecretMark, StringComparison.Ordinal)))
        {
            secrets[prefix + "1"] = secret;
            return string.Concat(words.Select(w => " " + string.Join($"\"${prefix}1\"", w.Split(SecretMark).Select(LinuxShell.Quote))));
        }

        if (context.Common.Secrets.IsPlaceholder(secret))
        {
            // Secret encore inconnu : l'étape le découpe elle-même.
            secrets["SECRET_1"] = secret;
            return string.Concat(words.Select(w => " " + LinuxShell.Quote(w))) + " \"${NTL_WORDS[@]}\"";
        }

        var added = LinuxArguments.Split(secret) ?? [secret];
        for (var i = 0; i < added.Count; i++)
        {
            secrets[string.Create(CultureInfo.InvariantCulture, $"{prefix}{i + 1}")] = added[i];
        }

        return string.Concat(words.Select(w => " " + LinuxShell.Quote(w)).Concat(secrets.Keys.Select(k => $" \"${k}\"")));
    }
}
