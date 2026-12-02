using System.Text.Json;
using System.Text.RegularExpressions;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// La reserva de un servicio se pinta dentro de SU coordinador, y sólo ella (011-booking-reserva, T014 y T022):
/// la clave que escribe la vista es la que pregunta el resolver y la que abre la puerta, y el enlace del aviso
/// trae el parámetro que lee el participante.
/// </summary>
/// <remarks>
/// <para><b>Lo general lo mira <see cref="CoordinadorDelFlujoEnLasVistasTests"/></b>: que toda clave colocada exista en la
/// puerta y esté abierta. Acá va lo de esta reserva: un literal en <c>elementSynReserva.cshtml</c> que nadie
/// cruza dejaría el elemento diciendo «no disponible» con el SSR en verde, y envolver con él el asistente de
/// hotel (006) le cambiaría el camino a una pantalla que esta línea no toca.</para>
///
/// <para><b>El anidamiento, sólo el de ESTE flujo</b> (ajustado por NR-10 de 008, D-008-GATE): la reserva no va dentro de
/// otro flujo, y sólo envuelve sus operaciones posteriores —las definiciones de <c>Bff.Reservas</c> que declaran
/// <c>posterior_a: reservas.servicio</c>, como la cancelación de D-011-R2—, que es el anidamiento que vale en general (una
/// operación posterior dentro de su original; lo decide el gate general, núcleo T086).</para>
/// </remarks>
public sealed class CoordinadorDeReservasEnLasVistasTests
{
    private static readonly Regex Coordinador = new(@"<synergos-flujo\b([^>]*)>", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Clave = new(@"\sflujo=""([^""]*)""", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex PintaLaReserva = new(@"PartialAsync\(\s*""SynHost/Reserva""", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex Comentarios = new(@"@\*.*?\*@|<!--.*?-->", RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1));

    /// <summary>La vista del bloque: la única que coloca el flujo de la reserva.</summary>
    private static readonly string VistaDelBloque = Path.Combine("Views", "Partials", "blockgrid", "Components", "elementSynReserva.cshtml");

    /// <summary>Lo que lee el participante (<c>AVISOS_DE_LOS_FLUJOS</c> del UI).</summary>
    private const string ParametroDelAviso = "reserva={id}";

    [Fact]
    public void La_reserva_se_pinta_siempre_dentro_de_su_coordinador_y_el_resolver_pregunta_por_ese_flujo()
    {
        var vistas = Vistas().Where(v => PintaLaReserva.IsMatch(v.Texto)).ToList();
        Assert.True(vistas.Count > 0, "Ninguna vista pinta SynHost/Reserva: el descubrimiento está roto.");

        var fuera = vistas.Where(v => PintaLaReserva.Matches(v.Texto).Any(m => ClaveDeLaReservaQueEnvuelve(v.Texto, m.Index) != CaminoDeReserva.Flujo))
            .Select(v => v.Ruta).ToList();
        Assert.True(fuera.Count == 0,
            $"Pintan la reserva fuera de <synergos-flujo flujo=\"{CaminoDeReserva.Flujo}\">: {string.Join(", ", fuera)}.");
    }

    [Fact]
    public void El_flujo_de_la_reserva_solo_envuelve_su_bloque_y_ni_anida_ni_se_anida()
    {
        var colocaciones = Vistas()
            .SelectMany(v => Coordinador.Matches(v.Texto).Select(m => (v.Ruta, v.Texto, m.Index, Clave: Clave.Match(m.Groups[1].Value).Groups[1].Value)))
            .ToList();

        var deLaReserva = colocaciones.Where(c => c.Clave == CaminoDeReserva.Flujo).Select(c => c.Ruta).Distinct().ToList();
        Assert.Equal(new[] { VistaDelBloque }, deLaReserva.Select(r => r[r.IndexOf("Views", StringComparison.Ordinal)..]));

        var posteriores = Posteriores();
        Assert.Contains("reservas.cancelacion", posteriores);
        var anidadas = colocaciones
            .Where(c => ClaveQueEnvuelve(c.Texto, c.Index) is { } fuera
                        && (c.Clave == CaminoDeReserva.Flujo || (fuera == CaminoDeReserva.Flujo && !posteriores.Contains(c.Clave))))
            .Select(c => c.Ruta)
            .ToList();
        Assert.True(anidadas.Count == 0,
            $"Una vista anida la reserva dentro de otro flujo, u otro que no es posterior a ella dentro de la reserva: {string.Join(", ", anidadas)}.");
    }

    [Fact]
    public void El_enlace_del_aviso_de_la_reserva_trae_el_parametro_que_lee_el_participante()
    {
        using var doc = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepoRoot(), "Synergos.CMS.Web", "appsettings.json")),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var ruta = doc.RootElement.GetProperty("Synergos").GetProperty("Puerta").GetProperty("Flujos")
            .GetProperty(CaminoDeReserva.Flujo).GetProperty("Aviso").GetProperty("Ruta").GetString();

        var consulta = ruta!.Contains('?', StringComparison.Ordinal) ? ruta[(ruta.IndexOf('?', StringComparison.Ordinal) + 1)..] : string.Empty;
        Assert.Contains(ParametroDelAviso, consulta.Split('&'));
    }

