namespace Ntlike.Core.Linux.Desktop;

/// <summary>Bureau (<c>linux.desktop</c>). Les réglages valent pour tous les nouveaux comptes.</summary>
public sealed class LinuxDesktopOptions
{
    /// <summary>
    /// Environnement installé et choisi (<c>gnome</c>, <c>kde</c>, <c>xfce</c>, <c>cinnamon</c>, <c>mate</c>, <c>lxqt</c>, <c>budgie</c>, ou
    /// un paquet des dépôts) ; null = celui de l'image.
    /// </summary>
    public string? Environment { get; set; }

    /// <summary>Environnements retirés.</summary>
    public List<string> RemoveEnvironments { get; set; } = new();

    /// <summary>Session proposée par défaut (<c>ubuntu</c>, <c>plasma</c>) ; null = celle de l'environnement.</summary>
    public string? Session { get; set; }

    /// <summary>Compte dont la session s'ouvre sans mot de passe.</summary>
    public string? AutoLogin { get; set; }

    /// <summary>Passe l'assistant de première ouverture de session.</summary>
    public bool SkipWelcome { get; set; }

    /// <summary>Image de fond : fichier de l'ordinateur, ou chemin de l'image sous <c>/usr</c>, <c>/opt</c>, <c>/srv</c> ou <c>/var</c>.</summary>
    public string? Wallpaper { get; set; }

    /// <summary>Image de l'écran de verrouillage ; null = celle du fond.</summary>
    public string? LockScreen { get; set; }

    /// <summary>Image de l'écran de connexion.</summary>
    public string? LoginScreen { get; set; }

    /// <summary>Image des comptes, présents et à venir ; celle d'un compte (<c>identity.accounts</c>) l'emporte.</summary>
    public string? UserPicture { get; set; }

    /// <summary>Apparence sombre (<c>true</c>) ou claire (<c>false</c>) ; null = inchangée.</summary>
    public bool? Dark { get; set; }

    /// <summary>Thème des fenêtres.</summary>
    public string? Theme { get; set; }

    /// <summary>Thème des icônes.</summary>
    public string? IconTheme { get; set; }

    /// <summary>Applications épinglées, dans l'ordre (<c>firefox.desktop</c>) ; null = inchangées.</summary>
    public List<string>? Favorites { get; set; }

    /// <summary>Applications par défaut.</summary>
    public List<LinuxDefaultApplication> DefaultApplications { get; set; } = new();

    /// <summary>Raccourcis du menu ou du bureau, et programmes lancés à chaque session.</summary>
    public List<LinuxShortcut> Shortcuts { get; set; } = new();

    /// <summary>Programmes que l'image lance à chaque session et qui ne le sont plus (<c>update-notifier.desktop</c>).</summary>
    public List<string> RemoveAutostart { get; set; } = new();

    /// <summary>Polices ajoutées : fichiers ou dossiers de l'ordinateur.</summary>
    public List<string> Fonts { get; set; } = new();

    /// <summary>Clés de la base dconf (GNOME, Cinnamon, MATE, Budgie).</summary>
    public List<LinuxDconfValue> Dconf { get; set; } = new();
}

/// <summary>Application par défaut d'un type de fichier.</summary>
public sealed class LinuxDefaultApplication
{
    /// <summary>Type (<c>application/pdf</c>, <c>x-scheme-handler/https</c>).</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Application (<c>firefox.desktop</c>).</summary>
    public string Application { get; set; } = string.Empty;
}

/// <summary>Raccourci.</summary>
public sealed class LinuxShortcut
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Commande, dossier ou adresse.</summary>
    public string Target { get; set; } = string.Empty;

    /// <summary>Icône : nom du thème, chemin de l'image ou fichier de l'ordinateur.</summary>
    public string? Icon { get; set; }

    /// <summary>Le raccourci est aussi sur le bureau.</summary>
    public bool OnDesktop { get; set; } = true;

    /// <summary>Le raccourci est dans le menu des applications.</summary>
    public bool InMenu { get; set; } = true;

    /// <summary>La cible s'ouvre à chaque ouverture de session.</summary>
    public bool AtLogin { get; set; }

    /// <summary>La commande s'exécute dans un terminal.</summary>
    public bool Terminal { get; set; }
}

/// <summary>Clé dconf.</summary>
public sealed class LinuxDconfValue
{
    /// <summary>Clé complète (<c>/org/gnome/desktop/interface/clock-show-seconds</c>).</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Valeur au format GVariant (<c>true</c>, <c>'texte'</c>, <c>uint32 5</c>).</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>L'utilisateur ne peut pas la changer.</summary>
    public bool Locked { get; set; }

    /// <summary>La clé vaut pour l'écran de connexion (GDM), pas pour les comptes.</summary>
    public bool LoginScreen { get; set; }
}
