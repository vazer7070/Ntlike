using Ntlike.Core.Utilities;

namespace Ntlike.Core.PostSetup.Embedding;

/// <summary>Options <c>winget install</c> qui s'appliquent aussi à un installateur lancé sans winget.</summary>
/// <param name="Override">Remplace tous les arguments de l'installateur (<c>--override</c>).</param>
/// <param name="Custom">S'ajoute aux arguments de l'installateur (<c>--custom</c>).</param>
/// <param name="Ignored">Options restantes, sans effet.</param>
internal sealed record WingetArguments(string? Override, string? Custom, string? Ignored)
{
    public static WingetArguments Parse(string? arguments)
    {
        string? replaced = null;
        string? custom = null;
        var ignored = new List<string>();
        var tokens = CommandLine.Split(arguments ?? string.Empty);
        for (var i = 0; i < tokens.Count; i++)
        {
            var name = tokens[i];
            string? value = null;
            if (name.StartsWith("--", StringComparison.Ordinal) && name.IndexOf('=', StringComparison.Ordinal) is > 0 and var equal)
            {
                value = name[(equal + 1)..];
                name = name[..equal];
            }

            if (name.Equals("--override", StringComparison.OrdinalIgnoreCase) || name.Equals("--custom", StringComparison.OrdinalIgnoreCase))
            {
                value ??= i + 1 < tokens.Count ? tokens[++i] : string.Empty;
                if (name.Equals("--override", StringComparison.OrdinalIgnoreCase))
                {
                    replaced = value;
                }
                else
                {
                    custom = value;
                }
            }
            else
            {
                ignored.Add(tokens[i]);
            }
        }

        return new WingetArguments(replaced, custom, ignored.Count == 0 ? null : CommandLine.Join(ignored));
    }
}
