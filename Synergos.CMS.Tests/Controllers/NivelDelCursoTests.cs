using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Controllers;

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// El filtro de nivel de Educación (D-VERT-1): la faceta manda la clave que la API emite (<c>advanced</c>) y el catálogo
/// guarda el nivel en español (<c>Avanzado</c>). Marcar «Avanzado» pintaba 0 cursos.
/// </summary>
public sealed class NivelDelCursoTests
{
    [Theory]
    [InlineData("advanced", "Avanzado")]
    [InlineData(" Intermediate ", "Intermedio")]
    [InlineData("beginner", "Principiante")]
    [InlineData("Avanzado", "Avanzado")]
    [InlineData("experto", "experto")]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    public void La_clave_de_la_faceta_se_traduce_al_nivel_del_catalogo(string? consulta, string? esperado)
    {
        Assert.Equal(esperado, AcademyController.NivelDelCatalogo(consulta));
    }

    [Theory]
    [InlineData("beginner")]
    [InlineData("intermediate")]
    [InlineData("advanced")]
    public async Task Filtrar_por_un_nivel_devuelve_los_cursos_que_la_api_pinta_con_ese_nivel(string clave)
    {
        var catalogo = new StubCourseCatalogProvider(new StubContentStream(
            new StubSocialGraphService(), new StubReactionService(), () => new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)));
        var todos = (await catalogo.SearchAsync(new CourseQuery())).Courses;

        var filtrados = (await catalogo.SearchAsync(new CourseQuery(Level: AcademyController.NivelDelCatalogo(clave)))).Courses;

        var esperados = todos.Where(c => AcademyController.MapLevel(c.Level) == clave).Select(c => c.Id).Order().ToList();
        Assert.NotEmpty(esperados);
        Assert.Equal(esperados, filtrados.Select(c => c.Id).Order().ToList());
    }
}
