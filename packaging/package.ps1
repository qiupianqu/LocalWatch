param([string]$Destination)
$ErrorActionPreference='Stop'
$local=Split-Path -Parent $PSScriptRoot
if(!$Destination){ $Destination=Join-Path $local 'release' }
$release=[IO.Directory]::CreateDirectory($Destination).FullName
$work=[IO.Directory]::CreateDirectory((Join-Path $local ('obj\Share-'+[guid]::NewGuid().ToString('N')))).FullName
$src=[IO.Directory]::CreateDirectory((Join-Path $work 'source')).FullName
$payload=[IO.Directory]::CreateDirectory((Join-Path $work 'payload')).FullName
$utf8=[Text.UTF8Encoding]::new($false)

# Build away from the live monitor, using an explicit source allowlist.
foreach($name in @('LocalWatch.csproj','build.ps1','watch.manifest','Displays.cs','History.cs',
    'RemoteState.cs','Session.cs','SshMonitor.cs','Titlebar.cs','Watch.cs','NwafuSetup.cs',
    'Watch.xaml','TrayMenu.xaml')){
    Copy-Item -LiteralPath (Join-Path $local $name) -Destination $src
}
& (Join-Path $src 'build.ps1')
$names=@('LocalWatch.exe','NwafuSetup.exe','先读我.txt','LICENSE')
Copy-Item -LiteralPath (Join-Path $local 'LICENSE') -Destination $payload
foreach($file in $names[0..1]){ Copy-Item -LiteralPath (Join-Path $src $file) -Destination $payload }
$doc=[IO.File]::ReadAllText((Join-Path $PSScriptRoot $names[2])) -replace '\r?\n',([Environment]::NewLine)
[IO.File]::WriteAllText((Join-Path $payload $names[2]),$doc,[Text.UTF8Encoding]::new($true))

Add-Type -AssemblyName System.IO.Compression,System.IO.Compression.FileSystem
$zip=Join-Path $work 'LocalWatch.zip'
$folder='连接守望'
$archive=[IO.Compression.ZipFile]::Open($zip,[IO.Compression.ZipArchiveMode]::Create,$utf8)
try {
    foreach($item in $names) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $payload $item),"$folder/$item",[IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $archive.Dispose() }
$check=Join-Path $work 'verify'
[IO.Compression.ZipFile]::ExtractToDirectory($zip,$check,$utf8)
$files=@(Get-ChildItem -LiteralPath $check -File -Recurse -Force)
if($files.Count -ne $names.Count){ throw 'Unexpected archive contents' }
foreach($item in $names) {
    $path=Join-Path (Join-Path $check $folder) $item
    $original=Join-Path $payload $item
    if((Get-FileHash -LiteralPath $path).Hash -ne (Get-FileHash -LiteralPath $original).Hash){throw "Hash mismatch: $item"}
    $bytes=[IO.File]::ReadAllBytes($path)
    $strings=$utf8.GetString($bytes)+[Text.Encoding]::Unicode.GetString($bytes)+[Text.Encoding]::Unicode.GetString($bytes,1,$bytes.Length-1)
    foreach($term in @($env:USERPROFILE,$local,'BEGIN OPENSSH PRIVATE KEY','BEGIN RSA PRIVATE KEY',
        'ui-heartbeat-state.json','-----BEGIN PRIVATE KEY-----')){
        if($term.Length -gt 2 -and $strings.IndexOf($term,[StringComparison]::OrdinalIgnoreCase) -ge 0){throw "Private data check failed: $item"}
    }
    if($strings -match '20\d\d-\d\d-\d\d \d\d:\d\d:\d\d'){throw "Embedded historic timestamp: $item"}
}
$target=Join-Path $release ($folder+'_Windows_x64.zip')
if(Test-Path -LiteralPath $target){$target=Join-Path $release ($folder+'_Windows_x64_'+(Get-Date -Format yyyyMMdd-HHmmss)+'.zip')}
[IO.File]::Copy($zip,$target,$false)
[pscustomobject]@{Package=$target;Bytes=(Get-Item -LiteralPath $target).Length;SHA256=(Get-FileHash -LiteralPath $target).Hash;TestRoot=$work}
