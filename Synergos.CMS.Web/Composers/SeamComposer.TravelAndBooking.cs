using Microsoft.Extensions.Options;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.Catalog;

namespace Synergos.CMS.Web.Composers;

public sealed partial class SeamComposer
{
    private static void ComposeTravelAndBooking(IUmbracoBuilder builder)
    {
        var services = builder.Services;

        // La configuración de negocio de el portal de viajes (ADR 0137, escala #196): dónde vive su API,
        // por sitio. La lee el resolver del elemento.
        services.AddSeccionDeNegocio<TravelShellFeatureSettings, NegocioDeTravelShell>(
            builder.Config.GetSection("Synergos:Features:TravelShell"));

        // La configuración de negocio de el asistente de reservas (ADR 0137, escala #196): dónde vive su API,
        // por sitio. La lee el resolver del elemento.
        services.AddSeccionDeNegocio<BookingWizardFeatureSettings, NegocioDeBookingWizard>(
            builder.Config.GetSection("Synergos:Features:BookingWizard"));

        // Motor de reservas (vertical Hoteles) — 3 seams stub-first (doc 17),
        // calcando IPaymentProvider. Hoy sirven la demo end-to-end en memoria;
        // se cambian por adapters reales (PMS / channel-manager) sin tocar el
        // motor. ADR 0002 (Application pura, sin Umbraco).
        //   - IRoomAvailabilityProvider: search por fecha+ocupación → ofertas
        //     (Room Type × Rate Plan). Stub: catálogo sembrado en memoria.
        //   - IReservationService: Hold/Confirm/Cancel/Get. Stub: estado en
        //     ConcurrentDictionary; Confirm idempotente. Singleton para que el
        //     estado persista entre requests del mismo proceso.
        //   - ICancellationPolicyEvaluator: penalidad por fecha. Stub puro/
        //     determinista (non-refundable → total; refundable → 0 si a tiempo).
        services.AddSingleton<IRoomAvailabilityProvider, StubRoomAvailabilityProvider>();
        // T3 (doc 25): el hold de reservas pasa de memoria a disco tras el seam
        // IJsonEntityStore (durable, resourceType 'reservations'). Necesario para cerrar el restart-gap e2e —
        // confirmar una orden tras un reinicio confirma sus reservas, que antes se
        // perdían con el proceso ("Reserva no encontrada"). Reusable por Booking/Eventos.
        services.AddSingleton<IReservationService>(sp =>
            new StubReservationService(
                StubReservationService.DefaultHoldWindow,
                now: null,
                sp.GetRequiredService<IJsonEntityStore>()));
        services.AddSingleton<ICancellationPolicyEvaluator, StubCancellationPolicyEvaluator>();

        // El flujo transaccional de la reserva de hotel: apartar → cobrar → confirmar, o
        // cancelar. Vivía dentro de BookingController y salió de ahí en la HU #36 — no por
        // estética: un borde de ASP.NET no se puede probar sin levantar el pipeline, y mientras
        // el orden en que se abre la caja viviera ahí, no había forma de llevarlo contra
        // Synergos.Bff.Viajes sin reescribir el borde entero.
        // La sección se ENLAZA: sin esto el cliente recibe un ViajesSettings recién construido y
        // lo que no viaja por el HttpClient —el Kind del viajero— se queda en su valor por
        // defecto en silencio. Es el olvido que arrastraban Tienda (#24) y Salud (#25).
        services.Configure<ViajesSettings>(builder.Config.GetSection("Synergos:Viajes"));

        // «Mi reserva» de la directa (D-006-H2): la ruta del enlace del correo, validada al arrancar como la del aviso de
        // la puerta (G-15), y la llave firmada que lleva —con su secreto bajo custodia, como el QR de las entradas—.
        services.AddOptions<ReservaSettings>()
            .Bind(builder.Config.GetSection(ReservaSettings.Seccion))
            .Validate(
                s => ReservaSettings.ProblemaDeLaRuta(s.Ruta) is null,
                $"{ReservaSettings.Seccion}:Ruta tiene que ser una ruta del sitio con UN parámetro {ReservaSettings.Marcador} en la consulta.")
            .ValidateOnStart();
        services.AddSingleton<LlaveDeLaReservaCustodiada>();
        services.AddSingleton<ILlaveDeLaReserva>(sp => sp.GetRequiredService<LlaveDeLaReservaCustodiada>());

        if (Interruptor.Encendido(builder.Config, "Synergos:Viajes:Mode", "Bff", new ViajesSettings().Mode))
        {
            // UN cliente para los dos consumidores —la vía hotel y el carrito—, con su cadena
            // entera armada por la pieza (#178).
            services.AddClienteDelArbolDeServicios(
                HttpHotelBookingService.ClientName,
                DestinoDelArbol.De(builder.Config.GetSection("Synergos:Viajes"), "http://127.0.0.1:5304/", 30));

            services.AddSingleton<IHotelBookingService>(sp => ConAviso(sp, new HttpHotelBookingService(
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<IOptionsMonitor<ViajesSettings>>(),
                sp.GetRequiredService<ICancellationPolicyEvaluator>(),
                sp.GetRequiredService<IJsonEntityStore>(),
                sp.GetRequiredService<ILogger<HttpHotelBookingService>>(),
                sp.GetRequiredService<IAuditTrailWriter>(),
                zonaDelSitio: sp.GetRequiredService<IOptions<ListadosSettings>>().Value.Zona())));

            // Y el carrito multi-producto, que hasta la HU #40 se quedaba acá (TravelCartItem no
            // llevaba fechas, y un apartado de Api.Booking ES una ventana sobre un recurso). Va
            // por el MOTOR y no por el servicio entero: el expediente de la compra —el viajero,
            // el código de confirmación, la etapa del timeline, el rastro de la cancelación— se
            // queda de este lado porque el orquestador no guarda nada de eso a propósito.
            services.AddSingleton<ITravelCartEngine>(sp => new HttpTravelCartEngine(
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<IOptionsMonitor<ViajesSettings>>(),
                sp.GetRequiredService<ILogger<HttpTravelCartEngine>>()));
        }
        else
        {
            services.AddSingleton<IHotelBookingService>(sp => ConAviso(sp,
                new StubHotelBookingService(
                    sp.GetRequiredService<IReservationService>(),
                    sp.GetRequiredService<IPaymentProvider>(),
                    sp.GetRequiredService<ICancellationPolicyEvaluator>(),
                    sp.GetRequiredService<IAuditTrailWriter>(),
                    zonaDelSitio: sp.GetRequiredService<IOptions<ListadosSettings>>().Value.Zona())));

            services.AddSingleton<ITravelCartEngine>(sp => new InProcessTravelCartEngine(
                sp.GetRequiredService<IReservationService>(),
                sp.GetRequiredService<IPaymentProvider>()));
        }

        // Auto-cancel de holds vencidos (aprendizaje NS.Booking, doc 17): barre
        // cada ~2 min los Held cuyo ExpiresAt pasó y libera el cupo (→ Expired).
        services.AddHostedService<HoldExpirationScannerHostedService>();

        // Motor de vuelos (vertical Aerolíneas, doc 18) — seam stub-first
        // calcando IRoomAvailabilityProvider de Hoteles. StubFlightAvailability
        // Provider (Application, puro/determinista) sirve un catálogo sembrado
        // en memoria (rutas BOG-MDE/CTG/MIA × itinerarios × familias tarifarias)
        // para que la búsqueda corra end-to-end en demo; el adapter real
        // (GDS / NDC con cotización en vivo) se enchufa sin tocar el motor.
        // El flujo hold/pay/confirm reusará IReservationService/IPaymentProvider
        // (generalizar ReservationRequest hotel→genérico es follow-up).
        // Singleton — stateless, catálogo estático. ADR 0002 (Application pura).
        services.AddSingleton<IFlightAvailabilityProvider, StubFlightAvailabilityProvider>();

        // OLA 1 Booking — motor transaccional multi-producto (doc booking-app-spec).
        // Tercer producto del carrito de viaje: autos. Seam stub-first calcando
        // IFlightAvailabilityProvider. StubCarRentalProvider (Application, puro/
        // determinista) sirve un catálogo sembrado (categorías SIPP × rentadoras)
        // para que la búsqueda corra end-to-end; el adapter real (agregador de
        // rentadoras) se enchufa sin tocar el motor. Singleton — stateless.
        services.AddSingleton<ICarRentalProvider, StubCarRentalProvider>();

        // OLA 1 Booking — carrito de viaje multi-producto: toma N ítems
        // heterogéneos (hotel|vuelo|auto), aparta CADA uno como reserva
        // (IReservationService.HoldItemAsync, vía polimórfica aditiva que NO toca
        // el flujo hotel) y abre UNA sola sesión de pago (IPaymentProvider) por el
        // total. ConfirmAsync captura el pago y confirma todas las reservas.
        // Idempotente. Singleton — el estado del carrito (orderRef → reservas +
        // sesión) vive en memoria del proceso, igual que el StubReservationService.
        //
        // OLA 2 Booking (doc 21 §2.2) — cara viajera: el carrito ahora registra el
        // guest del checkout ("Mis viajes" por email), expone GetTrips/GetOrder/
        // CancelOrder (MMB v1: cancela reservas + refund si capturado, idempotente)
        // y ALIMENTA su timeline de viaje al confirmar. El tracker de viaje es una
        // instancia PROPIA del seam genérico IOrderTrackingService con el pipeline
        // travel (paid→confirmed→upcoming→completed) — NO reusa el singleton de
        // Tienda, cuyo pipeline es pago→preparación→envío→entrega.
        // Fan-out de T1 (doc 25): el estado del carrito de viaje pasa de memoria a disco
        // tras el seam genérico IJsonEntityStore (durable, resourceType 'travel-orders'). Con esto un carrito confirmado
        // sobrevive un reinicio — las reservas y el pago ya lo hacían por T3.
        services.AddSingleton<ITravelCartService>(sp =>
            new TravelCartService(
                sp.GetRequiredService<IReservationService>(),
                sp.GetRequiredService<IPaymentProvider>(),
                Tracking(sp, TravelCartService.TravelPipeline, "tracking-travel", "travel"),
                null,
                sp.GetRequiredService<IJsonEntityStore>(),
                notifier: sp.GetRequiredService<ITransactionalNotifier>(),
                // ADR 0125: la cancelación es anónima —el orderRef es la credencial— y a la
                // vez destructiva y con movimiento de plata. El rastro es lo que permite
                // responder "¿quién canceló este viaje y cuándo?" sin romper la compra de
                // invitado: no pide sesión, solo deja constancia.
                audit: sp.GetRequiredService<IAuditTrailWriter>(),
                // Quién aparta, cobra y suelta (HU #40). Lo demás de este servicio es el
                // expediente, y es idéntico compre contra el proceso o contra el orquestador.
                engine: sp.GetRequiredService<ITravelCartEngine>()));

        // OLA 2 Booking — ficha de estadía rica (galería/amenities/specs/geo/
        // reviews) separada de la disponibilidad (IRoomAvailabilityProvider
        // intacto). Stub: 6 propiedades CO sembradas (Cartagena/Medellín/Bogotá/
        // Eje Cafetero) con geo real; 4 "hospedan" los room types del stub de
        // disponibilidad para que el search de hotel emita lat/lng por oferta
        // (mapa SH-8). Adapter real: contenido CMS / channel-manager. Singleton —
        // stateless, catálogo estático.
        // Rebanada de contenido (ADR 0119) — Booking era el último vertical con catálogo y sin
        // ninguna superficie CMS: cuatro estadías sembradas en C# y ningún sitio donde un
        // hotelero publicara la quinta. Con Synergos:Catalog:Sources:Booking = cms la ficha
        // sale de los stayListing que autoró el editor; el rollback es esa línea a 'demo'.
        //
        // Esta seam es de SOLO LECTURA (GetStayAsync y nada más), así que —a diferencia de
        // Eventos e Inmobiliaria— no lleva capa durable encima: no hay nada que publicar desde
        // la app que haya que persistir aparte.
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<UmbracoStayContentSource>(sp));
        services.AddSingleton<ICatalogSource<StayDetail>>(sp => sp.GetRequiredService<UmbracoStayContentSource>());
        services.AddSingleton<IStayContentProvider>(sp =>
            IsCmsSource(sp, UmbracoStayContentSource.Vertical)
                ? new CatalogStayContentProvider(sp.GetRequiredService<ICatalogSource<StayDetail>>())
                : new StubStayContentProvider());

