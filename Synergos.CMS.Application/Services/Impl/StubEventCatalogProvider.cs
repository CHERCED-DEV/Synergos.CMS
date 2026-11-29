using System.Collections.Concurrent;
using System.Globalization;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Default <see cref="IEventCatalogProvider"/> — catálogo de eventos STUB para que
/// el vertical Eventos corra end-to-end en demo sin un índice/ticketing real (mismo
/// patrón stub-first que <c>StubRoomAvailabilityProvider</c> /
/// <c>StubFlightAvailabilityProvider</c> / <c>StubProductCatalogProvider</c>).
/// Sirve un catálogo sembrado en memoria (varios eventos × tiers × seat-map),
/// aplica el filtro de texto libre y resuelve la ficha completa de un evento.
/// </summary>
/// <remarks>
/// Lógica pura y determinista en <c>Synergos.CMS.Application</c> — cero dependencia
/// de Umbraco/AspNetCore (ADR 0002). El seat-map de los eventos modo <c>reserved</c>
/// es JSON-compatible con el componente <c>synergos-seat-map</c> (zonas → filas →
/// asientos). El adapter real (Examine sobre <c>eventPage</c>, o un ticketing
/// externo) implementa la misma seam y se registra en su lugar vía el composer sin
/// tocar el motor ni el módulo Angular.
/// </remarks>
public sealed class StubEventCatalogProvider : IEventCatalogProvider
{
    private const string Currency = "COP";

    /// <summary>
    /// Colombia, la zona del sitio: UTC−5 todo el año, sin horario de verano (el mismo desfase que
    /// fija <c>UmbracoEventCatalogSource</c>).
    /// </summary>
    private static readonly TimeSpan Colombia = TimeSpan.FromHours(-5);

    /// <summary>
    /// El cierre de una ventana «hasta el día ancla + <paramref name="dias"/>»: el instante en que ese día
    /// TERMINA en Colombia, exclusivo (#195).
    /// </summary>
    /// <remarks>
    /// <b>No es medianoche UTC del día siguiente</b>: eso cerraría la venta a las siete de la
    /// noche del día que la tarjeta todavía promete. Es la medianoche de Bogotá, cinco horas más
    /// tarde en UTC.
    /// </remarks>
    private static DateTimeOffset AlTerminarElDia(DateTimeOffset ancla, int dias)
        => ancla.AddDays(dias + 1);

    private static readonly CultureInfo EsCo = CultureInfo.GetCultureInfo("es-CO");

    /// <summary>«14 de agosto de 2026»: el día <paramref name="dias"/> después del ancla, como se lee en Colombia.</summary>
    private static string Dia(DateTimeOffset ancla, int dias)
        => ancla.AddDays(dias).ToString("d 'de' MMMM 'de' yyyy", EsCo);

    /// <summary>
    /// El ancla del catálogo: la medianoche de HOY en Colombia (016-contenido-piezas). Las fechas del catálogo de muestra
    /// eran fijas y en noviembre de 2026 tres de los cuatro eventos ya habían pasado: ahora cada fecha es «ancla + N
    /// días», con la misma separación de siempre. Con el reloj en el 26 de julio de 2026 salen exactamente las fechas
    /// de antes, que es lo que fijan las pruebas.
    /// </summary>
    internal static DateTimeOffset AnclaDe(TimeProvider reloj)
    {
        ArgumentNullException.ThrowIfNull(reloj);
        var hoy = reloj.GetUtcNow().ToOffset(Colombia);
        return new DateTimeOffset(hoy.Year, hoy.Month, hoy.Day, 0, 0, 0, Colombia);
    }

    // Catálogo sembrado (4 eventos, mezcla general/reserved) + eventos publicados
    // por organizadores en runtime (PublishEventAsync). ConcurrentDictionary
    // keyed por id → el estado (eventos creados en la demo) vive en el proceso,
    // igual que el resto de stubs del motor. Sembrado en el ctor estático.
    // Estado de INSTANCIA, no estático. En producción da igual —el composer registra este
    // proveedor con AddSingleton, así que hay exactamente uno— pero en tests cada `new` es un
    // catálogo limpio. Con el estático, una clase de test que publicaba se filtraba a las
    // demás: un publish de un item aterrizando ENTRE las dos búsquedas de
    // los tests de catálogo hacía divergir las secuencias de ids. Fallaba ~1 de cada 16
    // corridas completas, y solo entre las dos búsquedas —después el listado extra salía en
    // ambas y la igualdad volvía a cumplirse—, que es justo por qué era tan esquivo.
    private readonly ConcurrentDictionary<string, EventDetail> _catalog;

