using System.Net;
using System.Text.Json;
using Synergos.Bff.Core;

namespace Synergos.CMS.Tests.Bff.Reservas;

/// <summary>
/// Cancelar una reserva YA confirmada (011-booking-reserva, D-011-R2, política B): el flujo posterior
/// <c>reservas.cancelacion</c> contra la agenda, los pagos y los avisos reales del arnés. Se cancela en línea hasta el plazo
/// de la ficha (la agenda lo hace cumplir con su reloj) y se devuelve todo; después, la agenda dice que no y no se mueve plata.
/// </summary>
/// <remarks>Primero la agenda, después la plata, como Salud: un «no» de la agenda no devuelve nada, y una devolución hecha no
/// se deshace. Los dos relojes —el del orquestador y el de la agenda— son el mismo reloj del test.</remarks>
public sealed class CancelarLaReservaTests
{
    private const int Plazo = 24;

    private sealed class Reloj : TimeProvider
    {
        public DateTimeOffset Ahora { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Ahora;
    }

    /// <summary>Reserva y confirma con el reloj de hoy; devuelve la saga, la reserva de la agenda y el cobro (nulo si gratis).</summary>
    private static async Task<(string Id, string Reserva, string? Cobro)> Confirmada(ReservaDeServicioReal r, string llave = "reserva-1", string cliente = "u-1")
    {
        var (_, abierta) = await r.Abrir(llave, cliente);
        var id = abierta.GetProperty("id").GetString()!;
        var (cerro, cerrada) = await r.Cerrar(id, cliente);
        Assert.True(cerro == HttpStatusCode.OK, cerrada.ToString());
        return (id, r.Dato(id, "reservaId"), r.Tiene(id, "cobroId") ? r.Dato(id, "cobroId") : null);
    }

    private static async Task<string> Estado(ReservaDeServicioReal r, string reserva)
        => (await r.Leer("booking", $"v1/reservations/{reserva}")).GetProperty("status").GetString()!;

    private static async Task<(decimal Devuelto, int Devoluciones, decimal Cobrado)> Cobro(ReservaDeServicioReal r, string cobro)
    {
        var p = await r.Leer("payments", $"v1/payments/{cobro}");
        return (p.GetProperty("refunded").GetProperty("amount").GetDecimal(), p.GetProperty("refunds").GetArrayLength(),
            p.GetProperty("amount").GetProperty("amount").GetDecimal());
    }

    private static async Task<List<JsonElement>> Entregas(ReservaDeServicioReal r, string plantilla, string cliente = "u-1")
        => (await r.Leer("notifications", $"v1/deliveries?toKind=reservas.cliente&toId={cliente}")).GetProperty("items").EnumerateArray()
            .Where(e => e.GetProperty("templateKey").GetString() == plantilla).ToList();

