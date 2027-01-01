using System.Globalization;
using System.Security.Cryptography;
using Ntlike.Core.Files;
using Ntlike.Core.Tests.Media;
using Ntlike.Core.Tests.Platform;
using Ntlike.Core.Tests.PostSetup;
using Ntlike.Core.Tests.TestSupport;

namespace Ntlike.Core.Tests.Additions;

/// <summary>Images de Windows remplacées (<c>Templates/Additions/Appearance.ps1</c>).</summary>
public sealed class AppearanceScriptTests
{
    private const string Template = "Additions/Appearance.ps1";

    /// <summary>L'image couvre toujours toute la surface : ni bande noire, ni déformation.</summary>
    [PowerShellFact]
    public void A_picture_covers_every_surface_without_being_distorted()
    {
        var script = ScriptChecks.Function(Template, "Get-NtlikePictureFrame") + """

            $sizes = @(@(1920, 1080), @(3840, 2400), @(3840, 2160), @(2560, 1440), @(2560, 1600), @(1366, 768), @(1080, 1920), @(1200, 1920), @(1024, 768), @(768, 1024), @(448, 448), @(32, 32), @(1, 1), @(5000, 3), @(1919, 1079))
            foreach ($image in $sizes) {
                foreach ($surface in $sizes) {
                    $x, $y, $w, $h = Get-NtlikePictureFrame -ImageWidth $image[0] -ImageHeight $image[1] -Width $surface[0] -Height $surface[1]
                    $covers = ($x -le 0) -and ($y -le 0) -and (($x + $w) -ge $surface[0]) -and (($y + $h) -ge $surface[1])
                    # Un côté tombe juste ; l'autre garde les proportions, à un point près.
                    $fits = ($w -le ($surface[0] + 1)) -or ($h -le ($surface[1] + 1))
                    $even = [Math]::Abs(([double]$w * $image[1]) - ([double]$h * $image[0])) -le (2 * ($image[0] + $image[1]))
                    $centred = ([Math]::Abs((2 * $x) + $w - $surface[0]) -le 1) -and ([Math]::Abs((2 * $y) + $h - $surface[1]) -le 1)
                    if (-not ($covers -and $fits -and $even -and $centred)) { '{0}x{1} sur {2}x{3} : {4} {5} {6}x{7}' -f ($image + $surface + @($x, $y, $w, $h)) }
                }
            }
            'fond : ' + ((Get-NtlikePictureFrame -ImageWidth 1920 -ImageHeight 1080 -Width 3840 -Height 2400) -join ' ')
            """;

        var run = PowerShellRunner.Run(script);

        Assert.True(run.ExitCode == 0, run.StandardError);
        Assert.Equal("fond : -214 0 4267 2400", run.StandardOutput.Trim());
    }

    /// <summary>GDI+ dit « mémoire insuffisante » d'un fichier qui n'est pas une image : le fichier est nommé à la place.</summary>
    [PowerShellFact]
    public void An_unreadable_picture_is_named()
    {
        var script = ScriptChecks.Function(Template, "Save-NtlikePicture").Replace("[System.Drawing.Image]::FromFile($Source)", "(New-Picture $Source)", StringComparison.Ordinal)
            + "\nfunction New-Picture { throw (New-Object OutOfMemoryException) }\ntry { Save-NtlikePicture -Source 'D:\\photo.jpg' -Path 'C:\\x.jpg' } catch { Write-Output $_.Exception.Message }";

        var run = PowerShellRunner.Run(script);

        Assert.Equal(@"Image illisible : D:\photo.jpg", run.StandardOutput.Trim());
    }

