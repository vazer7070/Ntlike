using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;

namespace Ntlike.App.Services.Unattend;

/// <summary>Résultat d'un essai, en une ligne.</summary>
/// <param name="Detail">Complément pour l'infobulle.</param>
public sealed record TestOutcome(bool IsSuccess, string Message, string? Detail = null);

/// <summary>Ouverture d'une connexion TCP.</summary>
public interface ITcpProbe
{
    /// <summary>Durée de la connexion, ou null si le serveur ne répond pas.</summary>
    Task<TimeSpan?> ConnectAsync(string host, int port, CancellationToken cancellationToken = default);
}

public sealed class TcpProbe : ITcpProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);

    public async Task<TimeSpan?> ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        using var client = new TcpClient();
        var watch = Stopwatch.StartNew();
        try
        {
            await client.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            return watch.Elapsed;
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }
}

/// <summary>Cherche les contrôleurs d'un domaine dans le DNS et vérifie que l'un d'eux répond, comme le fera le poste à joindre.</summary>
public sealed class DomainControllerTester
{
    private const int MaxControllers = 4;

    private readonly ISrvLookup _dns;
    private readonly ITcpProbe _tcp;

    public DomainControllerTester(ISrvLookup dns, ITcpProbe tcp)
    {
        _dns = dns ?? throw new ArgumentNullException(nameof(dns));
        _tcp = tcp ?? throw new ArgumentNullException(nameof(tcp));
    }

    /// <summary>Enregistrement que Windows demande pour trouver un contrôleur de domaine.</summary>
    public static string RecordName(string domain) => $"_ldap._tcp.dc._msdcs.{domain}";

    public async Task<TestOutcome> TestAsync(string domain, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(domain);
        var record = RecordName(domain.Trim().TrimEnd('.'));
        IReadOnlyList<SrvRecord> controllers;
        try
        {
            controllers = await _dns.LookupAsync(record, cancellationToken);
        }
        catch (IOException ex)
        {
            return new TestOutcome(false, ex.Message, record);
        }

        if (controllers.Count == 0)
        {
            return new TestOutcome(false, "Aucun contrôleur de domaine dans le DNS.", record);
        }

        var names = string.Join("\n", controllers.Select(c => $"{c.Target}:{c.Port.ToString(CultureInfo.InvariantCulture)}"));
        var tried = controllers.Take(MaxControllers).ToList();
        foreach (var controller in tried)
        {
            if (await _tcp.ConnectAsync(controller.Target, controller.Port, cancellationToken) is { } elapsed)
            {
                var milliseconds = Math.Max(1, (long)elapsed.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
                return new TestOutcome(true, $"{controller.Target} répond (LDAP, {milliseconds} ms)", names);
            }
        }

        var port = tried[0].Port.ToString(CultureInfo.InvariantCulture);
        return new TestOutcome(false, tried.Count == 1 ? $"{tried[0].Target} ne répond pas (port {port})." : $"Aucun contrôleur ne répond (port {port}).", names);
    }
}
