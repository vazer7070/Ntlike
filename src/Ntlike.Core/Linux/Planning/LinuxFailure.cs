using System.Globalization;
using System.Text.RegularExpressions;

namespace Ntlike.Core.Linux.Planning;

/// <summary>Garde de la sortie d'une étape ce qui explique son échec.</summary>
/// <remarks>C'est la dernière ligne ; mais un gestionnaire de paquets finit par un conseil ou un bilan, et ce qui l'a arrêté est plus haut.</remarks>
internal sealed partial class LinuxFailure
{
    private string? _last;
    private string? _cause;
    private bool _isFull;

    /// <param name="line">Ligne affichée par l'étape.</param>
    /// <param name="isShown">Faux pour une progression ou un avertissement, qui n'expliquent pas un échec.</param>
    public void Add(string line, bool isShown)
    {
        _isFull |= line.Contains("No space left on device", StringComparison.Ordinal);
        if (!isShown || string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        _last = line;
        if (Cause().IsMatch(line))
        {
            _cause = line.TrimStart(' ', '-');
        }
    }

    public string Explain(int code)
    {
        var line = _last is not null && Closing().IsMatch(_last) ? _cause ?? _last : _last;
        return $"{(_isFull ? "Disque plein. " : string.Empty)}{(line is null ? string.Empty : line + " ")}(code {code.ToString(CultureInfo.InvariantCulture)})";
    }

    [GeneratedRegex("--skip-broken|--skip-unavailable|--nobest|--allowerasing|^Choose from above solutions|^E: (Unable to correct problems|Sub-process |Error, pkgProblemResolver)|^error: failed to prepare transaction|^Errors occurred, no packages", RegexOptions.CultureInvariant)]
    private static partial Regex Closing();

    [GeneratedRegex("nothing provides |No match for argument|Unable to find a match|not installable|not going to be installed|Unable to locate package|no installation candidate|target not found|unable to satisfy dependency|^dpkg: error processing", RegexOptions.CultureInvariant)]
    private static partial Regex Cause();
}
