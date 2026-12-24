param([string[]]$Cases=@('popup','tray','ask','direct','idle','restore','handoff','stuck'),[int]$Repeat=1)
$ErrorActionPreference='Stop'
$src=Split-Path -Parent $PSScriptRoot
$id='ExitTest-'+[Guid]::NewGuid().ToString('N')
$test=Join-Path $src "obj\$id"
[void][IO.Directory]::CreateDirectory($test)
Get-ChildItem -LiteralPath $src -File | Where-Object { $_.Extension -in '.cs','.xaml','.csproj','.manifest','.ps1' } | Copy-Item -Destination $test
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ExitProbe.cs') -Destination $test
$project=Join-Path $test 'LocalWatch.csproj'
$watch=Join-Path $test 'Watch.cs'
$code=[IO.File]::ReadAllText($watch).Replace('NwafuLocalWatch-v1',$id)
if(!$code.Contains($id)){throw 'Test lock unavailable'}
[IO.File]::WriteAllText($watch,$code.Replace('history=History.Load();','InstallProbe(); history=History.Load();'))
[IO.File]::WriteAllText($project,[IO.File]::ReadAllText($project).Replace('Include="Watch.cs;','Include="ExitProbe.cs;Watch.cs;').Replace('UIAutomationClient;','UIAutomationProvider;UIAutomationClient;'))
& (Join-Path $test 'build.ps1')
$exe=Join-Path $test 'LocalWatch.exe'
$log=Join-Path $test 'probe.log'
function Read-Probe {
    if(Test-Path -LiteralPath $log){return [IO.File]::ReadAllText($log)}
    return ''
}
function Wait-Probe([string]$marker) {
    $end=[DateTime]::UtcNow.AddSeconds(6)
    while([DateTime]::UtcNow -lt $end){
        if((Read-Probe).Contains($marker)){return}
        Start-Sleep -Milliseconds 50
    }
    throw "Timeout awaiting $marker"
}
function Stop-Probe($p) {
    if($p -and !$p.HasExited -and $p.Path -eq $exe){
        Stop-Process -InputObject $p -Force
        [void]$p.WaitForExit(3000)
    }
}
for($round=1;$round -le $Repeat;$round++){
    foreach($case in $Cases){
        [IO.File]::WriteAllText($log,'')
        $child=$null
        $p=Start-Process -FilePath $exe -WorkingDirectory $test -ArgumentList $case -PassThru -WindowStyle Hidden
        try {
            if($case -in 'restore','handoff','stuck'){
                if($case -eq 'restore'){Wait-Probe 'hidden'}else{Wait-Probe 'in-cleanup'}
                $child=Start-Process -FilePath $exe -WorkingDirectory $test -ArgumentList 'direct' -PassThru -WindowStyle Hidden
                if($case -eq 'restore'){Wait-Probe 'restored'}else{Wait-Probe 'loaded direct'}
                if(!$child.WaitForExit(6500) -or $child.ExitCode -ne 0){throw 'Second launch failed'}
            }
            if(!$p.WaitForExit(11000)){throw 'Process survived exit'}
            $trace=Read-Probe
            if($case -in 'dismiss','commands' -and !$trace.Contains("$case-pass")){throw 'Tray menu check failed'}
            if($case -eq 'layout' -and !$trace.Contains('layout-pass')){throw 'Detail layout check failed'}
            $count=if($case -eq 'handoff'){2}else{1}
            if(([regex]::Matches($trace,'dispatcher-stopped')).Count -ne $count){ throw 'Unexpected number of dispatcher exits' }
            if($case -eq 'restore' -and $trace.Contains('loaded direct')){ throw 'Duplicate instance' }
            if($case -eq 'stuck' -and ($p.ExitTime-$p.StartTime).TotalSeconds -gt 7){throw 'Exit timeout missed'}
            if($p.ExitCode -ne 0 -or !$trace.Contains('exit-request') -or !$trace.Contains('application-exit') -or !$trace.Contains('dispatcher-stopped')){throw "Incomplete shutdown (code $($p.ExitCode))"}
            $m=$null
            if([Threading.Mutex]::TryOpenExisting("Local\$id",[ref]$m)){
                $m.Dispose()
                throw 'Instance lock retained'
            }
            Write-Output "PASS round=$round case=$case pid=$($p.Id) lock released"
        } catch {
            Write-Output (Read-Probe)
            throw
        } finally {
            Stop-Probe $child
            Stop-Probe $p
        }
    }
}
