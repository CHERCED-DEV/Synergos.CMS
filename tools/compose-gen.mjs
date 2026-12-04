#!/usr/bin/env node
//
// Genera `compose.prod.yml` — las 23 piezas del producto, detrás de un proxy.
//
// ─────────────────────────────────────────────────────────────────────────────
// SE GENERA, NO SE ESCRIBE A MANO.
//
// Veintitrés bloques de YAML casi idénticos escritos a mano son veintitrés
// oportunidades de que uno se quede sin volumen —y pierda sus datos en cada
// despliegue, sin fallar y sin avisar— o publique un puerto que no debería.
// Es el mismo razonamiento de `service-matrix.mjs` y de `ApiMoldTests`: lo
// uniforme se deriva, y el gate crece con el catálogo sin que nadie lo
// mantenga.
//
//   node tools/compose-gen.mjs            → escribe compose.prod.yml
//   node tools/compose-gen.mjs --check    → falla si el fichero no está al día
// ─────────────────────────────────────────────────────────────────────────────
import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { servicios, descubrir } from './service-matrix.mjs';

const RAIZ = process.cwd();
const DESTINO = join(RAIZ, 'compose.prod.yml');

/**
 * `Synergos.Api.Booking` → `backend/capacidades/Synergos.Api.Booking` (#136).
 *
 * El backend dejó de estar plano en la raíz, así que la ruta de un servicio ya no
 * es su nombre. Se resuelve con el MISMO descubrimiento que produce la lista
 * —`descubrir()` de `service-matrix.mjs`— y no con una tabla de carpetas padre:
 * dos derivaciones de la misma verdad se desvían, una sola no puede.
 *
 * Lanza si el nombre no existe. La alternativa —devolver la ruta plana de antes—
 * dejaría el `readFileSync` fallando con un ENOENT que apunta al fichero y no a
 * la causa, y peor: un `catch` alrededor lo convertiría en un servicio generado
 * sin su bloque de identidad, que arranca verde y rechaza el primer token.
 */
function rutaDe(nombre) {
  const encontrado = descubrir(RAIZ).find((s) => s.nombre === nombre);
  if (!encontrado) {
    throw new Error(`compose-gen: no existe el proyecto ${nombre} en el árbol`);
  }
  return encontrado.ruta;
}
const CHECK = process.argv.includes('--check');

/**
 * Si esta capacidad VERIFICA tokens de identidad (HU #14), leido de su `Program.cs`.
 *
 * Sigue sin ser «todas» a proposito: una capacidad que no lee la cabecera no gana
 * nada teniendo la llave, y tenerla la pondria a un descuido de empezar a creerse
 * tokens que nadie decidio que aceptara. Lo que cambia es COMO se sabe cuales son.
 *
 * ERA UNA LISTA A MANO, Y YA SE HABIA DESINCRONIZADO: decia dos —Messaging y
 * Workflow— cuando eran cuatro. `Api.Consent` (rebanada 5) y `Api.Audit` (#72)
 * cablearon el verificador y nadie volvio a mirar esta linea, asi que el compose no
 * les pasaba la llave. Y eso NO falla al arrancar: la capacidad sirve y RECHAZA el
 * primer token que alguien le presente, o sea un servidor bien configurado
 * comportandose como uno sin llave — el sintoma que el comentario de abajo llama de
 * los peores de diagnosticar. Es el mismo error que ya costo el defecto #83.
 *
 * `required: false` distingue a quien VERIFICA de quien EMITE: `Api.Identity` pide
 * `required: true` y tiene su propio bloque, con `:?` porque sin llave no arranca.
 */
function verificaIdentidad(proyecto) {
  const programa = readFileSync(join(RAIZ, rutaDe(proyecto), 'Program.cs'), 'utf8');
  return /AddIdentityTokens\(required:\s*false\)/.test(programa);
}

/**
 * Si este servicio ENCHUFA el turno de escritura entre procesos (#112), leido de su
 * `Program.cs`.
 *
 * Se cuenta la LLAMADA y no la mencion, y eso costo un defecto: `Api.Inventory` llego
 * a tener el comentario que explica el turno SIN la llamada —una mutacion que una
 * sesion anterior no restauro— asi que un grep de la explicacion decia «19 de 19».
 * Ver `feedback_docs_written_ahead_of_the_code_are_a_defect_with_a_clean_face`.
 *
 * Es la misma derivacion que hace `ComposeStackTests`, a proposito y por separado:
 * dos lecturas independientes del mismo hecho que tienen que coincidir es lo unico
 * que distingue «el generador lo reparte» de «el generador cree que lo reparte»
 * (#14). Un gate que leyera este fichero confirmaria el defecto en vez de cazarlo.
 */
function enchufaTurnoDeEscritura(proyecto) {
  const programa = readFileSync(join(RAIZ, rutaDe(proyecto), 'Program.cs'), 'utf8');
  return programa.includes('UseStoreWriteGate(');
}

/** `Synergos.Api.Booking` → `api-booking`. Docker no quiere mayúsculas ni puntos. */
const nombreServicio = (proyecto) =>
  proyecto.replace(/^Synergos\./, '').replace(/\./g, '-').toLowerCase();

/** `Synergos.Api.Booking` → `Booking`. Es la sección que lee `<X>:ApiKey`. */
const seccionConfig = (proyecto) => proyecto.replace(/^Synergos\.(Api|Bff)\./, '');

/** `Synergos.Api.Booking` → `ghcr.io/…/synergos.api.booking`. GHCR exige minúsculas. */
const imagen = (proyecto) => `\${SYNERGOS_REGISTRY}/${proyecto.toLowerCase()}:\${SYNERGOS_TAG}`;

// ── Lo que un servicio necesita ADEMAS de la llave y su almacen ─────────────
//
// Se DERIVA del disco, igual que la lista de servicios, y por la misma razon:
// una tabla escrita a mano se desincroniza en la tercera ola. Lo que se añade
// aquí aparece en el diff del generador, no escondido en la linea 400 de un YAML.

/**
 * Las capacidades a las que un orquestador llama, leidas de su `Program.cs`.
 *
 * SIN ESTO EL DESPLIEGUE ESTA ROTO Y NO LO PARECE: `AddSagaMachinery` cae a
 * `http://localhost/{cap}/`, que dentro del contenedor es EL PROPIO BFF. El
 * orquestador arranca sano, pasa su /health, y falla TODAS las sagas.
 */
