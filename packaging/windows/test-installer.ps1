# Instala, actualiza y desinstala de verdad: solo para un equipo desechable.
param([Parameter(Mandatory)][string]$Setup)
$ErrorActionPreference = 'Stop'

$folder = "$env:LOCALAPPDATA\Programs\RemoteConnect"
$exe = "$folder\RemoteConnect.exe"
$shortcut = "$([Environment]::GetFolderPath('Programs'))\RemoteConnect.lnk"
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\RemoteConnect'

function Assert($condition, $message) { if (-not $condition) { Write-Output "::error::Instalador: $message"; exit 1 } }
function Install { (Start-Process $Setup '/S' -Wait -PassThru).ExitCode }

Assert ((Install) -eq 0) 'no se instala'
Assert ((Test-Path $exe) -and (Test-Path $shortcut)) 'faltan el programa o el acceso directo'
Assert ((Test-Path "$folder\LICENSE.txt") -and (Test-Path "$folder\THIRD-PARTY-NOTICES.txt")) 'faltan las licencias'
Assert ($Setup -like "*-$((Get-ItemProperty $key).DisplayVersion)-setup.exe") 'la versión registrada no coincide'

$app = Start-Process $exe -PassThru
for ($i = 0; $i -lt 60 -and $app.MainWindowTitle -ne 'RemoteConnect'; $i++) { Start-Sleep 1; $app.Refresh() }
Assert ($app.MainWindowTitle -eq 'RemoteConnect') 'el programa instalado no abre su ventana'
Assert ((Install) -eq 2) 'debería negarse a actualizar con el programa abierto'
Assert (-not $app.HasExited) 'ha cerrado el programa'

$data = "$env:APPDATA\RemoteConnect"
$app.CloseMainWindow() | Out-Null
Assert ($app.WaitForExit(15000)) 'el programa no se cierra'
Assert ((Install) -eq 0) 'no se actualiza'

# Con _? no se copia a otra carpeta para borrarse a sí mismo, y se puede esperar a que termine.
$uninstall = Start-Process "$folder\uninstall.exe" "/S _?=$folder" -Wait -PassThru
Assert ($uninstall.ExitCode -eq 0) 'no se desinstala'
Assert (-not ((Test-Path $exe) -or (Test-Path "$folder\*.txt") -or (Test-Path $shortcut) -or (Test-Path $key))) 'quedan restos al desinstalar'
Assert (Test-Path $data) 'se han borrado los datos del usuario'
