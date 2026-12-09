namespace Synergos.CMS.Interfaces;

/// <summary>
/// Una habitación de una estadía, como la escribe el editor (006, vuelta 5, D-006-P5): el nodo <c>stayRoom</c>, hijo de su
/// <c>stayListing</c>. Lo que dice de sí (nombre, fotos, descripción, características) es del contenido; lo que cuesta y
/// si hay cupo lo dice el motor por su <see cref="Code"/>.
/// </summary>
/// <remarks>
/// Qué se vende lo sigue diciendo la estadía con sus códigos (<see cref="StayDetail.RoomTypeCodes"/>, D-REL-2): una
/// habitación cuyo código su estadía no declara no se lista ni tiene página.
/// </remarks>
/// <param name="Code">El código del tipo de habitación en el motor (el de <see cref="RoomOffer.RoomTypeCode"/>).</param>
/// <param name="StayId">El slug de su estadía.</param>
/// <param name="MaxGuests">Cuántas personas caben, si el editor lo dice.</param>
/// <param name="Features">Lo que la distingue, sólo lo que escribió el editor: sin valores por defecto.</param>
/// <param name="Url">La URL de su página.</param>
/// <param name="TreeOrder">Su lugar en el árbol: el orden que le dio el editor.</param>
public sealed record StayRoomDetail(
    string Code,
    string StayId,
    string Name,
    int? MaxGuests,
    string? Description,
    IReadOnlyList<string> Gallery,
    IReadOnlyList<string> Features,
    string? Url = null,
    string? StayName = null,
    string? StayUrl = null,
    string? City = null,
    int? TreeOrder = null);
