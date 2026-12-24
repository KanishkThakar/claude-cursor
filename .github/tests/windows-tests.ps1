# Real end-to-end tests for claude-control on Windows:  windows-tests.ps1 desktop | browser | install
# (install changes the PATH and skills of the current user, then uninstalls: meant for CI)
# Every check also has to leave the user's pointer and foreground window alone.
param([string]$Suite = 'desktop')
$ErrorActionPreference = 'Stop'
$W = (Resolve-Path (Join-Path $PSScriptRoot '..\..\windows')).Path
$CTL = Join-Path $W 'claude-control.exe'; $CUR = Join-Path $W 'claude-cursor.ps1'
$script:fails = 0
Add-Type -ReferencedAssemblies System.Drawing @"
using System; using System.Runtime.InteropServices;
public static class U {
  [StructLayout(LayoutKind.Sequential)] public struct P { public int X, Y; }
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out P p);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
  public static string Front() { var s = new System.Text.StringBuilder(200); IntPtr h = GetForegroundWindow(); GetWindowText(h, s, 200); return h + " " + s; }
  [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint c);
  [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int p);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  // Process ids of the visible windows above h, nearest first.
  public static string Above(IntPtr h) { string s = ""; while ((h = GetWindow(h, 3)) != IntPtr.Zero) { if (!IsWindowVisible(h)) continue; int p; GetWindowThreadProcessId(h, out p); s += p + " "; } return s; }
  public static string State() { P p; GetCursorPos(out p); return p.X + "," + p.Y + " fg=" + GetForegroundWindow(); }
}
"@
function C { $ErrorActionPreference = 'Continue'; $a = @($args | ForEach-Object { "$_" -replace '(\\*)"', '$1$1\"' }); $o = (& $CTL @a 2>&1 | Out-String).Trim(); $script:code = $LASTEXITCODE; $o }
$script:front = $null
# Also reports the first check after which another window was in front.
function Check($name, $ok, $info) { $f = [U]::Front(); if ($script:front -and $f -ne $script:front) { "  note  foreground changed during '$name': $($script:front) -> $f"; $script:front = $f }; $info = "$info" -replace "\s*[\r\n]+\s*", " / "; if ($ok) { "  ok    $name" } else { $script:fails++; "  FAIL  $name`n        got: $info" } }
function Ref($text, $pattern) { foreach ($l in ($text -split "`r?`n")) { if ($l -match "^([eb]\d+)\s+$pattern") { return $Matches[1] } }; throw "no element matching $pattern in:`n$text" }
function Pixel($file, $x, $y) { $b = New-Object Drawing.Bitmap $file; $c = $b.GetPixel($x, $y); $b.Dispose(); "$($c.R),$($c.G),$($c.B)" }
# Centre of the orange square in a screenshot, found from the picture alone.
function Square($file) {
  $b = New-Object Drawing.Bitmap $file; $xs = @(); $ys = @()
  for ($y = 0; $y -lt $b.Height; $y += 4) { for ($x = 0; $x -lt $b.Width; $x += 4) { $c = $b.GetPixel($x, $y); if ($c.R -gt 240 -and [Math]::Abs($c.G - 128) -lt 12 -and $c.B -lt 20) { $xs += $x; $ys += $y } } }
  $b.Dispose(); if (-not $xs) { throw 'square not in screenshot' }
  ($xs | Measure-Object -Average).Average; ($ys | Measure-Object -Average).Average
}
Add-Type -AssemblyName System.Drawing

