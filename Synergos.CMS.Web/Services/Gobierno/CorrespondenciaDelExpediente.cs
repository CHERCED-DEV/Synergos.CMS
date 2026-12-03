using Synergos.CMS.Application.Services.Impl;

namespace Synergos.CMS.Web.Services.Gobierno;

/// <summary>
/// La regla de la correspondencia de un expediente de Gobierno, en un solo sitio: el hilo de un radicado es el de
/// contexto <c>gov:{radicado}</c> CON la entidad, y sólo lo que escribió la entidad sale como «Entidad». La usan la
/// carpeta del ciudadano (<c>GovController</c>) y la bandeja genérica.
/// </summary>
/// <remarks>
/// El contexto de un hilo lo pone quien lo abre: no basta para decir que un hilo es del expediente ni que un mensaje
/// es de la entidad. La dirección con que la mensajería guarda a la entidad es de su personal y no se publica.
/// </remarks>
public static class CorrespondenciaDelExpediente
{
    /// <summary>Cómo sale la entidad ante el ciudadano.</summary>
    public const string Entidad = "Entidad";

    /// <summary>Por qué otra app no escribe en un expediente.</summary>
    public const string NoSeEscribeDesdeOtraApp =
        "La correspondencia de un expediente la escriben la entidad y quien lo radicó, no otra app.";

    /// <summary>El contexto de la correspondencia del expediente <paramref name="radicado"/>.</summary>
    public static string Contexto(string radicado) => $"{GovCorrespondenceSeeder.Context}:{radicado}";

    /// <summary>Si el contexto es de Gobierno: <c>gov</c> solo o <c>gov:</c> y lo demás.</summary>
    public static bool EsDeGobierno(string? contexto)
    {
        var limpio = contexto?.Trim() ?? string.Empty;
        return string.Equals(limpio, GovCorrespondenceSeeder.Context, StringComparison.OrdinalIgnoreCase)
            || limpio.StartsWith(GovCorrespondenceSeeder.Context + ":", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Si quien participa es la entidad.</summary>
    public static bool EsLaEntidad(string? participante)
        => string.Equals(participante?.Trim(), GovCorrespondenceSeeder.OfficerParticipant, StringComparison.OrdinalIgnoreCase);

    /// <summary>Si la entidad participa en un hilo con esos participantes.</summary>
    public static bool EsConLaEntidad(IEnumerable<string> participantes)
        => participantes.Any(EsLaEntidad);
}
