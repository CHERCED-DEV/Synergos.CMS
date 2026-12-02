# Synergos en IIS - la parte que pide administrador. Idempotente: se puede correr de nuevo.
# Ver tools/iis/README.md.
#   1. ASP.NET Core Hosting Bundle 10 (el modulo de IIS para .NET 8 y .NET 10).
#   2. Un grupo de aplicaciones por aplicacion del plan (<raiz>\config\plan.json, de entorno.py).
#   3. El sitio https://synergos.local apuntando a <raiz>\web, y un sitio por servicio
#      en 127.0.0.1:<puerto>.
# Deja todo en <raiz>\logs\instalar-iis.log y la configuracion de IIS antes y despues en logs\iis-*.xml.
param([string]$Raiz = 'C:\synergos-iis', [switch]$SinBundle)
$ErrorActionPreference = 'Stop'
$Fin = "$Raiz\logs\instalar-iis.fin"
New-Item -ItemType Directory -Force "$Raiz\logs" | Out-Null
Remove-Item $Fin -ErrorAction SilentlyContinue
Start-Transcript -Path "$Raiz\logs\instalar-iis.log" -Append | Out-Null
$appcmd = "$env:windir\System32\inetsrv\appcmd.exe"

function Invoke-AppCmd {
    param([string[]]$Argumentos, [switch]$Tolerar)
    $salida = & $appcmd @Argumentos 2>&1
    $codigo = $LASTEXITCODE
    Write-Output ("appcmd {0} -> {1}" -f ($Argumentos -join ' '), $codigo)
    $salida | ForEach-Object { Write-Output "   $_" }
    if ($codigo -ne 0 -and -not $Tolerar) { throw "appcmd fallo ($codigo): $($Argumentos -join ' ')" }
    return $codigo
}
function Test-AppCmd([string[]]$Argumentos) { & $appcmd @Argumentos *> $null; return ($LASTEXITCODE -eq 0) }

