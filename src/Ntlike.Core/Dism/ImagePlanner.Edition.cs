using System.Text.RegularExpressions;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Unattend;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Dism;

/// <summary>Édition et clé de produit de l'image installée (<c>settings.edition</c>, <c>settings.productKey</c>).</summary>
public static partial class ImagePlanner
{
    /// <summary>Identifiant d'édition mal formé (erreur).</summary>
    public const string EditionInvalid = "NTL-DISM-060";

    /// <summary>Clé de produit mal formée (erreur).</summary>
    public const string ProductKeyInvalid = "NTL-DISM-061";

    /// <summary>Conversion d'une édition d'évaluation sans clé de produit connue (erreur).</summary>
    public const string EvaluationKeyMissing = "NTL-DISM-062";

    /// <summary>
    /// Change l'édition de l'image montée (<c>/Set-Edition</c>, vérifié avec <c>/Get-TargetEditions</c>) puis écrit la clé de
    /// produit. À appeler juste après le montage : les paquets de la nouvelle édition sont ainsi en place avant les autres
    /// modifications, et <see cref="PlanContext.Target"/> décrit ensuite la nouvelle édition. Une édition d'évaluation de Windows
    /// Server ne se convertit qu'en ligne : un extrait de post-installation s'en charge et demande un redémarrage.
    /// </summary>
    public static IEnumerable<PlanStep> SetEdition(PlanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = context.Preset.Settings;
        if (context.Target is not { Kind: ImageTargetKind.Install } target || settings is null)
        {
            return [];
        }

        var actions = new List<PlanAction>();
        var cleanup = new List<PlanAction>();
        var key = ReadProductKey(context, settings.ProductKey);
        var edition = settings.Edition?.Trim();
        if (!string.IsNullOrEmpty(edition))
        {
            if (!EditionIdRegex().IsMatch(edition))
            {
                context.AddOnce(IssueSeverity.Error, EditionInvalid, $"Édition invalide : {ShortText.Quote(edition)} (identifiant attendu, ex. Professional).", "settings.edition");
                return [];
            }

            var current = target.Info?.EditionId;
            if (IsEvaluationServer(current) && !edition.Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                ConvertEvaluation(context, edition, key);
                return [];
            }

            if (!edition.Equals(current, StringComparison.OrdinalIgnoreCase))
            {
                actions.Add(DismScript(
                    context,
                    $"Convertir l'image en {edition}",
                    "changement d'édition",
                    Template("SetEdition.ps1"),
                    ("NtlMount", target.MountDirectory),
                    ("NtlScratch", context.Layout.ScratchDirectory),
                    ("NtlEdition", edition)));
                context.Target = WithEdition(target, edition);
            }
        }

        if (key is not null)
        {
            if (ProductKeyCatalog.FindByKey(key) is not null)
            {
                actions.Add(DismCommand.Create(context, DismArgs.SetProductKey(DismImageRef.Offline(target.MountDirectory), key), "Écrire la clé de produit", servicing: true));
            }
            else
            {
                // Clé propre à l'organisation : jamais sur une ligne de commande ni dans un journal.
                var file = context.TempPath("product-key.txt");
                cleanup.Add(new DeletePathAction(file) { Description = "Supprimer la clé temporaire", IgnoreMissing = true });
                actions.Add(new WriteTextFileAction(file, key) { Description = "Clé de produit temporaire", Encoding = TextFileEncoding.Ascii, Sensitive = true });
                actions.Add(DismScript(
                    context,
                    "Écrire la clé de produit",
                    "clé de produit de l'image",
                    Template("SetProductKey.ps1"),
                    ("NtlMount", target.MountDirectory),
                    ("NtlScratch", context.Layout.ScratchDirectory),
                    ("NtlKeyFile", file)));
            }
        }

        return actions.Count == 0
            ? []
            :
            [
                new PlanStep
                {
                    Id = context.StepId("edition"),
                    Title = "Édition et clé de produit",
                    Phase = PlanPhase.Settings,
                    TargetLabel = target.Label,
                    IsLongRunning = true,
                    Actions = actions,
                    Finally = cleanup,
                },
            ];
    }

