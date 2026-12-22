namespace Ntlike.Core.Presets;

/// <summary>Moment de la construction où une commande libre est exécutée.</summary>
public enum BuildStage
{
    /// <summary>Avant toute préparation.</summary>
    BeforeBuild,

    /// <summary>Support et image d'installation prêts, avant le premier montage.</summary>
    SourceReady,

    /// <summary>Édition montée, avant toute modification.</summary>
    ImageMounted,

    /// <summary>Ruches de l'édition chargées, après les réglages de registre du preset.</summary>
    RegistryLoaded,

    /// <summary>Édition modifiée, avant son démontage.</summary>
    BeforeUnmount,

    /// <summary>Winre.wim monté.</summary>
    WinREMounted,

    /// <summary>boot.wim index 1 (Windows PE) monté.</summary>
    WinPEMounted,

    /// <summary>boot.wim index 2 (programme d'installation) monté.</summary>
    SetupMounted,

    /// <summary>Support terminé, avant la création de l'ISO.</summary>
    MediaReady,

    /// <summary>Tout est produit.</summary>
    AfterBuild,
}

/// <summary>Langage d'une commande libre.</summary>
public enum BuildCommandKind
{
    PowerShell,
    Cmd,

    /// <summary>Une ligne d'arguments par appel de dism.exe ; <c>/Image</c> est ajouté pour une image montée.</summary>
    Dism,
}

/// <summary>
/// Commande libre exécutée sur l'ordinateur de construction, sans contrôle ni restriction. Les jetons <c>{mount}</c>,
/// <c>{media}</c>, <c>{workspace}</c>, <c>{output}</c>, <c>{temp}</c>, <c>{preset}</c>, <c>{index}</c>, <c>{edition}</c>,
/// <c>{architecture}</c> et <c>{build}</c> sont remplacés, et les mêmes valeurs sont fournies en variables d'environnement
/// (<c>NTLIKE_MOUNT</c>, <c>NTLIKE_MEDIA</c>…).
/// </summary>
public sealed class BuildCommandItem
{
    public string Name { get; set; } = string.Empty;

    public BuildStage Stage { get; set; } = BuildStage.BeforeUnmount;

    public BuildCommandKind Kind { get; set; } = BuildCommandKind.PowerShell;

    /// <summary>
    /// Script ou programme existant ; pour <see cref="BuildCommandKind.Dism"/>, liste d'arguments. Ignoré si
    /// <see cref="Content"/> est renseigné.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>Contenu en ligne.</summary>
    public string? Content { get; set; }

    /// <summary>Arguments du script ou du programme.</summary>
    public string? Arguments { get; set; }

    /// <summary>Codes de sortie considérés comme un succès.</summary>
    public List<int> SuccessExitCodes { get; set; } = new() { 0 };

    /// <summary>Un échec n'interrompt pas la construction.</summary>
    public bool ContinueOnError { get; set; }

    /// <summary>Délai maximal en minutes ; 0 = illimité.</summary>
    public int TimeoutMinutes { get; set; }

    public bool Enabled { get; set; } = true;
}
