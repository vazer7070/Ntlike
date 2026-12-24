using Ntlike.Core.Linux;
using Ntlike.Core.Linux.Deployment.Network;
using Ntlike.Core.Linux.Domain;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Linux.Identity;
using Ntlike.Core.Linux.Images;
using Ntlike.Core.Linux.Install;
using Ntlike.Core.Linux.Planning;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;
using Ntlike.Core.Security;
using Ntlike.Core.Tests.Linux.Hosts;
using Ntlike.Tests.Shared;
using static Ntlike.Core.Tests.Linux.Install.LinuxAnswerTexts;

namespace Ntlike.Core.Tests.Linux.Install;

/// <summary>Étapes de la fin de l'installation, menées pour de vrai dans une superposition de cette machine, sans réseau.</summary>
public sealed class LinuxInstallPayloadTests
{
    [Theory]
    [InlineData("poste01", "salle01", "salle01")]
    [InlineData("poste01", "SALLE-{SERIAL:4}", "SALLE-XYZW")]
    [InlineData("PC-{SERIAL:6}", "SALLE-{SERIAL:4}", "SALLE-XYZW")]
    [InlineData("PC-{SERIAL:6}", null, "PC-34XYZW")]
    [InlineData(null, "SALLE-{SERIAL:4}", "SALLE-XYZW")]
    [InlineData("poste01", "salle01", "srv-net-05", "srv-net-05")]
    [InlineData("PC-{SERIAL:6}", null, "srv-net-05", "srv-net-05")]
    [InlineData(null, null, "PC-FOG", null, true)]
    [InlineData("poste01", null, "PC-FOG", null, true)]
    public void Name_of_a_machine_or_profile_is_the_one_that_joins_and_stays(string? main, string? own, string expected, string? listed = null, bool isInFog = false)
    {
        if (!LinuxMachine.IsUsable)
        {
            return;
        }

        var (work, command, context) = Collect(LinuxSamples.UbuntuServer(), o =>
        {
            Account(o);
            o.Identity.HostName = main;
            o.Install.Profiles.Add(new() { Name = "Salle", HostName = own });
            o.Domain.Enabled = true;
            o.Domain.Domain = "contoso.com";
            o.Domain.Account = "jonction";
            o.Domain.Password = Plain("secret-domaine");
            o.Domain.When = LinuxDomainTime.Install;
        }, p =>
        {
            p.Deployment.Pxe.Linux.Enabled = listed is not null || isInFog;
            p.Deployment.Pxe.Linux.FogHostName = isInFog;
            p.Deployment.Fog.Enabled = isInFog;
            p.Deployment.Fog.ServerUrl = "http://fog/fog";
            if (listed is not null)
            {
                p.Deployment.Pxe.Linux.Machines.Add(new() { Mac = "52:54:00:77:00:01", Name = listed });
            }
        });
        var later = new LinuxStep { Name = "host-name", Title = "Nom", Body = main?.Contains('{') == true ? "ntl_identity_host_token " + LinuxShell.Quote(main) : "true" };
        var directory = LinuxMachine.CreateDirectory();
        try
        {
            Write(directory + "/media", LinuxInstallPayload.Files(context, work.Install));
            Write(directory + "/media/ntlike/premier", LinuxPayload.Files(context, [later]));
            File.WriteAllText(directory + "/essai.sh", Trial.Replace("@DOSSIER@", directory, StringComparison.Ordinal).Replace("@COMMANDE@", command.Replace("/cdrom", directory + "/media", StringComparison.Ordinal), StringComparison.Ordinal));
            var (code, text) = LinuxMachine.Run($"unshare --net --mount --uts --propagation private -- bash {directory}/essai.sh");
            Assert.True(code == 0, text);
            Assert.Contains($"installation : {expected} {expected.ToUpperInvariant()}\n", text, StringComparison.Ordinal);
            Assert.Contains($"démarrage : {expected} \n", text, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Le modèle du profil voyage entier, protégé ; celui de la première installation, jamais.</summary>
    [Fact]
    public void Every_format_carries_the_name_of_the_profile()
    {
        foreach (var image in EveryImage())
        {
            var texts = Content(image, o =>
            {
                Account(o);
                o.Identity.HostName = "PC-{SERIAL:6}";
                o.Install.Profiles.Add(new() { Name = "Salle", HostName = "SALLE-{SERIAL:4}" });
                o.Install.Profiles.Add(new() { Name = "Autre" });
            }).Files.Select(f => f.Content!).ToList();
            Assert.Single(texts, t => t.Contains("SALLE-{SERIAL:4}", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, t => t.Contains("PC-{SERIAL", StringComparison.Ordinal) || t.Contains("NTL_HOST=PC", StringComparison.Ordinal) || t == "PC\n");
        }
    }

    private const string Trial = """
        set -eu
        r=@DOSSIER@/t
        mkdir -p @DOSSIER@/haut @DOSSIER@/travail $r
        mount -t overlay overlay -o lowerdir=/,upperdir=@DOSSIER@/haut,workdir=@DOSSIER@/travail $r
        printf '127.0.0.1\tlocalhost\n' >$r/etc/hosts
        echo installeur >$r/etc/hostname
        mkdir -p $r/dmi $r/usr/local/sbin $r/var/lib/ntlike $r/cartes/eth0/device
        echo ABCD1234XYZW >$r/dmi/product_serial
        echo 52:54:00:77:00:01 >$r/cartes/eth0/address
        printf '#!/bin/sh\necho "This machine already registered as PC-FOG"\n' >$r/usr/local/sbin/curl
        cat >$r/usr/local/sbin/adcli <<'A'
        #!/bin/bash
        case $1 in info) echo 'domain-name = contoso.com' ;; join) printf '%s\n' "$@" | sed -n 's/^--computer-name=//p' >/jonction ;; esac
        A
        for x in kinit klist sssd net realm timedatectl systemctl hostnamectl useradd usermod chpasswd apt-get dnf; do printf '#!/bin/sh\nexit 0\n' >$r/usr/local/sbin/$x; done
        chmod 755 $r/usr/local/sbin/*
        cp -r @DOSSIER@/media/ntlike/premier/. $r/var/lib/ntlike/
        export NTL_ROOT=$r NTL_DMI=/dmi NTL_CARDS=/cartes
        sh -c "$(cat <<'C'
        @COMMANDE@
        C
        )"
        cat $r/var/log/ntlike/install/*.log
        echo "installation : $(cat $r/etc/hostname) $(cat $r/jonction)"
        mount --rbind /dev $r/dev
        mount -t proc proc $r/proc
        chroot $r env NTL_MOMENT=firstboot NTL_HOLD=0 bash /var/lib/ntlike/run.sh
        echo "démarrage : $(cat $r/etc/hostname) $(ls $r/var/lib/ntlike 2>/dev/null)"
        """;

    private static void Write(string folder, IEnumerable<LinuxFile> files)
    {
        foreach (var file in files)
        {
            var path = Path.Combine(folder, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Content);
        }
    }

    private static (LinuxWork Work, string Command, LinuxPlanContext Context) Collect(LinuxImageInfo image, Action<LinuxOptions> change, Action<Preset> also)
    {
        var preset = new Preset { Name = "Essai", System = PresetSystem.Linux };
        preset.Linux.Install.Enabled = true;
        change(preset.Linux);
        also(preset);
        var request = new BuildRequest { SourcePath = "/images/x.iso", WorkspaceRoot = "/travail", LinuxImage = image };
        var context = new LinuxPlanContext(new PlanContext(preset, request, new WorkspaceLayout(request.WorkspaceRoot), new SecretResolver(), new DefaultToolLocator(), new NoPlanInputs()), image);
        var work = LinuxPlanBuilder.Collect(context, [new LinuxIdentityModule(), new LinuxDomainModule(), new LinuxInstallModule(), new LinuxNetworkModule()]);
        return (work, LinuxInstallPayload.Command("/cdrom/ntlike", LinuxAnswers.All(context, work.Content)[1]), context);
    }
}
