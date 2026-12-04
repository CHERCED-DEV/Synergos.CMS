using Synergos.CMS.Interfaces.SynHost;
using Umbraco.Cms.Core.Models.PublishedContent;

namespace Synergos.CMS.Web.Services.Reservas;

/// <summary>
/// El servicio que ofrece una ficha publicada, como lo leen la reserva y la agenda del día (D-011-R1, D-011-R3): <c>null</c> si
/// no está marcada reservable o le falta duración, días u horario.
/// </summary>
public static class ServiciosReservables
{
    public static ServicioReservable? De(IPublishedContent? ficha, IPublishedValueFallback fallback, ILogger log)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (ficha is null || !ficha.Value<bool>(fallback, FichaReservable.Marca)) return null;

        var duracion = ficha.Value<int>(fallback, "duracionMinutos");
        var abre = ficha.Value<string>(fallback, "abre")?.Trim();
        var cierra = ficha.Value<string>(fallback, "cierra")?.Trim();
        var dias = FichaReservable.DiasDe(ficha.Value<IEnumerable<string>>(fallback, "diasDeAtencion"))
            .Select(d => d.ToString()).ToList();

        var horario = FichaReservable.Hora(abre) is { } desde && FichaReservable.Hora(cierra) is { } hasta && desde < hasta;
        if (duracion <= 0 || dias.Count == 0 || !horario)
        {
            log.LogWarning("La ficha {Ficha} está marcada reservable y le falta duración, días u horario: no se ofrece para reservar.", ficha.Key);
            return null;
        }

        return new ServicioReservable(ficha.Key.ToString("D"), ficha.Name ?? string.Empty, duracion, dias, abre!, cierra!,
            Math.Max(0, ficha.Value<int>(fallback, "plazoCancelacionHoras")));
    }
}