function Desktop {
  $tgt = Join-Path $env:TEMP 'cc-target.exe'
  & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/out:$tgt" /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $PSScriptRoot 'target.cs')
  $a = Start-Process $tgt 'AlphaWin', 60, 60 -PassThru; $b = Start-Process $tgt 'BetaWin', 600, 60 -PassThru
  Start-Sleep 1; $cover = Start-Process $tgt 'CoverWin', 50, 50 -PassThru; Start-Sleep 2   # covers AlphaWin
  try {
    [U]::SetForegroundWindow($cover.MainWindowHandle) | Out-Null; Start-Sleep -Milliseconds 300
    $before = [U]::State(); $script:front = [U]::Front()
    $u = C ui --app AlphaWin --session one; $v = C ui --app BetaWin --session two
    $r = C click (Ref $u 'Button\s+"Save"') --session one
    Check 'sessions: click goes to its own window' ((C read --app AlphaWin) -match 'saved' -and (C read --app BetaWin) -notmatch 'saved') $r
    C type (Ref $v 'Edit') 'she said "hi" & left' --session two | Out-Null
    Check 'type keeps quotes and symbols' ((C read --app BetaWin) -match 'she said "hi" & left') (C read --app BetaWin)

    $s = (C shot --app AlphaWin --session one) -split "`r?`n"; $xy = Square $s[0]
    Check 'shot sees a covered window' ((Pixel $s[0] $xy[0] $xy[1]) -eq '255,128,0') $s
    $r = C clickat $xy[0] $xy[1] --session one
    Check 'clickat reaches a custom-drawn area' ((C read --app AlphaWin) -match 'Left square (9\d|10\d),(5\d|6\d)') "$r / $(C read --app AlphaWin)"
    C clickat $xy[0] $xy[1] --right --session one | Out-Null
    Check 'right click' ((C read --app AlphaWin) -match 'Right square') (C read --app AlphaWin)
    Check 'a click on a covered spot carries a warning' ($r -match 'covers that spot') $r
    $s = (C shot --app BetaWin --session two) -split "`r?`n"; $q = Square $s[0]; C clickat $q[0] $q[1] --double --session two | Out-Null
    Check 'double click' ((C read --app BetaWin) -match 'double square') (C read --app BetaWin)

    $box = (C find --app AlphaWin --type Edit --session one); $null = $box -match '@(-?\d+),(-?\d+) (\d+)x(\d+)'; $bx = [int]$Matches[1] + 20; $by = [int]$Matches[2] + 8
    $win = (C windows) -split "`r?`n" | Where-Object { $_ -match 'AlphaWin' }; $null = $win -match '" (-?\d+),(-?\d+) '; $px = $bx - [int]$Matches[1]; $py = $by - [int]$Matches[2]
    C clickat $px $py --session one | Out-Null; C text 'typed in back' --session one | Out-Null; Start-Sleep -Milliseconds 300
    Check 'text reaches a background field' ((C read --app AlphaWin) -match 'typed in back') (C read --app AlphaWin)
    C key Enter --session one | Out-Null; Start-Sleep -Milliseconds 200
    Check 'key Enter' ((C read --app AlphaWin) -match 'enter') (C read --app AlphaWin)
    Check 'key combinations are refused, not faked' ((C key Ctrl+S --session one) -match "can't be sent") ''

    $l = C find --app AlphaWin --type List --session one; $r = C scroll (Ref $l 'List') down --session one
    Check 'scroll a list' ($code -eq 0) $r
    Check 'wait finds' ((C wait --app AlphaWin --name Save --timeout 3) -eq 'found') ''
    Check 'wait times out' ((C wait --app AlphaWin --name Nope --timeout 1) -match 'timed out' -and $code -eq 1) ''
    Check 'clickat outside the picture is refused' ((C clickat 9000 5 --session one) -match 'outside') ''

    C log on --session one | Out-Null
    C type (Ref (C ui --app AlphaWin --session one) 'Edit') 'private words' --session one | Out-Null
    $log = C log --session one
    Check 'log records the action, not the text' ($log -match 'type.*13 chars.*ok' -and $log -notmatch 'private') $log

    $u = C ui --app AlphaWin --session one; C click (Ref $u 'Button\s+"Save"') --session one --cursor | Out-Null
    $v = C ui --app BetaWin --session two; C click (Ref $v 'Button\s+"Save"') --session two --cursor | Out-Null
    Check 'cursors started' $true ''
    $g = @(Get-Process claude-ghost -ErrorAction SilentlyContinue).Count; $r = C sessions
    Check 'two Claude cursors at once, one per session' ($g -eq 2 -and ([regex]::Matches($r, 'cursor:on')).Count -eq 2) "$g $r"
    $g1 = (Get-Content "$env:LOCALAPPDATA\claude-ghost\sessions\one\pid" -Raw).Trim(); $z = [U]::Above($a.MainWindowHandle)
    Check 'cursor sits on its window, below the window covering it' ($z -match "^$g1 " -and $z -match " $($cover.Id) ") "$g1 / $($cover.Id) in $z"
    & $CUR attach --app CoverWin --session one | Out-Null; Start-Sleep -Milliseconds 400
    Check 'attaching to the window in use does not take its focus' ([U]::Front() -like '*CoverWin' -and [U]::Above($cover.MainWindowHandle) -match "^$g1 ") "$([U]::Front()) $([U]::Above($cover.MainWindowHandle))"
    [U]::SetForegroundWindow($b.MainWindowHandle) | Out-Null; [U]::SetForegroundWindow($cover.MainWindowHandle) | Out-Null; Start-Sleep -Milliseconds 300
    Check 'cursor stays on its window after switching' ([U]::Above($cover.MainWindowHandle) -match "^$g1 ") ([U]::Above($cover.MainWindowHandle))
    & $CUR stop --session one | Out-Null
    Check 'stop ends only its own cursor' (@(Get-Process claude-ghost -ErrorAction SilentlyContinue).Count -eq 1) ''
    & $CUR stop --session two | Out-Null
    Check 'pointer and foreground window never changed' ([U]::State() -eq $before) "$before -> $([U]::State())"

    [U]::ShowWindow($b.MainWindowHandle, 6) | Out-Null; Start-Sleep -Milliseconds 500; $before = [U]::State(); $script:front = [U]::Front()
    Check 'minimised window is explained' ((C shot --app BetaWin) -match 'minimised|no visible') ''
    $s = (C shot --window $b.MainWindowHandle --restore) -split "`r?`n"; $xy = Square $s[0]
    Check 'shot --restore keeps focus where it was' ([U]::State() -eq $before) "$before -> $([U]::State())"
  } finally { $a, $b, $cover | Stop-Process -ErrorAction SilentlyContinue }
}

