using System.Text;

namespace Ntlike.Cli;

/// <summary>Entrée standard du processus, remplaçable dans les tests.</summary>
public interface IStandardInput
{
    /// <summary>Vrai si l'entrée vient d'un fichier ou d'un tube ; faux si l'utilisateur la tape (elle s'afficherait).</summary>
    bool IsRedirected { get; }

    /// <summary>Lit toute l'entrée standard.</summary>
    string ReadToEnd(CancellationToken cancellationToken);
}

/// <summary>Entrée standard réelle.</summary>
internal sealed class StandardInput : IStandardInput
{
    public bool IsRedirected => Console.IsInputRedirected;

    public string ReadToEnd(CancellationToken cancellationToken)
    {
        // La lecture d'un tube ne peut pas être interrompue : elle est abandonnée, et le processus se termine sans elle.
        var bytes = Task.Run(ReadAll, CancellationToken.None).WaitAsync(cancellationToken).GetAwaiter().GetResult();
        return Decode(bytes, Console.InputEncoding);

        static byte[] ReadAll()
        {
            using var stream = Console.OpenStandardInput();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    /// <summary>
    /// Décode un texte transmis par un tube : BOM s'il y en a un, UTF-8 si les octets sont valides (PowerShell 7, shells
    /// Unix), sinon encodage de la console (<c>cmd.exe</c>, page de codes OEM).
    /// </summary>
    internal static string Decode(byte[] bytes, Encoding fallback)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(fallback);
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return fallback.GetString(bytes);
        }
    }

    /// <summary>Retire le saut de ligne final ajouté par <c>echo</c> (un seul).</summary>
    internal static string TrimFinalNewLine(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;
    }
}
