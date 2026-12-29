using System.Buffers.Binary;
using System.Text;
using Ntlike.Core.Execution;

namespace Ntlike.Core.Utilities;

/// <summary>Développement d'un <c>.cab</c> ou d'un <c>.msu</c> par <c>expand.exe</c> (<c>cabextract</c> hors de Windows).</summary>
internal static class CabinetTool
{
    /// <summary>
    /// Développe tous les fichiers dans un dossier, créé s'il manque. <c>expand.exe</c> donne au fichier le nom du cabinet lorsque celui-ci n'en
    /// contient qu'un : il reprend alors le sien. Il recopie, avec le code 0, un fichier qui n'est pas un cabinet : ici, c'est un échec.
    /// </summary>
    /// <param name="cabinet">Cabinet, au besoin déjà dans <paramref name="output"/>.</param>
    /// <param name="output">Dossier des fichiers.</param>
    /// <param name="expandPath">Chemin de <c>expand.exe</c>.</param>
    /// <param name="runner">Lance le programme.</param>
    /// <param name="timeout">Durée au plus.</param>
    /// <param name="cancellationToken">Annulation.</param>
    /// <exception cref="IOException">Lecture ou écriture impossible.</exception>
    /// <exception cref="UnauthorizedAccessException">Accès refusé.</exception>
    public static async Task<ProcessResult> ExpandAsync(
        string cabinet, string output, string expandPath, IProcessRunner runner, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(output);
        if (File.Exists(cabinet) && !IsCabinet(cabinet))
        {
            return new ProcessResult(1, string.Empty, $"{Path.GetFileName(cabinet)} n'est pas un cabinet.", TimeSpan.Zero);
        }

        var only = OnlyFile(cabinet);
        var target = only is null ? null : Path.GetFullPath(Path.Combine(output, only.Replace('\\', Path.DirectorySeparatorChar)));
        if (target?.StartsWith(Path.GetFullPath(output) + Path.DirectorySeparatorChar, StringComparison.Ordinal) != true)
        {
            return await RunAsync(output).ConfigureAwait(false);
        }

        var alone = Path.Combine(output, "ntlike-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(alone);
            var result = await RunAsync(alone).ConfigureAwait(false);
            if (result.ExitCode == 0 && Directory.EnumerateFiles(alone, "*", SearchOption.AllDirectories).FirstOrDefault() is { } file)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target!)!);
                FileTree.Replace(file, target!);
            }

            return result;
        }
        finally
        {
            FileTree.Delete(alone);
        }

        Task<ProcessResult> RunAsync(string folder)
        {
            var request = OperatingSystem.IsWindows()
                ? new ProcessRequest(expandPath, $"{CommandLine.QuoteAlways(cabinet)} -F:* {CommandLine.QuoteAlways(folder)}")
                : new ProcessRequest("cabextract", $"-q -d {CommandLine.QuoteAlways(folder)} {CommandLine.QuoteAlways(cabinet)}");
            return runner.RunAsync(timeout is { } limit ? request with { Timeout = limit } : request, null, cancellationToken);
        }
    }

    /// <summary>Vrai si le fichier commence comme un cabinet ; un <c>.msu</c> récent est une image WIM.</summary>
    internal static bool IsCabinet(string path)
    {
        Span<byte> start = stackalloc byte[4];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.SequenceEqual("MSCF"u8);
    }

    /// <summary>Nom du fichier d'un cabinet qui n'en contient qu'un ; null sinon, ou si ce n'est pas un cabinet.</summary>
    internal static string? OnlyFile(string cabinet)
    {
        const int FilesOffset = 16;
        const int FileCount = 28;
        const int NameOffset = 16;
        const int AttributesOffset = 14;
        const int NameIsUtf8 = 0x80;
        if (!File.Exists(cabinet))
        {
            return null;
        }

        using var stream = new FileStream(cabinet, FileMode.Open, FileAccess.Read, FileShare.Read);
        Span<byte> header = stackalloc byte[36];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length || !header.StartsWith("MSCF"u8)
            || BinaryPrimitives.ReadUInt16LittleEndian(header[FileCount..]) != 1)
        {
            return null;
        }

        stream.Position = BinaryPrimitives.ReadUInt32LittleEndian(header[FilesOffset..]);
        Span<byte> entry = stackalloc byte[NameOffset + 257];
        var read = stream.ReadAtLeast(entry, entry.Length, throwOnEndOfStream: false);
        var length = read <= NameOffset ? 0 : entry[NameOffset..read].IndexOf((byte)0);
        if (length <= 0)
        {
            return null;
        }

        var isUtf8 = (BinaryPrimitives.ReadUInt16LittleEndian(entry[AttributesOffset..]) & NameIsUtf8) != 0;
        return (isUtf8 ? Encoding.UTF8 : Encoding.Latin1).GetString(entry.Slice(NameOffset, length));
    }
}
