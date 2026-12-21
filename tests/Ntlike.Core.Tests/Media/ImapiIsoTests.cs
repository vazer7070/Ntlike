using System.Text;
using Ntlike.Core.Media;
using Ntlike.Core.Planning;
using Ntlike.Core.Presets;

namespace Ntlike.Core.Tests.Media;

/// <summary>
/// Création réelle d'un ISO avec IMAPI2 par Windows PowerShell 5.1 (sans oscdimg). Test volontaire : Windows uniquement,
/// et seulement si la variable d'environnement <c>NTLIKE_RUN_IMAPI_TESTS</c> vaut <c>1</c>.
/// </summary>
public sealed class ImapiFactAttribute : FactAttribute
{
    public const string VariableName = "NTLIKE_RUN_IMAPI_TESTS";

    public ImapiFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "IMAPI2 : Windows uniquement.";
        }
        else if (Environment.GetEnvironmentVariable(VariableName) != "1")
        {
            Skip = $"Création réelle d'un ISO avec IMAPI2 : définir {VariableName}=1 pour l'exécuter.";
        }
    }
}

public sealed class ImapiIsoTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ntlike-imapi-");

    public void Dispose() => _root.Delete(recursive: true);

    [ImapiFact]
    public void CreateIso_WithoutOscdimg_WritesAnIsoWithImapi2()
    {
        var media = Path.Combine(_root.FullName, "media");
        Write(media, @"sources\install.wim", 64 * 1024);
        Write(media, @"boot\etfsboot.com", 2048);
        Write(media, @"efi\microsoft\boot\efisys.bin", 64 * 1024);
        Write(media, @"dossier é\fichier long.txt", 10);
        var iso = Path.Combine(_root.FullName, "out", "Poste Bureau.iso");

        var preset = new Preset { Name = "Poste Bureau" };
        preset.Output.CreateIso = true;
        preset.Output.IsoLabel = "NTLIKE-TEST_X64";
        var context = new PlanContext(
            preset,
            new BuildRequest
            {
                SourcePath = media,
                SourceKind = SourceKind.MediaFolder,
                CopySourceToWorkspace = false,
                WorkspaceRoot = Path.Combine(_root.FullName, "ws"),
                IsoOutputPath = iso,
            },
            new WorkspaceLayout(Path.Combine(_root.FullName, "ws")),
            Security.SecretResolver.Basic,
            FakeTools.WithoutAdk);
        var step = MediaPlanner.CreateIso(context).Single(s => s.Id.Contains(":iso.create:", StringComparison.Ordinal));
        var script = step.Actions.OfType<PowerShellAction>().Single().Script;
        var powershell = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

        var result = PwshRunner.Run(script, executable: powershell);

        Assert.True(result.Succeeded, result.Output);
        Assert.Contains("IMAPI2", result.Output, StringComparison.Ordinal);
        var bytes = File.ReadAllBytes(iso);
        Assert.True(bytes.Length > 64 * 1024, $"ISO trop petit : {bytes.Length} octets.");
        var descriptors = Encoding.ASCII.GetString(bytes, 16 * 2048, 16 * 2048);
        Assert.True(
            new[] { "CD001", "BEA01", "NSR02", "NSR03" }.Any(id => descriptors.Contains(id, StringComparison.Ordinal)),
            "Aucun descripteur de volume ISO 9660/UDF trouvé.");
    }

    private static void Write(string root, string relativePath, int size)
    {
        var path = Path.Combine(root, relativePath.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Enumerable.Range(0, size).Select(i => (byte)(i % 251)).ToArray());
    }
}
