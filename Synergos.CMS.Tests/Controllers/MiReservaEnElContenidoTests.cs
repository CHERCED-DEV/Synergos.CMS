using System.Xml.Linq;
using Synergos.CMS.Application.Configuration;

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// El enlace del correo de la reserva lleva a una página que EXISTE y que lee el parámetro que el enlace llena
/// (D-006-H2, el mismo argumento que G-15 hace para el aviso de la puerta): la ruta de <see cref="ReservaSettings"/>
/// apunta a un nodo publicado del contenido versionado, con el asistente dentro, y su parámetro es el que lee
/// <c>booking-wizard</c> (<c>PARAMETRO_DE_MI_RESERVA = 'reserva'</c>).
/// </summary>
public sealed class MiReservaEnElContenidoTests
{
    private const string Asistente = "0b984dbd-def0-4072-b109-b0e23d9573db";

    [Fact]
    public void La_ruta_de_Mi_reserva_lleva_a_un_nodo_publicado_con_el_asistente_y_su_parametro_es_el_que_lee_la_UI()
    {
        var ruta = new ReservaSettings().Ruta;
        Assert.Equal("reserva", ReservaSettings.ParametroDe(ruta));

        // /hoteles/mi-reserva/ → el sitio cuyo segmento es «hoteles» y, entre sus hijos, el que es «mi-reserva». El segmento
        // de un nodo es su nombre en minúsculas con guiones (el `Path` de uSync no sirve: escribe «MiReserva»).
        var camino = ruta[..ruta.IndexOf('?', StringComparison.Ordinal)].Trim('/').Split('/');
        var contenido = Path.Combine(RepoRoot(), "Synergos.CMS.Web", "uSync", "v9", "Content");
        var nodos = Directory.EnumerateFiles(contenido, "*.config").Select(XDocument.Load).ToList();
        var actual = nodos.FirstOrDefault(x => (string?)x.Root?.Element("Info")?.Element("ContentType") == "siteRoot"
            && Segmento(x) == camino[0]);
        foreach (var segmento in camino.Skip(1))
        {
            var padre = (string?)actual?.Root?.Attribute("Key");
            actual = padre is null ? null : nodos.FirstOrDefault(x =>
                string.Equals((string?)x.Root?.Element("Info")?.Element("Parent")?.Attribute("Key"), padre, StringComparison.OrdinalIgnoreCase)
                && Segmento(x) == segmento);
        }

        Assert.True(actual is not null, $"La ruta «{ruta}» no lleva a ningún nodo del contenido versionado.");
        Assert.Equal("true", (string?)actual!.Root!.Element("Info")!.Element("Published")!.Attribute("Default"));
        Assert.Contains(Asistente, actual.Root!.Element("Properties")!.Element("sections")!.Value, StringComparison.Ordinal);
    }

    /// <summary>El segmento de URL de un nodo: su nombre en minúsculas, con guiones en vez de espacios.</summary>
    private static string Segmento(XDocument nodo)
        => ((string?)nodo.Root?.Element("Info")?.Element("NodeName")?.Attribute("Default") ?? string.Empty)
            .Trim().ToLowerInvariant().Replace(' ', '-');

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
