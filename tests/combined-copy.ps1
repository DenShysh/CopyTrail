# Checks what "copy together" puts on the clipboard, using the built exe (Windows PowerShell). The clipboard itself is not touched.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot/../bin/Release/net48/CopyTrail.exe").Path)
$clipType = $asm.GetType('Pasteboard.Clip')
$kind = $asm.GetType('Pasteboard.ClipKind')
$combine = $asm.GetType('Pasteboard.PasteboardApp').GetMethod('CombineClips', [Reflection.BindingFlags]'Static,NonPublic')

$dir = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid())
New-Item -ItemType Directory $dir | Out-Null
$png = Join-Path $dir 'shot 1.png'; $bmp = Join-Path $dir 'shot.bmp'; $txt = Join-Path $dir 'note.txt'; $gone = Join-Path $dir 'gone.png'
$b = New-Object Drawing.Bitmap 20, 10
$b.Save($png, [Drawing.Imaging.ImageFormat]::Png); $b.Save($bmp, [Drawing.Imaging.ImageFormat]::Bmp)
'n' | Set-Content $txt

function Clip($k, $text, $image) {
    $c = [Activator]::CreateInstance($clipType, $true)
    $clipType.GetField('Kind').SetValue($c, [Enum]::Parse($kind, $k))
    if ($text) { $clipType.GetField('Text').SetValue($c, [string]$text) }
    if ($image) { $clipType.GetField('ImageFile').SetValue($c, [string]$image) }
    return $c
}
function Combine($clips, [bool]$plain) {
    $list = [Activator]::CreateInstance([Collections.Generic.List``1].MakeGenericType($clipType))
    foreach ($c in $clips) { [void]$list.GetType().GetMethod('Add').Invoke($list, [object[]]@($c)) }
    $a = [object[]]@($list, [string]$dir, $plain, $null, $null, $null)
    [void]$combine.Invoke($null, $a)
    return @{ text = $a[3]; html = $a[4]; pictures = $a[5].Count }
}
$script:failed = 0
function Check($ok, $what) { if ($ok) { "ok    $what" } else { "FAIL  $what"; $script:failed++ } }

$data = 'data:image/png;base64,' + [Convert]::ToBase64String([IO.File]::ReadAllBytes($png))
$r = Combine @((Clip 'Text' 'hello'), (Clip 'Files' $png)) $false
Check ($r.text -eq 'hello') 'text + picture file: no path in the text'
Check ($r.html.Contains($data) -and $r.html.Contains('<p>hello</p>')) 'text + picture file: the picture itself'
Check ($r.pictures -eq 1) 'text + picture file: also as an ordinary picture'
$r = Combine @((Clip 'Text' 'hello'), (Clip 'Image' '' 'shot 1.png')) $false
Check ($r.text -eq 'hello' -and $r.html.Contains($data)) 'text + picture from history'
$r = Combine @((Clip 'Text' 'hello'), (Clip 'Files' $bmp)) $false
Check ($r.html.Contains('data:image/png;base64,')) 'BMP becomes PNG'
$r = Combine @((Clip 'Text' 'hello'), (Clip 'Files' "$png`r`n$txt`r`n$gone")) $false
Check ($r.text -eq "hello`r`n`r`n$txt`r`n`r`n$gone") 'other and missing files keep their path'
$r = Combine @((Clip 'Text' 'hello'), (Clip 'Files' $png)) $true
Check ($r.pictures -eq 0 -and $r.text -eq "hello`r`n`r`n$png") 'plain text copy keeps the path'

$b.Dispose()
Remove-Item -Recurse $dir
if ($script:failed) { throw "$($script:failed) failed" }
'ALL PASSED'