    /// <summary>La clave del <c>&lt;synergos-flujo&gt;</c> abierto antes de <paramref name="posicion"/>, o <c>null</c> si no hay.</summary>
    private static string? ClaveQueEnvuelve(string texto, int posicion)
    {
        var antes = texto[..posicion];
        var abre = antes.LastIndexOf("<synergos-flujo", StringComparison.Ordinal);
        var cierra = antes.LastIndexOf("</synergos-flujo>", StringComparison.Ordinal);
        if (abre < 0 || abre < cierra || texto.IndexOf("</synergos-flujo>", posicion, StringComparison.Ordinal) < 0) return null;
        return Clave.Match(Coordinador.Match(texto, abre).Groups[1].Value).Groups[1].Value;
    }

    /// <summary>
    /// La clave del coordinador de la reserva que envuelve <paramref name="posicion"/>: el de dentro, o —si el de dentro es una
    /// operación posterior a la reserva— el que envuelve a ése.
    /// </summary>
    private static string? ClaveDeLaReservaQueEnvuelve(string texto, int posicion)
    {
        var clave = ClaveQueEnvuelve(texto, posicion);
        if (clave is null || !Posteriores().Contains(clave)) return clave;
        return ClaveQueEnvuelve(texto, texto[..posicion].LastIndexOf("<synergos-flujo", StringComparison.Ordinal));
    }

    /// <summary>Las operaciones posteriores a la reserva: las definiciones de <c>Bff.Reservas</c> con <c>posterior_a</c> de ella.</summary>
    private static IReadOnlySet<string> Posteriores()
        => Directory.EnumerateFiles(Path.Combine(RepoRoot(), "backend", "orquestadores", "Synergos.Bff.Reservas", "flujos"), "*.json")
            .Select(f => JsonDocument.Parse(File.ReadAllText(f)).RootElement)
            .Where(d => d.TryGetProperty("posterior_a", out var o) && o.GetString() == CaminoDeReserva.Flujo)
            .Select(d => d.GetProperty("clave").GetString()!)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Las vistas, sin sus comentarios: lo que se nombra en un comentario no se coloca.</summary>
    private static IReadOnlyList<(string Ruta, string Texto)> Vistas()
    {
        var vistas = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "Synergos.CMS.Web", "Views"), "*.cshtml", SearchOption.AllDirectories)
            .Select(f => (Ruta: Path.GetRelativePath(Path.Combine(RepoRoot(), "Synergos.CMS.Web"), f), Texto: Comentarios.Replace(File.ReadAllText(f), string.Empty)))
            .ToList();
        Assert.True(vistas.Count > 100, $"Se leyeron {vistas.Count} vistas: el descubrimiento está roto.");
        return vistas;
    }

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
