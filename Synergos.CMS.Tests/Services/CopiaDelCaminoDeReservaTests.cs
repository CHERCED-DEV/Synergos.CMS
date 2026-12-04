using System.Text.Json;
using System.Text.RegularExpressions;
using Synergos.CMS.Web.Services;

namespace Synergos.CMS.Tests.Services;

/// <summary>
/// La copia de Booking dice lo que hace la reserva encendida (011, D-011-R4, «Encender la reserva»): con la reserva por la
/// puerta, la portada y «Reservar» no pueden seguir prometiendo el camino apagado (dejar tus datos, «escríbenos o
/// llámanos», sin recordatorios), y el horario es el de las fichas que se reservan. La agenda del personal es el título de
/// su página: su bloque lleva el h1 (D-016-Y4).
/// </summary>
public sealed class CopiaDelCaminoDeReservaTests
{
    private static string Web()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Synergos.CMS.sln"))) { dir = dir.Parent; }
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "Synergos.CMS.Web");
    }

    private static readonly IReadOnlyList<string> Contenido = Directory
        .GetFiles(Path.Combine(Web(), "uSync", "v9", "Content"), "*.config")
        .Select(File.ReadAllText)
        .ToList();

    private static string PorKey(string key) => Contenido.Single(x => x.Contains($"<Content Key=\"{key}\"", StringComparison.Ordinal));

    private const string Portada = "37bf2ce2-76e7-402e-b3b0-f2b93c447c86";
    private const string Reservar = "3eb511b4-8ffd-47ab-ae4a-955965653270";
    private const string Agenda = "1cd47cc1-2318-4dd0-b5ca-5c0eaa08615a";
    private const string PreguntasFrecuentes = "346fe0eb-b88f-4e93-8944-5d9748191b2c";
    private const string Acordeon = "3d5d7863-eb51-43d4-a887-c1341a787ceb";
    private const string BloqueDeLaAgenda = "c3f109fa-f909-400f-871a-06898b8e5b0e";

    /// <summary>Los bloques de las secciones de una página (el JSON del BlockGrid).</summary>
    private static IReadOnlyList<JsonElement> Bloques(string pagina)
    {
        var secciones = Regex.Match(PorKey(pagina), @"<sections>\s*<Value[^>]*><!\[CDATA\[(.*?)\]\]></Value>", RegexOptions.Singleline);
        Assert.True(secciones.Success, $"la página {pagina} no tiene secciones");
        return [.. JsonDocument.Parse(secciones.Groups[1].Value).RootElement.GetProperty("contentData").EnumerateArray()];
    }

    private static IEnumerable<JsonElement> DelTipo(string pagina, string tipo)
        => Bloques(pagina).Where(b => b.GetProperty("contentTypeKey").GetString() == tipo);

    /// <summary>Las respuestas de las preguntas frecuentes de una página, por pregunta.</summary>
    private static IReadOnlyDictionary<string, string> Respuestas(string pagina)
        => DelTipo(pagina, PreguntasFrecuentes).Single().GetProperty("itemsJson").EnumerateArray()
            .ToDictionary(i => i.GetProperty("question").GetString()!, i => i.GetProperty("answer").GetString()!);

    private static readonly string[] PromesasDelCaminoApagado =
    [
        "dejas tus datos", "Escríbenos o llámanos", "se coordina según", "Por ahora no enviamos", "te la contamos al confirmar",
    ];

    [Theory]
    [InlineData(Portada)]
    [InlineData(Reservar)]
    public void Las_preguntas_no_prometen_el_camino_apagado(string pagina)
    {
        var todas = string.Join('\n', Respuestas(pagina).Values);

        foreach (var promesa in PromesasDelCaminoApagado)
        {
            Assert.DoesNotContain(promesa, todas, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(Portada, "¿Puedo cancelar o reprogramar?")]
    [InlineData(Reservar, "¿Puedo cambiar o cancelar mi cita?")]
    public void Cancelar_se_hace_en_linea_desde_mis_reservas_y_se_devuelve_todo(string pagina, string pregunta)
    {
        var respuesta = Respuestas(pagina)[pregunta];

        Assert.Contains("«Mis reservas»", respuesta, StringComparison.Ordinal);
        Assert.Contains("te devolvemos todo", respuesta, StringComparison.Ordinal);
    }

    [Fact]
    public void La_portada_dice_que_hace_falta_cuenta_y_que_el_pago_es_simulado()
    {
        var respuestas = Respuestas(Portada);

        Assert.StartsWith("Sí", respuestas["¿Necesito crear una cuenta para reservar?"], StringComparison.Ordinal);
        Assert.Contains("el pago es simulado y no se cobra nada", respuestas["¿Cómo se cobran los servicios?"], StringComparison.Ordinal);
    }

    [Fact]
    public void Reservar_promete_el_recordatorio_del_dia_antes()
        => Assert.Contains("un día antes te llega un recordatorio", Respuestas(Reservar)["¿Recibo recordatorios?"], StringComparison.Ordinal);

    /// <summary>
    /// El horario de «Reservar» es el de las fichas: todas atienden de lunes a viernes, de 8:00 a 18:00. Ni sábados con horas,
    /// ni festivos: la disponibilidad no los conoce, y ofrecería un festivo que cae entre semana.
    /// </summary>
    [Fact]
    public void El_horario_de_reservar_es_el_de_las_fichas()
    {
        foreach (var (ficha, _) in DevContenidoDeVerticales.ServiciosDeBooking)
        {
            var config = PorKey(ficha.ToString());
            string Valor(string alias) => Regex.Match(config, $@"<{alias}>\s*<Value[^>]*><!\[CDATA\[(.*?)\]\]></Value>", RegexOptions.Singleline).Groups[1].Value;
            Assert.Equal("08:00", Valor("abre"));
            Assert.Equal("18:00", Valor("cierra"));
            Assert.Equal(["lunes", "martes", "miércoles", "jueves", "viernes"], JsonSerializer.Deserialize<string[]>(Valor("diasDeAtencion")) ?? []);
        }

        var horario = DelTipo(Reservar, Acordeon).Single().GetProperty("itemsJson").EnumerateArray()
            .ToDictionary(i => i.GetProperty("title").GetString()!, i => i.GetProperty("content").GetString()!);
        Assert.Equal(["Lunes a viernes", "Sábados y domingos"], horario.Keys);
        Assert.StartsWith("Atención de 8:00 a. m. a 6:00 p. m.", horario["Lunes a viernes"], StringComparison.Ordinal);
        Assert.StartsWith("Sin atención", horario["Sábados y domingos"], StringComparison.Ordinal);
        Assert.DoesNotContain("festivo", string.Join('\n', horario.Keys.Concat(horario.Values)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void La_agenda_del_personal_es_el_titulo_de_su_pagina()
        => Assert.Equal("1", DelTipo(Agenda, BloqueDeLaAgenda).Single().GetProperty("esTituloDeLaPagina").GetString());
}
