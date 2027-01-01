using Ntlike.Core.Components.Dependencies;
using Ntlike.Core.Inventory;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Components.Protections;

/// <summary>
/// Ce que les services d'une image ajoutent à une fonction protégée : ceux dont les siens dépendent (<c>DependOnService</c>) et les
/// fichiers de tous. Sans image, <see cref="EffectiveRemovals"/> ne connaît que le catalogue ; à la construction,
/// <c>Services.ps1</c> et <c>Paths.ps1</c> appliquent la même règle.
/// </summary>
public sealed class ServiceNeeds
{
    private readonly IReadOnlyList<ImageServiceInfo> _services;
    private readonly ILookup<string, ImageServiceInfo> _byName;
    private readonly Dictionary<string, (IReadOnlyList<string> Services, IReadOnlyList<string> Files)> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="services">Services et pilotes de service de l'image.</param>
    public ServiceNeeds(IReadOnlyList<ImageServiceInfo> services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _byName = services.ToLookup(s => s.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Les mêmes services, sans les dépendances que le preset leur retire.</summary>
    public ServiceNeeds Without(Preset preset)
    {
        var services = ServiceDependencies.Apply(preset, _services);
        return ReferenceEquals(services, _services) ? this : new ServiceNeeds(services);
    }

    /// <summary>Services de la fonction présents dans l'image, et ceux dont ils dépendent, de proche en proche.</summary>
    public IReadOnlyList<ImageServiceInfo> Of(ProtectedFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        var pending = new Queue<ImageServiceInfo>(_services.Where(s => function.Needs(RemovalList.Services, s.Name)));
        var result = new Dictionary<string, ImageServiceInfo>(StringComparer.OrdinalIgnoreCase);
        while (pending.TryDequeue(out var service))
        {
            if (result.TryAdd(service.Name, service))
            {
                foreach (var needed in service.Dependencies.SelectMany(d => _byName[d.Trim()]))
                {
                    pending.Enqueue(needed);
                }
            }
        }

        return [.. result.Values];
    }

    /// <summary>La fonction, avec ces services et leurs fichiers.</summary>
    public ProtectedFunction Complete(ProtectedFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (function.Services.Count == 0)
        {
            return function;
        }

        var key = string.Join('|', function.Services);
        if (!_known.TryGetValue(key, out var needs))
        {
            var services = Of(function);
            _known.Add(key, needs = ([.. services.Select(s => s.Name)], [.. services.SelectMany(FilesOf).Distinct(StringComparer.OrdinalIgnoreCase)]));
        }

        var chain = needs.Services.Where(s => !function.Needs(RemovalList.Services, s)).ToList();
        var files = needs.Files.Where(f => !function.Needs(RemovalList.Paths, f)).ToList();
        return chain.Count + files.Count == 0 ? function : function.With(chain, files);
    }

    /// <summary>Fichiers d'un service, relatifs à la racine de l'image : son pilote, ou son programme et sa bibliothèque.</summary>
    public static IEnumerable<string> FilesOf(ImageServiceInfo service)
    {
        ArgumentNullException.ThrowIfNull(service);
        var files = service.IsDriver
            ? new[] { DriverFile(service) }.OfType<string>()
            : new[] { service.ServiceDll, service.ImagePath }.OfType<string>().SelectMany(DependencyFactsReader.FilesOf);
        return files.Select(Normalize).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Fichier d'un pilote : <c>system32\drivers\x.sys</c>, <c>\SystemRoot\…</c>, ou <c>System32\drivers\&lt;nom&gt;.sys</c> par défaut.</summary>
    internal static string? DriverFile(ImageServiceInfo service)
    {
        var path = service.ImagePath is { Length: > 0 } image ? IndirectStringResolver.ToImagePath(image) : $@"Windows\System32\drivers\{service.Name}.sys";
        return path?.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase) == true ? @"Windows\" + path : path;
    }

    /// <summary>Les ruches écrivent <c>system32</c> de toutes les façons : une seule dans les messages.</summary>
    private static string Normalize(string path)
    {
        const string System = @"Windows\System32\";
        return path.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase) ? System + path[9..]
            : path.StartsWith(System, StringComparison.OrdinalIgnoreCase) ? System + path[System.Length..]
            : path;
    }
}