function BrowserSuite {
  $url = ([Uri](Join-Path $PSScriptRoot 'page.html')).AbsoluteUri
  $r = C browser open $url --profile p1 --tab t1; Check 'opens without an extension' ($code -eq 0 -and $r -match 'Test page') $r
  $r = C browser new $url --profile p1 --tab t2; Check 'second tab' ($code -eq 0) $r
  $r = C browser new $url --profile p1 --tab t3 --new-window; Check 'third tab, own window' ($code -eq 0) $r
  $r = C browser open $url --profile p2 --tab t1; Check 'second browser' ($code -eq 0) $r
  try {
    Start-Sleep 1
    $np = Start-Process notepad -PassThru; Start-Sleep 2; [U]::SetForegroundWindow($np.MainWindowHandle) | Out-Null; Start-Sleep -Milliseconds 300
    $before = [U]::State(); $script:front = [U]::Front()
    $r = C browser tabs --profile p1; Check 'tabs are listed by name' ($r -match 't1' -and $r -match 't2' -and $r -match 't3') $r

    # Four sessions at the same time: three tabs of one browser plus a second browser.
    $jobs = foreach ($j in @(@('p1', 't1'), @('p1', 't2'), @('p1', 't3'), @('p2', 't1'))) {
      Start-Job -ArgumentList $CTL, $j[0], $j[1] -ScriptBlock { param($ctl, $p, $t)
        $o = @('--profile', $p, '--tab', $t, '--session', "job-$p-$t"); $ErrorActionPreference = 'Continue'
        foreach ($i in 1..4) {
          $s = & $ctl browser snap @o; $f = @{}; foreach ($l in $s) { if ($l -match '^(b\d+)\s+(textbox|button)\s+"(Name|Send)"') { $f[$Matches[3]] = $Matches[1] } }
          & $ctl browser type $f.Name "$p$t-$i" @o | Out-Null; & $ctl browser click $f.Send @o | Out-Null
          $r = & $ctl browser read @o; if (-not ("$r" -match "sent $p$t-$i")) { "wrong text in round $i of $p/${t}: $r"; return }
        }
        'good' } }
    $sw = [Diagnostics.Stopwatch]::StartNew(); Wait-Job $jobs -Timeout 90 | Out-Null
    $res = $jobs | ForEach-Object { "$(Receive-Job $_)" }; $jobs | Remove-Job -Force
    Check "4 sessions in parallel, no mix-ups ($([int]$sw.Elapsed.TotalSeconds)s)" (@($res | Where-Object { $_ -eq 'good' }).Count -eq 4) ($res -join ' | ')

    $o = @('--profile', 'p1', '--tab', 't1'); $s = C browser snap @o
    $r = C browser type (Ref $s 'textbox\s+"Secret"') 'hunter' @o; Check 'password text is not printed' ($r -match '6 characters' -and $r -notmatch 'hunter') $r
    $r = C browser type (Ref $s '\w+\s+"Size"') 'Large' @o; Check 'dropdown' ((C browser eval 'document.getElementById(`size`).value' @o) -eq '"l"') $r
    C browser click (Ref $s 'checkbox') @o | Out-Null; Check 'checkbox' ((C browser eval 'document.getElementById(`ok`).checked' @o) -eq 'true') ''
    C browser type (Ref $s 'textbox\s+"Note"') 'new note' @o | Out-Null; Check 'rich text field is replaced' ((C browser eval 'document.getElementById(`note`).innerText' @o) -eq '"new note"') (C browser eval 'document.getElementById(`note`).innerText' @o)
    C browser type (Ref $s 'textbox\s+"Name"') 'x' --submit @o | Out-Null; Check 'Enter key' ((C browser read @o) -match 'enter key') ''
    C browser upload (Ref $s '\w+\s+"File') (Join-Path $PSScriptRoot 'page.html') @o | Out-Null; Check 'file upload without a dialog' ((C browser eval 'document.getElementById(`file`).files[0].name' @o) -eq '"page.html"') ''
    $r = C browser click (Ref $s 'button\s+"Ask"') @o; Check 'confirm is cancelled and reported' ($r -match 'cancelled a confirm' -and (C browser read @o) -match 'confirm false') $r
    C browser click (Ref $s 'button\s+"Ask"') --accept-dialog @o | Out-Null; Check 'confirm can be accepted' ((C browser read @o) -match 'confirm true') ''
    C browser click (Ref $s 'button\s+"Inner"') @o | Out-Null; Check 'button inside a frame' ((C browser snap @o) -match 'Inner done') ''
    C browser click (Ref $s 'button\s+"Later"') @o | Out-Null; Check 'wait for text' ((C browser wait 'late text' --timeout 5 @o) -eq 'found') ''
    C browser click (Ref $s 'button\s+"Far') @o | Out-Null; Check 'scrolls to a far element' ((C browser read @o) -match 'far') ''
    C browser key Home @o | Out-Null; C browser eval 'scrollTo(0,0)' @o | Out-Null
    $f = (C browser shot @o) -split "`r?`n"; $box = (C browser eval '(()=>{const r=document.getElementById(`canvas`).getBoundingClientRect();return Math.round(r.x+50)+` `+Math.round(r.y+40)+` `+document.documentElement.clientWidth})()' @o).Trim('"') -split ' '
    $img = New-Object Drawing.Bitmap $f[0]; $k = $img.Width / [int]$box[2]; $img.Dispose(); $cx = [int]([int]$box[0] * $k); $cy = [int]([int]$box[1] * $k)
    Check 'screenshot of a background tab' ((Pixel $f[0] $cx $cy) -eq '204,102,0') (Pixel $f[0] $cx $cy)
    C browser click $cx $cy @o | Out-Null; $r = C browser read @o; Check 'click from the screenshot, as a real event' ($r -match 'canvas trusted (49|50|51),(39|40|41)') $r
    C browser click (Ref $s 'button\s+"Show cover') @o | Out-Null; $r = C browser click (Ref $s 'button\s+"Send"') @o; Check 'covered element is refused' ($r -match 'covered by: div Cookie' -and $code -eq 1) $r
    C browser reload @o | Out-Null; $r = C browser click (Ref $s 'button\s+"Send"') @o; Check 'old refs are refused after a reload' ($r -match 'run snap again') $r

    $n1 = [int](C browser eval '+document.body.dataset.ticks' @o); Start-Sleep 2; $n2 = [int](C browser eval '+document.body.dataset.ticks' @o)
    Check 'background tab runs at full speed' (($n2 - $n1) -ge 15) "$n1 -> $n2"
    $w = @('--profile', 'p1', '--tab', 't3', '--session', 'vis', '--cursor'); $s = C browser snap @w; $r = C browser click (Ref $s 'button\s+"Send"') @w
    Check 'Claude cursor shows over the page' ((C sessions) -match 'vis\s+cursor:on') $r
    & $CUR stop --session vis | Out-Null
    Check 'pointer and foreground window never changed' ([U]::State() -eq $before) "$before -> $([U]::State())"
    $r = C browser open $url --profile p3 --headless; Check 'headless browser' ($code -eq 0) $r
    Check 'a browser that is not open is explained' ((C browser snap --profile nope) -match "isn't open") ''
  } finally { foreach ($p in 'p1', 'p2', 'p3') { C browser close --profile $p | Out-Null }; if ($np) { Stop-Process $np -ErrorAction SilentlyContinue } }
}

