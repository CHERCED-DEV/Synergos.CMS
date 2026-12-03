# Synergos en IIS - el import de uSync, el gemelo de tools/importar-schema.sh del servidor. Ver tools/iis/README.md.
# Con el CMS de IIS apagado (app_offline: dos Umbraco sobre la misma base se matan por MainDom), corre el CMS
# publicado una vez con el import encendido, espera "uSync: Startup Complete", lo para y vuelve a encender el sitio.
#
#   importar.ps1                      el del despliegue: el esquema y SOLO LO NUEVO del contenido (CreateOnly), como
#                                     el servidor con una base adoptada. Lo corre publicar.ps1 despues de desplegar.
#   importar.ps1 -Lote <carpeta>      un lote de nodos que YA existen (D-REL-2): sus .config, con su arbol uSync
#                                     (Content\..., ContentTypes\...), se importan PISANDO lo que hay. Antes, un
#                                     respaldo de la base.
#   importar.ps1 [-Lote <c>] -Ensayo  cualquiera de los dos sobre una COPIA del sitio y de su base (<raiz>\ensayo): el
#                                     sitio real sigue arriba y nada suyo se toca. Dice que cambiaria.
param([string]$Raiz = 'C:\synergos-iis', [string]$Lote = '', [switch]$Ensayo, [switch]$Conservar, [switch]$ConMedios,
      [int]$Espera = 900, [int]$Puerto = 8099)
$ErrorActionPreference = 'Stop'
$plan = Get-Content "$Raiz\config\plan.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$cms = $plan.apps | Where-Object { $_.nombre -eq 'web' }
$Web = $cms.carpeta
if (-not (Test-Path "$Web\$($cms.dll)")) { throw "No hay CMS publicado en $Web" }
$sello = Get-Date -Format 'yyyyMMdd-HHmmss'
$LogDir = "$Raiz\logs\importar"
New-Item -ItemType Directory -Force $LogDir | Out-Null
$Log = "$LogDir\$sello$(if ($Lote) { '-lote' })$(if ($Ensayo) { '-ensayo' }).log"

# Donde corre: el sitio real, o una copia aislada para el ensayo
$Sitio = $Web
if ($Ensayo) {
    $Sitio = "$Raiz\ensayo\web"
    if (Test-Path "$Raiz\ensayo") { Remove-Item "$Raiz\ensayo" -Recurse -Force }
    & robocopy $Web $Sitio /E /XD "$Web\umbraco\Logs" "$Web\umbraco\Data\TEMP" /XF app_offline.htm /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy del ensayo fallo ($LASTEXITCODE)" }
    # La base con la API de respaldo de SQLite: con el sitio vivo, el -wal tiene lo ultimo
    $py = "import sqlite3,sys`ns=sqlite3.connect(sys.argv[1]);d=sqlite3.connect(sys.argv[2])`nwith d: s.backup(d)`nd.close();s.close()"
    $tmp = Join-Path $env:TEMP 'synergos-copiar-base.py'
    Set-Content -Path $tmp -Value $py -Encoding ascii
    Remove-Item "$Sitio\umbraco\Data\Umbraco.sqlite.db*" -Force -ErrorAction SilentlyContinue
    & python $tmp "$Web\umbraco\Data\Umbraco.sqlite.db" "$Sitio\umbraco\Data\Umbraco.sqlite.db"
    if ($LASTEXITCODE) { throw 'La copia de la base del ensayo fallo' }
}

# El lote, dentro del arbol del sitio donde corre (uSync lo lee de su raiz de contenido)
$raizUsync = 'uSync/v9/'
if ($Lote) {
    if (-not (Test-Path $Lote)) { throw "No existe el lote $Lote" }
    $nombre = '_import-' + (Split-Path $Lote -Leaf)
    $destino = "$Sitio\uSync\$nombre"
    if (Test-Path $destino) { Remove-Item $destino -Recurse -Force }
    & robocopy $Lote $destino /E /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy del lote fallo ($LASTEXITCODE)" }
    $raizUsync = "uSync/$nombre/"
    $esperados = @(Get-ChildItem $destino -Recurse -Filter *.config).Count
} else {
    $esperados = @(Get-ChildItem "$Sitio\uSync\v9" -Recurse -Filter *.config | Where-Object { $_.FullName -notmatch '\\(Content|Media)\\' }).Count
}

# Lo mismo que el sitio (su web.config) y el import encendido
$vars = [ordered]@{}
foreach ($p in $cms.env.PSObject.Properties) { $vars[$p.Name] = [string]$p.Value }
$vars['ASPNETCORE_ENVIRONMENT'] = 'Docker'
$vars['DOTNET_gcServer'] = '0'
$vars['ASPNETCORE_URLS'] = "http://127.0.0.1:$Puerto"
$vars['uSync__Settings__RootFolder'] = $raizUsync
$vars['uSync__Settings__ImportAtStartup'] = 'All'
$vars['uSync__Settings__ExportOnSave'] = 'None'
$vars['uSync__Sets__Default__Handlers__ContentHandler__Enabled'] = 'true'
$vars['uSync__Sets__Default__Handlers__MediaHandler__Enabled'] = $(if ($Lote -and -not $ConMedios) { 'false' } else { 'true' })
$vars['uSync__Sets__Default__Handlers__ContentHandler__Settings__CreateOnly'] = $(if ($Lote) { 'false' } else { 'true' })
$vars['uSync__Sets__Default__Handlers__MediaHandler__Settings__CreateOnly'] = $(if ($Lote) { 'false' } else { 'true' })
$vars['uSync__Sets__Default__HandlerDefaults__FailOnMissingParent'] = 'true'
$vars['Umbraco__CMS__Global__DatabaseServerMessenger__TimeBetweenPruneOperations'] = '1.00:00:00'
$vars['Umbraco__CMS__KeepAlive__DisableKeepAliveTask'] = 'true'
$vars['Synergos__SqliteMaintenance__Enabled'] = 'false'
if ($Ensayo) { $vars['Synergos__DataProtection__KeyringPath'] = "$Raiz\ensayo\dpkeys" }

