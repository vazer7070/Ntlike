using System.Text.Json;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Reports;

namespace Ntlike.Core.SecureBoot;

/// <summary>Change le chargeur UEFI d'un dossier de support, puis le relit.</summary>
/// <param name="Root">Racine du support, avec son <c>sources\boot.wim</c>.</param>
/// <param name="Image">Nom dans le rapport.</param>
/// <param name="Choice">Chargeur demandé.</param>
public sealed record SwitchMediaLoaderAction(string Root, string Image, IsoBootCertificate Choice) : HostedAction
{
    public override string Summary => SwitchBootLoaderAction.Name(Choice);

    public override IReadOnlyList<string> Details => [Root];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    public override bool CanRepeat => true;

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var name in BootLoaderSwitch.Apply(Root, Choice))
        {
            context.Contribute(new ReportEntry(ReportSections.SecureBoot, ReportStatus.Changed, name) { Image = Image });
        }

        return new VerifyBootFilesAction(Root, Image, Choice == IsoBootCertificate.Auto ? null : Choice).RunAsync(context, cancellationToken);
    }
}

/// <summary>Remet le chargeur de 2011 dans un support passé à 2023, avant une ISO demandée avec celui de 2011 ; un support d'origine n'est que lu.</summary>
/// <param name="Root">Racine du support, avec son <c>sources\boot.wim</c>.</param>
public sealed record Restore2011LoaderAction(string Root) : HostedAction
{
    public override string Summary => "Chargeur UEFI 2011, si le support a celui de 2023";

    public override IReadOnlyList<string> Details => [Root];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    public override bool CanRepeat => true;

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        try
        {
            if (BootLoaderSwitch.Has2023Only(Root, (context.GetService<BootAuditor>() ?? new BootAuditor()).Reader))
            {
                foreach (var name in BootLoaderSwitch.Apply(Root, IsoBootCertificate.Pca2011))
                {
                    context.Contribute(new ReportEntry(ReportSections.SecureBoot, ReportStatus.Changed, name) { Image = "Support" });
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Warn($"Le support garde son chargeur de 2023 : {ex.Message}");
        }

        return Task.CompletedTask;
    }
}

/// <summary>Change le chargeur UEFI de la clé qui vient d'être copiée, puis la relit.</summary>
/// <param name="StateFile">État de la création de la clé, qui donne la lettre du volume de démarrage et celle du volume de données.</param>
/// <param name="Choice">Chargeur demandé.</param>
public sealed record SwitchBootLoaderAction(string StateFile, IsoBootCertificate Choice) : HostedAction
{
    public override string Summary => Name(Choice);

    internal static string Name(IsoBootCertificate choice) => choice switch
    {
        IsoBootCertificate.Pca2011 => "Chargeur UEFI 2011",
        IsoBootCertificate.UefiCa2023 => "Chargeur UEFI 2023",
        IsoBootCertificate.Both => @"Chargeur UEFI 2023, et 2011 dans efi\boot2011",
        _ => "Chargeur UEFI 2023 si boot.wim l'a, sinon 2011",
    };

    public override IReadOnlyList<string> Details => [];

    public override string? Command => null;

    public override bool IsProgramOnly => true;

    public override bool HasChecks => false;

    public override bool CanRepeat => true;

    public override Task RunAsync(IHostedActionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var state = JsonDocument.Parse(context.Files.ReadAllText(StateFile));
        var root = Root("boot") ?? throw new IOException("Le volume de démarrage de la clé est inconnu.");
        var image = new[] { Root("data"), root }.OfType<string>().Select(r => Path.Combine(r, "sources", "boot.wim")).FirstOrDefault(File.Exists);
        foreach (var name in BootLoaderSwitch.Apply(root, Choice, image))
        {
            context.Contribute(new ReportEntry(ReportSections.SecureBoot, ReportStatus.Changed, name) { Image = "Clé USB" });
        }

        return new VerifyBootFilesAction(root, "Clé USB", Choice == IsoBootCertificate.Auto ? null : Choice).RunAsync(context, cancellationToken);

        string? Root(string name) =>
            state.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } letter
                ? letter.Length == 1 ? letter + @":\" : letter
                : null;
    }
}
