using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Core.Linux.Scripts;

/// <summary>Moment d'un script de l'utilisateur.</summary>
public enum LinuxScriptMoment
{
    /// <summary>Dans l'image, avant toute modification.</summary>
    ImageStart,

    /// <summary>Dans l'image, après toutes les modifications.</summary>
    Image,

    /// <summary>Sur le système Linux qui construit, racine de l'image ouverte (<c>$NTL_TARGET</c>).</summary>
    Build,

    /// <summary>À la fin de l'installation, dans le système installé.</summary>
    Install,

    /// <summary>Au premier démarrage du poste.</summary>
    FirstBoot,

    /// <summary>À la première ouverture de session de chaque utilisateur.</summary>
    FirstLogin,
}

/// <summary>Scripts de l'utilisateur (<c>linux.scripts</c>).</summary>
public sealed class LinuxScriptOptions
{
    public List<LinuxScriptItem> Items { get; set; } = new();
}

/// <summary>Script.</summary>
public sealed class LinuxScriptItem
{
    public string Name { get; set; } = string.Empty;

    public LinuxScriptMoment Moment { get; set; } = LinuxScriptMoment.Image;

    /// <summary>Contenu ; le programme est celui de la première ligne (<c>#!/usr/bin/python3</c>), <c>bash</c> par défaut.</summary>
    public string? Content { get; set; }

    /// <summary>Fichier de l'ordinateur ; ignoré si <see cref="Content"/> est renseigné.</summary>
    public string? Path { get; set; }

    public string? Arguments { get; set; }

    /// <summary>Arguments secrets : remplacent <c>{secret}</c> dans <see cref="Arguments"/>, ou s'ajoutent à la fin.</summary>
    public SecretValue? SecretArguments { get; set; }

    /// <summary>Conditions évaluées sur le poste, à la fin de l'installation ou au premier démarrage.</summary>
    public DeploymentConditions? Conditions { get; set; }

    /// <summary>Redémarrage après le script, au premier démarrage seulement.</summary>
    public RestartBehavior RestartAfter { get; set; } = RestartBehavior.AtEnd;

    /// <summary>Le script a besoin d'Internet.</summary>
    public bool NeedsNetwork { get; set; }

    public List<int> SuccessExitCodes { get; set; } = new() { 0 };

    /// <summary>Délai maximal en minutes ; 0 = illimité.</summary>
    public int TimeoutMinutes { get; set; } = 60;

    /// <summary>Un échec n'interrompt pas la suite.</summary>
    public bool ContinueOnError { get; set; }

    public bool Enabled { get; set; } = true;
}
