using System.Text.RegularExpressions;
using Ntlike.Core.Components;
using Ntlike.Core.Dism;
using Ntlike.Core.Imaging;
using Ntlike.Core.Planning;
using Ntlike.Core.Registry;
using Ntlike.Core.Reports;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Execution;

public sealed partial class PlanExecutor
{
    private sealed partial class Run
    {
        /// <summary>Nombre de dernières lignes de sortie citées dans un message d'échec.</summary>
        private const int FailureContextLines = 3;

        private IFileSystem Files => _owner._fileSystem;

        private async Task ExecuteActionAsync(StepContext context, PlanAction action, CancellationToken token)
        {
            _observer.ActionStarted(context.Step, action);
            if (WhatIf)
            {
                Simulate(context, action);
                return;
            }

            Log(ExecutionLogLevel.Info, "Action : " + ActionText.Title(action));
            if (action.Guard is not { } guard)
            {
                await RunActionAsync(context, action, token).ConfigureAwait(false);
                return;
            }

            var hosted = new HostedActionContext(this, context);
            var prepared = await PrepareAsync(guard, action, hosted, token).ConfigureAwait(false);
            if (prepared is null)
            {
                return;
            }

            for (var repaired = false; ;)
            {
                try
                {
                    await RunActionAsync(context, prepared, token).ConfigureAwait(false);
                    break;
                }
                catch (ExecutionActionException ex)
                {
                    if (!repaired && ex.ErrorCode is { } code && guard.RepairFor(code) is { } repair && _repairs.Add(repair))
                    {
                        repaired = await RepairAsync(context, repair, ex, token).ConfigureAwait(false);
                        if (repaired)
                        {
                            continue;
                        }
                    }
                    else if (!repaired && !ReferenceEquals(prepared, action))
                    {
                        Note($"{ex.Message} Nouvel essai avec l'action du plan.");
                        prepared = action;
                        continue;
                    }

                    guard.Failed(prepared, ex.Reason ?? ex.Message, hosted);
                    throw;
                }
            }

            guard.Succeeded(prepared, hosted);
        }

        /// <summary>Réparations déjà faites (<see cref="ActionGuard.RepairFor"/>).</summary>
        private readonly HashSet<PlanAction> _repairs = [];

        /// <summary>Répare la cause d'un échec ; faux si la réparation échoue elle aussi : l'échec d'origine reste alors celui de l'étape.</summary>
        private async Task<bool> RepairAsync(StepContext context, PlanAction repair, ExecutionActionException failure, CancellationToken token)
        {
            Log(ExecutionLogLevel.Info, failure.Message);
            AddWarning(context, $"{ActionText.Title(repair)}, puis nouvel essai : {failure.Reason ?? failure.Message}");
            try
            {
                await RunActionAsync(context, repair, token).ConfigureAwait(false);
                return true;
            }
            catch (ExecutionActionException ex)
            {
                AddWarning(context, ex.Message);
                return false;
            }
        }

