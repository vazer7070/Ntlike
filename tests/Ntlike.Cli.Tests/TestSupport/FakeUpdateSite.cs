using System.Net;
using System.Security.Cryptography;
using Ntlike.Core.Downloads.Updates;

namespace Ntlike.Cli.Tests.TestSupport;

/// <summary>Catalogue des mises à jour et serveur de fichiers simulés : aucune connexion.</summary>
internal sealed class FakeUpdateSite : HttpMessageHandler, IUpdateCatalog
{
    private readonly Dictionary<string, List<(string Name, byte[] Content)>> _files = [];

    public List<CatalogUpdate> Updates { get; } = [];

    /// <summary>Recherches faites, dans l'ordre.</summary>
    public List<(string Query, int Page, CatalogRead Read)> Searches { get; } = [];

    /// <summary>Fichiers téléchargés.</summary>
    public List<string> Downloads { get; } = [];

    /// <summary>Autres fichiers servis, par nom.</summary>
    public Dictionary<string, byte[]> Contents { get; } = [];

    /// <summary>Coupe chaque envoi avant sa fin.</summary>
    public bool Cuts { get; set; }

    public UpdateCatalogException? Failure { get; set; }

    public bool HasMore { get; set; }

    public CatalogUpdate Add(int number, string title, string date, params string[] files)
    {
        var update = new CatalogUpdate
        {
            Id = $"{number:x8}-1111-4222-8333-444455556666", Title = title, Classification = "Security Updates", Products = "Windows 11",
            Date = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), Size = 4_500_000_000,
        };
        Updates.Add(update);
        _files[update.Id] = files.Select(f => (f, System.Text.Encoding.UTF8.GetBytes("contenu de " + f))).ToList();
        return update;
    }

    public string SearchAddress(string query) => "https://catalogue.test/Search.aspx?q=" + Uri.EscapeDataString(query);

    public Task<CatalogSearchPage> SearchAsync(string query, int page = 1, CatalogRead read = CatalogRead.Normal, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (read == CatalogRead.CacheOnly)
        {
            throw new UpdateCatalogException(CatalogErrorKind.NotCached, "Recherche pas encore faite dans le catalogue Microsoft.", SearchAddress(query));
        }

        Searches.Add((query, page, read));
        if (Failure is not null)
        {
            throw Failure;
        }

        var words = query.Split(' ');
        return Task.FromResult(new CatalogSearchPage
        {
            Query = query, Page = page, Address = SearchAddress(query), HasMore = HasMore,
            Updates = Updates
                .Where(u => words.All(w => w.StartsWith('-') ? !Contains(u, w[1..]) : Contains(u, w)))
                .OrderByDescending(u => u.Date)
                .ToList(),
        });
    }

    public Task<IReadOnlyList<CatalogFile>> GetFilesAsync(string updateId, CatalogRead read = CatalogRead.Normal, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CatalogFile>>(_files[updateId]
            .Select(f => new CatalogFile { Name = f.Name, Address = "https://fichiers.test/" + f.Name, Sha256 = Convert.ToHexStringLower(SHA256.HashData(Contents.GetValueOrDefault(f.Name) ?? f.Content)) })
            .ToList());

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var name = request.RequestUri!.Segments[^1];
        Downloads.Add(name);
        var bytes = Contents.TryGetValue(name, out var known) ? known : _files.Values.SelectMany(f => f).First(f => f.Name == name).Content;
        var content = new ByteArrayContent(bytes, 0, Cuts ? bytes.Length / 2 : bytes.Length);
        content.Headers.ContentLength = bytes.Length;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = content });
    }

    private static bool Contains(CatalogUpdate update, string word) => (update.Id + " " + update.Title).Contains(word, StringComparison.OrdinalIgnoreCase);
}
