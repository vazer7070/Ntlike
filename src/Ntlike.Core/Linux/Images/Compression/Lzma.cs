using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Ntlike.Core.Linux.Images.Compression;

/// <summary>
/// Décodeur LZMA : le tampon de sortie est aussi le dictionnaire. Sert aux blocs xz et LZMA2 de squashfs, au « MicroLZMA » d'erofs et
/// aux archives <c>.tar.xz</c>.
/// </summary>
/// <remarks>Écrit d'après la description publique du format LZMA (domaine public). Aucune donnée abîmée ne le fait sortir de ses tampons :
/// il lève <see cref="InvalidDataException"/>.</remarks>
internal sealed class LzmaDecoder
{
    private const int StateCount = 12;
    private const int MaxPositionStates = 16;
    private const ushort Half = 1024;

    private readonly ushort[] _isMatch = new ushort[StateCount * MaxPositionStates];
    private readonly ushort[] _isRep = new ushort[StateCount];
    private readonly ushort[] _isRepG0 = new ushort[StateCount];
    private readonly ushort[] _isRepG1 = new ushort[StateCount];
    private readonly ushort[] _isRepG2 = new ushort[StateCount];
    private readonly ushort[] _isRep0Long = new ushort[StateCount * MaxPositionStates];
    private readonly ushort[] _slot = new ushort[4 * 64];
    private readonly ushort[] _special = new ushort[128];
    private readonly ushort[] _align = new ushort[16];
    private readonly LengthCoder _matchLength = new();
    private readonly LengthCoder _repeatLength = new();
    private ushort[] _literal = [];

    private int _lc;
    private int _literalPositionMask;
    private int _positionMask;
    private int _state;
    private int _rep0;
    private int _rep1;
    private int _rep2;
    private int _rep3;

    /// <summary>Fixe lc, lp et pb d'après leur octet, puis remet les probabilités à zéro.</summary>
    public void SetProperties(byte value)
    {
        if (value >= 9 * 5 * 5)
        {
            throw Damaged();
        }

        _lc = value % 9;
        var lp = value / 9 % 5;
        var pb = value / 45;
        if (_lc + lp > 8)
        {
            throw Damaged();
        }

        _literalPositionMask = (1 << lp) - 1;
        _positionMask = (1 << pb) - 1;
        var size = 0x300 << (_lc + lp);
        if (_literal.Length != size)
        {
            _literal = new ushort[size];
        }

        ResetState();
    }

    public void ResetState()
    {
        foreach (var table in (ushort[][])[_isMatch, _isRep, _isRepG0, _isRepG1, _isRepG2, _isRep0Long, _slot, _special, _align, _literal])
        {
            Array.Fill(table, Half);
        }

        _matchLength.Reset();
        _repeatLength.Reset();
        (_state, _rep0, _rep1, _rep2, _rep3) = (0, 0, 0, 0, 0);
    }

    /// <summary>Décode jusqu'à remplir <paramref name="output"/> de <paramref name="position"/> à <paramref name="end"/>.</summary>
    /// <param name="input">Données du codeur d'intervalles, premier octet compris.</param>
    /// <param name="output">Sortie et dictionnaire.</param>
    /// <param name="start">Début du dictionnaire dans <paramref name="output"/> : rien n'est copié d'avant.</param>
    /// <param name="position">Première position écrite.</param>
    /// <param name="end">Fin de la sortie ; une répétition qui la dépasse est coupée.</param>
    public void Decode(ReadOnlySpan<byte> input, byte[] output, int start, int position, int end)
    {
        if (input.Length < 5 || (uint)end > (uint)output.Length || start < 0 || position < start)
        {
            throw Damaged();
        }

        var range = new RangeDecoder(input);
        var state = _state;
        int rep0 = _rep0, rep1 = _rep1, rep2 = _rep2, rep3 = _rep3;
        while (position < end)
        {
            var positionState = (position - start) & _positionMask;
            if (range.Bit(ref _isMatch[(state << 4) + positionState]) == 0)
            {
                var previous = position > start ? output[position - 1] : (byte)0;
                var context = 0x300 * ((((position - start) & _literalPositionMask) << _lc) + (previous >> (8 - _lc)));
                var probabilities = _literal.AsSpan(context, 0x300);
                var symbol = 1;
                if (state >= 7)
                {
                    if (rep0 >= position - start)
                    {
                        throw Damaged();
                    }

                    int matched = output[position - rep0 - 1];
                    do
                    {
                        var matchBit = (matched >> 7) & 1;
                        matched <<= 1;
                        var bit = range.Bit(ref probabilities[((1 + matchBit) << 8) + symbol]);
                        symbol = (symbol << 1) | bit;
                        if (matchBit != bit)
                        {
                            break;
                        }
                    }
                    while (symbol < 0x100);
                }

                while (symbol < 0x100)
                {
                    symbol = (symbol << 1) | range.Bit(ref probabilities[symbol]);
                }

                output[position++] = (byte)symbol;
                state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                continue;
            }

            int length;
            if (range.Bit(ref _isRep[state]) != 0)
            {
                if (range.Bit(ref _isRepG0[state]) == 0)
                {
                    if (range.Bit(ref _isRep0Long[(state << 4) + positionState]) == 0)
                    {
                        if (rep0 >= position - start)
                        {
                            throw Damaged();
                        }

                        output[position] = output[position - rep0 - 1];
                        position++;
                        state = state < 7 ? 9 : 11;
                        continue;
                    }
                }
                else
                {
                    int distance;
                    if (range.Bit(ref _isRepG1[state]) == 0)
                    {
                        distance = rep1;
                    }
                    else
                    {
                        if (range.Bit(ref _isRepG2[state]) == 0)
                        {
                            distance = rep2;
                        }
                        else
                        {
                            distance = rep3;
                            rep3 = rep2;
                        }

                        rep2 = rep1;
                    }

                    rep1 = rep0;
                    rep0 = distance;
                }

                length = _repeatLength.Decode(ref range, positionState);
                state = state < 7 ? 8 : 11;
            }
            else
            {
                (rep3, rep2, rep1) = (rep2, rep1, rep0);
                length = _matchLength.Decode(ref range, positionState);
                state = state < 7 ? 7 : 10;
                rep0 = Distance(ref range, length);
            }

            // Une distance négative (0xFFFFFFFF) est la marque de fin, qu'aucun de ces formats n'emploie.
            if ((uint)rep0 >= (uint)(position - start))
            {
                throw Damaged();
            }

            length = Math.Min(length + 2, end - position);
            var from = position - rep0 - 1;
            if (rep0 + 1 >= length)
            {
                output.AsSpan(from, length).CopyTo(output.AsSpan(position));
                position += length;
            }
            else
            {
                for (; length > 0; length--)
                {
                    output[position++] = output[from++];
                }
            }
        }

        (_state, _rep0, _rep1, _rep2, _rep3) = (state, rep0, rep1, rep2, rep3);
        range.Check();
    }

