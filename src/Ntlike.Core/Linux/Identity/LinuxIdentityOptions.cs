using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Identity;

/// <summary>Nom, langue, clavier, heure et comptes (<c>linux.identity</c>). Sert aussi aux réponses de l'installeur.</summary>
public sealed class LinuxIdentityOptions
{
    /// <summary>Nom de l'ordinateur ; les jetons (<c>{SERIAL:8}</c>, <c>{MAC:6}</c>, <c>{RAND:4}</c>, <c>{ASSET}</c>) sont calculés sur chaque poste.</summary>
    public string? HostName { get; set; }

    /// <summary>Langue du système (<c>fr_FR.UTF-8</c>).</summary>
    public string? Language { get; set; }

    /// <summary>Langues disponibles en plus.</summary>
    public List<string> Locales { get; set; } = new();

    /// <summary>Ajoute depuis les dépôts les traductions de ces langues.</summary>
    public bool LanguagePacks { get; set; } = true;

    /// <summary>Clavier (<c>fr</c>).</summary>
    public string? KeyboardLayout { get; set; }

    /// <summary>Variante du clavier (<c>oss</c>, <c>bepo</c>).</summary>
    public string? KeyboardVariant { get; set; }

    /// <summary>Options du clavier (<c>ctrl:nocaps,grp:alt_shift_toggle</c>).</summary>
    public string? KeyboardOptions { get; set; }

    /// <summary>Fuseau horaire (<c>Europe/Paris</c>).</summary>
    public string? TimeZone { get; set; }

    /// <summary>Serveurs de temps.</summary>
    public List<string> TimeServers { get; set; } = new();

    /// <summary>Comptes créés.</summary>
    public List<LinuxAccount> Accounts { get; set; } = new();

    /// <summary>Comptes retirés, avec leur dossier.</summary>
    public List<string> RemoveAccounts { get; set; } = new();

    /// <summary>Groupes créés.</summary>
    public List<LinuxGroup> Groups { get; set; } = new();

    /// <summary>Groupes retirés.</summary>
    public List<string> RemoveGroups { get; set; } = new();

    /// <summary>Mot de passe de root, ou son empreinte ; null = inchangé.</summary>
    public SecretValue? RootPassword { get; set; }

    /// <summary>Verrouille (<c>true</c>) ou ouvre (<c>false</c>) le compte root ; null = inchangé.</summary>
    public bool? LockRoot { get; set; }

    /// <summary>Clés SSH autorisées pour root.</summary>
    public List<string> RootSshKeys { get; set; } = new();

    /// <summary>Lignes ajoutées aux règles sudo (<c>%support ALL=(ALL) NOPASSWD: /usr/bin/apt</c>).</summary>
    public List<string> SudoRules { get; set; } = new();
}

/// <summary>Compte local.</summary>
public sealed class LinuxAccount
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Nom affiché.</summary>
    public string? FullName { get; set; }

    /// <summary>Mot de passe, ou son empreinte (<c>$6$…</c>, <c>$y$…</c>) ; null = aucun, connexion par clé seulement.</summary>
    public SecretValue? Password { get; set; }

    /// <summary>Peut administrer le poste (sudo).</summary>
    public bool Administrator { get; set; }

    /// <summary>Administre sans saisir de mot de passe.</summary>
    public bool PasswordlessSudo { get; set; }

    /// <summary>Groupes supplémentaires.</summary>
    public List<string> Groups { get; set; } = new();

    /// <summary>Clés SSH autorisées.</summary>
    public List<string> SshKeys { get; set; } = new();

    /// <summary>Change son mot de passe à la première ouverture de session.</summary>
    public bool ChangePassword { get; set; }

    /// <summary>Numéro ; null = le premier libre.</summary>
    public int? Uid { get; set; }

    /// <summary>Interpréteur de commandes ; null = <c>/bin/bash</c>.</summary>
    public string? Shell { get; set; }

    /// <summary>Dossier personnel ; null = <c>/home/NOM</c>.</summary>
    public string? Home { get; set; }

    /// <summary>Image du compte : fichier de l'ordinateur ou chemin de l'image ; null = celle de <c>linux.desktop.userPicture</c>.</summary>
    public string? Picture { get; set; }

    /// <summary>Compte de service, sans ouverture de session.</summary>
    public bool System { get; set; }
}

/// <summary>Groupe local.</summary>
public sealed class LinuxGroup
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Numéro ; null = le premier libre.</summary>
    public int? Gid { get; set; }

    /// <summary>Membres.</summary>
    public List<string> Members { get; set; } = new();
}
