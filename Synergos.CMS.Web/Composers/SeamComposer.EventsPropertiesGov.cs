using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Notifications;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.Catalog;
using Synergos.CMS.Web.Services.Gobierno;
using Umbraco.Cms.Core.Notifications;

namespace Synergos.CMS.Web.Composers;

public sealed partial class SeamComposer
{
    private static void ComposeEventsPropertiesAndGov(IUmbracoBuilder builder)
    {
        var services = builder.Services;

        // La configuración de negocio de el portal de trámites (ADR 0137, escala #196): dónde vive su API,
        // por sitio. La lee el resolver del elemento.
        services.AddSeccionDeNegocio<GovFeatureSettings, NegocioDeGov>(
            builder.Config.GetSection("Synergos:Features:Gov"));

        // OLA 6 Eventos — plataforma de eventos enterprise (doc eventos-app-spec).
        // Tres seams stub-first, aditivos (no tocan Booking/Travel/Shop/Blogs/Educación/
        // Healthcare). ADR 0002 (Application pura, sin Umbraco) + ADR 0075 (tests
        // canónicos). REUSA el motor (no reinventa): cada asiento/cupo es un recurso
        // reservable polimórfico (Event×Tier×Seat), apartado vía IReservationService.
        // HoldItemAsync con UNA sesión IPaymentProvider — igual que TravelCartService/
        // StubShopOrderService. Tipos prefijados Event*/Ticket* para no colisionar.
        //   - IEventCatalogProvider: search (texto) + ficha (tiers + seat-map JSON
        //     compatible con synergos-seat-map). Stub: catálogo sembrado (4 eventos,
        //     mezcla general/reserved). Adapter real: Examine sobre eventPage / ticketing.
        //   - IEventTicketingService: checkout (resuelve precio/aforo real → HoldItemAsync
        //     por unidad → 1 PaymentSession por el total) + confirm (captura + e-tickets
        //     QR determinista). Idempotente por orderRef. Singleton — el estado (órdenes
        //     + tickets) vive en el proceso, igual que el resto de stubs del motor.
        //   - IEventManagementService: dashboard (asistentes/aforo/vendidos) + check-in
        //     idempotente. NO duplica estado: lee del StubEventTicketingService concreto
        //     por composición (DIP, mismo patrón que StubContentStream→StubReactionService),
        //     por eso registramos el concreto y lo exponemos bajo la interfaz.
        // OLA 3 Eventos (doc 21 §2.6) — app completa: "Mis tickets" (holder email),
        // transferir (QR rotativo SafeTix-like + auditado), geo en el search,
        // crear evento (organizador → publica al catálogo) y tracking del ciclo
        // (paid→confirmed→attended). El ticketing ahora ALIMENTA su timeline de
        // eventos (instancia PROPIA del seam genérico IOrderTrackingService con
        // EventPipeline — NO reusa el singleton de Tienda cuyo pipeline es de
        // envío) y AUDITA las transferencias (IAuditTrailWriter, ADR 0037). El
        // management publica los eventos creados vía IEventCatalogProvider (DIP).
        //
        // T5 Ola A + rebanada de contenido (ADR 0117): de dónde sale la agenda. Con el flag en
        // 'demo' es el seed de siempre; con 'cms' es el CONTENIDO que el editor autoró, servido
        // por CatalogEventCatalogProvider sobre UmbracoEventCatalogSource. El rollback sigue
        // siendo esa línea de config, sin redeploy.
        services.AddSingleton<IEventCatalogProvider>(sp =>
            IsCmsSource(sp, UmbracoEventCatalogSource.Vertical)
                ? new CatalogEventCatalogProvider(
                    sp.GetRequiredService<ICatalogSource<EventDetail>>(),
                    sp.GetRequiredService<IJsonEntityStore>())
                : new StubEventCatalogProvider());

        // D-VERT-3.1b, tanda 3 — las compras de entradas en las lecturas genéricas de pedidos (api/lecturas/eventos/pedidos):
        // por EntradasDelAsistente, lo mismo que «Mis entradas» (las del portador, reconciliadas con la puerta), sin el QR.
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDePedidos>(sp => new Synergos.CMS.Web.Services.Lecturas.LecturaDePedidosDeEventos(
            new EntradasDelAsistente(sp.GetRequiredService<EventTicketLedger>(), sp.GetService<ArtefactoDeEventos>()),
            sp.GetRequiredService<IEventCatalogProvider>(),
            sp.GetRequiredService<IPriceFormatter>()));

        // D-VERT-3, tanda 1 — la agenda en las lecturas genéricas (api/lecturas/eventos/…), sobre la MISMA fachada que la
        // app: con lo que publicó el organizador encima del contenido. Transient, como las de la tienda y Salud.
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDelCatalogo>(sp => CatalogoDeEventos.Lectura(
            sp.GetRequiredService<IEventCatalogProvider>(),
            sp.GetRequiredService<IOptionsMonitor<CatalogSettings>>().CurrentValue,
            sp.GetRequiredService<IPriceFormatter>()));

        // T5 Ola A (ADR 0107) — de dónde salen los eventos: el seed de demo o el CONTENIDO que
        // autoró el editor (eventPage). Calco del registro de ICatalogSource<CatalogProduct>
        // de Tienda (:304): mismo flag, mismo rollback de una línea sin redeploy.
        //
        // Singleton por la misma razón que la fuente de Tienda: UmbracoEventCatalogSource solo
        // sostiene IUmbracoContextAccessor (un ACCESSOR, que resuelve el contexto por llamada),
        // IOptionsMonitor e ILogger. Ninguno es Scoped, así que no hay dependencia cautiva.
        //
        // La rebanada de contenido (ADR 0117) cerró el hueco que dejaba esta fuente inerte:
        // eventPage ya modela localidades, aforo, agenda y zonas, así que ahora emite las dos
        // caras — el RESUMEN que el buscador lista y la FICHA comprable. Se registra la clase
        // concreta una vez y las dos seams apuntan a esa misma instancia: dos recorridos del
        // árbol de contenido por request serían el doble de trabajo para la misma respuesta.
        services.AddSingleton<UmbracoEventCatalogSource>(sp =>
            ActivatorUtilities.CreateInstance<UmbracoEventCatalogSource>(sp));
        services.AddSingleton<ICatalogSource<EventSummary>>(sp =>
            IsCmsSource(sp, UmbracoEventCatalogSource.Vertical)
                ? sp.GetRequiredService<UmbracoEventCatalogSource>()
                : new EventsDemoCatalogSource(sp.GetRequiredService<IEventCatalogProvider>()));

        // La cara de ficha SOLO existe respaldada por contenido. En modo 'demo' nadie la
        // resuelve (el provider es el stub, que tiene su catálogo adentro), y registrarla igual
        // es lo que evita que un futuro consumidor se encuentre un ObjectDisposedException de
        // DI en vez de una agenda vacía.
        services.AddSingleton<ICatalogSource<EventDetail>>(sp =>
            sp.GetRequiredService<UmbracoEventCatalogSource>());

        // Durabilidad (doc 25): las órdenes de tickets viven tras el store genérico
        // (resourceType "event-orders") → una compra confirmada sobrevive un reinicio.
        //
        // El REGISTRO de entradas es uno solo y lo comparten el motor de compra y la cara de
        // organizador. Que sea singleton no es una optimización: si cada uno armara el suyo,
        // cambiar por dónde se compra dejaría la puerta leyendo un almacén que nadie escribió.
        services.AddSingleton(sp => new EventTicketLedger(
            sp.GetRequiredService<IJsonEntityStore>(),
            sp.GetRequiredService<ITicketSigner>(),
            sp.GetRequiredService<IAuditTrailWriter>()));

        // La configuración de negocio de la funcionalidad (ADR 0137): una fuente que leen lo que se
        // MUESTRA (el resolver del elemento) y lo que se COBRA (los dos motores). La sección se
        // valida al arrancar —una clave mal escrita no deja arrancar— y se recarga en caliente.
        services.AddSeccionDeNegocio<EventosFeatureSettings, NegocioDeEventos>(
            builder.Config.GetSection("Synergos:Features:Eventos"));

        // Lo que queda de cada localidad (D-VERT-2.2b): lo vendido sale del MISMO libro, con el MISMO apartado que el
        // motor de reservas. Lo leen la ficha y el freno de la compra en proceso; el catálogo y la oferta no.
        services.AddSingleton(sp => new LoVendidoDelLibro(
            sp.GetRequiredService<EventTicketLedger>(), StubReservationService.DefaultHoldWindow));

        services.AddSingleton<StubEventTicketingService>(sp =>
            new StubEventTicketingService(
                sp.GetRequiredService<IEventCatalogProvider>(),
                sp.GetRequiredService<IReservationService>(),
                sp.GetRequiredService<IPaymentProvider>(),
                Tracking(sp, StubEventTicketingService.EventPipeline, "tracking-events", "events"),
                sp.GetRequiredService<IAuditTrailWriter>(),
                sp.GetRequiredService<IJsonEntityStore>(),
                null,
                notifier: sp.GetRequiredService<ITransactionalNotifier>(),
                // T9: sin firmante no se emite QR ni se valida en la puerta (fail-closed).
                signer: sp.GetRequiredService<ITicketSigner>(),
                ledger: sp.GetRequiredService<EventTicketLedger>(),
                negocio: sp.GetRequiredService<INegocioDelSitio<NegocioDeEventos>>(),
                vendido: sp.GetRequiredService<LoVendidoDelLibro>()));
        // Contra qué se compran las entradas (HU #35). La sección se ENLAZA: sin esto el cliente
        // recibe un EventosSettings recién construido y lo que no viaja por el HttpClient —el
        // Kind del comprador— se queda en su valor por defecto en silencio.
        services.Configure<EventosSettings>(builder.Config.GetSection("Synergos:Eventos"));

        if (Interruptor.Encendido(builder.Config, "Synergos:Eventos:Mode", "Bff", new EventosSettings().Mode))
        {
            // La cadena entera la arma la pieza (#178).
            services.AddClienteDelArbolDeServicios(
                HttpEventTicketingService.ClientName,
                DestinoDelArbol.De(builder.Config.GetSection("Synergos:Eventos"), "http://127.0.0.1:5303/", 30));

            // El MISMO registro que lee la cara de organizador. Es lo que hace que cambiar por
            // dónde se compra no deje la puerta ciega.
            services.AddSingleton<IEventTicketingService>(sp => new HttpEventTicketingService(
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<IOptionsMonitor<EventosSettings>>(),
                sp.GetRequiredService<EventTicketLedger>(),
                // El calendario de venta (#195): el orquestador no lo conoce, lo aplica este lado.
                sp.GetRequiredService<IEventCatalogProvider>(),
                sp.GetRequiredService<ILogger<HttpEventTicketingService>>(),
                sp.GetRequiredService<ITransactionalNotifier>(),
                negocio: sp.GetRequiredService<INegocioDelSitio<NegocioDeEventos>>()));
        }
        else
        {
            services.AddSingleton<IEventTicketingService>(sp => sp.GetRequiredService<StubEventTicketingService>());
        }
        // La OFERTA (ADR 0140 F3): el precio, la ventana de venta y el aforo de cada evento, publicados
        // en el orquestador para que se pueda vender por él. No depende del modo de la compra: la
        // puerta habla con el orquestador también con el motor en proceso de default. Hay destino si
        // el despliegue dice dónde vive (BaseUrl) o si la compra ya va por él (Mode=Bff, que usa el
        // puerto local por defecto). Sin destino el publicador no intenta: un clon limpio no tiene
        // orquestador, y salir a buscarlo en cada publicar del editor sería esperar a la red para nada.
        var seccionDeEventos = builder.Config.GetSection("Synergos:Eventos");
        var hayOrquestadorDeEventos = !string.IsNullOrWhiteSpace(seccionDeEventos["BaseUrl"])
            || Interruptor.Encendido(builder.Config, "Synergos:Eventos:Mode", "Bff", new EventosSettings().Mode);
        if (hayOrquestadorDeEventos)
        {
            // Diez segundos y no los treinta de comprar: quien espera es el editor que publica, y una
            // oferta que no salió se repara republicando.
            services.AddClienteDelArbolDeServicios(
                HttpEventOfferPublisher.ClientName,
                DestinoDelArbol.De(seccionDeEventos, "http://127.0.0.1:5303/", 10));
        }
        services.AddSingleton<IEventOfferPublisher>(sp => new HttpEventOfferPublisher(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<ILogger<HttpEventOfferPublisher>>(),
            hayOrquestadorDeEventos));

        // El ARTEFACTO de una compra por la puerta (ADR 0140 F3): asistentes antes de cerrar y entradas
        // después, sobre el MISMO registro que la ruta vieja y la consola. Habla con el orquestador sólo
        // para leer la compra con el sujeto del miembro; lo confirmado ya no sale a la red.
        if (hayOrquestadorDeEventos)
        {
            services.AddClienteDelArbolDeServicios(
                ArtefactoDeEventos.ClientName,
                DestinoDelArbol.De(seccionDeEventos, "http://127.0.0.1:5303/", 10));
        }
        services.AddSingleton(sp => new ArtefactoDeEventos(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<EventTicketLedger>(),
            sp.GetRequiredService<IOptionsMonitor<PuertaSettings>>(),
            sp.GetRequiredService<ILogger<ArtefactoDeEventos>>(),
            hayOrquestadorDeEventos));

        // Se dispara en tres sitios y NUNCA al arrancar (ADR 0013): al publicar un eventPage, al crear
        // un evento de organizador y a mano (POST /api/eventos/oferta/republicar).
        builder.AddNotificationAsyncHandler<ContentPublishedNotification, OfertaDeEventoAlPublicar>();

        // Y se RETIRA al despublicar, mandar a la papelera o borrar un eventPage (o el nodo que lo contiene):
        // la puerta vende contra lo publicado en el orquestador, no contra la ficha.
        builder.AddNotificationAsyncHandler<ContentUnpublishedNotification, OfertaDeEventoAlRetirar>();
        builder.AddNotificationAsyncHandler<ContentMovedToRecycleBinNotification, OfertaDeEventoAlRetirar>();
        builder.AddNotificationAsyncHandler<ContentDeletedNotification, OfertaDeEventoAlRetirar>();

        services.AddSingleton<IEventManagementService>(sp =>
            new StubEventManagementService(
                sp.GetRequiredService<EventTicketLedger>(),
                sp.GetRequiredService<IEventCatalogProvider>(),
                sp.GetRequiredService<IEventOfferPublisher>()));

        // OLA 7 Propiedades — portal inmobiliario (doc propiedades-app-spec).
        // Cuatro seams stub-first, aditivos (no tocan Booking/Travel/Shop/Blogs/
        // Educación/Healthcare/Eventos). ADR 0002 (Application pura, sin Umbraco) +
        // ADR 0075 (tests canónicos). Caso especial del marco: la transacción central
        // NO es un pago — es agendar visita + generar lead. REUSA el motor (no lo
        // reinventa) con el paso de pago DESACTIVADO, validando su generalidad.
        // Tipos prefijados Property*/Visit*/Mortgage*/Lead* para no colisionar.
        //   - IPropertyCatalogProvider: search facetado (texto/tipo/precio/hab/
        //     ubicación → listados + facetas) + ficha (specs + galería + geo). Stub:
        //     catálogo sembrado con geo (varias ciudades CO × tipos). Adapter real:
        //     Examine sobre propertyListing o API MLS. Singleton — stateless.
        //   - IVisitSchedulingService: agendar visita = recurso reservable
        //     POLIMÓRFICO (igual que habitación/asiento/médico). BookAsync llama
        //     IReservationService.HoldItemAsync → ConfirmAsync con PaymentSessionId
        //     neutro "visit-free" (la visita es gratis): demuestra el flujo
        //     seleccionar→[pagar]→confirmar con el paso de pago OFF. Idempotente por
        //     slot. Singleton — el estado de slots apartados vive en el proceso.
        //   - IMortgageCalculator: amortización francesa pura/determinista (sin
        //     estado). Singleton.
        //   - ILeadCaptureService: captura el lead (contactar agente). REUSA
        //     IAuditTrailWriter (ADR 0037) + IAnalyticsTracker (ADR 0067) — no crea
        //     seams nuevos. Singleton — el estado de leads vive en el proceso.
        //
        // Rebanada de contenido (ADR 0118) — de dónde sale el inventario. Inmobiliaria era el
        // único vertical con catálogo SIN ninguna superficie CMS: no existía propertyListing,
        // así que un editor no podía publicar un inmueble ni con el flag puesto. Ahora
        // Synergos:Catalog:Sources:Realty = cms sirve lo que el editor autoró, y el rollback
        // es esa misma línea a 'demo' sin redespliegue.
        //
        // Singleton por lo mismo que las otras dos fuentes: UmbracoPropertyCatalogSource solo
        // sostiene accessors, IOptionsMonitor, la factory del diccionario y el logger. Ninguno
        // es Scoped, así que no hay dependencia cautiva.
        services.AddSingleton<ICatalogSource<PropertyDetail>>(sp =>
            ActivatorUtilities.CreateInstance<UmbracoPropertyCatalogSource>(sp));
        services.AddSingleton<IPropertyCatalogProvider>(sp =>
            IsCmsSource(sp, UmbracoPropertyCatalogSource.Vertical)
                ? new CatalogPropertyCatalogProvider(
                    sp.GetRequiredService<ICatalogSource<PropertyDetail>>(),
                    sp.GetRequiredService<IJsonEntityStore>())
                : new StubPropertyCatalogProvider());

        // D-VERT-3.1b, tanda 3 — las visitas en las lecturas genéricas de pedidos (api/lecturas/propiedades/pedidos): del
        // registro de visitas, con su regla de dueño (RealtyVisitLedger.EsDe), la misma de «Mis visitas».
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDePedidos>(sp => new Synergos.CMS.Web.Services.Lecturas.LecturaDePedidosDePropiedades(
            sp.GetRequiredService<RealtyVisitLedger>(),
            sp.GetRequiredService<IPropertyCatalogProvider>(),
            sp.GetRequiredService<IPriceFormatter>()));

        // D-VERT-3, tanda 1 — los inmuebles en las lecturas genéricas (api/lecturas/propiedades/…), sobre la fachada del
        // buscador: con lo que publicó el agente encima del contenido.
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDelCatalogo>(sp => CatalogoDePropiedades.Lectura(
            sp.GetRequiredService<IPropertyCatalogProvider>(),
            sp.GetRequiredService<IOptionsMonitor<CatalogSettings>>().CurrentValue,
            sp.GetRequiredService<IPriceFormatter>()));

        // D-VERT-3.1b, tanda 3 — los inmuebles guardados en las lecturas genéricas (api/lecturas/propiedades/colecciones/
        // favorites): la colección que marca la app, con cada inmueble del catálogo de arriba. Sólo esa colección.
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDeColecciones>(sp =>
            new Synergos.CMS.Web.Services.Lecturas.LecturaDeColeccionesDePropiedades(
                sp.GetRequiredService<IUserCollection>(),
                sp.GetServices<Synergos.CMS.Interfaces.Lecturas.ILecturaDelCatalogo>()));

        // Contra qué se aparta la visita (HU #33a), por configuración:
        //   - Stub (default): el motor en proceso. Durabilidad (ADR 0105): los slots apartados
        //     viven tras el store genérico, así que una visita ya agendada sobrevive un reinicio.
        //     Namespace propio — compartirlo haría que el estado de un dominio se leyera contra
        //     la forma de otro.
        //   - Api: DIRECTO contra Synergos.Api.Booking, sin orquestador. Una visita no se cobra,
        //     así que toca una sola capacidad: un BFF sería una saga de un paso.
        //
        // Api.Booking no sabe que el recurso es un inmueble y no puede saberlo (CLAUDE.md §12).
        // Lo vigila RealtyWiringTests.
        // La sección se ENLAZA, y no es ceremonia: sin esto el cliente HTTP recibe un
        // RealtySettings recién construido y todo lo que no viaja por el HttpClient —el Kind del
        // listado, el del interesado— se queda en su valor por defecto en silencio. Configurarlo
        // no haría nada y nadie sabría por qué. Lo mismo se arregló acá para Tienda y Salud, que
        // arrastraban el olvido desde las HU #24 y #25.
        services.Configure<RealtySettings>(builder.Config.GetSection("Synergos:Realty"));

        // EL EJE 3 DE REALTY, y va FUERA del if a propósito (#158). El registro de las visitas
        // agendadas lo comparten los DOS caminos: si viviera dentro de una rama, encender el
        // interruptor dejaría invisibles las visitas de la otra — y el interruptor es de
        // despliegue, así que eso pasa un martes sin que nada falle. Es la invariante del doc 12
        // §3.2, la misma por la que `EventTicketLedger` está fuera del motor de compra.
        services.AddSingleton(sp => new RealtyVisitLedger(
            sp.GetRequiredService<IJsonEntityStore>(),
            () => sp.GetRequiredService<TimeProvider>().GetUtcNow()));

        if (Interruptor.Encendido(builder.Config, "Synergos:Realty:Mode", "Api", new RealtySettings().Mode))
        {
            // La cadena entera —llave, correlación (HU #28), telemetría, reintento— la arma la
            // pieza (#178).
            services.AddClienteDelArbolDeServicios(
                HttpVisitSchedulingService.ClientName,
                DestinoDelArbol.De(builder.Config.GetSection("Synergos:Realty"), "http://127.0.0.1:5202/", 15));
            services.AddSingleton<IVisitSchedulingService>(sp =>
                new HttpVisitSchedulingService(
                    sp.GetRequiredService<IHttpClientFactory>(),
                    sp.GetRequiredService<IOptionsMonitor<RealtySettings>>(),
                    sp.GetRequiredService<TimeProvider>(),
                    sp.GetRequiredService<ILogger<HttpVisitSchedulingService>>(),
                    sp.GetRequiredService<RealtyVisitLedger>(),
                    // Las horas de visita son las del sitio (Synergos:Listados), no las de UTC.
                    sp.GetRequiredService<IOptions<ListadosSettings>>().Value.Zona()));
        }
        else
        {
            services.AddSingleton<IVisitSchedulingService>(sp =>
                new StubVisitSchedulingService(
                    sp.GetRequiredService<IReservationService>(),
                    null,
                    sp.GetRequiredService<IJsonEntityStore>(),
                    "realty-visits",
                    sp.GetRequiredService<RealtyVisitLedger>(),
                    // Las horas de visita son las del sitio (Synergos:Listados), no las de UTC.
                    sp.GetRequiredService<IOptions<ListadosSettings>>().Value.Zona()));
            // Con el motor en proceso, la visita no se declara por la puerta (008, FR-019): sus franjas
            // saldrían de otro cupo que el de la agenda donde aparta el orquestador.
            services.AddSingleton<IValidateOptions<RealtyFeatureSettings>, LaVisitaPorLaPuertaPideLaAgenda>();
        }
        services.AddSingleton<IMortgageCalculator, StubMortgageCalculator>();
        // La configuración de negocio de Propiedades (ADR 0137, #196): la API y la tasa con que
        // arranca el simulador, por sitio. La lee el resolver; el servidor no tiene tasa propia
        // —calcula con la que le mandan—, así que no hay un segundo lector que alinear.
        services.AddSeccionDeNegocio<RealtyFeatureSettings, NegocioDeRealty>(
            builder.Config.GetSection("Synergos:Features:Realty"));
        // OLA 4 Propiedades (doc 21 §2.7) — cara completa: la captura de leads ahora
        // compone el catálogo para resolver el agente dueño del inmueble y alimentar el
        // mini-CRM del agente (kanban Nuevo→Contactado→Visita→Cerrado, avance auditado
        // vía IAuditTrailWriter). El itemRef del lead sigue siendo forense.
        // Durabilidad (ADR 0105): el lead que un agente está trabajando ya no se pierde en
        // un reinicio, que era justo el dato que más dolía perder de este vertical.
        services.AddSingleton<ILeadCaptureService>(sp =>
            new StubLeadCaptureService(
                sp.GetRequiredService<IAuditTrailWriter>(),
                sp.GetRequiredService<IAnalyticsTracker>(),
                sp.GetRequiredService<IPropertyCatalogProvider>(),
                null,
                sp.GetRequiredService<IJsonEntityStore>(),
                "realty-leads"));
        // OLA 4 Propiedades — búsquedas guardadas + alertas: da SEMÁNTICA a las
        // saved-searches sobre el seam GENÉRICO IUserCollection (colección
        // "saved-searches") + re-ejecuta los criterios contra IPropertyCatalogProvider
        // para contar nuevos matches (la alerta). Los favoritos van directo sobre
        // IUserCollection (colección "favorites") desde el RealtyController.
        // Durabilidad (ADR 0105): el índice id→criterios —lo que resuelve la alerta— vive
        // tras el store. La LISTA de qué búsquedas tiene cada usuario no está aquí: vive en
        // IUserCollection, y sobrevive por la durabilidad de ESE seam.
        services.AddSingleton<ISavedSearchService>(sp =>
            new StubSavedSearchService(
                sp.GetRequiredService<IUserCollection>(),
                sp.GetRequiredService<IPropertyCatalogProvider>(),
                null,
                sp.GetRequiredService<IJsonEntityStore>(),
                "realty-saved-searches"));

        // +1 GOBIERNO — portal de trámites (doc gobierno-app-spec; rescate D7 doc 21).
        // Seis seams stub-first, aditivos (no tocan los otros verticales). ADR 0002
        // (Application pura, sin Umbraco) + ADR 0075 (tests canónicos). El objeto
        // transaccional NO es una orden que cierra: es un EXPEDIENTE de larga vida con
        // máquina de estados AUDITADA (radicado→en-revisión→subsanación→resuelto/
        // rechazado) — cada transición es un evento append-only en IAuditTrailWriter
        // (el diferenciador del dominio). REUSA el motor: la tasa es un pago OPCIONAL
        // vía IPaymentProvider (trámite gratuito = paso de pago OFF, igual que la
        // visita de Propiedades).
        //   - ITramiteCatalogProvider: catálogo buscable (texto+categoría) + ficha con
        //     formulario dinámico DATA-DRIVEN (campos tipo/label/required/opciones —
        //     patrón GOV.UK task-list: cada trámite varía sin tocar el módulo). Stub:
        //     5 trámites CO sembrados (gratuitos y con tasa). Adapter real: SUIT /
        //     Content Delivery API. Singleton — stateless.
        //   - IGovFeeCalculator: tasa pura/determinista (≤0 o desconocido = exento).
        //   - IApplicationService (StubApplicationService): AGREGADO RAÍZ del
        //     expediente — radicar valida el trámite + campos requeridos, calcula la
        //     tasa, abre sesión de pago solo si cobra, y asienta el primer estado.
        //     Fuente de verdad del estado; siembra expedientes en varios estados para
        //     la demo del ciclo de vida. Registramos el concreto y lo exponemos bajo
        //     la interfaz para que los hermanos compongan (DIP, mismo patrón
        //     StubEventTicketingService).
        //   - ICaseWorkflowService: máquina de estados (tabla de transiciones legales,
        //     idempotente al re-transicionar al estado actual); CADA transición legal
        //     → gov.case-transition append-only.
        //   - ICaseTrackingProvider: expediente+timeline + bandeja por rol (ciudadano
        //     ve los suyos por email / funcionario ve la cola). Solo LEE el agregado.
        //   - IDocumentUploadService: T6 — guarda los BYTES en IPrivateFileStore (cifrado,
        //     fuera de wwwroot) y adjunta la metadata con el puntero + audita la subida.
        //     El tipo (PDF/JPG/PNG) y el peso (≤10 MB) los valida el controller, que es
        //     quien ve el multipart.
        // Singletons — el estado (expedientes) vive en memoria del proceso, igual que
        // el resto de stubs del motor.
        // Rebanada de contenido (ADR 0123) — el último catálogo que quedaba sembrado en C#.
        // Con Synergos:Catalog:Sources:Gov = cms el portal sirve los tramitePage que autoró la
        // entidad, y el rollback es esa misma línea a 'demo'. Sin capa durable: la seam es de
        // solo lectura, así que no hay nada que publicar desde la app que persistir aparte.
        services.AddSingleton<ICatalogSource<TramiteDetail>>(sp =>
            ActivatorUtilities.CreateInstance<UmbracoTramiteCatalogSource>(sp));
        services.AddSingleton<ITramiteCatalogProvider>(sp =>
            IsCmsSource(sp, UmbracoTramiteCatalogSource.Vertical)
                ? new CatalogTramiteCatalogProvider(sp.GetRequiredService<ICatalogSource<TramiteDetail>>())
                : new StubTramiteCatalogProvider());

        // D-VERT-3.1b, tanda 3 — la carpeta del ciudadano en las lecturas genéricas de pedidos (api/lecturas/gobierno/pedidos):
        // por SolicitudesDelCiudadano, lo mismo que lee la carpeta de la app (reconciliación con la puerta y regla de ajeno).
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDePedidos>(sp => new Synergos.CMS.Web.Services.Lecturas.LecturaDePedidosDeGobierno(
            new SolicitudesDelCiudadano(sp.GetRequiredService<ICaseTrackingProvider>(), sp.GetService<ArtefactoDelExpediente>()),
            sp.GetRequiredService<ICaseTrackingProvider>(),
            sp.GetRequiredService<IPriceFormatter>()));

        // D-VERT-3.1b — la correspondencia del expediente en la bandeja genérica (api/lecturas/gobierno/mensajes): los
        // hilos gov:{radicado} con la entidad, sobre la mensajería común.
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.IContextoDeMensajes, Synergos.CMS.Web.Services.Lecturas.ContextoDeMensajesDeGobierno>();

        // D-VERT-3, tanda 1 — los trámites en las lecturas genéricas (api/lecturas/gobierno/…), sobre la fachada del portal.
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDelCatalogo>(sp => CatalogoDeGobierno.Lectura(
            sp.GetRequiredService<ITramiteCatalogProvider>(),
            sp.GetRequiredService<IOptionsMonitor<CatalogSettings>>().CurrentValue,
            sp.GetRequiredService<IPriceFormatter>()));
        services.AddSingleton<IGovFeeCalculator, StubGovFeeCalculator>();
        // Durabilidad (doc 25): los expedientes viven tras el store genérico
        // (resourceType "gov-cases") → un trámite radicado y sus decisiones sobreviven un
        // reinicio. El seed es seed-if-absent para no pisar las mutaciones reales.
        //
        // Contra quién se cobra la TASA (#27). Va por SU PROPIO interruptor
        // —Synergos:Gob:Payments:Mode— y no por el del seam, que cambia los ocho consumidores del
        // motor y sólo se puede encender con Tienda/Salud/Eventos/Viajes ya cableados contra su
        // orquestador. Radicar NO compone una saga —el propio motor decide no abortar el trámite
        // si la captura no sale—, así que es el único consumidor que puede hablarle a la
        // capacidad hoy. La sección se ENLAZA, como las otras cuatro.
        services.Configure<GovFeeSettings>(builder.Config.GetSection("Synergos:Gob:Payments"));

        if (Interruptor.Encendido(builder.Config, "Synergos:Gob:Payments:Mode", "Api", new GovFeeSettings().Mode))
        {
            // La cadena entera la arma la pieza (#178) — la misma que la del seam completo.
            services.AddClienteDelArbolDeServicios(
                HttpPaymentProvider.GovFeeClientName,
                DestinoDelArbol.De(builder.Config.GetSection("Synergos:Gob:Payments"), "http://127.0.0.1:5204/", 30));
        }

        services.AddSingleton<StubApplicationService>(sp =>
            new StubApplicationService(
                sp.GetRequiredService<ITramiteCatalogProvider>(),
                sp.GetRequiredService<IGovFeeCalculator>(),
                CobradorDeLaTasa(sp),
                sp.GetRequiredService<IAuditTrailWriter>(),
                null,
                sp.GetRequiredService<IJsonEntityStore>(),
                notifier: sp.GetRequiredService<ITransactionalNotifier>()));
        services.AddSingleton<IApplicationService>(sp => sp.GetRequiredService<StubApplicationService>());
        services.AddSingleton<IExpedientesDeLaPuerta>(sp => sp.GetRequiredService<StubApplicationService>());

        // La radicación por la puerta (009-gobierno-tramite T027): el artefacto que guarda las respuestas entre abrir y
        // cerrar y reconcilia lo que quedó por confirmar. Hay destino sólo si el despliegue dice dónde vive el
        // orquestador de Gobierno (Synergos:Gobierno:BaseUrl, la misma clave con la que la puerta lo encuentra); sin él,
        // la ruta contesta «no disponible» y nada sale a la red.
        var gobierno = builder.Config.GetSection("Synergos:Gobierno");
        var hayOrquestadorDeGobierno = !string.IsNullOrWhiteSpace(gobierno["BaseUrl"]);
        if (hayOrquestadorDeGobierno)
        {
            services.AddClienteDelArbolDeServicios(
                ArtefactoDelExpediente.ClientName, DestinoDelArbol.De(gobierno, gobierno["BaseUrl"]!, 10));
        }
        services.AddSingleton(sp => new ArtefactoDelExpediente(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<IExpedientesDeLaPuerta>(),
            sp.GetRequiredService<IOptionsMonitor<PuertaSettings>>(),
            sp.GetRequiredService<ILogger<ArtefactoDelExpediente>>(),
            hayOrquestadorDeGobierno));

        // Los actos sobre un expediente de la puerta (009-gobierno-tramite T039): tomar, decidir y subsanar van a sus flujos
        // posteriores por el reenvío de la puerta, con los controles de la puerta. Sin destino, la puerta no los abre.
        services.AddSingleton<ActosDeLaPuerta>();

        // La OFERTA de cada trámite, al mismo orquestador (009-gobierno-tramite T034): sin destino, publicar un trámite no
        // sale a la red. Diez segundos, porque quien espera es el editor que publica, y una oferta que no salió se repara
        // republicando.
        if (hayOrquestadorDeGobierno)
        {
            services.AddClienteDelArbolDeServicios(
                PublicadorDeOfertasDeGobierno.ClientName, DestinoDelArbol.De(gobierno, gobierno["BaseUrl"]!, 10));
        }
        services.AddSingleton<IPublicadorDeOfertasDeGobierno>(sp => new PublicadorDeOfertasDeGobierno(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<ILogger<PublicadorDeOfertasDeGobierno>>(),
            hayOrquestadorDeGobierno));
        services.AddSingleton<IPortalDeTramitesEnElContenido, PortalDeTramitesEnElContenido>();
        // La misma pregunta para la agenda (D-VERT-2.2): en un import, la oferta de un eventPage no se toca si el catálogo
        // todavía no lo ve en su sitio.
        services.AddSingleton<IAgendaEnElContenido, AgendaEnElContenido>();

        // Se dispara al publicar y al retirar un tramitePage, NUNCA al arrancar (ADR 0013).
        builder.AddNotificationAsyncHandler<ContentPublishedNotification, OfertaDeTramiteAlPublicar>();
        builder.AddNotificationAsyncHandler<ContentUnpublishedNotification, OfertaDeTramiteAlRetirar>();
        builder.AddNotificationAsyncHandler<ContentMovedToRecycleBinNotification, OfertaDeTramiteAlRetirar>();
        builder.AddNotificationAsyncHandler<ContentDeletedNotification, OfertaDeTramiteAlRetirar>();
        // Contra qué avanza un expediente (HU #44). La sección se ENLAZA: sin esto el cliente
        // recibe un GobSettings recién construido y lo que no viaja por el HttpClient —la clave
        // de la definición y el Kind del expediente— se queda en su default en silencio.
        services.Configure<GobSettings>(builder.Config.GetSection("Synergos:Gob"));

        if (Interruptor.Encendido(builder.Config, "Synergos:Gob:Mode", "Api", new GobSettings().Mode))
        {
            // La cadena entera la arma la pieza (#178). El cliente ya no re-aplica URL, llave ni
            // techo por su cuenta: había dos fuentes para el mismo dato.
            services.AddClienteDelArbolDeServicios(
                HttpCaseWorkflowService.ClientName,
                DestinoDelArbol.De(builder.Config.GetSection("Synergos:Gob"), "http://127.0.0.1:5215/", 10));

            // Dice `Api` y no `Bff`: decidir es UN paso, sin plata en medio y sin nada que
            // deshacer si algo falla. Un orquestador acá sería una saga de un paso.
            services.AddSingleton<ICaseWorkflowService>(sp => new HttpCaseWorkflowService(
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<StubApplicationService>(),
                sp.GetRequiredService<IOptions<GobSettings>>(),
                sp.GetRequiredService<IAuditTrailWriter>(),
                sp.GetRequiredService<ITransactionalNotifier>(),
                now: null,
                // Quién decide, presentado en vez de declarado (HU #14). El default de la seam
                // no emite nada, así que esto sigue funcionando igual en un clon limpio.
                identity: sp.GetRequiredService<IIdentityTokenIssuer>()));
        }
        else
        {
            services.AddSingleton<ICaseWorkflowService>(sp =>
                new StubCaseWorkflowService(
                    sp.GetRequiredService<StubApplicationService>(),
                    sp.GetRequiredService<IAuditTrailWriter>(),
                    null,
                    notifier: sp.GetRequiredService<ITransactionalNotifier>()));
        }
        // ── El acto administrativo notificado (HU #62) ──────────────────────
        //
        // De este lado, y es un camino legítimo de producción: una entidad pequeña que no
        // despliega el árbol de servicios sigue pudiendo notificar y registrar accesos. Lo que
        // no tiene es la afirmación verificable de identidad, y por eso todo lo que registra
        // dice CmsSession — que es la verdad sobre ello.
        // La sección se ENLAZA: sin esto el cliente recibe un GovNotificationSettings recién
        // construido y lo que no viaja por el HttpClient —los Kind de la entidad y del
        // ciudadano— se queda en su default en silencio. Es el olvido que arrastraban Tienda
        // (#24), Salud (#25) y Viajes (#36).
        services.Configure<GovNotificationSettings>(
            builder.Config.GetSection("Synergos:Gob:Notifications"));

        // Va por SU PROPIO interruptor y no por Synergos:Gob:Mode, que decide contra qué avanza
        // el expediente (Api.Workflow, #44). Son dos capacidades distintas y un despliegue puede
        // querer una y no la otra; juntarlas obligaría a encender las dos para probar una.
        if (Interruptor.Encendido(builder.Config, "Synergos:Gob:Notifications:Mode", "Api", new GovNotificationSettings().Mode))
        {
            // La cadena entera la arma la pieza (#178).
            services.AddClienteDelArbolDeServicios(
                HttpGovActNotificationService.ClientName,
                DestinoDelArbol.De(builder.Config.GetSection("Synergos:Gob:Notifications"), "http://127.0.0.1:5221/", 20));

            services.AddSingleton<IGovActNotificationService>(sp => new HttpGovActNotificationService(
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<IOptionsMonitor<GovNotificationSettings>>(),
                sp.GetRequiredService<IJsonEntityStore>(),
                sp.GetRequiredService<ILogger<HttpGovActNotificationService>>(),
                // Quién abre, presentado en vez de declarado (HU #14 rebanada 4). Acá es una
                // persona de verdad: sale de la cookie de sesión, no del cuerpo.
                sp.GetRequiredService<IIdentityTokenIssuer>()));
        }
        else
        {
            services.AddSingleton<IGovActNotificationService>(sp =>
                new StubGovActNotificationService(sp.GetRequiredService<IJsonEntityStore>()));
        }

        services.AddSingleton<ICaseTrackingProvider>(sp =>
            new StubCaseTrackingProvider(sp.GetRequiredService<StubApplicationService>()));
        services.AddSingleton<IDocumentUploadService>(sp =>
            new StubDocumentUploadService(
                sp.GetRequiredService<StubApplicationService>(),
                sp.GetRequiredService<IPrivateFileStore>(),
                sp.GetRequiredService<IAuditTrailWriter>(),
                null));
        // OLA 8 Gobierno — la correspondencia del expediente vive sobre el seam GENÉRICO y
        // durable IMessagingService (contexto 'gov', contextRef = radicado). La de DEMO no se
        // siembra al arrancar (ADR 0013): la siembra POST /dev/seed-gov-correspondence, detrás
        // de Synergos:DevSeed:Enabled (#176).

    }

