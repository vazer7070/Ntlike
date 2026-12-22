using System.ComponentModel;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Ntlike.Cli.Planning;
using Ntlike.Cli.Reports;
using Ntlike.Core.Domain;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Unattend;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Ntlike.Cli.Commands.AnswerFiles;

/// <summary>
/// Génère le fichier de réponses Windows d'un preset, sans construire d'image. Le fichier est autonome : il ne contient
/// pas la commande de première ouverture de session de la post-installation, dont les scripts ne sont que dans une image
/// construite.
/// </summary>
internal sealed class UnattendGenerateCommand(IAnsiConsole console, ErrorConsole errors, PlanPreparer preparer) : AsyncCommand<UnattendGenerateCommand.Settings>
{
    internal sealed class Settings : PresetSourceSettings
    {
        [CommandOption("-o|--output <CHEMIN>")]
        [Description("Fichier à créer, ou dossier existant (nom habituel du scénario) ; un fichier existant est remplacé. Par défaut : sortie standard (la redirection « > » de Windows PowerShell 5.1 change l'encodage du fichier : préférez -o).")]
        public string? Output { get; set; }

        [CommandOption("--scenario <SCENARIO>")]
        [Description("Usage du fichier : media (autounattend.xml, racine du support), image (Windows\\Panther\\unattend.xml, dans l'image), sysprep (sysprep /unattend) ou wds (client WDS, sans identifiants). Par défaut : media, ou image si le preset intègre seulement le fichier à l'image.")]
        public string? Scenario { get; set; }

        [CommandOption("--architecture <ARCHITECTURE>")]
        [Description("Architecture de Windows : amd64, arm64 ou x86. Par défaut : celle du preset, de la source, sinon amd64.")]
        public string? Architecture { get; set; }

        [CommandOption("--build <NUMERO>")]
        [Description("Build de Windows (ex. 26100), pour les réglages propres à une version. Par défaut : celle de la source, si elle est lue.")]
        public int? Build { get; set; }

        [CommandOption("--no-secrets")]
        [Description("Remplace les secrets (mots de passe, clé de produit, blob de jonction) par des valeurs fictives, sans rien lire ni demander : relecture du fichier, qui n'est alors pas utilisable tel quel.")]
        public bool NoSecrets { get; set; }

        [CommandOption("--strict")]
        [Description("Les avertissements donnent aussi le code de sortie 3 (le fichier n'est pas écrit).")]
        public bool Strict { get; set; }

        protected override bool SourceRequired => false;

        public override ValidationResult Validate()
        {
            if (Scenario is not null && ParseScenario(Scenario) is null)
            {
                return ValidationResult.Error($"Scénario inconnu : « {Scenario} ». Valeurs : media, image, sysprep, wds.");
            }

            if (Architecture is not null && ParseArchitecture(Architecture) is null)
            {
                return ValidationResult.Error($"Architecture inconnue : « {Architecture} ». Valeurs : amd64, arm64, x86.");
            }

            if (Build is <= 0)
            {
                return ValidationResult.Error("La build de Windows est un nombre positif (ex. 26100).");
            }

            return Output is not null && string.IsNullOrWhiteSpace(Output)
                ? ValidationResult.Error("Le chemin de --output ne peut pas être vide.")
                : base.Validate();
        }
    }

    /// <summary>Clé fictive de <c>--no-secrets</c> (forme utilisée par la documentation de Microsoft).</summary>
    internal const string PlaceholderProductKey = "XXXXX-XXXXX-XXXXX-XXXXX-XXXXX";

    /// <summary>Blob fictif de <c>--no-secrets</c> : base64 valide, sans compte ordinateur.</summary>
    internal static readonly string PlaceholderBlob = Convert.ToBase64String(Encoding.Unicode.GetBytes("Blob de jonction non lu (ntlike unattend generate --no-secrets)"));

    /// <summary>Fichier prêt à être écrit.</summary>
    private sealed record AnswerFile(byte[] Bytes, bool ContainsSecrets, IReadOnlyList<string> Passes, bool Custom);

