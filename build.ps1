param([string] $OutputName = 'LocalWatch.exe')
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
Push-Location -LiteralPath $PSScriptRoot
try {
    Add-Type -AssemblyName System.Drawing
    $obj = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'obj'))
    $iconPath = Join-Path $obj.FullName 'watch.ico'
    $canvas = [Drawing.Bitmap]::new(64,64)
    $graphics = [Drawing.Graphics]::FromImage($canvas)
    $blue = [Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(11,87,208))
    $pen = [Drawing.Pen]::new([Drawing.Color]::White,5)
    $graphics.SmoothingMode = 'AntiAlias'
    $graphics.FillEllipse($blue,1,1,62,62)
    $pen.LineJoin='Round'
    $pen.StartCap='Round'
    $pen.EndCap='Round'
    $graphics.DrawLines($pen,[Drawing.Point[]]@(
        [Drawing.Point]::new(10,32),[Drawing.Point]::new(21,32),[Drawing.Point]::new(28,17),
        [Drawing.Point]::new(36,47),[Drawing.Point]::new(43,32),[Drawing.Point]::new(54,32)))
    $icon = [Drawing.Icon]::FromHandle($canvas.GetHicon())
    $stream = [IO.File]::Create($iconPath)
    try { $icon.Save($stream) } finally {
        $stream.Dispose()
        $icon.Dispose()
        $graphics.Dispose()
        $canvas.Dispose()
        $blue.Dispose()
        $pen.Dispose()
    }
    & (Join-Path $framework 'MSBuild.exe') LocalWatch.csproj /nologo /verbosity:minimal /target:Rebuild "/p:FrameworkPathOverride=$framework"
    if ($LASTEXITCODE -ne 0) { throw 'LocalWatch compilation failed.' }
    & (Join-Path $framework 'csc.exe') /nologo /target:winexe /codepage:65001 /platform:x64 /optimize+ /out:obj\release\NwafuSetup.exe NwafuSetup.cs
    if ($LASTEXITCODE -ne 0) { throw 'SSH setup compilation failed.' }
    if (!(Test-Path -LiteralPath 'NwafuSetup.exe') -or
        (Get-Item 'NwafuSetup.cs').LastWriteTimeUtc -gt (Get-Item 'NwafuSetup.exe').LastWriteTimeUtc) {
        Copy-Item -LiteralPath 'obj\release\NwafuSetup.exe' -Destination 'NwafuSetup.exe' -Force
    }
    Copy-Item -LiteralPath 'obj\release\LocalWatch.exe' -Destination $OutputName -Force
} finally {
    Pop-Location
}
