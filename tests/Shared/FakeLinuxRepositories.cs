using System.Globalization;
using System.IO.Compression;
using System.Text;
using Ntlike.Core.Linux.Hosts;

namespace Ntlike.Tests.Shared;

/// <summary>Système Linux dont toute image propose les mêmes paquets.</summary>
public sealed class FakeLinuxRepositories : ILinuxHost, ILinuxSession
{
    public static readonly string Date = "2026-12-24T03:44:36Z";

    /// <summary>« nom, version, section, octets, résumé », séparés par des tabulations.</summary>
    public List<string> Packages { get; } =
    [
        "htop\t3.4.1-5\tuniverse/utils\t434176\tinteractive processes viewer",
        "iotop\t0.6-42\tuniverse/admin\t95232\tsimple top-like I/O monitor",
        "libreoffice-writer\t4:26.2.0\tuniverse/editors\t30408704\toffice productivity suite -- word processor",
        "libreoffice-writer2latex\t1.0.2-13\tuniverse/text\t1740800\tWriter/Calc to LaTeX converter extension for LibreOffice",
        "nginx\t1.28.2-2\tweb\t1130496\tsmall, powerful, scalable web/proxy server",
        "vim\t2:9.1.2141-1\teditors\t4046848\tVi IMproved - enhanced vi editor",
        "vlc\t3.0.23-3\tuniverse/video\t233472\tmultimedia player and streamer",
    ];

    /// <summary>Attente de la lecture suivante.</summary>
    public Task? Gate { get; set; }

    /// <summary>Lignes que rend la lecture en échec, ou null si elle réussit.</summary>
    public string? Failure { get; set; }

    public string? Warning { get; set; }

    public int Sessions { get; private set; }

    public string Name => "Essai";

    public string? Problem => null;

    public string ScriptCommand(string path) => path;

    public Task<ILinuxSession> OpenAsync(CancellationToken cancellationToken = default)
    {
        Sessions++;
        return Task.FromResult<ILinuxSession>(this);
    }

    public async Task<int> RunAsync(LinuxScript script, Action<string> output, CancellationToken cancellationToken = default)
    {
        output("Get:1 http://archive.ubuntu.com/ubuntu noble InRelease");
        if (Gate is { } gate)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (Failure is { } failure)
        {
            output(failure);
            return 100;
        }

        if (script.HostPaths.TryGetValue("OUTPUT", out var file))
        {
            if (Warning is { } warning)
            {
                output("##ntlike warning " + warning);
            }

            using var zip = new GZipStream(File.Create(file), CompressionLevel.Fastest);
            zip.Write(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"#ntlike 1 {Date}\n{string.Join('\n', Packages)}\n")));
        }

        return 0;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
