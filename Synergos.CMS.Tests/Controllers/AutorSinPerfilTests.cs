using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;
using Synergos.CMS.Web.Controllers;

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// La tarjeta de una publicación enlaza el perfil de quien la firma, y el instructor que firma una lección no tiene
/// ninguno: el enlace llevaba a un perfil que contestaba 404 (D-VERT-2.4c). El autor dice si tiene perfil, con la misma
/// regla con que la red lo encuentra.
/// </summary>
public sealed class AutorSinPerfilTests
{
    [Fact]
    public async Task La_leccion_de_un_instructor_dice_que_su_autor_no_tiene_perfil_y_la_red_dice_que_si()
    {
        var graph = new StubSocialGraphService();
        var reactions = new StubReactionService();
        var stream = new StubContentStream(graph, reactions);
        var leccion = await stream.CreateAsync(new NewContentItem(
            AuthorId: "ins-elena-restrepo", Body: "¿Por qué arquitectura limpia?", MediaUrl: null, Kind: AutoresDeLasLecciones.TipoDeLaLeccion));
        var c = new BlogsController(
            stream, graph, reactions, new StubSocialProfileProjection(), new SinComentarios(), new StubMessagingService(),
            new StubUserCollection(), new StubNotificationFeed(graph, reactions), Substitute.For<IMemberAccessGate>(),
            IdentidadDePrueba.Con());

        var posts = Wire(await c.Feed(null, null, null, CancellationToken.None)).GetProperty("posts").EnumerateArray().ToList();

        var deLaLeccion = posts.Single(p => p.GetProperty("id").GetString() == leccion.Id).GetProperty("author");
        Assert.False(deLaLeccion.GetProperty("hasProfile").GetBoolean());
        Assert.IsType<NotFoundObjectResult>(await c.Profile(deLaLeccion.GetProperty("handle").GetString()!, CancellationToken.None));

        var deLaRed = posts.First(p => p.GetProperty("id").GetString() != leccion.Id).GetProperty("author");
        Assert.True(deLaRed.GetProperty("hasProfile").GetBoolean());
        Assert.IsType<OkObjectResult>(await c.Profile(deLaRed.GetProperty("handle").GetString()!, CancellationToken.None));
    }

    private static JsonElement Wire(IActionResult result)
        => JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(result).Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private sealed class SinComentarios : ICommentReader
    {
        public IReadOnlyList<Comment> GetApprovedForNode(int nodeId) => Array.Empty<Comment>();
    }
}
