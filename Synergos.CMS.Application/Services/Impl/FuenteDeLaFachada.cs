using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Una fuente del catálogo que lee lo que lista la fachada del vertical (D-VERT-3, la apuesta 3 de las verticales).
/// </summary>
/// <remarks>
/// <para>Las lecturas genéricas tienen que listar lo MISMO que pinta la app, y en Eventos y Propiedades eso no es la
/// fuente de contenido sola: la fachada mezcla lo que publicó el organizador o el agente, y su versión gana. Leer de la
/// fuente de contenido daría otra agenda. Leer de la fachada da la misma en los dos modos, porque con <c>demo</c> la
/// fachada es el stub.</para>
/// </remarks>
/// <typeparam name="T">El resumen que lista la fachada.</typeparam>
public sealed class FuenteDeLaFachada<T> : ICatalogSource<T>
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<T>>> _todos;

    /// <summary>La fuente sobre <paramref name="todos"/>: el listado entero de la fachada, sin filtros.</summary>
    public FuenteDeLaFachada(Func<CancellationToken, Task<IReadOnlyList<T>>> todos)
    {
        _todos = todos ?? throw new ArgumentNullException(nameof(todos));
    }

    /// <inheritdoc />
    /// <remarks>El ámbito lo aplica la fuente que hay debajo de la fachada, como cuando la app lista.</remarks>
    public Task<IReadOnlyList<T>> GetAllAsync(string? scope = null, CancellationToken cancellationToken = default)
        => _todos(cancellationToken);
}
