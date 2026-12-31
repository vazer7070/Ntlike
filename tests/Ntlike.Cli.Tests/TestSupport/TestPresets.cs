using Ntlike.Core.Imaging;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Presets des tests, et valeurs secrètes qui ne doivent apparaître dans aucune sortie.</summary>
internal static class TestPresets
{
    public const string AccountPassword = "Compte-Local!42";
    public const string JoinPassword = "Jonction-Domaine!43";
    public const string FogToken = "jeton-fog-0123456789abcdef";

    /// <summary>Toutes les valeurs secrètes des presets de test.</summary>
    public static readonly IReadOnlyList<string> Secrets = [AccountPassword, JoinPassword, FogToken];

    /// <summary>Forme d'un secret dans le fichier lu par un script d'un module : un journal de PowerShell n'en garde pas le texte.</summary>
    public static string Encoded(string secret) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(secret));

    /// <summary>Preset simple : ni secret, ni fichier d'entrée, ni ISO.</summary>
    public static Preset Simple() => new()
    {
        Name = "Poste de test",
        Description = "Preset des tests de la ligne de commande.",
        Author = "NTLike",
        CreatedAt = FakeHostEnvironment.DefaultNow,
        Components = { RemoveAppx = { "Microsoft.BingWeather*" } },
    };

    /// <summary>Preset avec un fichier de réponses et une jonction au domaine : deux mots de passe en clair.</summary>
    public static Preset WithSecrets()
    {
        var preset = Simple();
        preset.Name = "Poste avec secrets";
        preset.Unattend.Enabled = true;
        preset.Unattend.LocalAccounts.Add(new LocalAccount { Name = "admin", Password = SecretValue.FromPlain(AccountPassword) });
        preset.Domain.Mode = DomainJoinMode.PostSetup;
        preset.Domain.Domain = "exemple.local";
        preset.Domain.Username = "jonction";
        preset.Domain.Password = SecretValue.FromPlain(JoinPassword);
        return preset;
    }

    /// <summary>Preset en erreur : réglage de registre inconnu du catalogue.</summary>
    public static Preset Invalid()
    {
        var preset = Simple();
        preset.Name = "Poste en erreur";
        preset.PostSetup.Software.Add(new SoftwareItem { Name = "Outil", Kind = SoftwareKind.Msi, Source = @"{preset}\absent.msi" });
        return preset;
    }

    public static string Save(this TemporaryDirectory directory, Preset preset, string name = "poste.ntlike.json")
    {
        var path = directory.File(name);
        PresetSerializer.SaveFile(path, preset);
        return path;
    }

    /// <summary>Édition détaillée, telle que DISM la décrit.</summary>
    public static WimImageInfo Edition(int index = 6, string name = "Windows 11 Pro", string editionId = "Professional") => new()
    {
        Index = index,
        Name = name,
        Description = name,
        SizeBytes = 18_500_000_000,
        Architecture = ImageArchitecture.Amd64,
        Version = "10.0.26100",
        Build = 26100,
        InstalledBuild = 26100,
        ServicePackBuild = 4946,
        EditionId = editionId,
        InstallationType = "Client",
        Languages = ["fr-FR"],
        DefaultLanguage = "fr-FR",
    };
}
