$ErrorActionPreference = 'Stop'
$proj = $PSScriptRoot
$rootDir = Split-Path $PSScriptRoot -Parent
$outDir = Join-Path $rootDir 'dist'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$outExe = Join-Path $outDir 'AndyDefrostPet.exe'
$icoPath = Join-Path $proj 'thaw.ico'

Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap(64, 64)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias

$iceBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(230, 128, 218, 255))
$g.FillRectangle($iceBrush, 6, 6, 52, 52)
$redBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(224, 32, 42))
$g.FillEllipse($redBrush, 14, 14, 36, 38)
$goldBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 216, 86))
$g.FillRectangle($goldBrush, 24, 20, 16, 24)

$g.Dispose(); $iceBrush.Dispose(); $redBrush.Dispose(); $goldBrush.Dispose()

$ms = New-Object System.IO.MemoryStream
$bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
$pngBytes = $ms.ToArray()
$ms.Dispose(); $bmp.Dispose()

$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]1)
$bw.Write([byte]64); $bw.Write([byte]64); $bw.Write([byte]0); $bw.Write([byte]0)
$bw.Write([uint16]1); $bw.Write([uint16]32)
$bw.Write([uint32]$pngBytes.Length); $bw.Write([uint32]22)
$bw.Write($pngBytes)
$bw.Close(); $fs.Close()

$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wpf = "$fw\WPF"
$csc = "$fw\csc.exe"
$sources = Get-ChildItem -Path $proj -Filter '*.cs' | ForEach-Object { $_.FullName }

$args = @(
    '/nologo',
    '/codepage:65001',
    '/target:winexe',
    '/optimize+',
    '/platform:x64',
    "/win32icon:$icoPath",
    "/out:$outExe",
    "/r:$wpf\PresentationCore.dll",
    "/r:$wpf\PresentationFramework.dll",
    "/r:$wpf\WindowsBase.dll",
    "/r:$fw\System.Xaml.dll",
    "/r:$fw\System.Windows.Forms.dll",
    "/r:$fw\System.Drawing.dll"
) + $sources

& $csc @args
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "BUILD SUCCESS: $outExe"
Get-Item $outExe | Select-Object Name, Length, LastWriteTime
