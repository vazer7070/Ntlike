#!/usr/bin/env python3
"""Serveur d'essai qui répond aux postes comme le rôle WDS : proxyDHCP (ports 67 et 4011) et TFTP.

Même programme de démarrage à chaque demande, iPXE compris ; TFTP limité par ReadFilter, sans tenir compte de la casse, avec les
deux barres. L'état (registre) est celui que laisse Serveur-Simule.ps1. Les adresses viennent d'un autre serveur DHCP.

Usage : serveur-wds.py <carte> <adresse> <état.json>
"""
import fnmatch
import json
import os
import socket
import struct
import sys
import threading
import time

CARD, ADDRESS, STATE = sys.argv[1:4]
WDS = r"HKLM:\SYSTEM\CurrentControlSet\Services\WDSServer\Providers"
MAGIC = b"\x63\x82\x53\x63"
# Option 93 : tous les BIOS s'annoncent x86 (0).
ARCHITECTURES = {0: "x86", 6: "x86uefi", 7: "x64uefi", 9: "x64uefi", 11: "arm64"}


def log(text):
    print(f"{time.strftime('%H:%M:%S')} {text}", flush=True)


def registry():
    with open(STATE, encoding="utf-8-sig") as file:
        return json.load(file)["Registry"]


def value(keys, key, name):
    return keys.get(f"{WDS}\\{key}", {}).get(name)


def options_of(packet):
    options, at = {}, 240
    while at < len(packet) and packet[at] != 255:
        if packet[at] == 0:
            at += 1
            continue
        length = packet[at + 1]
        options[packet[at]] = packet[at + 2:at + 2 + length]
        at += 2 + length
    return options


def dhcp(port):
    server = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    server.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
    server.setsockopt(socket.SOL_SOCKET, socket.SO_BINDTODEVICE, CARD.encode())
    server.bind(("", port))
    while True:
        packet, sender = server.recvfrom(2048)
        if len(packet) < 244 or packet[0] != 1 or packet[236:240] != MAGIC:
            continue
        options = options_of(packet)
        kind = options.get(53, b"\0")[0]
        if not options.get(60, b"").startswith(b"PXEClient") or (port == 67 and kind != 1):
            continue
        architecture = ARCHITECTURES.get(struct.unpack(">H", options.get(93, b"\0\0")[:2])[0], "x64uefi")
        program = value(registry(), rf"WDSPXE\Providers\BINLSVC\BootPrograms\{architecture}", "Default") or ""
        ipxe = b"iPXE" in options.get(77, b"")
        answer = {53: bytes([2 if port == 67 else 5]), 54: socket.inet_aton(ADDRESS), 60: b"PXEClient"}
        if 97 in options:
            answer[97] = options[97]
        # L'offre dit seulement « serveur PXE » ; le fichier est demandé ensuite sur le port 4011.
        name = program.encode() if port == 4011 else b""
        if name:
            # Fichier BCD du poste, que bootmgr lit dans la réponse gardée en mémoire.
            answer[252] = rb"\Tmp\x64{0123}.bcd" + b"\0"
        reply = struct.pack(">BBBBIHH4s4s4s4s16s64s128s", 2, packet[1], packet[2], 0, struct.unpack(">I", packet[4:8])[0], 0, struct.unpack(">H", packet[10:12])[0],
                            packet[12:16], b"\0" * 4, socket.inet_aton(ADDRESS), packet[24:28], packet[28:44], b"\0" * 64, name) + MAGIC
        for tag, data in answer.items():
            reply += bytes([tag, len(data)]) + data
        reply += b"\xff"
        log(f"DHCP {port} {architecture}{' iPXE' if ipxe else ''} -> {name.decode() or 'PXEClient'}")
        target = (sender[0], sender[1] if port == 4011 else 68) if sender[0] != "0.0.0.0" else ("255.255.255.255", 68)
        server.sendto(reply, target)


def find(root, name):
    """Chemin du fichier demandé, comme le ferait Windows ; None s'il n'existe pas."""
    path = root
    for part in [p for p in name.replace("\\", "/").split("/") if p]:
        entries = {e.lower(): e for e in (os.listdir(path) if os.path.isdir(path) else [])}
        if part.lower() not in entries:
            return None
        path = os.path.join(path, entries[part.lower()])
    return path if os.path.isfile(path) else None


def send(name, fields, client):
    transfer = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    transfer.bind((ADDRESS, 0))
    transfer.settimeout(2)
    keys = registry()
    filters = value(keys, "WDSTFTP", "ReadFilter") or []
    root = value(keys, "WDSTFTP", "RootFolder")
    allowed = any(fnmatch.fnmatchcase(name.lower(), f.lower().replace("[", "[[]")) for f in filters)
    path = find(root, name) if allowed else None
    if path is None:
        log(f"TFTP {name} -> {'absent' if allowed else 'refusé'}")
        transfer.sendto(struct.pack(">HH", 5, 1 if allowed else 2) + b"refused\0", client)
        return
    with open(path, "rb") as file:
        data = file.read()
    asked = {fields[i].lower(): fields[i + 1] for i in range(0, len(fields) - 1, 2)}
    size = min(int(asked.get("blksize", 512)), 1456)
    agreed = [("blksize", size)] if "blksize" in asked else []
    if "tsize" in asked:
        agreed.append(("tsize", len(data)))
    log(f"TFTP {name} -> {len(data)}")
    blocks = [data[i:i + size] for i in range(0, len(data) + 1, size)]
    packets = [struct.pack(">HH", 3, (i + 1) & 0xFFFF) + b for i, b in enumerate(blocks)]
    if agreed:
        packets.insert(0, struct.pack(">H", 6) + b"".join(f"{k}\0{v}\0".encode() for k, v in agreed))
    for number, packet in enumerate(packets, 0 if agreed else 1):
        for _ in range(5):
            transfer.sendto(packet, client)
            try:
                while True:
                    answer, _ = transfer.recvfrom(600)
                    if answer[:2] == b"\0\5":
                        return
                    if answer[:2] == b"\0\4" and struct.unpack(">H", answer[2:4])[0] == number & 0xFFFF:
                        break
                break
            except socket.timeout:
                continue
        else:
            return


def tftp():
    server = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    server.bind((ADDRESS, 69))
    while True:
        packet, client = server.recvfrom(2048)
        if packet[:2] == b"\0\1":
            fields = [f.decode("utf-8", "replace") for f in packet[2:].split(b"\0")]
            threading.Thread(target=send, args=(fields[0], fields[2:], client), daemon=True).start()


for port in (67, 4011):
    threading.Thread(target=dhcp, args=(port,), daemon=True).start()
tftp()
