# Synergos en IIS - publicar. NO pide administrador. Ver tools/iis/README.md.
# Lo mismo que el despliegue del servidor, en esta maquina:
#   1. trae master a la copia limpia (<raiz>\fuente\Synergos.CMS; nunca el checkout de nadie)
#   2. arma el plan desde compose.prod.yml (entorno.py)
#   3. compila y publica en Release (<raiz>\staging\<app>)
#   4. por aplicacion: app_offline -> copia -> web.config -> quita app_offline
#   4b. con el CMS: el import de uSync del despliegue (importar.ps1): el esquema y SOLO LO NUEVO del contenido
#   5. espera a que cada una conteste
#   6. aprovisiona (tools/provisionar.sh), como el servidor tras desplegar
# Los datos NO se tocan: la base, los logs, App_Data y los medios del CMS, y datos\<servicio>. Lo que el import
# trae al contenido es solo lo que no existe (CreateOnly); un nodo que ya existe cambia con un lote (importar.ps1 -Lote).
#   powershell -File publicar.ps1                      todo, desde origin/master
#   powershell -File publicar.ps1 -Solo web            solo el CMS
#   powershell -File publicar.ps1 -Ref <sha>           otro commit
param([string]$Raiz = 'C:\synergos-iis', [string]$Ref = 'origin/master', [string[]]$Solo = @(),
      [switch]$SinCompilar, [switch]$SinActualizar, [switch]$SinImportar)
$ErrorActionPreference = 'Stop'
$Fuente = Join-Path $Raiz 'fuente\Synergos.CMS'
$Staging = Join-Path $Raiz 'staging'
if (-not (Test-Path "$Fuente\compose.prod.yml")) { throw "No hay copia limpia en $Fuente. Corre antes tools\iis\preparar.ps1." }
$sello = Get-Date -Format 'yyyyMMdd-HHmmss'
$LogDir = "$Raiz\logs\publicar"
New-Item -ItemType Directory -Force $LogDir | Out-Null
$Log = "$LogDir\$sello.log"
function Say([string]$m) { $l = "[$(Get-Date -Format HH:mm:ss)] $m"; Write-Output $l; Add-Content -Path $Log -Value $l }

# 1. La fuente
if (-not $SinActualizar) {
    & git -C $Fuente fetch -q origin
    if ($LASTEXITCODE) { throw 'git fetch fallo' }
    & git -C $Fuente checkout -q --detach $Ref
    if ($LASTEXITCODE) { throw "git checkout $Ref fallo" }
}
$sha = (& git -C $Fuente rev-parse --short HEAD).Trim()
Say "fuente en $sha - $((& git -C $Fuente log -1 --format=%s).Trim())"

# 2. El plan
& python "$Fuente\tools\iis\entorno.py" --raiz $Raiz --fuente $Fuente
if ($LASTEXITCODE) { throw 'entorno.py fallo' }
$plan = Get-Content "$Raiz\config\plan.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$apps = @($plan.apps | Where-Object { $Solo.Count -eq 0 -or $Solo -contains $_.nombre })
if ($apps.Count -eq 0) { throw "Nada que publicar con -Solo $($Solo -join ',')" }

# 3. Compilar y publicar
if (-not $SinCompilar) {
    foreach ($app in $apps) {
        $dest = "$Staging\$($app.nombre)"
        if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
        $buildLog = "$LogDir\$sello-$($app.nombre).build.log"
        Say "compilando $($app.nombre)"
        & dotnet publish $app.proyecto -c Release -o $dest --nologo *> $buildLog
        if ($LASTEXITCODE) { throw "dotnet publish fallo en $($app.nombre): $buildLog" }
        if ($app.nombre -eq 'web') {
            # Lo que el Dockerfile copia aparte porque publish no lo lleva
            $web = "$Fuente\Synergos.CMS.Web"
            foreach ($d in 'uSync\v9', 'App_Plugins', 'wwwroot\media') {
                & robocopy "$web\$d" "$dest\$d" /E /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
                if ($LASTEXITCODE -ge 8) { throw "robocopy $d fallo ($LASTEXITCODE)" }
            }
        }
    }
}

