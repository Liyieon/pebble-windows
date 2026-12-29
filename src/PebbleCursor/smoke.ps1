# Starts the built program on a real desktop, moves the mouse and takes pictures. Used by the build.
param([string]$Exe, [string]$Out)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type 'using System; using System.Runtime.InteropServices; public static class M { [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y); [DllImport("user32.dll")] public static extern void mouse_event(uint f,int x,int y,int d,IntPtr e); [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); }'
New-Item -ItemType Directory -Force $Out | Out-Null
function Shot($name) {
  $b = [Windows.Forms.SystemInformation]::VirtualScreen; $i = New-Object Drawing.Bitmap $b.Width, $b.Height
  $g = [Drawing.Graphics]::FromImage($i); $g.CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size); $i.Save("$Out\$name.png"); $g.Dispose(); $i.Dispose()
}
function Glide($x0, $y0, $x1, $y1, $ms) { $w = [Diagnostics.Stopwatch]::StartNew(); while ($w.ElapsedMilliseconds -lt $ms) { $t = $w.ElapsedMilliseconds / $ms; [M]::SetCursorPos([int]($x0+($x1-$x0)*$t), [int]($y0+($y1-$y0)*$t)) | Out-Null; Start-Sleep -Milliseconds 8 } }
# A pretend transcript, so the Claude states can be seen too.
$proj = "$env:USERPROFILE\.claude\projects\smoke"; New-Item -ItemType Directory -Force $proj | Out-Null
$user = '{"type":"user","sessionId":"smoke","message":{"content":"hi"}}'
[M]::SetCursorPos(500, 400) | Out-Null
$p = Start-Process $Exe -PassThru
Start-Sleep 6; Shot '1-start'
$c0 = (Get-Process -Id $p.Id).TotalProcessorTime.TotalSeconds; Start-Sleep 5; $c1 = (Get-Process -Id $p.Id).TotalProcessorTime.TotalSeconds
"standing: $([math]::Round(($c1-$c0)/5*100,1)) % of one core"
Glide 500 400 200 300 700; Shot '2-walk'
$c0 = (Get-Process -Id $p.Id).TotalProcessorTime.TotalSeconds; for ($i=0; $i -lt 4; $i++) { Glide 200 300 700 500 900; Glide 700 500 200 300 900 }
$c1 = (Get-Process -Id $p.Id).TotalProcessorTime.TotalSeconds; "running: $([math]::Round(($c1-$c0)/7.2*100,1)) % of one core"
Start-Sleep 1; [M]::mouse_event(2,0,0,0,0); Glide 200 300 420 380 500; Shot '3-drag'; [M]::mouse_event(4,0,0,0,0)
Start-Sleep 2; for ($i=0; $i -lt 6; $i++) { [M]::mouse_event(0x800,0,0,-120,0); Start-Sleep -Milliseconds 40 }; Shot '4-scroll'
Set-Content "$proj\s.jsonl" $user; Start-Sleep 3; Shot '5-working'
Set-Content "$proj\s.jsonl" ($user + "`n" + '{"type":"assistant","message":{"stop_reason":"tool_use","content":[{"type":"tool_use","id":"t","name":"AskUserQuestion","input":{}}]}}'); Start-Sleep 3; Shot '6-asking'
Set-Content "$proj\s.jsonl" ($user + "`n" + '{"type":"assistant","message":{"stop_reason":"end_turn","content":[{"type":"text","text":"ok"}]}}'); Start-Sleep -Milliseconds 1700; Shot '7-finished'
Start-Process $Exe -Wait   # a second start must hand over and end
$p.Refresh(); if ($p.HasExited) { throw "PebbleCursor ended with $($p.ExitCode)" }
"memory: $([math]::Round($p.WorkingSet64/1MB)) MB, own $([math]::Round($p.PrivateMemorySize64/1MB)) MB"
Get-Content "$env:APPDATA\PebbleCursor\settings.json"
Stop-Process -Id $p.Id
if (Test-Path "$env:APPDATA\PebbleCursor\error.log") { Get-Content "$env:APPDATA\PebbleCursor\error.log"; throw 'error.log was written' }
