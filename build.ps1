$ErrorActionPreference = "Stop"

$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $projectRoot "src"
$distDir = Join-Path $projectRoot "dist"
$manifestPath = Join-Path $projectRoot "app.manifest"
$icoPath = Join-Path $projectRoot "DeskHub.ico"
$outExe = Join-Path $distDir "DeskHub.exe"

if (-not (Test-Path $distDir)) {
    New-Item -ItemType Directory -Path $distDir | Out-Null
}

# Generate crisp multi-size (16x16, 32x32, 48x48, 64x64) DeskHub ecosystem icon
Add-Type -AssemblyName System.Drawing

function New-DeskHubBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [float]($size * 0.08)
    $diam = [float]($size - $pad * 2)
    $rect = New-Object System.Drawing.RectangleF($pad, $pad, $diam, $diam)

    # Indigo-RoyalBlue rounded badge background
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        $rect,
        [System.Drawing.Color]::FromArgb(255, 59, 130, 246),
        [System.Drawing.Color]::FromArgb(255, 79, 70, 229),
        45.0)
    $g.FillEllipse($grad, $rect)

    # 2x2 App Ecosystem Grid inside badge
    $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $amberBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 251, 191, 36))

    $box = [float]($size * 0.19)
    $gap = [float]($size * 0.06)
    $start = [float](($size - ($box * 2 + $gap)) / 2.0)

    $g.FillRectangle($whiteBrush, $start, $start, $box, $box)
    $g.FillRectangle($amberBrush, [float]($start + $box + $gap), $start, $box, $box)
    $g.FillRectangle($whiteBrush, $start, [float]($start + $box + $gap), $box, $box)
    $g.FillRectangle($whiteBrush, [float]($start + $box + $gap), [float]($start + $box + $gap), $box, $box)

    $amberBrush.Dispose()
    $whiteBrush.Dispose()
    $grad.Dispose()
    $g.Dispose()
    return $bmp
}

$sizes = @(16, 32, 48, 64)
$pngBuffers = @()
foreach ($s in $sizes) {
    $bmp = New-DeskHubBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngBuffers += ,($ms.ToArray())
    $ms.Dispose()
    $bmp.Dispose()
}

$icoStream = [System.IO.File]::Open($icoPath, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($icoStream)
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$sizes.Count)

$dataOffset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = [byte]$sizes[$i]
    $bytes = $pngBuffers[$i]
    $bw.Write($dim)
    $bw.Write($dim)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$bytes.Length)
    $bw.Write([uint32]$dataOffset)
    $dataOffset += $bytes.Length
}
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $bw.Write($pngBuffers[$i])
}
$bw.Flush()
$bw.Dispose()
$icoStream.Dispose()

$fwDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpfDir = Join-Path $fwDir "WPF"
$csc = Join-Path $fwDir "csc.exe"

if (-not (Test-Path $csc)) {
    throw "Cannot find C# compiler at $csc"
}

$sources = @(
    (Join-Path $srcDir "Models.cs"),
    (Join-Path $srcDir "NativeMethods.cs"),
    (Join-Path $srcDir "StorageService.cs"),
    (Join-Path $srcDir "ThemePalette.cs"),
    (Join-Path $srcDir "ShortcutHelper.cs"),
    (Join-Path $srcDir "GitHubCatalogService.cs"),
    (Join-Path $srcDir "ProcessManager.cs"),
    (Join-Path $srcDir "InstallerService.cs"),
    (Join-Path $srcDir "BrowserExtensionService.cs"),
    (Join-Path $srcDir "ExtensionGuideServer.cs"),
    (Join-Path $srcDir "BrowserExtensionLoader.cs"),
    (Join-Path $srcDir "AddRepoDialog.cs"),
    (Join-Path $srcDir "MainWindow.cs"),
    (Join-Path $srcDir "AppController.cs"),
    (Join-Path $srcDir "Program.cs")
)

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:anycpu32bitpreferred",
    "/optimize+",
    "/warn:4",
    "/warnaserror+",
    "/out:$outExe",
    "/win32manifest:$manifestPath",
    "/win32icon:$icoPath",
    "/reference:$fwDir\System.dll",
    "/reference:$fwDir\System.Core.dll",
    "/reference:$fwDir\System.Drawing.dll",
    "/reference:$fwDir\System.Windows.Forms.dll",
    "/reference:$fwDir\System.Web.Extensions.dll",
    "/reference:$fwDir\System.Management.dll",
    "/reference:$fwDir\System.IO.Compression.dll",
    "/reference:$fwDir\System.IO.Compression.FileSystem.dll",
    "/reference:$fwDir\System.Xaml.dll",
    "/reference:$wpfDir\WindowsBase.dll",
    "/reference:$wpfDir\PresentationCore.dll",
    "/reference:$wpfDir\PresentationFramework.dll",
    "/reference:$wpfDir\UIAutomationClient.dll",
    "/reference:$wpfDir\UIAutomationTypes.dll"
) + $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe compilation failed with exit code $LASTEXITCODE"
}

# Copy default catalog.json alongside DeskHub.exe
$catalogSrc = Join-Path $projectRoot "catalog.json"
if (Test-Path $catalogSrc) {
    Copy-Item -Path $catalogSrc -Destination (Join-Path $distDir "catalog.json") -Force
}

# Bundle the browser extension so DeskHub can stage it for Chrome / Edge.
$extSrc = Join-Path (Split-Path $projectRoot -Parent) "chrome-bookmark-manager"
$extDest = Join-Path $distDir "extensions\chrome-bookmark-manager"
if (Test-Path (Join-Path $extSrc "manifest.json")) {
    if (Test-Path $extDest) {
        Remove-Item -Path $extDest -Recurse -Force
    }
    New-Item -ItemType Directory -Path (Split-Path $extDest -Parent) -Force | Out-Null
    Copy-Item -Path $extSrc -Destination $extDest -Recurse -Force
    $gitDir = Join-Path $extDest ".git"
    if (Test-Path $gitDir) {
        Remove-Item -Path $gitDir -Recurse -Force
    }
}

# Optional Authenticode signing (matches DeskTimer & PinNote workflow)
if ($env:DESKHUB_SIGN_PFX -and (Test-Path $env:DESKHUB_SIGN_PFX)) {
    $signtool = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if ($signtool) {
        & $signtool.Source sign /f $env:DESKHUB_SIGN_PFX /p $env:DESKHUB_SIGN_PASSWORD /fd SHA256 /tr "http://timestamp.digicert.com" /td SHA256 $outExe
    }
}

$exeInfo = Get-Item $outExe
$sizeKb = [Math]::Round($exeInfo.Length / 1024.0, 1)
Write-Host "Build succeeded: $outExe ($sizeKb KB)" -ForegroundColor Green