    internal static UnattendScenario? ParseScenario(string value) => value.Trim().ToLowerInvariant() switch
    {
        "media" => UnattendScenario.MediaInstall,
        "image" => UnattendScenario.ImageEmbedded,
        "sysprep" => UnattendScenario.Sysprep,
        "wds" => UnattendScenario.WdsClient,
        _ => null,
    };

    internal static ImageArchitecture? ParseArchitecture(string value) => value.Trim().ToLowerInvariant() switch
    {
        "amd64" or "x64" => ImageArchitecture.Amd64,
        "arm64" => ImageArchitecture.Arm64,
        "x86" => ImageArchitecture.X86,
        _ => null,
    };

    /// <summary>Nom habituel du fichier d'un scénario.</summary>
    internal static string DefaultFileName(UnattendScenario scenario) => scenario switch
    {
        UnattendScenario.MediaInstall => UnattendPlanner.MediaAnswerFileName,
        UnattendScenario.ImageEmbedded => "unattend.xml",
        UnattendScenario.Sysprep => "sysprep-unattend.xml",
        UnattendScenario.WdsClient => "wds-client-unattend.xml",
        _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
    };

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        // Sans --output, la sortie standard ne contient que le fichier : le reste va sur la sortie d'erreur.
        var messages = settings.Output is null ? errors.Console : console;
        var options = new PlanPreparationOptions(settings.NoSecrets ? SecretMode.Placeholder : SecretMode.Resolve, InspectSource: true, RequireInspection: false);
        var prepared = await preparer.PrepareContextAsync(settings, options, errors.ForPrompts(console), errors.Console.WriteNote, cancellationToken).ConfigureAwait(false);
        var unattend = prepared.Preset.Unattend;
        if (settings.Architecture is not null)
        {
            unattend.Architecture = ParseArchitecture(settings.Architecture);
        }

        if (settings.NoSecrets && !string.IsNullOrWhiteSpace(unattend.ProductKey))
        {
            unattend.ProductKey = PlaceholderProductKey;
        }

        var scenario = settings.Scenario is null
            ? unattend is { EmbedInImage: true, WriteToMedia: false } ? UnattendScenario.ImageEmbedded : UnattendScenario.MediaInstall
            : ParseScenario(settings.Scenario)!.Value;
        var planContext = prepared.CreatePlanContext();
        var document = string.IsNullOrWhiteSpace(unattend.CustomAnswerFile) || scenario == UnattendScenario.WdsClient
            ? Generate(prepared, planContext, scenario, settings)
            : ReadCustomFile(prepared, planContext, scenario);
        cancellationToken.ThrowIfCancellationRequested();

        var masker = prepared.Secrets.CreateMasker();
        foreach (var note in prepared.Notes)
        {
            messages.WriteNote(note);
        }

        var issues = prepared.Loaded.Issues.Concat(planContext.Issues).Distinct().ToList();
        IssueReport.Write(messages, issues, masker);
        var exitCode = IssueReport.ExitCode(issues, settings.Strict);
        if (exitCode != ExitCodes.Success || document is null)
        {
            errors.Console.WriteError($"fichier de réponses non produit : {IssueCounts.Of(issues).Describe()}.");
            return exitCode == ExitCodes.Success ? ExitCodes.ValidationFailed : exitCode;
        }

        if (settings.Output is null)
        {
            if (document.Custom)
            {
                throw new CliException(
                    ExitCodes.InvalidArguments,
                    "Ce preset utilise un fichier de réponses personnalisé (unattend.customAnswerFile), dont l'encodage doit être conservé.",
                    "Indiquez -o pour en obtenir la copie exacte.");
            }

            console.WriteRaw(Encoding.ASCII.GetString(document.Bytes));
        }
        else
        {
            var target = HostPaths.ToAbsolute(settings.Output);
            var path = OutputFiles.WriteBytes(
                Directory.Exists(target) || Path.EndsInDirectorySeparator(settings.Output.Trim()) ? Path.Combine(target, DefaultFileName(scenario)) : target,
                document.Bytes,
                document.ContainsSecrets);
            messages.WriteMarkupLine($"[green]Fichier de réponses écrit :[/] {path}");
        }