function capacidadesDe(proyecto, disponibles) {
  const programa = readFileSync(join(RAIZ, rutaDe(proyecto), 'Program.cs'), 'utf8');

  // `SaludCapabilities.Consent` → `consent`. El identificador de la constante y
  // su valor coinciden en las veinte; si algun dia dejaran de coincidir, la
  // comprobacion contra el disco de mas abajo lo caza.
  const nombres = [...programa.matchAll(/\b\w*Capabilities\.(\w+)/g)].map((m) => m[1].toLowerCase());

  // Un orquestador DECLARADO (nucleo N1) no nombra sus capacidades en C#: las
  // nombran los pasos de sus flujos. Sin leerlos, el compose le daria solo
  // `notifications` y el resto caeria al localhost de arriba.
  const declaradas = /\bAddOrquestadorDeclarado\s*\(/.test(programa)
    ? capacidadesDeLosFlujos(proyecto, disponibles)
    : [];

  // El motor añade `notifications` por su cuenta: es donde avisa cuando una
  // compensacion se rinde (CompensationAlert.Capability).
  return [...new Set([...nombres, ...declaradas, 'notifications'])].sort();
}

/**
 * Las capacidades que nombran los flujos de un orquestador declarado: el prefijo
 * de cada paso (`booking.apartar` → `booking`) y de cada deshacer de una reserva
 * (`payments.anular` → `payments`), cuando es una capacidad que existe.
 *
 * Un prefijo que no es capacidad es un paso de forma (`forma.una-linea`) o del
 * dominio (`reservas.servicio`), y no llama a nadie. Una errata en el tipo de un
 * paso no se esconde aqui: el validador del flujo no deja arrancar un paso que
 * nadie registro.
 *
 * Sin flujos se lanza, en vez de dar solo `notifications`: un declarado sin
 * definiciones desplegaria sano y sin saber llegar a ninguna capacidad.
 */
function capacidadesDeLosFlujos(proyecto, disponibles) {
  const capacidades = new Set();
  for (const flujo of flujosDe(proyecto)) {
    for (const paso of Object.values(flujo.pasos ?? {})) {
      for (const tipo of [paso.tipo, paso.reserva?.antes, paso.reserva?.despues]) {
        const prefijo = typeof tipo === 'string' ? tipo.split('.')[0].toLowerCase() : '';
        if (disponibles.has(prefijo)) capacidades.add(prefijo);
      }
    }
  }
  return [...capacidades];
}

/** Los `flujos/*.json` de un orquestador declarado, leidos. Sin ninguno se lanza (ver arriba). */
function flujosDe(proyecto) {
  const carpeta = join(RAIZ, rutaDe(proyecto), 'flujos');
  const ficheros = existsSync(carpeta) ? readdirSync(carpeta).filter((f) => f.endsWith('.json')).sort() : [];
  if (ficheros.length === 0) {
    throw new Error(`compose-gen: ${proyecto} es un orquestador declarado y no tiene flujos/*.json`);
  }
  return ficheros.map((fichero) => {
    try {
      return JSON.parse(readFileSync(join(carpeta, fichero), 'utf8'));
    } catch (e) {
      throw new Error(`compose-gen: ${proyecto}/flujos/${fichero} no es JSON: ${e.message}`);
    }
  });
}

/**
 * El catalogo de procesos: lo publica `provisionar.sh` en Api.Workflow y lo lee
 * al arrancar el orquestador cuyos flujos actuan sobre procesos (009, NP-1). Es
 * UN fichero con dos lectores, y por eso llega como llegan el Caddyfile y los
 * datos de `provisionar.sh`: con el despliegue, a /opt/synergos, desde el MISMO
 * commit que las imagenes. Dentro de la imagen no podria ir sin tocar el
 * Dockerfile comun —el contexto de un servicio no trae `tools/`—, y una copia
 * en la carpeta del proyecto seria una segunda verdad que se desvia.
 */
const CATALOGO_EN_EL_SERVIDOR = './provisionar.procesos.json';
const CATALOGO_EN_EL_CONTENEDOR = '/etc/synergos/provisionar.procesos.json';

/**
 * Si un orquestador DECLARADO actua sobre procesos: algun paso de sus flujos
 * nombra un `proceso` (`workflow.arrancar` de Gobierno). Es la condicion con la
 * que el nucleo se niega a arrancar sin `<Origen>:Procesos:Archivo`
 * (FlujosDeclarados): sin la variable el contenedor muere al arrancar, y el
 * despliegue espera seis minutos a que este sano y se pone rojo.
 */
function actuaSobreProcesos(proyecto) {
  const programa = readFileSync(join(RAIZ, rutaDe(proyecto), 'Program.cs'), 'utf8');
  if (!/\bAddOrquestadorDeclarado\s*\(/.test(programa)) return false;
  return flujosDe(proyecto).some((flujo) => Object.values(flujo.pasos ?? {})
    .some((paso) => typeof paso.proceso === 'string' && paso.proceso.trim() !== ''));
}

/**
 * El `kid` de la llave de identidad: LITERAL, y no `${SYNERGOS_IDENTITY_ACTIVE_KID}`.
 *
 * Compose interpola VALORES, no NOMBRES. Esto decia
 * `IdentityTokens__Keys__${SYNERGOS_IDENTITY_ACTIVE_KID:-k1}: …`, y el contenedor
 * recibia una variable que se llamaba literalmente asi, con el `${…}` dentro.
 * .NET parte ese nombre por el `:` de `:-k1`, el mapa de llaves quedaba VACIO y:
 *   · Api.Identity moria al arrancar, en bucle («IdentityTokens:Keys está vacío»);
 *   · los verificadores arrancaban SANOS y sin poder verificar ningun token.
 * Lo destapo el ensayo del despliegue (CMS 002-produccion, 2026-10-15): es la
 * primera vez que el stack de produccion se levanto entero. Ningun gate de texto
 * lo veia porque cada linea, leida sola, estaba bien.
 *
 * Rotar la llave desde `.env` exige otra forma de pasarla (ver
 * specs/002-produccion/necesidades-del-nucleo.md); hasta entonces, una sola llave
 * con nombre fijo. Lo vigila SalidaAProduccionTests: ningun NOMBRE de variable
 * del compose lleva `${`.
 */
const KID_DE_IDENTIDAD = 'k1';

/** La llave con la que una capacidad VERIFICA tokens de identidad, si los verifica. */
function entornoIdentidad(proyecto) {
  if (!verificaIdentidad(proyecto)) return '';
  return [
    '',
    '      # La llave con la que se COMPRUEBAN los tokens (HU #14). La misma que firma y',
    '      # en la MISMA seccion que en Api.Identity: con dos nombres, configurarla en uno',
    '      # y olvidarla en otro da un token valido que la capacidad rechaza.',
    '      #',
    '      # Sin `:?` a proposito: quien solo verifica arranca sin llave — es el camino del',
    '      # clon limpio. Y arranca SIN PODER verificar, que no es verificando mal: un token',
    '      # presentado ahi se rechaza con identity.token_not_verifiable, no se ignora.',
    `      IdentityTokens__Keys__${KID_DE_IDENTIDAD}: \${SYNERGOS_IDENTITY_SIGNING_KEY:-}`,
    `      IdentityTokens__ActiveKeyId: ${KID_DE_IDENTIDAD}`,
  ].join('\n');
}

/**
 * El abandono que DECLARA un orquestador en su `appsettings.json`
 * (`<Seccion>:Sweep:AbandonAfterMinutes`), o `null` si no lo declara.
 *
 * El compose ponia a los cinco `${SYNERGOS_ABANDON_AFTER_MINUTES:-60}`, y una
 * variable de entorno PISA el `appsettings.json`: el abandono de 15 minutos que
 * declaran Alquiler y Salud quedaba en 60 en produccion, sin que nada fallara (NP-1
 * de la linea 005, decidido el 2026-10-15). Hoy quien lo declara lo lleva al
 * compose como default de SU variable (`SYNERGOS_<SECCION>_ABANDON_AFTER_MINUTES`),
 * y quien no, sigue con la base comun de 60. Lo cruza SalidaAProduccionTests.
 */
function abandonoDeclarado(proyecto, seccion) {
  let crudo;
  try {
    crudo = readFileSync(join(RAIZ, rutaDe(proyecto), 'appsettings.json'), 'utf8');
  } catch {
    return null;
  }
  const config = JSON.parse(crudo.replace(/^﻿/, ''));
  // Las claves de IConfiguration no distinguen mayusculas: aca tampoco.
  const hijo = (o, k) => (o && typeof o === 'object'
    ? Object.entries(o).find(([clave]) => clave.toLowerCase() === k.toLowerCase())?.[1]
    : undefined);
  const valor = hijo(hijo(hijo(config, seccion), 'Sweep'), 'AbandonAfterMinutes');
  if (valor === undefined) return null;
  if (!Number.isInteger(valor) || valor <= 0) {
    throw new Error(`compose-gen: ${proyecto} declara ${seccion}:Sweep:AbandonAfterMinutes=${valor}; tiene que ser un entero positivo`);
  }
  return valor;
}

/** Las lineas de entorno propias de cada servicio. */
function entornoExtra(proyecto, disponibles) {
  const seccion = seccionConfig(proyecto);

  if (proyecto.startsWith('Synergos.Bff.')) {
    const caps = capacidadesDe(proyecto, disponibles);
    const desconocidas = caps.filter((c) => !disponibles.has(c));
    if (desconocidas.length > 0) {
      throw new Error(
        `compose-gen: ${proyecto} nombra capacidades que no existen: ${desconocidas.join(', ')}`);
    }

    const abandono = abandonoDeclarado(proyecto, seccion);
    const lineaAbandono = abandono === null
      ? `      ${seccion}__Sweep__AbandonAfterMinutes: \${SYNERGOS_ABANDON_AFTER_MINUTES:-60}`
      : `      ${seccion}__Sweep__AbandonAfterMinutes: \${SYNERGOS_${seccion.toUpperCase()}_ABANDON_AFTER_MINUTES:-${abandono}}`;

    const rutas = caps.flatMap((c) => [
      `      ${seccion}__Capabilities__${c}__BaseUrl: "http://api-${c}:8080"`,
      `      ${seccion}__Capabilities__${c}__ApiKey: \${SYNERGOS_API_KEY}`,
    ]);

    return [
      '',
      '      # ── A QUE CAPACIDADES LLEGA ─────────────────────────────────────────',
      '      # Sin esto, AddSagaMachinery cae a http://localhost/{cap}/ — que dentro',
      '      # del contenedor es EL PROPIO BFF. Arrancaria sano, pasaria su /health y',
      '      # fallaria TODAS las sagas. Por nombre de servicio, nunca localhost.',
      ...rutas,
      '',
      '      # El aviso cuando una compensacion se rinde tras ocho intentos. Sin esto',
      '      # queda visible en /v1/compensations con alertedAtUtc en nulo — degrada,',
      '      # no rompe, pero nadie se entera.',
      `      ${seccion}__Sweep__IntervalSeconds: \${SYNERGOS_SWEEP_INTERVAL_SECONDS:-60}`,
      '      # El abandono: el que declare el orquestador en su appsettings.json, con su',
      '      # propia variable; si no declara, la base comun (NP-1, 002-produccion).',
      lineaAbandono,
      '',
      '      # Cuantas veces se reintenta un AVISO colgado antes de rendirse (HU #29).',
      '      # Va en todos los orquestadores a proposito: elegir uno obligaria a decir',
      '      # cual, y el dia que ese host este caido nadie barreria. Que dos coincidan',
      '      # sobre el mismo envio no manda dos correos — la capacidad rechaza el',
      '      # reintento simultaneo con retry_in_flight.',
      `      ${seccion}__Sweep__DeliveryRetryCeiling: \${SYNERGOS_DELIVERY_RETRY_CEILING:-8}`,
      '',
      `      ${seccion}__Alerts__ToKind: \${SYNERGOS_ALERTS_TO_KIND:-${seccion.toLowerCase()}.guardia}`,
      `      ${seccion}__Alerts__ToId: \${SYNERGOS_ALERTS_TO_ID:-operaciones}`,
      `      ${seccion}__Alerts__Address: \${SYNERGOS_ALERTS_ADDRESS:-}`,
      ...(actuaSobreProcesos(proyecto) ? [
        '',
        '      # El catalogo de procesos (009, NP-1). Un flujo con un paso de procesos NO',
        '      # arranca sin el: es contra lo que se cruzan sus transiciones al arrancar.',
        '      # Es el MISMO fichero que provisionar.sh publica en Api.Workflow; viene del',
        '      # servidor y se monta abajo, en volumes.',
        `      ${seccion}__Procesos__Archivo: ${CATALOGO_EN_EL_CONTENEDOR}`,
      ] : []),
    ].join('\n');
  }

  if (proyecto.endsWith('.Payments')) {
    return [
      '',
      '      # Con que se cobra (HU #27). `logging` dice que si a todo y lo grita; con',
      '      # cualquier otro nombre y sin credencial la capacidad RECHAZA cada cobro a',
      '      # gritos. Lo que no existe es el stub sirviendo en silencio.',
      '      Payments__Provider: \${PAYMENTS_PROVIDER:-logging}',
      '',
      '      # Las cuatro credenciales de Wompi. Son cuatro y hacen cosas distintas:',
      '      # privada (consultas y devoluciones), publica (viaja en la URL del',
      '      # checkout), integridad (firma la transaccion) y eventos (verifica el',
      '      # webhook). La capacidad dice CUAL falta, no «no esta configurado».',
      '      Payments__wompi__ApiKey: \${PAYMENTS_WOMPI_API_KEY:-}',
      '      Payments__wompi__PublicKey: \${PAYMENTS_WOMPI_PUBLIC_KEY:-}',
      '      Payments__wompi__IntegritySecret: \${PAYMENTS_WOMPI_INTEGRITY_SECRET:-}',
      '      Payments__wompi__EventsSecret: \${PAYMENTS_WOMPI_EVENTS_SECRET:-}',
      '      Payments__wompi__BaseUrl: \${PAYMENTS_WOMPI_BASE_URL:-https://sandbox.wompi.co/v1/}',
      '      Payments__wompi__RedirectUrl: \${PAYMENTS_WOMPI_REDIRECT_URL:-}',
    ].join('\n') + entornoIdentidad(proyecto);
  }

  if (proyecto.endsWith('.Identity')) {
    return [
      '',
      '      # La llave que FIRMA los tokens de identidad (HU #14). NO es',
      '      # SYNERGOS_API_KEY: la compartida la tienen TODOS los servicios y solo',
      '      # dice «este proceso es de los nuestros». Si con ella se firmaran',
      '      # identidades, cualquiera de ellos fabricaria personas.',
      '      #',
      '      # Sin llave el servicio NO arranca — un Api.Identity que dice emitir',
      '      # identidades y no puede es peor que uno caido, porque parece que funciona.',
      `      IdentityTokens__Keys__${KID_DE_IDENTIDAD}: \${SYNERGOS_IDENTITY_SIGNING_KEY:?falta SYNERGOS_IDENTITY_SIGNING_KEY}`,
      `      IdentityTokens__ActiveKeyId: ${KID_DE_IDENTIDAD}`,
      '      IdentityTokens__LifetimeMinutes: \${SYNERGOS_IDENTITY_TOKEN_MINUTES:-15}',
      '      IdentityTokens__MaxSessionMinutes: \${SYNERGOS_IDENTITY_SESSION_MINUTES:-480}',
    ].join('\n');
  }

  // Las capacidades que VERIFICAN tokens (HU #14, rebanada 3). Misma llave que la
  // de firma y MISMA seccion que en Api.Identity: si aca se llamara distinto,
  // configurarla en uno y olvidarla en otro daria un token valido que la capacidad
  // rechaza, que es de los peores sintomas de diagnosticar porque todo «parece bien».
  //
  // Sin `:?` a proposito, al reves que en Api.Identity: quien solo verifica arranca
  // sin llave — es el camino del clon limpio, donde nadie presenta tokens todavia. Y
  // arranca sin poder verificar, que NO es lo mismo que verificando mal: un token
  // presentado ahi se rechaza con identity.token_not_verifiable, no se ignora.
  if (proyecto.endsWith('.Workflow')) {
    return [
      '',
      '      # De donde salen los roles de quien dispara una transicion (defecto #48).',
      '      # Los declarados en el cuerpo guardan contra el ACCIDENTE, no contra quien',
      '      # quiera saltarse la guarda: cualquiera con la llave compartida se asciende',
      '      # escribiendo una linea de JSON. Con esto en true, una transicion que exige',
      '      # rol SOLO acepta roles de un token verificado.',
      '      #',
      '      # Default false a proposito: encenderlo hoy romperia Gobierno (#44) y el',
      '      # seguimiento (#46), que mandan el rol a mano porque NADIE puede presentar un',
      '      # token todavia — el puente Member <-> Principal de la HU #14 no esta hecho.',
      '      Workflow__Roles__RequireVerifiedRoles: \${SYNERGOS_WORKFLOW_REQUIRE_VERIFIED_ROLES:-false}',
    ].join('\n') + entornoIdentidad(proyecto);
  }

  if (proyecto.endsWith('.Notifications')) {
    return [
      '',
      '      # El transporte real (ADR 0131). Faltaba desde que se escribio: el correo',
      '      # se documento en .env.example y el compose nunca lo pasaba, asi que la',
      '      # capacidad rechazaba cada envio en un servidor bien configurado.',
      '      Notifications__Resend__ApiKey: \${Notifications__Resend__ApiKey:-}',
      '      Notifications__Resend__From: \${Notifications__Resend__From:-}',
      '      Notifications__Resend__WebhookSecret: \${Notifications__Resend__WebhookSecret:-}',
    ].join('\n');
  }

  // Fallback: quien verifica tokens y no tiene bloque propio se lleva sólo la llave.
  // Va al FINAL a proposito — puesto arriba se comia el bloque de Api.Workflow, que
  // ademas de la llave necesita su postura de roles.
  //
  // Y el reverso muerde igual: una capacidad CON bloque propio que empiece a verificar
  // tokens no llega nunca hasta aca, asi que su `return` se come la llave en silencio.
  // Paso con Api.Payments al cablearle identidad (HU #14): el bloque de Wompi retornaba
  // antes y el compose la dejaba sin `IdentityTokens__Keys` — o sea arrancando bien y
  // rechazando el primer token que le presentaran. Por eso los bloques propios de quien
  // verifica CONCATENAN entornoIdentidad() en vez de devolver a secas. Lo caza el gate
  // de IdentityGateTests, que deriva la lista del disco y no de aca.
  return entornoIdentidad(proyecto);
}

/**
 * El comentario del bloque `deploy:` — distinto para una capacidad y para un
 * orquestador, porque desde el #112 no es verdad lo mismo de los dos.
 *
 * ESTA LINEA DECIA OTRA COSA, VEINTICUATRO VECES, Y HABIA CADUCADO (#152):
 * «NO SUBIR DE 1. JsonCollectionStore tiene un lock de PROCESO: dos instancias
 * se pisan, y no da error — corrompe». Era cierto, y el #112 lo desmonto: el
 * almacen paso a un fichero por documento y `StoreWriteGate` subio el turno de
 * escritura a proceso cruzado. Medido en vivo alli con dos `Api.Inventory`
 * sobre el mismo volumen y 400 ajustes relativos disparados de a dos — sin
 * turno: 400 respuestas 200 y 268 unidades; con turno: 400 y 400.
 *
 * Nadie volvio a este fichero, asi que durante varias olas le dijo a quien lo
 * leyera que no hiciera la unica cosa que aquella HU construyo, y con la razon
 * equivocada. Un gate que afirma de mas no se pone rojo: SE CUMPLE.
 *
 * Lo que se quita no es el `1`: es la PROHIBICION. Una cosa es «hoy no hace
 * falta» y otra «no se puede».
 */
function comentarioDeReplicas(proyecto) {
  const comun = [
    '      # UNA porque hoy no hace falta otra, NO porque no se pueda (#152).',
    '      #',
  ];

  if (proyecto.startsWith('Synergos.Api.')) {
    // Se LEE de su `Program.cs`, no se afirma de las veinte. Escribirlo plano habria
    // sido el mismo defecto que este cambio viene a quitar, una capa mas abajo:
    // `Api.Sessions` NO enchufa el turno, asi que el compose le estaria diciendo a
    // quien lo lea que puede subirla — y es justamente la unica donde importa.
    if (enchufaTurnoDeEscritura(proyecto)) {
      return [
        ...comun,
        '      # Esta capacidad enchufa el turno de escritura (StoreWriteGate), asi que',
        '      # dos replicas conviven: almacen por documento mas turno entre procesos.',
        '      # Subirlo es legitimo el dia que el trafico lo pida.',
      ].join('\n');
    }

    // Y aqui se dice el HECHO medido y no una razon: por que esta capacidad puede
    // pasarse sin turno es una propiedad de su almacen que este generador no puede
    // leer, asi que inventarla seria volver a afirmar de mas. La razon vive —una por
    // servicio y con su nombre— en el censo de `ComposeStackTests`, que es lo que
    // rompe el build si alguien sube a dos una que no deba.
    return [
      ...comun,
      '      # Esta capacidad NO enchufa el turno de escritura (StoreWriteGate). Que eso',
      '      # sea correcto o sea un cableado que falta lo decide el censo de',
      '      # `ComposeStackTests`, donde esta escrita la razon de cada exencion; sin una',
      '      # fila ahi, subirla de 1 rompe el build.',
    ].join('\n');
  }

  return [
    ...comun,
    '      # Y aqui SI hay que dejarlo en 1: los orquestadores no tienen turno de',
    '      # escritura, y no es olvido. Dentro de un paso de saga hay llamadas HTTP,',
    '      # asi que un turno de orquestador entero dejaria toda compra haciendo cola',
    '      # detras de la que espera a la pasarela — cambiar un defecto raro por uno',
    '      # seguro. Lo que corresponde es un turno POR SAGA, del tamano de ISagaLease,',
    '      # y es otro trabajo (CLAUDE.md §11). Con dos replicas hoy, dos que avancen',
    '      # la MISMA saga pierden una escritura, sin excepcion y sin log.',
  ].join('\n');
}

// ── El bloque de un servicio del árbol ───────────────────────────────────────
//
// Todos idénticos salvo el nombre. Que sean idénticos ES la propiedad: el día
// que uno necesite algo distinto, se ve en el diff del generador y no escondido
// en la línea 400 de un YAML.
function bloqueServicio(proyecto, disponibles) {
  const nombre = nombreServicio(proyecto);
  const seccion = seccionConfig(proyecto);

  // La sintaxis LARGA y `create_host_path: false`, al reves que el Caddyfile: con
  // la corta, un fichero que el despliegue no copio se convierte en un DIRECTORIO
  // vacio con su nombre, el orquestador lee una carpeta y muere, y la carpeta se
  // queda ahi para el despliegue siguiente. Asi, compose se niega a arrancar y
  // dice que falta.
  const catalogo = proyecto.startsWith('Synergos.Bff.') && actuaSobreProcesos(proyecto) ? `
      # El catalogo de procesos, del servidor y de solo lectura (ver arriba).
      - type: bind
        source: ${CATALOGO_EN_EL_SERVIDOR}
        target: ${CATALOGO_EN_EL_CONTENEDOR}
        read_only: true
        bind:
          create_host_path: false` : '';

  return `  ${nombre}:
    image: ${imagen(proyecto)}
    restart: unless-stopped
    networks: [interna]
    # SIN \`ports\`: esta capacidad NO se expone a internet. La protege una llave
    # compartida que CLAUDE.md §11 dice claramente que "no es identidad" —
    # publicarla seria contradecir por configuracion lo que el codigo dice de si
    # mismo. Se alcanza por nombre de servicio desde la red interna.
    environment:
      ${seccion}__ApiKey: \${SYNERGOS_API_KEY:?falta SYNERGOS_API_KEY}
      ${seccion}__Storage__Root: /app/data/${seccion.toLowerCase()}${entornoExtra(proyecto, disponibles)}
    volumes:
      # SIN ESTO, CADA DESPLIEGUE BORRA LOS DATOS. No falla y no avisa: el
      # contenedor nuevo arranca con el directorio vacio y la capacidad se
      # comporta como recien instalada.
      - ${nombre}-data:/app/data${catalogo}
    deploy:
${comentarioDeReplicas(proyecto)}
      replicas: 1
`;
}

// ── El fichero entero ────────────────────────────────────────────────────────
function generar() {
  const proyectos = servicios(RAIZ);
  if (proyectos.length === 0) throw new Error('compose-gen: no se encontró ningún servicio');

  // Las cifras de la cabecera se DERIVAN de lo que hay en el disco. Escritas a
  // mano decían «20 capacidades, 2 orquestadores» con cuatro orquestadores ya
  // construidos: Bff.Eventos y Bff.Viajes entraron y nadie volvió a esa línea
  // (#114). Es la misma razón por la que la matriz de imágenes tampoco se
  // escribe: una lista a mano se desincroniza el día que nadie mira.
  const capacidades = proyectos.filter((p) => p.startsWith('Synergos.Api.'));
  const orquestadores = proyectos.filter((p) => p.startsWith('Synergos.Bff.'));

  // `Api.Notifications` recibe el webhook del proveedor de correo (ADR 0131), y
  // es lo UNICO del arbol de servicios alcanzable desde fuera. Se busca en vez
  // de cablearse para que el dia que cambie de nombre esto falle acá y no en
  // produccion.
  const notificaciones = proyectos.find((p) => p.endsWith('.Notifications'));
  if (!notificaciones) throw new Error('compose-gen: no está Synergos.Api.Notifications, que recibe el webhook');

  const sesiones = proyectos.find((p) => p.endsWith('.Sessions'));
  if (!sesiones) throw new Error('compose-gen: no está Synergos.Api.Sessions, que consume el CMS');

  const cabecera = `# GENERADO POR tools/compose-gen.mjs — NO EDITAR A MANO.
#
# Se regenera con \`node tools/compose-gen.mjs\` y hay un gate que verifica que
# esté al día (ComposeStackTests). Editarlo a mano funciona hasta el siguiente
# \`compose-gen\`, que lo pisa sin avisar.
#
# El producto entero: el CMS, las ${capacidades.length} capacidades, los ${orquestadores.length} orquestadores y un proxy.
#
#   docker compose -f compose.prod.yml up -d
#
# Lo que hay que tener en el entorno (ver .env.example):
#   SYNERGOS_REGISTRY  ghcr.io/cherced-dev
#   SYNERGOS_TAG       el SHA del commit que se despliega — NUNCA \`latest\`
#   SYNERGOS_API_KEY   la llave compartida entre servicios
#   SYNERGOS_DOMAIN    el dominio publico
#
# ⚠️ UNA INSTANCIA POR CAPACIDAD, Y PARADA ANTES DE ARRANQUE.
# Casi todas las ${capacidades.length} capacidades guardan en fichero JSON con un lock
# de PROCESO. Dos instancias se pisan y NO dan error: corrompen. Un rolling
# deploy son dos instancias a la vez, asi que el despliegue "normal" de
# cualquier plataforma moderna rompe esto. Mientras no cambie el almacen
# (epica #2), no se toca.

name: synergos

networks:
  # Una sola red, y sin \`ports\` en nada que no sea el proxy: lo que no se
  # publica, no se alcanza desde internet. Es la unica frontera que hay.
  interna:
    driver: bridge

services:
  # ── El portero ────────────────────────────────────────────────────────────
  proxy:
    image: caddy:2-alpine
    restart: unless-stopped
    networks: [interna]
    ports:
      - "80:80"
      - "443:443"
    environment:
      SYNERGOS_DOMAIN: \${SYNERGOS_DOMAIN:?falta SYNERGOS_DOMAIN}
    volumes:
      - ./Caddyfile:/etc/caddy/Caddyfile:ro
      # Los certificados. Sin persistirlos, cada despliegue pide unos nuevos a
      # Let's Encrypt y se choca con su limite de peticiones — que se nota como
      # "el sitio dejo de tener HTTPS" varias horas.
      - caddy-data:/data
      - caddy-config:/config
    depends_on:
      cms:
        condition: service_healthy

  # ── El CMS ────────────────────────────────────────────────────────────────
  cms:
    image: \${SYNERGOS_REGISTRY}/synergos-cms:\${SYNERGOS_TAG}
    restart: unless-stopped
    networks: [interna]
    environment:
      ASPNETCORE_ENVIRONMENT: Docker

      # La siembra de desarrollo, APAGADA — y va acá y no sólo en el perfil.
      #
      # appsettings.Docker.json la trae encendida, y ASPNETCORE_ENVIRONMENT
      # Docker es justo el perfil con el que corre PRODUCCION: los catorce
      # endpoints de DevController son [AllowAnonymous], así que
      # POST /dev/clear-all-content quedaba alcanzable desde internet, sin
      # autenticar, para borrar el contenido entero (#113).
      #
      # El XML-doc del controller dice «no-op en prod» — cierto si el flag esta
      # off, y el despliegue no lo apagaba. Es la forma de #72 y #82: la
      # propiedad que el codigo anuncia como su salvaguarda es la que no se
      # cumple. Lo apaga el despliegue porque el despliegue es quien sabe que
      # esto es produccion; el perfil lo sigue trayendo encendido para que un
      # docker compose de desarrollo siga sirviendo la siembra.
      Synergos__DevSeed__Enabled: "false"
      # La URL publica va en WebRouting, NO en Global (#159). Esto decia
      # Umbraco__CMS__Global__UmbracoApplicationUrl y el binder de .NET descarta en
      # silencio lo que no mapea, asi que quedaba puesto el valor del perfil
      # (http://localhost:8080/) y el KeepAliveJob escribia «No umbracoApplicationUrl
      # for service (yet), skip» cada minuto. Lo cruza ClavesDeUmbracoTests.
      Umbraco__CMS__WebRouting__UmbracoApplicationUrl: "https://\${SYNERGOS_DOMAIN}/"
      Synergos__Notifications__PublicBaseUrl: "https://\${SYNERGOS_DOMAIN}"
      Synergos__Cart__SecretKey: \${SYNERGOS_CART_SECRET:?falta SYNERGOS_CART_SECRET}

      # LA CONTRASEÑA DEL ADMINISTRADOR, del entorno y con \`:?\` (#150).
      #
      # Es el gemelo exacto del bloque de arriba: \`appsettings.Docker.json\` traia
      # \`"UnattendedUserPassword": "…"\` junto a \`InstallUnattended: true\`, y este
      # perfil es el que corre PRODUCCION. O sea que el admin del backoffice del
      # sitio desplegado se creaba con una clave publicada en un repo publico.
      #
      # El #113 encontro UNA clave que este perfil traia mal para produccion y la
      # apago aca; la pregunta que faltaba hacerse es que MAS traia, y la
      # respuesta era la credencial. Hoy no esta en ningun appsettings: si falta
      # la variable, el arranque lanza nombrandola (CredencialDelAdministrador).
      Umbraco__CMS__Unattended__UnattendedUserPassword: \${SYNERGOS_ADMIN_PASSWORD:?falta SYNERGOS_ADMIN_PASSWORD}

      # El correo del admin SI tiene default y no se exige, y la diferencia es
      # que no es un secreto: \`admin@synergos.local\` no recibe nada y saberlo no
      # abre ninguna puerta. Exigirlo seria una variable mas en el .env a cambio
      # de nada — se deja pisable para quien quiera un correo real.
      Umbraco__CMS__Unattended__UnattendedUserEmail: \${SYNERGOS_ADMIN_EMAIL:-admin@synergos.local}

      # La analitica de busqueda, contra Api.Sessions (ADR 0130) — su unico
      # consumidor es este. Por nombre de servicio, no por localhost: dentro de la
      # red de Docker, localhost es el propio contenedor del CMS.
      #
      # El modo se llama Api, como el de toda capacidad (#177). Esto decia Http y
      # el composer solo entendia Sessions: cualquier otra palabra caia EN SILENCIO
      # al disco del contenedor, y Api.Sessions no recibia ni un evento. Hoy un
      # modo desconocido no arranca, y ModosDelComposeTests cruza cada Mode de
      # este fichero contra lo que su composer reconoce.
      Synergos__SearchAnalytics__Mode: Api
      Synergos__SearchAnalytics__BaseUrl: "http://${nombreServicio(sesiones)}:8080"
      Synergos__SearchAnalytics__ApiKey: \${SYNERGOS_API_KEY}

      # El CDN (ADR 0132). Sin PublicBaseUrl se queda en Stub y los elementSyn*
      # emiten su comentario de relleno — degradado y visible, no roto.
      Synergos__BundleRegistry__Mode: \${SYNERGOS_CDN_MODE:-Stub}
      Synergos__BundleRegistry__PublicBaseUrl: \${SYNERGOS_CDN_URL:-}

      # Contra quien compra la tienda (HU #24) y contra quien agenda la cita
      # (HU #25). El MODO sale del entorno; las direcciones NO — dentro de esta
      # red son fijas, y hacerlas configurables solo invita a que alguien ponga
      # localhost, que aca es el propio contenedor del CMS.
      #
      # El default de los dos es Stub: un despliegue que no lo diga sirve los
      # motores en proceso, igual que un clon limpio.
      Synergos__Tienda__Mode: \${SYNERGOS_TIENDA_MODE:-Stub}
      Synergos__Tienda__BaseUrl: "http://bff-tienda:8080"
      Synergos__Tienda__CartBaseUrl: "http://api-cart:8080"
      Synergos__Tienda__ApiKey: \${SYNERGOS_API_KEY}
      Synergos__Tienda__Carrier: \${SYNERGOS_TIENDA_CARRIER:-default}

      Synergos__Salud__Mode: \${SYNERGOS_SALUD_MODE:-Stub}
      Synergos__Salud__BaseUrl: "http://bff-salud:8080"
      Synergos__Salud__ApiKey: \${SYNERGOS_API_KEY}

      # Y contra quien se aparta la visita al inmueble (HU #33a). Aca el modo se
      # llama 'Api' y no 'Bff': una visita no se cobra, asi que toca UNA sola
      # capacidad y va DIRECTO a Api.Booking. Un orquestador seria una saga de un
      # paso. Hay gate (RealtyWiringTests) por si algun dia le entra un cobro.
      Synergos__Realty__Mode: \${SYNERGOS_REALTY_MODE:-Stub}
      Synergos__Realty__BaseUrl: "http://api-booking:8080"
      Synergos__Realty__ApiKey: \${SYNERGOS_API_KEY}

      # Y contra quien se compran las entradas (HU #35). Aca vuelve a decir 'Bff'
      # porque SI hay algo que deshacer: si el cobro falla hay que soltar el aforo
      # apartado, y si el consumo falla despues de capturar hay que devolver la
      # plata. Lo que NO viaja es el artefacto: la entrada, su QR y el check-in se
      # quedan en el CMS, donde vive el firmante.
      Synergos__Eventos__Mode: \${SYNERGOS_EVENTOS_MODE:-Stub}
      Synergos__Eventos__BaseUrl: "http://bff-eventos:8080"
      Synergos__Eventos__ApiKey: \${SYNERGOS_API_KEY}

      # Y el ARTEFACTO, que NO viaja: el secreto con el que se firma el QR de la entrada.
      # Vacio no es "no firmar" — el host genera una llave y la guarda cifrada en
      # cms-dpkeys — pero entonces NO se puede rotar, y ese es el unico camino para
      # compartirla entre instalaciones. Hasta el #154 esta variable no existia, asi que
      # ponerla en el .env del servidor no llegaba al contenedor: una clave que nadie lee.
      Synergos__Eventos__Ticket__SigningSecret: \${SYNERGOS_EVENTOS_TICKET_SECRET:-}

      # Su gemelo de Hoteles (D-006-H2): el secreto con que se firma la llave del enlace de «Mi reserva».
      # El mismo trato —vacio no es "no firmar": el host genera la llave y la guarda cifrada en
      # cms-dpkeys—, y por la misma razon se pone en el .env para poder rotarla.
      Synergos__Viajes__Reserva__SigningSecret: \${SYNERGOS_VIAJES_RESERVA_SECRET:-}

      # Y contra quien se reserva un viaje (HU #36 + #40). Cruza las DOS vias: la
      # reserva de hotel y el carrito multi-producto, que pide confirmacion
      # PARCIAL y ordena la devolucion de lo que no se cumplio. Encenderlo exige
      # ademas cargar el precio en Api.Pricing y el recurso en Api.Booking por
      # cada oferta que se venda — ver .env.example.
      Synergos__Viajes__Mode: \${SYNERGOS_VIAJES_MODE:-Stub}
      Synergos__Viajes__BaseUrl: "http://bff-viajes:8080"
      Synergos__Viajes__ApiKey: \${SYNERGOS_API_KEY}

      # Y contra quien se alquila un equipo (HU #147). Dice Bff por la MISMA razon
      # que Eventos y por una mas: hay dos cobros con vidas distintas — el alquiler
      # se captura al reservar y la GARANTIA se autoriza y se queda sin capturar
      # mientras el equipo esta fuera. Si el segundo falla hay que soltar la ventana
      # Y anular el primero. Encenderlo exige cargar el recurso en Api.Booking por
      # cada unidad que se alquile — ver .env.example.
      Synergos__Alquiler__Mode: \${SYNERGOS_ALQUILER_MODE:-Stub}
      Synergos__Alquiler__BaseUrl: "http://bff-alquiler:8080"
      Synergos__Alquiler__ApiKey: \${SYNERGOS_API_KEY}

      # El tope de dias de un alquiler, y NO es prudencia: es la vida de una
      # autorizacion de pago. Mas largo que eso y la retencion de la garantia llega
      # vencida al dia de la devolucion — nada que anular, nada que capturar, la
      # garantia perdida y nada fallando. Cero lo rechaza el composer al arrancar.
      Synergos__Alquiler__MaxRentalDays: \${SYNERGOS_ALQUILER_MAX_DAYS:-30}

      # Y los cuatro orquestadores que el CMS de produccion no conocia (P7 C, lote 15,
      # 2026-11-01): Educacion, Gobierno, Propiedades y Reservas arrancaban en este compose
      # sin que nadie les hablara. Ahora el CMS sabe donde viven, como de los otros cinco,
      # y la puerta queda disponible para el sitio que la declare; para el usuario no
      # cambia nada, porque sus flujos se quedan en el camino que tenian.
      #
      # Medido el 2026-11-01, con la copia sobre la base reconstruida, antes y despues:
      #   - la matricula, la visita y la radicacion siguen en «directa» con la direccion puesta:
      #     su seccion de negocio declara «directa» por defecto (NegocioDeRealty y sus pares),
      #     y lo que declara el sitio gana a la regla de la puerta. No hace falta declarar nada;
      #   - los posteriores (la devolucion de matriculas, la cancelacion de la visita y los
      #     actos del funcionario) no eligen camino: siguen el de su original;
      #   - Reservas SI cambiaria: su regla es «puerta si abre» (no tiene directa). Fue apagada
      #     hasta su pase en vivo, como pidio 011; desde D-011-R4 (2026-12-04, «Encender la
      #     reserva») va por la puerta, con la copia que lo dice en la misma tanda. Si la puerta
      #     no abre el flujo, el bloque dice «no disponible» y ofrece el enlace alternativo del
      #     editor. Y va aca, no en appsettings.json: en desarrollo y en las pilotos la direccion
      #     la pone quien arranca la copia, contando con la puerta.
      Synergos__Educacion__BaseUrl: "http://bff-educacion:8080"
      Synergos__Educacion__ApiKey: \${SYNERGOS_API_KEY}
      Synergos__Gobierno__BaseUrl: "http://bff-gobierno:8080"
      Synergos__Gobierno__ApiKey: \${SYNERGOS_API_KEY}
      Synergos__Propiedades__BaseUrl: "http://bff-propiedades:8080"
      Synergos__Propiedades__ApiKey: \${SYNERGOS_API_KEY}
      Synergos__Reservas__BaseUrl: "http://bff-reservas:8080"
      Synergos__Reservas__ApiKey: \${SYNERGOS_API_KEY}
      Synergos__Features__Reserva__Camino: puerta

      # Y el ARTEFACTO, que NO viaja: el secreto con que se sella el contrato. Mismo
      # trato que el QR de la entrada y el id del diploma (#154) — vacio no es «no
      # firmar», el host genera una llave y la guarda cifrada en cms-dpkeys, pero
      # entonces NO se puede rotar ni llevar a otra instalacion.
      Synergos__Alquiler__Agreement__SigningSecret: \${SYNERGOS_ALQUILER_AGREEMENT_SECRET:-}

      # Quien custodia la llave del contrato (linea 005, research R11). Local por
      # defecto: la de arriba. Api sella en Api.Signing con su PROPIO proposito y
      # el local sigue comprobando los contratos de antes. Con Api.Signing caido el
      # contrato sale con el sello pendiente y se sella al leerlo, nunca con la
      # llave local. La seccion Signing va puesta en los dos modos: asi, de vuelta
      # a Local, lo que sello Api.Signing se sigue comprobando — ver .env.example.
      Synergos__Alquiler__Agreement__Mode: \${SYNERGOS_ALQUILER_AGREEMENT_MODE:-Local}
      Synergos__Alquiler__Agreement__Signing__BaseUrl: "http://api-signing:8080"
      Synergos__Alquiler__Agreement__Signing__ApiKey: \${SYNERGOS_API_KEY}

      # Contra que avanza un expediente (HU #44). Dice Api y no Bff, igual que la
      # visita al inmueble: decidir es UN paso, sin plata en medio y sin nada que
      # deshacer si algo falla. Un orquestador seria una saga de un paso.
      #
      # Encenderlo exige PUBLICAR LA DEFINICION en Api.Workflow (POST /v1/definitions)
      # — ver .env.example. Sin ella, decidir se rechaza con definition_not_found, que
      # es mejor que adivinar un proceso.
      # Quien custodia la llave que identifica un diploma (hallazgo #45). Lo que se
      # gana es la CUSTODIA: rotar y RETIRAR una llave, que la local no sabe hacer.
      # El firmante local NO se descarta — queda verificando los ids emitidos antes
      # del cableado, o cada QR ya impreso dejaria de valer.
      #
      # Encenderlo exige crear la llave en Api.Signing (POST /v1/keys con
      # purpose=academy.certificate) — ver .env.example.
      Synergos__Academy__Mode: \${SYNERGOS_ACADEMY_MODE:-Stub}
      Synergos__Academy__BaseUrl: "http://api-signing:8080"
      Synergos__Academy__ApiKey: \${SYNERGOS_API_KEY}
      Synergos__Academy__SealPurpose: \${SYNERGOS_ACADEMY_SEAL_PURPOSE:-academy.certificate}

      # Y su gemelo del eje 3, por la misma razon y con un precio mas alto: CLAUDE.md §11
      # dice que este secreto es lo UNICO que el respaldo no puede regenerar —sin el, los
      # diplomas ya emitidos dejan de verificar— y que "va donde va la identidad", o sea en
      # el .env del servidor. No llegaba al contenedor (#154).
      Synergos__Academy__CertificateSigningSecret: \${SYNERGOS_ACADEMY_CERT_SECRET:-}

      # Si el CMS presenta identidad verificable de quien actua (HU #14). Va acá
      # y no en el bloque de Gobierno porque quien actua no es asunto de un
      # vertical: el segundo consumidor tiene que encontrarlo registrado. Con la
      # capacidad caida NO se para nada — sin token se sigue declarando.
      Synergos__Identity__Mode: \${SYNERGOS_IDENTITY_MODE:-Stub}
      Synergos__Identity__BaseUrl: "http://api-identity:8080"
      Synergos__Identity__ApiKey: \${SYNERGOS_API_KEY}

      # Contra quien se cobra (#27). SON DOS interruptores y son dos ALCANCES:
      # Synergos__Payments__Mode cambia el seam ENTERO —los ocho consumidores del
      # motor en proceso— y el CMS SE NIEGA A ARRANCAR con el puesto en Api si
      # Tienda, Salud, Eventos o Viajes siguen comprando de este lado: esos
      # flujos apartan, cobran y confirman en varios pasos y aqui no hay donde
      # anotar una compensacion pendiente. La tasa de un tramite va por el suyo
      # —Synergos__Gob__Payments__Mode— porque radicar NO compone: el motor
      # decide no abortar el tramite si la captura no sale.
      Synergos__Payments__Mode: \${SYNERGOS_PAYMENTS_MODE:-Engine}
      Synergos__Payments__BaseUrl: "http://api-payments:8080"
      Synergos__Payments__ApiKey: \${SYNERGOS_API_KEY}

      Synergos__Gob__Payments__Mode: \${SYNERGOS_GOB_PAYMENTS_MODE:-Local}
      Synergos__Gob__Payments__BaseUrl: "http://api-payments:8080"
      Synergos__Gob__Payments__ApiKey: \${SYNERGOS_API_KEY}

      Synergos__Gob__Mode: \${SYNERGOS_GOB_MODE:-Stub}
      Synergos__Gob__BaseUrl: "http://api-workflow:8080"
      Synergos__Gob__ApiKey: \${SYNERGOS_API_KEY}
      # El default es el del CODIGO (GobSettings.DefinitionKey, la v2). Decia gov.tramite,
      # y con Synergos__Gob__Mode=Api el CMS de produccion habria seguido abriendo
      # expedientes con la v1 aunque el codigo ya dijera v2 (009, NP-1 b). provisionar.sh
      # publica las dos del catalogo, asi que las dos existen en Api.Workflow.
      Synergos__Gob__DefinitionKey: \${SYNERGOS_GOB_DEFINITION:-gov.tramite.v2}

      # Contra que se pone un acto administrativo en conocimiento (HU #62). Va por
      # SU PROPIO interruptor: notificar es Api.Messaging y decidir es Api.Workflow,
      # y un despliegue puede querer una sin la otra. Con la capacidad caida no se
      # notifica ni se abre —no se da por notificado en silencio— pero la bandeja
      # del ciudadano se sigue viendo, porque se lee de este lado.
      Synergos__Gob__Notifications__Mode: \${SYNERGOS_GOB_NOTIFICATIONS_MODE:-Local}
      Synergos__Gob__Notifications__BaseUrl: "http://api-messaging:8080"
      Synergos__Gob__Notifications__ApiKey: \${SYNERGOS_API_KEY}
      Synergos__Gob__Notifications__EntityKind: \${SYNERGOS_GOB_ENTITY_KIND:-gov.entidad}
      Synergos__Gob__Notifications__EntityId: \${SYNERGOS_GOB_ENTITY_ID:-ventanilla}

      # Si el asiento de la bitacora ademas sale de esta maquina (HU #15). El
      # JSONL de App_Data NO se sustituye: envuelve, y sigue siendo el modelo de
      # lectura — con Api.Audit caida el administrador SIGUE viendo que paso, y
      # lo que se para es que el asiento salga. Si el reenvio no llega, queda
      # escrito localmente que no llego. El correo de quien actuo no viaja:
      # viaja un seudonimo.
      #
      # En produccion va a Api.Audit para todas las verticales (D-003-I2-3,
      # 2026-11-04): por eso el default de ESTE compose es Api. El desarrollo y
      # las pilotos no corren este compose y siguen en Local (el default del CMS).
      Synergos__Audit__Mode: \${SYNERGOS_AUDIT_MODE:-Api}
      Synergos__Audit__BaseUrl: "http://api-audit:8080"
      Synergos__Audit__ApiKey: \${SYNERGOS_API_KEY}
      Synergos__Audit__ActorKind: \${SYNERGOS_AUDIT_ACTOR_KIND:-cms.actor}
      Synergos__Audit__TargetKind: \${SYNERGOS_AUDIT_TARGET_KIND:-cms.recurso}

      # Donde lee la guardia clinica el permiso del paciente (003-salud-cita, I2
      # T054). Con Api manda Api.Consent y el libro local deja de decidir; si la
      # capacidad no contesta, el acceso a la historia se niega y el resto del
      # sitio sigue. Sin BaseUrl el CMS no adivina un puerto y niega todo: por eso
      # la direccion va escrita aqui y no en el .env.
      #
      # En produccion va a Api.Consent (D-003-I2-6, 2026-11-13): por eso el
      # default de ESTE compose es Api. El desarrollo y las pilotos no corren este
      # compose y siguen en Local (el default del CMS, la vuelta atras).
      Synergos__Consent__Mode: \${SYNERGOS_CONSENT_MODE:-Api}
      Synergos__Consent__BaseUrl: "http://api-consent:8080"
      Synergos__Consent__ApiKey: \${SYNERGOS_API_KEY}

      # Donde viven las denuncias y sus decisiones (012-blogs-social, I5). Con Api
      # los casos van a Api.Moderation y retirar lo sigue haciendo el CMS; si la
      # capacidad no contesta, denunciar y la cola dicen que no se pudo. Sin
      # BaseUrl el CMS no adivina un puerto: por eso la direccion va escrita aqui.
      #
      # El default de ESTE compose es Local (el almacen comun del CMS) hasta que
      # se decida encenderla en produccion: es la vuelta atras.
      Synergos__Moderation__Mode: \${SYNERGOS_MODERATION_MODE:-Local}
      Synergos__Moderation__BaseUrl: "http://api-moderation:8080"
      Synergos__Moderation__ApiKey: \${SYNERGOS_API_KEY}

      # Contra que se valida el avance de un pedido (HU #46). Los cuatro dominios
      # comparten esta seccion y cada uno pide SU definicion: tracking.shop,
      # tracking.travel, tracking.events, tracking.academy. Una compartida leeria
      # la etapa de un dominio contra el pipeline de otro — «enviado» convertido
      # en «matriculado» sin que nada falle.
      #
      # Encenderlo exige publicar LAS CUATRO definiciones — ver .env.example. Y
      # ojo: leer el timeline NO sale a la red, asi que con la capacidad caida se
      # sigue viendo donde va un pedido; solo se para avanzarlo.
      Synergos__Tracking__Mode: \${SYNERGOS_TRACKING_MODE:-Stub}
      Synergos__Tracking__BaseUrl: "http://api-workflow:8080"
      Synergos__Tracking__ApiKey: \${SYNERGOS_API_KEY}
      Synergos__Tracking__DefinitionPrefix: \${SYNERGOS_TRACKING_PREFIX:-tracking}
    volumes:
      - cms-db:/app/umbraco/Data
      - cms-logs:/app/umbraco/Logs
      - cms-appdata:/app/App_Data
      - cms-media:/app/wwwroot/media
      # Sin esto, cada despliegue desloguea el backoffice y rompe los secretos
      # TOTP de los members (ADR 0084).
      - cms-dpkeys:/root/.aspnet/DataProtection-Keys
    depends_on:
      ${nombreServicio(sesiones)}:
        # Por salud y no por \`sleep\`: el CMS pregunta a Sessions al arrancar, y
        # un arranque por temporizador acierta hasta el dia que la maquina esta
        # cargada.
        condition: service_healthy
    deploy:
      replicas: 1

  # ── El arbol de servicios ─────────────────────────────────────────────────
`;

  // Las capacidades que EXISTEN, para que un orquestador no pueda nombrar una
  // que no está: seria una URL a un servicio inexistente, y el fallo saldria en
  // produccion y no acá.
  const disponibles = new Set(
    proyectos
      .filter((p) => p.startsWith('Synergos.Api.'))
      .map((p) => seccionConfig(p).toLowerCase()));

  const cuerpo = proyectos.map((p) => bloqueServicio(p, disponibles)).join('\n');

  const volumenes = [
    'cms-db', 'cms-logs', 'cms-appdata', 'cms-media', 'cms-dpkeys',
    'caddy-data', 'caddy-config',
    ...proyectos.map((p) => `${nombreServicio(p)}-data`),
  ];

  const pie = `
volumes:
${volumenes.map((v) => `  ${v}:`).join('\n')}
`;

  return cabecera + cuerpo + pie;
}

// ── Salida ───────────────────────────────────────────────────────────────────
const generado = generar();

if (CHECK) {
  let actual = '';
  try { actual = readFileSync(DESTINO, 'utf-8'); } catch { /* no existe */ }

  // El fin de línea NO es contenido acá, y compararlo crudo hacía que el gate acusara de
  // «no está al día» a un fichero que lo estaba. En un checkout Windows con `core.autocrlf`
  // el fichero en disco es CRLF y este generador emite LF: difieren en un byte por línea y
  // en ninguno de los que importan. Medido: `tr -d '\r'` sobre el comiteado daba un fichero
  // IDÉNTICO al generado, y aun así el gate salía rojo en cada corrida.
  //
  // Se normaliza SOLO el salto de línea, a propósito. Cualquier otra tolerancia —espacios,
  // orden, mayúsculas— dejaría pasar justo lo que este gate existe para cazar: un servicio
  // que se añadió y que nadie regeneró, y que por eso no se despliega.
  const sinCR = (t) => t.replace(/\r\n/g, '\n');

  if (sinCR(actual) !== sinCR(generado)) {
    console.error(
      '[compose-gen] ✗ compose.prod.yml no está al día.\n' +
      '  → Corré: node tools/compose-gen.mjs\n' +
      '  Pasa cuando se añade una capacidad y nadie regenera: el servicio nuevo\n' +
      '  simplemente NO se despliega. No falla — falta.',
    );
    process.exit(1);
  }
  console.log('[compose-gen] ✓ compose.prod.yml al día');
} else {
  writeFileSync(DESTINO, generado);
  console.log(`[compose-gen] ✓ escrito ${DESTINO}`);
}
