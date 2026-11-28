using Microsoft.AspNetCore.Http;
using Synergos.CMS.Web.Services;

namespace Synergos.CMS.Tests.Services;

/// <summary>Sólo la primera imagen destacada de la página es la del LCP (D-016-Z4b).</summary>
public sealed class ArribaDelPliegueTests
{
    [Fact]
    public void La_primera_grilla_de_tarjetas_la_reclama_y_la_siguiente_no()
    {
        var contexto = new DefaultHttpContext();

        Assert.True(ArribaDelPliegue.Reclamar(contexto));
        Assert.False(ArribaDelPliegue.Reclamar(contexto));
    }

    [Fact]
    public void Si_el_hero_con_foto_ya_la_ocupo_la_grilla_no_la_reclama()
    {
        var contexto = new DefaultHttpContext();
        ArribaDelPliegue.Ocupar(contexto);

        Assert.False(ArribaDelPliegue.Reclamar(contexto));
    }
}
