using Synergos.CMS.Interfaces;
using Umbraco.Cms.Core.Services;

namespace Synergos.CMS.Web.Services.Reservas;

/// <summary><see cref="INombresDeMiembros"/> sobre los miembros de Umbraco: el nombre, y nada más del miembro.</summary>
public sealed class NombresDeMiembros(IMemberService miembros) : INombresDeMiembros
{
    public IReadOnlyDictionary<Guid, string> De(IEnumerable<Guid> claves)
    {
        ArgumentNullException.ThrowIfNull(claves);
        var nombres = new Dictionary<Guid, string>();
        foreach (var clave in claves.Where(c => c != Guid.Empty).Distinct())
        {
            if (miembros.GetByKey(clave)?.Name is { Length: > 0 } nombre) nombres[clave] = nombre.Trim();
        }
        return nombres;
    }
}