        /// <summary>Un contrôle qui échoue n'empêche pas l'action.</summary>
        private async Task<PlanAction?> PrepareAsync(ActionGuard guard, PlanAction action, HostedActionContext context, CancellationToken token)
        {
            try
            {
                return await guard.PrepareAsync(action, context, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Note("Contrôle préalable impossible : " + DescribeException(ex));
                return action;
            }
        }

        /// <summary>Listes de DISM lues depuis la dernière action qui a pu changer l'image.</summary>
        private readonly DismListCache _lists = new();

        private async Task RunActionAsync(StepContext context, PlanAction action, CancellationToken token)
        {
            var lists = action is HostedAction { OnlyReads: true } ? _lists : null;
            if (lists is null)
            {
                _lists.Clear();
            }

            try
            {
                switch (action)
                {
                    case RunProcessAction process:
                        if (RegCommands.LoadedMountKey(process) is { } mountKey)
                        {
                            await ReleaseStaleHiveAsync(context, mountKey, token).ConfigureAwait(false);
                        }

                        await RunProcessAsync(context, process, token).ConfigureAwait(false);
                        break;
                    case PowerShellAction script:
                        await RunPowerShellAsync(context, script, token).ConfigureAwait(false);
                        break;
                    case WriteTextFileAction file:
                        WriteFile(file);
                        break;
                    case CopyAction copy:
                        Copy(copy);
                        break;
                    case CreateDirectoryAction directory:
                        RestrictFolderOf(directory.Path);
                        Files.CreateDirectory(directory.Path);
                        Log(ExecutionLogLevel.Info, $"Dossier créé : {directory.Path}");
                        break;
                    case DeletePathAction delete:
                        await DeleteAsync(context, delete, token).ConfigureAwait(false);
                        break;
                    case MessageAction message:
                        if (message.Level == MessageLevel.Warning)
                        {
                            AddWarning(context, message.Message);
                        }
                        else
                        {
                            Note(message.Message);
                        }

                        break;
                    case ApplyRegistryAction registry:
                        ApplyRegistry(context, registry);
                        break;
                    case UnhidePackagesAction unhide:
                        UnhidePackages(context, unhide, token);
                        break;
                    case DismPatternAction dynamic:
                        await RunDismPatternAsync(context, dynamic, token).ConfigureAwait(false);
                        break;
                    case HostedAction hosted:
                        await hosted.RunAsync(new HostedActionContext(this, context, lists: lists), token).ConfigureAwait(false);
                        break;
                    default:
                        throw new ExecutionActionException($"Type d'action non pris en charge par l'exécuteur : {action.GetType().Name}.");
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (ExecutionActionException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ExecutionActionException($"{ActionText.Title(action)} : {DescribeException(ex)}", ex);
            }
        }

        /// <summary>Dossiers de l'espace de travail laissés par une exécution précédente, avant la première étape.</summary>
        private void RestrictWorkspace()
        {
            if (WhatIf)
            {
                return;
            }

            foreach (var folder in WorkspaceFolders.Names.Select(name => WinPath.Combine(_plan.Layout.Root, name)).Where(Files.DirectoryExists))
            {
                RestrictFolderOf(folder);
            }

            NoteRights(_pendingRightsNote);
        }

        /// <summary>
        /// Réserve aux administrateurs le dossier de l'espace de travail qui contient ce chemin, une fois par exécution. Le dossier
        /// des montages l'est sans son contenu : les droits des fichiers d'une image montée font partie de l'image.
        /// </summary>
        private void RestrictFolderOf(string path)
        {
            if (WorkspaceFolders.FolderOf(_plan.Layout, path) is not { } folder || !_restricted.Add(folder))
            {
                return;
            }

            try
            {
                NoteRights(Files.RestrictDirectory(folder, contents: !WinPath.EqualsPath(folder, _plan.Layout.MountDirectory)));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // L'écriture qui suit dira pourquoi le dossier est inutilisable.
                NoteRights($"Droits de « {folder} » inchangés : {ex.Message}");
            }
        }

        /// <summary>Une seule ligne par exécution : la même réserve vaut souvent pour tous les dossiers (disque sans droits).</summary>
        private void NoteRights(string? note)
        {
            if (note is null || _rightsNoted)
            {
                return;
            }

            if (_log is null)
            {
                _pendingRightsNote ??= note;
                return;
            }

            _rightsNoted = true;
            Log(ExecutionLogLevel.Warning, note);
        }

        /// <summary>Simulation : description de l'action, sans aucun effet.</summary>
        private void Simulate(StepContext context, PlanAction action)
        {
            Note("[Simulation] " + ActionText.Title(action));
            foreach (var line in ActionText.Details(action, _masker))
            {
                Note("[Simulation]     " + line);
            }

            if (action is MessageAction { Level: MessageLevel.Warning } warning)
            {
                AddWarning(context, warning.Message);
            }
        }

        /// <summary>Exécute un processus avec nouvelles tentatives ; faux si l'échec est toléré (<see cref="RunProcessAction.AllowFailure"/>).</summary>
        private async Task<bool> RunProcessAsync(StepContext context, RunProcessAction action, CancellationToken token)
        {
            var successCodes = action.SuccessExitCodes.Count == 0 ? [0] : action.SuccessExitCodes;
            var attempts = 1 + Math.Max(0, action.Retries);
            var request = new ProcessRequest(action.FileName, action.Arguments ?? string.Empty)
            {
                WorkingDirectory = string.IsNullOrEmpty(action.WorkingDirectory) ? null : action.WorkingDirectory,
                Timeout = action.TimeoutSeconds is > 0 ? TimeSpan.FromSeconds(action.TimeoutSeconds.Value) : null,
                OutputKind = action.OutputKind,
                Processors = _processors,
            };
            var commandLine = "> " + ActionText.CommandLineText(action);
            var failure = string.Empty;
            string? busy = null;
            uint? errorCode = null;
            for (var attempt = 1; attempt <= attempts; attempt++)
            {
                token.ThrowIfCancellationRequested();
                Note(commandLine);
                errorCode = null;
                var tracker = new OutputTracker(this, action.OutputKind, action.FileName == _owner._tools.PowerShellPath);
                ProcessResult? result = null;
                try
                {
                    result = await _owner._runner.RunAsync(request, tracker.OnLine, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failure = DescribeException(ex);
                }

                foreach (var warning in tracker.Warnings)
                {
                    AddWarning(context, warning);
                }

                // Une action refaite après une réparation redit ce qu'elle avait déjà fait.
                foreach (var entry in tracker.Report.Where(e => context.Report?.Contains(Complete(context.Step, e)) != true).ToList())
                {
                    Contribute(context, entry);
                }

                if (result is not null)
                {
                    var isSuccess = !result.TimedOut && successCodes.Contains(result.ExitCode);
                    if (!result.TimedOut && ReportDrivers(context, tracker, isSuccess))
                    {
                        return true;
                    }

                    if (result.TimedOut)
                    {
                        failure = $"délai maximal dépassé ({action.TimeoutSeconds} s) : processus arrêté";
                    }
                    else if (successCodes.Contains(result.ExitCode))
                    {
                        if (result.ExitCode is 3010 or 1641)
                        {
                            _result.RebootRequired = true;
                            Note($"Code {result.ExitCode} : un redémarrage est requis pour finaliser l'opération.");
                        }

                        Log(ExecutionLogLevel.Info, $"Terminé : code {result.ExitCode} en {ActionText.Duration(result.Duration)}.");
                        return true;
                    }
                    else
                    {
                        failure = FailureText(result, tracker);
                        errorCode = Dism.Parsing.DismOutput.TryParseErrorCode(tracker.DismErrorCode, out var code) ? code : unchecked((uint)result.ExitCode);
                    }
                }

                if (attempt < attempts)
                {
                    var delay = TimeSpan.FromSeconds(Math.Max(0, action.RetryDelaySeconds));
                    Note($"Échec ({failure}) : nouvelle tentative {attempt + 1}/{attempts} dans {action.RetryDelaySeconds} s.");
                    if (await ExplainBusyMountAsync(action, errorCode, delay, token).ConfigureAwait(false) is { } holders)
                    {
                        Note(holders);
                    }

                    await _owner.DelayAsync(delay, token).ConfigureAwait(false);
                }
                else
                {
                    busy = await ExplainBusyMountAsync(action, errorCode, null, token).ConfigureAwait(false);
                }
            }

            var message = $"{ActionText.Title(action)} : {failure}" + (attempts > 1 ? $" (après {attempts} tentatives)" : string.Empty) + (busy is null ? string.Empty : ". " + busy);
            if (action.AllowFailure)
            {
                AddWarning(context, message + " — échec toléré.");
                return false;
            }

            throw new ExecutionActionException(message) { ErrorCode = errorCode, Reason = failure };
        }

        /// <summary>Ce qui tient le dossier de montage quand DISM le dit utilisé, cherché pendant la pause qui suit l'échec au plus.</summary>
        private async Task<string?> ExplainBusyMountAsync(RunProcessAction action, uint? code, TimeSpan? limit, CancellationToken token) =>
            action.OutputKind == ProcessOutputKind.Dism && code is { } known
                ? await BusyMount.ExplainAsync(_owner._services?.GetService(typeof(IMountHolders)) as IMountHolders, action.Arguments, known, limit, token).ConfigureAwait(false)
                : null;

        /// <summary>
        /// Une ligne de rapport par pilote. Un pilote refusé n'arrête pas la construction, même quand aucun n'est accepté : DISM les a tous traités. Rend
        /// vrai si la commande en échec est réglée ainsi ; une réponse interrompue reste un échec.
        /// </summary>
        private bool ReportDrivers(StepContext context, OutputTracker tracker, bool isSuccess)
        {
            var drivers = tracker.Drivers.ToList();
            if (drivers.Count == 0)
            {
                return false;
            }

            var refused = drivers.Where(d => !d.IsAdded).ToList();
            var isSettled = !isSuccess && refused.Count > 0 && drivers.Count == drivers[0].Count;
            foreach (var driver in drivers.Where(d => d.IsAdded))
            {
                Contribute(context, new ReportEntry(ReportSections.Drivers, ReportStatus.Added, WinPath.GetFileName(driver.Path)) { Detail = driver.Path });
            }

            // Le code final est celui du dernier refus : il n'explique sûrement qu'un refus unique.
            var code = refused.Count == 1 && tracker.DismErrorCode is { } text ? $" ({text}{(DismErrors.Find(text) is { } known ? " : " + known.Explanation : string.Empty)})" : string.Empty;
            foreach (var driver in refused)
            {
                Contribute(context, new ReportEntry(ReportSections.Drivers, ReportStatus.Refused, WinPath.GetFileName(driver.Path)) { Detail = $"{driver.Message}{code}\n{driver.Path}" });
                if (isSettled || isSuccess)
                {
                    AddWarning(context, $"Pilote refusé par DISM : {driver.Path}{code}");
                }
            }

            return isSettled;
        }

        private static string FailureText(ProcessResult result, OutputTracker tracker)
        {
            var text = "code de sortie " + ActionText.ExitCode(result.ExitCode);
            if (tracker.DismErrorCode is { } dismError
                && !string.Equals(dismError, $"0x{unchecked((uint)result.ExitCode):x8}", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(dismError, $"0x{unchecked((uint)result.ExitCode):x}", StringComparison.OrdinalIgnoreCase))
            {
                text += $" (erreur DISM {dismError})";
            }

            var context = tracker.LastLines;
            if (context.Count == 0)
            {
                context = ActionText.SplitLines(result.StandardError + "\n" + result.StandardOutput)
                    .Where(l => !string.IsNullOrWhiteSpace(l) && DismOutput.TryParseProgress(l) is null)
                    .TakeLast(FailureContextLines)
                    .ToList();
            }

            return context.Count == 0 ? text : $"{text} ; dernières lignes : {string.Join(" | ", context.Select(l => l.Trim()))}";
        }

        private async Task RunPowerShellAsync(StepContext context, PowerShellAction action, CancellationToken token)
        {
            var path = NextScriptPath(context.Step);
            RestrictFolderOf(path);
            if (ParentOf(path) is { } directory)
            {
                Files.CreateDirectory(directory);
            }

            var process = new RunProcessAction(_owner._tools.PowerShellPath, ActionText.PowerShellArguments + " " + CommandLine.QuoteAlways(path))
            {
                Description = ActionText.Title(action),
                TimeoutSeconds = action.TimeoutSeconds,
                AllowFailure = action.AllowFailure,
                OutputKind = action.OutputKind,
                SuccessExitCodes = [0, 3010],
            };
            var succeeded = false;
            try
            {
                using (Files.WriteHeldText(path, ScriptWarnings.Wrap(action.Script), TextFileEncoding.Utf8Bom))
                {
                    succeeded = await RunProcessAsync(context, process, token).ConfigureAwait(false);
                }
            }
            catch (ExecutionActionException ex) when (action.RefusalExitCode is { } refusal && ex.ErrorCode == unchecked((uint)refusal))
            {
                _refusedStepId = context.Step.Id;
                throw;
            }
            finally
            {
                if (succeeded && !_options.KeepTemporaryFiles)
                {
                    try
                    {
                        Files.Delete(path, recurse: false);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Log(ExecutionLogLevel.Warning, $"Script temporaire non supprimé ({path}) : {ex.Message}");
                    }
                }
                else
                {
                    Log(ExecutionLogLevel.Info, $"Script conservé : {path}");
                }
            }
        }

        /// <summary>
        /// Chemin du script temporaire d'une action PowerShell : <c>Temp\Scripts\&lt;étape&gt;[-n].ps1</c>, unique pendant
        /// l'exécution (sans tenir compte de la casse, comme NTFS).
        /// </summary>
        private string NextScriptPath(PlanStep step)
        {
            var stem = SafeFileName.From(step.Id, "script");
            var name = stem + ".ps1";
            for (var n = 2; !_scriptNames.Add(name); n++)
            {
                name = stem + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".ps1";
            }

            return WinPath.Combine(_plan.Layout.TempDirectory, "Scripts", name);
        }

        private void WriteFile(WriteTextFileAction action)
        {
            try
            {
                TextFileEncodings.EnsureEncodable(action.Content, action.Encoding, action.Path);
            }
            catch (InvalidDataException) when (action.Sensitive)
            {
                // Le message détaillé citerait un caractère du secret.
                throw new ExecutionActionException(SensitiveEncodingError(action));
            }

            if (!action.Overwrite && Files.FileExists(action.Path))
            {
                Note($"Fichier existant conservé : {action.Path}");
                return;
            }

            RestrictFolderOf(action.Path);
            var parent = ParentOf(action.Path);
            if (parent is not null && !Files.DirectoryExists(parent))
            {
                Files.CreateDirectory(parent);
            }

            try
            {
                Files.WriteAllText(action.Path, action.Content, action.Encoding);
            }
            catch (InvalidDataException) when (action.Sensitive)
            {
                throw new ExecutionActionException(SensitiveEncodingError(action));
            }

            Log(
                ExecutionLogLevel.Info,
                $"Fichier écrit : {action.Path} ({TextFileEncodings.DisplayName(action.Encoding)}, "
                + (action.Sensitive ? "contenu sensible non journalisé" : ActionText.Count(action.Content.Length, "caractère", "caractères")) + ").");
        }

        private static string SensitiveEncodingError(WriteTextFileAction action) =>
            $"{ActionText.Title(action)} : le contenu sensible n'est pas représentable en {TextFileEncodings.DisplayName(action.Encoding)}.";

        private void Copy(CopyAction action)
        {
            if (Files.FileExists(action.Source))
            {
                if (action.IntoExistingFolder && Files.DirectoryExists(action.Destination))
                {
                    action = action with { Destination = WinPath.Combine(action.Destination, WinPath.GetFileName(action.Source)) };
                }

                if (!action.Overwrite && Files.FileExists(action.Destination))
                {
                    Note($"Fichier existant conservé : {action.Destination}");
                    return;
                }

                var parent = ParentOf(action.Destination);
                if (parent is not null && !Files.DirectoryExists(parent))
                {
                    Files.CreateDirectory(parent);
                }

                Files.Copy(action.Source, action.Destination, recurse: false, overwrite: action.Overwrite);
            }
            else if (Files.DirectoryExists(action.Source))
            {
                Files.Copy(action.Source, action.Destination, action.Recurse, action.Overwrite);
            }
            else
            {
                throw new ExecutionActionException($"{ActionText.Title(action)} : source introuvable ({action.Source}).");
            }

            Log(ExecutionLogLevel.Info, $"Copié : {action.Source} → {action.Destination}" + (action.Sensitive ? " (contenu sensible non journalisé)" : string.Empty));
        }

        private async Task DeleteAsync(StepContext context, DeletePathAction action, CancellationToken token)
        {
            var isFile = Files.FileExists(action.Path);
            var isDirectory = !isFile && Files.DirectoryExists(action.Path);
            if (!isFile && !isDirectory)
            {
                if (action.IgnoreMissing)
                {
                    Log(ExecutionLogLevel.Info, $"Déjà absent : {action.Path}");
                    return;
                }

                throw new ExecutionActionException($"{ActionText.Title(action)} : chemin introuvable ({action.Path}).");
            }

            // D'un lien (jonction, lien symbolique), seul le lien est supprimé : takeown et icacls pourraient changer sa cible.
            if (action.TakeOwnership && !Files.IsLink(action.Path))
            {
                var recurse = isDirectory && action.Recurse && await RemoveLinksAsync(context, action.Path, token).ConfigureAwait(false);
                await TakeOwnershipAsync(context, action.Path, recurse, token).ConfigureAwait(false);
            }

            try
            {
                Files.Delete(action.Path, action.Recurse);
            }
            catch (Exception ex) when (action.AllowFailure && ex is IOException or UnauthorizedAccessException)
            {
                AddWarning(context, $"{action.Path} n'a pas pu être supprimé : {ex.Message}");
                return;
            }

            Log(ExecutionLogLevel.Info, $"Supprimé : {action.Path}");
        }

        /// <summary>
        /// Avant une prise de possession récursive, supprime les liens contenus dans le dossier (qui va être supprimé) :
        /// <c>icacls /T</c> change les droits du contenu de la cible d'une jonction. Or la cible des jonctions d'une image Windows
        /// est un chemin absolu (<c>C:\Users\Public\Music</c>…), donc un dossier de cet ordinateur.
        /// </summary>
        /// <returns>Faux s'il reste un lien : aucune commande récursive ne doit alors être lancée.</returns>
        private async Task<bool> RemoveLinksAsync(StepContext context, string path, CancellationToken token)
        {
            var granted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (Files.DeleteLinks(path) is { } refused)
            {
                if (!granted.Add(refused))
                {
                    AddWarning(context, $"Un lien (jonction) contenu dans {refused} n'a pas pu être supprimé : les droits du contenu de {path} ne sont pas modifiés, car ces commandes pourraient suivre le lien hors de l'image.");
                    return false;
                }

                // Dossier protégé : droits sur ce seul dossier, puis nouvelle tentative.
                await TakeOwnershipAsync(context, refused, recurse: false, token).ConfigureAwait(false);
            }

            return true;
        }

        /// <summary>
        /// <c>takeown /F … /A [/R /D o]</c> puis <c>icacls … /grant *S-1-5-32-544:F [/T] /C /Q</c> (groupe Administrateurs par
        /// SID, indépendant de la langue). Échecs tolérés : la suppression qui suit signale la vraie erreur.
        /// </summary>
        private async Task TakeOwnershipAsync(StepContext context, string path, bool recurse, CancellationToken token)
        {
            var takeown = "/F " + CommandLine.QuoteAlways(path) + " /A";
            if (recurse)
            {
                takeown += " /R /D " + await GetYesAnswerAsync(token).ConfigureAwait(false);
            }

            await RunProcessAsync(context, new RunProcessAction(_owner._tools.TakeownPath, takeown)
            {
                Description = $"Prendre possession de {path}",
                AllowFailure = true,
            }, token).ConfigureAwait(false);

            var icacls = CommandLine.QuoteAlways(path) + " /grant *S-1-5-32-544:F" + (recurse ? " /T" : string.Empty) + " /C /Q";
            await RunProcessAsync(context, new RunProcessAction(_owner._tools.IcaclsPath, icacls)
            {
                Description = $"Accorder le contrôle total aux Administrateurs sur {path}",
                AllowFailure = true,
            }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Réponse « oui » localisée attendue par <c>takeown /D</c> (« O » en français, « Y » en anglais) : lue dans l'invite
        /// de <c>choice</c> (<c>[O,N]?</c>), « Y » par défaut.
        /// </summary>
        private async Task<string> GetYesAnswerAsync(CancellationToken token)
        {
            if (_yesAnswer is not null)
            {
                return _yesAnswer;
            }

            var answer = "Y";
            try
            {
                var result = await _owner._runner.RunAsync(
                    new ProcessRequest(_owner._tools.CommandProcessorPath, "/d /c \"choice <nul 2>nul\"") { Timeout = TimeSpan.FromSeconds(30) },
                    null,
                    token).ConfigureAwait(false);
                var match = ChoicePrompt().Match(result.StandardOutput ?? string.Empty);
                if (match.Success)
                {
                    answer = match.Groups["yes"].Value.ToUpperInvariant();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log(ExecutionLogLevel.Warning, $"Réponse localisée de takeown indéterminée ({ex.Message}) : « Y » utilisé.");
            }

            _yesAnswer = answer;
            Log(ExecutionLogLevel.Info, $"Réponse affirmative de takeown pour la langue du système : {answer}");
            return answer;
        }

        [GeneratedRegex(@"\[(?<yes>\p{L}),\p{L}\]\?", RegexOptions.CultureInvariant)]
        private static partial Regex ChoicePrompt();

        private void ApplyRegistry(StepContext context, ApplyRegistryAction action)
        {
            if (RegistryOperationCheck.FirstProblem(action.Operations, _masker) is { } problem)
            {
                throw new ExecutionActionException($"{ActionText.Title(action)} : {problem}");
            }

            var registry = RequireRegistry(action);
            var controlSets = new List<string>();
            var operations = ControlSetResolver.Resolve(action.Operations, selectKey =>
            {
                var value = registry.ReadDword(selectKey, "Current");
                controlSets.Add($"{selectKey}\\Current = {(value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "absent (1 retenu)")}");
                return value;
            });
            foreach (var resolved in controlSets)
            {
                Log(ExecutionLogLevel.Info, "Jeu de contrôle : " + resolved);
            }

            foreach (var operation in operations)
            {
                Log(ExecutionLogLevel.Info, "  " + ActionText.Describe(operation, _masker));
            }

            var warnings = registry.Apply(operations, action.Verify);
            foreach (var warning in warnings)
            {
                AddWarning(context, warning);
            }

            Note($"{ActionText.Count(operations.Count, "opération", "opérations")} de registre appliquée{(operations.Count > 1 ? "s" : string.Empty)}.");
        }

        /// <summary>
        /// Avant un <c>reg load</c> sous un nom de NTLike : décharge la ruche qui occupe déjà ce nom (exécution précédente
        /// interrompue, déchargement antérieur en échec), faute de quoi le chargement échouerait. Un échec est toléré : le
        /// chargement qui suit signale la vraie erreur.
        /// </summary>
        private async Task ReleaseStaleHiveAsync(StepContext context, string mountKey, CancellationToken token)
        {
            if (_owner._registry is not { IsAvailable: true } registry)
            {
                return;
            }

            string? file;
            try
            {
                if (!registry.KeyExists(mountKey))
                {
                    return;
                }

                file = LoadedHiveFile(registry, mountKey);
            }
            catch (Exception ex)
            {
                Log(ExecutionLogLevel.Warning, $"État de {mountKey} indéterminé ({ex.Message}) : chargement tenté tel quel.");
                return;
            }

            if (file is null || OfflineHives.IsLoadedFrom(file, _plan.Layout.MountDirectory))
            {
                Note($"Une ruche est déjà chargée sous {mountKey}{(file is null ? string.Empty : $" ({file})")}, reste d'une exécution interrompue : déchargement préalable.");
            }
            else
            {
                AddWarning(context, $"La ruche d'un autre dossier de montage est déjà chargée sous {mountKey} ({file}) : déchargement préalable. Deux exécutions simultanées sur le même ordinateur ne sont pas prises en charge.");
            }

            await UnloadStaleHiveAsync(context, mountKey, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Décharge les ruches qu'une exécution interrompue, ou un DISM tué, a laissées chargées depuis le dossier de montage de cet
        /// espace de travail. Leur fichier resterait sinon verrouillé, ce qui empêche de démonter l'image. Les ruches d'un autre
        /// espace de travail ne sont pas touchées à ce stade.
        /// </summary>
        /// <param name="context">Étape au nom de laquelle les commandes sont lancées.</param>
        /// <param name="dismOnly">Seulement celles que DISM a chargées : avant un retour arrière, chaque étape a déjà déchargé les siennes.</param>
        /// <param name="token">Annulation.</param>
        private async Task ReleaseInterruptedHivesAsync(StepContext context, bool dismOnly, CancellationToken token)
        {
            if (WhatIf || _owner._registry is not { IsAvailable: true } registry)
            {
                return;
            }

            List<(string MountKey, string? File)> hives;
            try
            {
                hives = [.. registry.GetValueNames(OfflineHives.LoadedHivesKey)
                    .Select(OfflineHives.InterruptedRoot).OfType<string>()
                    .Where(root => !dismOnly || OfflineHives.IsDismRoot(root))
                    .Select(root => (root, LoadedHiveFile(registry, root)))];
            }
            catch (Exception ex)
            {
                Log(ExecutionLogLevel.Info, $"Ruches restées chargées : recherche impossible ({ex.Message}).");
                return;
            }

            foreach (var (mountKey, file) in hives.Where(h => OfflineHives.IsLoadedFrom(h.File, _plan.Layout.MountDirectory)))
            {
                Note($"La ruche {mountKey} ({file}) est restée chargée après une exécution interrompue : déchargement.");
                await UnloadStaleHiveAsync(context, mountKey, token).ConfigureAwait(false);
            }
        }

        private static string? LoadedHiveFile(IRegistryEditor registry, string mountKey) =>
            registry.ReadString(OfflineHives.LoadedHivesKey, OfflineHives.LoadedHiveValueName(mountKey));

        private async Task UnloadStaleHiveAsync(StepContext context, string mountKey, CancellationToken token) =>
            await RunProcessAsync(
                context,
                RegCommands.Unload(_owner._tools, mountKey) with { Description = $"Décharger la ruche résiduelle {mountKey}", AllowFailure = true },
                token).ConfigureAwait(false);

        private IRegistryEditor RequireRegistry(PlanAction action) =>
            _owner._registry is { IsAvailable: true } registry
                ? registry
                : throw new ExecutionActionException(
                    $"{ActionText.Title(action)} : aucun éditeur de registre natif n'est disponible (exécution sous Windows, en administrateur, requise).");

        /// <summary>
        /// Démasque les paquets CBS de la ruche montée : une ligne de bilan ; les paquets non modifiés sont détaillés dans le
        /// journal et résumés en un avertissement (l'action n'échoue que si aucun paquet n'est trouvé ou modifiable).
        /// </summary>
        private void UnhidePackages(StepContext context, UnhidePackagesAction action, CancellationToken token)
        {
            const int citedFailures = 3;
            if (CbsPackages.MountKeyProblem(action.SoftwareMountKey) is { } problem)
            {
                throw new ExecutionActionException($"{ActionText.Title(action)} : {problem}.");
            }

            var result = RequireRegistry(action).UnhidePackages(action.SoftwareMountKey, token);
            Note(result.Summary);
            foreach (var failure in result.Failures)
            {
                Log(ExecutionLogLevel.Warning, "Paquet CBS non modifié : " + failure);
            }

            if (result.Error is { } error)
            {
                throw new ExecutionActionException($"{ActionText.Title(action)} : {error}");
            }

            if (result.Failures.Count > 0)
            {
                AddWarning(context, $"{ActionText.Count(result.Failures.Count, "paquet CBS non modifié", "paquets CBS non modifiés")} : "
                                    + string.Join(" ; ", result.Failures.Take(citedFailures))
                                    + (result.Failures.Count > citedFailures ? " ; … (liste complète dans le journal)." : "."));
            }
        }

        /// <summary><c>CBS_E_INVALID_PACKAGE</c> : dism.exe ne trouve pas le paquet demandé.</summary>
        private const uint InvalidPackageError = 0x800F0805;

        private async Task RunDismPatternAsync(StepContext context, DismPatternAction action, CancellationToken token)
        {
            var kind = DismPatternMatcher.KindLabel(action);
            var patterns = RemovalPatterns.Parse(action.Patterns).All;
            if (patterns.All(RemovalPatterns.IsKeep))
            {
                AddWarning(context, $"{ActionText.Title(action)} : aucun motif indiqué, action ignorée.");
                return;
            }

            var section = action switch
            {
                DisableFeaturesAction => ReportSections.Features,
                RemoveDriversAction => ReportSections.Drivers,
                _ => ReportSections.Components,
            };
            var done = action is DisableFeaturesAction { RemovePayload: false } ? ReportStatus.Changed : ReportStatus.Removed;
            var image = DismImageRef.Offline(action.ImagePath);
            Log(ExecutionLogLevel.Info, $"Lecture des {kind} de l'image {action.ImagePath} (motifs : {string.Join(", ", patterns)}).");
            DismPatternMatches matches;
            try
            {
                var dism = _owner._dism;
                matches = action switch
                {
                    RemoveProvisionedAppxAction appx => DismPatternMatcher.Match(appx, await dism.GetProvisionedAppxAsync(image, token).ConfigureAwait(false)),
                    RemoveCapabilitiesAction capabilities => DismPatternMatcher.Match(capabilities, await dism.GetCapabilitiesAsync(image, token).ConfigureAwait(false)),
                    DisableFeaturesAction features => DismPatternMatcher.Match(features, await dism.GetFeaturesAsync(image, token).ConfigureAwait(false)),
                    RemovePackagesAction packages => DismPatternMatcher.Match(packages, await dism.GetPackagesAsync(image, token).ConfigureAwait(false)),
                    RemoveDriversAction drivers => DismPatternMatcher.Match(drivers, await dism.GetDriversAsync(image, includeInbox: false, token).ConfigureAwait(false)),
                    _ => throw new ExecutionActionException($"Action DISM dynamique non prise en charge : {action.GetType().Name}."),
                };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (ExecutionActionException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failure = $"Impossible de lister les {kind} de l'image {action.ImagePath} : {DescribeException(ex)}";
                if (!action.MayBeUnsupported || ex is not DismException)
                {
                    throw new ExecutionActionException(failure, ex);
                }

                AddWarning(context, failure);
                ContributeAll(patterns.Where(p => !RemovalPatterns.IsKeep(p)), ReportStatus.Refused);
                return;
            }

            foreach (var function in matches.Kept.GroupBy(k => k.Purpose, StringComparer.OrdinalIgnoreCase))
            {
                Note($"Conservé pour {function.Key} : {string.Join(", ", function.Select(k => k.Name))}.");
            }

            if (matches.Count == 0 && action.Returned)
            {
                Note($"Rien n'est revenu parmi les {kind}.");
                return;
            }

            if (matches.Count == 0 && matches.Kept.Count > 0)
            {
                return;
            }

            if (matches.Count == 0)
            {
                AddWarning(context, $"Aucun élément ne correspond aux motifs « {string.Join(", ", patterns)} » parmi les {kind} de l'image {action.ImagePath}.");
                ContributeAll(patterns.Where(p => !RemovalPatterns.IsKeep(p)), ReportStatus.NotFound);
                return;
            }

            if (action.Returned)
            {
                Note($"Revenus ou restés après les ajouts, retirés : {string.Join(", ", matches.Select(m => m.DisplayName))}.");
            }

            if (matches.UnmatchedPatterns.Count > 0 && !action.Returned)
            {
                Note($"Motifs sans correspondance : {string.Join(", ", matches.UnmatchedPatterns)}.");
                ContributeAll(matches.UnmatchedPatterns, ReportStatus.NotFound);
            }

            Note($"{ActionText.Count(matches.Count, "élément retenu", "éléments retenus")} : {string.Join(", ", matches.Select(m => m.DisplayName))}.");
            var failures = 0;
            var removed = 0;
            foreach (var match in matches)
            {
                token.ThrowIfCancellationRequested();
                var command = new RunProcessAction(_owner._tools.DismPath, DismPatternMatcher.RemoveArguments(action, match.Name, _plan.Layout))
                {
                    Description = $"{ActionText.ItemVerb(action)} {match.Name}",
                    SuccessExitCodes = DismCommand.SuccessCodes,
                    OutputKind = ProcessOutputKind.Dism,
                };
                try
                {
                    await RunProcessAsync(context, command, token).ConfigureAwait(false);
                    removed++;
                    Contribute(context, new ReportEntry(section, done, match.DisplayName) { Detail = Identity(match) });
                }
                catch (ExecutionActionException ex)
                {
                    if (removed > 0 && ex.ErrorCode == InvalidPackageError && action is RemovePackagesAction packages
                        && await IsPackageAbsentAsync(packages, match.Name, token).ConfigureAwait(false))
                    {
                        removed++;
                        Note($"Déjà retiré avec un autre paquet : {match.Name}.");
                        Contribute(context, new ReportEntry(section, done, match.DisplayName) { Detail = Identity(match) });
                        continue;
                    }

                    Contribute(context, new ReportEntry(section, ReportStatus.Refused, match.DisplayName) { Detail = ex.Reason ?? ex.Message });
                    if (!action.ContinueOnItemError)
                    {
                        throw;
                    }

                    failures++;
                    AddWarning(context, ex.Message);
                }
            }

            Note(ActionText.RemovalResult(action, removed, failures));

            void ContributeAll(IEnumerable<string> names, ReportStatus status)
            {
                foreach (var name in names)
                {
                    Contribute(context, new ReportEntry(section, status, name));
                }
            }

            string? Identity(DismPatternMatch match) => action.Returned ? "Revenu ou resté après les ajouts" : match.Name == match.DisplayName ? null : match.Name;
        }

        /// <summary>Relit les paquets de l'image ; faux aussi si la liste est illisible.</summary>
        private async Task<bool> IsPackageAbsentAsync(RemovePackagesAction action, string identity, CancellationToken token)
        {
            try
            {
                var packages = await _owner._dism.GetPackagesAsync(DismImageRef.Offline(action.ImagePath), token).ConfigureAwait(false);
                return DismPatternMatcher.Match(action with { Patterns = [identity] }, packages).Count == 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                return false;
            }
        }

        /// <summary>Dossier parent d'un chemin de l'hôte, sans tenir compte du séparateur (<c>\</c> ou <c>/</c>).</summary>
        internal static string? ParentOf(string path)
        {
            var trimmed = path.TrimEnd('\\', '/');
            var index = trimmed.LastIndexOfAny(['\\', '/']);
            if (index < 0)
            {
                return null;
            }

            if (index == 0)
            {
                return trimmed[..1];
            }

            if (index == 2 && trimmed[1] == ':')
            {
                return trimmed[..3];
            }

            return trimmed[..index];
        }

        /// <summary>Suit la sortie d'un processus : progression DISM, dernières lignes, code « Error: 0x… ».</summary>
        private sealed class OutputTracker
        {
            private readonly Run _run;
            private readonly ProcessOutputKind _kind;
            private readonly bool _powerShell;
            private readonly Queue<string> _lastLines = new();

            public OutputTracker(Run run, ProcessOutputKind kind, bool powerShell)
            {
                _run = run;
                _kind = kind;
                _powerShell = powerShell;
            }

            public string? DismErrorCode { get; private set; }

            /// <summary>Avertissements écrits par le programme (<see cref="PowerShellAction.WarningPrefix"/>).</summary>
            public System.Collections.Concurrent.ConcurrentQueue<string> Warnings { get; } = new();

            /// <summary>Lignes données au rapport de construction (<see cref="ReportEntry.LinePrefix"/>).</summary>
            public System.Collections.Concurrent.ConcurrentQueue<ReportEntry> Report { get; } = new();

            /// <summary>Pilotes traités par <c>/Add-Driver</c>.</summary>
            public System.Collections.Concurrent.ConcurrentQueue<Dism.Parsing.DismDriverResult> Drivers { get; } = new();

            public IReadOnlyList<string> LastLines => _lastLines.ToList();

            public void OnLine(string line)
            {
                if (_kind == ProcessOutputKind.Dism)
                {
                    if (DismOutput.TryParseProgress(line) is { } percent)
                    {
                        _run._observer.Progress(percent);
                        return;
                    }

                    if (DismOutput.TryParseErrorCode(line) is { } code)
                    {
                        DismErrorCode = code;
                    }

                    if (Dism.Parsing.DismDriverResult.TryParse(line) is { } driver)
                    {
                        Drivers.Enqueue(driver);
                    }
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    return;
                }

                var text = line.TrimEnd();
                if (text.StartsWith(PowerShellAction.WarningPrefix, StringComparison.Ordinal))
                {
                    Warnings.Enqueue(text[PowerShellAction.WarningPrefix.Length..]);
                    return;
                }

                if (ReportEntry.TryParse(text) is { } entry)
                {
                    Report.Enqueue(entry);
                    return;
                }

                if (_powerShell && text.StartsWith(ScriptWarnings.EnglishPrefix, StringComparison.Ordinal))
                {
                    Warnings.Enqueue(text[ScriptWarnings.EnglishPrefix.Length..]);
                    return;
                }

                _lastLines.Enqueue(text);
                while (_lastLines.Count > FailureContextLines)
                {
                    _lastLines.Dequeue();
                }

                _run.Log(ExecutionLogLevel.Output, text);
                _run._observer.Output(text);
            }
        }
    }
}
