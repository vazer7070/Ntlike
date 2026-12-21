using System.Text;
using Ntlike.Core.Domain;

namespace Ntlike.Core.Tests.Domain;

/// <summary>Décodage des blobs djoin : fichier /savefile (UTF-16 LE, souvent sans BOM, nul final) et sortie /printblob (ASCII).</summary>
public sealed class OfflineDomainBlobTests
{
    /// <summary>Blob synthétique : 96 octets pseudo-aléatoires encodés en base64 (128 caractères).</summary>
    internal static readonly string SampleBlob = Convert.ToBase64String(Enumerable.Range(0, 96).Select(i => (byte)((i * 37) + 11)).ToArray());

    [Fact]
    public void Savefile_format_utf16_without_bom_and_trailing_nul_is_decoded()
    {
        var bytes = Encoding.Unicode.GetBytes(SampleBlob + "\0");

        var content = OfflineDomainBlob.Read(bytes);

        Assert.True(content.IsValid, content.Error);
        Assert.Equal(SampleBlob, content.Blob);
        Assert.Equal(OfflineBlobEncoding.Utf16LittleEndian, content.Encoding);
    }

    [Theory]
    [InlineData("utf-16le-bom", OfflineBlobEncoding.Utf16LittleEndian)]
    [InlineData("utf-16be-bom", OfflineBlobEncoding.Utf16BigEndian)]
    [InlineData("utf-8-bom", OfflineBlobEncoding.Utf8WithBom)]
    [InlineData("ascii", OfflineBlobEncoding.Ascii)]
    public void Common_encodings_are_detected(string kind, OfflineBlobEncoding expected)
    {
        var text = SampleBlob[..64] + "\r\n" + SampleBlob[64..] + "\r\n";
        var bytes = kind switch
        {
            "utf-16le-bom" => Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray(),
            "utf-16be-bom" => Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes(text)).ToArray(),
            "utf-8-bom" => Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray(),
            _ => Encoding.ASCII.GetBytes(text),
        };

        var content = OfflineDomainBlob.Read(bytes);

        Assert.Equal(expected, content.Encoding);
        Assert.Equal(SampleBlob, content.Blob);
    }

    [Theory]
    [InlineData("")]
    [InlineData("pas du base64 !")]
    [InlineData("QUJD")]
    [InlineData("QUJDRA=")]
    public void Invalid_or_implausible_blobs_are_rejected(string text)
    {
        var content = OfflineDomainBlob.Read(Encoding.ASCII.GetBytes(text));

        Assert.False(content.IsValid);
        Assert.Null(content.Blob);
        Assert.False(string.IsNullOrWhiteSpace(content.Error));
        Assert.Null(OfflineDomainBlob.Normalize(text));
    }

    [Fact]
    public void Oversized_files_are_rejected()
    {
        var content = OfflineDomainBlob.Read(new byte[OfflineDomainBlob.MaxFileSizeBytes + 1]);

        Assert.False(content.IsValid);
    }

    [Fact]
    public void Normalize_strips_whitespace_nul_and_bom()
    {
        Assert.Equal(SampleBlob, OfflineDomainBlob.Normalize("\uFEFF " + SampleBlob[..10] + "\n\t" + SampleBlob[10..] + "\0\0"));
        Assert.Null(OfflineDomainBlob.Normalize(null));
        Assert.Null(OfflineDomainBlob.Normalize("   "));
    }

    [Fact]
    public void Summary_never_shows_the_blob()
    {
        var content = OfflineDomainBlob.Read(Encoding.ASCII.GetBytes(SampleBlob));

        Assert.DoesNotContain(SampleBlob[..16], content.ToString(), StringComparison.Ordinal);
    }
}
