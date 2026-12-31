using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Ntlike.Gui.Tests.Journey;

/// <summary>
/// Répond à la place des serveurs de Microsoft : à toute adresse de catalogue, un catalogue d'une image ; à celle de l'image, un fichier de
/// cet ordinateur. Rien ne sort. La page lit la même liste et suit les mêmes adresses qu'avec les vrais serveurs.
/// </summary>
/// <param name="esd">Fichier au format de l'outil de création de support.</param>
/// <param name="bytesPerSecond">Débit, pour que la barre ait le temps d'être vue.</param>
internal sealed class LocalPublisher(string esd, long bytesPerSecond) : HttpMessageHandler
{
    private const string Name = "26200.6584.250915-1905.25h2_ge_release_svc_refresh_CLIENTCONSUMER_RET_x64FRE_fr-fr.esd";
    private const string Address = "http://dl.delivery.mp.microsoft.com/filestreamingservice/files/essai/" + Name;

    private readonly Lazy<string> _catalog = new(() =>
    {
        using var stream = File.OpenRead(esd);
        return string.Create(CultureInfo.InvariantCulture, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <MCT><Catalogs><Catalog version="3.0"><PublishedMedia><Files>
              <File id="1">
                <FileName>{Name}</FileName><LanguageCode>fr-fr</LanguageCode><Language>French</Language><Edition>Core</Edition>
                <Architecture>x64</Architecture><Size>{stream.Length}</Size><Sha256>{Convert.ToHexStringLower(SHA256.HashData(stream))}</Sha256>
                <FilePath>{Address}</FilePath><Key /><Architecture_Loc>%ARCH_64%</Architecture_Loc><Edition_Loc>%CLIENT%</Edition_Loc><IsRetailOnly>False</IsRetailOnly>
              </File>
            </Files></PublishedMedia></Catalog></Catalogs></MCT>
            """);
    });

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpContent content;
        var status = HttpStatusCode.OK;
        if (!request.RequestUri!.AbsoluteUri.Equals(Address, StringComparison.OrdinalIgnoreCase))
        {
            content = new StringContent(_catalog.Value, Encoding.UTF8, "text/xml");
        }
        else
        {
            var stream = File.OpenRead(esd);
            var from = request.Headers.Range?.Ranges.First().From ?? 0;
            stream.Position = from;
            content = new StreamContent(new SlowStream(stream, bytesPerSecond));
            content.Headers.ContentLength = stream.Length - from;
            if (from > 0)
            {
                status = HttpStatusCode.PartialContent;
                content.Headers.ContentRange = new ContentRangeHeaderValue(from, stream.Length - 1, stream.Length);
            }
        }

        var response = new HttpResponseMessage(status) { RequestMessage = request, Content = content };
        response.Headers.ETag = new EntityTagHeaderValue("\"essai\"");
        response.Headers.AcceptRanges.Add("bytes");
        return Task.FromResult(response);
    }

    /// <summary>Fichier lu à un débit donné.</summary>
    private sealed class SlowStream(Stream inner, long bytesPerSecond) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, Math.Max(1, bytesPerSecond / 20))], cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds((double)count / bytesPerSecond), cancellationToken).ConfigureAwait(false);
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
