# Synergos en IIS - estado. Que contesta y con que version. Ver tools/iis/README.md.
param([string]$Raiz = 'C:\synergos-iis')
$ErrorActionPreference = 'Continue'
$plan = Get-Content "$Raiz\config\plan.json" -Raw -Encoding UTF8 | ConvertFrom-Json
function Probar([string]$url) {
    try {
        $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 15 -Uri $url
        return @{ ok = ($r.StatusCode -eq 200); txt = "$($r.StatusCode)"; cuerpo = $r.Content }
    } catch {
        $c = $null
        if ($_.Exception.Response) { $c = [int]$_.Exception.Response.StatusCode }
        return @{ ok = $false; txt = $(if ($c) { "$c" } else { $_.Exception.Message }); cuerpo = '' }
    }
}
$filas = @()
$cdn = Probar "$($plan.cdn)/synergos/registry.json"
$filas += [pscustomobject]@{ Pieza = 'CDN'; Estado = $(if ($cdn.ok) { 'OK' } else { 'NO' }); Detalle = "$($plan.cdn) -> $($cdn.txt)" }
$web = Probar "https://$($plan.dominio)/_health"
$version = ''
if ($web.ok) { try { $version = ($web.cuerpo | ConvertFrom-Json).version } catch { } }
$filas += [pscustomobject]@{ Pieza = 'CMS'; Estado = $(if ($web.ok) { 'OK' } else { 'NO' }); Detalle = "https://$($plan.dominio) -> $($web.txt) $version" }
foreach ($app in ($plan.apps | Where-Object { $_.sitio })) {
    $s = Probar $app.salud
    $filas += [pscustomobject]@{ Pieza = $app.nombre; Estado = $(if ($s.ok) { 'OK' } else { 'NO' }); Detalle = "$($app.url) -> $($s.txt)" }
}
$filas | Format-Table -AutoSize
$no = @($filas | Where-Object { $_.Estado -ne 'OK' }).Count
Write-Output ("{0} de {1} contestan" -f ($filas.Count - $no), $filas.Count)
if ($no) { exit 1 }
