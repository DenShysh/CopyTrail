# The data folder of an earlier version becomes %LOCALAPPDATA%\CopyTrail. Works in a temporary folder.
$ErrorActionPreference = 'Stop'
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot/../bin/Release/net48/CopyTrail.exe").Path)
$find = $asm.GetType('Pasteboard.Store').GetMethod('FindDataFolder', [Reflection.BindingFlags]'Static,NonPublic')
$script:failed = 0
function Check($ok, $what) { if ($ok) { "ok    $what" } else { "FAIL  $what"; $script:failed++ } }
function Root($folders) {
    $r = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid())
    New-Item -ItemType Directory $r | Out-Null
    foreach ($f in $folders) { New-Item -ItemType Directory "$r/$f" | Out-Null; $f | Set-Content "$r/$f/history.dat" }
    return $r
}
function Find($r) { $find.Invoke($null, [object[]]@([string]$r)) }

$r = Root @('PasteL')
Check ((Find $r) -eq (Join-Path $r 'CopyTrail') -and (Get-Content "$r/CopyTrail/history.dat") -eq 'PasteL' -and -not (Test-Path "$r/PasteL")) 'PasteL history moves'
Check ((Find $r) -eq (Join-Path $r 'CopyTrail')) 'second start finds it'
$r = Root @('Pasteboard')
Check ((Get-Content "$(Find $r)/history.dat") -eq 'Pasteboard') 'Pasteboard history moves'
$r = Root @('PasteL', 'Pasteboard')
Check ((Get-Content "$(Find $r)/history.dat") -eq 'PasteL') 'the newer one wins'
$r = Root @('CopyTrail', 'PasteL')
Check ((Get-Content "$(Find $r)/history.dat") -eq 'CopyTrail' -and (Test-Path "$r/PasteL/history.dat")) 'existing CopyTrail history is not replaced'
$r = Root @('PasteL')
New-Item -ItemType Directory "$r/CopyTrail" | Out-Null
Check ((Get-Content "$(Find $r)/history.dat") -eq 'PasteL') 'an empty CopyTrail folder does not hide the history'
$r = Root @()
Check ((Find $r) -eq (Join-Path $r 'CopyTrail')) 'fresh install'
if ($script:failed) { throw "$($script:failed) failed" }
'ALL PASSED'