function Install {
  $dest = Join-Path $env:LOCALAPPDATA 'Programs\ClaudeCursor'; $skill = Join-Path $env:USERPROFILE '.claude\skills\computer-control'
  & (Join-Path $W 'install.ps1') -NoDemo *> $null
  foreach ($f in 'claude-ghost.exe', 'claude-control.exe', 'browser.cs', 'pixels.cs') { Check "installed $f" ((Test-Path "$dest\$f") -and (Test-Path "$skill\scripts\$f")) '' }
  $env:Path = "$dest;$env:Path"; $r = (& claude-control.cmd doctor | Out-String)
  Check 'doctor' ($r -match 'on PATH:\s+yes' -and $r -match 'UI Automation:\s+ok' -and $r -match 'Chrome:\s+C:') $r
  $page = ([Uri](Join-Path $PSScriptRoot 'page.html')).AbsoluteUri
  & claude-control.cmd browser open $page --headless --profile inst | Out-Null
  $r = (& (Join-Path $dest 'claude-control.ps1') browser eval '"a b" + "c"' --profile inst | Out-String).Trim()
  Check 'quotes survive the PowerShell wrapper' ($r -eq '"a bc"') $r
  $bash = 'C:\Program Files\Git\bin\bash.exe'; $r = (& $bash -c "'$($dest -replace '\\', '/')/claude-control' browser eval 'document.title + 1' --profile inst" | Out-String).Trim()
  Check 'Git Bash wrapper' ($r -eq '"Test page1"') $r
  & claude-control.cmd browser close --profile inst | Out-Null
  $np = Start-Process notepad -PassThru; Start-Sleep 2; $script:front = [U]::Front()
  $r = & claude-cursor.cmd start --app notepad --session smoke; $s = & claude-cursor.cmd status --session smoke
  Check 'claude-cursor start' ("$s" -match '^running') "$r $s"
  & claude-cursor.cmd demo --session smoke | Out-Null; & claude-cursor.cmd stop --session smoke | Out-Null
  Check 'cursor start, demo and stop leave the foreground alone' ([U]::Front() -eq $script:front) ([U]::Front()); Stop-Process $np -ErrorAction SilentlyContinue
  & (Join-Path $W 'install.ps1') -Uninstall *> $null
  Check 'uninstall removes everything' (-not (Test-Path $dest) -and -not (Test-Path $skill)) ''
}

"== $Suite"
if ($Suite -eq 'browser') { BrowserSuite } elseif ($Suite -eq 'install') { Install } else { Desktop }
if ($script:fails) { "$($script:fails) check(s) failed"; exit 1 }
'all checks passed'
