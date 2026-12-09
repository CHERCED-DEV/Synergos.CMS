using System.Text.Json;
using System.Xml.Linq;
using Synergos.CMS.Web.Services.Lecturas;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// «Forma de la imagen» del Listado (D-006-P5): la forma de la foto ya no sale sólo de si la tarjeta tiene página. Hoteles
/// pinta habitaciones sin página y con la foto como portada; sin el ajuste saldrían en el círculo del avatar.
/// </summary>
public sealed class FormaDeLaImagenDelListadoTests
{
    private const string Portada = "syn-catalog-list__cover";
    private const string Avatar = "syn-catalog-list__image";

    [Theory]
    [InlineData(null, "/viajes/estadias/casa-del-cafe/", Portada)]
    [InlineData(null, null, Avatar)]
    [InlineData("Automática", "/viajes/estadias/casa-del-cafe/", Portada)]
    [InlineData("Automática", null, Avatar)]
    [InlineData("Portada", null, Portada)]
    [InlineData(" Portada ", "/viajes/estadias/casa-del-cafe/", Portada)]
    [InlineData("Avatar", "/viajes/estadias/casa-del-cafe/", Avatar)]
    [InlineData("Avatar", null, Avatar)]
    [InlineData("Redonda", null, Avatar)]
    [InlineData("", "/viajes/estadias/casa-del-cafe/", Portada)]
    public void La_forma_del_bloque_manda_y_sin_ella_queda_la_regla_de_la_pagina(string? forma, string? url, string clase)
        => Assert.Equal(clase, ListadoDelCatalogoEnLaPagina.ClaseDeLaImagen(forma, url));

    [Fact]
    public void El_esquema_ofrece_las_tres_formas_sin_obligar_y_la_vista_las_lee()
    {
        var web = Path.Combine(RaizDelRepo(), "Synergos.CMS.Web");
        var tipo = XDocument.Load(Path.Combine(web, "uSync", "v9", "DataTypes", "DTSelectFormaDeImagen.config")).Root!;
        var config = JsonDocument.Parse((string)tipo.Element("Config")!).RootElement;
        var propiedad = XDocument.Load(Path.Combine(web, "uSync", "v9", "ContentTypes", "elementcompcataloglist.config"))
            .Descendants("GenericProperty")
            .Single(p => (string?)p.Element("Alias") == "imageShape");

        Assert.Equal(
            [ListadoDelCatalogoEnLaPagina.FormaAutomatica, ListadoDelCatalogoEnLaPagina.FormaPortada, ListadoDelCatalogoEnLaPagina.FormaAvatar],
            config.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("value").GetString()));
        Assert.False(config.GetProperty("multiple").GetBoolean());

        // Opcional: un bloque que ya existe no la tiene, y no puede volverse inválido al guardarse (obligatorio = 400).
        Assert.Equal((string?)tipo.Attribute("Key"), (string?)propiedad.Element("Definition"));
        Assert.Equal("false", (string?)propiedad.Element("Mandatory"));
        Assert.InRange(((string)propiedad.Element("Description")!).Length, 1, 120);

        Assert.Contains("Model.Value<string>(\"imageShape\")",
            File.ReadAllText(Path.Combine(web, "Views", "Partials", "Elements", "Comp", "CatalogList.cshtml")));
        var parcial = File.ReadAllText(Path.Combine(web, "Views", "Partials", "Elements", "Comp", "_ListadoDelCatalogo.cshtml"));
        Assert.Contains("ListadoDelCatalogoEnLaPagina.ClaseDeLaImagen(formaDeImagen, tarjeta.Url)", parcial);
        Assert.DoesNotContain("\"syn-catalog-list__image\" : \"syn-catalog-list__cover\"", parcial);
    }

    private static string RaizDelRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("No se encontró Synergos.CMS.sln.");
    }
}
