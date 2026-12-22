using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace Ntlike.Core.Linux.Images.FileSystems;

/// <summary>Octets d'une image, lus à n'importe quelle position et depuis plusieurs fils à la fois.</summary>
internal abstract class ImageSource : IDisposable
{
    public abstract long Length { get; }

    /// <summary>Remplit <paramref name="buffer"/> à partir de <paramref name="offset"/>.</summary>
    /// <exception cref="EndOfStreamException">La lecture dépasse la fin.</exception>
    public abstract void Read(long offset, Span<byte> buffer);

    public byte[] Read(long offset, int count)
    {
        // Contrôle avant l'allocation : une longueur vient souvent d'une image qui peut être abîmée.
        Check(offset, count);
        var data = new byte[count];
        Read(offset, data);
        return data;
    }

    public ushort ReadUInt16(long offset)
    {
        Span<byte> data = stackalloc byte[2];
        Read(offset, data);
        return BinaryPrimitives.ReadUInt16LittleEndian(data);
    }

    public uint ReadUInt32(long offset)
    {
        Span<byte> data = stackalloc byte[4];
        Read(offset, data);
        return BinaryPrimitives.ReadUInt32LittleEndian(data);
    }

    /// <summary>Partie de cette source ; elle ne la ferme pas.</summary>
    public ImageSource Slice(long offset, long length)
    {
        if (offset < 0 || length < 0 || offset > Length - length)
        {
            throw Truncated();
        }

        return new Part(this, offset, length);
    }

    /// <summary>Flux de lecture sur cette source ; il ne la ferme pas.</summary>
    public Stream OpenRead() => new SourceStream(this);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }

    protected void Check(long offset, long count)
    {
        if (offset < 0 || count < 0 || offset > Length - count)
        {
            throw Truncated();
        }
    }

    internal static EndOfStreamException Truncated() => new("Image incomplète ou abîmée.");

    private sealed class Part(ImageSource source, long start, long length) : ImageSource
    {
        public override long Length => length;

        public override void Read(long offset, Span<byte> buffer)
        {
            Check(offset, buffer.Length);
            source.Read(start + offset, buffer);
        }
    }
}

/// <summary>Fichier de l'ordinateur.</summary>
internal sealed class FileSource(string path) : ImageSource
{
    private readonly SafeFileHandle _file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
    private long? _length;

    public override long Length => _length ??= RandomAccess.GetLength(_file);

    public override void Read(long offset, Span<byte> buffer)
    {
        Check(offset, buffer.Length);
        while (buffer.Length > 0)
        {
            var count = RandomAccess.Read(_file, buffer, offset);
            if (count == 0)
            {
                throw Truncated();
            }

            offset += count;
            buffer = buffer[count..];
        }
    }

    protected override void Dispose(bool disposing) => _file.Dispose();
}

/// <summary>Flux qui sait lire n'importe quelle position d'une source.</summary>
internal sealed class SourceStream(ImageSource source) : ReadOnlySeekableStream
{
    public override long Length => source.Length;

    protected override int ReadAt(long position, Span<byte> buffer)
    {
        source.Read(position, buffer);
        return buffer.Length;
    }
}

/// <summary>Base des flux en lecture seule où l'on peut se déplacer.</summary>
internal abstract class ReadOnlySeekableStream : Stream
{
    private long _position;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Position
    {
        get => _position;
        set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Lit au moins un octet à <paramref name="position"/>, qui précède la fin ; <paramref name="buffer"/> ne la dépasse pas.</summary>
    protected abstract int ReadAt(long position, Span<byte> buffer);

    public override int Read(Span<byte> buffer)
    {
        var count = (int)Math.Min(buffer.Length, Math.Max(0, Length - _position));
        if (count == 0)
        {
            return 0;
        }

        count = ReadAt(_position, buffer[..count]);
        _position += count;
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override long Seek(long offset, SeekOrigin origin) =>
        Position = offset + origin switch { SeekOrigin.Current => _position, SeekOrigin.End => Length, _ => 0 };

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
