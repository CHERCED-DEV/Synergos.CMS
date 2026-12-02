using System.Text.Json;
using Synergos.Api.Notifications.Domain;
using Synergos.Bff.Core.Flow;
using Synergos.Bff.Pasos;
using Synergos.Bff.Reservas.Contracts;
using Synergos.CMS.Tests.Architecture;
using Synergos.Core;

namespace Synergos.CMS.Tests.Bff.Reservas;

/// <summary>
/// Las plantillas de los avisos de la reserva (011-booking-reserva): las que piden <c>flujos/reservas.*.json</c>, contra las
/// que aprovisiona <c>tools/provisionar.plantillas.json</c>, rellenas con lo que el paso manda de verdad.
/// </summary>
/// <remarks>
/// En los dos sentidos, como las de la cita: un marcador que el paso no manda deja el aviso en <c>missing_placeholder</c>; uno
/// que manda y nadie lee es un dato de más. Y el texto no promete lo que no pasa: el recordatorio sale cuando el plazo para
/// cancelar en línea ya venció (D-011-R2).
/// </remarks>
public sealed class PlantillasDeLaReservaTests
{
    private static PasoDef Paso(string definicion, string id)
        => FlujosDeclarados.Incrustado(typeof(OfertaDeServicioResponse).Assembly, "flujos/" + definicion).Pasos[id];

    private static Template LaAprovisionada(string clave)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Proyectos.Raiz(), "tools", "provisionar.plantillas.json")));
        var p = doc.RootElement.EnumerateArray().SingleOrDefault(e => e.TryGetProperty("key", out var k) && k.GetString() == clave);
        Assert.True(p.ValueKind == JsonValueKind.Object,
            $"Un flujo de la reserva pide «{clave}» y tools/provisionar.plantillas.json no la declara: en un servidor limpio el aviso saldría template_not_found.");
        Assert.True(Enum.TryParse<Channel>(p.GetProperty("channel").GetString(), ignoreCase: true, out var canal));
        return new Template("provisionada", clave, canal, p.GetProperty("subject").GetString()!, p.GetProperty("body").GetString()!);
    }

    [Theory]
    [InlineData("reservas.servicio.json", "avisar", true, true)]
    [InlineData("reservas.servicio.json", "recordar", false, true)]
    [InlineData("reservas.cancelacion.json", "avisar", true, false)]
    public void La_plantilla_usa_justo_los_valores_que_manda_el_paso(string definicion, string id, bool conTotal, bool conEnlace)
    {
        var paso = Paso(definicion, id);
        var plantilla = LaAprovisionada(paso.Plantilla!);
        var valores = new Dictionary<string, string>(
            PasoAvisar.Valores("pta-reserva-1", new Contacto("ana@ejemplo.co", "Ana", "https://sitio/booking/reservar/?reserva=x", "Spa"),
                conTotal ? Money.Of(140_000m, "COP") : null),
            StringComparer.Ordinal);
        foreach (var nombre in paso.Valores ?? []) valores[nombre] = $"<{nombre}>";
        // Al abrir (la cancelación, NN-27) la puerta no tiene con qué armar el enlace (G-15): llega vacío y la plantilla no lo usa.
        if (!conEnlace)
        {
            valores.Remove("enlace");
            Assert.DoesNotContain("{enlace}", plantilla.Subject + plantilla.Body, StringComparison.Ordinal);
        }

        var relleno = NotificationRules.Fill(plantilla, valores);

        Assert.True(relleno.IsOk, $"La plantilla «{plantilla.Key}» no se rellena con lo que manda el paso: {relleno.Rejection?.Message}");
        var sinLeer = valores.Keys
            .Where(k => !plantilla.Subject.Contains("{" + k + "}", StringComparison.Ordinal) && !plantilla.Body.Contains("{" + k + "}", StringComparison.Ordinal))
            .ToList();
        Assert.True(sinLeer.Count == 0, $"El paso manda {string.Join(", ", sinLeer)} y la plantilla «{plantilla.Key}» no lo usa.");
    }

    [Fact]
    public void El_recordatorio_no_invita_a_cancelar_en_linea_porque_a_esa_hora_el_plazo_ya_vencio()
    {
        var plantilla = LaAprovisionada(Paso("reservas.servicio.json", "recordar").Plantilla!);
        Assert.DoesNotContain("cancel", plantilla.Subject + " " + plantilla.Body, StringComparison.OrdinalIgnoreCase);
    }
}
