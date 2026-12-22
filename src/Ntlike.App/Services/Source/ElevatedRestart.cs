namespace Ntlike.App.Services.Source;

/// <summary>Relance de NTLike en administrateur, avec le preset ouvert.</summary>
public static class ElevatedRestart
{
    private const string Title = "Relancer en administrateur";

    /// <summary>Demande l'abandon des modifications s'il y en a, puis lance la nouvelle instance ; un refus ou un échec est signalé.</summary>
    public static void Run(ProjectSession session, IToolStatusProvider tools, IDialogService dialogs, ActivityLog log)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(log);
        if (session.IsDirty && !dialogs.Confirm(Title, $"Relancer NTLike ?\nLes modifications non enregistrées de « {session.Preset.Name} » seront perdues."))
        {
            return;
        }

        try
        {
            if (tools.RestartElevated())
            {
                // L'abandon des modifications vient d'être accepté : la fermeture de cette fenêtre ne doit pas le redemander.
                session.IsDirty = false;
            }
            else
            {
                log.Info("Relance en administrateur annulée.");
            }
        }
        catch (InvalidOperationException ex)
        {
            log.Warning($"Relance en administrateur impossible : {ex.Message}");
            dialogs.ShowError(Title, ex.Message);
        }
    }
}