        // D-VERT-3, tanda 1 — los alojamientos en las lecturas genéricas (api/lecturas/viajes/…), de donde los saca la app:
        // la fuente de contenido con `cms`, y la muestra del stub con `demo` (el stub también la lista como fuente).
        // 006, vuelta 4 (D-006-P4): cada estadía lleva su «desde», lo más barato que cotiza el MISMO motor que cobra en
        // la noche de referencia (mañana, en la hora del sitio), con el plazo y la caché del reloj inyectado. El rótulo
        // lo elige la lectura con su clave de diccionario: el listado lo pinta sin saber de noches.
        services.AddSingleton(sp => new PrecioDesdeDeLasEstadias(
            sp.GetRequiredService<IRoomAvailabilityProvider>(),
            sp.GetRequiredService<IPriceFormatter>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<IOptions<ListadosSettings>>()?.Value.Zona()));
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDelCatalogo>(sp => CatalogoDeEstadias.Lectura(
            sp.GetRequiredService<IStayContentProvider>() as ICatalogSource<StayDetail>
                ?? sp.GetRequiredService<ICatalogSource<StayDetail>>(),
            sp.GetRequiredService<IOptionsMonitor<CatalogSettings>>().CurrentValue,
            sp.GetRequiredService<PrecioDesdeDeLasEstadias>(),
            Synergos.CMS.Web.Services.Lecturas.RotuloDelPrecioDesde.DelSitio(
                sp.GetService<Umbraco.Cms.Core.Dictionary.ICultureDictionaryFactory>(), () => CulturaDelSitio(sp))));