        WriteAdvice(messages, prepared.Preset, scenario, document, settings);
        return ExitCodes.Success;
    }

    /// <summary>Fichier généré à partir des réglages du preset.</summary>
    private static AnswerFile Generate(PreparedContext prepared, PlanContext context, UnattendScenario scenario, Settings settings)
    {
        var preset = prepared.Preset;
        var known = prepared.Request.KnownImages.Count > 0;
        var media = known && scenario == UnattendScenario.MediaInstall ? UnattendPlanner.SelectMediaEdition(context) : null;
        var edition = media is not null ? media.Info : PlanBuilder.ResolveEditions(prepared.Request).FirstOrDefault().Info;
        var wds = preset.Deployment.Wds;
        var blob = ReadBlob(prepared, context, out var blobReported);
        var document = new UnattendGenerator().GenerateDocument(new UnattendRequest
        {
            Scenario = scenario,
            Options = preset.Unattend,
            Domain = preset.Domain,
            Architecture = edition is { Architecture: not ImageArchitecture.Unknown } ? edition.Architecture : ImageArchitecture.Amd64,
            Build = settings.Build ?? edition?.Build,
            TargetImage = settings.Build is null ? edition : null,
            Secrets = context.Secrets,
            OfflineDomainBlob = blob,
            InstallImageIndex = media?.FinalIndex,
            UseResolvedEdition = media is not null,

            // Jamais d'identifiants : le fichier du client WDS est lisible sans authentification (CVE-2026-0386).
            Wds = scenario != UnattendScenario.WdsClient ? null : new WdsClientSettings
            {
                ImageGroup = wds.ImageGroup?.Trim() ?? string.Empty,
                ImageName = string.IsNullOrWhiteSpace(wds.InstallImageName) ? preset.Name : wds.InstallImageName.Trim(),
            },
        });
        context.Issues.AddRange(document.Issues.Where(i => !blobReported || i.Code != DomainIssueCodes.BlobNotProvided));
        return new AnswerFile(document.GetBytes(), document.ContainsSecrets, document.Passes, Custom: false);
    }

    /// <summary>Fichier personnalisé du preset, vérifié puis repris tel quel ; null s'il est inutilisable (problème signalé).</summary>
    private static AnswerFile? ReadCustomFile(PreparedContext prepared, PlanContext context, UnattendScenario scenario)
    {
        const string property = "unattend.customAnswerFile";
        var source = context.ExpandTokens(prepared.Preset.Unattend.CustomAnswerFile!.Trim());
        if (ReadInput(prepared, context, source, "Fichier de réponses personnalisé", UnattendIssueCodes.CustomFileMissing, property) is not { } bytes)
        {
            return null;
        }

        if (UnattendPlanner.CheckCustomAnswerFile(bytes, out var hasWindowsPE) is { } error)
        {
            context.AddIssue(IssueSeverity.Error, UnattendIssueCodes.CustomFileInvalid, $"Fichier de réponses personnalisé invalide ({Display(source)}) : {error}.", property);
            return null;
        }

        if (scenario == UnattendScenario.MediaInstall && !hasWindowsPE)
        {
            context.Warn(UnattendIssueCodes.CustomFileWithoutWindowsPE, "Le fichier de réponses personnalisé ne contient pas de passe windowsPE : placé à la racine du support, il n'est pas reporté dans Windows\\Panther.", property);
        }

        context.AddIssue(IssueSeverity.Info, UnattendIssueCodes.CustomFileIgnoresSettings, "Fichier de réponses personnalisé : il est copié tel quel, les autres réglages Unattend du preset ne sont pas appliqués.", property);
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XDocument.Load(reader).Root!;
        var passes = root.Elements().Select(e => (string?)e.Attribute("pass")).OfType<string>().Distinct().ToList();
        return new AnswerFile(bytes, root.Descendants().Any(IsCredential), passes, Custom: true);
    }

    /// <summary>Élément qui porte un mot de passe, une clé de produit ou un blob de jonction.</summary>
    private static bool IsCredential(XElement element) =>
        element.Name.LocalName is "Password" or "AdministratorPassword" or "AccountData" or "ProductKey" && !string.IsNullOrWhiteSpace(element.Value);

    /// <summary>Blob de jonction hors ligne à insérer dans le fichier, quand le domaine utilise cette méthode.</summary>
    private static string? ReadBlob(PreparedContext prepared, PlanContext context, out bool reported)
    {
        const string property = "domain.offlineBlobFile";
        reported = false;
        var domain = prepared.Preset.Domain;
        if (domain.Mode != DomainJoinMode.OfflineBlob || domain.BlobMethod != OfflineBlobMethod.Unattend || string.IsNullOrWhiteSpace(domain.OfflineBlobFile))
        {
            return null;
        }

        if (prepared.Secrets.Mode == SecretMode.Placeholder)
        {
            return PlaceholderBlob;
        }

        var path = context.ExpandTokens(domain.OfflineBlobFile.Trim());
        if (ReadInput(prepared, context, path, "Fichier de jonction hors ligne", DomainIssueCodes.BlobFileNotFound, property) is not { } bytes)
        {
            reported = true;
            return null;
        }

        var content = OfflineDomainBlob.Read(bytes);
        if (!content.IsValid)
        {
            reported = true;
            context.AddIssue(IssueSeverity.Error, DomainIssueCodes.BlobInvalid, $"Fichier de jonction hors ligne invalide ({Display(path)}) : {content.Error}.", property);
        }

        return content.Blob;
    }

    private static byte[]? ReadInput(PreparedContext prepared, PlanContext context, string path, string label, string code, string property)
    {
        if (prepared.Inputs.TryReadBytes(path) is { } bytes)
        {
            return bytes;
        }

        var unreachable = prepared.Inputs.UnverifiablePaths.Contains(WinPath.Normalize(path), StringComparer.OrdinalIgnoreCase);
        context.AddIssue(
            IssueSeverity.Error,
            code,
            unreachable
                ? $"{label} inaccessible depuis ce système : {path}. Utilisez un chemin relatif au preset ({{preset}})."
                : $"{label} introuvable : {Display(path)}.",
            property);
        return null;
    }

    /// <summary>Chemin tel que l'utilisateur le connaît sur cet ordinateur (le moteur manipule des chemins Windows).</summary>
    private static string Display(string path) => HostPaths.ToLocal(path) ?? path;

    private static void WriteAdvice(IAnsiConsole messages, Preset preset, UnattendScenario scenario, AnswerFile document, Settings settings)
    {
        messages.WriteNote($"Passes : {string.Join(", ", document.Passes)}.");
        messages.WriteNote(scenario switch
        {
            UnattendScenario.MediaInstall => "Emplacement : racine de la clé USB ou de l'ISO d'installation, sous le nom autounattend.xml.",
            UnattendScenario.ImageEmbedded => "Emplacement : Windows\\Panther\\unattend.xml, dans l'image montée.",
            UnattendScenario.Sysprep => "Utilisation, sur le poste de référence : sysprep.exe /generalize /oobe /shutdown /unattend:<fichier>.",
            _ => "Publication sur le serveur WDS : « ntlike wds scripts » produit le script correspondant. Le fichier ne contient jamais d'identifiants (CVE-2026-0386).",
        });
        if (!preset.Unattend.Enabled && scenario != UnattendScenario.WdsClient)
        {
            messages.WriteNote("Le fichier de réponses n'est pas activé dans ce preset (unattend.enabled) : « ntlike build » ne l'écrira pas.");
        }

        if (scenario != UnattendScenario.WdsClient && PresetSummary.Describe(preset).Any(s => s.Id == "postSetup" || (s.Id == "domain" && preset.Domain.Mode == DomainJoinMode.PostSetup)))
        {
            messages.WriteNote("Les actions de post-installation du preset (logiciels, scripts, jonction après l'installation) ne sont pas dans ce fichier : « ntlike build » les ajoute à l'image.");
        }

        if (document.ContainsSecrets)
        {
            // Un fichier personnalisé est repris tel quel : --no-secrets n'y change rien.
            messages.WriteWarning(settings.NoSecrets && !document.Custom
                ? "les secrets sont remplacés par des valeurs fictives : ce fichier n'est pas utilisable tel quel."
                : "ce fichier contient des secrets (mots de passe, clé de produit ou blob de jonction), au mieux encodés mais jamais chiffrés : protégez-le et supprimez-le après l'installation.");
        }
    }
}
