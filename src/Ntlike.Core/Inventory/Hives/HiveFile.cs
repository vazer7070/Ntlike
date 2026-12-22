using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace Ntlike.Core.Inventory.Hives;

/// <summary>
/// Lecture par blocs d'un fichier de ruche : les données (après l'en-tête) sont adressées comme dans les cellules, journaux de
/// transactions superposés. Les blocs lus sont gardés en mémoire dans la limite de <see cref="MaxCachedBlocks"/>.
/// </summary>
internal sealed class HiveFile : IDisposable
{
    private const int BlockSize = 64 * 1024;
    private const int MaxCachedBlocks = 512;
    private const int Sector = HiveBaseBlock.SectorSize;
    private const long MaxLogSize = 256L * 1024 * 1024;

    private static readonly string[] LogExtensions = [".LOG1", ".LOG2", ".LOG"];

    private readonly SafeFileHandle _handle;
    private readonly long _length;
    private readonly byte[]?[] _blocks;
    private readonly Queue<int> _loaded = new();
    private readonly Dictionary<long, (byte[] Log, int Offset)> _overlay = new();
    private readonly Lock _lock = new();

    private HiveFile(SafeFileHandle handle, long length, HiveBaseBlock header, RegistryHiveState state, HiveLog.Recovery? recovery)
    {
        _handle = handle;
        _length = length;
        Header = recovery?.Header ?? header;
        State = state;
        DataSize = recovery?.DataSize ?? Math.Min(header.DataSize, Math.Max(0, length - HiveBaseBlock.Size));
        foreach (var page in recovery?.Pages ?? [])
        {
            for (var i = 0; i < page.Length; i += Sector)
            {
                _overlay[(page.Offset + i) / Sector] = (page.Log, page.LogOffset + i);
            }
        }

        _blocks = new byte[]?[(DataSize + BlockSize - 1) / BlockSize];
    }

    public HiveBaseBlock Header { get; }

    public RegistryHiveState State { get; }

    /// <summary>Taille des données (sans l'en-tête).</summary>
    public long DataSize { get; }

    /// <exception cref="InvalidDataException">Le fichier n'est pas une ruche.</exception>
    public static HiveFile Open(string path)
    {
        var handle = OpenShared(path);
        try
        {
            var length = RandomAccess.GetLength(handle);
            Span<byte> sector = stackalloc byte[Sector];
            ReadExactly(handle, 0, sector);
            if (HiveBaseBlock.TryRead(sector) is not { } header)
            {
                throw new InvalidDataException($"Ce fichier n'est pas une ruche de registre : {path}");
            }

            if (!header.IsDirty)
            {
                return new HiveFile(handle, length, header, RegistryHiveState.Clean, null);
            }

            Span<byte> bin = stackalloc byte[32];
            ReadExactly(handle, HiveBaseBlock.Size, bin);
            var recovery = HiveLog.Recover(header, BinaryPrimitives.ReadInt64LittleEndian(bin[20..]), ReadLogs(path));
            return new HiveFile(handle, length, header, recovery is null ? RegistryHiveState.Dirty : RegistryHiveState.Recovered, recovery);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    /// <summary>Copie des octets des données ; faux hors limites.</summary>
    public bool TryRead(long offset, Span<byte> destination)
    {
        if (offset < 0 || offset + destination.Length > DataSize)
        {
            return false;
        }

        while (destination.Length > 0)
        {
            var block = Block((int)(offset / BlockSize));
            var start = (int)(offset % BlockSize);
            var count = Math.Min(destination.Length, BlockSize - start);
            block.AsSpan(start, count).CopyTo(destination);
            destination = destination[count..];
            offset += count;
        }

        return true;
    }

    public void Dispose() => _handle.Dispose();

    private static SafeFileHandle OpenShared(string path) =>
        File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);

    private static List<byte[]> ReadLogs(string path)
    {
        var logs = new List<byte[]>();
        foreach (var extension in LogExtensions)
        {
            try
            {
                using var handle = OpenShared(path + extension);
                var length = RandomAccess.GetLength(handle);
                if (length is > Sector and <= MaxLogSize)
                {
                    var content = new byte[length];
                    ReadExactly(handle, 0, content);
                    logs.Add(content);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Journal absent ou illisible : la ruche reste signalée comme non fermée.
            }
        }

        return logs;
    }

    /// <summary>Remplit le tampon ; ce qui dépasse la fin du fichier vaut zéro.</summary>
    private static void ReadExactly(SafeFileHandle handle, long offset, Span<byte> buffer)
    {
        while (buffer.Length > 0)
        {
            var read = RandomAccess.Read(handle, buffer, offset);
            if (read == 0)
            {
                buffer.Clear();
                return;
            }

            buffer = buffer[read..];
            offset += read;
        }
    }

    private byte[] Block(int index)
    {
        lock (_lock)
        {
            if (_blocks[index] is { } cached)
            {
                return cached;
            }

            byte[] block;
            if (_loaded.Count >= MaxCachedBlocks)
            {
                _blocks[_loaded.Dequeue()] = null;
            }

            block = new byte[BlockSize];
            var start = (long)index * BlockSize;
            if (HiveBaseBlock.Size + start < _length)
            {
                ReadExactly(_handle, HiveBaseBlock.Size + start, block);
            }

            if (_overlay.Count > 0)
            {
                for (var i = 0; i < BlockSize; i += Sector)
                {
                    if (_overlay.TryGetValue((start + i) / Sector, out var page))
                    {
                        page.Log.AsSpan(page.Offset, Sector).CopyTo(block.AsSpan(i));
                    }
                }
            }

            _blocks[index] = block;
            _loaded.Enqueue(index);
            return block;
        }
    }
}
