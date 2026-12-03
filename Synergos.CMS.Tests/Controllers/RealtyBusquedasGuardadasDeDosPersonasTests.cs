using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Controllers;
using static Synergos.CMS.Tests.Controllers.Lecturas.LecturasDePrueba;

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// Las búsquedas guardadas de Propiedades con DOS personas: los resultados de una búsqueda (<c>GET
/// api/realty/saved/{id}/matches</c>) se leen sólo entre las de quien pide. La de otra persona y la que no existe dan el
/// mismo 404, y la lista de cada una (<c>GET api/realty/saved</c>) trae sólo las suyas.
/// </summary>
public sealed class RealtyBusquedasGuardadasDeDosPersonasTests : IDisposable
{
    private const string CorreoDeA = "ana@ejemplo.co";
    private const string CorreoDeB = "beto@ejemplo.co";

    private readonly StubUserCollection _colecciones = new();
    private readonly StubPropertyCatalogProvider _inmuebles = new();
    private readonly StubSavedSearchService _busquedas;

    /// <summary>Un solo servicio de búsquedas para las dos personas, como el singleton de la app.</summary>
    public RealtyBusquedasGuardadasDeDosPersonasTests() => _busquedas = new StubSavedSearchService(_colecciones, _inmuebles);

    private RealtyController App(IMemberAccessGate sesion) => new(
        _inmuebles,
        Substitute.For<IVisitSchedulingService>(),
        Substitute.For<IMortgageCalculator>(),
        Substitute.For<ILeadCaptureService>(),
        _colecciones,
        _busquedas,
        Precios(),
        sesion,
        new RealtyVisitLedger());

    private async Task<string> GuardarDeA()
    {
        var guardada = Wire(await App(SesionDe(MiClave, CorreoDeA)).SaveSearch(
            new RealtyController.SaveSearchRequest(null, new RealtyController.SearchCriteria(Location: "Bogotá"), "Bogotá"),
            default));
        return guardada.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task Quien_la_guardo_ve_sus_resultados()
    {
        var id = await GuardarDeA();

        var resultado = await App(SesionDe(MiClave, CorreoDeA)).SavedMatches(id, default);

        Assert.Equal(200, Estado(resultado));
        Assert.True(Wire(resultado).GetProperty("count").GetInt32() > 0);
    }

    /// <summary>B no ve los resultados de la búsqueda de A: 404, el mismo que el de una búsqueda que no existe.</summary>
    [Fact]
    public async Task La_busqueda_de_otra_persona_es_404_como_la_que_no_existe()
    {
        var id = await GuardarDeA();

        var ajena = await App(SesionDe(OtraClave, CorreoDeB)).SavedMatches(id, default);
        var inexistente = await App(SesionDe(OtraClave, CorreoDeB)).SavedMatches("search_nope", default);

        Assert.Equal(404, Estado(ajena));
        Assert.Equal(404, Estado(inexistente));
        Assert.Equal(Cuerpo(inexistente), Cuerpo(ajena));
    }

    /// <summary>La lista de B no trae los criterios de la búsqueda de A.</summary>
    [Fact]
    public async Task La_lista_de_cada_persona_trae_solo_sus_busquedas()
    {
        var id = await GuardarDeA();

        var deB = Wire(await App(SesionDe(OtraClave, CorreoDeB)).Saved(default)).GetProperty("searches");
        var deA = Wire(await App(SesionDe(MiClave, CorreoDeA)).Saved(default)).GetProperty("searches");

        Assert.Empty(deB.EnumerateArray());
        Assert.Equal(id, Assert.Single(deA.EnumerateArray()).GetProperty("id").GetString());
    }

    [Fact]
    public async Task Sin_sesion_es_401()
    {
        var id = await GuardarDeA();

        Assert.Equal(401, Estado(await App(SinSesion()).SavedMatches(id, default)));
    }

    public void Dispose() => _colecciones.Dispose();

    private static string Cuerpo(IActionResult resultado)
        => JsonSerializer.Serialize(Assert.IsAssignableFrom<ObjectResult>(resultado).Value);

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
