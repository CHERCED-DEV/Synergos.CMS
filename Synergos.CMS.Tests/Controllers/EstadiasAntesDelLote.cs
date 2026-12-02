using Synergos.CMS.Application.Services.Impl;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Tests.Controllers;

/// <summary>
/// La real entre el despliegue y el lote de contenido del release (D-REL-2): el código ya trae GTS, CPR y ZNT, pero las
/// estadías del editor todavía declaran sus códigos de antes (Getsemaní STD, Bocagrande FAM, Ciprés DLX, Zona T STE).
/// </summary>
internal sealed class EstadiasAntesDelLote : IStayContentProvider
{
    private static readonly Dictionary<string, string[]> Codigos = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctg-getsemani"] = ["STD"],
        ["ctg-bocagrande"] = ["FAM"],
        ["med-provenza"] = ["DLX"],
        ["bog-zonat"] = ["STE"],
        ["eje-salento"] = [],
        ["eje-filandia"] = [],
    };

    private readonly StubStayContentProvider _muestra = new();

    public async Task<StayDetail?> GetStayAsync(string stayRef, CancellationToken cancellationToken = default)
    {
        foreach (var (id, codigos) in Codigos)
        {
            if (string.Equals(id, stayRef, StringComparison.OrdinalIgnoreCase)
                || codigos.Contains(stayRef, StringComparer.OrdinalIgnoreCase))
            {
                return (await _muestra.GetStayAsync(id, cancellationToken))! with { RoomTypeCodes = codigos };
            }
        }
        return null;
    }
}
