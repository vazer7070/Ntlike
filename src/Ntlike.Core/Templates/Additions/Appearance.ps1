# Fond d'écran, écran de verrouillage et image de compte : images de Windows remplacées, et copies utilisées par les réglages.
Add-Type -AssemblyName System.Drawing

function Get-NtlikePictureFrame {
    # Place de l'image, centrée, pour couvrir toute la surface : gauche, haut, largeur, hauteur.
    param([int]$ImageWidth, [int]$ImageHeight, [int]$Width, [int]$Height)
    # [double] : à côté d'un nombre entier, [math]::Max arrondit une fraction, et l'image ne couvrirait plus tout.
    $scale = [math]::Max([double]$Width / $ImageWidth, [double]$Height / $ImageHeight)
    $w = [int][math]::Ceiling($ImageWidth * $scale)
    $h = [int][math]::Ceiling($ImageHeight * $scale)
    return @([int](($Width - $w) / 2), [int](($Height - $h) / 2), $w, $h)
}

function Set-NtlikePictureUpright {
    # Remet droite une photo d'après l'orientation notée par l'appareil. Renvoie $true si elle a changé.
    param($Image)
    if ($Image.PropertyIdList -notcontains 274) { return $false }
    $turns = @(switch ([int]$Image.GetPropertyItem(274).Value[0]) {
            2 { 'RotateNoneFlipX' }
            3 { 'Rotate180FlipNone' }
            4 { 'RotateNoneFlipY' }
            5 { 'Rotate90FlipNone', 'RotateNoneFlipX' }
            6 { 'Rotate90FlipNone' }
            7 { 'Rotate270FlipNone', 'RotateNoneFlipX' }
            8 { 'Rotate270FlipNone' }
        })
    foreach ($turn in $turns) { $Image.RotateFlip([System.Drawing.RotateFlipType]$turn) }
    return ($turns.Count -gt 0)
}

function Save-NtlikePicture {
    # Image au format de l'extension de Path : entière, ou recadrée au centre à la taille demandée.
    param([string]$Source, [string]$Path, [int]$Width, [int]$Height)
    $extension = [System.IO.Path]::GetExtension($Path).ToLowerInvariant()
    # GDI+ répond « mémoire insuffisante » quand le fichier n'est pas une image.
    try { $image = [System.Drawing.Image]::FromFile($Source) } catch { throw "Image illisible : $Source" }
    try {
        $turned = Set-NtlikePictureUpright -Image $image
        if ($Width -le 0 -or $Height -le 0) {
            $Width = $image.Width
            $Height = $image.Height
            # Déjà au bon format, et pas destinée à l'impression (CMJN) : ni recompression, ni profil de couleurs perdu.
            if ((-not $turned) -and ($extension -eq '.jpg') -and ($image.RawFormat.Guid -eq [System.Drawing.Imaging.ImageFormat]::Jpeg.Guid) -and (($image.Flags -band 0x120) -eq 0)) {
                Write-NtlikeBytes -Path $Path -Bytes ([System.IO.File]::ReadAllBytes($Source))
                return
            }
        }
        $frame = Get-NtlikePictureFrame -ImageWidth $image.Width -ImageHeight $image.Height -Width $Width -Height $Height
        $bitmap = New-Object System.Drawing.Bitmap($Width, $Height)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        $attributes = New-Object System.Drawing.Imaging.ImageAttributes
        try {
            $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            # Sans cela, les bords se mélangent au noir.
            $attributes.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
            $place = New-Object System.Drawing.Rectangle($frame[0], $frame[1], $frame[2], $frame[3])
            $graphics.DrawImage($image, $place, 0, 0, $image.Width, $image.Height, [System.Drawing.GraphicsUnit]::Pixel, $attributes)
            $stream = New-Object System.IO.MemoryStream
            switch ($extension) {
                '.png' { $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png) }
                '.bmp' { $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Bmp) }
                default {
                    $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq 'image/jpeg' }
                    $parameters = New-Object System.Drawing.Imaging.EncoderParameters(1)
                    $parameters.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter([System.Drawing.Imaging.Encoder]::Quality, [long]95)
                    $bitmap.Save($stream, $codec, $parameters)
                }
            }
            Write-NtlikeBytes -Path $Path -Bytes $stream.ToArray()
            $stream.Dispose()
        }
        finally {
            $attributes.Dispose()
            $graphics.Dispose()
            $bitmap.Dispose()
        }
    }
    finally {
        $image.Dispose()
    }
}

function Get-NtlikePictureSize {
    param([string]$Path)
    $image = [System.Drawing.Image]::FromFile($Path)
    try { return @($image.Width, $image.Height) } finally { $image.Dispose() }
}

function Update-NtlikePictures {
    # Remplace les images présentes par l'image entière ou, avec -Fit, recadrée à la taille de chacune.
    param([string]$Source, [string]$Folder, [string[]]$Names, [switch]$Fit)
    if (-not [System.IO.Directory]::Exists($Folder)) { return }
    foreach ($file in [System.IO.Directory]::GetFiles($Folder)) {
        $name = [System.IO.Path]::GetFileName($file)
        if (-not ($Names | Where-Object { $name -like $_ })) { continue }
        $size = @(0, 0)
        if ($Fit) { try { $size = Get-NtlikePictureSize -Path $file } catch { $size = @(0, 0) } }
        Save-NtlikePicture -Source $Source -Path $file -Width $size[0] -Height $size[1]
        Write-Host ('Image remplacée : ' + $file)
    }
}

$windows = [System.IO.Path]::Combine($NtlMount, 'Windows')
$own = [System.IO.Path]::Combine($windows, 'Web', 'NTLike')
if ($NtlWallpaper) {
    Save-NtlikePicture -Source $NtlWallpaper -Path ([System.IO.Path]::Combine($own, 'wallpaper.jpg'))
    Update-NtlikePictures -Source $NtlWallpaper -Folder ([System.IO.Path]::Combine($windows, 'Web', 'Wallpaper', 'Windows')) -Names 'img0.jpg', 'img19.jpg'
    # Images d'écrans précis : le nom de chacune donne sa taille.
    Update-NtlikePictures -Source $NtlWallpaper -Folder ([System.IO.Path]::Combine($windows, 'Web', '4K', 'Wallpaper', 'Windows')) -Names 'img0_*.jpg', 'img19_*.jpg' -Fit
}
if ($NtlLockScreen) {
    Save-NtlikePicture -Source $NtlLockScreen -Path ([System.IO.Path]::Combine($own, 'lockscreen.jpg'))
    Update-NtlikePictures -Source $NtlLockScreen -Folder ([System.IO.Path]::Combine($windows, 'Web', 'Screen')) -Names 'img100.jpg'
}
if ($NtlUserPicture) {
    $folder = [System.IO.Path]::Combine($NtlMount, 'ProgramData', 'Microsoft', 'User Account Pictures')
    Update-NtlikePictures -Source $NtlUserPicture -Folder $folder -Names 'user.png', 'user.bmp', 'user-*.png' -Fit
}
