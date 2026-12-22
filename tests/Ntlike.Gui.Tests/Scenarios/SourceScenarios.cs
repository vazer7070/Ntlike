using Ntlike.App.Services;
using Ntlike.App.Tests.Infrastructure;
using Ntlike.Core.Execution;
using Ntlike.Core.Imaging;
using Ntlike.Gui.Tests.Infrastructure;

namespace Ntlike.Gui.Tests.Scenarios;

/// <summary>États des pages « Source » et « Espace de travail » que les scénarios communs ne montrent pas.</summary>
internal sealed class SourceScenarios : IGuiScenarioSource
{
    private const string Esd = @"E:\sources\install.esd";
    private const string BackupImage = @"D:\Images\Contoso-Poste-Référence-2026.wim";

    public IEnumerable<GuiScenario> Scenarios { get; } =
    [
        // ISO en ESD, onze éditions (deux cochées), build et architecture à signaler, rien de monté.
        new("source-esd", static (host, _) =>
        {
            var session = host.Session;
            session.MediaRoot = @"E:\";
            session.InstallImagePath = Esd;
            session.SourcePath = @"D:\ISO\fr-fr_windows_11_business_editions_version_25h2_updated_dec_2026_x64_dvd_2f3a9c1e.iso";
            foreach (var edition in ManyEditions())
            {
                session.Editions.Add(edition);
            }

            session.SelectedIndexes.Add(3);
            session.SelectedIndexes.Add(5);
            session.SelectedEdition = session.Editions[4];
        }),

        // Édition montée en lecture-écriture, une autre sélectionnée ; montages laissés de côté ; dossier de travail peu commode.
        new("source-restes", static (host, dism) =>
        {
            SampleImage.Mount(host, dism);
            var session = host.Session;
            session.Mounted = session.Mounted! with { ReadOnly = false };
            session.SelectedEdition = session.Editions[1];
            session.Settings.WorkspaceRoot = @"C:\NTLike";
            session.Settings.RecentSources.AddRange([SampleImage.MediaRoot, BackupImage]);
            dism.Mounted.AddRange(
            [
                Mounted(@"C:\NTLike\Mount\Browse2", SampleImage.InstallImage, 1, readWrite: false, "Needs Remount"),
                Mounted(@"C:\NTLike\Mount\Install", @"C:\NTLike\Media\sources\install.wim", 6, readWrite: true, "Invalid"),
                Mounted(@"D:\MDT\Montage", BackupImage, 1, readWrite: true, "Ok"),
            ]);
            ((FakeFileSystem)host.Get<IFileSystem>()).AddFile(@"C:\NTLike\Mount\Boot\Windows\System32\config\SYSTEM");
        }),
    ];

    private static IEnumerable<WimImageInfo> ManyEditions()
    {
        string[] names =
        [
            "Windows 11 Éducation", "Windows 11 Éducation N", "Windows 11 Entreprise", "Windows 11 Entreprise N", "Windows 11 Professionnel",
            "Windows 11 Professionnel N", "Windows 11 Professionnel Éducation", "Windows 11 Professionnel Éducation N",
            "Windows 11 Professionnel pour les Stations de travail", "Windows 11 Professionnel N pour les Stations de travail",
        ];
        string[] ids =
        [
            "Education", "EducationN", "Enterprise", "EnterpriseN", "Professional", "ProfessionalN", "ProfessionalEducation",
            "ProfessionalEducationN", "ProfessionalWorkstation", "ProfessionalWorkstationN",
        ];
        for (var i = 0; i < names.Length; i++)
        {
            yield return new WimImageInfo
            {
                Index = i + 1,
                Name = names[i],
                Description = names[i],
                SizeBytes = 17_400_000_000 + (i * 91_000_000L),
                Architecture = i == 9 ? ImageArchitecture.Unknown : ImageArchitecture.Amd64,
                Version = "10.0.26200",
                Build = i == 8 ? 26100 : 26200,
                ServicePackBuild = 7462,
                EditionId = ids[i],
                InstallationType = "Client",
                Languages = i == 0 ? ["fr-FR", "en-US", "de-DE"] : ["fr-FR"],
                DefaultLanguage = "fr-FR",
                HasDetails = true,
            };
        }

        // Détails encore non lus : le résumé de DISM ne donne que le nom et la taille.
        yield return new WimImageInfo { Index = 11, Name = "Windows 11 IoT Entreprise", SizeBytes = 18_230_000_000 };
    }

    private static MountedImageInfo Mounted(string directory, string image, int index, bool readWrite, string status) =>
        new() { MountDir = directory, ImageFile = image, Index = index, ReadWrite = readWrite, Status = status };
}
