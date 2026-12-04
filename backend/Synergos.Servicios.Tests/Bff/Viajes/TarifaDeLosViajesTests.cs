using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Synergos.CMS.Tests.Bff.Viajes;

/// <summary>
/// <c>/v1/trips</c> y el manifiesto hablan del MISMO sujeto de precio (006, D-006-T): un ítem marcado como la puerta
/// —por noche, por día— se cotiza con la tarifa de su unidad por su cantidad, la que publica
/// <c>tools/provisionar.recursos.json</c>. Antes pedía siempre <c>viajes.tarifa:&lt;producto&gt;</c>, que el manifiesto no
/// publica desde T037, y con <c>Synergos:Viajes:Mode=Bff</c> la directa de hotel no apartaba nada. Contra Booking, Pricing y
/// Payments reales.
/// </summary>
public sealed class TarifaDeLosViajesTests
{
    private static readonly DateTimeOffset Entrada = ViajesReservaReal.Salida;

    private static async Task<(HttpStatusCode Estado, JsonElement Cuerpo)> Reservar(ViajesReservaReal real, string llave, object item)
    {
        using var peticion = new HttpRequestMessage(HttpMethod.Post, "v1/trips")
        {
            Content = JsonContent.Create(new { travellerKind = "viajes.huesped", travellerId = "ana", items = new[] { item } }),
        };
        peticion.Headers.Add("Idempotency-Key", llave);
        using var r = await real.Orquestador.SendAsync(peticion);
        var texto = await r.Content.ReadAsStringAsync();
        return (r.StatusCode, string.IsNullOrWhiteSpace(texto) ? default : JsonDocument.Parse(texto).RootElement.Clone());
    }

    private static async Task<JsonElement> Confirmar(ViajesReservaReal real, string id)
    {
        using var r = await real.Orquestador.PostAsync($"v1/trips/{Uri.EscapeDataString(id)}/confirm", null);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static async Task<JsonElement> ElCobro(ViajesReservaReal real, string id)
        => Assert.Single((await real.Leer("payments", $"v1/payments?forKind=viajes.reserva&forId={Uri.EscapeDataString(id)}"))
            .GetProperty("items").EnumerateArray());

    [Fact]
    public async Task Un_alojamiento_por_noche_aparta_y_cobra_sus_noches_con_la_tarifa_del_manifiesto()
    {
        using var real = await new ViajesReservaReal().ConAlojamiento("STD/STD-FLEX", porNoche: 220_000m);

        var (estado, viaje) = await Reservar(real, "estadia-1", new
        {
            productRef = "STD/STD-FLEX", productLabel = "Habitación Estándar", start = Entrada, end = Entrada.AddDays(2), porNoche = true,
        });

        Assert.Equal(HttpStatusCode.Created, estado);
        Assert.Equal(440_000m, viaje.GetProperty("total").GetProperty("amount").GetDecimal());
        var confirmado = await Confirmar(real, viaje.GetProperty("id").GetString()!);
        Assert.Equal("Completed", confirmado.GetProperty("status").GetString());
        var cobro = await ElCobro(real, viaje.GetProperty("id").GetString()!);
        Assert.Equal("Captured", cobro.GetProperty("status").GetString());
        Assert.Equal(440_000m, cobro.GetProperty("amount").GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task Un_auto_por_dia_se_cobra_por_los_dias_de_su_periodo()
    {
        using var real = await new ViajesReservaReal().ConAuto("ECON", porDia: 95_000m);

        var (estado, viaje) = await Reservar(real, "auto-1", new
        {
            productRef = "ECON", start = Entrada, end = Entrada.AddDays(3), porDia = true,
        });

        Assert.Equal(HttpStatusCode.Created, estado);
        Assert.Equal(285_000m, viaje.GetProperty("total").GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task Sin_marca_sigue_pidiendo_la_tarifa_del_producto_y_lo_que_no_tiene_precio_no_se_aparta()
    {
        using var real = await new ViajesReservaReal().ConAlojamiento("STD/STD-FLEX", porNoche: 220_000m);

        var (estado, _) = await Reservar(real, "estadia-2", new
        {
            productRef = "STD/STD-FLEX", start = Entrada, end = Entrada.AddDays(2),
        });

        Assert.NotEqual(HttpStatusCode.Created, estado);
        Assert.Empty((await real.Leer("payments", "v1/payments?forKind=viajes.reserva&forId=estadia-2")).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Una_marca_que_no_cuadra_es_400_con_el_codigo_de_la_puerta_y_no_toca_ninguna_capacidad()
    {
        using var real = await new ViajesReservaReal().ConAlojamiento("STD/STD-FLEX", porNoche: 220_000m);
        var antes = real.Escrituras("booking");

        var (estado, problema) = await Reservar(real, "estadia-3", new
        {
            productRef = "STD/STD-FLEX", start = Entrada, end = Entrada.AddDays(2), porNoche = true, porDia = true,
        });

        Assert.Equal(HttpStatusCode.BadRequest, estado);
        Assert.Equal("viajes.bad_fare_mark", problema.GetProperty("code").GetString());
        Assert.Equal(antes, real.Escrituras("booking"));
    }
}
