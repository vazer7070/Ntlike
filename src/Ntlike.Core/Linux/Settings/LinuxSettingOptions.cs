namespace Ntlike.Core.Linux.Settings;

/// <summary>Réglages (<c>linux.settings</c>).</summary>
public sealed class LinuxSettingOptions
{
    /// <summary>Réglages du catalogue à appliquer, par identifiant.</summary>
    public List<string> Apply { get; set; } = new();

    /// <summary>Paramètres du noyau (<c>sysctl</c>).</summary>
    public List<LinuxSysctl> Sysctl { get; set; } = new();

    /// <summary>Valeurs écrites dans un fichier de configuration à sections.</summary>
    public List<LinuxConfigValue> Values { get; set; } = new();

    /// <summary>Variables d'environnement de tous les utilisateurs.</summary>
    public List<LinuxVariable> Environment { get; set; } = new();
}

/// <summary>Paramètre <c>sysctl</c>.</summary>
public sealed class LinuxSysctl
{
    /// <summary>Nom (<c>net.ipv4.ip_forward</c>).</summary>
    public string Name { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;
}

/// <summary>Valeur d'un fichier de configuration.</summary>
public sealed class LinuxConfigValue
{
    /// <summary>Fichier de l'image (<c>/etc/systemd/logind.conf</c>).</summary>
    public string File { get; set; } = string.Empty;

    /// <summary>Section (<c>Login</c>) ; null = hors section.</summary>
    public string? Section { get; set; }

    public string Key { get; set; } = string.Empty;

    /// <summary>Valeur ; null = la clé est retirée.</summary>
    public string? Value { get; set; }

    /// <summary>Signe entre la clé et la valeur (<c>=</c>, <c> = </c>, <c>:</c>, espace).</summary>
    public string Separator { get; set; } = "=";
}

/// <summary>Variable d'environnement.</summary>
public sealed class LinuxVariable
{
    public string Name { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;
}
