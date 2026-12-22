using Ntlike.Core.Domain;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.App.Services.Unattend;

/// <summary>Création d'un compte ordinateur et de son fichier de jonction hors ligne par <c>djoin /provision</c>.</summary>
/// <param name="Domain">Nom du domaine.</param>
/// <param name="Machine">Nom de l'ordinateur.</param>
/// <param name="SaveFile">Fichier à créer.</param>
public sealed record OfflineJoinRequest(string Domain, string Machine, string SaveFile)
{
    public string? OrganizationalUnit { get; init; }

    /// <summary>Contrôleur de domaine à utiliser ; null = choisi par Windows.</summary>
    public string? DomainController { get; init; }

    /// <summary>Reprend un compte ordinateur existant, dont le mot de passe est alors réinitialisé.</summary>
    public bool Reuse { get; init; }

    /// <summary>Ajoute les certificats racines de l'entreprise.</summary>
    public bool RootCertificates { get; init; }

    /// <summary>Modèle de certificat de l'ordinateur (DirectAccess, Always On VPN).</summary>
    public string? CertificateTemplate { get; init; }

    /// <summary>Stratégies de groupe à inclure, séparées par « ; ».</summary>
    public string? PolicyNames { get; init; }

    /// <summary>Arguments de djoin.exe. Aucun secret : djoin utilise la session Windows en cours.</summary>
    public string Arguments
    {
        get
        {
            var arguments = new List<string> { "/provision", "/domain", Domain.Trim(), "/machine", Machine.Trim() };
            void Add(string name, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    arguments.Add(name);
                    arguments.Add(value.Trim());
                }
            }

            Add("/machineou", OrganizationalUnit);
            Add("/dcname", DomainController);
            if (Reuse)
            {
                arguments.Add("/reuse");
            }

            if (RootCertificates)
            {
                arguments.Add("/rootcacerts");
            }

            Add("/certtemplate", CertificateTemplate);
            Add("/policynames", PolicyNames);
            Add("/savefile", SaveFile);
            return CommandLine.Join(arguments);
        }
    }

    /// <summary>Commande complète, à lancer aussi sur un autre ordinateur du domaine.</summary>
    public string CommandText => "djoin.exe " + Arguments;
}

/// <summary>Exécute <c>djoin /provision</c> et vérifie le fichier produit.</summary>
public sealed class OfflineJoinService
{
    private readonly IProcessRunner _runner;
    private readonly IToolLocator _tools;
    private readonly IPlanInputs _inputs;

    public OfflineJoinService(IProcessRunner runner, IToolLocator tools, IPlanInputs inputs)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _inputs = inputs ?? throw new ArgumentNullException(nameof(inputs));
    }

    /// <summary>Crée le compte et le fichier. L'échec de djoin est un résultat, pas une exception.</summary>
    public async Task<TestOutcome> CreateAsync(OfflineJoinRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ProcessResult result;
        try
        {
            result = await _runner.RunAsync(new ProcessRequest(_tools.DjoinPath, request.Arguments) { Timeout = TimeSpan.FromMinutes(5) }, null, cancellationToken);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new TestOutcome(false, "djoin.exe n'a pas pu être lancé.", ex.Message);
        }

        var output = (result.StandardOutput + "\n" + result.StandardError).Trim();
        if (result.TimedOut)
        {
            return new TestOutcome(false, "djoin.exe ne répond pas.", output);
        }

        if (result.ExitCode != 0)
        {
            return new TestOutcome(false, Explain(output, result.ExitCode), output);
        }

        return _inputs.IsAvailable && _inputs.TryReadBytes(request.SaveFile) is { } bytes && !OfflineDomainBlob.Read(bytes).IsValid
            ? new TestOutcome(false, "Le fichier créé par djoin est illisible.", request.SaveFile)
            : new TestOutcome(true, $"Compte {request.Machine.Trim()} créé", request.SaveFile);
    }

    /// <summary>Erreurs courantes en clair ; sinon le code et la sortie complète en infobulle.</summary>
    private static string Explain(string output, int exitCode)
    {
        bool Has(string code) => output.Contains(code, StringComparison.OrdinalIgnoreCase);
        return true switch
        {
            _ when Has("0x8b0") => "Ce compte ordinateur existe déjà : cochez « Reprendre le compte existant ».",
            _ when Has("0x54b") => "Domaine introuvable depuis cet ordinateur.",
            _ when Has("0x5 ") || Has("0x5:") || output.EndsWith("0x5", StringComparison.OrdinalIgnoreCase) || Has("0x5.") => "Accès refusé : droits insuffisants dans l'annuaire.",
            _ => $"Échec de djoin (0x{exitCode:x}).",
        };
    }
}