    [Fact]
    public async Task Dentro_del_plazo_cancela_en_la_agenda_devuelve_todo_retira_el_recordatorio_y_lo_avisa()
    {
        var reloj = new Reloj();
        using var r = await new ReservaDeServicioReal(reloj: reloj).ConOferta(ReservaDeServicioReal.Oferta(plazoHoras: Plazo));
        var (id, reserva, cobro) = await Confirmada(r);
        var recordatorio = Assert.Single(await Entregas(r, "reservas.servicio.recordatorio"));
        reloj.Ahora = ReservaDeServicioReal.Inicio.AddHours(-Plazo).AddMinutes(-1);

        var (estado, cancelacion) = await r.CancelarConfirmada(id);

        Assert.True(estado == HttpStatusCode.Created, cancelacion.ToString());
        Assert.Equal("Completed", cancelacion.GetProperty("estado").GetString());
        Assert.Equal(id, cancelacion.GetProperty("datos").GetProperty("reserva").GetString());
        Assert.Equal(140_000m, cancelacion.GetProperty("datos").GetProperty("total").GetProperty("amount").GetDecimal());
        Assert.Equal("Cancelled", await Estado(r, reserva));
        Assert.Equal((140_000m, 1, 140_000m), await Cobro(r, cobro!));
        var retirado = (await Entregas(r, "reservas.servicio.recordatorio")).Single(e => e.GetProperty("id").GetString() == recordatorio.GetProperty("id").GetString());
        Assert.NotEqual("Queued", retirado.GetProperty("status").GetString());
        var aviso = Assert.Single(await Entregas(r, "reservas.cancelacion.confirmada"));
        Assert.Equal($"Cancelamos tu reserva (cancelación {cancelacion.GetProperty("numero").GetString()})", aviso.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task Pasado_el_plazo_la_agenda_dice_que_no_y_no_se_mueve_plata_ni_se_retira_el_recordatorio()
    {
        var reloj = new Reloj();
        using var r = await new ReservaDeServicioReal(reloj: reloj).ConOferta(ReservaDeServicioReal.Oferta(plazoHoras: Plazo));
        var (id, reserva, cobro) = await Confirmada(r);
        reloj.Ahora = ReservaDeServicioReal.Inicio.AddHours(-Plazo).AddMinutes(1);

        var (estado, cuerpo) = await r.CancelarConfirmada(id);

        Assert.Equal(HttpStatusCode.Conflict, estado);
        Assert.Equal("booking.cancellation_too_late", cuerpo.GetProperty("code").GetString());
        Assert.Equal("Confirmed", await Estado(r, reserva));
        Assert.Equal((0m, 0, 140_000m), await Cobro(r, cobro!));
        Assert.Equal("Queued", Assert.Single(await Entregas(r, "reservas.servicio.recordatorio")).GetProperty("status").GetString());
        Assert.Empty(await Entregas(r, "reservas.cancelacion.confirmada"));
    }

    /// <summary>
    /// La carrera (mueve plata): dos cancelaciones a la vez de la misma reserva, con la misma llave y con dos llaves. Se afirma
    /// el invariante y no el orden de las respuestas: la reserva cancelada una vez, a lo sumo una devolución, lo devuelto igual
    /// a lo cobrado y nunca más, y un solo correo de la cancelación.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Dos_cancelaciones_a_la_vez_cancelan_una_vez_y_devuelven_a_lo_sumo_una_vez(bool mismaLlave)
    {
        var reloj = new Reloj();
        using var r = await new ReservaDeServicioReal(reloj: reloj).ConOferta(ReservaDeServicioReal.Oferta(plazoHoras: Plazo));
        var (id, reserva, cobro) = await Confirmada(r);
        reloj.Ahora = ReservaDeServicioReal.Inicio.AddDays(-3);

        var respuestas = await Task.WhenAll(
            r.CancelarConfirmada(id, llave: "cancelacion-a"), r.CancelarConfirmada(id, llave: mismaLlave ? "cancelacion-a" : "cancelacion-b"));

        Assert.Contains(respuestas, x => x.Estado == HttpStatusCode.Created);
        Assert.Equal("Cancelled", await Estado(r, reserva));
        var (devuelto, devoluciones, cobrado) = await Cobro(r, cobro!);
        Assert.Equal(1, devoluciones);
        Assert.Equal(cobrado, devuelto);
        var (_, lista) = await r.ListarCancelaciones();
        Assert.Single(lista.GetProperty("items").EnumerateArray(), c => c.GetProperty("estado").GetString() == "Completed");
        Assert.Single(await Entregas(r, "reservas.cancelacion.confirmada"));
    }

    [Fact]
    public async Task Una_reserva_gratis_se_cancela_sin_devolver_nada()
    {
        var reloj = new Reloj();
        using var r = await new ReservaDeServicioReal(reloj: reloj).ConOferta(ReservaDeServicioReal.Oferta(precio: 0m, plazoHoras: Plazo));
        var (id, reserva, cobro) = await Confirmada(r);
        Assert.Null(cobro);
        reloj.Ahora = ReservaDeServicioReal.Inicio.AddDays(-3);

        var (estado, cancelacion) = await r.CancelarConfirmada(id);

        Assert.True(estado == HttpStatusCode.Created, cancelacion.ToString());
        Assert.Equal("Completed", cancelacion.GetProperty("estado").GetString());
        Assert.Equal(0m, cancelacion.GetProperty("datos").GetProperty("total").GetProperty("amount").GetDecimal());
        Assert.Equal("Cancelled", await Estado(r, reserva));
    }

    [Fact]
    public async Task La_reserva_de_otro_cliente_no_existe_para_quien_cancela()
    {
        var reloj = new Reloj();
        using var r = await new ReservaDeServicioReal(reloj: reloj).ConOferta(ReservaDeServicioReal.Oferta(plazoHoras: Plazo));
        var (id, reserva, cobro) = await Confirmada(r);
        reloj.Ahora = ReservaDeServicioReal.Inicio.AddDays(-3);

        var (estado, cuerpo) = await r.CancelarConfirmada(id, cliente: "u-2");

        Assert.NotEqual(HttpStatusCode.Created, estado);
        Assert.Equal("flow.original_no_encontrada", cuerpo.GetProperty("code").GetString());
        Assert.Equal("Confirmed", await Estado(r, reserva));
        Assert.Equal((0m, 0, 140_000m), await Cobro(r, cobro!));
    }

    [Fact]
    public async Task Con_el_correo_de_la_cancelacion_caido_la_cancelacion_queda_hecha_y_devuelta()
    {
        var reloj = new Reloj();
        var caido = false;
        using var r = await new ReservaDeServicioReal(
                reloj: reloj, falla: p => caido && ReservaDeServicioReal.Es(p, "POST", "^/v1/deliveries$") ? "notifications.unavailable" : null)
            .ConOferta(ReservaDeServicioReal.Oferta(plazoHoras: Plazo));
        var (id, reserva, cobro) = await Confirmada(r);
        reloj.Ahora = ReservaDeServicioReal.Inicio.AddDays(-3);
        caido = true;

        var (estado, cancelacion) = await r.CancelarConfirmada(id);

        Assert.True(estado == HttpStatusCode.Created, cancelacion.ToString());
        Assert.Equal("Cancelled", await Estado(r, reserva));
        Assert.Equal((140_000m, 1, 140_000m), await Cobro(r, cobro!));
    }
}

/// <summary>El recordatorio de la reserva (D-011-R2): los pasos comunes <c>notifications.momento-antes</c> y <c>notifications.recordar</c>.</summary>
public sealed class RecordatorioDeLaReservaTests
{
    private sealed class Reloj : TimeProvider
    {
        public DateTimeOffset Ahora { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Ahora;
    }

    private static async Task<List<JsonElement>> Recordatorios(ReservaDeServicioReal r)
        => (await r.Leer("notifications", "v1/deliveries?toKind=reservas.cliente&toId=u-1")).GetProperty("items").EnumerateArray()
            .Where(e => e.GetProperty("templateKey").GetString() == "reservas.servicio.recordatorio").ToList();

    [Fact]
    public async Task Confirmar_programa_el_recordatorio_el_dia_antes_con_el_dia_y_la_hora()
    {
        using var r = await new ReservaDeServicioReal().ConOferta();
        var (_, abierta) = await r.Abrir();
        var id = abierta.GetProperty("id").GetString()!;

        var (estado, cerrada) = await r.Cerrar(id);

        Assert.True(estado == HttpStatusCode.OK, cerrada.ToString());
        var recordatorio = Assert.Single(await Recordatorios(r));
        Assert.Equal("Queued", recordatorio.GetProperty("status").GetString());
        Assert.Equal(ReservaDeServicioReal.Inicio.AddHours(-24), recordatorio.GetProperty("notBeforeUtc").GetDateTimeOffset());
        Assert.Equal($"Recordatorio: tu reserva {cerrada.GetProperty("numero").GetString()} es mañana", recordatorio.GetProperty("subject").GetString());
        Assert.Equal(recordatorio.GetProperty("id").GetString(), r.Dato(id, "recordatorioId"));
    }

    [Fact]
    public async Task Con_menos_de_un_dia_no_se_programa_recordatorio()
    {
        var reloj = new Reloj { Ahora = ReservaDeServicioReal.Inicio.AddHours(-23) };
        using var r = await new ReservaDeServicioReal(reloj: reloj).ConOferta();
        var (_, abierta) = await r.Abrir();
        var id = abierta.GetProperty("id").GetString()!;

        var (estado, cerrada) = await r.Cerrar(id);

        Assert.True(estado == HttpStatusCode.OK, cerrada.ToString());
        Assert.Empty(await Recordatorios(r));
        Assert.False(r.Tiene(id, "recordatorioId"));
    }

    [Fact]
    public async Task Si_el_recordatorio_no_se_programa_la_reserva_sigue_confirmada_y_cobrada()
    {
        using var r = await new ReservaDeServicioReal(falla: p =>
                ReservaDeServicioReal.Es(p, "POST", "^/v1/deliveries$") && p.Content!.ReadAsStringAsync().Result.Contains("recordatorio", StringComparison.Ordinal)
                    ? "notifications.unavailable" : null)
            .ConOferta();
        var (_, abierta) = await r.Abrir();
        var id = abierta.GetProperty("id").GetString()!;

        var (estado, cerrada) = await r.Cerrar(id);

        Assert.True(estado == HttpStatusCode.OK, cerrada.ToString());
        Assert.Equal(SagaStatus.Completed, r.Sagas.Find(id)!.Status);
        Assert.False(r.Tiene(id, "recordatorioId"));
        var cobro = await r.Leer("payments", $"v1/payments/{r.Dato(id, "cobroId")}");
        Assert.Equal(0m, cobro.GetProperty("refunded").GetProperty("amount").GetDecimal());
    }

    /// <summary>El común declara lo mismo que <c>notifications.programar</c>, al que envuelve: si éste cambia, aquél también.</summary>
    [Fact]
    public void Recordar_declara_lo_mismo_que_programar()
    {
        var programar = new Synergos.Bff.Pasos.PasoProgramarAviso(null!, TimeZoneInfo.Utc);
        var recordar = new Synergos.Bff.Pasos.PasoRecordar(programar, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        Assert.Equal(programar.TiposDeEscritura, recordar.TiposDeEscritura);
        Assert.Equal(
            (programar.Lecturas, programar.LecturasOpcionales, programar.Escrituras, programar.EscriturasOpcionales, programar.Llave, programar.UsaPlantilla),
            (recordar.Lecturas, recordar.LecturasOpcionales, recordar.Escrituras, recordar.EscriturasOpcionales, recordar.Llave, recordar.UsaPlantilla));
        Assert.Equal(programar.ValoresFijos, recordar.ValoresFijos);
    }

    [Theory]
    [InlineData(48, true)]
    [InlineData(25, true)]
    [InlineData(23, false)]
    public void El_momento_es_un_dia_antes_y_nulo_si_ya_paso(int horasAntes, bool sale)
    {
        var inicio = new DateTimeOffset(2027, 3, 10, 15, 0, 0, TimeSpan.Zero);
        var momento = Synergos.Bff.Pasos.PasoMomentoAntes.Momento(inicio, inicio.AddHours(-horasAntes), 24);
        Assert.Equal(sale ? inicio.AddHours(-24) : null, momento);
    }
}