        // 006, vuelta 5 (D-006-P5): las habitaciones que el editor escribió como stayRoom, en las lecturas genéricas
        // (api/lecturas/habitaciones/…) con su «desde» por habitación, de la MISMA consulta por noche que las estadías. Sin
        // la fuente de contenido (`demo`) no hay habitaciones: la muestra sembrada no las tiene.
        services.AddSingleton<ICatalogSource<StayRoomDetail>>(sp =>
            IsCmsSource(sp, UmbracoStayContentSource.Vertical)
                ? ActivatorUtilities.CreateInstance<UmbracoStayRoomContentSource>(sp)
                : new SinHabitaciones());
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDelCatalogo>(sp => CatalogoDeHabitaciones.Lectura(
            sp.GetRequiredService<ICatalogSource<StayRoomDetail>>(),
            sp.GetRequiredService<IOptionsMonitor<CatalogSettings>>().CurrentValue,
            sp.GetRequiredService<PrecioDesdeDeLasEstadias>(),
            Synergos.CMS.Web.Services.Lecturas.RotuloDelPrecioDesde.DelSitio(
                sp.GetService<Umbraco.Cms.Core.Dictionary.ICultureDictionaryFactory>(), () => CulturaDelSitio(sp)),
            Synergos.CMS.Web.Services.Lecturas.TextosDeLaHabitacion.DelSitio(
                sp.GetService<Umbraco.Cms.Core.Dictionary.ICultureDictionaryFactory>(), () => CulturaDelSitio(sp))));

