using Ntlike.App.Services.Source;
using Ntlike.Core.Validation;

namespace Ntlike.App.Tests.ViewModels.Source;

public sealed class WorkspaceCheckerTests
{
    private static WorkspaceCheck Check(string? path, Action<FakeDriveProbe>? drives = null)
    {
        var probe = new FakeDriveProbe().Add('C');
        drives?.Invoke(probe);
        return new WorkspaceChecker(probe).Check(path);
    }

    [Theory]
    [InlineData(@"C:\NTLike", @"C:\NTLike")]
    [InlineData(" \"C:\\NTLike\\\" ", @"C:\NTLike")]
    [InlineData("c:/images/ntlike", @"c:\images\ntlike")]
    public void AcceptsALocalNtfsFolder(string input, string expected)
    {
        var check = Check(input);

        Assert.True(check.IsUsable);
        Assert.Empty(check.Notices);
        Assert.Equal(expected, check.Path);
        Assert.Equal(@"C:\", check.Drive?.Name);
    }

    [Theory]
    [InlineData(null, "Indiquez un dossier")]
    [InlineData("   ", "Indiquez un dossier")]
    [InlineData(@"\\serveur\partage\NTLike", "Dossier réseau")]
    [InlineData("NTLike", "Chemin incomplet")]
    [InlineData(@"C:NTLike", "Chemin incomplet")]
    [InlineData(@"\NTLike", "Chemin incomplet")]
    [InlineData(@"C:\NTLike?", "Caractère interdit")]
    [InlineData(@"C:\NT""Like", "Caractère interdit")]
    [InlineData(@"C:\%VARIABLE_INCONNUE_DE_NTLIKE%\NTLike", "Caractère interdit")]
    public void RefusesAnUnusableFolder(string? input, string reason)
    {
        var check = Check(input);

        Assert.False(check.IsUsable);
        Assert.Contains(check.Notices, n => n.Severity == IssueSeverity.Error && n.Text.Contains(reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(@"C:\", "Racine du lecteur")]
    [InlineData(@"C:\Windows\Temp", "Dossier de Windows")]
    [InlineData(@"C:\Program Files\NTLike", "Dossier de Windows")]
    [InlineData(@"C:\Users", "Dossier de Windows")]
    public void AnUnwiseFolderIsAcceptedWithAWarning(string input, string reason)
    {
        var check = Check(input);

        Assert.True(check.IsUsable);
        Assert.Contains(check.Notices, n => n.Severity == IssueSeverity.Warning && n.Text.Contains(reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(DriveType.Network, null, "lecteur réseau")]
    [InlineData(DriveType.CDRom, "UDF", "lecture seule")]
    [InlineData(DriveType.Fixed, "FAT32", "FAT32")]
    [InlineData(DriveType.Removable, "exFAT", "exFAT")]
    public void RefusesAnUnusableVolume(DriveType type, string? format, string reason)
    {
        var check = Check(@"X:\NTLike", d => d.Add('X', type, format));

        Assert.False(check.IsUsable);
        Assert.Contains(check.Notices, n => n.Severity == IssueSeverity.Error && n.Text.Contains(reason, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(DriveType.Removable, "NTFS", 200L, "amovible")]
    [InlineData(DriveType.Fixed, "ReFS", 200L, "ReFS")]
    [InlineData(DriveType.Fixed, "NTFS", 8L, "insuffisant : 8 Go")]
    [InlineData(DriveType.Fixed, "NTFS", 25L, "limité : 25 Go")]
    [InlineData(DriveType.Fixed, null, null, "pas prêt")]
    public void WarnsAboutAnInconvenientVolume(DriveType type, string? format, long? freeGigabytes, string reason)
    {
        var check = Check(@"X:\NTLike", d => d.Add('X', type, format, freeGigabytes));

        Assert.True(check.IsUsable);
        var notice = Assert.Single(check.Notices);
        Assert.Equal(IssueSeverity.Warning, notice.Severity);
        Assert.Contains(reason, notice.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void WarnsAboutOneDriveAndLongPaths()
    {
        var check = Check(@"C:\Users\administrateur\OneDrive - Contoso\Documents\Images Windows");

        Assert.True(check.IsUsable);
        Assert.Contains(check.Notices, n => n.Text.Contains("OneDrive", StringComparison.Ordinal));
        Assert.Contains(check.Notices, n => n.Text.Contains("260 caractères", StringComparison.Ordinal));
    }

    [Fact]
    public void AnUnknownVolumeIsNotAProblem()
    {
        // Lecteur absent ou machine de test sans volume Windows : rien à signaler.
        var check = Check(@"Z:\NTLike");

        Assert.True(check.IsUsable);
        Assert.Null(check.Drive);
        Assert.Empty(check.Notices);
    }

    [Fact]
    public void TheMostSeriousNoticesComeFirst()
    {
        var check = Check(@"X:\", d => d.Add('X', DriveType.Removable, "FAT32", 5));

        Assert.Equal(check.Notices.OrderByDescending(n => n.Severity), check.Notices);
        Assert.Equal(IssueSeverity.Error, check.Notices[0].Severity);
        Assert.True(check.Notices.Count >= 3);
    }

    [Fact]
    public void TheSystemProbeNeverThrows()
    {
        var probe = new SystemDriveProbe();

        Assert.All(new[] { string.Empty, "x", @"\\serveur\partage", @"é:\dossier", @"C:\NTLike", @"Q:\absent" }, path =>
        {
            var details = probe.Find(path);
            Assert.True(details is null || OperatingSystem.IsWindows());
        });
    }

    [Theory]
    [InlineData(-1L, "0 o")]
    [InlineData(812L, "812 o")]
    [InlineData(3_500L, "3 Ko")]
    [InlineData(5_242_880L, "5 Mo")]
    [InlineData(16_938_210_231L, "15,8 Go")]
    [InlineData(2_199_023_255_552L, "2 To")]
    public void SizesAreReadable(long bytes, string expected) => Assert.Equal(expected, SizeText.Format(bytes));
}
