using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;
using Synergos.CMS.Web.Controllers;
using Synergos.CMS.Web.Services.Lecturas;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers.Lecturas;

/// <summary>
/// Los inmuebles guardados en las lecturas genéricas de colecciones (D-VERT-3.1b), con DOS personas: lo que cada una marca
/// en la app (<c>POST api/realty/favorite</c>) es lo que lee, y sólo lo suyo. Cada lectura lee sólo las colecciones de su vertical.
/// </summary>
public sealed class LecturaDeColeccionesDePropiedadesContractTests : IDisposable
{
    private const string CorreoDeA = "ana@ejemplo.co";
    private const string CorreoDeB = "beto@ejemplo.co";

    private readonly StubUserCollection _colecciones = new();
    private readonly StubPropertyCatalogProvider _inmuebles = new();

    private RealtyController App(IMemberAccessGate sesion) => new(
        _inmuebles,
        Substitute.For<IVisitSchedulingService>(),
        Substitute.For<IMortgageCalculator>(),
        Substitute.For<ILeadCaptureService>(),
        _colecciones,
        new StubSavedSearchService(_colecciones, _inmuebles),
        Precios(),
        sesion,
        new RealtyVisitLedger());

    private LecturaDeColeccionesController Lectura(IMemberAccessGate sesion)
    {
        var catalogo = CatalogoDePropiedades.Lectura(_inmuebles, new CatalogSettings(), Precios());
        var lectura = new LecturaDeColeccionesDePropiedades(_colecciones, new[] { catalogo });
        return new LecturaDeColeccionesController(new ILecturaDeColecciones[] { lectura }, sesion)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    private static string?[] Ids(IActionResult resultado)
        => Wire(resultado).GetProperty("elementos").EnumerateArray().Select(e => e.GetProperty("id").GetString()).ToArray();

    [Fact]
    public async Task Cada_persona_lee_lo_que_guardo_en_la_app_y_solo_eso()
    {
        await App(SesionDe(MiClave, CorreoDeA)).AddFavorite(new RealtyController.FavoriteRequest(null, "prop-001"), default);
        await App(SesionDe(MiClave, CorreoDeA)).AddFavorite(new RealtyController.FavoriteRequest(null, "ya-no-existe"), default);
        await App(SesionDe(OtraClave, CorreoDeB)).AddFavorite(new RealtyController.FavoriteRequest(null, "prop-003"), default);

        var deA = Wire(await Lectura(SesionDe(MiClave, CorreoDeA)).Coleccion("propiedades", "favorites", default));
        var deB = await Lectura(SesionDe(OtraClave, CorreoDeB)).Coleccion("propiedades", "favorites", default);

        var elementos = deA.GetProperty("elementos");
        Assert.Equal(new[] { "prop-001", "ya-no-existe" }, elementos.EnumerateArray().Select(e => e.GetProperty("id").GetString()).Order());
        var guardado = elementos.EnumerateArray().Single(e => e.GetProperty("id").GetString() == "prop-001");
        Assert.Equal("prop-001", guardado.GetProperty("elemento").GetProperty("id").GetString());
        var ido = elementos.EnumerateArray().Single(e => e.GetProperty("id").GetString() == "ya-no-existe");
        Assert.Equal(JsonValueKind.Null, ido.GetProperty("elemento").ValueKind);
        Assert.Equal(new[] { "prop-003" }, Ids(deB));
    }

    /// <summary>Lo que B quita en la app deja de salir en su lectura, y no toca lo de A.</summary>
    [Fact]
    public async Task Quitar_en_la_app_es_quitar_en_la_lectura()
    {
        await App(SesionDe(MiClave, CorreoDeA)).AddFavorite(new RealtyController.FavoriteRequest(null, "prop-001"), default);
        await App(SesionDe(OtraClave, CorreoDeB)).AddFavorite(new RealtyController.FavoriteRequest(null, "prop-001"), default);

        await App(SesionDe(OtraClave, CorreoDeB)).RemoveFavorite(new RealtyController.FavoriteRequest(null, "prop-001"), default);

        Assert.Empty(Ids(await Lectura(SesionDe(OtraClave, CorreoDeB)).Coleccion("propiedades", "favorites", default)));
        Assert.Equal(new[] { "prop-001" }, Ids(await Lectura(SesionDe(MiClave, CorreoDeA)).Coleccion("propiedades", "favorites", default)));
    }

    /// <summary>
    /// Las búsquedas guardadas y la lista de deseos de la tienda viven en el mismo seam con otro nombre: aquí no salen,
    /// ni como «ya no está».
    /// </summary>
    [Fact]
    public async Task Solo_lee_su_coleccion()
    {
        await App(SesionDe(MiClave, CorreoDeA)).SaveSearch(
            new RealtyController.SaveSearchRequest(null, new RealtyController.SearchCriteria(Location: "Bogotá"), "Bogotá"), default);
        await _colecciones.AddAsync(CorreoDeA, "wishlist", "tec-laptop-pro-14");

        Assert.Empty(Ids(await Lectura(SesionDe(MiClave, CorreoDeA)).Coleccion("propiedades", StubSavedSearchService.CollectionName, default)));
        Assert.Empty(Ids(await Lectura(SesionDe(MiClave, CorreoDeA)).Coleccion("propiedades", "wishlist", default)));
    }

    /// <summary>
    /// Cada lectura admite sólo las colecciones de SU vertical (D-VERT-3.1b): los guardados de Propiedades no salen por
    /// Blogs ni por la tienda, ni como «ya no está». Cada una sigue leyendo la suya.
    /// </summary>
    [Fact]
    public async Task Blogs_y_la_tienda_no_ven_los_guardados_de_Propiedades()
    {
        await App(SesionDe(MiClave, CorreoDeA)).AddFavorite(new RealtyController.FavoriteRequest(null, "prop-001"), default);
        await _colecciones.AddAsync(CorreoDeA, LecturaDeColeccionesDeBlogs.Guardados, "post-1");
        await _colecciones.AddAsync(CorreoDeA, LecturaDeColeccionesDeLaTienda.Deseos, "tec-laptop-pro-14");
        var lecturas = new LecturaDeColeccionesController(
            new ILecturaDeColecciones[]
            {
                new LecturaDeColeccionesDeBlogs(_colecciones, []),
                new LecturaDeColeccionesDeLaTienda(_colecciones, []),
            },
            SesionDe(MiClave, CorreoDeA));

        Assert.Empty(Ids(await lecturas.Coleccion("blogs", LecturaDeColeccionesDePropiedades.Favoritos, default)));
        Assert.Empty(Ids(await lecturas.Coleccion("tienda", LecturaDeColeccionesDePropiedades.Favoritos, default)));
        Assert.Equal(new[] { "post-1" }, Ids(await lecturas.Coleccion("blogs", "saved", default)));
        Assert.Equal(new[] { "tec-laptop-pro-14" }, Ids(await lecturas.Coleccion("tienda", "wishlist", default)));
    }

    [Fact]
    public async Task Sin_sesion_es_401()
    {
        Assert.Equal(401, Estado(await Lectura(SinSesion()).Coleccion("propiedades", "favorites", default)));
    }

    public void Dispose() => _colecciones.Dispose();

    private static IMemberAccessGate SesionDe(Guid clave, string correo)
    {
        var sesion = Substitute.For<IMemberAccessGate>();
        sesion.IsAuthenticated.Returns(true);
        sesion.CurrentMemberKey.Returns(clave);
        sesion.CurrentMemberEmail.Returns(correo);
        sesion.HasAnyRole(Arg.Any<string?>()).Returns(false);
        return sesion;
    }
}
