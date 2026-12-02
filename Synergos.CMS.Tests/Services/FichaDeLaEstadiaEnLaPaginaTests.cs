using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Services.Lecturas;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// El bloque «Ficha de la estadía» (006-viajes-hoteles, D-006-H1): el sitio de Hoteles pinta la estadía que eligió el
/// editor, LEÍDA del catálogo de Viajes, y sin una estadía de verdad no pinta nada.
/// </summary>
public sealed class FichaDeLaEstadiaEnLaPaginaTests
{
    private sealed class Caido : IStayContentProvider
    {
        public Task<StayDetail?> GetStayAsync(string stayRef, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("caída");
    }

    [Fact]
    public async Task Pinta_la_estadia_elegida_con_su_lugar_sus_fotos_al_ancho_y_sus_datos()
    {
        var ficha = await FichaDeLaEstadiaEnLaPagina.LeerAsync(new StubStayContentProvider(), " CTG-BOCAGRANDE ");

        Assert.NotNull(ficha);
        Assert.Equal("Torre Bocagrande Beach Resort", ficha.Nombre);
        Assert.Equal("Cartagena, Bolívar", ficha.Lugar);
        Assert.Equal(
            ["/media/booking/ctg-bocagrande.jpg?width=960&format=webp&quality=80",
             "/media/booking/ctg-bocagrande-2.jpg?width=960&format=webp&quality=80",
             "/media/booking/ctg-bocagrande-3.jpg?width=960&format=webp&quality=80"],
            ficha.Fotos);
        Assert.Contains("Playa privada", ficha.Servicios);
        Assert.Contains(ficha.Datos, d => d is { Label: "Check-in", Value: "3:00 p. m." });
    }

    [Fact]
    public async Task Sin_estadia_con_un_codigo_de_habitacion_o_con_la_lectura_caida_no_pinta_nada()
    {
        var estadias = new StubStayContentProvider();

        Assert.Null(await FichaDeLaEstadiaEnLaPagina.LeerAsync(estadias, null));
        Assert.Null(await FichaDeLaEstadiaEnLaPagina.LeerAsync(estadias, "  "));
        Assert.Null(await FichaDeLaEstadiaEnLaPagina.LeerAsync(estadias, "no-existe"));
        Assert.Null(await FichaDeLaEstadiaEnLaPagina.LeerAsync(estadias, "STD"));
        Assert.Null(await FichaDeLaEstadiaEnLaPagina.LeerAsync(null, "ctg-bocagrande"));
        Assert.Null(await FichaDeLaEstadiaEnLaPagina.LeerAsync(new Caido(), "ctg-bocagrande"));
    }

    [Fact]
    public void El_lugar_no_repite_la_ciudad_cuando_es_tambien_el_departamento_y_los_datos_vacios_no_salen()
    {
        var ficha = FichaDeLaEstadiaEnLaPagina.Ficha(new StayDetail(
            "x", " Finca X ", "Salento", "salento", " ", " ", [" ", "/media/x.png"], ["Wifi", " "],
            [new StaySpec("Habitaciones", "8"), new StaySpec("Check-in", " ")],
            new StayGeo(0, 0), new StayReviewSummary(0, 0, string.Empty, []), []));

        Assert.Equal("Finca X", ficha.Nombre);
        Assert.Equal("Salento", ficha.Lugar);
        Assert.Null(ficha.Direccion);
        Assert.Null(ficha.Descripcion);
        Assert.Equal(["/media/x.png?width=960&format=webp&quality=80"], ficha.Fotos);
        Assert.Equal(["Wifi"], ficha.Servicios);
        Assert.Equal([new StaySpec("Habitaciones", "8")], ficha.Datos);
    }
}
