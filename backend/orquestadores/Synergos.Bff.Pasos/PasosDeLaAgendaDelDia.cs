using System.Text.Json;
using System.Text.Json.Nodes;
using Synergos.Bff.Core.Flow;
using Synergos.Core;

namespace Synergos.Bff.Pasos;

// ── La agenda del día del personal (011-booking-reserva, D-011-R3) ─────────────
// Promovido de Salud (003, I3: el bucle de `Bff.Salud /v1/agenda`) al segundo consumidor, Booking, sumando: Salud sigue con
// el suyo. Un flujo del personal lo nombra en una lectura y no escribe C#.

/// <summary>Una reserva de la agenda, como la lee el personal: la franja, el estado y a quién (su clase y su id, sin más).</summary>
public sealed record ReservaDeLaAgenda(
    string Id, DateTimeOffset Inicio, DateTimeOffset Fin, string Estado, string ClienteKind, string ClienteId);

/// <summary>Una página de las reservas de un recurso, en el orden de la agenda.</summary>
public sealed record PaginaDeLaAgenda(IReadOnlyList<ReservaDeLaAgenda> Items, bool HayMas);

/// <summary>Las reservas de un recurso en <c>Api.Booking</c>, por páginas. Un puerto aparte de <see cref="IBookingPort"/>:
/// sumarle un método obligaría a todo el que lo implementa.</summary>
public interface IReservasDeLaAgenda
{
    Task<Result<PaginaDeLaAgenda>> ReservasDelRecursoAsync(string recurso, int offset, int limite, CancellationToken ct);
}

/// <summary>
/// <c>booking.reservas</c>: lee un recurso y una ventana (<c>desde</c>, <c>hasta</c>) y escribe sus reservas que se cruzan con
/// ella, confirmadas y canceladas, en orden de inicio. Recorre las páginas de <c>Api.Booking</c> hasta un tope.
/// </summary>
/// <remarks>Sin llave: sólo lee. Las canceladas van con su estado: la agenda las muestra y las cuenta, no las esconde.</remarks>
public sealed class PasoAgendaReservas(IReservasDeLaAgenda agenda) : IPaso
{
    /// <summary>Las reservas por página que se piden.</summary>
    public const int PorPagina = 100;

    /// <summary>Cuántas páginas se leen como mucho: un recurso con más reservas que esto no tiene una agenda del día legible.</summary>
    public const int PaginasMaximas = 20;

    public string Tipo => "booking.reservas";
    public int Lecturas => 3;
    public int Escrituras => 1;
    public LlaveRequerida Llave => LlaveRequerida.Ninguna;
    public IReadOnlyList<Type> TiposDeEscritura => [typeof(IReadOnlyList<ReservaDeLaAgenda>)];

    public async Task<SalidaDePaso> EjecutarAsync(EntradaDePaso entrada, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entrada);
        var recurso = entrada.Lee<string>(0);
        var desde = entrada.Lee<DateTimeOffset>(1);
        var hasta = entrada.Lee<DateTimeOffset>(2);

        var delDia = new List<ReservaDeLaAgenda>();
        for (var pagina = 0; pagina < PaginasMaximas; pagina++)
        {
            var leida = await agenda.ReservasDelRecursoAsync(recurso, pagina * PorPagina, PorPagina, ct);
            if (!leida.IsOk) return SalidaDePaso.Rechaza(leida.Rejection!);
            delDia.AddRange(leida.Value.Items.Where(r => r.Inicio < hasta && r.Fin > desde));
            if (!leida.Value.HayMas) break;
        }
        return SalidaDePaso.Sigue(delDia.OrderBy(r => r.Inicio).ThenBy(r => r.Id, StringComparer.Ordinal).ToList());
    }
}

/// <summary>
/// <c>reservasDeLaAgenda</c>: lo que escribe <c>booking.reservas</c>, <c>[{ id, inicio, fin, estado, clienteKind, clienteId }]</c>.
/// No se guarda: la lectura lo devuelve al personal y nada más.
/// </summary>
public sealed class TipoReservasDeLaAgenda : ITipoDeValor
{
    private static readonly string[] Campos = ["id", "inicio", "fin", "estado", "clienteKind", "clienteId"];

    public string Nombre => "reservasDeLaAgenda";
    public Type Clr => typeof(IReadOnlyList<ReservaDeLaAgenda>);
    public bool Guardable => false;

    public object Leer(JsonElement valor, string donde)
    {
        if (valor.ValueKind != JsonValueKind.Array) throw new FormatException($"{donde}: tiene que ser una lista de reservas.");

        var instante = new Instante();
        var reservas = new List<ReservaDeLaAgenda>();
        var i = 0;
        foreach (var r in valor.EnumerateArray())
        {
            var aqui = $"{donde}[{i++}]";
            if (r.ValueKind != JsonValueKind.Object) throw new FormatException($"{aqui}: tiene que ser un objeto.");
            string Texto(string campo)
                => r.TryGetProperty(campo, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } t
                    ? t
                    : throw new FormatException($"{aqui}.{campo}: falta.");
            reservas.Add(new ReservaDeLaAgenda(
                Texto("id"),
                (DateTimeOffset)instante.Leer(r.TryGetProperty("inicio", out var ini) ? ini : default, $"{aqui}.inicio"),
                (DateTimeOffset)instante.Leer(r.TryGetProperty("fin", out var fin) ? fin : default, $"{aqui}.fin"),
                Texto("estado"), Texto("clienteKind"), Texto("clienteId")));
        }
        return reservas;
    }

    public JsonNode Escribir(object valor)
    {
        var instante = new Instante();
        return new JsonArray(((IReadOnlyList<ReservaDeLaAgenda>)valor)
            .Select(r => (JsonNode)new JsonObject
            {
                ["id"] = r.Id, ["inicio"] = instante.Escribir(r.Inicio), ["fin"] = instante.Escribir(r.Fin),
                ["estado"] = r.Estado, ["clienteKind"] = r.ClienteKind, ["clienteId"] = r.ClienteId,
            })
            .ToArray());
    }

    public JsonObject Esquema() => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray(Campos.Select(c => (JsonNode?)c).ToArray()),
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["type"] = "string" },
                ["inicio"] = new Instante().Esquema(),
                ["fin"] = new Instante().Esquema(),
                ["estado"] = new JsonObject { ["type"] = "string" },
                ["clienteKind"] = new JsonObject { ["type"] = "string" },
                ["clienteId"] = new JsonObject { ["type"] = "string" },
            },
        },
    };
}
