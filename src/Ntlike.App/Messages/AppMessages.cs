namespace Ntlike.App.Messages;

/// <summary>Demande d'ouverture d'un preset (ex. depuis la liste des récents). Gérée par MainViewModel.</summary>
/// <remarks>Envoyer via l'<c>IMessenger</c> injecté : <c>_messenger.Send(new OpenPresetRequest(path))</c>.</remarks>
public sealed record OpenPresetRequest(string Path);

/// <summary>Demande d'import d'un fichier ou d'un dossier de réglages, reconnu à son contenu. Gérée par MainViewModel.</summary>
public sealed record ImportFileRequest(string Path);

/// <summary>Demande de navigation vers une page (type concret de PageViewModel). Gérée par MainViewModel.</summary>
public sealed record NavigateToPageRequest(Type PageType);

/// <summary>
/// Demande de navigation vers une page désignée par le nom court de son type (ex. <c>"SourceViewModel"</c>), pour les pages
/// qui ne référencent pas le type cible. Gérée par MainViewModel ; ignorée si la page n'existe pas.
/// </summary>
public sealed record NavigateToPageNamedRequest(string PageTypeName);

/// <summary>Notification : le contenu de l'image montée a changé (après une opération), les listes doivent être relues.</summary>
public sealed record ImageContentsChanged;

/// <summary>
/// Demande d'ouverture d'une image Windows ou Linux (fichier ou dossier) comme source du projet : la page « Source »
/// est affichée et charge l'image. Gérée par MainViewModel.
/// </summary>
public sealed record OpenSourceRequest(string Path);
