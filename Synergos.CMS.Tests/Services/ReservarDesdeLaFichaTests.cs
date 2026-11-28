using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Web.Services;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// «Reservar ahora» de cada ficha de Booking lleva a «Reservar» con su servicio ya elegido (016, D-016-C24). Desde 011
/// (D-011-R1) quien lo elige es el bloque de reserva, que reemplazó al formulario <c>reserva-cita</c> en esa página; la
/// configuración que deja a ese formulario leer la dirección se queda, desconectada, para cuando vuelva a montarse.
/// </summary>
public sealed class ReservarDesdeLaFichaTests
{
    private static string Web()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln"))) { dir = dir.Parent; }
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "Synergos.CMS.Web");
    }

    private static readonly IReadOnlyList<string> Contenido = Directory
        .GetFiles(Path.Combine(Web(), "uSync", "v9", "Content"), "*.config")
        .Select(File.ReadAllText)
        .ToList();

    private static string PorKey(Guid key) => Contenido.Single(x => x.Contains($"<Content Key=\"{key}\"", StringComparison.Ordinal));

    private const string BloqueDeReserva = "17750fbc-fb0c-44a3-9f0c-59d9e5928ce1";
    private const string FormularioPorPasos = "805dafc6-0b8b-4ff2-8f02-f43ace8ff8fd";
    private static readonly Guid Reservar = Guid.Parse("3eb511b4-8ffd-47ab-ae4a-955965653270");

    /// <summary>El nombre del nodo, que es el del servicio que ofrece <c>&lt;synergos-reserva&gt;</c>.</summary>
    private static string NombreDe(string config) => Regex.Match(config, "<Content Key=\"[^\"]+\" Alias=\"([^\"]+)\"").Groups[1].Value;

    /// <summary>La regla de <c>servicioDelEnlace</c> en la app: sin tildes ni mayúsculas, el nombre entero o su único comienzo.</summary>
    private static string Normalizado(string texto)
        => new string(texto.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray()).ToLowerInvariant().Trim();

    /// <summary>
    /// 011 (D-011-R1): en «Reservar» el bloque de reserva reemplaza al formulario, y <c>?servicio=</c> elige entre los
    /// servicios reservables del sitio por su nombre. Cada «Reservar ahora» nombra el comienzo de su ficha y de ninguna otra.
    /// </summary>
    [Fact]
    public void Cada_ficha_reserva_su_servicio_en_el_bloque_de_reservar()
    {
        var nombres = DevContenidoDeVerticales.ServiciosDeBooking.ToDictionary(s => s.Ficha, s => Normalizado(NombreDe(PorKey(s.Ficha))));

        foreach (var (ficha, servicio) in DevContenidoDeVerticales.ServiciosDeBooking)
        {
            Assert.Contains($"\"url\": \"{DevContenidoDeVerticales.ReservarElServicio(servicio)}\"", PorKey(ficha), StringComparison.Ordinal);
            var eligen = nombres.Where(n => n.Value.StartsWith(Normalizado(servicio), StringComparison.Ordinal)).Select(n => n.Key).ToList();
            Assert.Equal([ficha], eligen);
        }

        var reservar = PorKey(Reservar);
        Assert.Contains($"\"contentTypeKey\": \"{BloqueDeReserva}\"", reservar, StringComparison.Ordinal);
        Assert.DoesNotContain(FormularioPorPasos, reservar, StringComparison.Ordinal);
    }

    [Fact]
    public void Solo_el_formulario_de_reserva_toma_el_servicio_de_la_direccion()
    {
        var formularios = new ConfigurationBuilder().AddJsonFile(Path.Combine(Web(), "appsettings.json")).Build()
            .GetSection("Synergos:Forms").Get<FormsSettings>()!;

        Assert.Equal(["reserva-cita"], formularios.CamposDesdeLaDireccion.Keys);
        Assert.Equal(["servicio"], formularios.CamposDesdeLaDireccionDe("reserva-cita")!);
    }
}
