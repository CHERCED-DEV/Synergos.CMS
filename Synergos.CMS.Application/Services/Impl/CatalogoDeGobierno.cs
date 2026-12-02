using System.Globalization;
using Synergos.CMS.Application.Configuration;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Interfaces.Lecturas;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// Los trámites en las lecturas genéricas (D-VERT-3, tanda 1): <c>api/lecturas/gobierno/…</c> lista los trámites que
/// lista la app, con el mismo descriptor, y la ficha es la del trámite.
/// </summary>
/// <remarks>
/// La tasa es el precio, en pesos enteros (<see cref="TramiteSummary.FeeMinor"/>: el COP no tiene centavos). Una tasa
/// en cero es un trámite gratuito, y así viaja: sin precio y con <c>gratis</c>.
/// </remarks>
public static class CatalogoDeGobierno
{
    /// <summary>La clave de Gobierno en <c>api/lecturas/{vertical}</c>.</summary>
    public const string Vertical = "gobierno";

    /// <summary>Los trámites como lectura genérica.</summary>
    public static ILecturaDelCatalogo Lectura(ITramiteCatalogProvider tramites, CatalogSettings ajustes, IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(tramites);
        ArgumentNullException.ThrowIfNull(ajustes);
        return new LecturaDelCatalogo<TramiteSummary>(
            Vertical,
            new FuenteDeLaFachada<TramiteSummary>(ct => tramites.SearchAsync(null, null, ct)),
            new InMemoryCatalogIndex<TramiteSummary>(StubTramiteCatalogProvider.Descriptor, ajustes),
            Proyeccion(precios),
            ajustes.MaxTake,
            async (id, ct) => await tramites.GetAsync(id, ct).ConfigureAwait(false) is { } tramite
                ? new FichaDelCatalogo(
                    Elemento(tramite.Summary, precios),
                    string.IsNullOrWhiteSpace(tramite.Description) ? tramite.Summary.Summary : tramite.Description,
                    [],
                    [],
                    [])
                : null);
    }

    /// <summary>Un trámite en la forma neutra: la entidad, la categoría, el canal, los días y la tasa.</summary>
    internal static ProyeccionDelCatalogo<TramiteSummary> Proyeccion(IPriceFormatter precios)
    {
        ArgumentNullException.ThrowIfNull(precios);
        return new ProyeccionDelCatalogo<TramiteSummary>(
            Id: t => t.Id,
            Elemento: t => Elemento(t, precios),
            Ficha: t => new FichaDelCatalogo(Elemento(t, precios), t.Summary, [], [], []));
    }

    private static ElementoDelCatalogo Elemento(TramiteSummary t, IPriceFormatter precios)
    {
        var atributos = new Dictionary<string, string>(StringComparer.Ordinal);
        Poner(atributos, "categoria", t.Category);
        Poner(atributos, "entidad", t.Agency);
        Poner(atributos, "canal", t.Channel);
        Poner(atributos, "resumen", t.Summary);
        if (t.EstimatedDays > 0)
        {
            atributos["dias"] = t.EstimatedDays.ToString(CultureInfo.InvariantCulture);
        }
        if (t.FeeMinor <= 0)
        {
            atributos["gratis"] = "si";
        }

        return new ElementoDelCatalogo(
            Id: t.Id,
            Titulo: t.Name,
            Imagen: null,
            Precio: t.FeeMinor > 0 ? new Precio(t.FeeMinor, t.Currency, precios.Format(t.FeeMinor, t.Currency)) : null,
            PrecioAntes: null,
            Calificacion: null,
            Disponibles: null,
            Atributos: atributos);
    }

    private static void Poner(Dictionary<string, string> atributos, string clave, string? valor)
    {
        if (!string.IsNullOrWhiteSpace(valor))
        {
            atributos[clave] = valor.Trim();
        }
    }
}
