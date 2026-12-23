using Ntlike.Core.Linux.Packages;

namespace Ntlike.App.Services.Linux;

/// <summary>Ce que devient un dépôt de l'image.</summary>
public enum LinuxRepositoryState
{
    Enabled,
    Disabled,
    Removed,
}

/// <summary>Traduit un choix fait dépôt par dépôt en lignes de <c>linux.repositories</c>, en tenant compte des motifs déjà écrits.</summary>
public static class LinuxRepositoryEdits
{
    /// <summary>État dans l'image construite, dans l'ordre où la construction applique les listes.</summary>
    public static LinuxRepositoryState State(LinuxRepositoryOptions options, LinuxInstalledRepository repository)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(repository);
        return options.Remove.Exists(repository.IsMatch) ? LinuxRepositoryState.Removed
            : options.Enable.Exists(repository.IsMatch) || options.Suites.Contains(repository.Id) ? LinuxRepositoryState.Enabled
            : options.Disable.Exists(repository.IsMatch) ? LinuxRepositoryState.Disabled
            : Original(repository);
    }

    /// <summary>État dans l'image ouverte.</summary>
    public static LinuxRepositoryState Original(LinuxInstalledRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return repository.IsEnabled ? LinuxRepositoryState.Enabled : LinuxRepositoryState.Disabled;
    }

    /// <param name="all">Dépôts de l'image : un motif qui en désigne plusieurs est remplacé par le nom des autres.</param>
    public static void Set(LinuxRepositoryOptions options, IReadOnlyList<LinuxInstalledRepository> all, LinuxInstalledRepository repository, LinuxRepositoryState state)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(repository);
        foreach (var list in new[] { options.Remove, options.Disable, options.Enable })
        {
            var lines = list.Where(repository.IsMatch).ToList();
            list.RemoveAll(lines.Contains);
            var others = all.Where(r => r.Pattern != repository.Pattern && lines.Exists(r.IsMatch) && !list.Exists(r.IsMatch));
            list.AddRange(others.Select(r => r.Pattern).Distinct(StringComparer.Ordinal).Where(p => !repository.IsMatch(p)).ToList());
        }

        options.Suites.RemoveAll(s => s == repository.Id);
        if (state != Original(repository))
        {
            (state switch
            {
                LinuxRepositoryState.Removed => options.Remove,
                LinuxRepositoryState.Disabled => options.Disable,
                _ => options.Enable,
            }).Add(repository.Pattern);
        }
    }
}
