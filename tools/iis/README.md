# Synergos en IIS

Synergos corriendo en el IIS de una máquina Windows igual que en el servidor. Está montado así desde el 2026-12-02 en
la máquina del arquitecto.

| Pieza | Dónde |
|---|---|
| Synergos (el CMS) | `https://synergos.local` |
| El CDN | `https://synergos-static-local` (sirve `C:\LOCAL_CDN`) |
| Las 20 capacidades | `http://127.0.0.1:7501` a `7520` |
| Los 9 orquestadores | `http://127.0.0.1:7531` a `7539` |

**IIS es quien lo mantiene corriendo:**
- un grupo de aplicaciones por pieza, siempre encendido;
- se levanta al arrancar la máquina y se reinicia si se cae;
- nunca corren dos instancias de la misma pieza a la vez. Los almacenes JSON de las capacidades se corrompen con dos (ver la cabecera de `compose.prod.yml`).

**Nada de esto corre desde un checkout de trabajo.** Publicar sale de una copia limpia de master que vive en
`C:\synergos-iis\fuente`. Así Visual Studio puede compilar mientras Synergos corre, sin DLL bloqueadas.

## Requisitos, una vez por máquina

- **IIS** con sus dos sitios HTTPS y su certificado:
  - `synergos.local`, cuya ruta no importa porque la fija `instalar-iis.ps1`;
  - `synergos-static-local`, que apunta a `C:\LOCAL_CDN` con `Access-Control-Allow-Origin: *` en su `web.config`.
- **Los dos nombres en `hosts`**, apuntando a `127.0.0.1`.
- **El CDN publicado** en `C:\LOCAL_CDN` (pipeline del ADR 0099).
- **Las herramientas:**
  - .NET SDK (el de `global.json`) con los runtimes 8 y 10;
  - Python 3 con PyYAML (`python -m pip install pyyaml`);
  - Git for Windows: `provisionar.sh` corre con su `bash`.

## Montarlo

```powershell
powershell -File tools\iis\preparar.ps1
```

1. **`preparar.ps1`** (sin administrador) crea `C:\synergos-iis`, la copia limpia de master, los tres comandos de doble
   clic y el plan.
2. **`C:\synergos-iis\Synergos-Instalar-IIS.cmd`** corre `instalar-iis.ps1` como administrador. Pide aceptar el aviso de
   Windows y hace cuatro cosas:
   - instala el ASP.NET Core Hosting Bundle si falta. Sin él, IIS sólo sirve ficheros sueltos y el sitio contesta 401.3;
   - crea los grupos de aplicaciones y los sitios de los servicios;
   - lleva `https://synergos.local` a `C:\synergos-iis\web`;
   - da permiso a los grupos sobre sus carpetas.

   Guarda la configuración de IIS de antes y de después en `logs\iis-*.xml`.
3. **`copiar-datos.ps1 -Origen <checkout>\Synergos.CMS.Web`** es opcional. Copia la base de un CMS de desarrollo con la API de respaldo de
   SQLite, que lleva lo que hay en el `-wal`, y además `App_Data` y los medios. No pisa una base que ya esté.
4. **`C:\synergos-iis\Synergos-Publicar.cmd`** publica.

## El día a día

| Comando | Qué hace |
|---|---|
| `Synergos-Publicar.cmd` | Hace lo mismo que el despliegue del servidor, sin tocar los datos. Ver los pasos abajo. Admite `-Solo web` o `-Solo api-booking`, y `-Ref <sha>`. |
| `Synergos-Estado.cmd` | Dice qué contesta: el CDN, el CMS con la versión de master que corre, y cada servicio. |
| `Synergos-Instalar-IIS.cmd` | Sólo hace falta otra vez si master trae un servicio nuevo, que necesita su sitio. |

Los pasos de `Synergos-Publicar.cmd`:
1. trae master a la copia limpia;
2. arma el plan;
3. compila en Release;
4. despliega cada pieza tras un `app_offline.htm`, que la apaga y suelta sus ficheros;
5. si publicó el CMS, corre el import de uSync del despliegue (`importar.ps1`), el gemelo de `tools/importar-schema.sh`.
   Trae el esquema y sólo lo nuevo del contenido (`CreateOnly`), igual que el servidor con su base adoptada;
