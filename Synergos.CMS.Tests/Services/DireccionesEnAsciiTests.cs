using Microsoft.Extensions.Configuration;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Strings;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// Las direcciones de las páginas salen en ASCII aunque el nombre lleve un punto medio (011-booking-reserva, D-011-R1;
/// arreglo 7 del informe de las verticales).
/// </summary>
/// <remarks>
/// <para><b>La causa, medida</b>: Umbraco convierte la dirección a ASCII en modo «try» (su valor por defecto) y, si un
/// carácter no tiene equivalente, se queda con la UTF-8 entera. El «·» de «Masaje terapéutico · 60 min» no lo tiene: la
/// dirección conservaba la tilde, el sitemap la publicaba sin codificar y pedida tal cual daba 404. Con el «·» quitado
/// antes de convertir (<c>Umbraco:CMS:RequestHandler:UserDefinedCharCollection</c>), la conversión no falla.</para>
///
/// <para>Se prueba con el ayudante de cadenas de Umbraco armado con la configuración DEL REPO: quitar la entrada del
/// <c>appsettings.json</c> la pone en rojo.</para>
/// </remarks>
public sealed class DireccionesEnAsciiTests
{
    private static IShortStringHelper AyudanteDelSitio()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln"))) dir = dir.Parent;
        var configuracion = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(dir!.FullName, "Synergos.CMS.Web", "appsettings.json"), optional: false)
            .Build();
        var ajustes = configuracion.GetSection("Umbraco:CMS:RequestHandler").Get<RequestHandlerSettings>() ?? new RequestHandlerSettings();
        return new DefaultShortStringHelper(new DefaultShortStringHelperConfig().WithDefault(ajustes));
    }

    [Theory]
    [InlineData("Masaje terapéutico · 60 min", "masaje-terapeutico-60-min")]
    [InlineData("Asesoría express · 30 min", "asesoria-express-30-min")]
    [InlineData("Consultoría estratégica · 60 min", "consultoria-estrategica-60-min")]
    [InlineData("Plan nutricional · valoración", "plan-nutricional-valoracion")]
    public void Las_cuatro_fichas_de_Booking_con_tilde_salen_en_ASCII(string nombre, string direccion)
        => Assert.Equal(direccion, nombre.ToUrlSegment(AyudanteDelSitio(), "es-CO"));

    [Theory]
    [InlineData("Sala de reuniones · 2 h", "sala-de-reuniones-2-h")]
    [InlineData("Auditorio · jornada", "auditorio-jornada")]
    [InlineData("Consultoría", "consultoria")]
    [InlineData("Reservar", "reservar")]
    public void Las_que_ya_eran_ASCII_no_cambian(string nombre, string direccion)
        => Assert.Equal(direccion, nombre.ToUrlSegment(AyudanteDelSitio(), "es-CO"));
}