function New-WebConfig($app) {
    $env = [ordered]@{}
    foreach ($p in $app.env.PSObject.Properties) { $env[$p.Name] = [string]$p.Value }
    if ($app.nombre -eq 'web') { $env['ASPNETCORE_ENVIRONMENT'] = 'Docker'; $env['DOTNET_gcServer'] = '0' }
    $env['SYNERGOS_BUILD_SHA'] = $sha
    $lineas = foreach ($k in $env.Keys) {
        '          <environmentVariable name="{0}" value="{1}" />' -f [Security.SecurityElement]::Escape($k), [Security.SecurityElement]::Escape($env[$k])
    }
    $stdout = "$Raiz\logs\$($app.nombre)\stdout"
    return @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <location path="." inheritInChildApplications="false">
    <system.webServer>
      <handlers>
        <add name="aspNetCore" path="*" verb="*" modules="AspNetCoreModuleV2" resourceType="Unspecified" />
      </handlers>
      <aspNetCore processPath="dotnet" arguments=".\$($app.dll)" stdoutLogEnabled="true" stdoutLogFile="$stdout" hostingModel="inprocess">
        <environmentVariables>
$($lineas -join "`r`n")
        </environmentVariables>
      </aspNetCore>
      <security>
        <requestFiltering>
          <requestLimits maxAllowedContentLength="104857600" />
        </requestFiltering>
      </security>
    </system.webServer>
  </location>
</configuration>
"@
}

# 4. Desplegar
foreach ($app in $apps) {
    $src = "$Staging\$($app.nombre)"
    $dst = $app.carpeta
    if (-not (Test-Path "$src\$($app.dll)")) { throw "No hay compilado de $($app.nombre) en $src" }
    New-Item -ItemType Directory -Force $dst, "$Raiz\logs\$($app.nombre)" | Out-Null
    $offline = "$dst\app_offline.htm"
    if (Test-Path "$dst\$($app.dll)") {
        '<!doctype html><meta charset="utf-8"><title>Synergos</title><p>Synergos se esta actualizando. Vuelve a cargar en un minuto.</p>' | Out-File $offline -Encoding ascii
        Start-Sleep -Seconds 4
    }
    $excluir = @()
    if ($app.nombre -eq 'web') {
        # 'umbraco' ENTERA y no sus hijas: la publicacion no trae esa carpeta, y robocopy borra una
        # carpeta EXTRA completa sin mirar las exclusiones de adentro (asi se fue la base el 2026-12-02).
        foreach ($d in 'umbraco', 'App_Data', 'wwwroot\media') { $excluir += "$src\$d"; $excluir += "$dst\$d" }
    }
    $robo = @($src, $dst, '/MIR', '/XF', 'web.config', 'app_offline.htm', '/R:10', '/W:2', '/NFL', '/NDL', '/NJH', '/NJS', '/NP')
    if ($excluir.Count) { $robo += '/XD'; $robo += $excluir }
    & robocopy @robo | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy fallo en $($app.nombre) ($LASTEXITCODE)" }
    if ($app.nombre -eq 'web') {
        # Como el volumen del servidor: solo entra lo que no existe; nunca se pisa lo que ya hay
        foreach ($d in 'wwwroot\media', 'App_Data') {
            if (Test-Path "$src\$d") {
                & robocopy "$src\$d" "$dst\$d" /E /XC /XN /XO /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
                if ($LASTEXITCODE -ge 8) { throw "robocopy $d fallo ($LASTEXITCODE)" }
            }
        }
        foreach ($d in 'umbraco\Data', 'umbraco\Logs', 'umbraco\mediacache', 'App_Data', 'wwwroot\media') { New-Item -ItemType Directory -Force "$dst\$d" | Out-Null }
    }
    if ($app.datos) { New-Item -ItemType Directory -Force $app.datos | Out-Null }
    [IO.File]::WriteAllText("$dst\web.config", (New-WebConfig $app), (New-Object Text.UTF8Encoding($false)))
    Remove-Item $offline -ErrorAction SilentlyContinue
    Say "desplegado $($app.nombre)"
}

