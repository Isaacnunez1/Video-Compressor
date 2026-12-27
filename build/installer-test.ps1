# Installs Leve quietly, compresses a video with the installed copy, updates over a running Leve, and uninstalls.
# Fails on the first thing that isn't as it should be.
param([Parameter(Mandatory)] [string] $Setup, [Parameter(Mandatory)] [string] $Video, [Parameter(Mandatory)] [string] $Play)
$ErrorActionPreference = 'Stop'
$app = "$env:LOCALAPPDATA\Programs\Leve"

function Run($exe, $arguments, $seconds) {
  $p = Start-Process $exe -ArgumentList $arguments -PassThru
  $null = $p.Handle   # keeps the exit code readable
  if (-not $p.WaitForExit($seconds * 1000)) { Stop-Process -Id $p.Id -Force; throw "$exe took longer than $seconds seconds." }
  if ($p.ExitCode -ne 0) { throw "$exe ended with code $($p.ExitCode)." }
}
function Await($what, $test) {
  foreach ($i in 1..60) { if (& $test) { Write-Host "OK: $what"; return }; Start-Sleep -Milliseconds 500 }
  throw "Not so after 30 seconds: $what"
}
$quiet = '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'

Run $Setup $quiet 180
foreach ($f in "$app\Leve.exe", "$app\ffmpeg.exe", "$app\ffprobe.exe", "$app\silero_vad.onnx", "$app\NOTICES.txt", "$app\ffmpeg-LICENSE.txt",
  "$([Environment]::GetFolderPath('Programs'))\Leve.lnk", "$([Environment]::GetFolderPath('Desktop'))\Leve.lnk") {
  if (-not (Test-Path $f)) { throw "Missing after installing: $f" }
}
Write-Host 'OK: installed, with its shortcuts'

$result = Join-Path $env:RUNNER_TEMP 'installed-check.txt'
try { Run "$app\Leve.exe" @('--check', "`"$Video`"", "`"$env:RUNNER_TEMP\installed-pictures`"", "`"$result`"", "`"$Play`"") 540 }
finally { if (Test-Path $result) { Get-Content $result } }

$old = Start-Process "$app\Leve.exe" -PassThru
Await 'Leve opens a window' { $old.Refresh(); $old.MainWindowHandle -ne 0 }
Run $Setup ($quiet + '/REOPEN=1') 180
Await 'the update closed the old copy and opened the new one' { $old.HasExited -and (Get-Process Leve -ErrorAction SilentlyContinue) }
# Asked again each time: it may only just be opening its window.
Await 'Leve closes when asked' { Get-Process Leve -ErrorAction SilentlyContinue | ForEach-Object { $null = $_.CloseMainWindow() }; -not (Get-Process Leve -ErrorAction SilentlyContinue) }

Run "$app\unins000.exe" $quiet 120
Await 'uninstalling leaves nothing behind' { -not (Test-Path $app) }
