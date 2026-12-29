using System.ComponentModel;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ntlike.Core.Execution;
using Ntlike.Core.Planning;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Downloads.Drivers;

/// <summary>Contrôle de la signature Authenticode d'un programme, par Windows.</summary>
internal static class ProgramSignature
{
    /// <summary>Refuse un programme dont la signature n'est pas valide ou n'est pas celle du constructeur.</summary>
    /// <exception cref="DownloadException">Signature refusée ou non lue.</exception>
    public static Task CheckAsync(string program, DriverPackSource source, IProcessRunner runner, IToolLocator tools, CancellationToken cancellationToken) =>
        CheckAsync(program, source.Name, source.Publishers, runner, tools, cancellationToken);

    /// <summary>Refuse un programme dont la signature n'est pas valide ou n'est pas celle de l'éditeur attendu.</summary>
    /// <exception cref="DownloadException">Signature refusée ou non lue.</exception>
    public static async Task CheckAsync(string program, string name, IReadOnlyList<string> publishers, IProcessRunner runner, IToolLocator tools, CancellationToken cancellationToken)
    {
        var script = $"$s = Get-AuthenticodeSignature -LiteralPath {PowerShellCode.Literal(program)}; 'status:' + [string]$s.Status; "
            + "if ($s.SignerCertificate) { 'certificate:' + [Convert]::ToBase64String($s.SignerCertificate.RawData) }";
        ProcessResult result;
        try
        {
            result = await runner.RunAsync(
                new ProcessRequest(tools.PowerShellPath, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command " + CommandLine.QuoteAlways(script)) { Timeout = TimeSpan.FromMinutes(5) },
                null,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            throw Refuse("Signature du programme non vérifiée : il n'est pas lancé.", ex);
        }

        var lines = result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? Value(string name) => lines.FirstOrDefault(l => l.StartsWith(name, StringComparison.Ordinal))?[name.Length..];
        if (result.ExitCode != 0 || Value("status:") is not { Length: > 0 } status)
        {
            throw Refuse("Signature du programme non vérifiée : il n'est pas lancé.", new InvalidDataException(result.StandardError.Trim()));
        }

        if (status != "Valid")
        {
            throw Refuse($"Signature du programme refusée ({status}) : il n'est pas lancé.");
        }

        var signer = SignerOf(Value("certificate:"));
        if (signer is null || !Wildcard.IsMatchAny(signer, publishers))
        {
            throw Refuse($"Programme signé par « {signer ?? "inconnu"} » et non par {name} : il n'est pas lancé.");
        }
    }

    /// <summary>Organisation du certificat, sinon son nom ; null s'il est illisible.</summary>
    internal static string? SignerOf(string? certificate)
    {
        try
        {
            if (string.IsNullOrEmpty(certificate))
            {
                return null;
            }

            using var loaded = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(certificate));
            var names = loaded.SubjectName.EnumerateRelativeDistinguishedNames()
                .Where(n => !n.HasMultipleElements)
                .ToLookup(n => n.GetSingleElementType().Value, n => n.GetSingleElementValue());
            return names["2.5.4.10"].FirstOrDefault() ?? names["2.5.4.3"].FirstOrDefault();
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }

    private static DownloadException Refuse(string message, Exception? inner = null) => new(DownloadErrorKind.Preparation, message, inner);
}
