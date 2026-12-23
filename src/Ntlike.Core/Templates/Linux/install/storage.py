#!/usr/bin/python3
"""Complète les réponses d'Ubuntu avec les partitions présentes sur le poste, pour les garder ou les reprendre.

Usage : storage.py /autoinstall.yaml     (early-commands : Subiquity relit ensuite le fichier)

Les partitions existantes entrent dans storage.config avec leur place exacte et « preserve » ; une partition du preset qui en désigne une
(numéro, étiquette ou UUID) prend sa place, les autres vont dans la plus grande place libre de leur disque.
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


def choose(found, match):
    kept = [
        d for d in found
        if fnmatch.fnmatchcase(d["path"], match.get("path", "*")) and fnmatch.fnmatchcase(d["serial"], match.get("serial", "*")) and match.get("ssd", d["ssd"]) == d["ssd"]
    ]
    if "size" in match:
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


def main(path):
    with open(path, encoding="utf-8") as file:
        document = yaml.safe_load(file)
    storage = document.get("autoinstall", document)["storage"]
    storage.pop("ntlike", None)
    config, found = storage["config"], disks()
    formats = {a["volume"]: a for a in config if a["type"] == "format"}
    for disk in [a for a in config if a["type"] == "disk" and "match" in a]:
        chosen = choose(found, disk.pop("match"))
        disk["path"] = chosen["path"]
        table, parts = existing(chosen["path"])
        if table is None:
            disk["preserve"] = False
        else:
            disk["ptable"] = {"dos": "msdos"}.get(table, table)
        wanted, position = [a for a in config if a["type"] == "partition" and a["device"] == disk["id"]], config.index(disk) + 1
        taken, new = {}, []
        for action in wanted:
            asked = action.pop("ntlike", None)
            if action.get("flag") == "boot" and os.path.isdir("/sys/firmware/efi"):
                action["grub_device"] = True
            # La partition EFI et le code de GRUB déjà là servent aussi au nouveau système.
            if asked is None and action.get("flag") in ("boot", "bios_grub"):
                part = next((p for p in parts if FLAGS.get(p["type"]) == action["flag"] and p["number"] not in taken), None)
                if part is not None and action["flag"] == "boot":
                    if part["fstype"] == "vfat":
                        formats[action["id"]]["preserve"] = True
            elif asked is None:
                part = None
            else:
                part = next((p for p in parts if str(asked["device"]).lower() in p["names"]), None)
                if part is None:
                    sys.exit(f"storage.py : partition {asked['device']} introuvable sur {chosen['path']}")
                if asked["keep"]:
                    formats[action["id"]].update(preserve=True, fstype=part["fstype"].replace("vfat", "fat32"))
                else:
                    action["wipe"] = "superblock"
            if part is None:
                new.append(action)
            else:
                taken[part["number"]] = True
                action.update(number=part["number"], offset=part["offset"], size=part["size"], preserve=True)
        others = [{
            "type": "partition", "id": f"{disk['id']}-existing-{p['number']}", "device": disk["id"], "number": p["number"], "offset": p["offset"], "size": p["size"],
            "preserve": True, **({"flag": FLAGS[p["type"]]} if p["type"] in FLAGS else {}),
        } for p in parts if p["number"] not in taken]
        start, free = largest_gap(parts, chosen["size"] - MIB)
        numbers = iter(n for n in range(1, 129) if n not in {p["number"] for p in parts})
        for action in new:
            size = size_of(action["size"])
            size = free if size == -1 else size
            if size > free or size <= 0:
                sys.exit(f"storage.py : place libre insuffisante sur {chosen['path']}")
            action.update(number=next(numbers), offset=start, size=size, preserve=False)
            start, free = start + size, free - size
        for action in wanted:
            config.remove(action)
        config[position:position] = sorted([*others, *wanted], key=lambda a: a["offset"])
    with open(path, "w", encoding="utf-8") as file:
        yaml.safe_dump(document, file, allow_unicode=True, sort_keys=False)


if __name__ == "__main__":
    main(sys.argv[1])
