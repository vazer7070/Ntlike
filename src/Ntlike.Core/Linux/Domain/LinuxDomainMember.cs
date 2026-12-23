namespace Ntlike.Core.Linux.Domain;

/// <summary>Utilisateur ou groupe du domaine, d'une liste de <c>linux.domain</c>.</summary>
/// <param name="IsGroup">Groupe (« @ » devant le nom).</param>
/// <param name="Name">Nom, sans domaine.</param>
/// <param name="Domain">Autre domaine de la forêt, ou null pour celui qui est joint.</param>
public sealed record LinuxDomainMember(bool IsGroup, string Name, string? Domain)
{
    /// <summary>Caractères qu'un nom de l'annuaire (<c>sAMAccountName</c>) ne peut pas contenir.</summary>
    private static readonly char[] Forbidden = ['"', '/', '\\', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>', '@'];

    /// <summary>Lit <c>dupont</c>, <c>@groupe</c>, <c>DOMAINE\groupe</c> ou <c>dupont@domaine</c> ; null si le nom est impossible.</summary>
    /// <param name="text">Texte de la liste.</param>
    /// <param name="domain">Domaine joint.</param>
    /// <param name="netbios">Son nom court, s'il est connu.</param>
    public static LinuxDomainMember? Parse(string? text, string? domain, string? netbios = null)
    {
        var name = (text ?? string.Empty).Trim();
        var isGroup = name is ['@' or '%', ..];
        name = isGroup ? name[1..].TrimStart() : name;
        string? other = null;
        if (name.IndexOf('\\', StringComparison.Ordinal) is var slash and >= 0)
        {
            (other, name) = (name[..slash].Trim(), name[(slash + 1)..].Trim());
        }
        else if (name.LastIndexOf('@') is var at and >= 0)
        {
            (other, name) = (name[(at + 1)..].Trim(), name[..at].Trim());
        }

        if (name.Length == 0 || other?.Length == 0 || name.IndexOfAny(Forbidden) >= 0 || name.Any(char.IsControl) || other?.Any(c => char.IsWhiteSpace(c) || Forbidden.Contains(c)) == true)
        {
            return null;
        }

        var joined = (domain ?? string.Empty).Trim().TrimEnd('.');
        var isJoined = other is null || Same(other, joined) || Same(other, joined.Split('.')[0]) || Same(other, netbios?.Trim());
        return new LinuxDomainMember(isGroup, name, isJoined ? null : other);

        static bool Same(string left, string? right) => right?.Length > 0 && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Forme écrite dans le preset.</summary>
    public override string ToString() => (IsGroup ? "@" : string.Empty) + Name + (Domain is null ? string.Empty : "@" + Domain);
}
