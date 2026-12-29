using Ntlike.App.Services.Source;
using Ntlike.Core.Assistants;
using Ntlike.Core.Presets;

namespace Ntlike.App.Services.History;

/// <summary>
/// Donne le preset ouvert à <c>ntlike mcp</c> : la personne voit chaque changement d'un assistant sur sa page, et « Annuler » le défait
/// comme les siens.
/// </summary>
public sealed class AssistantLinkService
{
    private const string Prefix = "Assistant : ";

    private readonly ProjectSession _session;
    private readonly PresetDocumentService _presets;
    private readonly UndoService _undo;
    private readonly IUiDispatcher _dispatcher;
    private readonly ActivityLog _log;
    private readonly AppLifetime _lifetime;

    public AssistantLinkService(ProjectSession session, PresetDocumentService presets, UndoService undo, IUiDispatcher dispatcher, ActivityLog log, AppLifetime lifetime)
    {
        (_session, _presets, _undo, _dispatcher, _log, _lifetime) = (session, presets, undo, dispatcher, log, lifetime);
    }

    /// <summary>Ouvre le canal jusqu'à la fermeture de la fenêtre.</summary>
    /// <param name="name">Début du nom du canal ; null : celui de l'utilisateur.</param>
    public Task Start(string? name = null)
    {
        var closed = new CancellationTokenSource();
        var serving = Task.Run(() => PresetLink.ServeAsync(AnswerAsync, name, closed.Token));
        _lifetime.AddShutdownTask("canal des assistants", async token =>
        {
            await closed.CancelAsync().ConfigureAwait(false);
            await serving.WaitAsync(token).ConfigureAwait(false);
            closed.Dispose();
        });
        return serving;
    }

    /// <summary>Répond à une demande sur le fil de l'interface.</summary>
    public async Task<PresetLinkAnswer> AnswerAsync(PresetLinkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        PresetLinkAnswer? answer = null;
        await _dispatcher.InvokeAsync(() => answer = Answer(request)).ConfigureAwait(false);
        return answer ?? new PresetLinkAnswer { Error = "NTLike se ferme." };
    }

    private PresetLinkAnswer Answer(PresetLinkRequest request)
    {
        // La saisie en cours de la personne compte aussi, et reste une modification à part.
        _undo.Seal();
        var current = Current();
        switch (request.Action)
        {
            case PresetLinkAction.Read:
                return current;
            case PresetLinkAction.Replace:
                if (request.Version != current.Version)
                {
                    return new PresetLinkAnswer { Error = "Le preset a changé depuis sa lecture ; il faut le relire." };
                }

                Preset preset;
                try
                {
                    preset = PresetSerializer.Load(request.Content ?? string.Empty).Preset;
                }
                catch (PresetFormatException ex)
                {
                    return new PresetLinkAnswer { Error = ex.Message };
                }

                var name = Prefix + (string.IsNullOrWhiteSpace(request.Name) ? "modification" : request.Name.Trim());
                _presets.ReplaceContent(preset, name);
                _undo.Seal();
                _log.Info(name);
                return Current();
            case PresetLinkAction.Undo:
                // Une modification faite ensuite par la personne n'est pas à l'assistant.
                if (_undo.UndoText?.Contains("« " + Prefix, StringComparison.Ordinal) != true)
                {
                    return new PresetLinkAnswer { Error = "La dernière modification ne vient pas d'un assistant." };
                }

                _undo.Undo();
                _log.Info(Prefix + "modification annulée");
                return Current();
            default:
                return new PresetLinkAnswer { Error = "Demande inconnue." };
        }
    }

    private PresetLinkAnswer Current() => PresetLinkAnswer.Of(_session.Preset, _session.PresetPath, _session.IsDirty);
}
