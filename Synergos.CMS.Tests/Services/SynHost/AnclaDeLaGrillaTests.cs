using Synergos.CMS.Web.Services.SynHost;

namespace Synergos.CMS.Tests.Services.SynHost;

/// <summary>El ancla de la grilla (D-001-E1c): <c>listado-&lt;fuente&gt;</c>, segura, una sola vez por página, y la pone el código.</summary>
public sealed class AnclaDeLaGrillaTests
{
    [Theory]
    [InlineData("cursos", "listado-cursos")]
    [InlineData(" Cursos ", "listado-cursos")]
    [InlineData("fichas de la sección", "listado-fichas-de-la-secci-n")]
    [InlineData("a\"><script>", "listado-a---script")]
    [InlineData("", null)]
    [InlineData("--", null)]
    [InlineData(null, null)]
    public void El_id_es_listado_mas_la_fuente_saneada(string? fuente, string? esperado)
        => Assert.Equal(esperado, AnclaDeLaGrilla.Id(fuente));

    [Fact]
    public void Ningun_id_se_repite_en_una_pagina()
    {
        var pagina = new Dictionary<object, object?>();

        Assert.Equal("listado-cursos", AnclaDeLaGrilla.Reservar("cursos", pagina));
        Assert.Null(AnclaDeLaGrilla.Reservar("cursos", pagina));
        Assert.Equal("listado-eventos", AnclaDeLaGrilla.Reservar("eventos", pagina));
        Assert.Equal("listado-cursos", AnclaDeLaGrilla.Reservar("cursos", new Dictionary<object, object?>()));
    }

    [Fact]
    public void El_id_va_en_la_etiqueta_del_elemento_y_nada_mas_cambia()
    {
        const string Html = "<synergos-data-grid config='{\"rows\":[]}'></synergos-data-grid>";

        Assert.Equal("<synergos-data-grid id=\"listado-cursos\" config='{\"rows\":[]}'></synergos-data-grid>",
            AnclaDeLaGrilla.ConId(Html, "listado-cursos"));
        Assert.Equal(Html, AnclaDeLaGrilla.ConId(Html, null));
        Assert.Equal("<!-- sin bundle -->", AnclaDeLaGrilla.ConId("<!-- sin bundle -->", "listado-cursos"));
    }
}
