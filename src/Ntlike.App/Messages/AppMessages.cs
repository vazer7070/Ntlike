namespace Ntlike.App.Messages;

/// <summary>Demande d'ouverture d'un preset (ex. depuis la liste des récents). Gérée par MainViewModel.</summary>
/// <remarks>Envoyer via l'<c>IMessenger</c> injecté : <c>_messenger.Send(new OpenPresetRequest(path))</c>.</remarks>
public sealed record OpenPresetRequest(string Path);

/// <summary>Demande de navigation vers une page (type concret de PageViewModel). Gérée par MainViewModel.</summary>
public sealed record NavigateToPageRequest(Type PageType);

/// <summary>Notification : le contenu de l'image montée a changé (après une opération), les listes doivent être relues.</summary>
public sealed record ImageContentsChanged;
