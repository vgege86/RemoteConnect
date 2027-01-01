# Abre la versión portable y comprueba que solo escribe junto al programa.
param([Parameter(Mandatory)][string]$Zip)
$ErrorActionPreference = 'Stop'
function Assert($condition, $message) { if (-not $condition) { Write-Output "::error::Portable: $message"; exit 1 } }

$user = "$env:APPDATA\RemoteConnect"
Assert (-not (Test-Path $user)) 'ya había datos del usuario'
$folder = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid())
Expand-Archive $Zip $folder

Assert ((Test-Path "$folder\LICENSE") -and (Test-Path "$folder\THIRD-PARTY-NOTICES.txt")) 'faltan las licencias'

$app = Start-Process "$folder\RemoteConnect.exe" -PassThru
$title = 'RemoteConnect (portable)'
for ($i = 0; $i -lt 60 -and $app.MainWindowTitle -ne $title; $i++) { Start-Sleep 1; $app.Refresh() }
Assert ($app.MainWindowTitle -eq $title) "no abre en modo portable: $($app.MainWindowTitle)"
Assert (Test-Path "$folder\RemoteConnect-datos\lock") 'no usa su carpeta de datos'
Assert (-not (Test-Path $user)) 'escribe en la carpeta del usuario'
$app.Kill()
$app.WaitForExit()
