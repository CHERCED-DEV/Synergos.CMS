# Synergos en IIS - preparar la maquina, sin administrador. Idempotente. Ver tools/iis/README.md.
#   1. las carpetas de <raiz>
#   2. la copia limpia de master (<raiz>\fuente\Synergos.CMS): un worktree SIN rama del repo donde
#      vive este script. Publicar siempre sale de ahi, nunca del checkout de nadie.
#   3. los tres comandos de doble clic en <raiz>, que llaman a los scripts de esa copia
#   4. el plan (entorno.py)
#   powershell -File tools\iis\preparar.ps1 [-Raiz C:\synergos-iis]
param([string]$Raiz = 'C:\synergos-iis')
$ErrorActionPreference = 'Stop'
foreach ($d in 'config', 'fuente', 'web', 'servicios', 'datos', 'logs', 'staging') { New-Item -ItemType Directory -Force "$Raiz\$d" | Out-Null }

$Fuente = Join-Path $Raiz 'fuente\Synergos.CMS'
if (-not (Test-Path "$Fuente\compose.prod.yml")) {
    $repo = (& git -C $PSScriptRoot rev-parse --show-toplevel).Trim()
    if ($LASTEXITCODE) { throw "No encuentro el repositorio de $PSScriptRoot" }
    & git -C $repo fetch -q origin
    if ($LASTEXITCODE) { throw 'git fetch fallo' }
    & git -C $repo worktree add --detach $Fuente origin/master
    if ($LASTEXITCODE) { throw "git worktree add fallo en $Fuente" }
}
Write-Output "copia limpia: $Fuente ($((& git -C $Fuente rev-parse --short HEAD).Trim()))"

$herr = "$Fuente\tools\iis"
$comandos = [ordered]@{
    'Synergos-Publicar.cmd'     = @('rem Synergos en IIS: trae master, compila, publica, espera a que todo conteste y aprovisiona.',
                                    "powershell -NoProfile -ExecutionPolicy Bypass -File `"$herr\publicar.ps1`" -Raiz `"$Raiz`" %*",
                                    'pause')
    'Synergos-Estado.cmd'       = @('rem Synergos en IIS: que contesta y con que version.',
                                    "powershell -NoProfile -ExecutionPolicy Bypass -File `"$herr\estado.ps1`" -Raiz `"$Raiz`"",
                                    'pause')
    'Synergos-Instalar-IIS.cmd' = @('rem Synergos en IIS: la configuracion de IIS. Pide administrador; solo hace falta la primera vez o con un servicio nuevo.',
                                    "powershell -NoProfile -Command `"Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File $herr\instalar-iis.ps1 -Raiz $Raiz'`"")
}
foreach ($nombre in $comandos.Keys) {
    Set-Content -Path "$Raiz\$nombre" -Encoding ascii -Value (@('@echo off') + $comandos[$nombre])
    Write-Output "comando: $Raiz\$nombre"
}

& python "$herr\entorno.py" --raiz $Raiz --fuente $Fuente
if ($LASTEXITCODE) { throw 'entorno.py fallo' }
Write-Output ''
Write-Output 'Sigue (ver tools/iis/README.md):'
Write-Output "  1. $Raiz\Synergos-Instalar-IIS.cmd            (una vez; acepta el aviso de Windows)"
Write-Output "  2. copiar-datos.ps1 -Origen <checkout>\Synergos.CMS.Web   (si quieres la base de un CMS de desarrollo)"
Write-Output "  3. $Raiz\Synergos-Publicar.cmd"
