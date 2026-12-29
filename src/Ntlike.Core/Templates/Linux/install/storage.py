#!/usr/bin/python3
"""Complète les réponses d'Ubuntu avec ce qui ne se connaît que sur le poste : les disques choisis, les partitions à garder ou à reprendre.

Usage : storage.py /autoinstall.yaml              (early-commands : Subiquity relit ensuite le fichier)
        storage.py --mirror /autoinstall.yaml     (late-commands : ce qu'un RAID demande encore pour démarrer quand un disque manque)

Les règles de linux.install.disk sont lues comme dans disks.sh, et le chemin trouvé remplace « match » : Subiquity trie les disques par WWN et
n'écarte le support d'installation que pour certaines règles.
Les partitions existantes entrent dans storage.config avec leur place exacte et « preserve » ; une partition du preset qui en désigne une
(numéro, étiquette, UUID ou chemin) prend sa place, les autres vont dans la plus grande place libre de leur disque.
"""
import fnmatch
import json
import os
import re
import shutil
import subprocess
import sys

import yaml

MIB = 1 << 20
TARGET = "/target"
CACHE = "/etc/zfs/zpool.cache"
FLAGS = {
    "c12a7328-f81f-11d2-ba4b-00a0c93ec93b": "boot",
    "21686148-6449-6e6f-744e-656564454649": "bios_grub",
    "0657fd6d-a4ab-43c4-84e5-0933c84b4f4f": "swap",
    "ef": "boot",
    "82": "swap",
    "5": "extended",
    "f": "extended",
    "85": "extended",
}


def run(*command):
    return subprocess.run(command, check=True, stdout=subprocess.PIPE).stdout.decode()


def disks():
    """Disques, et tout ce qu'ils portent. Un disque dont un système de fichiers est monté, comme celui du support, n'est pas libre."""
    found = []

    def add(item):
        inside = [add(child) for child in item.get("children", [])]
        is_used = "/" in (item.get("mountpoint") or "") or any(inside)
        size, name = int(item["size"] or 0), item["name"]
        is_free = item["type"] == "disk" and not int(item["ro"]) and size >= 100 * MIB and not is_used and not re.match("/dev/(zram|ram|fd|nbd)", name)
        found.append({"path": name, "size": size, "ssd": not int(item["rota"]), "free": is_free})
        return is_used

    for disk in json.loads(run("lsblk", "-J", "-b", "-p", "-o", "NAME,TYPE,SIZE,ROTA,RO,MOUNTPOINT"))["blockdevices"]:
        add(disk)
    return found


def words(disk, is_name):
    """Ce qu'un motif peut désigner : modèle et numéros de série, ou chemin et liens."""
    if not is_name:
        return [disk["path"], *run("udevadm", "info", "-q", "symlink", "--root", "-n", disk["path"]).split()]
    properties = dict(line.split("=", 1) for line in run("udevadm", "info", "-q", "property", "-n", disk["path"]).splitlines() if "=" in line)
    return [properties.get(key, "") for key in ("ID_SERIAL", "ID_SERIAL_SHORT", "ID_MODEL")] + [run("lsblk", "-dn", "-o", key, disk["path"]).strip() for key in ("MODEL", "SERIAL")]


def choose(found, rule, by_room):
    """Disque d'une règle du preset, retiré de « found » ; « le plus grand » est celui qui a le plus de place libre, si aucune partition n'est désignée."""
    word, pattern = rule[0], (rule[1:] or [""])[0]
    if word == "path" and "*" not in pattern:
        path = os.path.realpath(pattern) if pattern.startswith("/dev/disk/") else pattern
        kept = [d for d in found if d["path"] == path]
    else:
        kept = [d for d in found if d["free"]]
        if word in ("ssd", "hdd"):
            kept = [d for d in kept if d["ssd"] == (word == "ssd")]
        elif word in ("path", "name"):
            kept = [d for d in kept if any(fnmatch.fnmatchcase(text, pattern) for text in words(d, word == "name"))]
        if word in ("first", "path", "name"):
            kept.sort(key=lambda d: [int(part) if part.isdigit() else part for part in re.split("([0-9]+)", d["path"])])
        elif by_room and word != "smallest":
            kept.sort(key=lambda d: largest_gap(existing(d["path"])[1], d["size"] - MIB)[1], reverse=True)
        else:
            # À taille égale, le même que « sort -n » sur « taille plateaux chemin ».
            kept.sort(key=lambda d: (d["size"], not d["ssd"], d["path"]), reverse=word != "smallest")
    if not kept:
        sys.exit(f"storage.py : aucun disque pour la règle « {' '.join(rule)} »")
    found.remove(kept[0])
    return kept[0]