        // D-VERT-3.1b, tanda 3 — los viajes en las lecturas genéricas de pedidos (api/lecturas/viajes/pedidos): por
        // ViajesDelViajero, lo mismo que «Mis viajes» (los del correo de la sesión), sin el nombre ni el correo del checkout.
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDePedidos>(sp => new Synergos.CMS.Web.Services.Lecturas.LecturaDePedidosDeViajes(
            new Synergos.CMS.Web.Services.ViajesDelViajero(sp.GetRequiredService<ITravelCartService>()),
            sp.GetRequiredService<IPriceFormatter>()));

        // D-VERT-3, tanda 2 — los servicios de Booking en las lecturas genéricas (api/lecturas/booking/…): las fichas de la
        // sección cuya marca dice Synergos:Catalog:Scopes:Servicios, con las reglas del listado de esa sección. Singleton la
        // fuente (sólo sostiene accessors, IOptionsMonitor y el logger), Transient la lectura, como las demás.
        services.AddSingleton<ICatalogSource<Synergos.CMS.Web.Services.Lecturas.ServicioDeBooking>>(sp =>
            ActivatorUtilities.CreateInstance<Synergos.CMS.Web.Services.Lecturas.UmbracoServiciosDeBookingSource>(sp));
        services.AddTransient<Synergos.CMS.Interfaces.Lecturas.ILecturaDelCatalogo>(sp =>
            Synergos.CMS.Web.Services.Lecturas.CatalogoDeBooking.Lectura(
                sp.GetRequiredService<ICatalogSource<Synergos.CMS.Web.Services.Lecturas.ServicioDeBooking>>(),
                sp.GetRequiredService<IOptionsMonitor<CatalogSettings>>().CurrentValue,
                sp.GetRequiredService<IPriceFormatter>()));

