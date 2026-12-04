using System.Net;
using System.Text.Json;

namespace Synergos.CMS.Tests.Bff.Reservas;

/// <summary>
/// La agenda del día del personal (011-booking-reserva, D-011-R3): <c>reservas.agenda</c>, un flujo del personal sólo con la
/// lectura <c>detalle</c> (NB-13), contra la agenda real del arnés. Lo que se afirma es lo que ve el personal: las reservas de
/// la ventana, en orden, con su estado y a quién —su clase y su id—, y nada del contacto de la persona.
/// </summary>
public sealed class AgendaDelDiaTests
{
    private static readonly DateTimeOffset Dia = new(ReservaDeServicioReal.Inicio.UtcDateTime.Date, TimeSpan.Zero);

    private static async Task<string> Confirmada(ReservaDeServicioReal r, string cliente, DateTimeOffset inicio)
    {
        var (_, abierta) = await r.Abrir($"reserva-{cliente}-{inicio:yyyyMMddHH}", cliente, ReservaDeServicioReal.Cuerpo(inicio: inicio));
        var id = abierta.GetProperty("id").GetString()!;
        var (cerro, cerrada) = await r.Cerrar(id, cliente);
        Assert.True(cerro == HttpStatusCode.OK, cerrada.ToString());
        return id;
    }

    private static List<JsonElement> Reservas(JsonElement agenda)
        => agenda.GetProperty("datos").GetProperty("reservas").EnumerateArray().ToList();

    [Fact]
    public async Task Da_las_reservas_del_dia_en_orden_con_su_estado_y_a_quien_y_deja_fuera_las_de_otro_dia()
    {
        using var r = await new ReservaDeServicioReal().ConOferta();
        await Confirmada(r, "u-2", ReservaDeServicioReal.Inicio.AddHours(2));
        await Confirmada(r, "u-1", ReservaDeServicioReal.Inicio);
        await Confirmada(r, "u-3", ReservaDeServicioReal.Inicio.AddDays(1));

        var (estado, agenda) = await r.Agenda(Dia, Dia.AddDays(1));

        Assert.True(estado == HttpStatusCode.OK, agenda.ToString());
        var reservas = Reservas(agenda);
        Assert.Equal(["u-1", "u-2"], reservas.Select(x => x.GetProperty("clienteId").GetString()));
        Assert.All(reservas, x => Assert.Equal("reservas.cliente", x.GetProperty("clienteKind").GetString()));
        Assert.All(reservas, x => Assert.Equal("Confirmed", x.GetProperty("estado").GetString()));
        Assert.Equal(ReservaDeServicioReal.Inicio, reservas[0].GetProperty("inicio").GetDateTimeOffset());
    }

    [Fact]
    public async Task La_cancelada_sigue_en_la_agenda_con_su_estado()
    {
        using var r = await new ReservaDeServicioReal().ConOferta();
        var id = await Confirmada(r, "u-1", ReservaDeServicioReal.Inicio);
        var (cancelo, cancelacion) = await r.CancelarConfirmada(id);
        Assert.True(cancelo == HttpStatusCode.Created, cancelacion.ToString());

        var (_, agenda) = await r.Agenda(Dia, Dia.AddDays(1));

        Assert.Equal("Cancelled", Assert.Single(Reservas(agenda)).GetProperty("estado").GetString());
    }

    [Fact]
    public async Task Nada_del_contacto_de_quien_reserva_viaja_en_la_agenda()
    {
        using var r = await new ReservaDeServicioReal().ConOferta();
        await Confirmada(r, "u-1", ReservaDeServicioReal.Inicio);

        var (_, agenda) = await r.Agenda(Dia, Dia.AddDays(1));

        var texto = agenda.GetRawText();
        Assert.DoesNotContain("ana@ejemplo.co", texto, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"Ana\"", texto, StringComparison.Ordinal);
        Assert.Equal(["clienteId", "clienteKind", "estado", "fin", "id", "inicio"],
            Assert.Single(Reservas(agenda)).EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Un_servicio_sin_agenda_lo_dice_y_no_inventa_reservas()
    {
        using var r = await new ReservaDeServicioReal().ConOferta();

        var (estado, cuerpo) = await r.Agenda(Dia, Dia.AddDays(1), servicio: "no-existe");

        Assert.NotEqual(HttpStatusCode.OK, estado);
        Assert.False(cuerpo.ValueKind == JsonValueKind.Object && cuerpo.TryGetProperty("datos", out _));
    }
}