    /// <summary>Vrai pour une édition d'évaluation de Windows Server (<c>ServerStandardEval</c>, <c>ServerDatacenterEval</c>…).</summary>
    public static bool IsEvaluationServer(string? editionId) =>
        editionId is not null
        && editionId.StartsWith("Server", StringComparison.OrdinalIgnoreCase)
        && editionId.Contains("Eval", StringComparison.OrdinalIgnoreCase);

    private static string? ReadProductKey(PlanContext context, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (UnattendValidation.CheckProductKey(raw) is not null)
        {
            context.AddOnce(IssueSeverity.Error, ProductKeyInvalid, "Clé de produit invalide : XXXXX-XXXXX-XXXXX-XXXXX-XXXXX attendu.", "settings.productKey");
            return null;
        }

        return UnattendValidation.NormalizeProductKey(raw);
    }

    private static void ConvertEvaluation(PlanContext context, string edition, string? key)
    {
        key ??= ProductKeyCatalog.FindGvlk(edition, context.Target!.Build ?? context.Target.Info?.Build)?.Key;
        if (key is null)
        {
            context.AddOnce(
                IssueSeverity.Error,
                EvaluationKeyMissing,
                $"Convertir cette évaluation en {ShortText.Cut(edition, 40)} demande une clé de produit.",
                "settings.productKey",
                "Windows Server d'évaluation se convertit sur le poste, avec une clé de l'édition voulue.");
            return;
        }

        context.Contributions.RebootRequired = true;
        context.Contributions.SetupCompleteHooks.Add(new PostSetupHook
        {
            Label = $"Conversion de l'évaluation en {edition}",
            Stage = PostSetupHookStage.Final,
            Order = 900,
            ContinueOnError = true,
            ContainsSecret = ProductKeyCatalog.FindByKey(key) is null,
            Secrets = [key],
            PowerShell = MediaScripts.ToCrLf(
                "$ntlEdition = " + MediaScripts.Literal(edition) + "\n"
                + "$ntlCurrent = (Get-ItemProperty -LiteralPath 'HKLM:\\SOFTWARE\\Microsoft\\Windows NT\\CurrentVersion').EditionID\n"
                + "if ($ntlCurrent -eq $ntlEdition) {\n"
                + "    Write-NtlikeLog -Message ('Édition déjà en place : ' + $ntlCurrent)\n"
                + "}\n"
                + "else {\n"
                + "    $ntlArguments = '/online /Set-Edition:' + $ntlEdition + " + MediaScripts.Literal(" /ProductKey:") + " + " + MediaScripts.Literal(key) + " + " + MediaScripts.Literal(" /AcceptEula /Quiet /NoRestart") + "\n"
                + "    $null = Invoke-NtlikeProcess -FilePath (Join-Path $env:SystemRoot 'System32\\dism.exe') -ArgumentList $ntlArguments -SuccessExitCodes 0, 3010 -TimeoutMinutes 90\n"
                + "    Request-NtlikeReboot -Reason ('conversion en ' + $ntlEdition)\n"
                + "}\n"),
        });
    }

    private static ImageTarget WithEdition(ImageTarget target, string edition)
    {
        var source = target.Info;
        return new ImageTarget
        {
            Kind = target.Kind,
            ImageFile = target.ImageFile,
            Index = target.Index,
            MountDirectory = target.MountDirectory,
            Name = target.Name,
            Architecture = target.Architecture,
            Build = target.Build,
            AlreadyMounted = target.AlreadyMounted,
            SharedImageFile = target.SharedImageFile,
            Info = source is null
                ? null
                : new WimImageInfo
                {
                    Index = source.Index,
                    Name = source.Name,
                    Description = source.Description,
                    SizeBytes = source.SizeBytes,
                    Architecture = source.Architecture,
                    Version = source.Version,
                    Build = source.Build,
                    InstalledBuild = source.InstalledBuild,
                    ServicePackBuild = source.ServicePackBuild,
                    ServicePackLevel = source.ServicePackLevel,
                    EditionId = edition,
                    InstallationType = source.InstallationType,
                    ProductType = source.ProductType,
                    ProductSuite = source.ProductSuite,
                    SystemRoot = source.SystemRoot,
                    Hal = source.Hal,
                    Languages = source.Languages,
                    DefaultLanguage = source.DefaultLanguage,
                    HasDetails = source.HasDetails,
                },
        };
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9]{1,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex EditionIdRegex();
}
