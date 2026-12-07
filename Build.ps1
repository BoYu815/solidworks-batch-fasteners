param([string]$SolidWorksDirectory)
$ErrorActionPreference='Stop'

if (-not $SolidWorksDirectory) {
    $running = Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($running -and $running.Path) { $SolidWorksDirectory = Split-Path -Parent $running.Path }
}
if (-not $SolidWorksDirectory) { $SolidWorksDirectory = Join-Path $env:ProgramFiles 'SOLIDWORKS Corp\SOLIDWORKS' }
$interop = Join-Path $SolidWorksDirectory 'api\redist'
$compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$apiDlls = @('sldworks', 'swpublished') | ForEach-Object { Join-Path $interop "SolidWorks.Interop.$_.dll" }
foreach ($dll in $apiDlls) { if (-not (Test-Path -LiteralPath $dll)) { throw "SOLIDWORKS API assembly is missing: $dll" } }
$bin = Join-Path $PSScriptRoot 'bin'
$icons = Join-Path $bin 'icons'
New-Item -Path $icons -ItemType Directory -Force | Out-Null
$files = Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object FullName
$references = $apiDlls | ForEach-Object { "/reference:$_" }
$dllPath = Join-Path $bin 'BatchFasteners.dll'
& $compiler /nologo /target:library /platform:x64 /codepage:65001 /optimize+ /warnaserror+ "/out:$dllPath" /reference:System.Drawing.dll /reference:System.Windows.Forms.dll @references @files
if ($LASTEXITCODE -ne 0) { throw 'C# compilation failed.' }
foreach ($dll in $apiDlls) { Copy-Item -LiteralPath $dll -Destination $bin -Force }

Add-Type -AssemblyName System.Drawing
function Write-IconStrip([int]$Size, [int]$Count, [string]$File) {
    $bitmap = [Drawing.Bitmap]::new(($Size*$Count), $Size)
    $canvas = [Drawing.Graphics]::FromImage($bitmap)
    $pen = [Drawing.Pen]::new([Drawing.Color]::FromArgb(18, 85, 157), [single]1.6)
    $pen.StartCap = [Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [Drawing.Drawing2D.LineCap]::Round
    try {
        $canvas.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $canvas.ScaleTransform(($Size/20.0), ($Size/20.0))
        $canvas.DrawPolygon($pen, [Drawing.PointF[]]@([Drawing.PointF]::new(3,7),[Drawing.PointF]::new(7,3),[Drawing.PointF]::new(13,3),[Drawing.PointF]::new(17,7),[Drawing.PointF]::new(17,13),[Drawing.PointF]::new(13,17),[Drawing.PointF]::new(7,17),[Drawing.PointF]::new(3,13)))
        $canvas.DrawLine($pen, 7, 10, 13, 10)
        $canvas.DrawLine($pen, 10, 7, 10, 13)
        if ($Count -gt 1) {
            $canvas.DrawEllipse($pen, 24, 4, 10, 10)
            $canvas.DrawLine($pen, 32, 12, 37, 17)
            $canvas.DrawLine($pen, 28, 9, 30, 9)
            $canvas.DrawLine($pen, 29, 8, 29, 10)
            $canvas.DrawLine($pen, 43, 11, 48, 16)
            $canvas.DrawLine($pen, 48, 16, 57, 5)
            $canvas.DrawRectangle($pen, 63, 5, 14, 12)
            $canvas.DrawLine($pen, 63, 9, 77, 9)
            $canvas.DrawLine($pen, 68, 12, 72, 12)
        }
        $bitmap.Save($File, [Drawing.Imaging.ImageFormat]::Png)
    } finally { $pen.Dispose(); $canvas.Dispose(); $bitmap.Dispose() }
}
foreach ($size in 20,32,40,64,96,128) {
    Write-IconStrip $size 4 (Join-Path $icons "commands-$size.png")
    Write-IconStrip $size 1 (Join-Path $icons "main-$size.png")
}
Write-Output "Built $dllPath"
