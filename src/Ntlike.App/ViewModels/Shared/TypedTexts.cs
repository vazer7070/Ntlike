using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Ntlike.App.ViewModels.Shared;

/// <summary>
/// Textes tels que tapés, un par propriété. WPF relit la propriété à chaque frappe : sans eux, l'espace ou le séparateur que le
/// preset ne garde pas disparaîtrait du champ aussitôt tapé. Un texte vaut tant que le preset garde la valeur qui en a été tirée.
/// </summary>
internal sealed class TypedTexts
{
    private readonly Dictionary<string, (string Text, string Stored)> _texts = new(StringComparer.Ordinal);

    /// <summary>Texte à montrer pour la valeur du preset.</summary>
    [return: NotNullIfNotNull(nameof(stored))]
    public string? Show(string? stored, [CallerMemberName] string property = "") =>
        _texts.TryGetValue(property, out var typed) && typed.Stored == (stored ?? string.Empty) ? typed.Text : stored;

    /// <summary>Retient le texte tapé ; renvoie <paramref name="stored"/>, la valeur à écrire dans le preset.</summary>
    [return: NotNullIfNotNull(nameof(stored))]
    public string? Keep(string? text, string? stored, [CallerMemberName] string property = "")
    {
        _texts[property] = (text ?? string.Empty, stored ?? string.Empty);
        return stored;
    }
}