    // Contador monotónico para el id de eventos publicados por organizadores.
    private int _publishedCounter;

    private readonly ICatalogIndex<EventSummary> _index;

    /// <summary>Ctor por defecto: el motor, sin tope de página (esta seam devuelve todo).</summary>
    public StubEventCatalogProvider()
        : this(TimeProvider.System)
    {
    }

    /// <summary>Con el reloj dado: las fechas del catálogo se cuentan desde su «hoy» (ver <see cref="AnclaDe"/>).</summary>
    public StubEventCatalogProvider(TimeProvider reloj)
        : this(new InMemoryCatalogIndex<EventSummary>(Descriptor, CatalogSettings.Unpaged), reloj)
    {
    }

    internal StubEventCatalogProvider(ICatalogIndex<EventSummary> index)
        : this(index, TimeProvider.System)
    {
    }

    internal StubEventCatalogProvider(ICatalogIndex<EventSummary> index, TimeProvider reloj)
    {
        _index = index ?? throw new ArgumentNullException(nameof(index));
        _catalog = BuildCatalog(AnclaDe(reloj));
    }

    /// <summary>
    /// Lo que Eventos DECLARA sobre su catálogo. Cero lógica.
    /// </summary>
    internal static CatalogDescriptor<EventSummary> Descriptor { get; } = new(
        idOf: s => s.Id,
        searchFields: new[]
        {
            new CatalogSearchField<EventSummary>(5, s => s.Title),
            // La ciudad discrimina de verdad en un catálogo de eventos ("¿qué hay en
            // Bogotá?" es LA pregunta), así que pesa más que la categoría.
            new CatalogSearchField<EventSummary>(3, s => s.City),
            new CatalogSearchField<EventSummary>(3, s => s.Venue),
            new CatalogSearchField<EventSummary>(2, s => s.Category),
        },
        // El orden histórico: por fecha de inicio. En una agenda, lo próximo va primero.
        defaultOrder: events => events.OrderBy(s => s.StartUtc),
        filters: new CatalogFilter<EventSummary>[]
        {
            new CatalogTermFilter<EventSummary>("category", "Categoría", s => new[] { s.Category }),
            new CatalogTermFilter<EventSummary>("city", "Ciudad", s => new[] { s.City }),
        });

    public Task<IReadOnlyList<EventSummary>> SearchAsync(string? query, CancellationToken cancellationToken = default)
    {
        // _catalog.Values se lee FRESCO en cada búsqueda, y de ahí sale gratis el
        // read-your-writes que este vertical necesita: el organizador publica y lo ve en la
        // misma pantalla. El motor es una función pura sin caché (lo dice su contrato), así
        // que no hay nada que invalidar — justamente lo que un índice asíncrono rompería.
        var results = _index.Search(
            _catalog.Values.Select(e => e.Summary).ToList(),
            // Take explícito + Unpaged en el ctor: esta seam promete TODA la agenda.
            new CatalogQuery(Text: query, Take: int.MaxValue));

        return Task.FromResult(results.Items);
    }

    public Task<EventDetail?> GetEventAsync(string eventId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(eventId))
        {
            return Task.FromResult<EventDetail?>(null);
        }

