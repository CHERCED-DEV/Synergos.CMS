"""El plan del Synergos de IIS, derivado del compose de PRODUCCION.

Lee compose.prod.yml de la copia limpia (fuente) y escribe config/plan.json: por cada
aplicacion, su proyecto, su carpeta, su puerto y sus variables de entorno, con las mismas
claves que el servidor y los valores de esta maquina:

  http://<servicio>:8080  ->  http://127.0.0.1:<puerto>
  /app/data               ->  <raiz>/datos/<servicio>
  ${SYNERGOS_*}           ->  <raiz>/config/local.json (las llaves se generan la primera vez)

Lo propio de la maquina (el CDN en su dominio de IIS, la base que ya existe) va en el bloque del
CMS, a la vista. Ver tools/iis/README.md.

  python entorno.py [--raiz C:\\synergos-iis] [--fuente <checkout>]
"""
import argparse
import json
import re
import secrets
import sys
from pathlib import Path

DOMINIO = "synergos.local"
CDN = "https://synergos-static-local"
PUERTO_API = 7501
PUERTO_BFF = 7531

try:
    import yaml
except ImportError:
    sys.exit("Falta PyYAML: python -m pip install pyyaml")


def cargar_local(config):
    ruta = config / "local.json"
    local = json.loads(ruta.read_text(encoding="utf-8")) if ruta.exists() else {}
    variables = local.setdefault("variables", {})
    for nombre in ("SYNERGOS_API_KEY", "SYNERGOS_CART_SECRET", "SYNERGOS_ADMIN_PASSWORD",
                   "SYNERGOS_IDENTITY_SIGNING_KEY"):
        if not variables.get(nombre):
            variables[nombre] = secrets.token_hex(32)
    variables["SYNERGOS_DOMAIN"] = DOMINIO
    local.setdefault("nota", "Llaves de ESTA maquina. No van al repo. 'variables' pisa las del .env del servidor "
                             "(p. ej. SYNERGOS_TIENDA_MODE=Bff para encender una vertical).")
    config.mkdir(parents=True, exist_ok=True)
    ruta.write_text(json.dumps(local, indent=2, ensure_ascii=False), encoding="utf-8")
    return variables


def proyecto_de(imagen, fuente):
    nombre = imagen.split("/")[-1].split(":")[0]
    if nombre == "synergos-cms":
        return fuente / "Synergos.CMS.Web" / "Synergos.CMS.Web.csproj"
    csproj = ".".join(p[:1].upper() + p[1:] for p in nombre.split(".")) + ".csproj"
    hallados = list((fuente / "backend").rglob(csproj))
    if len(hallados) != 1:
        sys.exit(f"No encuentro un solo {csproj} en backend/ (hallados: {len(hallados)})")
    return hallados[0]


def main():
    argumentos = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    argumentos.add_argument("--raiz", default=r"C:\synergos-iis")
    argumentos.add_argument("--fuente", default=str(Path(__file__).resolve().parents[2]))
    a = argumentos.parse_args()
    raiz, fuente = Path(a.raiz), Path(a.fuente)
    config = raiz / "config"

    compose = yaml.safe_load((fuente / "compose.prod.yml").read_text(encoding="utf-8"))
    servicios = {n: s for n, s in compose["services"].items() if n != "proxy"}
    variables = cargar_local(config)

    puertos = {}
    for i, n in enumerate(sorted(n for n in servicios if n.startswith("api-"))):
        puertos[n] = PUERTO_API + i
    for i, n in enumerate(sorted(n for n in servicios if n.startswith("bff-"))):
        puertos[n] = PUERTO_BFF + i

    faltan = []

    def sustituir(valor, servicio, montajes):
        texto = str(valor)

        def variable(m):
            nombre, operador, resto = m.group(1), m.group(2), m.group(3) or ""
            if nombre in variables:
                return str(variables[nombre])
            if operador == ":-":
                return resto
            if operador == ":?":
                faltan.append(f"{servicio}: {nombre}")
            return ""

        texto = re.sub(r"\$\{([A-Za-z0-9_]+)(?:(:-|:\?)([^}]*))?\}", variable, texto)
        texto = re.sub(r"http://([a-z0-9-]+):8080",
                       lambda m: f"http://127.0.0.1:{puertos[m.group(1)]}", texto)
        if texto.startswith("/app/data"):
            texto = str(raiz / "datos" / servicio) + texto[len("/app/data"):].replace("/", "\\")
        for destino, origen in montajes.items():
            if texto.startswith(destino):
                texto = origen + texto[len(destino):].replace("/", "\\")
        return texto

    apps = []
    for nombre, s in servicios.items():
        montajes = {}
        for v in s.get("volumes", []) or []:
            if isinstance(v, dict) and v.get("type") == "bind":
                # En el servidor, deploy-remoto.sh copia el fichero de tools/ junto al compose.
                origen = fuente / v["source"]
                if not origen.exists():
                    origen = fuente / "tools" / Path(v["source"]).name
                if not origen.exists():
                    sys.exit(f"{nombre}: no encuentro {v['source']} (ni en tools/)")
                montajes[v["target"]] = str(origen.resolve())
        env = {k: sustituir(v, nombre, montajes) for k, v in (s.get("environment") or {}).items()}
        proyecto = proyecto_de(s["image"], fuente)
        if nombre == "cms":
            app = {"nombre": "web", "pool": "synergos-web", "sitio": None,
                   "carpeta": str(raiz / "web"), "url": f"https://{DOMINIO}/",
                   "salud": f"https://{DOMINIO}/_health"}
            env.update({
                # El CDN de la maquina: su dominio de IIS. El CMS lee el registro del disco y los
                # <script> y el import map apuntan al dominio del CDN, como en el servidor.
                "Synergos__BundleRegistry__Mode": "FileSystem",
                "Synergos__BundleRegistry__LocalPath": r"C:\LOCAL_CDN",
                "Synergos__BundleRegistry__PublicBaseUrl": CDN,
                "Synergos__LocalCdn__Enabled": "false",
                # La base ya existe (copiar-datos.ps1): no se instala nada al arrancar.
                "Umbraco__CMS__Unattended__InstallUnattended": "false",
                # El llavero estable, el gemelo del volumen cms-dpkeys del servidor.
                "Synergos__DataProtection__KeyringPath": str(raiz / "datos" / "cms-dpkeys"),
            })
        else:
            app = {"nombre": nombre, "pool": f"synergos-{nombre}", "sitio": f"synergos-{nombre}",
                   "puerto": puertos[nombre], "carpeta": str(raiz / "servicios" / nombre),
                   "datos": str(raiz / "datos" / nombre),
                   "url": f"http://127.0.0.1:{puertos[nombre]}/",
                   "salud": f"http://127.0.0.1:{puertos[nombre]}/health"}
            # Sin Resend, Api.Notifications escribe cada envio en su log, como el servidor sin llave.
            # El buzon (.eml) NO: el servicio lo rechaza fuera de Development, y con razon.
        app.update({"proyecto": str(proyecto), "dll": proyecto.stem + ".dll", "env": env})
        apps.append(app)

    if faltan:
        sys.exit("Variables obligatorias sin valor: " + ", ".join(faltan))
    plan = {"raiz": str(raiz), "fuente": str(fuente), "dominio": DOMINIO, "cdn": CDN, "apps": apps}
    (config / "plan.json").write_text(json.dumps(plan, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"plan.json: {len(apps)} aplicaciones (CMS + {len(apps) - 1} servicios)")


if __name__ == "__main__":
    main()