    /// <summary>
    /// Quién cobra la tasa de un trámite (#27).
    /// </summary>
    /// <remarks>
    /// <para><b>Es un método con nombre y no el lambda del registro</b>, igual que
    /// <c>SelectSingleProvider</c> y por lo mismo: qué proveedor termina cobrando es exactamente
    /// la decisión que hay que poder verificar.</para>
    ///
    /// <para><b><c>Local</c> resuelve el seam registrado, sea el que sea.</b> No construye el
    /// motor en proceso a mano: si el despliegue ya puso <c>Synergos:Payments:Mode=Api</c>, la
    /// tasa va por la capacidad sin tener que decirlo dos veces — y si no, cobra con el motor,
    /// que es lo que hacía antes de esta HU.</para>
    /// </remarks>
    internal static IPaymentProvider CobradorDeLaTasa(IServiceProvider sp)
    {
        var opciones = sp.GetRequiredService<IOptionsMonitor<GovFeeSettings>>();

        if (!Interruptor.Encendido(opciones.CurrentValue.Mode, "Synergos:Gob:Payments:Mode", "Api", new GovFeeSettings().Mode))
        {
            return sp.GetRequiredService<IPaymentProvider>();
        }

        return new HttpPaymentProvider(
            sp.GetRequiredService<IHttpClientFactory>(),
            HttpPaymentProvider.GovFeeClientName,
            // El sujeto del cobro es el EXPEDIENTE y su id es el radicado, que el motor acuña
            // antes de llamar: por eso la llave de idempotencia existe antes que el estado.
            () => new PaymentWireKinds(
                opciones.CurrentValue.CaseKind, opciones.CurrentValue.CitizenKind, "gov"),
            sp.GetRequiredService<ILogger<HttpPaymentProvider>>(),
            // Quien paga la tasa se PRESENTA, ya no solo se declara (HU #14). Siempre registrado
            // —Stub o Http segun Synergos:Identity:Mode—, y el Stub devuelve null, que es lo que
            // deja el cobro saliendo con CmsSession como hacia antes.
            sp.GetRequiredService<IIdentityTokenIssuer>());
    }
}
