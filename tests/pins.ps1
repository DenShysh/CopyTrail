# Pinned entries: history file, limit, clearing, and the list itself. Works in a temporary folder; pictures of the list go to test-shots.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
$asm = [Reflection.Assembly]::LoadFile((Resolve-Path "$PSScriptRoot/../bin/Release/net48/CopyTrail.exe").Path)
$any = [Reflection.BindingFlags]'Instance,Static,Public,NonPublic'
$clipType = $asm.GetType('Pasteboard.Clip'); $storeType = $asm.GetType('Pasteboard.Store'); $kind = $asm.GetType('Pasteboard.ClipKind')
$listType = [Collections.Generic.List``1].MakeGenericType($clipType)
$script:failed = 0
function Check($ok, $what) { if ($ok) { "ok    $what" } else { "FAIL  $what"; $script:failed++ } }

# the constructor would open the real history, so the object is made without it
function Store($dir) {
    New-Item -ItemType Directory -Force "$dir/images" | Out-Null
    $s = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($storeType)
    $storeType.GetField('Dir').SetValue($s, [string]$dir)
    $s.MaxItems = 500
    $s.Load()
    return $s
}
function Clip($text, $k = 'Text', $minutes = 0) {
    $c = [Activator]::CreateInstance($clipType, $true)
    $c.Kind = [Enum]::Parse($kind, $k); $c.Text = $text; $c.App = 'Notepad'; $c.Time = [DateTime]::Now.AddMinutes(-$minutes)
    return $c
}
function Pin($s, $clips, $on) {
    $l = [Activator]::CreateInstance($listType)
    foreach ($c in $clips) { $l.Add($c) }
    $s.SetPinned($l, $on)
}
function Texts($s) { ($s.History | ForEach-Object { $_.Text }) -join ',' }
$dir = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid())

# a history file written by 1.4.233
New-Item -ItemType Directory $dir | Out-Null
$w = New-Object IO.BinaryWriter ([IO.File]::Create("$dir/history.dat"))
$w.Write([int]3); $w.Write([int]2)
foreach ($t in 'old1', 'old2') {
    $w.Write([byte]0); $w.Write($t); foreach ($x in 1..5) { $w.Write('') }
    $w.Write([DateTime]::Now.Ticks); $w.Write($true); $w.Write('<b>x</b>'); $w.Write('')
}
$w.Close()
$s = Store $dir
Check ((Texts $s) -eq 'old1,old2' -and $s.History[1].Html -eq '<b>x</b>' -and -not $s.History[0].Pinned) 'history of the previous version loads'

Pin $s @($s.History[0]) $true
$s = Store $dir
Check ($s.History[0].Pinned -and -not $s.History[1].Pinned) 'pins survive a restart'

# read as 1.4.233 does: same number, entries first, anything after them ignored
$r = New-Object IO.BinaryReader ([IO.File]::OpenRead("$dir/history.dat"))
$ver = $r.ReadInt32(); $n = $r.ReadInt32(); $first = ''
[void]$r.ReadByte(); $first = $r.ReadString(); $r.Close()
Check ($ver -eq 3 -and $n -eq 2 -and $first -eq 'old1') 'the previous version can still open the file'

$s.MaxItems = 20
foreach ($i in 1..30) { $s.Add((Clip "n$i")) }
Check ($s.History.Count -eq 21 -and $s.History[0].Text -eq 'old1' -and $s.History[1].Text -eq 'n11') 'the limit leaves pinned entries alone'
$s.Add((Clip 'old1'))
Check ($s.History.Count -eq 21 -and $s.History[20].Text -eq 'old1' -and $s.History[20].Pinned) 'copying the same text again keeps the pin'
$s.MoveToEnd($s.History[20])

