using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ntlike.App.Services.Deploy;
using Ntlike.App.ViewModels.Shared;
using Ntlike.Core.Presets;

namespace Ntlike.App.ViewModels.Deploy;

/// <summary>Accès SSH à une machine de FOG : le serveur, ou le nœud de stockage qui garde l'image.</summary>
/// <remarks>Vue : <c>FogSshAccessView</c>.</remarks>
public sealed partial class FogSshAccessViewModel : ObservableObject
{
    private readonly FogContext _context;
    private readonly FogOperation _operation;
    private readonly Func<FogSshOptions> _options;
    private readonly Func<string?> _placeholder;
    private readonly Action _changed;
    private readonly TypedTexts _typed = new();

    /// <param name="text">Libellé de la case qui l'active.</param>
    /// <param name="context">Services de la page.</param>
    /// <param name="operation">Opération de la section.</param>
    /// <param name="options">Options du preset ouvert.</param>
    /// <param name="placeholder">Hôte retenu quand le champ est vide.</param>
    /// <param name="changed">Appelé après une écriture.</param>
    public FogSshAccessViewModel(string text, FogContext context, FogOperation operation, Func<FogSshOptions> options, Func<string?> placeholder, Action changed)
    {
        Text = text;
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _operation = operation ?? throw new ArgumentNullException(nameof(operation));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _placeholder = placeholder ?? throw new ArgumentNullException(nameof(placeholder));
        _changed = changed ?? throw new ArgumentNullException(nameof(changed));
        Password = new FogSecretFieldViewModel("Mot de passe", context.Protectors, () => Options.Password, v => Options.Password = v, changed);
    }

    public string Text { get; }

    /// <summary>Les champs ne se montrent qu'une fois la case cochée.</summary>
    public bool IsCompact { get; init; }

    public bool HasFields => !IsCompact || Enabled;

    private FogSshOptions Options => _options();

    public bool Enabled
    {
        get => Options.Enabled;
        set
        {
            Change(Options.Enabled, value, o => o.Enabled = value, nameof(Enabled));
            OnPropertyChanged(nameof(HasFields));
        }
    }

    public string? Host
    {
        get => _typed.Show(Options.Host);
        set
        {
            var host = _typed.Keep(value, Optional(value));
            Change(Options.Host, host, o => o.Host = host, nameof(Host));
        }
    }

    public string? HostPlaceholder => _placeholder();

    public int Port
    {
        get => Options.Port;
        set => Change(Options.Port, value, o => o.Port = value, nameof(Port));
    }

    public string? UserName
    {
        get => Options.UserName;
        set => Change(Options.UserName, Verbatim(value), o => o.UserName = Verbatim(value), nameof(UserName));
    }

    /// <summary>Mot de passe du compte, ou de la clé privée.</summary>
    public FogSecretFieldViewModel Password { get; }

    public string? KeyFile
    {
        get => Options.KeyFile;
        set => Change(Options.KeyFile, Verbatim(value), o => o.KeyFile = Verbatim(value), nameof(KeyFile));
    }

    public string? Fingerprint
    {
        get => _typed.Show(Options.HostKeyFingerprint);
        set
        {
            var fingerprint = _typed.Keep(value, Optional(value));
            Change(Options.HostKeyFingerprint, fingerprint, o => o.HostKeyFingerprint = fingerprint, nameof(Fingerprint));
        }
    }

    [RelayCommand]
    private void BrowseKey()
    {
        if (_context.Dialogs.OpenFile("Clé privée", "Tous les fichiers (*.*)|*.*") is { } path)
        {
            KeyFile = path;
        }
    }

    /// <summary>Lit la clé du serveur et retient son empreinte.</summary>
    [RelayCommand]
    private async Task AcceptKeyAsync()
    {
        string? fingerprint = null;
        var done = await _operation.RunAsync("Clé du serveur", async (_, token) =>
        {
            var host = Options.Host ?? HostPlaceholder ?? throw new InvalidOperationException("Indiquez l'adresse du serveur.");
            fingerprint = await _context.Access.ReadSshKeyAsync(host, Port, token);
        });
        if (done)
        {
            Fingerprint = fingerprint;
        }
    }

    /// <summary>Relit le preset.</summary>
    public void Reload()
    {
        Password.Reload();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>L'hôte retenu sans saisie a pu changer.</summary>
    public void RefreshPlaceholder() => OnPropertyChanged(nameof(HostPlaceholder));

    private void Change<T>(T current, T value, Action<FogSshOptions> write, string property)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            write(Options);
            OnPropertyChanged(property);
            _changed();
        }
    }

    private static string? Optional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Texte gardé tel quel pendant la frappe ; le moteur en retire les espaces.</summary>
    private static string? Verbatim(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
}
