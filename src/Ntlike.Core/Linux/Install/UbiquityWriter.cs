using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Media;
using Ntlike.Core.Linux.Planning;

namespace Ntlike.Core.Linux.Install;

/// <summary>Preseed d'ubiquity : Ubuntu Desktop jusqu'à 22.04, Linux Mint. Il lit une partie des questions de l'installeur Debian.</summary>
public sealed class UbiquityWriter : LinuxAnswerWriter
{
    private const string Cdrom = "/cdrom/" + LinuxMedia.PayloadFolder;

    public override IReadOnlyList<LinuxInstaller> Installers { get; } = [LinuxInstaller.Ubiquity];

    public override string Name => "preseed";

    public override string Extension => ".seed";

    public override string Write(LinuxAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var install = answers.Install;
        var text = new PreseedText(answers.Questions);
        PreseedWriter.Region(text, answers, isUbuntu: true);

        text.Title("Réseau et nom de l'ordinateur");
        text.Line("netcfg/get_hostname", "string", answers.HostName ?? "ubuntu");
        if (answers.Proxy is { } proxy)
        {
            text.Line("mirror/http/proxy", "string", proxy);
        }

        text.Title("Compte");
        if (answers.Account is { } account)
        {
            text.Line("passwd/user-fullname", "string", string.IsNullOrWhiteSpace(account.FullName) ? account.Name : account.FullName);
            text.Line("passwd/username", "string", account.Name);
            text.Line("passwd/user-password-crypted", "password", answers.AccountHash() ?? "!");
            text.Line("user-setup/allow-password-weak", true);
            text.Line("user-setup/encrypt-home", false);
        }
        else if (install.Oem)
        {
            text.Line("ubiquity/install_oem", "boolean", "true", "ubiquity");
            text.Line("oem-config/enable", true);
        }

        PreseedWriter.Storage(text, answers, isUbuntu: true, PreseedWriter.Major(answers.Image));
        if (answers.Passphrase() is { } passphrase)
        {
            text.Line("ubiquity/crypto_key", "password", passphrase, "ubiquity");
            text.Line("ubiquity/crypto_key_again", "password", passphrase, "ubiquity");
        }

        text.Title("Contenu");
        text.Line("ubiquity/minimal_install", "boolean", install.Variant?.Trim() == "minimal" ? "true" : "false", "ubiquity");
        text.Line("ubiquity/use_nonfree", "boolean", install.ThirdParty ? "true" : "false", "ubiquity");
        text.Line("ubiquity/download_updates", "boolean", install.Updates == true && install.Offline != true ? "true" : "false", "ubiquity");
        text.Line("pkgsel/install-language-support", install.Offline != true);
        if (install.Bootloader?.Trim() is { Length: > 0 } place)
        {
            text.Line("ubiquity/install_bootloader", "boolean", place == "none" ? "false" : "true", "ubiquity");
            if (place != "none")
            {
                text.Line("grub-installer/bootdev", "string", place);
            }
        }

        text.Title("Fin");
        List<string> after = [LinuxInstallPayload.Command(Cdrom, answers), .. install.CommandsAfter.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim())];
        text.Line("ubiquity/success_command", "string", string.Join("; ", after) + "; true", "ubiquity");
        if (install.End != LinuxInstallEnd.Wait)
        {
            text.Line(install.End == LinuxInstallEnd.ShutDown ? "ubiquity/poweroff" : "ubiquity/reboot", "boolean", "true", "ubiquity");
        }

        text.Raw(install.Extra);
        return text.ToString();
    }

    public override void AddTo(LinuxMediaContent content, LinuxAnswers answers, LinuxFile file)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(answers);
        ArgumentNullException.ThrowIfNull(file);
        var path = $"{LinuxMedia.PayloadFolder}/{answers.Id}{Extension}";
        content.Files.Add(Place(file, path));
        content.Entries.Add(new LinuxBootEntry(answers.Id, answers.Title)
        {
            Parameters = ["file=/cdrom/" + path, .. answers.Install.Unattended ? ["automatic-ubiquity", "noprompt"] : new[] { "only-ubiquity" }],
            Without = ["file=*", "maybe-ubiquity", "only-ubiquity", "automatic-ubiquity"],
            IsDefault = answers is { IsMain: true, Install.Unattended: true },
        });
    }

    public override void Check(LinuxCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var install = context.Options.Install;
        var storage = LinuxStorage.Of(install);
        if (storage.Raid != LinuxRaid.None)
        {
            context.Error("NTL-LINS-123", "linux.install.raid", "L'installeur de cette image ne sait pas créer de RAID.");
        }

        if (PreseedStorage.MustAsk(storage))
        {
            context.Warn("NTL-LINS-120", "linux.install.keepExisting", "L'installeur demandera où s'installer.", "Il ne garde des partitions sans question que pour une installation simple : sans LVM, chiffrement ni partition choisie.");
        }
    }

    public override bool Recognizes(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Contains("ubiquity ubiquity/", StringComparison.Ordinal);
    }

    public override IReadOnlyList<LinuxAnswerProblem> Validate(string text, LinuxImageInfo? image = null) => PreseedValidator.Validate(text);
}
