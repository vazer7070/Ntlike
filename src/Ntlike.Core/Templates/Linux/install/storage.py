#!/usr/bin/python3
"""Complète les réponses d'Ubuntu avec les partitions présentes sur le poste, pour les garder ou les reprendre.

Usage : storage.py /autoinstall.yaml     (early-commands : Subiquity relit ensuite le fichier)

Les partitions existantes entrent dans storage.config avec leur place exacte et « preserve » ; une partition du preset qui en désigne une
(numéro, étiquette, UUID ou chemin) prend sa place, les autres vont dans la plus grande place libre de leur disque.
"""
import fnmatch
import json
import os
import subprocess
import sys

import yaml

MIB = 1 << 20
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
    """Disques, sans celui du support."""
    media = run("findmnt", "-nro", "SOURCE", "/cdrom").strip() if os.path.ismount("/cdrom") else ""
    found = []
    for disk in json.loads(run("lsblk", "-J", "-b", "-p", "-o", "NAME,TYPE,SIZE,ROTA,RO"))["blockdevices"]:
        parts = [c["name"] for c in disk.get("children", [])]
        if disk["type"] != "disk" or disk["ro"] or int(disk["size"]) < 100 * MIB or media in [disk["name"], *parts]:
            continue
        properties = dict(line.split("=", 1) for line in run("udevadm", "info", "-q", "property", disk["name"]).splitlines() if "=" in line)
        found.append({"path": disk["name"], "size": int(disk["size"]), "ssd": not disk["rota"], "serial": properties.get("ID_SERIAL", "")})
    return found


def choose(found, match, by_room):
    """Disque du preset ; « le plus grand » est celui qui a le plus de place libre, si aucune partition n'est désignée."""
    kept = [
        d for d in found
        if fnmatch.fnmatchcase(d["path"], match.get("path", "*")) and fnmatch.fnmatchcase(d["serial"], match.get("serial", "*")) and match.get("ssd", d["ssd"]) == d["ssd"]
    ]
    if match.get("size") == "largest" and by_room:
        kept.sort(key=lambda d: largest_gap(existing(d["path"])[1], d["size"] - MIB)[1], reverse=True)
    elif "size" in match:
        kept.sort(key=lambda d: d["size"], reverse=match["size"] == "largest")
    if not kept:
        sys.exit("storage.py : aucun disque ne correspond à " + json.dumps(match))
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
    if "config" not in storage:
        # Section donnée par l'utilisateur : rien à compléter.
        return
    storage.pop("ntlike", None)
    config, found, picked = storage["config"], disks(), []
    for disk in [a for a in config if a["type"] == "disk" and "match" in a]:
        chosen = choose(found, disk.pop("match"), not any("ntlike" in a for a in config if a["type"] == "partition" and a["device"] == disk["id"]))
        disk["path"] = chosen["path"]
        picked.append((disk, chosen, *existing(chosen["path"])))
    rejoin(config, picked, found)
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
    with open(path, "w", encoding="utf-8") as file:
        yaml.safe_dump(document, file, allow_unicode=True, sort_keys=False)


if __name__ == "__main__":
    main(sys.argv[1])
