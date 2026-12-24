using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Ntlike.Core.Execution;

namespace Ntlike.Core.Linux.Hosts;

/// <summary>Programme lancé sur le système Linux, avec son entrée et sa sortie. Couper la liaison finit l'entrée du programme, qui s'arrête alors.</summary>
public interface ILinuxTransport : IAsyncDisposable
{
    Stream Input { get; }

    Stream Output { get; }

    /// <summary>Code de sortie une fois le programme terminé ; null si la liaison a été coupée.</summary>
    Task<int?> Exit { get; }

    /// <summary>Sortie d'erreur reçue jusqu'ici.</summary>
    string Errors { get; }

    /// <summary>Coupe la liaison sans attendre.</summary>
    void Kill();
}

/// <summary>Processus de cet ordinateur : <c>bash</c>, <c>sudo</c> ou <c>wsl.exe</c>.</summary>
internal sealed class ProcessTransport : ILinuxTransport
{
    /// <summary>Fin du texte d'erreur gardée : de quoi expliquer un échec.</summary>
    private const int MaxErrors = 16 * 1024;

    private readonly Process _process;
    private readonly MemoryStream _errors = new();

    private ProcessTransport(Process process)
    {
        _process = process;
        var errors = ReadErrorsAsync();
        Exit = WaitAsync(errors);
    }

    public Stream Input => _process.StandardInput.BaseStream;

    public Stream Output => _process.StandardOutput.BaseStream;

    public Task<int?> Exit { get; }

    public string Errors
    {
        get
        {
            lock (_errors)
            {
                return WslText.Decode(_errors.ToArray());
            }
        }
    }

    /// <exception cref="LinuxHostException">Programme absent ou impossible à démarrer.</exception>
    public static ProcessTransport Start(ProcessRequest request)
    {
        var info = new ProcessStartInfo(request.FileName, request.Arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Dossier local : wsl.exe traduit le dossier courant, et avertit quand il n'y arrive pas (partage réseau).
            WorkingDirectory = request.WorkingDirectory ?? (OperatingSystem.IsWindows() ? Environment.SystemDirectory : "/"),
        };
        info.Environment.Remove("WSLENV");
        foreach (var (name, value) in request.Environment ?? new Dictionary<string, string>())
        {
            info.Environment[name] = value;
        }

        try
        {
            return new ProcessTransport(Process.Start(info) ?? throw new LinuxHostException($"Impossible de démarrer « {request.FileName} »."));
        }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            throw new LinuxHostException($"Impossible de démarrer « {request.FileName} » : {ex.Message}", ex);
        }
    }

    /// <summary>Toute l'arborescence : le <c>wsl.exe</c> de System32 lance celui de « Program Files\WSL ».</summary>
    public void Kill()
    {
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // Déjà terminé, ou lancé par sudo : la fermeture de l'entrée l'arrête.
        }
    }

    public async ValueTask DisposeAsync()
    {
        Kill();
        try
        {
            await Exit.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Un programme lancé par sudo ne peut pas être tué d'ici.
        }

        _process.Dispose();
    }

    private async Task<int?> WaitAsync(Task errors)
    {
        await _process.WaitForExitAsync().ConfigureAwait(false);
        var code = _process.ExitCode;
        await Task.WhenAny(errors, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
        return code;
    }

    private async Task ReadErrorsAsync()
    {
        var buffer = new byte[4096];
        try
        {
            int read;
            while ((read = await _process.StandardError.BaseStream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                lock (_errors)
                {
                    if (_errors.Length < MaxErrors)
                    {
                        _errors.Write(buffer, 0, read);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // Liaison coupée.
        }
    }
}

/// <summary>Textes de <c>wsl.exe</c> : UTF-16 sans marque, ou UTF-8 quand <c>WSL_UTF8=1</c> est compris ; traduits, sauf les codes.</summary>
internal static partial class WslText
{
    /// <summary>Décode un texte court en UTF-8, ou en UTF-16 si un octet sur deux est nul.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        var zeros = bytes.Count((byte)0);
        return zeros > 0 && zeros * 4 >= bytes.Length
            ? Encoding.Unicode.GetString(bytes[..(bytes.Length & ~1)]).TrimStart('\uFEFF')
            : Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }

    /// <summary>Code stable d'un échec (<c>Wsl/Service/WSL_E_DISTRO_NOT_FOUND</c>, <c>0x80370102</c>), ou null.</summary>
    public static string? ErrorCode(string text)
    {
        var named = NamedCode().Matches(text);
        if (named.Count > 0)
        {
            return named[^1].Value;
        }

        var number = NumberCode().Match(text);
        return number.Success ? number.Value : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\bWsl(?:/[A-Za-z0-9_\-]+)+")]
    private static partial System.Text.RegularExpressions.Regex NamedCode();

    [System.Text.RegularExpressions.GeneratedRegex(@"\b0x[0-9A-Fa-f]{8}\b")]
    private static partial System.Text.RegularExpressions.Regex NumberCode();
}
