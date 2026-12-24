# claude-control.ps1 - background computer use for Windows (UI Automation). Thin wrapper around
# claude-control.exe, which is built from control.cs by the C# compiler that ships with Windows.
# Copyright (c) 2026 Kanishk Thakar. MIT License - https://github.com/KanishkThakar/claude-cursor
#
#   claude-control windows | ui --app APP | find --app APP --name X | click REF | type REF TEXT [--append]
#   claude-control read [REF] | focus REF | shot | clickat X Y | browser ... | help
$ErrorActionPreference = 'Stop'
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
$Exe = Join-Path $Here 'claude-control.exe'; $Src = 'control.cs', 'pixels.cs', 'browser.cs' | ForEach-Object { Join-Path $Here $_ }
if (-not (Test-Path $Exe) -or ($Src | Where-Object { (Test-Path $_) -and (Get-Item $_).LastWriteTime -gt (Get-Item $Exe).LastWriteTime })) {
  $csc = $null
  foreach ($fw in 'Framework64', 'Framework') { $c = Join-Path $env:WINDIR "Microsoft.NET\$fw\v4.0.30319\csc.exe"; if (Test-Path $c) { $csc = $c; break } }
  if (-not $csc) { throw 'csc.exe (.NET Framework 4) not found' }
  $out = & $csc /nologo /optimize+ /target:exe "/out:$Exe" /r:System.Web.Extensions.dll /r:System.Drawing.dll $Src 2>&1
  if ($LASTEXITCODE -ne 0) { $out; throw 'build failed (claude-control)' }
}
[Console]::OutputEncoding = [Text.Encoding]::UTF8
# PowerShell 5 drops quotes inside arguments to programs, so escape them.
$a = @($args | ForEach-Object { "$_" -replace '(\\*)"', '$1$1\"' })
try { & $Exe @a } catch {
  if ("$_" -notmatch 'Application Control|4551') { throw }
  'Windows blocked this program: Smart App Control (or a company policy) only allows signed or well-known apps,'
  'and claude-cursor is built on your PC without a signature. It cannot run here until a signed release exists.'
  'Smart App Control is under Windows Security > App & browser control; whether to change it is your decision.'
  exit 3
}
exit $LASTEXITCODE