        // Mapa de asientos (ADR 0127) — proveedor EXÓGENO. El CMS configura QUÉ mapa se
        // muestra y cómo se ve; el inventario de butacas —cuáles existen, cuáles están libres,
        // a qué precio— lo publica quien lo conoce. Autorar butacas en un backoffice no es un
        // modelo de contenido: es una hoja de cálculo que se desincroniza en el primer vuelo.
        //
        // El default emula una cabina real (fila 13 ausente, columna I ausente, pasillo donde
        // lo dicta la distribución, secciones por clase, filas de salida, butacas bloqueadas) y
        // es DETERMINISTA: la misma referencia da siempre el mismo mapa, para que una demo se
        // pueda grabar y un test no sea intermitente. Singleton — sin estado, catálogo fijo.
        services.AddSingleton<ISeatMapProvider, StubCabinSeatMapProvider>();

    }

    /// <summary>
    /// La cultura del sitio de la petición (<see cref="SitioDeLaPeticion"/>): en ella se leen los textos de las lecturas de
    /// Viajes, igual en la página que en la API (D-006-P5, lo menor 2).
    /// </summary>
    private static string? CulturaDelSitio(IServiceProvider sp) => sp.GetService<SitioDeLaPeticion>()?.Resolver().Cultura;

    /// <summary>Sin la fuente de contenido no hay habitaciones (la muestra sembrada no las tiene).</summary>
    private sealed class SinHabitaciones : ICatalogSource<StayRoomDetail>
    {
        public Task<IReadOnlyList<StayRoomDetail>> GetAllAsync(string? scope = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<StayRoomDetail>>([]);
    }

    /// <summary>
    /// El motor de la reserva de hotel con su correo (D-006-H2): los dos motores avisan igual, con el enlace firmado a
    /// «Mi reserva».
    /// </summary>
    private static IHotelBookingService ConAviso(IServiceProvider sp, IHotelBookingService motor)
        => new ReservaDeHotelQueAvisa(
            motor,
            sp.GetService<ITransactionalNotifier>(),
            sp.GetRequiredService<ILlaveDeLaReserva>(),
            sp.GetRequiredService<IOptions<ReservaSettings>>().Value,
            sp.GetRequiredService<ICancellationPolicyEvaluator>(),
            sp.GetService<IStayContentProvider>(),
            ahora: null,
            zonaDelSitio: sp.GetRequiredService<IOptions<ListadosSettings>>().Value.Zona());
}
