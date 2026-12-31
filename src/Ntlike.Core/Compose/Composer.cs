using System.Globalization;
using Ntlike.Core.Downloads;
using Ntlike.Core.Downloads.Updates;
using Ntlike.Core.Execution;
using Ntlike.Core.Files;
using Ntlike.Core.Imaging;
using Ntlike.Core.Languages.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;
using Ntlike.Core.Security;
using Ntlike.Core.Trials;
using Ntlike.Core.Updates;
using Ntlike.Core.Utilities;
using Ntlike.Core.Validation;

namespace Ntlike.Core.Compose;

/// <summary>
/// Fait une image à jour en une demande : support de l'éditeur, mises à jour, langues, preset, contrôle, essai, publication. L'image précédente
/// reste en place tant que la nouvelle n'a pas tout réussi.
/// </summary>
/// <param name="services">Services de l'ordinateur.</param>
/// <param name="workspace">Espace de travail.</param>
public sealed class Composer(ComposeServices services, string workspace)
{
    /// <summary>Débit supposé pour répartir l'avancement ; il n'est jamais affiché.</summary>
    private const double AssumedRate = 10_000_000;

    private readonly CompositionSources _sources = new(services);
    private readonly CompositionCheck _check = new(services);
    private readonly BuildJournals _journals = new(services.Files);
    private readonly string _root = new WorkspaceLayout(workspace).Root;

    /// <summary>Compositions gardées dans l'espace de travail.</summary>
    public CompositionStore Store { get; } = new(workspace);