$png = Clip '' 'Image'; $png.ImageFile = 'a.png'; $png.Hash = 'h'
$b = New-Object Drawing.Bitmap 320, 200; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::SteelBlue); $g.Dispose()
$b.Save("$dir/images/a.png", [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
$gone = Clip '' 'Image'; $gone.ImageFile = 'gone.png'; $gone.Hash = 'g'
$s.Add($gone); $s.Add($png)
Pin $s @($gone, $png) $true
$s.ClearHistory()
Check ($s.History.Count -eq 3 -and (Test-Path "$dir/images/a.png")) 'clearing keeps pinned entries and their pictures'
$s = Store $dir
Check ($s.History.Count -eq 2 -and @($s.History | Where-Object { $_.Pinned }).Count -eq 2) 'a missing picture does not shift the pins of others'
Pin $s $s.History.ToArray() $false
$s.ClearHistory()
Check ($s.History.Count -eq 0 -and -not (Test-Path "$dir/images/a.png")) 'unpinned entries are cleared'

# ---------- the list ----------
$shots = "$PSScriptRoot/../test-shots"
New-Item -ItemType Directory -Force $shots | Out-Null
$appType = $asm.GetType('Pasteboard.PasteboardApp'); $formType = $asm.GetType('Pasteboard.PopupForm')
$app = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($appType)
$appType.GetField('Store').SetValue($app, $s)
$appType.GetField('Settings').SetValue($app, [Activator]::CreateInstance($asm.GetType('Pasteboard.Settings'), [object[]]@([string]$dir)))
$b = New-Object Drawing.Bitmap 320, 200; $g = [Drawing.Graphics]::FromImage($b); $g.Clear([Drawing.Color]::SteelBlue); $g.Dispose()
$b.Save("$dir/images/a.png", [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
$address = Clip 'Kyiv, 1 Khreshchatyk St.' 'Text' 4000; $s.Add($address)
$s.Add((Clip 'https://github.com/DenShysh/CopyTrail' 'Text' 1600))
Pin $s @($png) $false   # it was pinned above
$s.Add($png)
foreach ($i in 1..20) { $s.Add((Clip "Entry number $i with a text that is long enough to be cut off before the time column" 'Text' (100 - 5 * $i))) }
$form = $formType.GetConstructors()[0].Invoke([object[]]@($app))
$form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point 0, 0
$form.Show()
function Call($name, $a) { $m = $formType.GetMethod($name, $any); [void]$m.Invoke($form, [object[]]$a) }
$list = $formType.GetField('list', $any).GetValue($form)
function View { return , $formType.GetField('view', $any).GetValue($form) }
function Shot($name) {
    [Windows.Forms.Application]::DoEvents()
    $b = New-Object Drawing.Bitmap $form.Width, $form.Height
    $form.DrawToBitmap($b, (New-Object Drawing.Rectangle 0, 0, $form.Width, $form.Height))
    $b.Save("$shots/$name.png", [Drawing.Imaging.ImageFormat]::Png); $b.Dispose()
}
function Reload { Call 'Reload' @(, $null) }
Reload
Check ($list.SelectedIndex -eq 22) 'without pins the newest entry is selected'
Shot 'no-pins'
Pin $s @($address, $png) $true
Reload
Check ((View)[0] -eq $address -and (View)[1] -eq $png -and $list.SelectedIndex -eq 22) 'pinned entries come first, the newest one is selected'
$top = $list.ItemRect(0).Y; $row = $list.ItemHeight
Check ($top -eq $list.HeaderHeight -and $list.ItemRect(1).Y -eq $top + $row) 'pinned entries are in view'
Check ($list.ItemRect(22).Bottom -eq $list.ClientSize.Height) 'the rest is scrolled to the newest entry'
Check ($list.IndexFromPoint((New-Object Drawing.Point 50, ($top + 5))) -eq 0) 'a click at the top hits the pinned entry, not the one scrolled under it'
$list.SelectedIndex = 9
Check ($list.ItemRect(9).Y -ge $list.ItemRect(1).Bottom -and $list.ItemRect(0).Y -eq $top) 'scrolling leaves the pinned part in place'
Shot 'pins'
Call 'SetHover' @(9)
Shot 'pins-hover'
$one = [Activator]::CreateInstance($listType); $one.Add($address)
Call 'TogglePin' @(, $one)
Check (-not $address.Pinned -and (View)[1] -eq $address -and $list.SelectedIndex -eq 1) 'an unpinned entry goes back to its day and stays selected'
Call 'ToggleSort' @()
Check ($list.SelectedIndex -eq 1 -and (View)[0] -eq $png) 'newest on top: pinned first, the newest one is selected'
Shot 'pins-newest-first'
Call 'ToggleSort' @()
Pin $s $s.History.GetRange(5, 12).ToArray() $true
Reload
$list.SelectedIndex = 12
$b1 = $list.ItemRect(12).Bottom; $list.SelectedIndex = 22
Check ($b1 -le $list.ClientSize.Height * 0.46 -and $list.ItemRect(22).Bottom -eq $list.ClientSize.Height) 'many pins scroll in their own part'
Shot 'many-pins'
$form.Dispose()
if ($script:failed) { throw "$($script:failed) failed" }
'ALL PASSED'