    private int Distance(ref RangeDecoder range, int length)
    {
        var slot = range.Tree(_slot.AsSpan(Math.Min(length, 3) << 6, 64), 6);
        if (slot < 4)
        {
            return slot;
        }

        var bits = (slot >> 1) - 1;
        var distance = (2 | (slot & 1)) << bits;
        if (slot < 14)
        {
            return distance + range.Reverse(_special.AsSpan(distance - slot), bits);
        }

        return unchecked(distance + (range.Direct(bits - 4) << 4) + range.Reverse(_align, 4));
    }

    internal static InvalidDataException Damaged() => new("Données compressées abîmées.");

    private sealed class LengthCoder
    {
        private readonly ushort[] _low = new ushort[MaxPositionStates * 8];
        private readonly ushort[] _middle = new ushort[MaxPositionStates * 8];
        private readonly ushort[] _high = new ushort[256];
        private ushort _choice;
        private ushort _choice2;

        public void Reset()
        {
            (_choice, _choice2) = (Half, Half);
            Array.Fill(_low, Half);
            Array.Fill(_middle, Half);
            Array.Fill(_high, Half);
        }

        public int Decode(ref RangeDecoder range, int positionState)
        {
            if (range.Bit(ref _choice) == 0)
            {
                return range.Tree(_low.AsSpan(positionState << 3, 8), 3);
            }

            return range.Bit(ref _choice2) == 0
                ? 8 + range.Tree(_middle.AsSpan(positionState << 3, 8), 3)
                : 16 + range.Tree(_high, 8);
        }
    }

    /// <summary>Décodeur d'intervalles. Après la fin de l'entrée il lit des zéros, puis <see cref="Check"/> refuse le résultat.</summary>
    private ref struct RangeDecoder
    {
        private readonly ReadOnlySpan<byte> _input;
        private int _position;
        private uint _range;
        private uint _code;

        public RangeDecoder(ReadOnlySpan<byte> input)
        {
            _input = input;
            _range = uint.MaxValue;
            _code = BinaryPrimitives.ReadUInt32BigEndian(input[1..]);
            _position = 5;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Bit(ref ushort probability)
        {
            uint value = probability;
            var bound = (_range >> 11) * value;
            int bit;
            if (_code < bound)
            {
                _range = bound;
                probability = (ushort)(value + ((2048 - value) >> 5));
                bit = 0;
            }
            else
            {
                _range -= bound;
                _code -= bound;
                probability = (ushort)(value - (value >> 5));
                bit = 1;
            }

            if (_range < 1u << 24)
            {
                Fill();
            }

            return bit;
        }

        public int Tree(Span<ushort> probabilities, int bits)
        {
            var symbol = 1;
            for (var i = 0; i < bits; i++)
            {
                symbol = (symbol << 1) | Bit(ref probabilities[symbol]);
            }

            return symbol - (1 << bits);
        }

        public int Reverse(Span<ushort> probabilities, int bits)
        {
            int symbol = 1, result = 0;
            for (var i = 0; i < bits; i++)
            {
                var bit = Bit(ref probabilities[symbol]);
                symbol = (symbol << 1) | bit;
                result |= bit << i;
            }

            return result;
        }

        public int Direct(int bits)
        {
            uint result = 0;
            for (; bits > 0; bits--)
            {
                _range >>= 1;
                var bit = _code >= _range ? 1u : 0;
                if (bit != 0)
                {
                    _code -= _range;
                }

                result = (result << 1) | bit;
                if (_range < 1u << 24)
                {
                    Fill();
                }
            }

            return (int)result;
        }

        public readonly void Check()
        {
            if (_position > _input.Length)
            {
                throw Damaged();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Fill()
        {
            _range <<= 8;
            _code = (_code << 8) | (_position < _input.Length ? _input[_position] : 0u);
            _position++;
        }
    }
}