    /// <summary>Le vrai script sur de vraies images, avec le Windows PowerShell 5.1 de l'ordinateur qui joue les essais.</summary>
    [WindowsFact]
    public void Real_pictures_are_replaced()
    {
        var root = Directory.CreateTempSubdirectory("ntlike-images-").FullName;
        try
        {
            string In(params string[] parts) => Path.Combine([root, .. parts]);
            var samples = PowerShellRunner.RunWindowsPowerShell($$"""
                $ErrorActionPreference = 'Stop'
                Add-Type -AssemblyName System.Drawing
                $root = '{{root}}'
                function New-Picture {
                    # Fond uni, et un carré de couleur dans chaque coin : rouge, bleu, jaune, blanc (en haut à gauche, à droite, en bas à gauche, à droite).
                    param([string]$Path, [int]$Width, [int]$Height, [System.Drawing.Color]$Color = [System.Drawing.Color]::Gray, [int]$Corner)
                    $Path = Join-Path $root $Path
                    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force
                    $bitmap = New-Object System.Drawing.Bitmap($Width, $Height)
                    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
                    $graphics.Clear($Color)
                    if ($Corner) {
                        $graphics.FillRectangle([System.Drawing.Brushes]::Red, 0, 0, $Corner, $Corner)
                        $graphics.FillRectangle([System.Drawing.Brushes]::Blue, $Width - $Corner, 0, $Corner, $Corner)
                        $graphics.FillRectangle([System.Drawing.Brushes]::Yellow, 0, $Height - $Corner, $Corner, $Corner)
                        $graphics.FillRectangle([System.Drawing.Brushes]::White, $Width - $Corner, $Height - $Corner, $Corner, $Corner)
                    }
                    $graphics.Dispose()
                    $format = @{ '.jpg' = 'Jpeg'; '.png' = 'Png'; '.bmp' = 'Bmp' }[[IO.Path]::GetExtension($Path)]
                    $bitmap.Save($Path, [System.Drawing.Imaging.ImageFormat]::$format)
                    $bitmap.Dispose()
                }
                New-Picture 'image\Windows\Web\Wallpaper\Windows\img0.jpg' 3840 2400
                New-Picture 'image\Windows\Web\Wallpaper\Windows\img19.jpg' 1920 1200
                New-Picture 'image\Windows\Web\4K\Wallpaper\Windows\img0_3840x2160.jpg' 3840 2160
                New-Picture 'image\Windows\Web\4K\Wallpaper\Windows\img0_768x1024.jpg' 768 1024
                New-Picture 'image\Windows\Web\4K\Wallpaper\Windows\img0_2560x1600.jpg' 2560 1600
                New-Picture 'image\Windows\Web\Screen\img100.jpg' 3840 2400
                New-Picture 'image\Windows\Web\Screen\img101.jpg' 640 480
                New-Picture 'image\ProgramData\Microsoft\User Account Pictures\user.png' 448 448
                New-Picture 'image\ProgramData\Microsoft\User Account Pictures\user.bmp' 448 448
                New-Picture 'image\ProgramData\Microsoft\User Account Pictures\user-32.png' 32 32
                New-Picture 'fond.jpg' 1920 1080 ([System.Drawing.Color]::FromArgb(22, 101, 52)) 200
                New-Picture 'droit.jpg' 1600 900 ([System.Drawing.Color]::FromArgb(127, 29, 29)) 100
                New-Picture 'dessin.png' 300 200 ([System.Drawing.Color]::FromArgb(0, 128, 0)) 90
                New-Picture 'portrait.jpg' 300 200 ([System.Drawing.Color]::FromArgb(0, 128, 0)) 90

                # Photos prises l'appareil tourné : l'orientation est notée juste après l'en-tête. 6 : un quart de tour ; 5 : un quart de tour en miroir.
                foreach ($photo in @('droit.jpg', 6, 'photo.jpg'), @('portrait.jpg', 5, 'compte.jpg')) {
                    $bytes = [IO.File]::ReadAllBytes((Join-Path $root $photo[0]))
                    $exif = [byte[]](0xFF, 0xE1, 0x00, 0x22, 0x45, 0x78, 0x69, 0x66, 0x00, 0x00, 0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, 0x01, 0x00, 0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, $photo[1], 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00)
                    [IO.File]::WriteAllBytes((Join-Path $root $photo[2]), [byte[]]($bytes[0..1] + $exif + $bytes[2..($bytes.Length - 1)]))
                }
                """);
            Assert.True(samples.ExitCode == 0 && samples.StandardError.Length == 0, samples.StandardError);

            Replace(In("image"), In("fond.jpg"), In("photo.jpg"), In("compte.jpg"));

            // Le fond choisi est déjà un .jpg : il est copié tel quel, sans la taille de celui de Windows.
            var wallpaper = Hash(In("fond.jpg"));
            Assert.All(
                new[] { In("image", "Windows", "Web", "NTLike", "wallpaper.jpg"), In("image", "Windows", "Web", "Wallpaper", "Windows", "img0.jpg"), In("image", "Windows", "Web", "Wallpaper", "Windows", "img19.jpg") },
                p => Assert.Equal(wallpaper, Hash(p)));

            var pictures = Read(In("image"));
            const string Green = "22 101 52";
            const string Screens = @"Windows\Web\4K\Wallpaper\Windows\";
            pictures[Screens + "img0_3840x2160.jpg"].IsLike(3840, 2160, "255 0 0", "0 0 255", "255 255 0", "255 255 255", Green, Green);
            pictures[Screens + "img0_768x1024.jpg"].IsLike(768, 1024, Green, Green, Green, Green, Green, Green);
            pictures[Screens + "img0_2560x1600.jpg"].IsLike(2560, 1600, "255 0 0", "0 0 255", "255 255 0", "255 255 255", Green, Green);

            // La photo est remise droite : son coin en haut à gauche passe en haut à droite.
            const string Brown = "127 29 29";
            pictures[@"Windows\Web\Screen\img100.jpg"].IsLike(900, 1600, "255 255 0", "255 0 0", "255 255 255", "0 0 255", Brown, Brown);
            pictures[@"Windows\Web\NTLike\lockscreen.jpg"].IsLike(900, 1600, "255 255 0", "255 0 0", "255 255 255", "0 0 255", Brown, Brown);
            pictures[@"Windows\Web\Screen\img101.jpg"].IsLike(640, 480, "128 128 128", "128 128 128", "128 128 128", "128 128 128", "128 128 128", "128 128 128");

            const string Account = @"ProgramData\Microsoft\User Account Pictures\";
            pictures[Account + "user.png"].IsLike(448, 448, "255 0 0", "255 255 0", "0 0 255", "255 255 255", "0 128 0", "0 128 0");
            pictures[Account + "user.bmp"].IsLike(448, 448, "255 0 0", "255 255 0", "0 0 255", "255 255 255", "0 128 0", "0 128 0");
            pictures[Account + "user-32.png"].IsLike(32, 32, "255 0 0", "255 255 0", "0 0 255", "255 255 255", "0 128 0", "0 128 0");

            // Un autre format : l'image entière, convertie ; les autres images de Windows restent.
            Replace(In("image"), In("dessin.png"), null, null);
            pictures = Read(In("image"));
            pictures[@"Windows\Web\Wallpaper\Windows\img0.jpg"].IsLike(300, 200, "255 0 0", "0 0 255", "255 255 0", "255 255 255", "0 128 0", "0 128 0");
            pictures[@"Windows\Web\Screen\img100.jpg"].IsLike(900, 1600, "255 255 0", "255 0 0", "255 255 255", "0 0 255", Brown, Brown);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void Replace(string mount, string wallpaper, string? lockScreen, string? userPicture)
    {
        var run = PowerShellRunner.RunWindowsPowerShell(ImageScripts.Build(
            Template, ("NtlMount", mount), ("NtlWallpaper", wallpaper), ("NtlLockScreen", lockScreen), ("NtlUserPicture", userPicture)));
        Assert.True(run.ExitCode == 0 && run.StandardError.Length == 0, run.StandardError);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>Taille de chaque image, couleur de ses quatre coins, du milieu de son bord haut et de son centre.</summary>
    private static Dictionary<string, Picture> Read(string folder)
    {
        var run = PowerShellRunner.RunWindowsPowerShell($$"""
            $ErrorActionPreference = 'Stop'
            Add-Type -AssemblyName System.Drawing
            foreach ($file in [IO.Directory]::GetFiles('{{folder}}', '*', 'AllDirectories')) {
                $bitmap = New-Object System.Drawing.Bitmap($file)
                $right = $bitmap.Width - 1
                $bottom = $bitmap.Height - 1
                $colors = foreach ($point in @(0, 0), @($right, 0), @(0, $bottom), @($right, $bottom), @([int]($right / 2), 0), @([int]($right / 2), [int]($bottom / 2))) {
                    $color = $bitmap.GetPixel($point[0], $point[1])
                    '{0} {1} {2}' -f $color.R, $color.G, $color.B
                }
                '{0}|{1}|{2}|{3}' -f $file.Substring('{{folder}}'.Length + 1), $bitmap.Width, $bitmap.Height, ($colors -join '|')
                $bitmap.Dispose()
            }
            """);
        Assert.True(run.ExitCode == 0 && run.StandardError.Length == 0, run.StandardError);
        return run.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split('|'))
            .ToDictionary(p => p[0], p => new Picture(p[0], int.Parse(p[1], CultureInfo.InvariantCulture), int.Parse(p[2], CultureInfo.InvariantCulture), p[3..]));
    }

    private sealed record Picture(string Name, int Width, int Height, string[] Colors)
    {
        /// <summary>Taille exacte, couleurs à la compression près.</summary>
        public void IsLike(int width, int height, params string[] colors)
        {
            Assert.Equal((Name, width, height), (Name, Width, Height));
            static int[] Values(string color) => [.. color.Split(' ').Select(v => int.Parse(v, CultureInfo.InvariantCulture))];
            Assert.True(
                Colors.Zip(colors).All(c => Values(c.First).Zip(Values(c.Second)).All(v => Math.Abs(v.First - v.Second) <= 12)),
                $"{Name} : {string.Join(" ; ", Colors)}, attendu {string.Join(" ; ", colors)}");
        }
    }
}
