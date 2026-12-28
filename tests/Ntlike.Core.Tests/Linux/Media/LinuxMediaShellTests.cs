using System.Text;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Core.Tests.Linux.Media;

/// <summary>Fonctions de <c>Templates/Linux/host</c> qui refont un support, exécutées pour de vrai dans un dossier temporaire.</summary>
public sealed class LinuxMediaShellTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ntlike-support-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Added_files_follow_the_links_of_the_initramfs()
    {
        if (!LinuxStepTrial.IsAvailable || !File.Exists("/usr/bin/cpio"))
        {
            return;
        }

        Assert.Equal(
            ["etc/a.conf", "etc/hosts", "usr/lib/firmware/e/fw.bin", "usr/lib/liba.so", "usr/lib64/b", "usr/sbin/outil"],
            Place("""
                printf a >"$inputs/un"; mkdir -p "$inputs/deux/lib64" "$inputs/deux/sbin"; touch "$inputs/deux/lib64/b" "$inputs/deux/sbin/outil"
                """, "un fw.bin /lib/firmware/e/fw.bin", "un liba.so.1 /lib/liba.so", "un a.conf /etc", "un hosts /etc/hosts", "deux racine /."));
    }

    [Fact]
    public void Added_scripts_are_registered_after_those_of_the_image()
    {
        if (!LinuxStepTrial.IsAvailable || !File.Exists("/usr/bin/cpio"))
        {
            return;
        }

        const string Prepare = """
            printf '#!/bin/sh\n' >"$inputs/un"; chmod 0644 "$inputs/un"
            """;
        Assert.Equal(
            ["scripts/init-top/99e", "scripts/init-top/ORDER", "scripts/local-top/ORDER", "scripts/local-top/x"],
            Place(Prepare, "un 99e /scripts/init-top/99e", "un x /scripts/local-top/x"));
        const string Again = "\n[ -e /conf/param.conf ] && . /conf/param.conf\n";
        Assert.Equal($"/scripts/init-top/00a \"$@\"{Again}/scripts/init-top/99e \"$@\"{Again}", Read("scripts/init-top/ORDER"));
        Assert.Equal($"/scripts/local-top/x \"$@\"{Again}", Read("scripts/local-top/ORDER"));
        Assert.Equal("755", LinuxStepTrial.Bash($"stat -c %a '{_folder}/files/scripts/init-top/99e'").Text.Trim());

        // Un script remplacé garde sa place ; un ORDER donné par l'utilisateur reste tel quel.
        Assert.Equal(["scripts/init-top/00a"], Place(Prepare, "un 00a /scripts/init-top/00a"));
        Place(Prepare, "un 99e /scripts/init-top/99e", "un ORDER /scripts/init-top/ORDER");
        Assert.Equal("#!/bin/sh\n", Read("scripts/init-top/ORDER"));
    }

    [Fact]
    public void An_unreadable_initramfs_keeps_the_files_as_given()
    {
        if (!LinuxStepTrial.IsAvailable || !File.Exists("/usr/bin/cpio"))
        {
            return;
        }

        Assert.Equal(["lib/a"], Place("printf a >\"$inputs/un\"; printf xxxxxxxx >\"$folder/original\"", "un a /lib/a"));
    }

    /// <summary>sqfstar refuse un fichier creux : l'archive passe par tar.</summary>
    [Theory]
    [InlineData("gnu.tar.gz")]
    [InlineData("pax-0.0.tar.gz")]
    [InlineData("pax-0.1.tar.gz")]
    [InlineData("pax-1.0.tar.gz")]
    [InlineData("bsdtar.tar.gz")]
    public void A_sparse_archive_becomes_a_squashfs(string name)
    {
        if (!LinuxStepTrial.IsAvailable || !Environment.IsPrivilegedProcess || !File.Exists("/usr/bin/sqfstar") || !File.Exists("/usr/bin/pv"))
        {
            return;
        }

        var archive = Path.Combine(AppContext.BaseDirectory, "TestData", "Linux", "archives", name);
        var (code, text) = Run($"""
            set -eo pipefail
            ntl_archive_read "{archive}" "$folder/media/source.squashfs" >/dev/null 2>&1
            ls "$folder/media"
            unsquashfs -no-progress -quiet -dest "$folder/lu" "$folder/media/source.squashfs" >/dev/null
            cd "$folder/lu/var/lib"
            sha256sum creux | cut -c 1-16
            stat -c '%s %h %U' creux vide
            readlink lien
            """);
        Assert.True(code == 0, text);
        Assert.Equal("source.squashfs\ne8516dcfa13d2d52\n3000000 2 root\n100000 1 root\ncreux\n", text);
    }

    [Fact]
    public void A_cut_archive_is_still_an_error()
    {
        if (!LinuxStepTrial.IsAvailable || !Environment.IsPrivilegedProcess || !File.Exists("/usr/bin/sqfstar") || !File.Exists("/usr/bin/pv"))
        {
            return;
        }

        var (code, text) = Run($"""
            set -eo pipefail
            head -c 1000 "{Path.Combine(AppContext.BaseDirectory, "TestData", "Linux", "archives", "gnu.tar.gz")}" >"$folder/coupee.tar.gz"
            ntl_archive_read "$folder/coupee.tar.gz" "$folder/media/source.squashfs" 2>/dev/null
            echo suite
            """);
        Assert.NotEqual(0, code);
        Assert.DoesNotContain("suite", text);
    }

    [Fact]
    public void The_source_is_never_replaced()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        foreach (var command in new[] { "ntl_build_iso \"$folder/source.iso\" \"$folder/lien.iso\"", "ntl_deliver_iso \"$folder/source.iso\" \"$folder/lien.iso\" --unchecked", "ntl_deliver_layers \"$folder/source.iso\" \"$folder/out\"" })
        {
            var (code, text) = Run($"""
                printf source >"$folder/source.iso"; ln -sf source.iso "$folder/lien.iso"; printf autre >"$folder/lien.iso.partial"
                mkdir -p "$folder/session/layers" "$folder/out"; printf couche >"$folder/session/layers/sys.squashfs"; ln -sf ../source.iso "$folder/out/sys.squashfs"
                {command}
                """);
            Assert.Equal(1, code);
            Assert.EndsWith("Le résultat remplacerait l'image source : choisissez un autre nom.\n", text);
            Assert.Equal("source", File.ReadAllText(Path.Combine(_folder, "source.iso")));
        }
    }

    /// <summary>« linux-generic » part avec les en-têtes ou les microprogrammes : l'installeur ne doit pas le rechercher sur le réseau.</summary>
    [Theory]
    [InlineData("linux-generic 7.0.0-30.30;linux-image-7.0.0-30-generic 7.0.0-30.30", "linux-generic 7.0.0-30.30;linux-image-7.0.0-30-generic 7.0.0-30.30", "linux-generic")]
    [InlineData("linux-image-7.0.0-9-generic 7.0.0-9.9;linux-image-7.0.0-30-generic 7.0.0-30.30;libc6:amd64 2.43", "linux-generic 7.0.0-30.30;linux-image-7.0.0-30-generic 7.0.0-30.30", "linux-image-7.0.0-30-generic")]
    [InlineData("linux-image-generic 7.0.0-30.30;linux-image-7.0.0-30-generic 7.0.0-30.30", "linux-image-generic 7.0.0-30.30;linux-image-7.0.0-30-generic 7.0.0-30.30", "linux-image-generic")]
    [InlineData("linux-image-7.0.0-30-generic 7.0.0-30.30", "linux-image-generic 7.0.0-30.30;linux-image-7.0.0-30-generic 7.0.0-30.30", "linux-image-7.0.0-30-generic")]
    [InlineData("libc6:amd64 2.43", "libc6:amd64 2.43", "linux-generic")]
    public void Kernel_left_in_the_systems_is_the_one_of_the_installer(string first, string second, string expected)
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var (code, text) = Run($$"""
            mkdir -p "$NTL_SESSION"/{media/casper,un,deux}
            printf 'kernel:\n  default: linux-generic\n  bridge: linux-bridge\nsources:\n- default: true\n  size: ntl-size:un\n- id: b\n  size: ntl-size:un,deux\nversion: 2\n' >"$NTL_SESSION/media/casper/install-sources.yaml"
            echo 100 >"$NTL_SESSION/un/size"; echo 250 >"$NTL_SESSION/deux/size"
            tr '; ' '\n\t' <<<'{{first}}' >"$NTL_SESSION/un/packages"; tr '; ' '\n\t' <<<'{{second}}' >"$NTL_SESSION/deux/packages"
            ntl_casper_sizes casper >/dev/null
            cat "$NTL_SESSION/media/casper/install-sources.yaml"
            """);
        Assert.True(code == 0, text);
        Assert.Equal($"kernel:\n  default: {expected}\n  bridge: linux-bridge\nsources:\n- default: true\n  size: 100\n- id: b\n  size: 250\nversion: 2\n", text);
    }

    [Fact]
    public void The_key_of_the_repository_is_made_whatever_the_length_of_the_work_folder()
    {
        if (!LinuxStepTrial.IsAvailable || !File.Exists("/usr/bin/gpg"))
        {
            return;
        }

        // Le montage en mémoire demande l'administrateur : ces trois fonctions sont remplacées, et le dossier est effacé ici.
        var (code, text) = Run("""
            mount() { :; }
            umount() { echo "umount $3"; }
            rmdir() { echo "rmdir $2"; }
            NTL_SESSION=$folder/$(printf 'x%.0s' $(seq 120)); mkdir -p "$NTL_SESSION"
            ntl_pool_key
            cat "$NTL_SESSION/pool/home"; echo
            head -n 1 "$NTL_SESSION/pool/key.asc"
            ntl_pool_forget; ntl_pool_forget
            """);
        Assert.True(code == 0, text);
        var home = text.Split('\n')[0];
        Assert.Matches(@"^/tmp/ntl\.[A-Za-z0-9]{6}$", home);
        Directory.Delete(home, recursive: true);
        Assert.Equal($"{home}\n-----BEGIN PGP PUBLIC KEY BLOCK-----\numount {home}\nrmdir {home}\n", text);
    }

    [Fact]
    public void A_file_never_takes_the_place_of_a_folder_of_the_media()
    {
        if (!LinuxStepTrial.IsAvailable)
        {
            return;
        }

        var (code, text) = Run("""
            mkdir -p "$folder/iso/casper" "$folder/media" "$folder/work"; touch "$folder/media/casper"
            ntl_iso_table "$folder/iso" >"$folder/work/table"
            ntl_iso_plan "$folder/iso" "$folder/media" "$folder/work"
            """);
        Assert.Equal(1, code);
        Assert.Equal("« /casper » est un dossier du support : terminez la destination par « / » pour y copier le fichier.\n", text);
    }

    /// <summary>Une archive ouverte est lue dans un squashfs de la session, nommé « @… ».</summary>
    [Fact]
    public void Compression_of_a_layer_is_read_in_the_session_too()
    {
        if (!LinuxStepTrial.IsAvailable || !File.Exists("/usr/bin/mksquashfs"))
        {
            return;
        }

        var (code, text) = Run("""
            mkdir -p "$NTL_SESSION/media" "$folder/racine"; touch "$folder/racine/a"
            mksquashfs "$folder/racine" "$NTL_SESSION/media/source.squashfs" -comp zstd -b 262144 -quiet -no-progress
            ntl_layer_format /absente.tar.gz @source.squashfs
            """);

        Assert.Equal((0, "zstd 262144\n"), (code, text));
    }

    /// <summary>Range des entrées dans un initramfs d'exemple, dont /lib, /lib64 et /sbin sont des liens ; rend les fichiers posés.</summary>
    /// <param name="prepare">Instructions qui créent les entrées dans <c>$inputs</c>.</param>
    /// <param name="files">« ENTRÉE NOM CHEMIN ».</param>
    private List<string> Place(string prepare, params string[] files)
    {
        var (code, text) = Run($"""
            rm -rf "$folder/files" "$folder/racine" "$folder/share"
            inputs=$folder/share/inputs; mkdir -p "$inputs" "$folder/files" "$folder/early/kernel" "$folder/racine/usr/lib/firmware" "$folder/racine/usr/lib64" "$folder/racine/usr/sbin" "$folder/racine/etc" "$folder/racine/scripts/init-top"
            for name in lib lib64 sbin; do ln -s "usr/$name" "$folder/racine/$name"; done
            touch "$folder/racine/scripts/functions" "$folder/racine/scripts/init-top/00a"
            printf '/scripts/init-top/00a "$@"\n[ -e /conf/param.conf ] && . /conf/param.conf\n' >"$folder/racine/scripts/init-top/ORDER"
            {"{ (cd \"$folder/early\" && find . | cpio --quiet -o -H newc); (cd \"$folder/racine\" && find . | cpio --quiet -o -H newc | gzip); } >\"$folder/original\""}
            {prepare}
            ntl_initrd_place "$folder/original" "$folder/files" {string.Join(' ', files)}
            """);
        Assert.True(code == 0, text);
        var root = Path.Combine(_folder, "files");
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f)).Order(StringComparer.Ordinal).ToList();
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_folder, "files", path));

    private (int Code, string Text) Run(string commands)
    {
        var script = Path.Combine(_folder, "essai.sh");
        var text = new StringBuilder("set -euo pipefail\n").AppendLine(LinuxShell.Common()).AppendLine(LinuxShell.Host())
            .AppendLine($"folder='{_folder}' NTL_SESSION='{_folder}/session' NTL_SHARE='{_folder}/share' NTL_OUT='{_folder}/outputs'\nmkdir -p \"$NTL_SESSION\"").AppendLine(commands);
        File.WriteAllText(script, text.ToString().ReplaceLineEndings("\n"));
        return LinuxStepTrial.Bash($"bash '{script}'");
    }
}
