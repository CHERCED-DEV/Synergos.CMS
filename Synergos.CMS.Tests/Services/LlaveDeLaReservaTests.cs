using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Application.Services.Impl;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// La llave del enlace de «Mi reserva» (D-006-H2, P-H2-1 = A) y la ruta que la lleva: la llave abre SU reserva y nada
/// más, y la ruta lleva un solo parámetro con su marcador, como el aviso de la puerta (G-15).
/// </summary>
public sealed class LlaveDeLaReservaTests
{
    private static readonly HmacLlaveDeLaReserva Llaves = new("una-llave-de-prueba"u8.ToArray());

    [Fact]
    public void La_llave_abre_su_reserva_y_ninguna_otra_cosa_la_abre()
    {
        var llave = Llaves.Firmar("resv_aaaa");

        Assert.Equal("resv_aaaa", Llaves.Abrir(llave));
        Assert.Equal("resv_aaaa", Llaves.Abrir($"  {llave} "));
        Assert.NotEqual(llave, Llaves.Firmar("resv_bbbb"));

        Assert.Null(Llaves.Abrir(null));
        Assert.Null(Llaves.Abrir(""));
        Assert.Null(Llaves.Abrir("resv_aaaa"));                                   // el id suelto
        Assert.Null(Llaves.Abrir(llave.Replace("resv_aaaa", "resv_bbbb")));       // otro id con la firma de éste
        Assert.Null(Llaves.Abrir(llave[..^1] + (llave[^1] == '0' ? '1' : '0'))); // la firma tocada
        Assert.Null(Llaves.Abrir(llave + "zz"));                                  // hex que no es hex
        Assert.Null(new HmacLlaveDeLaReserva("otra-llave"u8.ToArray()).Abrir(llave)); // la de otro host
    }

    [Theory]
    [InlineData("")]
    [InlineData("con.punto")]
    public void No_se_firma_un_id_vacio_ni_uno_con_punto(string id)
        => Assert.Throws<ArgumentException>(() => Llaves.Firmar(id));

    [Fact]
    public void La_ruta_por_defecto_lleva_la_llave_en_reserva_escapada()
    {
        var ajustes = new ReservaSettings();

        Assert.Null(ReservaSettings.ProblemaDeLaRuta(ajustes.Ruta));
        Assert.Equal("reserva", ReservaSettings.ParametroDe(ajustes.Ruta));
        Assert.Equal("/hoteles/mi-reserva/?reserva=RSV-x%2By.ab", ajustes.EnlaceCon("RSV-x+y.ab"));
    }

    [Theory]
    [InlineData("https://otro.sitio/mi-reserva/?reserva={llave}")]
    [InlineData("//otro.sitio/?reserva={llave}")]
    [InlineData("/hoteles/mi-reserva/")]
    [InlineData("/hoteles/mi-reserva/?reserva={id}")]
    [InlineData("/hoteles/mi-reserva/?reserva={llave}&otra={id}")]
    public void Una_ruta_de_otro_sitio_o_sin_un_solo_marcador_no_vale(string ruta)
        => Assert.NotNull(ReservaSettings.ProblemaDeLaRuta(ruta));
}
