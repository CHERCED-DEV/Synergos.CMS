using System.Text.Json;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Services;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// El JSON-LD dice la verdad (D-016-Z5): el logo es el medio de logo del sitio y no la foto para compartir, el autor es
/// quien firma y no el sitio, y las fechas llevan la zona del sitio.
/// </summary>
public sealed class DatosEstructuradosTests
{
    private static readonly TimeZoneInfo Bogota = new ListadosSettings().Zona()!;

    private static BrandTheme Tema(string? logo)
        => new(null, null, null, null, null, null, null, logo, null, null);

    [Fact]
    public void El_logo_es_el_medio_de_logo_del_sitio_y_sin_el_no_hay_logo()
    {
        Assert.Equal("/media/logo.svg", DatosEstructurados.Logo(Tema("/media/logo.svg")));
        Assert.Null(DatosEstructurados.Logo(Tema(" ")));
        Assert.Null(DatosEstructurados.Logo(null));
    }

    [Theory]
    [InlineData(true, "Organization")]
    [InlineData(false, "Person")]
    public void El_autor_es_quien_firma_un_equipo_como_Organization_y_una_persona_como_Person(bool esUnEquipo, string tipo)
    {
        using var autor = JsonDocument.Parse(DatosEstructurados.Autor(" Equipo SynergosLabs ", "https://blogs.example/equipo/", esUnEquipo)!);

        Assert.Equal(tipo, autor.RootElement.GetProperty("@type").GetString());
        Assert.Equal("Equipo SynergosLabs", autor.RootElement.GetProperty("name").GetString());
        Assert.Equal("https://blogs.example/equipo/", autor.RootElement.GetProperty("url").GetString());
    }

    [Fact]
    public void Sin_nombre_no_hay_autor()
    {
        Assert.Null(DatosEstructurados.Autor("  ", "https://blogs.example/equipo/", esUnEquipo: true));
    }

    [Fact]
    public void La_fecha_que_escribe_el_editor_esta_en_la_hora_del_sitio_y_sale_con_su_zona()
    {
        Assert.Equal("2026-06-22T00:00:00-05:00", DatosEstructurados.Fecha(new DateTime(2026, 6, 22), Bogota, Bogota));
    }

    [Fact]
    public void Una_fecha_de_otra_zona_se_dice_en_la_del_sitio()
    {
        var utc = TimeZoneInfo.Utc;

        Assert.Equal("2026-11-27T10:54:37-05:00", DatosEstructurados.Fecha(new DateTime(2026, 11, 27, 15, 54, 37), utc, Bogota));
        Assert.Equal("2026-11-27T10:54:37-05:00", DatosEstructurados.Fecha(new DateTime(2026, 11, 27, 15, 54, 37, DateTimeKind.Utc), Bogota, Bogota));
    }

    [Fact]
    public void La_raiz_dice_su_nombre_su_direccion_y_el_logo_que_pinta()
    {
        using var raiz = JsonDocument.Parse(DatosEstructurados.DeLaRaiz("SynergosLabs", "https://example.test/", "https://example.test/img/isotipo.png"));
        var grafo = raiz.RootElement.GetProperty("@graph").EnumerateArray().ToList();

        Assert.Equal(["Organization", "WebSite"], grafo.Select(o => o.GetProperty("@type").GetString()));
        Assert.All(grafo, o => Assert.Equal("SynergosLabs", o.GetProperty("name").GetString()));
        Assert.Equal("https://example.test/img/isotipo.png", grafo[0].GetProperty("logo").GetString());
        Assert.False(grafo[1].TryGetProperty("logo", out _));
    }
}
