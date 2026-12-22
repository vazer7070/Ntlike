using System.Text.RegularExpressions;
using Ntlike.Core.Registry;

namespace Ntlike.App.Services.Registry;

/// <summary>Rapproche des clés écrites de plusieurs façons (<c>HKCR</c> et <c>HKLM\SOFTWARE\Classes</c>, <c>ControlSet001</c>…).</summary>
public static partial class RegistryTarget
{
    /// <summary>Emplacement visé dans l'image, ou la clé elle-même si elle n'est pas prise en charge.</summary>
    public static string Of(string? key)
    {
        var portable = Portable((key ?? string.Empty).Trim().TrimEnd('\\'));
        var translation = OfflineRegistryTranslator.TranslateKey(portable);
        return translation.OfflineKey ?? translation.NormalizedKey ?? portable;
    }

    /// <summary>
    /// Clé à écrire dans une opération : un jeu de contrôle précis y est refusé, <c>CurrentControlSet</c> désigne le jeu actif de l'image.
    /// </summary>
    public static string Portable(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return ExplicitControlSet().Replace(key, @"$1\CurrentControlSet");
    }

    /// <summary><paramref name="key"/> est <paramref name="parent"/> ou se trouve dessous.</summary>
    public static bool IsSameOrChild(string key, string parent)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(parent);
        return key.StartsWith(parent, StringComparison.OrdinalIgnoreCase) && (key.Length == parent.Length || key[parent.Length] == '\\');
    }

    /// <summary>L'opération porte sur une valeur.</summary>
    public static bool IsValue(RegistryOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return operation.Kind is RegistryOperationKind.SetValue or RegistryOperationKind.DeleteValue;
    }

    /// <summary>Les deux opérations portent sur la même valeur, ou sur la même clé.</summary>
    public static bool IsSame(RegistryOperation a, RegistryOperation b) =>
        IsValue(a) == IsValue(b)
        && (!IsValue(a) || string.Equals(a.Name ?? string.Empty, b.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        && Of(a.Key).Equals(Of(b.Key), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(HKLM\\SYSTEM)\\ControlSet[0-9]{3}(?=\\|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitControlSet();
}
