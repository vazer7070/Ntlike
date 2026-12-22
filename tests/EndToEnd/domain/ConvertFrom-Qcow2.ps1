<#
.SYNOPSIS
  Convertit une image de disque QCOW2 (sans chiffrement ni fichier de base) en VHD de taille fixe, sans outil tiers.
.DESCRIPTION
  Prend en charge les groupes compressés (deflate), comme les images infonuagiques d'Ubuntu. Hyper-V sait ensuite convertir
  le VHD en VHDX dynamique (Convert-VHD).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Path,
    [Parameter(Mandatory)] [string] $Destination
)
$ErrorActionPreference = 'Stop'
if (-not ('NtlikeEssai.Qcow2' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace NtlikeEssai
{
    public static class Qcow2
    {
        private const ulong OffsetMask = 0x00FFFFFFFFFFFE00UL;

        public static long ToFixedVhd(string source, string destination)
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            {
                var header = Read(input, 0, 112);
                if (U32(header, 0) != 0x514649FBU) throw new InvalidDataException("Ce fichier n'est pas une image QCOW2.");
                uint version = U32(header, 4);
                if (version != 2 && version != 3) throw new InvalidDataException("Version de QCOW2 non prise en charge : " + version);
                if (U64(header, 8) != 0) throw new InvalidDataException("L'image dépend d'un autre fichier (backing file).");
                if (U32(header, 32) != 0) throw new InvalidDataException("L'image est chiffrée.");
                ulong incompatible = version == 3 ? U64(header, 72) : 0;
                if ((incompatible & ~1UL) != 0) throw new InvalidDataException("Fonction QCOW2 non prise en charge : 0x" + incompatible.ToString("x"));
                int clusterBits = (int)U32(header, 20);
                int clusterSize = 1 << clusterBits;
                long size = (long)U64(header, 24);
                int entries = clusterSize / 8;
                var level1 = Read(input, (long)U64(header, 40), checked((int)U32(header, 36) * 8));
                int sizeShift = 62 - (clusterBits - 8);

                using (var output = new FileStream(destination, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 20))
                {
                    output.SetLength(size + 512);
                    var data = new byte[clusterSize];
                    for (int i = 0; i * 8 < level1.Length; i++)
                    {
                        long table = (long)(U64(level1, i * 8) & OffsetMask);
                        if (table == 0) continue;
                        var level2 = Read(input, table, clusterSize);
                        for (int j = 0; j < entries; j++)
                        {
                            ulong entry = U64(level2, j * 8);
                            long position = ((long)i * entries + j) * clusterSize;
                            if (entry == 0 || position >= size) continue;
                            int length = (int)Math.Min(clusterSize, size - position);
                            if ((entry & (1UL << 62)) != 0)
                            {
                                long offset = (long)(entry & ((1UL << sizeShift) - 1));
                                int sectors = (int)((entry >> sizeShift) & ((1UL << (62 - sizeShift)) - 1)) + 1;
                                int available = (int)Math.Min(sectors * 512L - (offset & 511), input.Length - offset);
                                Inflate(Read(input, offset, available), data);
                            }
                            else
                            {
                                long offset = (long)(entry & OffsetMask);
                                if (offset == 0 || (version == 3 && (entry & 1) != 0)) continue;
                                input.Position = offset;
                                Fill(input, data, length);
                            }

                            output.Position = position;
                            output.Write(data, 0, length);
                        }
                    }

                    output.Position = size;
                    output.Write(Footer(size), 0, 512);
                }

                return size;
            }
        }

        private static void Inflate(byte[] compressed, byte[] data)
        {
            using (var stream = new DeflateStream(new MemoryStream(compressed), CompressionMode.Decompress))
            {
                Fill(stream, data, data.Length);
            }
        }

        private static void Fill(Stream stream, byte[] buffer, int length)
        {
            int read = 0;
            while (read < length)
            {
                int count = stream.Read(buffer, read, length - read);
                if (count <= 0) throw new EndOfStreamException("Image QCOW2 tronquée.");
                read += count;
            }
        }

        private static byte[] Read(FileStream stream, long offset, int length)
        {
            var buffer = new byte[length];
            stream.Position = offset;
            Fill(stream, buffer, length);
            return buffer;
        }

        // Pied d'un VHD de taille fixe (« Virtual Hard Disk Image Format Specification », octets de poids fort en premier).
        private static byte[] Footer(long size)
        {
            var footer = new byte[512];
            Encoding.ASCII.GetBytes("conectix").CopyTo(footer, 0);
            Put(footer, 8, 2, 4);
            Put(footer, 12, 0x00010000, 4);
            Put(footer, 16, -1, 8);
            Put(footer, 24, (long)(DateTime.UtcNow - new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds, 4);
            Encoding.ASCII.GetBytes("ntlk").CopyTo(footer, 28);
            Put(footer, 32, 0x00010000, 4);
            Encoding.ASCII.GetBytes("Wi2k").CopyTo(footer, 36);
            Put(footer, 40, size, 8);
            Put(footer, 48, size, 8);
            Put(footer, 56, Geometry(size), 4);
            Put(footer, 60, 2, 4);
            Guid.NewGuid().ToByteArray().CopyTo(footer, 68);
            uint sum = 0;
            foreach (byte value in footer) sum += value;
            Put(footer, 64, ~sum, 4);
            return footer;
        }

        private static long Geometry(long size)
        {
            long sectors = Math.Min(size / 512, 65535L * 16 * 255);
            long perTrack, heads, cylinderHeads;
            if (sectors >= 65535L * 16 * 63)
            {
                perTrack = 255; heads = 16; cylinderHeads = sectors / perTrack;
            }
            else
            {
                perTrack = 17; cylinderHeads = sectors / perTrack;
                heads = Math.Max(4, (cylinderHeads + 1023) / 1024);
                if (cylinderHeads >= heads * 1024 || heads > 16) { perTrack = 31; heads = 16; cylinderHeads = sectors / perTrack; }
                if (cylinderHeads >= heads * 1024) { perTrack = 63; heads = 16; cylinderHeads = sectors / perTrack; }
            }

            return ((cylinderHeads / heads) << 16) | (heads << 8) | perTrack;
        }

        private static void Put(byte[] buffer, int offset, long value, int length)
        {
            for (int i = length - 1; i >= 0; i--) { buffer[offset + i] = (byte)value; value >>= 8; }
        }

        private static uint U32(byte[] buffer, int offset)
        {
            return ((uint)buffer[offset] << 24) | ((uint)buffer[offset + 1] << 16) | ((uint)buffer[offset + 2] << 8) | buffer[offset + 3];
        }

        private static ulong U64(byte[] buffer, int offset)
        {
            return ((ulong)U32(buffer, offset) << 32) | U32(buffer, offset + 4);
        }
    }
}
'@
}
$source = (Resolve-Path -LiteralPath $Path).ProviderPath
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$size = [NtlikeEssai.Qcow2]::ToFixedVhd($source, $target)
'{0} : disque de {1:N1} Go' -f $target, ($size / 1GB)
