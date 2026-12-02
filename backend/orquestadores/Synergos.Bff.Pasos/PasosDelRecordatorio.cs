using Microsoft.Extensions.Logging;
using Synergos.Bff.Core.Flow;
using Synergos.Core;

namespace Synergos.Bff.Pasos;

// ── El recordatorio, común (011-booking-reserva, D-011-R2) ─────────────────────
// Promovidos de Salud (003, I8 P18: `salud.momento-del-recordatorio` y `salud.recordar`) al segundo consumidor, Booking,
// sumando: Salud sigue con los suyos hasta que se mude. Un flujo declarado los nombra y no escribe C#.

/// <summary>Los dos pasos del recordatorio, con el reloj del orquestador y las horas que diga su configuración.</summary>
public static class PasosDelRecordatorio
{
    /// <summary>La clave de la configuración, bajo el origen del orquestador: <c>{Origen}:Recordatorio:HorasAntes</c>.</summary>
    public const string HorasAntesClave = "Recordatorio:HorasAntes";

    public static IPaso[] Pasos(TimeProvider reloj, int horasAntes, IAvisosProgramados avisos, TimeZoneInfo zona, ILogger log)
        => [new PasoMomentoAntes(reloj, horasAntes), new PasoRecordar(new PasoProgramarAviso(avisos, zona), log)];
}

/// <summary>
/// <c>notifications.momento-antes</c>: lee una ventana y escribe cuándo sale su recordatorio —<see cref="HorasAntes"/> horas
/// antes del inicio—, o nulo si ese momento ya pasó.
/// </summary>
/// <remarks>
/// <para><b>Nulo y no ahora</b>: lo reservado para dentro de menos de esas horas no recibe un «mañana tienes cita» que saldría
/// en el acto; el paso que programa se salta con <c>omitir_si_falta</c>. El aviso de la confirmación ya dijo la hora.</para>
///
/// <para>El disparo lo hace <c>Api.Notifications</c> («no antes de»); aquí sólo se decide el momento, con el reloj del
/// orquestador.</para>
/// </remarks>
public sealed class PasoMomentoAntes(TimeProvider reloj, int horasAntes) : IPaso
{
    /// <summary>Cuántas horas antes sale el recordatorio si la configuración no dice otra cosa.</summary>
    public const int HorasPorDefecto = 24;

    public int HorasAntes { get; } = horasAntes > 0 ? horasAntes : HorasPorDefecto;

    public string Tipo => "notifications.momento-antes";
    public int Lecturas => 1;
    public int Escrituras => 1;
    public LlaveRequerida Llave => LlaveRequerida.Ninguna;
    public IReadOnlyList<Type> TiposDeEscritura => [typeof(DateTimeOffset)];

    public Task<SalidaDePaso> EjecutarAsync(EntradaDePaso entrada, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entrada);
        var momento = Momento(entrada.Lee<TimeWindow>(0).Start, reloj.GetUtcNow(), HorasAntes);
        return Task.FromResult(SalidaDePaso.Sigue(momento is { } m ? (object)m : null));
    }

    /// <summary>Cuándo sale el recordatorio de lo que empieza en <paramref name="inicio"/>; nulo si ya pasó ese momento.</summary>
    public static DateTimeOffset? Momento(DateTimeOffset inicio, DateTimeOffset ahora, int horasAntes)
    {
        var momento = inicio.AddHours(-horasAntes);
        return momento > ahora ? momento : null;
    }
}

/// <summary>
/// <c>notifications.recordar</c>: programa el recordatorio con <c>notifications.programar</c> y escribe su entrega, para que
/// una cancelación posterior la retire; si no se puede programar, sigue sin recordatorio.
/// </summary>
/// <remarks>
/// <para><b>Por qué no <c>notifications.programar</c> con <c>al_fallar: seguir</c></b>: la definición no deja que un paso
/// que puede fallar escriba, y la cancelación necesita la entrega para retirarla. Y sin <c>al_fallar</c>, un recordatorio
/// caído al final de «cerrar» desharía lo ya cobrado y confirmado: devolvería la plata por un correo. Este paso hace lo mismo
/// que el común y, si Notifications dice que no, lo deja en el registro y escribe nada.</para>
///
/// <para>Lee, escribe y declara lo mismo que <c>notifications.programar</c> (la plantilla, los valores fijos y los
/// declarados): la plantilla se cruza igual con <c>tools/provisionar.plantillas.json</c>.</para>
/// </remarks>
public sealed class PasoRecordar(PasoProgramarAviso comun, ILogger log) : IPaso
{
    private static readonly string[] Fijos = ["nombre", "numero", "enlace", "sitio"];

    // Lo que declara es lo de notifications.programar, escrito aquí y no leído del paso de dentro: el censo de los pasos
    // comunes los lee sin construirlos (TiposDeEscrituraTests). RecordatorioDeLaReservaTests lo cruza con el común.
    public string Tipo => "notifications.recordar";
    public IReadOnlyList<Type> TiposDeEscritura => [typeof(string)];
    public int Lecturas => 4;
    public int LecturasOpcionales => 1;
    public int Escrituras => 1;
    public int EscriturasOpcionales => 1;
    public LlaveRequerida Llave => LlaveRequerida.Fija;
    public bool UsaPlantilla => true;
    public IReadOnlyCollection<string>? ValoresFijos => Fijos;

    public async Task<SalidaDePaso> EjecutarAsync(EntradaDePaso entrada, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entrada);
        var programado = await comun.EjecutarAsync(entrada, ct);
        if (programado.Rechazo is { } rechazo)
        {
            log.LogWarning("El recordatorio de {Saga} no se programó ({Codigo}): sigue confirmado, sin recordatorio.",
                entrada.SagaId, rechazo.Code);
            return SalidaDePaso.Sigue((object?)null);
        }
        return programado;
    }
}
