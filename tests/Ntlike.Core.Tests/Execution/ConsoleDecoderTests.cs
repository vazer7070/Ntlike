using System.Text;
using Ntlike.Core.Execution;

namespace Ntlike.Core.Tests.Execution;

/// <summary>Accents d'une sortie : page de code de la console, ou UTF-8 d'un script qui la change.</summary>
public sealed class ConsoleDecoderTests
{
    private const int French = 850;

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    [Theory]
    [InlineData("Terminé (code 0) : Régler l'écran")]
    [InlineData("L'opération a réussi. « Où ? » À Nîmes, Ça y est, noël, 10 % €uro")]
    [InlineData("ÉTÉ À L'ÎLE, DÉJÀ PRÊT ; GRÖßE, ÜBER")]
    [InlineData("┌──────┐ │ ░▒▓ │ └──────┘")]
    public void BothForms_GiveTheSameText(string text)
    {
        var codePage = ProcessRunner.GetEncodingOrUtf8(French);
        var known = codePage.GetString(codePage.GetBytes(text));

        Assert.Equal(known, Decode(codePage, codePage.GetBytes(text)));
        Assert.Equal(text, Decode(codePage, Utf8.GetBytes(text)));

        // Un script change la page de code au milieu, puis NTLike écrit la suite.
        Assert.Equal($"{known}\r\n{text}\r\n{known}", Decode(codePage, [.. codePage.GetBytes(known + "\r\n"), .. Utf8.GetBytes(text + "\r\n"), .. codePage.GetBytes(known)]));
    }

    [Fact]
    public void Characters_MayBeCutAnywhere()
    {
        var codePage = ProcessRunner.GetEncodingOrUtf8(French);
        byte[] output = [.. Utf8.GetBytes("é € 🙂 "), .. codePage.GetBytes("é"), .. "fin"u8, .. codePage.GetBytes("é")];

        for (var size = 1; size <= output.Length; size++)
        {
            Assert.Equal("é € 🙂 éfiné", Decode(codePage, output, size));
        }

        // Un début de caractère UTF-8 que rien ne suit est une lettre de la page de code.
        Assert.Equal("Ô", Decode(codePage, codePage.GetBytes("Ô"), 1));
    }

    [Theory]
    [InlineData("日")]
    [InlineData("🙂")]
    [InlineData("é")]
    public void LongTexts_WithoutAnyAsciiCharacter_AreRead(string character)
    {
        var codePage = ProcessRunner.GetEncodingOrUtf8(French);
        var text = string.Concat(Enumerable.Repeat(character, 5000));

        Assert.All([1, 7, 4096, int.MaxValue], size => Assert.Equal(text, Decode(codePage, Utf8.GetBytes(text), size)));
        Assert.Equal(new string('é', 5000), Decode(codePage, codePage.GetBytes(new string('é', 5000)), 4096));
    }

    [Fact]
    public void OtherEncodings_KeepTheirOwnDecoder()
    {
        Assert.IsNotType<ConsoleDecoder>(ConsoleDecoder.For(Utf8));
        Assert.IsNotType<ConsoleDecoder>(ConsoleDecoder.For(ProcessRunner.GetEncodingOrUtf8(932)));
        Assert.IsType<ConsoleDecoder>(ConsoleDecoder.For(ProcessRunner.GetEncodingOrUtf8(French)));
    }

    private static string Decode(Encoding encoding, byte[] output, int size = int.MaxValue)
    {
        var decoder = ConsoleDecoder.For(encoding);
        var text = new StringBuilder();
        var chars = new char[ConsoleDecoder.MaxCharCount(encoding, output.Length)];
        for (var at = 0; at < output.Length; at += Math.Min(size, output.Length - at))
        {
            text.Append(chars, 0, decoder.GetChars(output, at, Math.Min(size, output.Length - at), chars, 0, flush: false));
        }

        return text.Append(chars, 0, decoder.GetChars([], 0, 0, chars, 0, flush: true)).ToString();
    }
}