        var id = eventId.Trim();
        var match = _catalog.Values.FirstOrDefault(e =>
            string.Equals(e.Summary.Id, id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(e.Summary.Slug, id, StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(match);
    }

    public Task<EventDetail> PublishEventAsync(EventDetail draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        // Id vacío = alta: lo asigna el catálogo, que es quien almacena. Id presente =
        // re-publicación: se respeta y reemplaza (idempotente).
        var published = string.IsNullOrWhiteSpace(draft.Summary.Id)
            ? draft with { Summary = draft.Summary with { Id = NextPublishedId() } }
            : draft;

        _catalog[published.Summary.Id] = published;
        return Task.FromResult(published);
    }

    /// <summary>
    /// El siguiente id estable para un evento publicado por un organizador
    /// (<c>evt-org-N</c>). Determinista dentro del proceso; el adapter real devuelve el
    /// id del CMS/índice en su lugar.
    /// </summary>
    /// <remarks>
    /// Privado a propósito: era <c>public static</c> y el management service se lo llamaba
    /// a la CLASE CONCRETA, saltándose la seam. Ahora nadie fuera de este stub puede
    /// acuñar ids del stub.
    /// </remarks>
    private string NextPublishedId()
        => $"evt-org-{Interlocked.Increment(ref _publishedCounter)}";

    private static ConcurrentDictionary<string, EventDetail> BuildCatalog(DateTimeOffset ancla)
    {
        // Los instantes, contados desde el ancla con la separación de siempre (en UTC, como antes).
        var inicioFestival = ancla.AddDays(20).AddHours(14).ToUniversalTime();
        var inicioSinfonico = ancla.AddDays(70).AddHours(19).ToUniversalTime();
        var inicioCumbre = ancla.AddDays(58).AddHours(8).AddMinutes(30).ToUniversalTime();
        // La obra es «Cuento de Navidad»: el próximo 14 de diciembre que todavía no haya llegado, a las 15:30. Antes pedía
        // 20 días por delante y a finales de noviembre la mandaba al diciembre del año siguiente (D-016-C23).
        var diciembre = new DateTimeOffset(ancla.Year, 12, 14, 0, 0, 0, Colombia);
        if (diciembre <= ancla) { diciembre = diciembre.AddYears(1); }
        var diasHastaLaObra = (int)(diciembre - ancla).TotalDays;
        var inicioObra = diciembre.AddHours(15).AddMinutes(30).ToUniversalTime();
        static int Anio(DateTimeOffset instante) => instante.ToOffset(Colombia).Year;
        var mesDelSinfonico = inicioSinfonico.ToOffset(Colombia).ToString("MMMM", EsCo);
        mesDelSinfonico = EsCo.TextInfo.ToUpper(mesDelSinfonico[0]) + mesDelSinfonico[1..];

        var festival = new EventDetail(
            Summary: new EventSummary(
                Id: "evt-festival-estereo",
                Slug: "festival-estereo-2026",
                Title: $"Festival Sabana Sonora {Anio(inicioFestival)}",
                Category: "Música",
                City: "Bogotá",
                Venue: "Parque Simón Bolívar",
                // 14:00 Bogotá (UTC-5) = la primera fila de la agenda. La pantalla
                // formatea con Intl en la zona del navegador, así que el instante se
                // elige por cómo se LEE en Colombia, no por cómo se escribe en UTC.
                StartUtc: inicioFestival,
                ImageUrl: "/media/eventos/festival-estereo.jpg",
                PriceFrom: 180_000m,
                Currency: Currency,
                Mode: "general",
                Geo: new EventGeo(4.6584, -74.0936)), // Parque Simón Bolívar, Bogotá
            Description: "Dos escenarios, más de 20 artistas nacionales e internacionales y zona gastronómica. La cita musical del año en Bogotá.",
            Organizer: "Faro Sonoro Producciones",
            Tiers: new[]
            {
                new EventTier(
                    "GEN", "General", 180_000m, Currency, Capacity: 5000, Remaining: 1240, MaxPerOrder: 6,
                    Description: "Acceso de pie a los dos escenarios durante toda la jornada, desde las 14:00.",
                    Perks: new[]
                    {
                        "Circulación libre entre el Escenario Norte y el Sur",
                        "Más de 20 puestos de comida y bebida en el predio",
                        "Puntos de agua potable gratuitos en todo el recinto",
                    },
                    SaleWindow: $"Hasta el {Dia(ancla, 19)}",
                    SaleClosesUtc: AlTerminarElDia(ancla, 19)),
                new EventTier(
                    "VIP", "VIP", 420_000m, Currency, Capacity: 800, Remaining: 95, MaxPerOrder: 4,
                    Description: "Zona vallada frente al Escenario Sur, con aforo reducido y servicios aparte.",
                    Perks: new[]
                    {
                        "Plataforma elevada con vista directa, a 15 metros del Escenario Sur",
                        "Barra propia y baños sin fila",
                        "Ingreso por la puerta 1, sin pasar por taquilla",
                        "Casillero con carga para el celular",
                    },
                    SaleWindow: $"Hasta el {Dia(ancla, 15)}",
                    Featured: true,
                    SaleClosesUtc: AlTerminarElDia(ancla, 15)),
                new EventTier(
                    "EARLY", "Preventa", 140_000m, Currency, Capacity: 1000, Remaining: 0, MaxPerOrder: 6,
                    Description: "Tarifa de lanzamiento de diciembre, con las mismas condiciones que la entrada General.",
                    Perks: new[]
                    {
                        "40.000 pesos por debajo del precio de lista",
                        "Cupo limitado a 1.000 boletas, sin reposición",
                        "Manilla enviada a domicilio la semana previa al festival",
                    },
                    SaleWindow: $"Cerró el {Dia(ancla, -148)}",
                    SaleClosesUtc: AlTerminarElDia(ancla, -148)),
            },
            SeatMap: null,
            Artist: new EventArtist("Cordillera Eléctrica", "Headliner · fusión andina y electrónica en vivo", 0),
            Highlights: new[]
            {
                "Dos escenarios en paralelo, sin cruces de set",
                "Más de 20 artistas nacionales e internacionales",
                "Cierre estelar con Cordillera Eléctrica",
                "Zona gastronómica al aire libre, abierta todo el día",
                "E-ticket QR y check-in ágil en el ingreso",
                "Aforo controlado en el Parque Simón Bolívar",
            },
            Sessions: new[]
            {
                new EventSession("fest-s1", "14:00", "Apertura de puertas y zona de food trucks", ""),
                new EventSession("fest-s2", "16:00", "Bandas emergentes en el Escenario Norte", "La Sonora Bogotá"),
                new EventSession("fest-s3", "18:30", "Cumbia electrónica en el Escenario Sur", "Bruma Tropical"),
                new EventSession("fest-s4", "20:30", "Acto internacional invitado en el Escenario Norte", "Selva Neón"),
                new EventSession("fest-s5", "22:00", "Cierre estelar en el Escenario Sur", "Cordillera Eléctrica"),
            });

        var teatro = new EventDetail(
            Summary: new EventSummary(
                Id: "evt-concierto-sinfonico",
                Slug: "concierto-sinfonico-octubre",
                Title: $"Concierto Sinfónico de {mesDelSinfonico}",
                Category: "Música",
                City: "Medellín",
                Venue: "Teatro Metropolitano",
                // 4 oct 19:00 Bogotá = apertura de puertas (primera fila de la agenda).
                // OJO: estaba como 4-oct 00:00Z, y medianoche UTC RETROCEDE UN DÍA en
                // toda América — la ficha decía "sábado 3 de octubre" mientras la venta
                // de Balcón cerraba "hasta el 3 de octubre", el mismo día que pintaba.
                StartUtc: inicioSinfonico,
                ImageUrl: "/media/eventos/sinfonico.jpg",
                PriceFrom: 90_000m,
                Currency: Currency,
                Mode: "reserved",
                Geo: new EventGeo(6.2447, -75.5749)), // Teatro Metropolitano, Medellín
            Description: "La Orquesta Sinfónica Alborada interpreta un programa de clásicos. Asientos numerados por zona.",
            Organizer: "Teatro Metropolitano",
            Tiers: new[]
            {
                new EventTier(
                    "PLATEA", "Platea", 180_000m, Currency, Capacity: 12, Remaining: 9, MaxPerOrder: 6, ZoneId: "platea",
                    Description: "Butaca numerada al nivel de la orquesta, en el frente de la sala.",
                    Perks: new[]
                    {
                        "Filas A y B, a menos de diez metros del director",
                        "Programa de mano impreso con las notas del repertorio",
                        "Copa de vino en el intermedio",
                    },
                    SaleWindow: $"Hasta el {Dia(ancla, 68)}",
                    Featured: true,
                    SaleClosesUtc: AlTerminarElDia(ancla, 68)),
                new EventTier(
                    "BALCON", "Balcón", 90_000m, Currency, Capacity: 12, Remaining: 12, MaxPerOrder: 6, ZoneId: "balcon",
                    Description: "Segundo nivel, con el escenario completo a la vista.",
                    Perks: new[]
                    {
                        // Filas C y D = exactamente las que trae la zona "balcon" del seat-map.
                        "Filas C y D, en el primer balcón sobre la platea",
                        "Ascensor directo desde el vestíbulo, sin escaleras",
                        "Guardarropa sin costo durante la función",
                    },
                    SaleWindow: $"Hasta el {Dia(ancla, 69)}",
                    SaleClosesUtc: AlTerminarElDia(ancla, 69)),
            },
            SeatMap: new EventSeatMap(
                VenueName: "Teatro Metropolitano",
                Zones: new[]
                {
                    new EventZone(
                        Id: "platea",
                        Name: "Platea",
                        Price: 180_000m,
                        Currency: Currency,
                        TierCode: "PLATEA",
                        Rows: new[]
                        {
                            BuildRow("A", 6, soldLabels: new[] { "A3" }),
                            BuildRow("B", 6, soldLabels: new[] { "B1", "B2" }),
                        }),
                    new EventZone(
                        Id: "balcon",
                        Name: "Balcón",
                        Price: 90_000m,
                        Currency: Currency,
                        TierCode: "BALCON",
                        Rows: new[]
                        {
                            BuildRow("C", 6, soldLabels: Array.Empty<string>()),
                            BuildRow("D", 6, soldLabels: Array.Empty<string>()),
                        }),
                }),
            Artist: new EventArtist("Orquesta Sinfónica Alborada", "Orquesta Sinfónica Alborada, con dirección invitada de Santiago Villa", 0),
            Highlights: new[]
            {
                "Programa de clásicos: Beethoven, Dvořák y Chaikovski",
                "Dirección invitada del maestro Santiago Villa",
                "Asientos numerados por zona: Platea o Balcón",
                "Acústica del Teatro Metropolitano de Medellín",
                "Charla previa gratuita sobre el repertorio",
                "Confirmación inmediata con e-ticket QR",
            },
            Sessions: new[]
            {
                new EventSession("sinf-s1", "19:00", "Apertura de puertas y acomodación por zona", ""),
                new EventSession("sinf-s2", "19:40", "Charla previa: claves del programa", "Santiago Villa"),
                new EventSession("sinf-s3", "20:00", "Primera parte: Beethoven y Dvořák", "Orquesta Sinfónica Alborada"),
                new EventSession("sinf-s4", "20:50", "Intermedio", ""),
                new EventSession("sinf-s5", "21:10", "Segunda parte y bis: Chaikovski", "Orquesta Sinfónica Alborada"),
            });

        var conferencia = new EventDetail(
            Summary: new EventSummary(
                Id: "evt-cumbre-tech",
                Slug: "cumbre-tech-2026",
                Title: $"Cumbre Tech {Anio(inicioCumbre)}",
                Category: "Conferencia",
                City: "Bogotá",
                Venue: "Ágora Centro de Convenciones",
                // 08:30 Bogotá = registro y acreditación (primera fila de la agenda).
                StartUtc: inicioCumbre,
                ImageUrl: "/media/eventos/cumbre-tech.jpg",
                PriceFrom: 250_000m,
                Currency: Currency,
                Mode: "general",
                Geo: new EventGeo(4.6301, -74.0915)), // Ágora Bogotá, junto a Corferias (antes 4.6280, -74.0644: el Parque Nacional)
            Description: "Keynotes de líderes de la industria, talleres prácticos y networking. El evento de tecnología más grande del país.",
            Organizer: "Foro Tecnológico Cordillera",
            Tiers: new[]
            {
                new EventTier(
                    "STD", "Estándar", 250_000m, Currency, Capacity: 1200, Remaining: 430, MaxPerOrder: 10,
                    Description: "Jornada completa en el auditorio principal, de la apertura al cierre.",
                    Perks: new[]
                    {
                        // Lo que el auditorio DA según la agenda: keynote (09:30) + panel
                        // (11:00). Decía "las cuatro charlas" y la agenda solo tiene dos:
                        // s1 es registro, s4 es taller de plan Pro y s5 es networking.
                        "Keynote de apertura y panel sobre escalar producto en Latinoamérica",
                        "Zona de demos con 18 startups colombianas",
                        "Almuerzo y estación de café incluidos",
                        "Directorio de asistentes para agendar reuniones",
                    },
                    SaleWindow: $"Hasta el {Dia(ancla, 54)}",
                    SaleClosesUtc: AlTerminarElDia(ancla, 54)),
                new EventTier(
                    "PRO", "Pro", 480_000m, Currency, Capacity: 300, Remaining: 58, MaxPerOrder: 5,
                    Description: "Todo lo del plan Estándar más los cuatro talleres prácticos de la tarde.",
                    Perks: new[]
                    {
                        "Cupo garantizado en el taller que elija, con 25 puestos por sala",
                        "Grabaciones de todas las sesiones por 90 días",
                        "Mesa de trabajo con los ponentes al cierre",
                        "Silla numerada en las primeras cinco filas",
                    },
                    SaleWindow: $"Hasta el {Dia(ancla, 48)}",
                    Featured: true,
                    SaleClosesUtc: AlTerminarElDia(ancla, 48)),
            },
            SeatMap: null,
            Artist: new EventArtist("Valeria Cárdenas", "Keynote principal · VP de Ingeniería, plataforma fintech latam", 0, Role: "Ponente"),
            Highlights: new[]
            {
                "Keynotes de líderes de producto e ingeniería",
                "Talleres prácticos incluidos con el plan Pro",
                "Networking con hasta 1.500 asistentes del sector tech",
                "Demos en vivo de startups colombianas",
                "Ágora Centro de Convenciones, corazón de Bogotá",
                "Certificado digital de asistencia",
            },
            Sessions: new[]
            {
                new EventSession("tech-s1", "08:30", "Registro y acreditación", ""),
                new EventSession("tech-s2", "09:30", "Keynote de apertura: el futuro del software en Colombia", "Valeria Cárdenas"),
                new EventSession("tech-s3", "11:00", "Panel: escalar producto en mercados latam", "Mariana Ospina y Julián Ríos"),
                new EventSession("tech-s4", "13:30", "Talleres prácticos simultáneos (acceso plan Pro)", "Tomás Arbeláez y el equipo del Foro"),
                new EventSession("tech-s5", "16:00", "Networking y cierre", ""),
            });

        var teatroInfantil = new EventDetail(
            Summary: new EventSummary(
                Id: "evt-obra-infantil",
                Slug: "obra-infantil-navidad",
                Title: "Obra Infantil: Cuento de Navidad",
                Category: "Teatro",
                City: "Cali",
                Venue: "Teatro Municipal",
                // 15:30 Bogotá = apertura de puertas (primera fila de la agenda). Estaba
                // en 19:00Z = 14:00 local: la ficha anunciaba el evento HORA Y MEDIA
                // antes de que, según su propia agenda, se abrieran las puertas.
                StartUtc: inicioObra,
                ImageUrl: "/media/eventos/obra-infantil.jpg",
                PriceFrom: 45_000m,
                Currency: Currency,
                Mode: "general",
                Geo: new EventGeo(3.4508, -76.5320)), // Teatro Municipal, Cali
            Description: "Una adaptación familiar del clásico de Dickens, con música en vivo. Apta para todo público.",
            Organizer: "Teatro Municipal de Cali",
            Tiers: new[]
            {
                new EventTier(
                    "GEN", "General", 45_000m, Currency, Capacity: 400, Remaining: 210, MaxPerOrder: 8,
                    Description: "Entrada por persona, con acomodación libre en la sala desde las 15:30.",
                    // Los tres perks anteriores REPETÍAN casi palabra por palabra tres
                    // Highlights de este mismo evento (los 70 minutos, los villancicos y
                    // el encuentro con el elenco), y ambos bloques se pintan en la misma
                    // pantalla. Los Highlights dicen POR QUÉ venir; el tier dice QUÉ
                    // recibe quien compra — que es lo único que la tarjeta aportaba de más.
                    Perks: new[]
                    {
                        "Boleta individual: los niños también ocupan asiento",
                        // "Cambio de fecha" prometía otras funciones: el catálogo modela
                        // UNA fecha por evento, así que la promesa no tenía a dónde ir.
                        "Devolución del 100% hasta 48 horas antes de la función",
                        "Acceso para silla de ruedas y dos puestos reservados",
                    },
                    SaleWindow: $"Hasta el {Dia(ancla, diasHastaLaObra - 1)}",
                    Featured: true,
                    SaleClosesUtc: AlTerminarElDia(ancla, diasHastaLaObra - 1)),
            },
            SeatMap: null,
            Artist: new EventArtist("Compañía Teatral La Ronda", "Compañía residente · teatro familiar y música en vivo", 0),
            Highlights: new[]
            {
                "Adaptación familiar del clásico de Charles Dickens",
                "Villancicos y música orquestal interpretados en vivo",
                "Títeres, proyecciones y nieve escénica",
                "Función de 70 minutos apta desde los 4 años",
                "En la sala histórica del Teatro Municipal de Cali",
                "Encuentro con el elenco al final de la función",
            },
            Sessions: new[]
            {
                new EventSession("obra-s1", "15:30", "Apertura de puertas y acomodación", ""),
                new EventSession("obra-s2", "16:00", "Preludio de villancicos en vivo", "Ensamble del Teatro Municipal"),
                new EventSession("obra-s3", "16:15", "Función: Cuento de Navidad", "Compañía Teatral La Ronda"),
                new EventSession("obra-s4", "17:25", "Encuentro con el elenco y fotos", ""),
            });

        var seeded = new[] { festival, teatro, conferencia, teatroInfantil };
        var map = new ConcurrentDictionary<string, EventDetail>(StringComparer.Ordinal);
        foreach (var e in seeded)
        {
            map[e.Summary.Id] = e;
        }
        return map;
    }

    // Construye una fila de N asientos; los que estén en soldLabels arrancan como
    // "sold" (el resto "free"). Determinista para que la demo sea reproducible.
    private static EventRow BuildRow(string rowLabel, int count, IReadOnlyList<string> soldLabels)
    {
        var seats = new List<EventSeat>(count);
        for (var i = 1; i <= count; i++)
        {
            var label = $"{rowLabel}{i}";
            var status = soldLabels.Contains(label, StringComparer.OrdinalIgnoreCase) ? "sold" : "free";
            seats.Add(new EventSeat($"seat-{label}", label, status));
        }
        return new EventRow(rowLabel, seats);
    }
}

/// <summary>
/// La fuente de demo de Eventos: sirve los resúmenes del catálogo sembrado de
/// <see cref="StubEventCatalogProvider"/>. Es lo que la Ola A sustituye por el contenido del
/// editor cambiando <c>Synergos:Catalog:Sources:Events</c> a <c>cms</c>.
/// </summary>
/// <remarks>
/// <para>Calca <c>ShopDemoCatalogSource</c>, con una diferencia: Tienda tiene su seed en una
/// clase aparte (<c>ShopDemoSeed</c>) y aquí el catálogo es privado del stub, así que esta
/// fuente lo pide por la SEAM (<see cref="IEventCatalogProvider.SearchAsync"/>) en vez de
/// abrirle un miembro público al stub solo para esto. No hay ciclo:
/// <see cref="StubEventCatalogProvider"/> no depende de <see cref="ICatalogSource{T}"/>.</para>
///
/// <para>Ignora el <c>scope</c>: el seed es un solo catálogo, sin siteRoots. La fuente
/// Umbraco-backed SÍ lo honra, leyéndolo de <c>Synergos:Catalog:Scopes:Events</c>.</para>
/// </remarks>
public sealed class EventsDemoCatalogSource : ICatalogSource<EventSummary>
{
    private readonly IEventCatalogProvider _catalog;

    public EventsDemoCatalogSource(IEventCatalogProvider catalog)
        => _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

    public Task<IReadOnlyList<EventSummary>> GetAllAsync(string? scope = null, CancellationToken cancellationToken = default)
        // Query nula = toda la agenda, que es justo lo que esta seam promete.
        => _catalog.SearchAsync(null, cancellationToken);
}