try {
    Write-Output "=== $(Get-Date -Format s) instalar-iis"
    if (-not (Test-Path $appcmd)) { throw 'IIS no esta instalado (falta appcmd.exe). Activa Internet Information Services en las caracteristicas de Windows.' }
    $plan = Get-Content "$Raiz\config\plan.json" -Raw -Encoding UTF8 | ConvertFrom-Json

    # 1. El modulo de ASP.NET Core para IIS
    $ancm = 'C:\Program Files\IIS\Asp.Net Core Module\V2\aspnetcorev2.dll'
    if (-not (Test-Path $ancm) -and -not $SinBundle) {
        Write-Output '--- instalando ASP.NET Core Hosting Bundle 10'
        $hecho = $false
        $winget = Get-Command winget -ErrorAction SilentlyContinue
        if ($winget) {
            & $winget.Source install --id Microsoft.DotNet.HostingBundle.10 --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity
            Write-Output "winget -> $LASTEXITCODE"
            $hecho = Test-Path $ancm
        }
        if (-not $hecho) {
            # El de 2026-12-02, por si no hay winget. Una version nueva cambia la URL y la huella.
            Write-Output '--- winget no lo dejo; descarga directa de download.microsoft.com con su SHA256'
            $url = 'https://download.microsoft.com/download/445001a5-c37d-4837-9fb6-5a0446f9c327/e16d0c14-a6fa-444c-be70-1715de328ba3/dotnet-hosting-10.0.15-win.exe'
            $exe = "$Raiz\instaladores\dotnet-hosting-10.0.15-win.exe"
            New-Item -ItemType Directory -Force (Split-Path $exe) | Out-Null
            [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
            Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $exe
            $hash = (Get-FileHash $exe -Algorithm SHA256).Hash
            if ($hash -ne '9A901E4D1D4373D28E6AC173BED8F3A723C3C4CBA169A6C560525518BF981753') { throw "SHA256 inesperado: $hash" }
            $p = Start-Process $exe -ArgumentList '/install', '/quiet', '/norestart' -Wait -PassThru
            Write-Output "instalador -> $($p.ExitCode)"
        }
        if (-not (Test-Path $ancm)) { throw 'El modulo de ASP.NET Core no quedo instalado' }
        Write-Output '--- reiniciando IIS para que cargue el modulo'
        & net stop was /y | Out-Null
        & net start w3svc | Out-Null
    }
    Write-Output ("ANCM V2: {0}" -f (Test-Path $ancm))

    # Lo que habia antes, para poder volver atras
    & $appcmd list site /config /xml | Out-File "$Raiz\logs\iis-sitios-antes.xml" -Encoding utf8
    & $appcmd list apppool /config /xml | Out-File "$Raiz\logs\iis-pools-antes.xml" -Encoding utf8

    # 2. Permisos: los grupos de aplicaciones (IIS_IUSRS) modifican sus carpetas
    foreach ($d in 'web', 'servicios', 'datos', 'logs') {
        New-Item -ItemType Directory -Force "$Raiz\$d" | Out-Null
        & icacls "$Raiz\$d" /grant '*S-1-5-32-568:(OI)(CI)M' /T /C /Q | Out-Null
        Write-Output "icacls $Raiz\$d -> $LASTEXITCODE"
    }

    # 3. Un grupo de aplicaciones por aplicacion. Sin rotacion solapada: los almacenes JSON de las
    #    capacidades se corrompen con dos instancias a la vez (ver la cabecera de compose.prod.yml).
    foreach ($app in $plan.apps) {
        $p = $app.pool
        if (-not (Test-AppCmd @('list', 'apppool', $p))) { Invoke-AppCmd @('add', 'apppool', "/name:$p") | Out-Null }
        Invoke-AppCmd @('set', 'apppool', "/apppool.name:$p", '/managedRuntimeVersion:', '/managedPipelineMode:Integrated',
            '/startMode:AlwaysRunning', '/processModel.idleTimeout:00:00:00', '/processModel.loadUserProfile:true',
            '/recycling.periodicRestart.time:00:00:00', '/recycling.disallowOverlappingRotation:true') | Out-Null
        New-Item -ItemType Directory -Force $app.carpeta | Out-Null
        if ($app.datos) { New-Item -ItemType Directory -Force $app.datos | Out-Null }
    }

    # 4. El sitio de Synergos: el que ya tiene https://synergos.local
    [xml]$sitios = & $appcmd list site /xml
    $cms = $plan.apps | Where-Object { $_.nombre -eq 'web' }
    $sitioCms = $sitios.appcmd.SITE | Where-Object { $_.bindings -match ':443:synergos\.local(,|$)' } | Select-Object -First 1
    if (-not $sitioCms) { throw 'No hay un sitio de IIS con https://synergos.local (enlace :443 con su certificado). Ver los requisitos en tools/iis/README.md.' }
    $nombreCms = $sitioCms.'SITE.NAME'
    Write-Output "Sitio de Synergos: '$nombreCms' (enlaces: $($sitioCms.bindings))"
    Invoke-AppCmd @('set', 'vdir', "$nombreCms/", "/physicalPath:$($cms.carpeta)") | Out-Null
    Invoke-AppCmd @('set', 'app', "$nombreCms/", "/applicationPool:$($cms.pool)", '/preloadEnabled:true') | Out-Null
    if ($sitioCms.bindings -notmatch 'http/\*:80:synergos\.local') {
        Invoke-AppCmd @('set', 'site', "/site.name:$nombreCms", "/+bindings.[protocol='http',bindingInformation='*:80:synergos.local']") -Tolerar | Out-Null
    }
    Invoke-AppCmd @('set', 'config', $nombreCms, '-section:system.webServer/security/authentication/anonymousAuthentication', '/userName:', '/commit:apphost') | Out-Null
    $sitioCdn = $sitios.appcmd.SITE | Where-Object { $_.bindings -match ':443:synergos-static-local(,|$)' } | Select-Object -First 1
    if (-not $sitioCdn) { Write-Output 'AVISO: no hay sitio https://synergos-static-local; sin el CDN las paginas se ven pero no hidratan.' }

    # 5. Un sitio por servicio, solo en 127.0.0.1
    foreach ($app in ($plan.apps | Where-Object { $_.sitio })) {
        $s = $app.sitio
        $enlace = "http/127.0.0.1:$($app.puerto):"
        if (-not (Test-AppCmd @('list', 'site', $s))) {
            Invoke-AppCmd @('add', 'site', "/name:$s", "/bindings:$enlace", "/physicalPath:$($app.carpeta)") | Out-Null
        } else {
            Invoke-AppCmd @('set', 'site', "/site.name:$s", "/bindings:$enlace") | Out-Null
            Invoke-AppCmd @('set', 'vdir', "$s/", "/physicalPath:$($app.carpeta)") | Out-Null
        }
        Invoke-AppCmd @('set', 'app', "$s/", "/applicationPool:$($app.pool)", '/preloadEnabled:true') | Out-Null
        Invoke-AppCmd @('set', 'config', $s, '-section:system.webServer/security/authentication/anonymousAuthentication', '/userName:', '/commit:apphost') | Out-Null
    }

    # 6. Arrancar
    foreach ($app in $plan.apps) { Invoke-AppCmd @('start', 'apppool', "/apppool.name:$($app.pool)") -Tolerar | Out-Null }
    foreach ($app in ($plan.apps | Where-Object { $_.sitio })) { Invoke-AppCmd @('start', 'site', "/site.name:$($app.sitio)") -Tolerar | Out-Null }

    & $appcmd list site /config /xml | Out-File "$Raiz\logs\iis-sitios-despues.xml" -Encoding utf8
    & $appcmd list apppool /config /xml | Out-File "$Raiz\logs\iis-pools-despues.xml" -Encoding utf8
    Write-Output "=== $(Get-Date -Format s) listo"
    'OK' | Out-File $Fin -Encoding ascii
} catch {
    Write-Output "ERROR: $($_.Exception.Message)"
    "ERROR: $($_.Exception.Message)" | Out-File $Fin -Encoding ascii
} finally {
    Stop-Transcript | Out-Null
}
