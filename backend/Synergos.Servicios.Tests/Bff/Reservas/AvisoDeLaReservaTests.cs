using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Synergos.Bff.Core;

namespace Synergos.CMS.Tests.Bff.Reservas;

/// <summary>
/// El aviso de la reserva es un paso del flujo (011-booking-reserva, T023; ADR 0140): UN correo al confirmar, con
/// el número que vio quien reservó, y un aviso caído no deshace lo que ya se cobró y se confirmó.
/// </summary>
/// <remarks>
/// Contra <c>Api.Notifications</c> real del arnés, con la plantilla del fichero que la provisiona de verdad
/// (<c>tools/provisionar.plantillas.json</c>): lo que se mira es la entrega que quedó registrada.
/// </remarks>
public sealed class AvisoDeLaReservaTests
{
    /// <summary>Las entregas del aviso de la confirmación (el recordatorio, D-011-R2, es otra entrega y otra plantilla).</summary>
    private static async Task<List<JsonElement>> Entregas(ReservaDeServicioReal r)
        => (await r.Leer("notifications", "v1/deliveries?toKind=reservas.cliente&toId=u-1")).GetProperty("items").EnumerateArray()
            .Where(e => e.GetProperty("templateKey").GetString() == "reservas.servicio.confirmada").ToList();

    /// <summary>
    /// D-011-R2 (NN-6): el correo de la confirmación dice el día y la franja de la reserva, en la hora del sitio (Bogotá, UTC−5,
    /// la zona del orquestador). Se abre el <c>.eml</c> de la recogida, no el registro.
    /// </summary>
    [Fact]
    public async Task El_correo_de_la_confirmacion_dice_el_dia_y_la_franja_en_la_hora_del_sitio()
    {
        using var r = await new ReservaDeServicioReal(conRecogida: true).ConOferta();
        var (_, abierta) = await r.Abrir();

        var (estado, cerrada) = await r.Cerrar(abierta.GetProperty("id").GetString()!);

        Assert.True(estado == HttpStatusCode.OK, cerrada.ToString());
        var confirmacion = Directory.GetFiles(r.Buzon, "*.eml").Select(File.ReadAllText).Select(Correo)
            .Single(c => c.Asunto.Contains("está confirmada", StringComparison.Ordinal));
        var enElSitio = ReservaDeServicioReal.Inicio.ToOffset(TimeSpan.FromHours(-5));
        var franja = $"{enElSitio.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)} a "
            + enElSitio.AddMinutes(60).ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Contains($"quedó confirmada para el <b>{franja}</b>", confirmacion.Cuerpo, StringComparison.Ordinal);
        Assert.Contains("140.000", confirmacion.Cuerpo, StringComparison.Ordinal);
    }

    /// <summary>El asunto y el cuerpo de un .eml de la recogida: asunto en palabras codificadas UTF-8, cuerpo en Base64.</summary>
    private static (string Asunto, string Cuerpo) Correo(string eml)
    {
        var corte = eml.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var asunto = Regex.Match(eml[..corte], @"(?im)^Subject:\s*(.+(?:\r\n[ \t].+)*)").Groups[1].Value;
        asunto = Regex.Replace(asunto, @"=\?utf-8\?B\?([^?]+)\?=\s*",
            m => Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value)), RegexOptions.IgnoreCase);
        var cuerpo = Encoding.UTF8.GetString(Convert.FromBase64String(string.Concat(eml[(corte + 4)..].Where(ch => !char.IsWhiteSpace(ch)))));
        return (asunto, cuerpo);
    }

    [Fact]
    public async Task Al_confirmar_sale_un_correo_con_el_numero_que_vio_quien_reservo()
    {
        using var r = await new ReservaDeServicioReal().ConOferta();
        var (_, abierta) = await r.Abrir();

        var (estado, cerrada) = await r.Cerrar(abierta.GetProperty("id").GetString()!);

        Assert.True(estado == HttpStatusCode.OK, cerrada.ToString());
        var entrega = Assert.Single(await Entregas(r));
        Assert.Equal("reservas.servicio.confirmada", entrega.GetProperty("templateKey").GetString());
        Assert.Equal($"Tu reserva {cerrada.GetProperty("numero").GetString()} está confirmada", entrega.GetProperty("subject").GetString());
        Assert.Equal("ana@ejemplo.co", entrega.GetProperty("address").GetString());
    }

    [Fact]
    public async Task Con_el_aviso_caido_la_reserva_queda_completada_y_no_se_devuelve_nada()
    {
        using var r = await new ReservaDeServicioReal(falla: p => ReservaDeServicioReal.Es(p, "POST", "^/v1/deliveries$") ? "notifications.unavailable" : null)
            .ConOferta();
        var (_, abierta) = await r.Abrir();
        var id = abierta.GetProperty("id").GetString()!;

        var (estado, cerrada) = await r.Cerrar(id);

        Assert.True(estado == HttpStatusCode.OK, cerrada.ToString());
        Assert.Equal(SagaStatus.Completed, r.Sagas.Find(id)!.Status);
        var cobro = await r.Leer("payments", $"v1/payments/{r.Dato(id, "cobroId")}");
        Assert.Equal("Captured", cobro.GetProperty("status").GetString());
        Assert.Equal(0m, cobro.GetProperty("refunded").GetProperty("amount").GetDecimal());
        Assert.Empty(await Entregas(r));
    }

    [Fact]
    public async Task Confirmar_dos_veces_no_manda_un_segundo_correo()
    {
        using var r = await new ReservaDeServicioReal().ConOferta();
        var (_, abierta) = await r.Abrir();
        var id = abierta.GetProperty("id").GetString()!;

        await r.Cerrar(id);
        var (estado, _) = await r.Cerrar(id);

        Assert.Equal(HttpStatusCode.OK, estado);
        Assert.Single(await Entregas(r));
    }
}
