using Ntlike.Core.Execution;
using Ntlike.Core.Utilities;

namespace Ntlike.Core.Linux.Hosts.Wsl;

/// <summary>Résultat d'une commande de <c>wsl.exe</c>. Le texte est traduit : seuls le code de sortie et le code d'erreur se comparent.</summary>
public sealed record WslResult(int ExitCode, string Text)
{
    public string? ErrorCode { get; } = WslText.ErrorCode(Text);

    /// <summary>Échec en une ligne : code d'erreur, sinon dernière ligne du texte.</summary>
    public string Describe() => ErrorCode
        ?? (Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } lines ? lines[^1] : $"code {ExitCode}");
}

/// <summary>Commandes de gestion de <c>wsl.exe</c>, avec leur propre lecture : UTF-16, ou UTF-8 pour les versions qui connaissent <c>WSL_UTF8</c>.</summary>
/// <param name="program">Chemin de <c>wsl.exe</c> ; les tests en donnent un autre.</param>
public sealed class WslCommand(string program)
{
    /// <summary>Variables données à <c>wsl.exe</c> seulement : les définir pour Windows gênerait d'autres programmes.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Variables = new Dictionary<string, string> { ["WSL_UTF8"] = "1" };

    public string Program { get; } = program;

    /// <exception cref="LinuxHostException">Programme impossible à démarrer.</exception>
    /// <exception cref="TimeoutException">Sans réponse.</exception>
    public async Task<WslResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        await using var process = ProcessTransport.Start(new ProcessRequest(Program, CommandLine.Join(arguments)) { Environment = Variables });
        process.Input.Close();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        using var output = new MemoryStream();
        try
        {
            await process.Output.CopyToAsync(output, limit.Token).ConfigureAwait(false);
            var code = await process.Exit.WaitAsync(limit.Token).ConfigureAwait(false);
            return new WslResult(code ?? -1, (WslText.Decode(output.ToArray()).Trim() + "\n" + process.Errors.Trim()).Trim());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"wsl.exe ne répond pas ({arguments[0]}).");
        }
    }
}
