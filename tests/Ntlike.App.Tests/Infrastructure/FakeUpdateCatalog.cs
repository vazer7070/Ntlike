using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Ntlike.Core.Downloads.Updates;

namespace Ntlike.App.Tests.Infrastructure;

/// <summary>Catalogue des mises à jour et serveur de fichiers simulés : aucun accès au réseau.</summary>
public sealed class FakeUpdateCatalog : HttpMessageHandler, IUpdateCatalog
{
    public const string Lcu = "windows11.0-kb5072033-x64.msu";

    private readonly Dictionary<string, List<string>> _files = [];

    public FakeUpdateCatalog()
    {
        AddUpdate(1, "2025-12 Cumulative Update for Windows 11, version 24H2 for x64-based Systems (KB5072033) (26100.7462)", "Security Updates", "2025-12-09", 4_512_000_000, Lcu, "windows11.0-kb5043080-x64.msu");
        AddUpdate(2, "2025-12 Cumulative Update Preview for Windows 11, version 24H2 for x64-based Systems (KB5074000) (26100.7600)", "Updates", "2025-12-22", 4_600_000_000, "windows11.0-kb5074000-x64.msu");
        AddUpdate(3, "2025-12 Cumulative Update for .NET Framework 3.5 and 4.8.1 for Windows 11, version 24H2 for x64 (KB5072000)", "Security Updates", "2025-12-09", 74_300_000, "windows11.0-kb5072000-x64-ndp481.msu");
        AddUpdate(4, "2025-12 Safe OS Dynamic Update for Windows 11, version 24H2 for x64-based Systems (KB5071000)", "Critical Updates", "2025-12-09", 312_000_000, "windows11.0-kb5071000-x64.cab");
        AddUpdate(5, "2024-06 Setup Dynamic Update for Windows 11, version 24H2 for x64-based Systems (KB5039000)", "Critical Updates", "2024-06-11", 11_000_000, "windows11.0-kb5039000-x64.cab");
        AddUpdate(6, "Intel - Net - 12.19.2.45", "Drivers (Networking)", "2025-03-04", 812_000, "e1d.cab");
        AddUpdate(7, "Dell Inc. - Firmware - 1.24.0", "Drivers (Other Hardware)", "2025-05-14", 24_000_000, "firmware.cab");
    }

    public List<CatalogUpdate> Updates { get; } = [];

    /// <summary>Recherches faites, dans l'ordre.</summary>
    public List<(string Query, int Page, CatalogRead Read)> Searches { get; } = [];

    /// <summary>Fichiers transférés.</summary>
    public List<string> Transfers { get; } = [];

    /// <summary>Contenu d'un fichier servi ; à défaut, un texte tiré de son nom.</summary>
    public Dictionary<string, byte[]> Contents { get; } = [];

    public UpdateCatalogException? Failure { get; set; }

    public bool HasMore { get; set; }

    /// <summary>Exécuté avant chaque réponse du serveur de fichiers (attente, panne).</summary>
    public Func<CancellationToken, Task> BeforeTransfer { get; set; } = static _ => Task.CompletedTask;

    public CatalogUpdate AddUpdate(int number, string title, string classification, string date, long size, params string[] files)
    {
        var update = new CatalogUpdate
        {
            Id = $"{number:x8}-1111-4222-8333-444455556666", Title = title, Classification = classification, Products = "Windows 11",
            Date = DateOnly.ParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), Size = size,
        };
        Updates.Add(update);
        _files[update.Id] = [.. files];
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
                .Where(u => words.All(w => w.StartsWith('-') && w.Length > 1 ? !Contains(u, w[1..]) : Contains(u, w)))
                .OrderByDescending(u => u.Date)
                .ToList(),
        });
    }

    public Task<IReadOnlyList<CatalogFile>> GetFilesAsync(string updateId, CatalogRead read = CatalogRead.Normal, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CatalogFile>>(_files[updateId]
            .Select(f => new CatalogFile { Name = f, Address = "https://fichiers.test/" + f, Sha256 = Convert.ToHexStringLower(SHA256.HashData(Content(f))) })
            .ToList());

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await BeforeTransfer(cancellationToken);
        var name = request.RequestUri!.Segments[^1];
        Transfers.Add(name);
        return new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new ByteArrayContent(Content(name)) };
    }

    /// <summary>Un cabinet commence par sa signature : NTLike refuse de développer autre chose.</summary>
    private byte[] Content(string name) =>
        Contents.TryGetValue(name, out var content) ? content : Encoding.UTF8.GetBytes((name.EndsWith(".cab", StringComparison.Ordinal) ? "MSCF " : string.Empty) + "contenu de " + name);

    private static bool Contains(CatalogUpdate update, string word) =>
        (update.Id + " " + update.Title).Contains(word, StringComparison.OrdinalIgnoreCase);
}
