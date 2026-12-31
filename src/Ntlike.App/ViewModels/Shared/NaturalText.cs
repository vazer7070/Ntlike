using System.Globalization;
using Ntlike.Core.Utilities;

namespace Ntlike.App.ViewModels.Shared;

/// <summary>
/// Ordre d'une colonne de versions ou de noms numérotés (<c>SortMemberPath</c>) : les nombres se comparent comme des nombres (10.0.26100.900
/// avant 10.0.26100.1742, <c>oem2.inf</c> avant <c>oem10.inf</c>), le reste comme un texte français.
/// </summary>
public sealed class NaturalText : IComparable, IComparable<NaturalText>
{
    private readonly string _text;

    private NaturalText(string text) => _text = text;

    /// <summary>Clé de tri d'un texte ; null pour un texte absent, rangé avant les autres.</summary>
    public static NaturalText? Of(string? text) => string.IsNullOrEmpty(text) ? null : new NaturalText(text);

    public int CompareTo(NaturalText? other)
    {
        if (other is null)
        {
            return 1;
        }

        var left = _text.AsSpan();
        var right = other._text.AsSpan();
        while (left.Length > 0 && right.Length > 0)
        {
            var isNumber = char.IsAsciiDigit(left[0]);
            if (isNumber != char.IsAsciiDigit(right[0]))
            {
                return string.Compare(left.ToString(), right.ToString(), FrenchFormat.Culture, CompareOptions.IgnoreCase);
            }

            var a = Run(ref left, isNumber);
            var b = Run(ref right, isNumber);
            var order = isNumber ? CompareNumbers(a, b) : string.Compare(a.ToString(), b.ToString(), FrenchFormat.Culture, CompareOptions.IgnoreCase);
            if (order != 0)
            {
                return order;
            }
        }

        return left.Length.CompareTo(right.Length);
    }

    public int CompareTo(object? obj) => CompareTo(obj as NaturalText);

    public override string ToString() => _text;

    /// <summary>Suite de chiffres, ou de tout autre caractère, au début de <paramref name="text"/>.</summary>
    private static ReadOnlySpan<char> Run(ref ReadOnlySpan<char> text, bool isNumber)
    {
        var length = 1;
        while (length < text.Length && char.IsAsciiDigit(text[length]) == isNumber)
        {
            length++;
        }

        var run = text[..length];
        text = text[length..];
        return run;
    }

    /// <summary>Compare deux nombres de n'importe quelle longueur.</summary>
    private static int CompareNumbers(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        left = left.TrimStart('0');
        right = right.TrimStart('0');
        return left.Length != right.Length ? left.Length.CompareTo(right.Length) : left.CompareTo(right, StringComparison.Ordinal);
    }
}
