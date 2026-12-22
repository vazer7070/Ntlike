using System.Buffers.Binary;

namespace Ntlike.Core.Linux.Images.Compression;

/// <summary>Décodage d'un petit flux xz entier en mémoire : un bloc de squashfs.</summary>
/// <remarks>Garde ses tables d'un appel à l'autre ; ne sert qu'à un fil à la fois.</remarks>
internal sealed class XzBlockDecoder
{
    private readonly Lzma2Decoder _lzma2 = new();

    /// <summary>Décode <paramref name="input"/> et rend le nombre d'octets écrits.</summary>
    /// <exception cref="InvalidDataException">Données abîmées, ou plus longues que <paramref name="output"/>.</exception>
    public int Decode(ReadOnlySpan<byte> input, byte[] output)
    {
        var stream = XzFormat.ReadStreamHeader(input);
        var rest = input[XzFormat.StreamHeaderSize..];
        var written = 0;
        while (rest.Length > 0 && rest[0] != 0)
        {
            var header = XzFormat.ReadBlockHeader(rest);
            rest = rest[header.Size..];
            var data = rest;
            int from = written, start = written;
            while (Take(ref rest, 1)[0] is not 0 and var control)
            {
                var chunk = Lzma2Chunk.Read(control, Take(ref rest, Lzma2Chunk.HeaderSize(control)));
                _lzma2.Decode(chunk, Take(ref rest, chunk.PackedSize), output, ref start, ref written);
            }

            foreach (var filter in header.Filters)
            {
                filter.Apply(output.AsSpan(from, written - from));
            }

            Take(ref rest, -(data.Length - rest.Length) & 3);
            var check = Take(ref rest, stream.CheckSize);
            if (stream.Check == XzFormat.CheckCrc32 && BinaryPrimitives.ReadUInt32LittleEndian(check) != Crc32.Compute(output.AsSpan(from, written - from)))
            {
                throw LzmaDecoder.Damaged();
            }
        }

        return written;
    }

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> input, int count)
    {
        if (count > input.Length)
        {
            throw LzmaDecoder.Damaged();
        }

        var taken = input[..count];
        input = input[count..];
        return taken;
    }
}

/// <summary>Lecture en avant d'un fichier <c>.xz</c>, de n'importe quelle taille : une archive <c>.tar.xz</c>.</summary>
internal sealed class XzStream(Stream input) : ForwardStream
{
    /// <summary>Plus grand dictionnaire accepté, quatre fois celui de <c>xz -9</c>.</summary>
    private const int MaxDictionary = 256 * 1024 * 1024;

    private readonly Lzma2Decoder _lzma2 = new();
    private readonly byte[] _packed = new byte[Lzma2Chunk.MaxPackedSize];
    private byte[] _window = [];
    private int _dictionary;
    private int _start;
    private int _read;
    private int _written;
    private int _checkSize;
    private bool _inStream;
    private bool _inBlock;
    private bool _finished;
    private long _consumed;

