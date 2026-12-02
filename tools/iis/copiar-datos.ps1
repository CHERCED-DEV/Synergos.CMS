# Synergos en IIS - la primera vez: los datos de un CMS de desarrollo pasan al de IIS. Ver tools/iis/README.md.
# La base con la API de respaldo de SQLite (lleva lo que hay en el -wal), App_Data y los medios.
# NO pisa nada: si el CMS de IIS ya tiene base, para (salvo -Forzar, que antes guarda la que hay).
#   powershell -File copiar-datos.ps1 -Origen <checkout>\Synergos.CMS.Web
param([Parameter(Mandatory = $true)][string]$Origen, [string]$Raiz = 'C:\synergos-iis', [switch]$Forzar)
$ErrorActionPreference = 'Stop'
$Web = Join-Path $Raiz 'web'
$base = "$Web\umbraco\Data\Umbraco.sqlite.db"
if (-not (Test-Path "$Origen\umbraco\Data\Umbraco.sqlite.db")) { throw "No hay base en $Origen\umbraco\Data" }
if ((Test-Path $base) -and -not $Forzar) { Write-Output "Ya hay base en $base; no se toca (usar -Forzar)."; exit 0 }
if (Test-Path "$Web\Synergos.CMS.Web.dll") {
    # Con el CMS vivo, la base esta abierta: se apaga con app_offline mientras se copia
    '<!doctype html><meta charset="utf-8"><title>Synergos</title><p>Synergos se esta actualizando.</p>' | Out-File "$Web\app_offline.htm" -Encoding ascii
    Start-Sleep -Seconds 4
}
try {
    New-Item -ItemType Directory -Force "$Web\umbraco\Data", "$Web\App_Data", "$Web\wwwroot\media" | Out-Null
    if (Test-Path $base) {
        $copia = "$Raiz\datos\respaldos\Umbraco-$(Get-Date -Format yyyyMMdd-HHmmss).sqlite.db"
        New-Item -ItemType Directory -Force (Split-Path $copia) | Out-Null
        Move-Item $base $copia
        Remove-Item "$base-wal", "$base-shm" -ErrorAction SilentlyContinue
        Write-Output "La base anterior quedo en $copia"
    }
    $py = @'
import sqlite3, sys
src = sqlite3.connect(sys.argv[1])
dst = sqlite3.connect(sys.argv[2])
with dst:
    src.backup(dst)
ok = dst.execute("pragma integrity_check").fetchone()[0]
n = dst.execute("select count(*) from umbracoNode").fetchone()[0]
dst.close(); src.close()
print(f"base copiada: integrity={ok}, nodos={n}")
if ok != "ok": sys.exit(1)
'@
    $tmp = Join-Path $env:TEMP 'synergos-copiar-base.py'
    Set-Content -Path $tmp -Value $py -Encoding ascii
    & python $tmp "$Origen\umbraco\Data\Umbraco.sqlite.db" $base
    if ($LASTEXITCODE) { throw 'La copia de la base fallo' }
    foreach ($d in 'App_Data', 'wwwroot\media') {
        if (-not (Test-Path "$Origen\$d")) { continue }
        & robocopy "$Origen\$d" "$Web\$d" /E /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "robocopy $d fallo ($LASTEXITCODE)" }
        $n = (Get-ChildItem "$Web\$d" -Recurse -File | Measure-Object).Count
        Write-Output "$d copiado: $n ficheros"
    }
} finally {
    Remove-Item "$Web\app_offline.htm" -ErrorAction SilentlyContinue
}
