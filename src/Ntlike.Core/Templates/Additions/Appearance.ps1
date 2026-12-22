# Fond d'écran, écran de verrouillage et image de compte : images de Windows remplacées, et copies utilisées par les réglages.
Add-Type -AssemblyName System.Drawing

function Save-NtlikePicture {
    # Image recadrée au centre à la taille demandée (0 : taille d'origine), au format de l'extension de Path.
    param([string]$Source, [string]$Path, [int]$Width, [int]$Height)
    $image = [System.Drawing.Image]::FromFile($Source)
    try {
        if ($Width -le 0 -or $Height -le 0) { $Width = $image.Width; $Height = $image.Height }
        $bitmap = New-Object System.Drawing.Bitmap($Width, $Height)
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $scale = [math]::Max($Width / $image.Width, $Height / $image.Height)
            $w = [int][math]::Ceiling($image.Width * $scale)
            $h = [int][math]::Ceiling($image.Height * $scale)
            $graphics.DrawImage($image, [int](($Width - $w) / 2), [int](($Height - $h) / 2), $w, $h)
            $stream = New-Object System.IO.MemoryStream
            switch ([System.IO.Path]::GetExtension($Path).ToLowerInvariant()) {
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
    # Remplace les images présentes, à leur taille d'origine.
    param([string]$Source, [string]$Folder, [string[]]$Names)
    if (-not [System.IO.Directory]::Exists($Folder)) { return }
    foreach ($file in [System.IO.Directory]::GetFiles($Folder)) {
        $name = [System.IO.Path]::GetFileName($file)
        if (-not ($Names | Where-Object { $name -like $_ })) { continue }
        try { $size = Get-NtlikePictureSize -Path $file } catch { $size = @(0, 0) }
        Save-NtlikePicture -Source $Source -Path $file -Width $size[0] -Height $size[1]
        Write-Host ('Image remplacée : ' + $file)
    }
}

$windows = [System.IO.Path]::Combine($NtlMount, 'Windows')
$own = [System.IO.Path]::Combine($windows, 'Web', 'NTLike')
if ($NtlWallpaper) {
    Save-NtlikePicture -Source $NtlWallpaper -Path ([System.IO.Path]::Combine($own, 'wallpaper.jpg'))
    Update-NtlikePictures -Source $NtlWallpaper -Folder ([System.IO.Path]::Combine($windows, 'Web', 'Wallpaper', 'Windows')) -Names 'img0.jpg', 'img19.jpg'
    Update-NtlikePictures -Source $NtlWallpaper -Folder ([System.IO.Path]::Combine($windows, 'Web', '4K', 'Wallpaper', 'Windows')) -Names 'img0_*.jpg', 'img19_*.jpg'
}
if ($NtlLockScreen) {
    Save-NtlikePicture -Source $NtlLockScreen -Path ([System.IO.Path]::Combine($own, 'lockscreen.jpg'))
    Update-NtlikePictures -Source $NtlLockScreen -Folder ([System.IO.Path]::Combine($windows, 'Web', 'Screen')) -Names 'img100.jpg'
}
if ($NtlUserPicture) {
    $folder = [System.IO.Path]::Combine($NtlMount, 'ProgramData', 'Microsoft', 'User Account Pictures')
    Update-NtlikePictures -Source $NtlUserPicture -Folder $folder -Names 'user.png', 'user.bmp', 'user-*.png'
}
