using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// La lectura de las estadías con su «desde» (006, vuelta 4, D-006-P4): lo que lista, la ficha y los elementos pedidos
/// salen de la lectura de siempre, y cada estadía que tiene «desde» lleva su <see cref="Precio"/> con el rótulo que
/// pinta la tarjeta. Las que no lo tienen salen como antes, sin precio.
/// </summary>
internal sealed class LecturaDeEstadiasConPrecio : ILecturaDelCatalogo
{
    private readonly ILecturaDelCatalogo _interna;
    private readonly ICatalogSource<StayDetail> _fuente;
    private readonly PrecioDesdeDeLasEstadias _desde;
    private readonly Func<string, string> _rotulo;

    /// <param name="rotulo">Del precio como se lee («$ 198.000») al rótulo de la tarjeta («Desde $ 198.000 por noche»).</param>
    public LecturaDeEstadiasConPrecio(
        ILecturaDelCatalogo interna,
        ICatalogSource<StayDetail> fuente,
        PrecioDesdeDeLasEstadias desde,
        Func<string, string> rotulo)
    {
        _interna = interna ?? throw new ArgumentNullException(nameof(interna));
        _fuente = fuente ?? throw new ArgumentNullException(nameof(fuente));
        _desde = desde ?? throw new ArgumentNullException(nameof(desde));
        _rotulo = rotulo ?? throw new ArgumentNullException(nameof(rotulo));
    }

    /// <inheritdoc />
    public string Vertical => _interna.Vertical;

    /// <inheritdoc />
    public async Task<ListadoDelCatalogo> ListarAsync(ConsultaDelCatalogo consulta, CancellationToken cancellationToken = default)
    {
        var listado = await _interna.ListarAsync(consulta, cancellationToken).ConfigureAwait(false);
        return listado with { Elementos = await ConPrecioAsync(listado.Elementos, cancellationToken).ConfigureAwait(false) };
    }

    /// <inheritdoc />
    public async Task<FichaDelCatalogo?> FichaAsync(string id, CancellationToken cancellationToken = default)
    {
        var ficha = await _interna.FichaAsync(id, cancellationToken).ConfigureAwait(false);
        return ficha is null
            ? null
            : ficha with { Elemento = (await ConPrecioAsync([ficha.Elemento], cancellationToken).ConfigureAwait(false))[0] };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ElementoDelCatalogo>> ElementosAsync(
        IReadOnlyList<string> ids,
        CancellationToken cancellationToken = default)
        => await ConPrecioAsync(
                await _interna.ElementosAsync(ids, cancellationToken).ConfigureAwait(false),
                cancellationToken)
            .ConfigureAwait(false);

    private async Task<IReadOnlyList<ElementoDelCatalogo>> ConPrecioAsync(
        IReadOnlyList<ElementoDelCatalogo> elementos,
        CancellationToken cancellationToken)
    {
        if (elementos.Count == 0)
        {
            return elementos;
        }

        var ids = new HashSet<string>(elementos.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);
        var estadias = (await _fuente.GetAllAsync(cancellationToken: cancellationToken).ConfigureAwait(false))
            .Where(e => ids.Contains(e.StayId));
        var precios = await _desde.DeAsync(estadias, cancellationToken).ConfigureAwait(false);
        return elementos
            .Select(e => precios.TryGetValue(e.Id, out var precio)
                ? e with { Precio = precio with { Rotulo = _rotulo(precio.Texto) } }
                : e)
            .ToList();
    }
}
