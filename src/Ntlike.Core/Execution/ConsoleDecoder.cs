using System.Buffers;
using System.Text;
using System.Text.Unicode;

namespace Ntlike.Core.Execution;

/// <summary>
/// Décode ce qu'un programme écrit dans la page de code de la console, sauf ce qu'il écrit en UTF-8, comme git, winget ou un script qui fait
/// <c>chcp 65001</c>. Une suite d'octets hors ASCII n'est lue en UTF-8 que si elle l'est en entier : les lettres accentuées d'une page de code n'en forment pas.
/// </summary>
internal sealed class ConsoleDecoder : Decoder
{
    /// <summary>Une suite plus longue est décidée avant sa fin.</summary>
    private const int MaxRun = 1024;

    private readonly char[] _codePage;
    private readonly byte[] _run = new byte[MaxRun];
    private int _count;

    private ConsoleDecoder(Encoding codePage) => _codePage = codePage.GetChars([.. Enumerable.Range(0, 256).Select(b => (byte)b)]);

    /// <summary>Décodeur d'une sortie ; celui de l'encodage si ses caractères tiennent sur plusieurs octets.</summary>
    public static Decoder For(Encoding encoding) => encoding.IsSingleByte ? new ConsoleDecoder(encoding) : encoding.GetDecoder();

    /// <summary>Taille du tampon qui reçoit ce nombre d'octets décodés.</summary>
    public static int MaxCharCount(Encoding encoding, int byteCount) => encoding.IsSingleByte ? byteCount + MaxRun : encoding.GetMaxCharCount(byteCount) + 2;

    public override int GetCharCount(byte[] bytes, int index, int count) => count + _count;

    public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex) => GetChars(bytes, byteIndex, byteCount, chars, charIndex, flush: false);

    public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex, bool flush)
    {
        var at = charIndex;
        foreach (var b in bytes.AsSpan(byteIndex, byteCount))
        {
            if (b < 0x80)
            {
                at += WriteRun(chars.AsSpan(at), isWhole: true);
                chars[at++] = _codePage[b];
                continue;
            }

            _run[_count++] = b;
            if (_count == MaxRun)
            {
                at += WriteRun(chars.AsSpan(at), isWhole: false);
            }
        }

        return at + (flush ? WriteRun(chars.AsSpan(at), isWhole: true) : 0) - charIndex;
    }

    /// <summary>Écrit la suite en attente ; inachevée, elle garde le début de son dernier caractère.</summary>
    private int WriteRun(Span<char> chars, bool isWhole)
    {
        var end = _count;
        for (var i = 1; !isWhole && i <= 3 && end == _count; i++)
        {
            end = Rune.DecodeFromUtf8(_run.AsSpan(_count - i, i), out _, out _) == OperationStatus.NeedMoreData ? _count - i : end;
        }

        var run = _run.AsSpan(0, end);
        var written = end;
        if (Utf8.IsValid(run))
        {
            written = Encoding.UTF8.GetChars(run, chars);
        }
        else
        {
            for (var i = 0; i < end; i++)
            {
                chars[i] = _codePage[run[i]];
            }
        }

        _run.AsSpan(end, _count - end).CopyTo(_run);
        _count -= end;
        return written;
    }
}
