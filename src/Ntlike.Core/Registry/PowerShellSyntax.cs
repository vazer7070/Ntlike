using System.Globalization;
using System.Text;

namespace Ntlike.Core.Registry;

/// <summary>Aides de génération de code Windows PowerShell 5.1 (littéraux sûrs) pour les scripts du module Registre.</summary>
internal static class PowerShellSyntax
{
    /// <summary>Fin de ligne des scripts générés.</summary>
    public const string NewLine = "\r\n";

    /// <summary>
    /// Chaîne entre apostrophes. PowerShell traite aussi ‘ ’ ‚ ‛ comme des apostrophes : elles sont doublées comme « ' ».
    /// Le caractère nul, impossible dans un littéral, est rendu par concaténation de <c>[char]0</c>.
    /// </summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Contains('\0'))
        {
            return "(" + string.Join(" + [string][char]0 + ", value.Split('\0').Select(Quote)) + ")";
        }

        var sb = new StringBuilder(value.Length + 2);
        sb.Append('\'');
        foreach (var c in value)
        {
            if (c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B')
            {
                sb.Append(c);
            }

            sb.Append(c);
        }

        sb.Append('\'');
        return sb.ToString();
    }

    /// <summary>Tableau de chaînes <c>[string[]]@('a', 'b')</c>.</summary>
    public static string StringArray(IEnumerable<string> values) =>
        "[string[]]@(" + string.Join(", ", values.Select(Quote)) + ")";

    /// <summary>Tableau d'octets <c>[byte[]]@(0x01, 0xFF)</c>.</summary>
    public static string ByteArray(IEnumerable<byte> values) =>
        "[byte[]]@(" + string.Join(", ", values.Select(b => "0x" + b.ToString("X2", CultureInfo.InvariantCulture))) + ")";

    /// <summary>Entier signé 32 bits (représentation d'un DWORD pour <c>RegistryKey.SetValue</c>).</summary>
    public static string Int32(uint value) => "[int](" + unchecked((int)value).ToString(CultureInfo.InvariantCulture) + ")";

    /// <summary>Entier signé 64 bits (représentation d'un QWORD pour <c>RegistryKey.SetValue</c>).</summary>
    public static string Int64(ulong value) => "[long](" + unchecked((long)value).ToString(CultureInfo.InvariantCulture) + ")";

    /// <summary>Commentaire d'une ligne (retours à la ligne neutralisés).</summary>
    public static string Comment(string text) => "# " + text.ReplaceLineEndings(" ").Trim();

    /// <summary>Normalise les fins de ligne en CRLF.</summary>
    public static string Normalize(string script) => script.ReplaceLineEndings(NewLine);
}