# 4b. El import del despliegue, como importar-schema.sh en el servidor
if (-not $SinImportar -and ($apps | Where-Object { $_.nombre -eq 'web' })) {
    Say 'importando el esquema y lo nuevo del contenido (importar.ps1)'
    & powershell -NoProfile -ExecutionPolicy Bypass -File "$Fuente\tools\iis\importar.ps1" -Raiz $Raiz | ForEach-Object { Say "   $_" }
    if ($LASTEXITCODE) { throw "El import del despliegue fallo: ver $Raiz\logs\importar" }
}

# 5. Que cada una conteste
$fallos = 0
foreach ($app in $apps) {
    $ok = $false; $detalle = ''
    for ($i = 0; $i -lt 120 -and -not $ok; $i++) {
        try {
            $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 30 -Uri $app.salud
            $ok = ($r.StatusCode -eq 200); $detalle = "$($r.StatusCode)"
        } catch {
            $detalle = $_.Exception.Message
            Start-Sleep -Seconds 2
        }
    }
    if (-not $ok) { $fallos++ }
    Say ("{0,-18} {1}  {2}" -f $app.nombre, $(if ($ok) { 'OK ' } else { 'NO ' }), $(if ($ok) { $app.salud } else { "$($app.salud) -> $detalle" }))
}
Say "publicado ${sha}: $($apps.Count - $fallos) de $($apps.Count) contestan"

# 5b. Calentar las paginas de entrada: tras publicar, la primera carga compila sus vistas (medido: 19 s en
#     /healthcare/equipo/ el 2026-12-02). Mejor que lo pague el despliegue y no la primera persona que entra.
if ($fallos -eq 0 -and ($apps | Where-Object { $_.nombre -eq 'web' })) {
    $rutas = '/', '/synergos/', '/tienda/', '/blogs/', '/healthcare/', '/healthcare/equipo/', '/educacion/', '/eventos/',
             '/booking/', '/propiedades/', '/viajes/', '/hoteles/', '/gobierno/', '/alquiler/'
    $t0 = Get-Date
    $lentas = @()
    foreach ($r in $rutas) {
        $t1 = Get-Date
        try { $null = Invoke-WebRequest -UseBasicParsing -TimeoutSec 180 -Uri "https://$($plan.dominio)$r" }
        catch { Say "   calentar $r -> $($_.Exception.Message)" }
        $s = ((Get-Date) - $t1).TotalSeconds
        if ($s -gt 5) { $lentas += ('{0} {1:N0} s' -f $r, $s) }
    }
    Say ("calentadas {0} paginas en {1:N0} s{2}" -f $rutas.Count, ((Get-Date) - $t0).TotalSeconds, $(if ($lentas) { '; las lentas: ' + ($lentas -join ', ') } else { '' }))
}

# 6. Lo que las capacidades exigen (plantillas, recursos, precios, definiciones): como el
#    servidor tras desplegar. Idempotente: reconcilia con los manifiestos del repo.
if ($Solo.Count -eq 0 -and $fallos -eq 0) {
    $local = Get-Content "$Raiz\config\local.json" -Raw -Encoding UTF8 | ConvertFrom-Json
    $url = @{}
    foreach ($a in $plan.apps) { if ($a.puerto) { $url[$a.nombre] = "http://127.0.0.1:$($a.puerto)" } }
    $env:SYNERGOS_API_KEY = $local.variables.SYNERGOS_API_KEY
    $env:SYNERGOS_BOOKING_URL = $url['api-booking']
    $env:SYNERGOS_PRICING_URL = $url['api-pricing']
    $env:SYNERGOS_NOTIFICATIONS_URL = $url['api-notifications']
    $env:SYNERGOS_WORKFLOW_URL = $url['api-workflow']
    $bash = 'C:\Program Files\Git\bin\bash.exe'
    if (-not (Test-Path $bash)) { $bash = 'bash' }
    Push-Location $Fuente
    try {
        & $bash tools/provisionar.sh *> "$LogDir\$sello-provisionar.log"
        $prov = $LASTEXITCODE
    } finally { Pop-Location }
    Say ("provisionar.sh -> {0} ({1})" -f $prov, "$LogDir\$sello-provisionar.log")
    if ($prov) { $fallos++ }
}
if ($fallos) { exit 1 }
