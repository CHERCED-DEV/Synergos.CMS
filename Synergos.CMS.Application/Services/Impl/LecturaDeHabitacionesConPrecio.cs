using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// La lectura de las habitaciones con su «desde» (006, vuelta 5, D-006-P5 D2), como la de las estadías: lo que lista, la
/// ficha y los elementos pedidos salen de la lectura de siempre, y cada habitación que tiene «desde» lleva su
/// <see cref="Precio"/> con el rótulo de la tarjeta. El id de la habitación es su código: con él se pregunta.
/// </summary>
internal sealed class LecturaDeHabitacionesConPrecio : ILecturaDelCatalogo
{
    private readonly ILecturaDelCatalogo _interna;
    private readonly PrecioDesdeDeLasEstadias _desde;
    private readonly Func<string, string> _rotulo;

    /// <param name="rotulo">Del precio como se lee («$ 198.000») al rótulo de la tarjeta («Desde $ 198.000 por noche»).</param>
    public LecturaDeHabitacionesConPrecio(
        ILecturaDelCatalogo interna,
        PrecioDesdeDeLasEstadias desde,
        Func<string, string> rotulo)
    {
        _interna = interna ?? throw new ArgumentNullException(nameof(interna));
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

        var precios = await _desde.DeLasHabitacionesAsync(elementos.Select(e => e.Id), cancellationToken).ConfigureAwait(false);
        return elementos
            .Select(e => precios.TryGetValue(e.Id, out var precio)
                ? e with { Precio = precio with { Rotulo = _rotulo(precio.Texto) } }
                : e)
            .ToList();
    }
}
