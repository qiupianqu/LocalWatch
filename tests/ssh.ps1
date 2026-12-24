$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $root 'obj\release\LocalWatch.exe')))
$type=$asm.GetType('LocalWatch.SshMonitor')
$phase=$asm.GetType('LocalWatch.SshPhase')
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$parse=$type.GetMethod('Parse',$flags)
function Test-SshPhase([string[]]$Lines,[string]$Expected) {
    $reader=[IO.StringReader]::new(($Lines -join [Environment]::NewLine))
    try { $state=$parse.Invoke($null,@($reader)) } finally { $reader.Dispose() }
    if([string]$state.Phase -ne $Expected) { throw "Expected $Expected, got $($state.Phase)" }
    return $state
}
$start=@('[23:59:57.000] SSH Resolver called for "ssh-remote+nwafu", attempt 1',
         '[23:59:57.111] > local-server-1> Spawned ssh, pid=111')
$ok=$start+@('[23:59:58.000] stderr> Authenticated to host using "password".',
             '[23:59:59.000] Resolved "ssh-remote+nwafu" to "port 9999"')
$lost=$ok+'[00:00:10.616] Exec server for ssh-remote+nwafu closed (gracefully)'
$retry=$lost+'[00:00:10.621] SSH Resolver called for "ssh-remote+nwafu", attempt 2, (Reconnection)'
$prompt=$retry+'[00:00:10.822] > local-server-2> Spawned ssh, pid=222'+'[00:00:11.123] Got askpass request: ...'
$timeout=$prompt+'[00:10:11.128] Askpass request timed out'+'[00:10:11.157] Resolver error: Error:'
$restored=$timeout+$start+'[00:12:11.200] stderr> Authenticated to host using "publickey".'+'[00:12:11.300] Exec server for ssh-remote+nwafu created and cached'
$null=Test-SshPhase $start Connecting
$null=Test-SshPhase $ok Connected
$null=Test-SshPhase $lost Lost
$null=Test-SshPhase $retry Retrying
if((Test-SshPhase $prompt Prompt).Pid -ne 222){throw 'Reused previous PID'}
$null=Test-SshPhase $timeout Timeout
$null=Test-SshPhase ($retry+'[00:00:13.012] Resolver error: Error:') Failed
$null=Test-SshPhase ($ok+'[00:00:10.100] [server] Resolver error:') Connected
$null=Test-SshPhase ($ok+'[00:00:12.000] SSH Resolver called for "ssh-remote+nwafu-other", attempt 1') ''
if((Test-SshPhase $restored Connected).Method -eq (Test-SshPhase $ok Connected).Method){throw 'Auth method did not change'}
$instance=[Activator]::CreateInstance($type,$true)
$method=$type.GetMethod('ShouldWarn',[Reflection.BindingFlags]'Instance,NonPublic')
$clock=[datetime]::UtcNow
function Test-SshAlert([string]$State,[int]$Seconds,[bool]$Expected) {
    $actual=$method.Invoke($instance,@([Enum]::Parse($phase,$State),$clock.AddSeconds($Seconds)))
    if($actual -ne $Expected){throw "Alert mismatch at $State +$Seconds"}
}
Test-SshAlert Connected 0 $false
Test-SshAlert Prompt 10 $false
Test-SshAlert Prompt 40 $true
Test-SshAlert Timeout 600 $false
Test-SshAlert Connected 610 $false
Test-SshAlert Failed 620 $false
Test-SshAlert Failed 630 $true
Test-SshAlert Connected 640 $false
Test-SshAlert Lost 650 $false
Test-SshAlert Retrying 665 $false
Test-SshAlert Lost 710 $true
Test-SshAlert Absent 720 $false
'SSH parser and notification tests passed'
$type.GetMethod('Read',$flags).Invoke($null,@()) | Select-Object Phase,Method