$offline = "$Web\app_offline.htm"
$base = "$Web\umbraco\Data\Umbraco.sqlite.db"
$proc = $null
try {
    if (-not $Ensayo) {
        '<!doctype html><meta charset="utf-8"><title>Synergos</title><p>Synergos se esta actualizando. Vuelve a cargar en un minuto.</p>' | Out-File $offline -Encoding ascii
        Start-Sleep -Seconds 6
        if ($Lote) {
            $respaldo = "$Raiz\datos\respaldos\antes-de-$(Split-Path $Lote -Leaf)-$sello"
            New-Item -ItemType Directory -Force $respaldo | Out-Null
            foreach ($f in 'Umbraco.sqlite.db', 'Umbraco.sqlite.db-wal', 'Umbraco.sqlite.db-shm') {
                if (Test-Path "$Web\umbraco\Data\$f") { Copy-Item "$Web\umbraco\Data\$f" $respaldo }
            }
            Write-Output "respaldo de la base: $respaldo"
        }
    }
    $antes = @{}
    foreach ($k in $vars.Keys) { $antes[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $vars[$k]) }
    try {
        $proc = Start-Process -FilePath 'dotnet' -ArgumentList ".\$($cms.dll)" -WorkingDirectory $Sitio -RedirectStandardOutput $Log `
            -RedirectStandardError "$Log.err" -WindowStyle Hidden -PassThru
    } finally {
        foreach ($k in $antes.Keys) { [Environment]::SetEnvironmentVariable($k, $antes[$k]) }
    }
    $limite = (Get-Date).AddSeconds($Espera)
    $listo = $false
    while (-not $proc.HasExited -and (Get-Date) -lt $limite) {
        if ((Test-Path $Log) -and (Select-String -Path $Log -Pattern 'uSync: Startup Complete' -SimpleMatch -Quiet)) { $listo = $true; break }
        Start-Sleep -Seconds 2
    }
} finally {
    if ($proc -and -not $proc.HasExited) { & taskkill /PID $proc.Id /T /F | Out-Null; Start-Sleep -Seconds 2 }
    if (-not $Ensayo) { Remove-Item $offline -ErrorAction SilentlyContinue }
}

# El sitio vuelve con la cache en frio: hasta que la reconstruye, la portada sirve "No published content"
# (visto el 2026-12-03 tras el lote t93). Se espera a que la portada pinte de verdad, hasta 5 minutos.
if (-not $Ensayo) {
    $listoSitio = $false
    for ($i = 0; $i -lt 60 -and -not $listoSitio; $i++) {
        try {
            $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 60 -Uri "https://$($plan.dominio)/"
            $listoSitio = ($r.StatusCode -eq 200 -and $r.Content -notmatch 'No published content')
        } catch { }
        if (-not $listoSitio) { Start-Sleep -Seconds 5 }
    }
    Write-Output $(if ($listoSitio) { 'el sitio volvio y la portada pinta' } else { 'AVISO: la portada no pinto en 5 minutos; mirar umbraco\Logs' })
}

$resumen = Select-String -Path $Log -Pattern 'uSync Import: \d+ handlers, processed \d+ items, \d+ changes' | Select-Object -Last 1
$errores = @(Select-String -Path $Log -Pattern ' ERR\]').Count
$avisos = @(Select-String -Path $Log -Pattern ' WRN\]')
Write-Output "log: $Log"
if (-not $listo -or -not $resumen) {
    Write-Output 'El import no llego a terminar. Lo ultimo que dijo:'
    Get-Content $Log -Tail 25 | ForEach-Object { "   $_" }
    exit 1
}
Write-Output ("{0}{1}" -f $(if ($Ensayo) { '[ensayo] ' } else { '' }), $resumen.Matches[0].Value)
if ($avisos.Count) {
    Write-Output "$($avisos.Count) avisos (WRN); los primeros:"
    $avisos | Select-Object -First 10 | ForEach-Object { '   ' + $_.Line.Substring(0, [Math]::Min(220, $_.Line.Length)) }
}
$procesados = [int]([regex]::Match($resumen.Matches[0].Value, 'processed (\d+) items').Groups[1].Value)
if ($errores) { Write-Output "El import termino con $errores lineas [ERR]."; exit 1 }
if ($esperados -gt 0 -and $procesados -lt $esperados) { Write-Output "Proceso $procesados de $esperados ficheros .config: se salto algo."; exit 1 }
Write-Output "OK: $procesados items, 0 errores ($esperados ficheros .config)"
if ($Ensayo -and -not $Conservar) { Remove-Item "$Raiz\ensayo" -Recurse -Force -ErrorAction SilentlyContinue }
if ($Ensayo -and $Conservar) { Write-Output "la copia del ensayo queda en $Raiz\ensayo (su base: $Raiz\ensayo\web\umbraco\Data\Umbraco.sqlite.db)" }