def size_of(value):
    return -1 if value == -1 else int(str(value)[:-1]) * MIB


def existing(path):
    """Table et partitions d'un disque, positions en octets."""
    try:
        table = json.loads(run("sfdisk", "-J", path))["partitiontable"]
    except subprocess.CalledProcessError:
        return None, []
    sector, parts = int(table.get("sectorsize", 512)), []
    for part in table.get("partitions", []):
        tags = dict(line.split("=", 1) for line in subprocess.run(["blkid", "-p", "-o", "export", part["node"]], stdout=subprocess.PIPE).stdout.decode().splitlines() if "=" in line)
        number = part["node"][len(path):].lstrip("p")
        names = {number, part["node"], part.get("name", ""), part.get("uuid", ""), tags.get("LABEL", ""), tags.get("UUID", "")}
        parts.append({
            "number": int(number), "offset": part["start"] * sector, "size": part["size"] * sector, "names": {n.lower() for n in names if n},
            "type": part["type"].lower(), "fstype": tags.get("TYPE", ""),
        })
    return table["label"], sorted(parts, key=lambda p: p["offset"])


def largest_gap(parts, end):
    start, best = MIB, (0, 0)
    for part in [*parts, {"offset": end, "size": 0}]:
        stop = part["offset"] // MIB * MIB
        if stop - start > best[1]:
            best = (start, stop - start)
        start = max(start, -(-(part["offset"] + part["size"]) // MIB) * MIB)
    return best


def boot_actions(wanted, table):
    """Partitions de démarrage à ne pas créer : celles de l'autre micrologiciel si le preset les laisse au choix, le code de GRUB sans GPT."""
    is_uefi = os.path.isdir("/sys/firmware/efi")
    flags = {a["flag"]: a for a in wanted if a.get("flag") in ("boot", "bios_grub")}
    if is_uefi and "boot" in flags:
        flags["boot"]["grub_device"] = True
    dropped = [flags["bios_grub" if is_uefi else "boot"]] if len(flags) == 2 else []
    if table == "msdos" and "bios_grub" in flags and flags["bios_grub"] not in dropped:
        dropped.append(flags["bios_grub"])
    return dropped


def flag_of(part, table):
    flag = "logical" if table == "msdos" and part["number"] > 4 else FLAGS.get(part["type"])
    return {"flag": flag} if flag else {}


def rejoin(config, picked, others):
    """Une étiquette, un UUID ou un chemin désigne une partition où qu'elle soit : elle passe sous son propre disque, ajouté s'il manque."""
    for action in [a for a in config if a["type"] == "partition" and "ntlike" in a]:
        asked = str(action["ntlike"]["device"]).lower()
        homes = [p for p in picked if any(asked in part["names"] for part in p[3])]
        if asked.isdigit() or any(p[0]["id"] == action["device"] for p in homes):
            continue
        for other in others if not homes else []:
            table, parts = existing(other["path"])
            if any(asked in part["names"] for part in parts):
                disk = {"type": "disk", "id": f"disk-other-{len(picked) + 1}", "path": other["path"], "preserve": True}
                config.insert(config.index(picked[-1][0]) + 1, disk)
                homes = [(disk, other, table, parts)]
                picked += homes
                others.remove(other)
                break
        if homes:
            action["device"] = homes[0][0]["id"]


def main(path):
    with open(path, encoding="utf-8") as file:
        document = yaml.safe_load(file)
    storage = document.get("autoinstall", document).get("storage", {})
    asked = storage.pop("ntlike", None)
    if asked is None:
        # Section donnée par l'utilisateur : rien à compléter.
        return
    found = disks()
    if "layout" in storage:
        storage["layout"]["match"] = {"path": choose(found, asked["disks"][0], storage["layout"].get("mode") == "use_gap")["path"]}
    else:
        config, picked = storage["config"], []
        for disk, rule in zip([a for a in config if a["type"] == "disk"], asked["disks"]):
            chosen = choose(found, rule, "existing" in asked and not any("ntlike" in a for a in config if a["type"] == "partition" and a["device"] == disk["id"]))
            disk.pop("match", None)
            disk["path"] = chosen["path"]
            picked.append((disk, chosen))
        if "existing" in asked:
            keep(config, [(disk, chosen, *existing(chosen["path"])) for disk, chosen in picked], [d for d in found if d["free"]])
    with open(path, "w", encoding="utf-8") as file:
        yaml.safe_dump(document, file, allow_unicode=True, sort_keys=False)


def keep(config, picked, others):
    """Place les partitions demandées parmi celles des disques choisis."""
    rejoin(config, picked, others)
    for disk, chosen, table, parts in picked:
        wanted, position = [a for a in config if a["type"] == "partition" and a["device"] == disk["id"]], config.index(disk) + 1
        if table is None:
            disk["preserve"] = False
        else:
            disk["ptable"] = {"dos": "msdos"}.get(table, table)
        for action in boot_actions(wanted, disk["ptable"]):
            wanted.remove(action)
            for other in [a for a in config if a is action or a.get("volume") == action["id"] or a.get("device") == "format-" + action["id"]]:
                config.remove(other)
        formats = {a["volume"]: a for a in config if a["type"] == "format"}
        taken, new = set(), []
        for action in wanted:
            asked = action.pop("ntlike", None)
            part = None
            if asked is not None:
                part = next((p for p in parts if str(asked["device"]).lower() in p["names"]), None)
                if part is None:
                    sys.exit(f"storage.py : partition {asked['device']} introuvable" + (f" sur {chosen['path']}" if str(asked["device"]).isdigit() else ""))
                if asked["keep"]:
                    formats[action["id"]].update(preserve=True, fstype=part["fstype"].replace("vfat", "fat32"))
                else:
                    action["wipe"] = "superblock"
            elif action.get("flag") in ("boot", "bios_grub"):
                # La partition EFI et le code de GRUB déjà là servent aussi au nouveau système.
                part = next((p for p in parts if FLAGS.get(p["type"]) == action["flag"] and p["number"] not in taken), None)
                if part is not None and part["fstype"] == "vfat":
                    formats[action["id"]]["preserve"] = True
            if part is None:
                new.append(action)
            else:
                taken.add(part["number"])
                action.update(number=part["number"], offset=part["offset"], size=part["size"], preserve=True)
                action.update(flag_of(part, disk["ptable"]))
        others = [{
            "type": "partition", "id": f"{disk['id']}-existing-{p['number']}", "device": disk["id"], "number": p["number"], "offset": p["offset"], "size": p["size"],
            "preserve": True, **flag_of(p, disk["ptable"]),
        } for p in parts if p["number"] not in taken]
        start, free = largest_gap(parts, chosen["size"] - MIB)
        numbers = [n for n in range(1, 5 if disk["ptable"] == "msdos" else 129) if n not in {p["number"] for p in parts}]
        if len(new) > len(numbers):
            sys.exit(f"storage.py : table de partitions pleine sur {chosen['path']}")
        for action in new:
            size = size_of(action["size"])
            # Le reste du disque : moins d'un Gio ne peut pas recevoir un système.
            is_short = size > free or (size == -1 and free < 1024 * MIB)
            size = free if size == -1 else size
            if is_short:
                sys.exit(f"storage.py : place libre insuffisante sur {chosen['path']}")
            action.update(number=numbers.pop(0), offset=start, size=size, preserve=False)
            start, free = start + size, free - size
        for action in wanted:
            config.remove(action)
        config[position:position] = sorted([*others, *wanted], key=lambda a: a["offset"])


def act(*command):
    result = subprocess.run(command, check=False, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    text = result.stdout.decode(errors="replace").strip()
    if result.returncode:
        raise RuntimeError(f"{' '.join(command)} : {text[-500:] or result.returncode}")
    return text


def write(path, text, mode="w"):
    os.makedirs(os.path.dirname(TARGET + path), exist_ok=True)
    with open(TARGET + path, mode, encoding="utf-8") as file:
        file.write(text)


def lasting_name(path):
    """Nom d'une partition qui ne suit pas l'ordre des disques."""
    links = run("udevadm", "info", "-q", "symlink", "--root", "-n", path).split()
    return next((link for place in ("/by-id/", "/by-partuuid/") for link in links if place in link), path)


def mirror(path):
    with open(path, encoding="utf-8") as file:
        document = yaml.safe_load(file)
    config = document.get("autoinstall", document).get("storage", {}).get("config", [])
    disks, places = {a["id"]: a.get("path") or a.get("match", {}).get("path", "") for a in config if a["type"] == "disk"}, {}
    for name, disk in disks.items():
        mine = [a["id"] for a in config if a["type"] == "partition" and a["device"] == name]
        places.update({part: f"{disk}{'p' if disk[-1:].isdigit() else ''}{number}" for number, part in enumerate(mine, 1)})

    # Les copies d'un volume ZFS : curtin n'en a créé que la première.
    pools = [a for a in config if a["type"] == "zpool"]
    own = [a for a in pools if a.get("ntlike")]
    for pool in own:
        for copy in pool["ntlike"]["mirror"]:
            lines = act("zpool", "list", "-vHP", pool["pool"]).splitlines()
            first = next(line.split()[0] for line in lines if line.split()[0].startswith("/"))
            act("zpool", "attach", "-fw", pool["pool"], first, lasting_name(places[copy]))
        act("zpool", "set", "cachefile=" + CACHE, pool["pool"])
    if own:
        shutil.copy(CACHE, TARGET + CACHE)

    has_dracut = os.path.exists(TARGET + "/usr/bin/dracut")
    if has_dracut:
        # Sans cela, dracut attend sans fin chaque partition montée quand il crée l'initramfs, dont la partition EFI du disque perdu.
        words = ["rd.auto=1"]
        if len(own) < len(pools):
            # ZFS posé sur un RAID : rien ne le ferait attendre que le RAID incomplet démarre.
            for raid in [a for a in config if a["type"] == "raid"]:
                words += ["rd.md.uuid=" + line[8:] for line in act("mdadm", "--detail", "--export", "/dev/" + raid["name"]).splitlines() if line.startswith("MD_UUID=")]
            write("/etc/systemd/system/zfs-import-cache.service.d/ntlike.conf", "[Unit]\nAfter=dracut-initqueue.service\n")
        for crypt in [a for a in config if a["type"] == "dm_crypt"]:
            # Sans eux, rd.auto demande aussi la phrase de passe de chaque autre disque chiffré du poste, et l'attend.
            words.append("rd.luks.uuid=luks-" + act("cryptsetup", "luksUUID", act("lsblk", "-nrpso", "NAME", "/dev/mapper/" + crypt["dm_name"]).splitlines()[1]))
        write("/etc/dracut.conf.d/60-ntlike-raid.conf", f'hostonly_cmdline="no"\nkernel_cmdline+=" {" ".join(words)} "\n')
    if has_dracut or own:
        act("curtin", "in-target", "-t", TARGET, "--", "update-initramfs", "-u", "-k", "all")


if __name__ == "__main__":
    if sys.argv[1] != "--mirror":
        main(sys.argv[1])
    else:
        try:
            mirror(sys.argv[2])
        except Exception as error:  # pylint: disable=broad-except
            # Comme le lanceur : l'installation se termine, l'échec est montré à l'ouverture de session.
            print(f"storage.py : {error}")
            write("/var/log/ntlike/install/mirror.log", f"{error}\n", "a")
            write("/etc/motd.d/ntlike", "NTLike : le miroir des disques est incomplet (/var/log/ntlike/install/mirror.log).\n", "a")