    /// <summary>Langue de l'image du disque d'une composition qui n'en demande pas ; null si elle en demande une, ou si l'image n'est pas lue.</summary>
    public static string? SourceLanguage(Composition composition)
    {
        ArgumentNullException.ThrowIfNull(composition);
        if (composition.System != PresetSystem.Windows || composition.Language is not null)
        {
            return null;
        }

        try
        {
            var images = WindowsImageReader.ReadEditions(LocalPathFileSystem.PathForThisComputer(composition.Source!.Trim().Trim('"')));
            return images.Select(i => i.DefaultLanguage ?? i.Languages.FirstOrDefault()).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Ce qui a changé chez l'éditeur, ce qu'il faut télécharger et ce que la construction demande. Rien n'est écrit, sauf le cache des catalogues.</summary>
    /// <param name="composition">Composition, gardée ou non.</param>
    /// <param name="refresh">Relit les catalogues même s'ils viennent d'être lus.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <returns>Aperçu ; ses erreurs disent ce qui empêche la construction.</returns>
    public async Task<CompositionLook> LookAsync(Composition composition, bool refresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(composition);
        try
        {
            var look = (await PrepareAsync(composition, refresh, compares: true, cancellationToken).ConfigureAwait(false)).Look;
            if (look.IsNeeded && FolderIssue(composition, Store.Find(composition.Name)?.State ?? new CompositionState()) is { } occupied)
            {
                look = look with { Issues = [.. look.Issues, occupied] };
            }

            return look.IsNeeded && await TrialIssueAsync(composition, withoutTrial: false, cancellationToken).ConfigureAwait(false) is { } issue ? look with { Issues = [.. look.Issues, issue] } : look;
        }
        catch (CompositionException ex)
        {
            return new CompositionLook { Issues = [ex.Issue] };
        }
    }

    /// <summary>Construit une composition gardée, ou ne fait rien si son image est à jour et que <see cref="ComposeOptions.IfNewer"/> est demandé.</summary>
    /// <param name="composition">Composition ; son état est lu et gardé dans <see cref="Store"/>.</param>
    /// <param name="secrets">Secrets du preset.</param>
    /// <param name="options">Réglages.</param>
    /// <param name="cancellationToken">Annulation : ce qui est reçu et ce qui est fini est gardé, la prochaine demande reprend.</param>
    public async Task<CompositionOutcome> BuildAsync(Composition composition, ISecretResolver secrets, ComposeOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentNullException.ThrowIfNull(secrets);
        options ??= new ComposeOptions();
        using var held = options.WhatIf ? null : Store.TryLock(composition.Name);
        if (held is null && !options.WhatIf)
        {
            return new CompositionOutcome(CompositionOutcomeState.Busy) { Error = "Cette composition est déjà en cours de construction." };
        }

        var kept = Store.Find(composition.Name)?.State ?? new CompositionState();
        CompositionOutcome outcome;
        try
        {
            outcome = await RunAsync(composition, kept, secrets, options, cancellationToken).ConfigureAwait(false);
        }
        catch (CompositionException ex)
        {
            outcome = new CompositionOutcome(ex.State) { Error = ex.Message, Detail = ex.Issue.Detail, Issues = [ex.Issue] };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = new CompositionOutcome(CompositionOutcomeState.Cancelled) { Error = "Demande annulée." };
        }
        catch (Exception ex) when (ex is DownloadException or IOException or UnauthorizedAccessException)
        {
            outcome = new CompositionOutcome(ex is DownloadException ? CompositionOutcomeState.Unreachable : CompositionOutcomeState.Failed) { Error = ex.Message };
        }

        var last = Store.Find(composition.Name)?.State ?? kept;
        if (options.WhatIf)
        {
            return outcome with { Kept = last };
        }

        if (outcome.State is not (CompositionOutcomeState.Built or CompositionOutcomeState.NothingToDo or CompositionOutcomeState.Busy))
        {
            last = last with { Checked = services.Time.GetUtcNow(), Error = outcome.State == CompositionOutcomeState.Cancelled && kept.Error is null ? last.Error : outcome.Error };
            TrySave(composition.Name, last);
        }

        return outcome with { Kept = last };
    }

    private void TrySave(string name, CompositionState state)
    {
        try
        {
            if (Store.Find(name) is not null)
            {
                Store.Save(name, state);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // La raison de l'échec est déjà dite ; l'état d'avant reste vrai.
        }
    }

    private async Task<CompositionOutcome> RunAsync(Composition composition, CompositionState kept, ISecretResolver secrets, ComposeOptions options, CancellationToken cancellationToken)
    {
        var progress = new Meter(options.Progress);
        progress.Show("Lecture des publications", 0);
        var prepared = await PrepareAsync(composition, options.Refresh, compares: options.IfNewer, cancellationToken).ConfigureAwait(false);
        var look = prepared.Look;
        CompositionOutcome Refuse(string error, string? detail = null) => new(CompositionOutcomeState.Refused) { Look = look, Error = error, Detail = detail, Issues = look.Issues };
        if (look.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error) is { } first)
        {
            return Refuse(first.Message, first.Detail);
        }

        if (options.IfNewer && !look.IsNeeded)
        {
            if (!options.WhatIf)
            {
                var isLeft = await LeaveStoppedAsync(composition, kept, options, cancellationToken).ConfigureAwait(false);
                Store.Save(composition.Name, kept with { Checked = services.Time.GetUtcNow(), Error = isLeft ? null : kept.Error, Pending = isLeft ? null : kept.Pending });
            }

            progress.Show("Image à jour", 100);
            return new CompositionOutcome(CompositionOutcomeState.NothingToDo) { Look = look, Issues = look.Issues };
        }

        if (!options.WhatIf && services.Blocker(composition.System) is { } blocker)
        {
            return Refuse(blocker);
        }

        if (FolderIssue(composition, kept) is { } occupied)
        {
            look = look with { Issues = [.. look.Issues, occupied] };
            return Refuse(occupied.Message, occupied.Detail);
        }

        var tries = composition.Trial != CompositionTrial.None && !options.WithoutTrial;
        if (await TrialIssueAsync(composition, options.WithoutTrial, cancellationToken).ConfigureAwait(false) is { } untried)
        {
            look = look with { Issues = [.. look.Issues, untried] };
            if (untried.Severity == IssueSeverity.Error && !options.WhatIf)
            {
                // Dit avant le téléchargement et des heures de construction.
                return Refuse(untried.Message, untried.Detail);
            }
        }

        if (options.Confirm is { } confirm && !await confirm(look, cancellationToken).ConfigureAwait(false))
        {
            return new CompositionOutcome(CompositionOutcomeState.Cancelled) { Look = look, Error = "Demande abandonnée." };
        }

        var recorder = new RecordingSecretResolver(secrets);
        if (options.WhatIf && composition.System == PresetSystem.Linux && !prepared.Source.IsPresent)
        {
            return new CompositionOutcome(CompositionOutcomeState.Planned)
            {
                Look = look, Issues = [.. look.Issues, new ValidationIssue(IssueSeverity.Info, ComposeIssueCodes.PlanAfterDownload, "Les étapes seront connues une fois l'image téléchargée.")],
            };
        }

        if (options.WhatIf)
        {
            var draft = await PlanAsync(prepared, kept, recorder, OnlineUpdateMode.Search, null, tries, null, cancellationToken).ConfigureAwait(false);
            return new CompositionOutcome(draft.Plan.HasErrors ? CompositionOutcomeState.Refused : CompositionOutcomeState.Planned)
            {
                Look = look, Plan = draft.Plan, Issues = draft.Plan.Issues, Masker = new SecretMasker(recorder.Values), Error = FirstError(draft.Plan),
            };
        }

        var stopped = await FindStoppedAsync(prepared, kept, options, cancellationToken).ConfigureAwait(false);
        progress.Weigh(look.DownloadBytes / AssumedRate, look.Duration.TotalSeconds);
        if (composition.System == PresetSystem.Windows && look.DownloadBytes > 0 && AsksSecrets(prepared.Own))
        {
            // Les mots de passe à saisir sont demandés maintenant, pas après une heure de téléchargement ; le plan retrouve les réponses.
            await PlanAsync(prepared, kept, recorder, OnlineUpdateMode.Search, null, tries, null, cancellationToken).ConfigureAwait(false);
        }

        if (!prepared.Source.IsPresent)
        {
            prepared = prepared with { Source = await DownloadAsync(prepared, progress, cancellationToken).ConfigureAwait(false) };
        }

        if (composition.System == PresetSystem.Linux && services.PrepareLinux is { } prepare)
        {
            await prepare(cancellationToken).ConfigureAwait(false);
        }

        var planned = await PlanAsync(prepared, kept, recorder, stopped is null ? OnlineUpdateMode.Download : OnlineUpdateMode.Resume, stopped, tries, progress, cancellationToken).ConfigureAwait(false);
        var masker = new SecretMasker(recorder.Values).WithLocalPaths(planned.Plan, planned.Request.SourcePath, planned.Request.PresetDirectory);
        if (planned.Plan.HasErrors)
        {
            return Refuse(FirstError(planned.Plan)!) with { Plan = planned.Plan, Issues = planned.Plan.Issues, Masker = masker };
        }

        return await ExecuteAsync(prepared, planned, kept, stopped, masker, recorder, options, progress, cancellationToken).ConfigureAwait(false) with { Look = look };
    }

    /// <summary>Un dossier produit remplace tout ce que contient sa place : dit avant le téléchargement si ce n'est pas l'image gardée.</summary>
    private ValidationIssue? FolderIssue(Composition composition, CompositionState kept) =>
        composition is { System: PresetSystem.Windows, Result: CompositionResult.Folder } ? OccupiedFolder(CompositionPlanner.OutputOf(composition, _root, string.Empty), kept) : null;

    private ValidationIssue? OccupiedFolder(string folder, CompositionState kept)
    {
        if (!services.Files.DirectoryExists(folder) || !services.Files.EnumerateFiles(folder, "*", recurse: true).Any()
            || (kept.Path is { } path && WinPath.EqualsPath(path, folder) && (kept.Stamp is null || kept.Stamp == services.Files.GetStamp(folder))))
        {
            return null;
        }

        // Arrêtée pendant la mise en place, la construction y a peut-être déjà mis son image.
        return kept.Pending is { } pending && _journals.Read(_root, pending.BuildId)?.Steps.Find(s => s.Id == CompositionPlanner.PlaceId) is { State: not (JournalStepState.Pending or JournalStepState.NotRun) }
            ? null
            : new ValidationIssue(IssueSeverity.Error, ComposeIssueCodes.InvalidOutput, $"Ce dossier contient d'autres fichiers : {ShortText.Path(folder)}")
            {
                Path = "output",
                Detail = "La composition le remplacerait en entier. Terminez le chemin par « \\ » pour y créer un dossier, choisissez-en un autre, ou videz celui-ci.",
            };
    }

    private bool AsksSecrets(Preset? preset)
    {
        if (preset is null)
        {
            return false;
        }

        PresetSecrets.UseEnvironment(preset, services.Environment);
        return PresetSecrets.Find(preset).Any(s => s.Secret.Storage == SecretStorage.Prompt);
    }

    private static string? FirstError(BuildPlan plan) => plan.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error)?.Message;

    /// <summary>Ce qui empêche l'essai demandé ; null s'il se fera, ou si aucun n'est demandé.</summary>
    private async Task<ValidationIssue?> TrialIssueAsync(Composition composition, bool withoutTrial, CancellationToken cancellationToken)
    {
        if (composition.Trial == CompositionTrial.None)
        {
            return null;
        }

        if (withoutTrial)
        {
            return new ValidationIssue(IssueSeverity.Warning, ComposeIssueCodes.PublishedUntried, "L'image remplacera la précédente sans essai.") { Path = "trial" };
        }

        return await TrialProblemAsync(cancellationToken).ConfigureAwait(false) is not { } problem ? null
            : composition.Trial == CompositionTrial.Required
                ? new ValidationIssue(IssueSeverity.Error, ComposeIssueCodes.CannotTry, "Essai impossible sur cet ordinateur : rien ne serait publié.") { Path = "trial", Detail = problem }
                : new ValidationIssue(IssueSeverity.Warning, ComposeIssueCodes.PublishedUntried, "Essai impossible sur cet ordinateur : l'image sera publiée sans essai.") { Path = "trial", Detail = problem };
    }

    private async Task<string?> TrialProblemAsync(CancellationToken cancellationToken)
    {
        if (services is not { TrialHost: { } host, Trials: not null })
        {
            return "Aucune machine virtuelle ici.";
        }

        try
        {
            return (await host.ReadStatusAsync(new WorkspaceLayout(_root), cancellationToken).ConfigureAwait(false)).Problem;
        }
        catch (TrialHostException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Composition lue, avec son image de départ et le preset qui lui sera appliqué.</summary>
    private sealed record Prepared
    {
        public required Composition Composition { get; init; }

        public required CompositionSource Source { get; init; }

        /// <summary>Preset de l'utilisateur, tel qu'il est écrit ; null sans preset.</summary>
        public required Preset? Own { get; init; }

        public required IReadOnlyList<ValidationIssue> Loaded { get; init; }

        public required string Fingerprint { get; init; }

        public required CompositionLook Look { get; init; }

        /// <summary>Mises à jour cherchées, dans l'ordre de leur identifiant.</summary>
        public IReadOnlyList<string> Wanted { get; init; } = [];
    }

    private async Task<Prepared> PrepareAsync(Composition composition, bool refresh, bool compares, CancellationToken cancellationToken)
    {
        var issues = new List<ValidationIssue>(composition.Validate());
        if (issues.Exists(i => i.Severity == IssueSeverity.Error))
        {
            throw new CompositionException(CompositionOutcomeState.Refused, issues[0].Code, issues[0].Message, issues[0].Detail, issues[0].Path);
        }

        var (own, content, loaded) = LoadPreset(composition);
        var frozen = CompositionPlanner.PresetBuildIssue(composition, own);

        // Le build du preset compte partout comme un build choisi : image de départ, recherche des nouveautés, empreinte.
        var written = composition;
        composition = CompositionPlanner.WithPresetBuild(composition, own);
        var source = await _sources.FindAsync(composition, _root, refresh, cancellationToken).ConfigureAwait(false);
        issues.AddRange(source.Issues);
        var preset = CompositionPlanner.Adapt(composition, own, source.Images);
        var request = CreateRequest(composition, source);
        if (composition is { System: PresetSystem.Windows, Result: not CompositionResult.Wim } && request.ResolveSourceKind() is SourceKind.Wim or SourceKind.Esd or SourceKind.Swm)
        {
            // Une image seule n'a ni programme d'installation ni boot.wim : le dossier serait vide, et l'ISO refusé une fois tout téléchargé.
            throw new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.InvalidOutput,
                $"{ShortText.Cut(WinPath.GetFileName(source.Path), 40)} n'est pas un support Windows complet : seul le résultat WIM est possible.",
                "Pour un ISO ou un dossier, partez d'un ISO ou d'un dossier de support.", "result");
        }

        var items = new List<CompositionItem> { new(CompositionItemKind.Image, source.Base.Name, source.Size, source.IsPresent) };
        IReadOnlyList<string> wanted = [];
        if (composition.System == PresetSystem.Windows)
        {
            if (refresh && preset.Updates.Online.Enabled)
            {
                await _check.RefreshAsync(preset, source.Images, cancellationToken).ConfigureAwait(false);
            }

            wanted = await SearchAsync(preset, request, items, issues, cancellationToken).ConfigureAwait(false);
        }

        var state = Store.Find(composition.Name)?.State ?? new CompositionState();
        var fingerprint = composition.Fingerprint(content);
        var output = CompositionPlanner.OutputOf(composition, _root, ExtensionOf(composition));
        if (ReplacesSource(composition, source, output) is { } replaced)
        {
            throw new CompositionException(CompositionOutcomeState.Refused, replaced.Code, replaced.Message, replaced.Detail, replaced.Path);
        }

        var others = Store.List().Where(k => !k.Composition.FileName.Equals(composition.FileName, StringComparison.OrdinalIgnoreCase)
            && WinPath.EqualsPath(CompositionPlanner.OutputOf(k.Composition, _root, ExtensionOf(k.Composition)), output)).ToList();
        if (frozen is not null)
        {
            // Au-delà du build figé, l'image gardée sera refaite en deçà : à dire avant, pas seulement par une ligne d'information.
            issues.Add(frozen.Severity == IssueSeverity.Info && source.Level is { } held && state.Version is { } version && held.IsPassedBy(version)
                ? new ValidationIssue(IssueSeverity.Warning, ComposeIssueCodes.PresetBuild, $"Le preset fige le build {composition.Build} : l'image gardée ({ShortText.Cut(version, 20)}) est au-delà.") { Path = "updates" }
                : frozen);
        }

        var check = new CompositionCheckResult([], []);
        if (compares)
        {
            var options = new CompositionCheckOptions
            {
                Level = source.Level,
                IsShared = others.Exists(k => k.State.Path is { } theirs && WinPath.EqualsPath(theirs, output)),

                // Seul le build du preset sépare cette empreinte de celle de l'image gardée : ni la composition ni le preset n'ont changé.
                FrozenBuild = !ReferenceEquals(written, composition) && state.Fingerprint is { } kept && kept == written.Fingerprint(content) ? composition.Build : null,
                Refresh = refresh && source.Base.Id != state.Base?.Id,
                Wanted = issues.Exists(i => i.Code is UpdateIssueCodes.OnlineLastFilesUsed or UpdateIssueCodes.OnlineUnavailable) ? null : wanted,
            };
            check = await _check.RunAsync(composition, state, fingerprint, source, preset, _root, options, cancellationToken).ConfigureAwait(false);
            issues.AddRange(check.Issues);
        }

        var stopped = StoppedOf(state, fingerprint, source, wanted);
        IReadOnlyList<string> reasons = compares && stopped is not null && WaitsForPublication(stopped) ? [.. check.Reasons, "Publication à refaire."] : check.Reasons;
        var look = Estimate(composition, state, source, items) with
        {
            IsNeeded = reasons.Count > 0,
            Reasons = reasons,
            Base = source.Base,
            Items = items,
            Output = output,
            Resumes = stopped is not null,
        };
        if (others.FirstOrDefault() is { } other)
        {
            issues.Add(new ValidationIssue(IssueSeverity.Warning, ComposeIssueCodes.SharedOutput, $"Même emplacement que « {ShortText.Cut(other.Composition.Name, 40)} » : chacune remplace l'image de l'autre.") { Path = "output" });
        }

        if (look is { FreeBytes: { } free } && free < look.DiskBytes)
        {
            issues.Add(new ValidationIssue(IssueSeverity.Warning, ComposeIssueCodes.LowDiskSpace, $"Place libre : {DownloadText.Size(free)} ; il en faut environ {DownloadText.Size(look.DiskBytes)}."));
        }

        return new Prepared { Composition = composition, Source = source, Own = own, Loaded = loaded, Fingerprint = fingerprint, Look = look with { Issues = issues }, Wanted = wanted };
    }

    private static string ExtensionOf(Composition composition) =>
        composition.System == PresetSystem.Linux ? string.Empty : composition.Result switch { CompositionResult.Iso => ".iso", CompositionResult.Wim => ".wim", _ => string.Empty };

    private (Preset? Preset, string? Content, IReadOnlyList<ValidationIssue> Issues) LoadPreset(Composition composition)
    {
        if (string.IsNullOrWhiteSpace(composition.Preset))
        {
            return (null, null, []);
        }

        try
        {
            using var reader = new StreamReader(new MemoryStream(services.ReadPreset(composition.Preset)));
            var content = reader.ReadToEnd();
            var loaded = PresetSerializer.Load(content);
            if (loaded.Issues.FirstOrDefault(i => i.Severity == IssueSeverity.Error) is { } error)
            {
                throw new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.InvalidPreset, $"Preset inutilisable : {ShortText.Path(composition.Preset)}", error.Message, "preset");
            }

            return loaded.Preset.System == composition.System
                ? (loaded.Preset, content, loaded.Issues)
                : throw new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.InvalidPreset, $"Ce preset est pour {(loaded.Preset.System == PresetSystem.Linux ? "Linux" : "Windows")}.", composition.Preset, "preset");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or NotSupportedException or ArgumentException)
        {
            throw new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.InvalidPreset, $"Preset illisible : {ShortText.Path(composition.Preset)}", ex.Message, "preset");
        }
    }

    private BuildRequest CreateRequest(Composition composition, CompositionSource source)
    {
        var file = string.IsNullOrWhiteSpace(composition.Preset) ? null : composition.Preset;
        var request = new BuildRequest
        {
            SourcePath = source.Path,
            WorkspaceRoot = workspace,
            Timestamp = services.Time.GetLocalNow(),
            BuildsOnWindows = services.BuildsOnWindows,
            PresetFile = file,
            PresetDirectory = file is null ? null : Path.GetDirectoryName(Path.GetFullPath(file)),
        };
        if (composition.System == PresetSystem.Linux)
        {
            request.LinuxImage = source.LinuxImage;
            return request;
        }

        if (composition.Source is null && source.Windows is { } image)
        {
            request.SourceKind = image.Format == DownloadFormat.Esd ? SourceKind.MediaFolder : SourceKind.Iso;
        }
        else if (request.ResolveSourceKind() is SourceKind.Wim or SourceKind.Esd or SourceKind.Swm)
        {
            // Copiée dans un dossier que seule la construction écrit : ni l'image du disque, ni un fichier de Output du même nom n'est remplacé,
            // et l'image garde ses autres éditions.
            request.WorkingImagePath = WinPath.Combine(new WorkspaceLayout(request.WorkspaceRoot).TempDirectory, WorkingFolder, WinPath.GetFileNameWithoutExtension(request.SourcePath) + ".wim");
        }

        request.Indexes = CompositionSources.Select(composition, source);
        request.KnownImages = [.. source.Images];
        return request;
    }

    /// <summary>Dossier de <c>Temp</c> où l'image d'un fichier du disque (.wim, .esd, .swm) est copiée avant d'être modifiée.</summary>
    internal const string WorkingFolder = "composition";

    /// <summary>
    /// Le résultat prendrait la place de l'image de départ du disque : elle serait perdue, et la nuit suivante repartirait du résultat. La copie
    /// de travail n'étant plus dans <c>Output</c>, c'est le seul nom qui reste refusé.
    /// </summary>
    private static ValidationIssue? ReplacesSource(Composition composition, CompositionSource source, string final) =>
        composition.Source is { Length: > 0 } && (WinPath.EqualsPath(final, WinPath.Normalize(source.Path)) || WinPath.IsUnder(WinPath.Normalize(source.Path), final))
            ? new ValidationIssue(IssueSeverity.Error, ComposeIssueCodes.InvalidOutput, "Le résultat remplacerait l'image de départ : changez son nom ou son emplacement.") { Path = "output", Detail = final }
            : null;

    /// <summary>Mises à jour, langues et pilotes à avoir, sans rien télécharger.</summary>
    /// <returns>Identifiants des mises à jour.</returns>
    private async Task<IReadOnlyList<string>> SearchAsync(Preset preset, BuildRequest request, List<CompositionItem> items, List<ValidationIssue> issues, CancellationToken cancellationToken)
    {
        var online = await services.OnlineUpdates.ResolveAsync(preset, request, OnlineUpdateMode.Search, null, cancellationToken).ConfigureAwait(false);
        issues.AddRange(online.Issues.Where(i => i.Code is not (UpdateIssueCodes.OnlineToDownload or UpdateIssueCodes.OnlineKindSkipped)));
        items.AddRange(online.Updates.Select(u => new CompositionItem(CompositionItemKind.Update, u.Display, u.Size, u.IsPresent)));
        var packs = await services.DriverPacks.ResolveAsync(online.Preset, request, OnlineUpdateMode.Search, null, cancellationToken).ConfigureAwait(false);
        issues.AddRange(packs.Issues.Where(i => i.Severity != IssueSeverity.Info));
        items.AddRange(packs.Packs.Select(p => new CompositionItem(CompositionItemKind.Drivers, p.Pack.Name, p.Pack.Size, p.IsPresent)));
        foreach (var file in LanguageNeeds.Of(packs.Preset, request, services.Inputs(request)).Downloads)
        {
            var size = file.IsPresent ? services.Files.GetStamp(file.Path)?.Bytes : Uri.TryCreate(file.Media.Address, UriKind.Absolute, out var address) ? await services.RemoteSize(address, cancellationToken).ConfigureAwait(false) : null;
            items.Add(new CompositionItem(CompositionItemKind.Language, file.Media.Name, size, file.IsPresent));
        }

        return [.. online.Updates.Select(u => u.Id).OfType<string>().Order(StringComparer.Ordinal)];
    }

    private CompositionLook Estimate(Composition composition, CompositionState state, CompositionSource source, List<CompositionItem> items)
    {
        var downloads = items.Where(i => !i.IsPresent).Sum(i => i.Size ?? 0);
        var isEsd = source is { IsPresent: false, Windows.Format: DownloadFormat.Esd };
        long disk;
        if (composition.System == PresetSystem.Linux)
        {
            // Système extrait, puis image refaite.
            disk = downloads + (4 * (source.Size ?? 0));
        }
        else
        {
            var output = composition.Result == CompositionResult.Wim ? DiskSpaceNeed.Export : DiskSpaceNeed.Media;
            disk = downloads + (isEsd ? MediaPreparer.EstimateSpace(source.Size ?? 0) - (source.Size ?? 0) : 0) + DiskSpaceNeed.Media + DiskSpaceNeed.Mount + DiskSpaceNeed.Export + output;
        }

        var measured = state.Seconds > 0 ? state.Seconds
            : _journals.List(_root).FirstOrDefault(j => j is { State: BuildState.Succeeded, Installed: false, Seconds: > 0 } && j.System == composition.System)?.Seconds ?? 0;
        return new CompositionLook
        {
            DownloadBytes = downloads,
            DiskBytes = disk,
            FreeBytes = services.FreeSpace(LocalPathFileSystem.PathForThisComputer(_root)),
            Duration = measured > 0 ? TimeSpan.FromSeconds(measured) : Guess(composition, source, items),
            IsMeasured = measured > 0,
        };
    }

    /// <summary>
    /// Ordre de grandeur sur deux processeurs, faute de construction à montrer : montage, export et ISO, puis chaque passage de DISM (édition,
    /// WinRE, les deux images de boot.wim).
    /// </summary>
    private static TimeSpan Guess(Composition composition, CompositionSource source, List<CompositionItem> items)
    {
        if (composition.System == PresetSystem.Linux)
        {
            return TimeSpan.FromMinutes(composition.Updates == CompositionUpdates.AsPublished ? 5 : 20);
        }

        var editions = Math.Max(1, composition.Editions.Count > 0 ? composition.Editions.Count : source.Images.Count);
        var updates = items.Count(i => i.Kind == CompositionItemKind.Update);
        var minutes = 20 + (source is { IsPresent: false, Windows.Format: DownloadFormat.Esd } ? 15 : 0)
            + (updates == 0 ? 0 : (25 * editions) + 45) + (15 * editions * items.Count(i => i.Kind == CompositionItemKind.Language));
        return TimeSpan.FromMinutes(minutes);
    }

    private async Task<CompositionSource> DownloadAsync(Prepared prepared, Meter progress, CancellationToken cancellationToken)
    {
        var library = new ImageLibrary(services.ImagesFolder(_root));
        var entry = prepared.Source is { Windows: { } windows } ? library.Add(windows) : library.Add(prepared.Source.Linux!);
        var title = "Téléchargement : " + prepared.Source.Base.Name;
        var item = await services.Downloader.RunAsync(
            library,
            entry,
            new ImageDownloaderOptions { PreparationBlocker = () => services.Blocker(prepared.Composition.System), FreeSpace = services.FreeSpace },
            new Forward<DownloadProgress>(p => progress.Download(
                p.Stage switch { DownloadStage.Prepare => "Préparation du support", DownloadStage.Verify => "Contrôle de l'image", _ => title },
                p.Stage == DownloadStage.Download ? p.Bytes : 0,
                p.Stage == DownloadStage.Download ? $"{DownloadText.Amount(p.Bytes, p.Total)}{(p.BytesPerSecond is { } rate ? ", " + DownloadText.Rate(rate) : string.Empty)}" : p.Notice)),
            cancellationToken).ConfigureAwait(false);
        progress.Received(prepared.Source.Size ?? 0);
        return item.State == LibraryState.Ready
            ? await Task.Run(() => _sources.Read(prepared.Source, item.Path, prepared.Composition, cancellationToken), cancellationToken).ConfigureAwait(false)
            : throw new CompositionException(CompositionOutcomeState.Refused, ComposeIssueCodes.CannotBuildHere, "Le support reçu n'a pas pu être préparé.", services.Blocker(prepared.Composition.System));
    }

    /// <param name="Plan">Plan complet.</param>
    /// <param name="Request">Demande.</param>
    /// <param name="Outputs">Fichiers à mettre en place.</param>
    /// <param name="Updates">Mises à jour intégrées.</param>
    /// <param name="Preset">Preset adapté, sans les fichiers trouvés en ligne.</param>
    /// <param name="Trial">Essai demandé.</param>
    private sealed record Planned(BuildPlan Plan, BuildRequest Request, IReadOnlyList<StagedOutput> Outputs, IReadOnlyList<CompositionUpdate> Updates, Preset Preset, CompositionTrialGate? Trial);

    private async Task<Planned> PlanAsync(
        Prepared prepared, CompositionState kept, RecordingSecretResolver secrets, OnlineUpdateMode mode, BuildJournal? continued, bool tries, Meter? progress, CancellationToken cancellationToken)
    {
        var (composition, source) = (prepared.Composition, prepared.Source);
        if (prepared.Own is { } own)
        {
            PresetSecrets.UseEnvironment(own, services.Environment);
        }

        var preset = CompositionPlanner.Adapt(composition, prepared.Own, source.Images);
        var request = CreateRequest(composition, source);
        continued?.Continue(request);
        if (composition.System == PresetSystem.Linux && request.LinuxImage is { } linux)
        {
            request.LinuxPackages = services.Packages.Find(linux, preset);
        }

        var staging = CompositionPlanner.Stage(composition, preset, request);
        var steps = progress is null ? null : new Forward<OnlineUpdateProgress>(p => progress.Find(p.Text, p.Percent));
        var online = await services.OnlineUpdates.ResolveAsync(preset, request, mode, steps, cancellationToken).ConfigureAwait(false);
        var packs = await services.DriverPacks.ResolveAsync(online.Preset, request, mode, steps, cancellationToken).ConfigureAwait(false);
        var inputs = source.IsPresent ? services.Inputs(request) : new OnlinePlanInputs(services.Inputs(request), source.Expected);
        var languages = await services.LanguageFiles.ResolveAsync(packs.Preset, request, inputs, mode, steps, cancellationToken).ConfigureAwait(false);
        var context = PresetValidationContexts.FromCatalogs(request);
        var plan = await Task.Run(() => new PlanBuilder(services.Tools, packs.WrapInputs(online.WrapInputs(inputs))).Build(packs.Preset, request, secrets, context), cancellationToken).ConfigureAwait(false);
        plan.Issues.InsertRange(0, [.. prepared.Loaded, .. online.Issues, .. packs.Issues, .. languages]);

        var gate = tries && services is { TrialHost: { } host, Trials: { } runner }
            ? new CompositionTrialGate(
                runner,
                host,
                new TrialRequest
                {
                    Preset = preset,
                    Build = plan is { Identity: not null, Contents: not null } ? BuildJournal.For(plan) : null,

                    // Les autres éditions restent dans le fichier telles que publiées : l'essai prend une de celles qui sont construites.
                    Index = !preset.Output.RemoveOtherEditions && preset.Unattend is not ({ EditionIndex: not null } or { EditionName.Length: > 0 }) && request.Indexes is [var built, ..] ? built : null,
                    Engine = host.Engine,
                    Layout = plan.Layout,
                    PresetDirectory = request.PresetDirectory,
                },
                secrets,
                inputs,
                composition.Trial == CompositionTrial.Required)
            : null;
        List<CompositionUpdate> updates = [.. online.Updates.Where(u => u.Id is not null).Select(u => new CompositionUpdate(u.Id!, u.Kind, u.Display))];
        List<ReportEntry> report =
        [
            new(ReportSections.Updates, ReportStatus.Done, "Image de départ") { Detail = source.Base.Name },
        ];
        var outputs = plan.HasErrors ? [] : CompositionPlanner.Complete(composition, plan, staging, report, gate, [.. online.Updates.Select(u => u.Kb is { } kb ? $"KB{kb}" : u.Title)], Expect(composition, preset, request, source.Level));
        if (!plan.HasErrors && outputs.Count == 0)
        {
            plan.Issues.Add(new ValidationIssue(IssueSeverity.Error, ComposeIssueCodes.InvalidOutput, "Aucun fichier à produire avec ce preset.") { Path = "result" });
        }


        // L'extension que le plan donne au résultat (.esd, .swm) peut en faire le fichier de départ.
        if (!plan.HasErrors && outputs.Select(o => ReplacesSource(composition, source, o.Final)).FirstOrDefault(i => i is not null) is { } replaced)
        {
            plan.Issues.Add(replaced);
        }

        // Les dossiers suivants portent le nom de l'image : à côté de la sienne, ils sont à cette composition.
        if (outputs.Take(kept.Path is null ? outputs.Count : 1).Select(o => OccupiedFolder(o.Final, kept)).FirstOrDefault(i => i is not null) is { } occupied)
        {
            plan.Issues.Add(occupied);
        }

        if (kept.Path is { } previous && outputs.Count > 0 && !WinPath.EqualsPath(previous, outputs[0].Final))
        {
            plan.Issues.Add(new ValidationIssue(IssueSeverity.Info, ComposeIssueCodes.InvalidOutput, $"L'image précédente reste à son ancienne place : {ShortText.Path(previous)}"));
        }

        return new Planned(plan, request, outputs, updates, preset, gate);
    }

    /// <summary>Construction arrêtée à continuer ; une autre, ou une qui n'est plus d'actualité, est abandonnée.</summary>
    private async Task<BuildJournal?> FindStoppedAsync(Prepared prepared, CompositionState kept, ComposeOptions options, CancellationToken cancellationToken)
    {
        var interrupted = _journals.Interrupted(_root);
        if (interrupted is not null && interrupted.Id != kept.Pending?.BuildId)
        {
            throw new CompositionException(CompositionOutcomeState.Refused, ExecutionErrorCodes.InterruptedBuild, "Une autre construction interrompue attend dans l'espace de travail.",
                $"{interrupted.Preset} : {interrupted.StopText}. Reprenez-la ou abandonnez-la.");
        }

        if (kept.Pending is not { } pending || _journals.Read(_root, pending.BuildId) is not { CanResume: true } journal)
        {
            return null;
        }

        if (_journals.IsRunning(journal))
        {
            throw new CompositionException(CompositionOutcomeState.Busy, ExecutionErrorCodes.AlreadyRunning, "Cette composition est déjà en cours de construction.");
        }

        // Une image refusée par le contrôle est à refaire en entier ; après un essai ou une publication en échec, seule la fin l'est.
        if (!options.Restart && StoppedOf(kept, prepared.Fingerprint, prepared.Source, prepared.Wanted) is not null && journal.Steps[journal.StoppedStep].Id != CompositionPlanner.CheckId)
        {
            return journal;
        }

        await AbandonAsync(journal, options, cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// L'image est à jour : la construction arrêtée de cette composition (refaite sans besoin, puis coupée ou en échec) n'a plus d'objet. Laissée
    /// là, elle refuserait chaque nuit les autres compositions de l'espace de travail, et son dossier resterait sur le disque.
    /// </summary>
    /// <returns>Faux si elle reste : l'ordinateur ne peut pas démonter ses images.</returns>
    private async Task<bool> LeaveStoppedAsync(Composition composition, CompositionState kept, ComposeOptions options, CancellationToken cancellationToken)
    {
        if (kept.Pending is not { } pending)
        {
            return true;
        }

        if (services.Blocker(composition.System) is not null)
        {
            return false;
        }

        if (_journals.Read(_root, pending.BuildId) is { CanResume: true } journal)
        {
            if (_journals.IsRunning(journal))
            {
                throw new CompositionException(CompositionOutcomeState.Busy, ExecutionErrorCodes.AlreadyRunning, "Cette composition est déjà en cours de construction.");
            }

            await AbandonAsync(journal, options, cancellationToken).ConfigureAwait(false);
        }

        FileTree.Delete(LocalPathFileSystem.PathForThisComputer(CompositionPlanner.StagingOf(CompositionPlanner.OutputOf(composition, _root, ExtensionOf(composition)))));
        return true;
    }

    private async Task AbandonAsync(BuildJournal journal, ComposeOptions options, CancellationToken cancellationToken)
    {
        var result = await _journals.AbandonAsync(journal, CreateExecutor(new WorkspaceLayout(_root)), services.Tools, new ExecutionOptions { LockFile = services.LockFile }, options.Observer, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
        {
            throw new CompositionException(result.ErrorCode == ExecutionErrorCodes.AlreadyRunning ? CompositionOutcomeState.Busy : CompositionOutcomeState.Failed, result.ErrorCode ?? ExecutionErrorCodes.InterruptedBuild,
                "La construction interrompue n'a pas pu être abandonnée.", result.Error);
        }
    }

    /// <summary>
    /// Construction arrêtée que la demande peut continuer ; null s'il n'y en a pas. Une autre construction faite depuis a remplacé le support et
    /// les scripts de l'espace de travail : la suite porterait sur son image.
    /// </summary>
    private BuildJournal? StoppedOf(CompositionState state, string fingerprint, CompositionSource source, IReadOnlyList<string> wanted) =>
        CanContinue(state, fingerprint, source, wanted) && _journals.List(_root).FirstOrDefault(j => !j.Installed) is { CanResume: true } journal
            && journal.Id == state.Pending!.BuildId && !_journals.IsRunning(journal) ? journal : null;

    /// <summary>L'image est construite et contrôlée ; il reste à la publier, puis à la mettre en place.</summary>
    private static bool WaitsForPublication(BuildJournal journal) =>
        journal.Steps.FindLastIndex(s => s.Id is CompositionPlanner.CheckId or CompositionPlanner.TrialId) is >= 0 and var tried && journal.Steps[tried].IsFinished
            && journal.Steps.Find(s => s.Id == CompositionPlanner.PlaceId) is { IsFinished: false };

    /// <summary>Même demande, même image de départ, mêmes mises à jour qu'à l'arrêt.</summary>
    private static bool CanContinue(CompositionState state, string fingerprint, CompositionSource source, IReadOnlyList<string> wanted) =>
        state.Pending is { } pending && pending.Fingerprint == fingerprint && pending.BaseId == source.Base.Id && wanted.SequenceEqual(pending.Updates, StringComparer.Ordinal);

    private PlanExecutor CreateExecutor(WorkspaceLayout layout) => new(services.Processes, services.Files, services.Dism(layout), services.Tools, services.Registry, services.Provider);

    private async Task<CompositionOutcome> ExecuteAsync(
        Prepared prepared, Planned planned, CompositionState kept, BuildJournal? stopped, SecretMasker masker, RecordingSecretResolver secrets, ComposeOptions options, Meter progress, CancellationToken cancellationToken)
    {
        var (composition, plan) = (prepared.Composition, planned.Plan);
        BuildResume? resume = null;
        if (stopped is not null)
        {
            if (plan.Steps.Find(s => s.Id == CompositionPlanner.PlaceId)?.Actions.OfType<PlaceCompositionAction>().FirstOrDefault()?.Publication is { } publication)
            {
                // Facultative pour le plan, qui la dit finie : c'est elle qui reste à faire.
                foreach (var failed in publication.FailedIn(stopped))
                {
                    failed.Reset();
                }
            }

            resume = await BuildResume.AnalyzeAsync(stopped, plan, services.Files, services.Dism(plan.Layout), services.Tools, masker, cancellationToken).ConfigureAwait(false);
            options.Observer?.Output(resume.IsComplete ? "Reprise : toutes les étapes étaient finies." : $"Reprise à l'étape {resume.NextStep + 1} sur {plan.Steps.Count} : {masker.Apply(plan.Steps[resume.NextStep].Title)}");
            if (resume.Reason is { } reason)
            {
                options.Observer?.Warning(masker.Apply(reason));
            }
        }

        var state = kept with
        {
            Checked = services.Time.GetUtcNow(),
            Pending = new PendingComposition(plan.Identity?.Id ?? string.Empty, prepared.Fingerprint, prepared.Source.Base.Id, [.. prepared.Wanted]),
        };
        Store.Save(composition.Name, state);
        var result = await CreateExecutor(plan.Layout).ExecuteAsync(
            plan,
            new ExecutionOptions
            {
                LogFile = options.LogFile ?? LocalPathFileSystem.PathForThisComputer(WinPath.Combine(plan.Layout.LogDirectory, $"ntlike-{services.Time.GetLocalNow():yyyyMMdd-HHmmss}.log")),
                LockFile = services.LockFile,
                SensitiveValues = secrets.Values,
                Journal = resume is null ? BuildJournal.For(plan, masker) : null,
                Resume = resume,
            },
            new Observer(progress, plan, options.Observer),
            cancellationToken).ConfigureAwait(false);
        var outcome = new CompositionOutcome(CompositionOutcomeState.Built) { Plan = plan, Result = result, Issues = plan.Issues, Masker = masker };

        // L'image est en place dès que cette étape a fini : une commande de l'utilisateur en échec après elle n'y change rien.
        var journal = _journals.Read(_root, plan.Identity?.Id ?? string.Empty);
        var isPlaced = journal?.Steps.Find(s => s.Id == CompositionPlanner.PlaceId) is { State: JournalStepState.Succeeded or JournalStepState.Warnings }
            || result.Steps.Any(s => s.StepId == CompositionPlanner.PlaceId && s.Outcome is StepOutcome.Succeeded or StepOutcome.SucceededWithWarnings);
        if (isPlaced)
        {
            state = await KeepAsync(prepared, planned, result, cancellationToken).ConfigureAwait(false);
        }

        // Publiée avec les seuls échecs que le plan tolère : ce sont des avertissements, gardés avec l'image.
        if (result.Success || (isPlaced && result.Completed && journal?.Steps.Count(s => s.State == JournalStepState.Failed) == state.Warnings.Count))
        {
            progress.Show("Terminé", 100);
            return outcome;
        }

        return outcome with
        {
            State = result.ErrorCode == ExecutionErrorCodes.AlreadyRunning ? CompositionOutcomeState.Busy : result.Cancelled ? CompositionOutcomeState.Cancelled : CompositionOutcomeState.Failed,
            Error = result.Error ?? (result.Cancelled ? "Construction annulée." : "Construction en échec."),
        };
    }

    /// <summary>Ce que la nouvelle image doit être. Une édition que le preset change (<c>settings.edition</c>) n'est pas comparée.</summary>
    private static CompositionExpectation? Expect(Composition composition, Preset preset, BuildRequest request, ChosenLevel? level)
    {
        if (composition.System != PresetSystem.Windows)
        {
            return null;
        }

        var chosen = request.KnownImages.Where(i => request.Indexes.Count == 0 || request.Indexes.Contains(i.Index)).ToList();
        var lowest = chosen.Where(i => i.Build is not null).MinBy(i => (i.Build, i.ServicePackBuild ?? 0));

        // La mise à jour cumulative choisie porte l'image à sa révision : une image restée à celle du support n'est pas celle demandée. Un preset
        // qui fige un build sans chercher la cumulative ne fait que dater les autres mises à jour.
        var isUpdated = level is not null && lowest is not null && level.IsOf(lowest) && level.Revision > (lowest.ServicePackBuild ?? 0)
            && preset.Updates.Online.Kinds?.Contains(UpdateKind.Cumulative) == true;
        IReadOnlyList<string> asked = [.. composition.Languages.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
        return new CompositionExpectation(
            composition.Editions.Count == 0 || !string.IsNullOrWhiteSpace(preset.Settings?.Edition) ? [] : [.. chosen.Select(i => i.EditionId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)],
            asked,
            chosen.FirstOrDefault()?.Architecture ?? ImageArchitecture.Unknown,
            lowest?.Build,
            isUpdated ? level!.Revision : lowest?.ServicePackBuild)
        {
            InstalledBuild = lowest?.InstalledBuild ?? (isUpdated ? level!.Build : null),
            DefaultLanguage = asked.Count == 0 ? composition.Language : null,
            IsUpdated = isUpdated,
        };
    }

    private static IReadOnlyList<string> Tolerated(BuildPlan plan) =>
        plan.Steps.Find(s => s.Id == CompositionPlanner.CheckId)?.Actions.OfType<CheckCompositionAction>().FirstOrDefault()?.Tolerated ?? [];

    /// <summary>Garde ce que contient la nouvelle image.</summary>
    private async Task<CompositionState> KeepAsync(Prepared prepared, Planned planned, ExecutionResult result, CancellationToken cancellationToken)
    {
        var composition = prepared.Composition;
        var output = planned.Outputs[0].Final;
        string? version = prepared.Source.Version;
        IReadOnlyList<string> held = [];
        if (composition.System == PresetSystem.Windows)
        {
            try
            {
                // Le fichier ne donne que la base (26100) ; la version (26200) est celle de l'image de départ.
                var build = prepared.Source.Images.Select(i => i.InstalledBuild).Max();
                version = await Task.Run(() => CompositionSources.VersionOf(WindowsImageReader.ReadEditions(LocalPathFileSystem.PathForThisComputer(output)).Select(i => i.WithInstalledBuild(build))), CancellationToken.None).ConfigureAwait(false) ?? version;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
            {
                // L'image vient d'être construite et contrôlée ; sa version annoncée reste la meilleure connue.
            }
        }
        else if (composition.Updates == CompositionUpdates.Latest && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                held = await _check.ReadOutdatedAsync(planned.Preset, output, _root, [], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is CompositionException or OperationCanceledException)
            {
                // Sans cette liste, la prochaine recherche dira qu'un paquet retenu a une nouveauté : une construction de trop, jamais une de moins.
            }
        }

        var journal = planned.Plan.Identity is { } identity ? _journals.Read(_root, identity.Id) : null;
        var state = new CompositionState
        {
            Base = prepared.Source.Base,
            Fingerprint = prepared.Fingerprint,
            Path = output,
            Stamp = services.Files.GetStamp(output),
            Version = version,
            Updates = planned.Updates,
            HeldPackages = held,
            Built = services.Time.GetUtcNow(),
            BuildId = planned.Plan.Identity?.Id,
            Seconds = journal?.Seconds > 0 ? journal.Seconds : result.Duration.TotalSeconds,
            Trial = planned.Trial?.Report?.State ?? (journal is null ? null : CompositionTrialGate.VerdictOf(journal)),
            Warnings = journal is null ? [] : CheckCompositionAction.AcceptedIn(journal, Tolerated(planned.Plan)),
            Checked = services.Time.GetUtcNow(),
        };
        Store.Save(composition.Name, state);
        return state;
    }

    private sealed class Forward<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>Un seul avancement pour les téléchargements et la construction, qui ne recule jamais.</summary>
    private sealed class Meter(IProgress<CompositionProgress>? progress)
    {
        private readonly Lock _sync = new();
        private double _download, _build = 1, _received, _last;

        /// <param name="download">Secondes de téléchargement supposées.</param>
        /// <param name="build">Secondes de construction supposées.</param>
        public void Weigh(double download, double build) => (_download, _build) = (download, Math.Max(1, build));

        public void Show(string title, double percent, string? detail = null)
        {
            if (progress is null)
            {
                return;
            }

            lock (_sync)
            {
                _last = Math.Clamp(Math.Max(percent, _last), 0, 100);
                progress.Report(new CompositionProgress(title, _last, detail));
            }
        }

        public void Download(string title, long bytes, string? detail) => Show(title, Share((_received + bytes) / AssumedRate), detail);

        public void Received(long bytes) => _received += bytes;

        /// <summary>Mises à jour, langues et pilotes : le texte porte déjà la taille et le débit.</summary>
        public void Find(string text, double? percent)
        {
            var parts = text.Split(" : ", 2);
            var isAmount = percent is not null && parts.Length == 2;
            Show(isAmount ? parts[0] : text, Share(_received / AssumedRate), isAmount ? parts[1] : null);
        }

        public void Build(string title, double share, string? detail) => Show(title, 100 * (_download + (_build * share)) / (_download + _build), detail);

        private double Share(double seconds) => 100 * Math.Min(seconds, _download) / (_download + _build);
    }

    /// <summary>Avancement de la construction : les étapes longues comptent dix fois plus que les autres.</summary>
    private sealed class Observer(Meter progress, BuildPlan plan, IExecutionObserver? inner) : IExecutionObserver
    {
        private readonly double _total = Math.Max(1, plan.Steps.Sum(Weight));
        private int _number, _count;
        private double _before, _weight;
        private string _title = string.Empty;

        public void StepStarted(PlanStep step, int stepNumber, int stepCount)
        {
            (_number, _count, _title) = (stepNumber, stepCount, step.Title);

            // Les vérifications et la remise en état (étape 0) se font avant la première étape du plan, dont elles ne sont pas.
            (_before, _weight) = stepNumber == 0 ? (0, 0) : (plan.Steps.TakeWhile(s => s != step).Sum(Weight), Weight(step));
            progress.Build(_title, _before / _total, Position);
            inner?.StepStarted(step, stepNumber, stepCount);
        }

        public void ActionStarted(PlanStep step, PlanAction action) => inner?.ActionStarted(step, action);

        public void Output(string line) => inner?.Output(line);

        public void Progress(double percent)
        {
            progress.Build(_title, (_before + (_weight * Math.Clamp(percent, 0, 100) / 100)) / _total, Position);
            inner?.Progress(percent);
        }

        public void Warning(string message) => inner?.Warning(message);

        public void StepCompleted(PlanStep step, StepResult result) => inner?.StepCompleted(step, result);

        private static double Weight(PlanStep step) => step.IsLongRunning ? 10 : 1;

        private string? Position => _number == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"Étape {_number} sur {_count}");
    }
}