6. espera su `/health`;
7. corre `provisionar.sh` (plantillas, recursos, precios y procesos).

## El contenido de nodos que ya existen (D-REL-2)

El import del despliegue no pisa un nodo que ya existe. Para cambiarlo hay un lote: una carpeta con sus `.config` en
su árbol de uSync (`Content\…`, `ContentTypes\…`). Primero se ensaya y después se aplica:

```powershell
powershell -File tools\iis\importar.ps1 -Lote <carpeta> -Ensayo
powershell -File tools\iis\importar.ps1 -Lote <carpeta>
```

- **El ensayo** corre sobre una copia del sitio y de su base (`C:\synergos-iis\ensayo`). El sitio real sigue arriba. Con
  `-Conservar`, la copia queda para compararla.
- **El real** apaga el sitio con `app_offline`, guarda la base en `datos\respaldos\antes-de-<lote>-<fecha>`, importa y
  lo vuelve a encender.

Los dos dicen cuántos ítems procesó, si hubo `[ERR]` y los avisos. Los medios sólo entran con `-ConMedios`.

## Cómo se arma la configuración

`entorno.py` lee el `compose.prod.yml` de la copia limpia y escribe `C:\synergos-iis\config\plan.json`. Usa las mismas
variables y los mismos modos que el servidor, con los valores de esta máquina:

- `http://<servicio>:8080` pasa a `http://127.0.0.1:<puerto>`;
- `/app/data` pasa a `C:\synergos-iis\datos\<servicio>`;
- `${SYNERGOS_*}` sale de `C:\synergos-iis\config\local.json`, que no está en el repo.

Las llaves de `local.json` se generan la primera vez.

**Para encender una vertical**, se agrega su variable a `variables` en `local.json`, como en el `.env` del servidor (por ejemplo
`"SYNERGOS_TIENDA_MODE": "Bff"`), y se publica.

Lo propio de la máquina va en el bloque del CMS de `entorno.py`, a la vista:
- el CDN en `FileSystem` desde `C:\LOCAL_CDN`, con los `<script>` apuntando a `https://synergos-static-local`;
- `InstallUnattended=false`;
- el llavero de DataProtection en `datos\cms-dpkeys`, el gemelo del volumen `cms-dpkeys`.

El CMS corre con el perfil `Docker`, el de producción.

## Qué no se toca

Publicar nunca pisa:
- **del CMS:** su base y todo `umbraco\`, `App_Data` y `wwwroot\media`. De los dos últimos sólo agrega lo que falta, como el volumen del servidor;
- **de los servicios:** `datos\<servicio>`;
- **de la máquina:** `config\local.json`.

## Si algo falla

| Lo que ves | Qué hacer |
|---|---|
| `Synergos-Estado` marca una pieza en `NO` | Su log está en `C:\synergos-iis\logs\<pieza>\stdout_*.log`. Arreglada la causa, `Synergos-Publicar.cmd -Solo <pieza>`. |
| La página dice «Synergos se está actualizando» | Hay una publicación en curso. |
| El CMS contesta 401.3 o lista ficheros | Falta el módulo de ASP.NET Core o el sitio no apunta a `web`: `Synergos-Instalar-IIS.cmd`. |
| Un servicio avisa por correo y no se ve | Sin la llave de Resend, `Api.Notifications` escribe cada envío en su log, como el servidor sin llave. |

## Lo que costó aprenderlo (2026-12-02)

- **`robocopy /MIR` borra entera una carpeta que sólo existe en el destino**, sin mirar las `/XD` de sus hijas. La publicación
  del CMS no trae `umbraco\`, y la primera vez se llevó la base aunque `umbraco\Data` estaba excluida. Se excluye
  `umbraco` completa.
- **`Api.Notifications` rechaza el buzón `.eml` fuera de Development**, a propósito («los correos quedarían en una carpeta que
  no lee nadie»). Por eso aquí no tiene buzón.
- **El catálogo de procesos de `bff-gobierno`** es un montaje del compose (`./provisionar.procesos.json`). En el servidor,
  `deploy-remoto.sh` lo copia junto al compose; aquí se toma de `tools/`.
- **El navegador del panel de Claude bloquea el dominio del CDN** (`ERR_BLOCKED_BY_CLIENT`). Para comprobar que hidrata, usar un
  Chromium de verdad, como Playwright.
