namespace Synergos.CMS.Web.Services;

/// <summary>
/// Qué imagen del servidor es la del LCP (D-016-Z4b): la primera imagen destacada de la página. El hero con foto la
/// ocupa; si no hay, la PRIMERA grilla de tarjetas la reclama para sus dos primeras tarjetas, que piden su foto sin
/// diferir y con prioridad. La grilla conoce la posición y pasa la marca; la tarjeta sólo la lee.
/// </summary>
public static class ArribaDelPliegue
{
    /// <summary>La marca que la grilla deja en el ViewData de cada tarjeta de arriba del pliegue.</summary>
    public const string MarcaDeLaVista = "SynArribaDelPliegue";

    /// <summary>Cuántas tarjetas de la primera grilla llevan la marca.</summary>
    public const int Tarjetas = 2;

    private const string ClaveDeLaPeticion = "syn:arriba-del-pliegue";

    /// <summary>Lo llama quien ya es la imagen del LCP (el hero con foto): nadie más la reclama.</summary>
    public static void Ocupar(HttpContext? contexto)
    {
        if (contexto is not null)
        {
            contexto.Items[ClaveDeLaPeticion] = true;
        }
    }

    /// <summary>True la primera vez en la petición (y la ocupa); false si ya la tomó otro.</summary>
    public static bool Reclamar(HttpContext? contexto)
    {
        if (contexto is null || contexto.Items.ContainsKey(ClaveDeLaPeticion))
        {
            return false;
        }
        contexto.Items[ClaveDeLaPeticion] = true;
        return true;
    }
}
