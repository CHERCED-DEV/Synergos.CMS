using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services;
using Synergos.CMS.Web.Services.Catalog;
using Synergos.CMS.Web.Services.Lecturas;
using Umbraco.Cms.Core.Dictionary;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// La habitación en el CMS (006, vuelta 5, D-006-P5): la habitación que escribe el editor (<c>stayRoom</c>) se lista y tiene
/// página sólo si su estadía la vende, con su «desde», que es el que cotiza el asistente para ESA habitación con el motor de
/// verdad; una sola consulta al motor por noche sirve a las estadías y a las habitaciones; los textos de la lectura salen
/// en la cultura del sitio, igual en la API que en el HTML; y cada estadía y cada habitación dan su propia cabecera
/// (D-006-P5b).
/// </summary>
public sealed class HabitacionesDeLasEstadiasTests
{
    private static readonly TimeZoneInfo Bogota = PrecioDesdeDeLasEstadias.ZonaDeBogota();

    /// <summary>Las 10:00 del 4 de diciembre en Bogotá.</summary>
    private static readonly DateTimeOffset Manana = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);

    private static readonly ConsultaDelCatalogo Todo = new(null, new Dictionary<string, IReadOnlyList<string>>(), null, 1, 48);

    private static readonly IPriceFormatter Precios = new EsCoPriceFormatter(new CartSettings());

    /// <summary>Las siete habitaciones como las escribe el editor: el nombre y la capacidad del motor.</summary>
    private static readonly (string Estadia, string Codigo, string Nombre, int Huespedes)[] Escritas =
    [
        ("ctg-bocagrande", "STD", "Habitación Estándar", 2),
        ("ctg-bocagrande", "DLX", "Habitación Deluxe", 3),
        ("ctg-bocagrande", "STE", "Suite Junior", 4),
        ("ctg-bocagrande", "FAM", "Habitación Familiar", 5),
        ("ctg-getsemani", "GTS", "Habitación Estándar", 2),
        ("med-provenza", "CPR", "Habitación Deluxe", 3),
        ("bog-zonat", "ZNT", "Suite Junior", 4),
    ];

    private static async Task<IReadOnlyList<StayRoomDetail>> HabitacionesAsync()
    {
        var estadias = (await new StubStayContentProvider().GetAllAsync()).ToDictionary(e => e.StayId);
        var habitaciones = new List<StayRoomDetail>();
        foreach (var grupo in Escritas.GroupBy(e => e.Estadia))
        {
            var estadia = estadias[grupo.Key] with { Url = $"/viajes/{grupo.Key}/" };
            habitaciones.AddRange(StayRoomContentRules.BuildRooms(
                estadia,
                grupo.Select(e => new StayRoomContent(e.Codigo, e.Nombre, e.Huespedes, Url: $"/viajes/{grupo.Key}/{e.Codigo.ToLowerInvariant()}/")).ToList(),
                habitaciones.Count).Value);
        }
        return habitaciones;
    }

    private static async Task<Dictionary<string, ElementoDelCatalogo>> TarjetasAsync(ILecturaDelCatalogo lectura)
        => (await lectura.ListarAsync(Todo)).Elementos.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);

    private static async Task<ILecturaDelCatalogo> LecturaAsync(PrecioDesdeDeLasEstadias? desde)
        => CatalogoDeHabitaciones.Lectura(new FuenteFija<StayRoomDetail>(await HabitacionesAsync()), new CatalogSettings(), desde);

    [Fact]
    public async Task El_desde_de_cada_habitacion_es_el_que_cotiza_el_asistente_para_esa_habitacion_con_el_motor_de_verdad()
    {
        var reloj = new RelojDeLaPrueba(Manana);
        var motor = new StubRoomAvailabilityProvider();
        var desde = new PrecioDesdeDeLasEstadias(motor, Precios, reloj, Bogota);
        var tarjetas = await TarjetasAsync(await LecturaAsync(desde));
        var asistente = new BookingController(
            motor, Substitute.For<IHotelBookingService>(), new StubCancellationPolicyEvaluator(), Precios,
            NullLogger<BookingController>.Instance, reloj,
            Microsoft.Extensions.Options.Options.Create(new ListadosSettings()), new StubStayContentProvider());
        var noche = desde.Noche();

        Assert.Equal(7, tarjetas.Count);
        foreach (var (estadia, codigo, _, _) in Escritas)
        {
            // «Reservar esta habitación»: el asistente de su estadía con la habitación puesta, la ocupación por defecto.
            var cotizado = (BookingController.SearchResponse)Assert.IsType<OkObjectResult>(await asistente.Search(
                new BookingController.SearchRequest(
                    noche, noche.AddDays(1), [new BookingController.RoomOccupancyRequest(2, null)], estadia, codigo),
                CancellationToken.None)).Value!;
            Assert.Equal(codigo, cotizado.Room);
            Assert.All(cotizado.Offers, o => Assert.Equal(codigo, o.RoomTypeCode));
            var masBarata = cotizado.Offers.MinBy(o => o.TotalPrice)!;

            var precio = tarjetas[codigo].Precio;
            Assert.NotNull(precio);
            Assert.Equal(masBarata.TotalPrice, precio.Monto);
            Assert.Equal($"Desde {masBarata.TotalPriceFormatted} por noche", precio.Rotulo);
        }

        // Cada habitación tiene el suyo, no el de su estadía: la Suite Junior no cuesta lo de la Estándar.
        Assert.Equal("Desde $ 198.000 por noche", tarjetas["STD"].Precio!.Rotulo);
        Assert.Equal("Desde $ 432.000 por noche", tarjetas["STE"].Precio!.Rotulo);
        Assert.Equal("Desde $ 486.000 por noche", tarjetas["FAM"].Precio!.Rotulo);
        Assert.Equal("Desde $ 288.000 por noche", tarjetas["CPR"].Precio!.Rotulo);
    }

    [Fact]
    public async Task Una_sola_consulta_al_motor_por_noche_sirve_a_las_estadias_y_a_las_habitaciones()
    {
        var motor = Substitute.For<IRoomAvailabilityProvider>();
        motor.SearchAsync(Arg.Any<AvailabilityQuery>(), Arg.Any<CancellationToken>()).Returns(
            [Oferta("STD", 198_000m), Oferta("STE", 432_000m), Oferta("GTS", 198_000m), Oferta("CPR", 288_000m), Oferta("ZNT", 432_000m)]);
        var desde = new PrecioDesdeDeLasEstadias(motor, Precios, new RelojDeLaPrueba(Manana), Bogota);

        var estadias = await TarjetasAsync(CatalogoDeEstadias.Lectura(new StubStayContentProvider(), new CatalogSettings(), desde));
        var habitaciones = await TarjetasAsync(await LecturaAsync(desde));
        var ficha = await (await LecturaAsync(desde)).FichaAsync("STE");

        Assert.Single(motor.ReceivedCalls());
        Assert.Equal(198_000m, estadias["ctg-bocagrande"].Precio!.Monto);
        Assert.Equal(432_000m, habitaciones["STE"].Precio!.Monto);
        Assert.Equal(432_000m, ficha!.Elemento.Precio!.Monto);
    }

    [Fact]
    public async Task Una_habitacion_donde_no_caben_dos_adultos_o_sin_cupo_queda_sin_precio_y_se_lista_igual()
    {
        // El motor no ofrece la Familiar (no caben) y la Deluxe no tiene cupo esa noche.
        var motor = Substitute.For<IRoomAvailabilityProvider>();
        motor.SearchAsync(Arg.Any<AvailabilityQuery>(), Arg.Any<CancellationToken>()).Returns(
            [Oferta("STD", 198_000m), Oferta("DLX", 288_000m, cupo: 0)]);

        var tarjetas = await TarjetasAsync(await LecturaAsync(
            new PrecioDesdeDeLasEstadias(motor, Precios, new RelojDeLaPrueba(Manana), Bogota)));

        Assert.Equal(7, tarjetas.Count);
        Assert.Equal(198_000m, tarjetas["STD"].Precio!.Monto);
        Assert.Null(tarjetas["DLX"].Precio);
        Assert.Null(tarjetas["FAM"].Precio);
    }

    [Fact]
    public async Task Con_el_motor_caido_las_habitaciones_salen_sin_precio()
    {
        var motor = Substitute.For<IRoomAvailabilityProvider>();
        motor.SearchAsync(Arg.Any<AvailabilityQuery>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("el motor no responde"));

        var tarjetas = await TarjetasAsync(await LecturaAsync(
            new PrecioDesdeDeLasEstadias(motor, Precios, new RelojDeLaPrueba(Manana), Bogota)));

        Assert.Equal(7, tarjetas.Count);
        Assert.All(tarjetas.Values, t => Assert.Null(t.Precio));
    }

    [Fact]
    public async Task La_lectura_no_trae_la_url_de_la_habitacion_y_si_su_estadia_su_ciudad_y_su_capacidad()
    {
        var tarjetas = await TarjetasAsync(await LecturaAsync(null));

        Assert.All(tarjetas.Values, t => Assert.Null(t.Url));
        Assert.Equal("ctg-bocagrande", tarjetas["STE"].Atributos[CatalogoDeHabitaciones.CampoEstadia]);
        Assert.Equal("Cartagena", tarjetas["STE"].Atributos[CatalogoDeHabitaciones.CampoCiudad]);
        Assert.Equal("Hasta 4 huéspedes", tarjetas["STE"].Atributos[CatalogoDeHabitaciones.CampoCapacidad]);
        Assert.Equal(["STD", "DLX", "STE", "FAM", "GTS", "CPR", "ZNT"], (await (await LecturaAsync(null)).ListarAsync(Todo)).Elementos.Select(e => e.Id));
    }

    [Fact]
    public async Task El_listado_de_una_estadia_filtra_por_estadia()
    {
        var lectura = await LecturaAsync(null);

        var deBocagrande = await ListadoDelCatalogoEnLaPagina.LeerAsync(
            [lectura], CatalogoDeHabitaciones.Vertical, CatalogoDeHabitaciones.CampoCapacidad, 48,
            ListadoDelCatalogoEnLaPagina.Filtros("estadia=ctg-bocagrande"));

        Assert.Equal(["STD", "DLX", "STE", "FAM"], deBocagrande.Select(t => t.Id));
        Assert.Equal("Hasta 5 huéspedes", deBocagrande[3].Subtitulo);
        Assert.Equal(
            "/hoteles/reservar/?habitacion=STE",
            ListadoDelCatalogoEnLaPagina.EnlaceConElId("/hoteles/reservar/", HabitacionEnLaPagina.Parametro, deBocagrande[2].Id));
    }

    [Fact]
    public async Task La_pagina_de_la_estadia_enlaza_cada_habitacion_a_la_suya_y_reservar_a_su_asistente()
    {
        var habitaciones = await HabitacionesAsync();
        var tarjetas = await HabitacionEnLaPagina.DeLaEstadiaAsync(
            [await LecturaAsync(null)], new FuenteFija<StayRoomDetail>(habitaciones), "ctg-bocagrande");

        Assert.Equal("/viajes/ctg-bocagrande/ste/", tarjetas.Single(t => t.Id == "STE").Url);
        Assert.Equal(
            "/viajes/ctg-bocagrande/?habitacion=STE#syn-stay-page-reserva",
            HabitacionEnLaPagina.Reservar(habitaciones.Single(h => h.Code == "STE")));
        Assert.Empty(await HabitacionEnLaPagina.DeLaEstadiaAsync(
            [await LecturaAsync(null)], new FuenteFija<StayRoomDetail>(habitaciones), "eje-salento"));
    }

    [Fact]
    public async Task Una_habitacion_que_su_estadia_no_declara_no_se_lista_ni_tiene_pagina()
    {
        var bocagrande = (await new StubStayContentProvider().GetAllAsync()).Single(e => e.StayId == "ctg-bocagrande");

        var resultado = StayRoomContentRules.BuildRooms(bocagrande,
        [
            new StayRoomContent("ste", "Suite Junior", 4, Url: "/viajes/torre/suite-junior/"),
            new StayRoomContent("GTS", "Habitación Estándar", 2, Url: "/viajes/torre/de-otra/"),
            new StayRoomContent("XYZ", "Inventada", 2, Url: "/viajes/torre/inventada/"),
            new StayRoomContent("DLX", "  ", 3, Url: "/viajes/torre/sin-nombre/"),
            new StayRoomContent("STE", "Suite Junior otra vez", 4, Url: "/viajes/torre/repetida/"),
        ]);

        var unica = Assert.Single(resultado.Value);
        Assert.Equal("STE", unica.Code);
        Assert.Equal(4, resultado.Issues.Count);
        Assert.NotNull(StayRoomController.Habitacion(resultado.Value, "/viajes/torre/suite-junior/"));
        Assert.Null(StayRoomController.Habitacion(resultado.Value, "/viajes/torre/de-otra/"));
        Assert.Null(StayRoomController.Habitacion(resultado.Value, "/viajes/torre/inventada/"));
        Assert.Null(StayRoomController.Habitacion(resultado.Value, "#"));
    }

    [Fact]
    public async Task Las_caracteristicas_son_solo_las_que_escribe_el_editor()
    {
        var bocagrande = (await new StubStayContentProvider().GetAllAsync()).Single(e => e.StayId == "ctg-bocagrande");

        var habitaciones = StayRoomContentRules.BuildRooms(bocagrande,
        [
            new StayRoomContent("STD", "Habitación Estándar"),
            new StayRoomContent("STE", "Suite Junior", 4, Features: [" Cama king ", "", "Vista al mar"]),
        ]).Value;

        Assert.Empty(habitaciones[0].Features);
        Assert.Null(habitaciones[0].MaxGuests);
        Assert.Empty(HabitacionEnLaPagina.Ficha(habitaciones[0], null).Servicios);
        Assert.Equal(["Cama king", "Vista al mar"], HabitacionEnLaPagina.Ficha(habitaciones[1], null).Servicios);
        Assert.False((await TarjetasAsync(CatalogoDeHabitaciones.Lectura(
            new FuenteFija<StayRoomDetail>(habitaciones), new CatalogSettings())))["STD"].Atributos.ContainsKey(CatalogoDeHabitaciones.CampoCapacidad));
    }

    [Fact]
    public async Task Los_datos_estructurados_de_la_habitacion_son_HotelRoom_sin_precio()
    {
        var suite = (await HabitacionesAsync()).Single(h => h.Code == "STE") with { Gallery = ["/media/a/suite.jpg"] };

        var datos = JsonDocument.Parse(HabitacionEnLaPagina.DatosEstructurados(suite, "https://synergos.local")).RootElement;

        Assert.Equal("HotelRoom", datos.GetProperty("@type").GetString());
        Assert.Equal("Suite Junior", datos.GetProperty("name").GetString());
        Assert.Equal("https://synergos.local/viajes/ctg-bocagrande/ste/", datos.GetProperty("url").GetString());
        Assert.Equal("https://synergos.local/media/a/suite.jpg", datos.GetProperty("image")[0].GetString());
        Assert.Equal(4, datos.GetProperty("occupancy").GetProperty("maxValue").GetInt32());
        Assert.Equal("LodgingBusiness", datos.GetProperty("containedInPlace").GetProperty("@type").GetString());
        Assert.False(datos.TryGetProperty("offers", out _));
    }

    [Fact]
    public void El_rotulo_y_la_capacidad_de_la_API_y_del_HTML_dicen_lo_mismo_en_la_cultura_del_sitio()
    {
        var diccionarios = Diccionarios();
        var rotulo = RotuloDelPrecioDesde.DelSitio(diccionarios, () => "es-CO");
        var capacidad = TextosDeLaHabitacion.DelSitio(diccionarios, () => "es-CO");

        // La API corre en la cultura del servidor; la página, en la del sitio.
        var (rotuloApi, capacidadApi) = EnLaCultura("en-US", () => (rotulo("$ 198.000"), capacidad(4)));
        var (rotuloHtml, capacidadHtml) = EnLaCultura("es-CO", () => (rotulo("$ 198.000"), capacidad(4)));

        Assert.Equal("Desde $ 198.000 por noche", rotuloApi);
        Assert.Equal(rotuloHtml, rotuloApi);
        Assert.Equal("Hasta 4 huéspedes", capacidadApi);
        Assert.Equal(capacidadHtml, capacidadApi);

        // Sigue al sitio, no a un idioma fijo; y sin sitio, al hilo.
        Assert.Equal("From $ 198.000 per night", EnLaCultura("es-CO", () => RotuloDelPrecioDesde.DelSitio(diccionarios, () => "en-US")("$ 198.000")));
        Assert.Equal("From $ 198.000 per night", EnLaCultura("en-US", () => RotuloDelPrecioDesde.DelSitio(diccionarios, () => null)("$ 198.000")));
        Assert.Equal("Hasta 4 huéspedes", TextosDeLaHabitacion.Capacidad(TextosDeLaHabitacion.ClaveCapacidad, 4));
        Assert.Equal("Hasta 4 huéspedes", TextosDeLaHabitacion.Capacidad("Hasta huéspedes", 4));
    }

    [Fact]
    public void Las_claves_de_la_habitacion_estan_en_el_diccionario()
    {
        var raiz = Path.Combine(RaizDelRepo(), "Synergos.CMS.Web", "uSync", "v9", "Dictionary");
        var capacidad = System.Xml.Linq.XDocument.Load(Path.Combine(raiz, "stay.room.maxguests.config")).Root!;

        Assert.Equal(TextosDeLaHabitacion.ClaveCapacidad, capacidad.Attribute("Alias")!.Value);
        Assert.Equal("Hasta {0} huéspedes", capacidad.Descendants("Translation").Single(t => t.Attribute("Language")!.Value == "es-CO").Value);
        Assert.Equal("Stay.Page.Rooms", System.Xml.Linq.XDocument.Load(Path.Combine(raiz, "stay.page.rooms.config")).Root!.Attribute("Alias")!.Value);
        Assert.Equal("Stay.Room.Book", System.Xml.Linq.XDocument.Load(Path.Combine(raiz, "stay.room.book.config")).Root!.Attribute("Alias")!.Value);
    }

    /// <summary>
    /// D-006-P5 D1: las habitaciones del contenido (los <c>stayRoom</c> de uSync) se llaman como las anuncia el motor, y
    /// «Hasta N huéspedes» es lo que el motor admite: con N adultos la ofrece, con N + 1 ya no.
    /// </summary>
    [Fact]
    public async Task El_nombre_y_la_capacidad_de_cada_habitacion_del_contenido_no_contradicen_al_motor()
    {
        var carpeta = Path.Combine(RaizDelRepo(), "Synergos.CMS.Web", "uSync", "v9", "Content");
        var nodos = Directory.EnumerateFiles(carpeta, "*.config")
            .Select(f => System.Xml.Linq.XDocument.Load(f).Root!)
            .Where(r => r.Name.LocalName == "Content")
            .ToList();
        static string? Valor(System.Xml.Linq.XElement nodo, string alias)
            => nodo.Element("Properties")?.Element(alias)?.Elements("Value").FirstOrDefault()?.Value.Trim();
        var porKey = nodos.ToDictionary(n => n.Attribute("Key")!.Value, StringComparer.OrdinalIgnoreCase);
        var habitaciones = nodos.Where(n => n.Element("Info")?.Element("ContentType")?.Value == "stayRoom").ToList();
        var reloj = new RelojDeLaPrueba(Manana);
        var motor = new StubRoomAvailabilityProvider();
        var asistente = new BookingController(
            motor, Substitute.For<IHotelBookingService>(), new StubCancellationPolicyEvaluator(), Precios,
            NullLogger<BookingController>.Instance, reloj,
            Microsoft.Extensions.Options.Options.Create(new ListadosSettings()), new StubStayContentProvider());
        var noche = new PrecioDesdeDeLasEstadias(motor, Precios, reloj, Bogota).Noche();
        async Task<IReadOnlyList<BookingController.RoomOfferResponse>> OfertasAsync(string estadia, string codigo, int adultos)
            => ((BookingController.SearchResponse)Assert.IsType<OkObjectResult>(await asistente.Search(
                new BookingController.SearchRequest(
                    noche, noche.AddDays(1), [new BookingController.RoomOccupancyRequest(adultos, null)], estadia, codigo),
                CancellationToken.None)).Value!).Offers;

        Assert.Equal(Escritas.Select(e => e.Codigo).Order(), habitaciones.Select(h => Valor(h, "roomTypeCode")!).Order());
        foreach (var habitacion in habitaciones)
        {
            var codigo = Valor(habitacion, "roomTypeCode")!;
            var nombre = Valor(habitacion, "roomName")!;
            var huespedes = int.Parse(Valor(habitacion, "roomMaxGuests")!, CultureInfo.InvariantCulture);
            var estadia = porKey[habitacion.Element("Info")!.Element("Parent")!.Attribute("Key")!.Value];
            var slug = Valor(estadia, "staySlug")!;
            Assert.Contains(codigo, Valor(estadia, "stayRoomTypeCodes")!.Split('\n', StringSplitOptions.TrimEntries));

            var caben = await OfertasAsync(slug, codigo, huespedes);
            Assert.NotEmpty(caben);
            Assert.All(caben, o => Assert.Equal((codigo, nombre), (o.RoomTypeCode, o.RoomTypeName)));
            Assert.Empty(await OfertasAsync(slug, codigo, huespedes + 1));
        }
    }

    [Fact]
    public void Dos_estadias_dan_dos_descripciones_y_la_portada_solo_cuenta_si_falta_la_suya()
    {
        const string portada = "Estadías, vuelos y autos en un solo carrito.";
        static Func<string, string?> Pagina(string alias, string? valor) => a => a == alias ? valor : null;

        var getsemani = DescripcionDeLaPagina.Resolver(Pagina("stayDescription", "Casa colonial restaurada en Getsemaní."), null, portada);
        var bocagrande = DescripcionDeLaPagina.Resolver(Pagina("stayDescription", "Torre frente al mar en Bocagrande."), null, portada);
        var suite = DescripcionDeLaPagina.Resolver(Pagina("roomDescription", "La suite con sala y vista al mar."), null, portada);

        Assert.Equal("Casa colonial restaurada en Getsemaní.", getsemani);
        Assert.Equal("Torre frente al mar en Bocagrande.", bocagrande);
        Assert.Equal("La suite con sala y vista al mar.", suite);
        Assert.Equal(portada, DescripcionDeLaPagina.Resolver(Pagina("stayDescription", null), null, portada));
        Assert.Equal("La suya", DescripcionDeLaPagina.Resolver(
            a => a switch { "seoDescription" => "La suya", "stayDescription" => "El resumen", _ => null }, null, portada));
        Assert.Contains("stayGallery", ImagenParaCompartir.PropiedadesPropias);
        Assert.Contains("roomGallery", ImagenParaCompartir.PropiedadesPropias);
    }

    [Fact]
    public void La_habitacion_sin_foto_se_comparte_con_la_de_su_estadia_y_sin_ninguna_con_la_del_sitio()
    {
        var sitio = Nodo(1, "siteRoot", null);
        var conFoto = Nodo(2, "stayListing", sitio);
        var sinFoto = Nodo(3, "stayListing", sitio);
        var suite = Nodo(4, "stayRoom", conFoto);
        var gts = Nodo(5, "stayRoom", sinFoto);
        var conLaSuya = Nodo(6, "stayRoom", conFoto);
        var otraPagina = Nodo(7, "pageBase", conFoto);
        var fotos = new Dictionary<IPublishedContent, string>
        {
            [sitio] = "https://hotel.test/media/getsemani.jpg",
            [conFoto] = "https://hotel.test/media/torre-bocagrande.jpg",
            [conLaSuya] = "https://hotel.test/media/hotel-deluxe.jpg",
        };
        string? Imagen(IPublishedContent n) => fotos.GetValueOrDefault(n);
        string? Compartida(IPublishedContent pagina) => ImagenParaCompartir.DeLaPagina(pagina, Imagen, Imagen, _ => null);

        Assert.Equal("https://hotel.test/media/torre-bocagrande.jpg", Compartida(suite));
        Assert.Equal("https://hotel.test/media/getsemani.jpg", Compartida(gts));
        Assert.Equal("https://hotel.test/media/hotel-deluxe.jpg", Compartida(conLaSuya));
        // Sólo la habitación se comparte con la de su padre: otra página sin foto, bajo una que sí tiene, va al sitio.
        Assert.Equal("https://hotel.test/media/getsemani.jpg", Compartida(otraPagina));
    }

    private static IPublishedContent Nodo(int id, string tipo, IPublishedContent? padre)
    {
        var tipoDeContenido = Substitute.For<IPublishedContentType>();
        tipoDeContenido.Alias.Returns(tipo);
        var nodo = Substitute.For<IPublishedContent>();
        nodo.Id.Returns(id);
        nodo.ContentType.Returns(tipoDeContenido);
        nodo.Parent.Returns(padre);
        nodo.Children.Returns([]);
        return nodo;
    }

    private static T EnLaCultura<T>(string nombre, Func<T> accion)
    {
        var (ui, hilo) = (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(nombre);
            return accion();
        }
        finally
        {
            (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = (ui, hilo);
        }
    }

    private static ICultureDictionaryFactory Diccionarios()
    {
        var es = Substitute.For<ICultureDictionary>();
        es[RotuloDelPrecioDesde.Clave].Returns("Desde {0} por noche");
        es[TextosDeLaHabitacion.ClaveCapacidad].Returns("Hasta {0} huéspedes");
        var en = Substitute.For<ICultureDictionary>();
        en[RotuloDelPrecioDesde.Clave].Returns("From {0} per night");
        en[TextosDeLaHabitacion.ClaveCapacidad].Returns("Up to {0} guests");
        var diccionarios = Substitute.For<ICultureDictionaryFactory>();
        diccionarios.CreateDictionary(Arg.Is<CultureInfo>(c => c.Name == "es-CO")).Returns(es);
        diccionarios.CreateDictionary(Arg.Is<CultureInfo>(c => c.Name != "es-CO")).Returns(en);
        return diccionarios;
    }

    private static string RaizDelRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("No se encontró la raíz del repo.");
    }

    private static RoomOffer Oferta(string codigo, decimal total, int cupo = 3)
        => new(codigo, codigo, $"{codigo}-NREF", "RO", total, "COP", false, 1, cupo);

    private sealed class FuenteFija<T>(IReadOnlyList<T> elementos) : ICatalogSource<T>
    {
        public Task<IReadOnlyList<T>> GetAllAsync(string? scope = null, CancellationToken cancellationToken = default)
            => Task.FromResult(elementos);
    }

    /// <summary>Un reloj fijo: estas pruebas no esperan plazos.</summary>
    private sealed class RelojDeLaPrueba(DateTimeOffset ahora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => ahora;
    }
}
