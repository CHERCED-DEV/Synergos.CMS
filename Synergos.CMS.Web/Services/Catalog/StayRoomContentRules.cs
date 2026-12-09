using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Web.Services.Catalog;

/// <summary>Lo que el editor escribió en un <c>stayRoom</c>, sin interpretar.</summary>
public sealed record StayRoomContent(
    string? Code,
    string? Name,
    int MaxGuests = 0,
    string? Description = null,
    IReadOnlyList<string>? Gallery = null,
    IReadOnlyList<string>? Features = null,
    string? Url = null);

/// <summary>
/// Las reglas que convierten los <c>stayRoom</c> de una estadía en las habitaciones que se listan y tienen página (006,
/// vuelta 5, D-006-P5 D1). Pura, como <see cref="StayContentRules"/>: devuelve los problemas y el llamador los emite.
/// </summary>
/// <remarks>
/// <para><b>Qué se vende lo dice la estadía</b> (D-REL-2): una habitación cuyo código su estadía no declara en
/// <c>stayRoomTypeCodes</c> no se lista ni tiene página. El código viaja como lo declara la estadía, que es como lo
/// conoce el motor.</para>
///
/// <para><b>Sin nombre, no se sirve</b>: no se cae al nombre del nodo. Lo demás se degrada: sin capacidad no se dice
/// «Hasta N huéspedes», y las características son sólo las que escribió el editor, sin valores por defecto.</para>
/// </remarks>
public static class StayRoomContentRules
{
    /// <summary>
    /// Las habitaciones servibles de <paramref name="estadia"/>, en el orden de <paramref name="contenido"/> (el del árbol),
    /// con su lugar contado desde <paramref name="primerLugar"/>. Un código repetido en la misma estadía sirve una vez.
    /// </summary>
    public static EventContentResult<IReadOnlyList<StayRoomDetail>> BuildRooms(
        StayDetail estadia,
        IReadOnlyList<StayRoomContent> contenido,
        int primerLugar = 0)
    {
        ArgumentNullException.ThrowIfNull(estadia);
        ArgumentNullException.ThrowIfNull(contenido);

        var issues = new List<EventContentIssue>();
        var habitaciones = new List<StayRoomDetail>(contenido.Count);
        var declarados = estadia.RoomTypeCodes
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < contenido.Count; i++)
        {
            var nodo = contenido[i];
            var escrito = nodo?.Code?.Trim();
            if (string.IsNullOrEmpty(escrito))
            {
                issues.Add(Warn($"Una habitación de '{estadia.StayId}' no tiene código; se omite."));
                continue;
            }
            if (!declarados.TryGetValue(escrito, out var codigo))
            {
                issues.Add(Warn($"La habitación '{escrito}' no es de las que vende '{estadia.StayId}'; no se lista ni tiene página."));
                continue;
            }
            var nombre = nodo!.Name?.Trim();
            if (string.IsNullOrEmpty(nombre))
            {
                issues.Add(Warn($"La habitación '{codigo}' de '{estadia.StayId}' no tiene nombre; se omite."));
                continue;
            }
            if (!vistos.Add(codigo))
            {
                issues.Add(Warn($"La habitación '{codigo}' está dos veces en '{estadia.StayId}'; se sirve la primera."));
                continue;
            }

            habitaciones.Add(new StayRoomDetail(
                Code: codigo,
                StayId: estadia.StayId,
                Name: nombre,
                MaxGuests: nodo.MaxGuests > 0 ? nodo.MaxGuests : null,
                Description: string.IsNullOrWhiteSpace(nodo.Description) ? null : nodo.Description.Trim(),
                Gallery: Limpias(nodo.Gallery),
                Features: Limpias(nodo.Features),
                Url: string.IsNullOrWhiteSpace(nodo.Url) ? null : nodo.Url,
                StayName: estadia.Name,
                StayUrl: estadia.Url,
                City: estadia.City,
                TreeOrder: primerLugar + habitaciones.Count));
        }

        return new EventContentResult<IReadOnlyList<StayRoomDetail>>(habitaciones, issues);
    }

    private static IReadOnlyList<string> Limpias(IReadOnlyList<string>? valores)
        => valores?.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).ToList() ?? (IReadOnlyList<string>)[];

    private static EventContentIssue Warn(string message) => new(EventContentIssueLevel.Warning, message);
}
