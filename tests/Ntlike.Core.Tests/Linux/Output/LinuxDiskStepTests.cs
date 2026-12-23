using System.Text.RegularExpressions;
using Ntlike.Core.Linux.Hosts;
using Ntlike.Core.Tests.Linux.Hosts;

namespace Ntlike.Core.Tests.Linux.Output;

/// <summary>Fonctions des disques sur de petits disques réels, dans un espace de montage privé et sans réseau.</summary>
public sealed partial class LinuxDiskStepTests : IDisposable
{
    private static readonly bool IsUsable = LinuxMachine.IsUsable
        && LinuxMachine.Run("command -v jq sfdisk mkfs.ext4 mkfs.btrfs mkfs.fat mcopy btrfs qemu-img >/dev/null && unshare --net true && losetup -f").Code == 0;

    private const string MakeSystem = """
        mkdir -p "$NTL_ROOT"/{etc,usr/lib,boot/efi,home}
        echo 'PRETTY_NAME=Essai' >"$NTL_ROOT/usr/lib/os-release"

        """;

    private readonly string _directory = LinuxMachine.IsUsable ? LinuxMachine.CreateDirectory() : string.Empty;

    public void Dispose()
    {
        if (_directory.Length > 0)
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>
    /// Exécute ces commandes avec les fonctions de la machine qui construit. <c>inside</c> : dans une couche posée sur ce système, comme les étapes
    /// d'un disque ; rien n'y change cette machine.
    /// </summary>
    private string Run(string body)
    {
        File.WriteAllText(_directory + "/common.sh", LinuxShell.Common());
        File.WriteAllText(_directory + "/essai.sh", $$"""
            set -euo pipefail
            dir={{_directory}} NTL_TARGET=''
            export NTLIKE_CACHE=$dir/cache
            . "$dir/common.sh"
            {{LinuxShell.Host()}}
            {{LinuxShell.Template("loops.sh")}}
            NTL_FAMILY=debian NTL_MOMENT=image
            ntl_dirs "$dir/session" "$dir/share"
            ntl_open
            ntl_enter_root() { :; }
            ntl_leave_root() { :; }
            ntl_disk_nodes() { :; }
            trap 'detach_loops "$dir"' EXIT
            inside() {
                mkdir -p "$dir"/{up,work,root}
                mount -t overlay -o "lowerdir=/,upperdir=$dir/up,workdir=$dir/work" overlay "$dir/root"
                mount -t tmpfs dev "$dir/root/dev"
                mknod "$dir/root/dev/null" c 1 3
                ln -s /proc/self/fd "$dir/root/dev/fd"
                mount --rbind /proc "$dir/root/proc"
                { cat "$dir/common.sh"; printf 'NTL_ID=essai NTL_FAMILY=%s NTL_MOMENT=install\n' "$1"; cat; } >"$dir/root/essai.sh"
                chroot "$dir/root" bash -euo pipefail /essai.sh
                umount -l "$dir/root"
            }

            """.ReplaceLineEndings("\n") + body.ReplaceLineEndings("\n"));
        var (code, text) = LinuxMachine.Run($"unshare --net --mount --propagation private -- bash '{_directory}/essai.sh'");
        Assert.True(code == 0, text);
        return text;
    }

    [Theory]
    [InlineData("kernel/fs/ext4/ext4.ko", "ext2/ext3", "1234-ABCD", "GRUB_FORCE_PARTUUID=1234-abcd", false)]
    [InlineData("kernel/fs/ext4/ext4.ko", "btrfs", "1234-ABCD", "GRUB_FORCE_PARTUUID=1234-abcd", true)]
    [InlineData("kernel/fs/ext4/ext4.ko", "ext2/ext3", "", "GRUB_FORCE_PARTUUID=", true)]
    public void A_cloud_image_starts_from_the_new_root(string builtin, string type, string partition, string expected, bool isWarned)
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run($$"""
            inside debian <<'STEPS'
            rm -rf /etc/default/grub.d /usr/lib/modules
            mkdir -p /etc/default/grub.d /usr/lib/modules/6.8 /usr/lib/shim /usr/lib/grub/i386-pc /usr/lib/grub/x86_64-efi-signed
            touch /usr/lib/modules/6.8/vmlinuz /usr/lib/shim/shimx64.efi.signed /usr/lib/grub/x86_64-efi-signed/grubx64.efi.signed
            echo '{{builtin}}' >/usr/lib/modules/6.8/modules.builtin
            echo 'GRUB_FORCE_PARTUUID=old' >/etc/default/grub.d/40-force-partuuid.cfg
            stat() { if [ "$1" = -f ]; then echo '{{type}}'; else command stat "$@"; fi; }
            ntl_disk_initramfs_tool() { false; }
            ntl_packages_install() { echo "demandé : $*"; false; }
            ntl_disk_packages {{(partition.Length == 0 ? "lvm2" : string.Empty)}} || true
            ntl_disk_grub UUID=x '' '{{partition}}'
            grep PARTUUID /etc/default/grub.d/60-ntlike-disk.cfg
            STEPS
            """);
        Assert.Contains("\n" + expected + "\n", "\n" + text, StringComparison.Ordinal);
        if (partition.Length > 0)
        {
            Assert.Equal(isWarned, text.Contains("warning Ce disque ne démarrera pas", StringComparison.Ordinal));
            Assert.Equal(isWarned, text.Contains("demandé : package initramfs-tools", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void The_settings_forget_the_former_disk()
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run("""
            inside debian <<'STEPS'
            mkdir -p /etc/default/grub.d /etc/dracut.conf.d /etc/kernel /etc/initramfs-tools/conf.d
            rm -f /etc/default/grub.d/*
            printf 'GRUB_CMDLINE_LINUX="root=UUID=old resume=UUID=old quiet rd.lvm.lv=a/b rd.luks.uuid=c net.ifnames=0 rootflags=subvol=@"\nGRUB_DEVICE=/dev/sda1\n' >/etc/default/grub
            echo 'GRUB_CMDLINE_LINUX="$GRUB_CMDLINE_LINUX resume=/dev/x"' >/etc/default/grub.d/90-ntlike.cfg
            printf 'add_device+=" /dev/sda2 "\nkernel_cmdline="rd.lvm.lv=a/b splash"\n' >/etc/dracut.conf.d/x.conf
            echo 'root=UUID=old ro resume=/dev/sda2 quiet' >/etc/kernel/cmdline
            echo 'RESUME=UUID=old' >/etc/initramfs-tools/conf.d/resume
            echo 'UUID=new none swap sw 0 0' >/etc/fstab
            ntl_disk_forget UUID=root rootflags=subvol=/@
            cat /etc/default/grub /etc/default/grub.d/90-ntlike.cfg /etc/dracut.conf.d/x.conf /etc/kernel/cmdline /etc/initramfs-tools/conf.d/resume | tr -s ' '
            STEPS
            """);
        Assert.Equal(
            """
            GRUB_CMDLINE_LINUX=" quiet net.ifnames=0 "
            GRUB_CMDLINE_LINUX="$GRUB_CMDLINE_LINUX resume=/dev/x"
            kernel_cmdline=" splash"
            root=UUID=root rootflags=subvol=/@ ro quiet
            RESUME=UUID=new

            """.ReplaceLineEndings("\n"),
            text);
    }

    [Theory]
    [InlineData("subvol=@", "", "prefix=/@/boot", "args=rootflags=subvol=/@")]
    [InlineData("subvol=@", "part|300|ext4|/boot||boot|", "prefix= ", "args=rootflags=subvol=/@")]
    [InlineData("subvol=@", "part|300|btrfs|/boot|subvol=@boot|boot|", "prefix=/@boot", "args=rootflags=subvol=/@")]
    [InlineData("", "part|300|btrfs|/boot|subvol=@boot|boot|", "prefix=/@boot", "args= ")]
    public void Subvolumes_of_the_root_and_of_boot_are_told_apart(string root, string boot, string prefix, string arguments)
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run($$"""
            {{MakeSystem}}
            ntl_disk_do() { tr -d "'" | tr '\n' ' '; }
            ntl_disk_make essai '' 1500 <<<$'bios|1||||\nesp|64|vfat|/boot/efi||ESP|\n{{boot}}\npart||btrfs|/|{{root}}|root|'
            ntl_disk_close essai
            sfdisk --json "$NTL_SESSION/disks/essai/disk.raw" | jq -r '.partitiontable.partitions[-1].uuid | "\npartuuid=\(.)"'
            """);
        Assert.Contains(prefix, text, StringComparison.Ordinal);
        Assert.Contains(arguments, text, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Count(text, Regex.Escape(text.TrimEnd().Split('\n')[^1])));
    }

    [Fact]
    public void Fstab_keeps_only_what_the_new_disk_has()
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run(MakeSystem + """
            mkdir -p "$NTL_ROOT/var/log" "$NTL_ROOT/srv"
            truncate -s 1M "$NTL_ROOT/swapfile"
            mkswap -q -U 11111111-2222-3333-4444-555555555555 "$NTL_ROOT/swapfile"
            mount -t tmpfs essai "$NTL_ROOT/home"
            echo contenu >"$NTL_ROOT/home/fichier"
            printf '/home\n' >"$NTL_SESSION/root-mounts"
            printf '%s\n' 'UUID=old / ext4 defaults 0 1' 'UUID=h /home btrfs subvol=home 0 0' 'LABEL=data /srv ext4 defaults 0 2' 'UUID=s none swap sw 0 0' \
                '/swapfile none swap sw 0 0' '/absent none swap sw 0 0' 'serveur:/x /mnt nfs defaults 0 0' 'tmpfs /tmp tmpfs size=1g 0 0' >"$NTL_ROOT/etc/fstab"
            printf '/srv/a /var/log none bind 0 0' >>"$NTL_ROOT/etc/fstab"
            printf 'swap /dev/sda3 /dev/urandom swap\ndata UUID=z none luks\n' >"$NTL_ROOT/etc/crypttab"
            ntl_disk_make essai '' 1200 <<<$'esp|64|vfat|/boot/efi||ESP|\npart||ext4|/||root|'
            root=$NTL_SESSION/disks/essai/root
            echo "== $(cat "$root/home/fichier")"
            sed -E 's/^UUID=[^ ]* (\/|\/boot\/efi) /NEUF \1 /' "$root/etc/fstab"
            cat "$root/etc/crypttab"
            blkid -p -s UUID -o value "$root/swapfile"
            """);
        Assert.EndsWith(
            """
            == contenu
            NEUF / ext4 defaults,x-systemd.growfs 0 1
            NEUF /boot/efi vfat umask=0077,nofail 0 1
            LABEL=data /srv ext4 defaults,nofail 0 2
            /swapfile none swap sw 0 0
            serveur:/x /mnt nfs defaults 0 0
            tmpfs /tmp tmpfs size=1g 0 0
            /srv/a /var/log none bind 0 0
            data UUID=z none luks,nofail
            11111111-2222-3333-4444-555555555555

            """.ReplaceLineEndings("\n"),
            text,
            StringComparison.Ordinal);
        Assert.Contains("warning Partition absente de ce disque, rendue facultative : /srv", text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_archive_forgets_the_partitions_it_holds()
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run(MakeSystem + """
            mount -t tmpfs essai "$NTL_ROOT/home"
            echo contenu >"$NTL_ROOT/home/fichier"
            printf '/home\n' >"$NTL_SESSION/root-mounts"
            printf '# début\nUUID=old / ext4 defaults 0 1\nUUID=h /home ext4 defaults 0 2\ntmpfs /tmp tmpfs size=1g 0 0\n' >"$NTL_ROOT/etc/fstab"
            ntl_archive_open essai
            cat "$NTL_SESSION/disks/essai/root/home/fichier" "$NTL_SESSION/disks/essai/root/etc/fstab"
            """);
        Assert.Equal("contenu\n# début\nUUID=old / ext4 defaults 0 1\ntmpfs /tmp tmpfs size=1g 0 0\n", text);
    }

    [Fact]
    public void Wsl_mounts_no_partition()
    {
        if (!IsUsable)
        {
            return;
        }

        var line = Regex.Match(LinuxShell.Common(), @"then (sed -i [^\n]*(?:none\|swap)[^\n]*/etc/fstab); fi").Groups[1].Value;
        Assert.NotEmpty(line);
        var text = Run($$"""
            inside debian <<'STEPS'
            printf 'UUID=a / ext4 defaults 0 1\nLABEL=b /srv ext4 defaults 0 2\n/dev/sdb1 /x ext4 defaults 0 0\nserveur:/x /mnt nfs defaults 0 0\n' >/etc/fstab
            {{line}}
            cat /etc/fstab
            STEPS
            """);
        Assert.Equal("# UUID=a / ext4 defaults 0 1\n# LABEL=b /srv ext4 defaults 0 2\n# /dev/sdb1 /x ext4 defaults 0 0\nserveur:/x /mnt nfs defaults 0 0\n", text);
    }

    [Fact]
    public void Red_Hat_loaders_come_from_the_opened_disk()
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run(MakeSystem + """
            mkdir -p "$NTL_SESSION/disks/image" "$NTL_ROOT/boot/efi/EFI"/{BOOT,essai}
            for name in shimx64 grubx64 mmx64; do echo "$name signé" >"$NTL_ROOT/boot/efi/EFI/essai/$name.efi"; done
            echo '/dev/loopX|/boot/efi' >"$NTL_SESSION/disks/image/esp"
            mkdir -p "$dir/up/boot/efi/EFI"
            ntl_disk_copy_esp "$dir/up"
            inside redhat <<'STEPS'
            for name in grub-mkconfig grub2-mkconfig; do eval "$name() { mkdir -p \"\${2%/*}\"; echo 'linux /x' >\"\$2\"; }"; done
            for name in grub-mkimage grub2-mkimage; do eval "$name() { while [ \"\$1\" != -o ]; do shift; done; echo noyau >\"\$2\"; }"; done
            ntl_disk_loaders aaaa ext2 /boot
            cat /tmp/ntlike-disk/efi/EFI/BOOT/{BOOTX64,grubx64}.EFI 2>/dev/null || cat /tmp/ntlike-disk/efi/EFI/BOOT/{BOOTX64.EFI,grubx64.efi}
            echo "reste : $(find /boot/efi -mindepth 1)"
            STEPS
            """);
        Assert.EndsWith("shimx64 signé\ngrubx64 signé\nreste : \n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_system_of_an_Arch_disc_gets_its_kernel_and_a_normal_initramfs()
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run("""
            inside arch <<'STEPS'
            rm -rf /usr/lib/modules /boot/vmlinuz-linux
            mkdir -p /usr/lib/modules/6.12-arch /etc/mkinitcpio.d /etc/mkinitcpio.conf.d
            echo linux >/usr/lib/modules/6.12-arch/pkgbase
            echo noyau >/usr/lib/modules/6.12-arch/vmlinuz
            printf "PRESETS=('archiso')\n" >/etc/mkinitcpio.d/linux.preset
            touch /etc/mkinitcpio.conf.d/archiso.conf
            ntl_disk_archiso
            cat /boot/vmlinuz-linux /etc/mkinitcpio.d/linux.preset
            ls /etc/mkinitcpio.conf.d
            STEPS
            """);
        Assert.Equal("noyau\nALL_kver=\"/boot/vmlinuz-linux\"\nPRESETS=('default')\ndefault_image=\"/boot/initramfs-linux.img\"\n", text);
    }

    [Theory]
    [InlineData("label: dos\nstart=2048, size=600000, type=83\nstart=602112, size=300000, type=5\nstart=604160, size=100352, type=82", 1, 5, true)]
    [InlineData("label: dos\nsize=300M, type=83\nsize=50M, type=82", 1, 2, true)]
    [InlineData("label: gpt\nsize=1M, type=21686148-6449-6E6F-744E-656564454649\nsize=300M, type=L\nsize=50M, type=S", 2, 3, true)]
    [InlineData("label: gpt\nsize=300M, type=L\nsize=50M, type=L\nsize=50M, type=S", 1, 3, false)]
    public void The_root_grows_when_only_swap_follows_it(string table, int root, int swap, bool isGrown)
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run($$"""
            file=$dir/source.raw
            truncate -s 500M "$file"
            sfdisk -q "$file" >/dev/null 2>&1 <<'TABLE'
            {{table}}
            TABLE
            part() { sfdisk --json "$1" | jq -r --arg n "raw$2" '.partitiontable.partitions[] | select(.node | endswith($n)) | "\(.start * 512) \(.size * 512) \(.uuid) \(.type)"'; }
            read -r start size _ <<<"$(part "$file" {{root}})"
            ntl_loop "$file" "$start" "$size"
            mkfs.ext4 -q "$NTL_LOOP"
            mount "$NTL_LOOP" "$NTL_ROOT"
            mkdir "$NTL_ROOT/etc"
            echo PRETTY_NAME=Essai >"$NTL_ROOT/etc/os-release"
            umount "$NTL_ROOT"
            losetup -d "$NTL_LOOP"
            read -r start size before <<<"$(part "$file" {{swap}})"
            ntl_loop "$file" "$start" "$size"
            mkswap -q -U 11111111-2222-3333-4444-555555555555 -L echange "$NTL_LOOP"
            losetup -d "$NTL_LOOP"
            ntl_image_open "$file" 1000
            disk=$NTL_SESSION/disks/image/disk.raw
            read -r start now after <<<"$(part "$disk" {{swap}})"
            [ "$size $before" = "$now $after" ]
            blkid -p -O "$start" -S "$size" -s UUID -s LABEL -o value "$disk"
            sfdisk -V "$disk" >/dev/null
            echo "racine : $(($(stat -f -c '%b * %S' "$NTL_ROOT") / 1048576 > 700))"
            """);
        Assert.Contains("echange\n11111111-2222-3333-4444-555555555555\n", text, StringComparison.Ordinal);
        Assert.Contains($"racine : {(isGrown ? 1 : 0)}", text, StringComparison.Ordinal);
        Assert.Equal(!isGrown, text.Contains("warning La partition du système garde sa taille : une autre la suit.", StringComparison.Ordinal));
    }

    [Fact]
    public void Another_system_of_the_disk_is_named()
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run("""
            file=$dir/source.raw
            truncate -s 100M "$file"
            printf 'label: gpt\nsize=40M\nsize=40M\n' | sfdisk -q "$file" >/dev/null 2>&1
            while read -r start size; do
                ntl_loop "$file" $((start * 512)) $((size * 512))
                mkfs.ext4 -q "$NTL_LOOP"
                mount "$NTL_LOOP" "$NTL_ROOT"
                mkdir "$NTL_ROOT/etc"
                ln -s ../usr/lib/os-release "$NTL_ROOT/etc/os-release"
                umount "$NTL_ROOT"
                losetup -d "$NTL_LOOP"
            done < <(sfdisk --json "$file" | jq -r '.partitiontable.partitions[] | "\(.start) \(.size)"')
            ntl_image_open "$file"
            """);
        Assert.Contains("warning Un autre système reste tel quel : partition 2", text, StringComparison.Ordinal);
        Assert.Contains(", partition 1, ext4", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_split_file_read_at_start_is_said()
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run("""
            ntl_iso_extract() { mkdir -p "$3/casper" "$3/docs"; truncate -s 3M "$3/casper/filesystem.squashfs" "$3/docs/film.mp4"; echo court >"$3/casper/vmlinuz"; }
            echo iso >"$dir/a.iso"
            ntl_content_save "$dir/a.iso" folder "$dir/contenu" 2 | sort
            (cd "$dir/contenu" && find . -type f | sort)
            """);
        Assert.Equal(
            "##ntlike warning Découpé, à réunir avant usage : /casper/filesystem.squashfs\nDécoupé : /casper/filesystem.squashfs\nDécoupé : /docs/film.mp4\n"
            + "./casper/filesystem.squashfs.001\n./casper/filesystem.squashfs.002\n./casper/vmlinuz\n./docs/film.mp4.001\n./docs/film.mp4.002\n",
            text);
    }

    [Fact]
    public void A_fixed_vhd_has_whole_mebibytes()
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run("""
            truncate -s $((10 * 1048576 + 512)) "$dir/a.raw"
            ntl_disk_save "$dir/a.raw" vhdfixed "$dir/a.vhd"
            echo "$((($(stat -c %s "$dir/a.vhd") - 512) % 1048576))"
            """);
        Assert.EndsWith("\n0\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Leftover_loops_go_with_what_they_carry()
    {
        if (!IsUsable)
        {
            return;
        }

        var text = Run("""
            mkdir "$dir/a" "$dir/b"
            truncate -s 4M "$dir/a/x" "$dir/b/x"
            one=$(losetup -f --show "$dir/a/x")
            two=$(losetup -f --show -o 1048576 "$one")
            other=$(losetup -f --show "$dir/b/x")
            detach_loops "$dir/a"
            for loop in "$one" "$two" "$other"; do losetup -n -O BACK-FILE "$loop" 2>/dev/null | sed -n 's#.*/#reste #p' || true; done
            """);
        Assert.Equal("reste x\n", text);
    }

    [Fact]
    public void Only_the_mappings_of_NTLike_are_closed()
    {
        if (!IsUsable)
        {
            return;
        }

        // Ce noyau n'a pas forcément dm-crypt : un faux /sys montre un volume ouvert.
        var text = Run($$"""
            {{SysBlock().Replace(LinuxShell.Template("loops.sh"), "\"$dir/sys/")}}
            mkdir -p "$dir/sys/loop0/holders" "$dir"/sys/dm-{1,2}/{dm,holders}
            echo 7:0 >"$dir/sys/loop0/dev"
            echo 252:1 >"$dir/sys/dm-1/dev"
            echo 252:2 >"$dir/sys/dm-2/dev"
            echo ntlike-1-loop0 >"$dir/sys/dm-1/dm/name"
            echo donnees >"$dir/sys/dm-2/dm/name"
            ln -s ../../dm-1 "$dir/sys/loop0/holders/dm-1"
            ln -s ../../dm-2 "$dir/sys/loop0/holders/dm-2"
            cryptsetup() { echo "cryptsetup $*"; }
            release_device loop0 2>/dev/null
            """);
        Assert.Equal("cryptsetup close ntlike-1-loop0\n", text);
    }

    [GeneratedRegex("\"/sys/block/")]
    private static partial Regex SysBlock();
}