    public override int Read(Span<byte> buffer)
    {
        while (_read == _written && !_finished)
        {
            Next();
        }

        var count = Math.Min(buffer.Length, _written - _read);
        _window.AsSpan(_read, count).CopyTo(buffer);
        _read += count;
        return count;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            input.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>Lit l'élément suivant du fichier : en-tête, morceau ou index.</summary>
    private void Next()
    {
        if (!_inStream)
        {
            OpenStream();
        }
        else if (!_inBlock)
        {
            OpenBlock();
        }
        else if (Take(1)[0] is not 0 and var control)
        {
            var chunk = Lzma2Chunk.Read(control, Take(Lzma2Chunk.HeaderSize(control)));
            Reserve(chunk);
            _lzma2.Decode(chunk, Take(chunk.PackedSize), _window, ref _start, ref _written);
        }
        else
        {
            Take((int)(-_consumed & 3));
            Take(_checkSize);
            _inBlock = false;
        }
    }

    private void OpenStream()
    {
        // Des flux peuvent se suivre, avec un bourrage de zéros entre eux.
        Span<byte> header = stackalloc byte[XzFormat.StreamHeaderSize];
        do
        {
            if (input.ReadAtLeast(header[..4], 4, throwOnEndOfStream: false) < 4)
            {
                _finished = true;
                return;
            }
        }
        while (header[..4].IndexOfAnyExcept((byte)0) < 0);

        Take(header.Length - 4).CopyTo(header[4..]);
        _checkSize = XzFormat.ReadStreamHeader(header).CheckSize;
        _inStream = true;
    }

    private void OpenBlock()
    {
        _consumed = 0;
        var size = Take(1)[0];
        if (size == 0)
        {
            // Index : nombre de blocs, puis deux tailles par bloc ; ensuite le bourrage, la somme et le pied du flux.
            for (var records = ReadVariable() * 2; records > 0; records--)
            {
                ReadVariable();
            }

            Take((int)(-_consumed & 3) + 4 + XzFormat.StreamHeaderSize);
            _inStream = false;
            return;
        }

        var header = new byte[(size + 1) * 4];
        header[0] = size;
        Take(header.Length - 1).CopyTo(header.AsSpan(1));
        var block = XzFormat.ReadBlockHeader(header);
        if (block.Filters.Count > 0)
        {
            throw new NotSupportedException("Archive xz avec un filtre de code machine.");
        }

        if (block.Dictionary > MaxDictionary)
        {
            throw new NotSupportedException("Archive xz avec un dictionnaire de plus de 256 Mio.");
        }

        _dictionary = (int)block.Dictionary;
        (_start, _read, _written, _consumed, _inBlock) = (0, 0, 0, 0, true);
    }

    /// <summary>Fait de la place pour un morceau en gardant le dictionnaire devant lui.</summary>
    private void Reserve(Lzma2Chunk chunk)
    {
        if (_written + chunk.Size <= _window.Length)
        {
            return;
        }

        // Le format compte les positions depuis le début du dictionnaire, modulo 16 : ce qui est jeté est un multiple de 16.
        var known = _written - _start;
        var keep = chunk.ResetsDictionary ? 0 : known - (Math.Max(0, known - _dictionary) & ~15);
        var largest = _dictionary + Math.Max(_dictionary / 2, 4 * Lzma2Chunk.MaxSize);
        var window = _window.Length == largest ? _window : new byte[Math.Clamp(_window.Length * 2L, 4 * Lzma2Chunk.MaxSize, largest)];
        if (keep + chunk.Size > window.Length)
        {
            window = new byte[largest];
        }

        Buffer.BlockCopy(_window, _written - keep, window, 0, keep);
        _window = window;
        (_start, _read, _written) = (0, keep, keep);
    }

    private long ReadVariable()
    {
        long value = 0;
        for (var shift = 0; shift < 63; shift += 7)
        {
            var part = Take(1)[0];
            value |= (long)(part & 0x7F) << shift;
            if (part < 0x80)
            {
                return value;
            }
        }

        throw LzmaDecoder.Damaged();
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        var data = _packed.AsSpan(0, count);
        if (input.ReadAtLeast(data, count, throwOnEndOfStream: false) < count)
        {
            throw new EndOfStreamException("Archive incomplète.");
        }

        _consumed += count;
        return data;
    }
}

/// <summary>Morceau LZMA2 : <paramref name="PackedSize"/> octets qui en donnent <paramref name="Size"/>.</summary>
internal readonly record struct Lzma2Chunk(byte Control, int Size, int PackedSize, byte Properties)
{
    public const int MaxSize = 2 * 1024 * 1024;

    public const int MaxPackedSize = 64 * 1024;

    public bool IsStored => Control < 0x80;

    public bool ResetsDictionary => Control is 1 or >= 0xE0;

    /// <summary>Taille de l'en-tête, sans l'octet de contrôle.</summary>
    public static int HeaderSize(byte control) => control switch
    {
        1 or 2 => 2,
        >= 0xC0 => 5,
        >= 0x80 => 4,
        _ => throw LzmaDecoder.Damaged(),
    };

    public static Lzma2Chunk Read(byte control, ReadOnlySpan<byte> header)
    {
        var low = (header[0] << 8 | header[1]) + 1;
        return control < 0x80
            ? new Lzma2Chunk(control, low, low, 0)
            : new Lzma2Chunk(control, low + ((control & 0x1F) << 16), (header[2] << 8 | header[3]) + 1, control >= 0xC0 ? header[4] : (byte)0);
    }
}

/// <summary>Suite de morceaux LZMA2 qui partagent un dictionnaire.</summary>
internal sealed class Lzma2Decoder
{
    private readonly LzmaDecoder _lzma = new();
    private bool _isReady;

    /// <param name="chunk">En-tête du morceau.</param>
    /// <param name="input">Données du morceau.</param>
    /// <param name="output">Sortie et dictionnaire.</param>
    /// <param name="start">Début du dictionnaire ; avance quand le morceau en commence un autre.</param>
    /// <param name="position">Position d'écriture, avancée.</param>
    public void Decode(Lzma2Chunk chunk, ReadOnlySpan<byte> input, byte[] output, ref int start, ref int position)
    {
        if (chunk.Size > output.Length - position)
        {
            throw LzmaDecoder.Damaged();
        }

        if (chunk.ResetsDictionary)
        {
            start = position;
        }

        if (chunk.IsStored)
        {
            input.CopyTo(output.AsSpan(position));
        }
        else
        {
            if (chunk.Control >= 0xC0)
            {
                _lzma.SetProperties(chunk.Properties);
                _isReady = true;
            }
            else if (!_isReady)
            {
                throw LzmaDecoder.Damaged();
            }
            else if (chunk.Control >= 0xA0)
            {
                _lzma.ResetState();
            }

            _lzma.Decode(input, output, start, position, position + chunk.Size);
        }

        position += chunk.Size;
    }
}
