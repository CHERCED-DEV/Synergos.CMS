using System.Security.Cryptography;
using System.Text;
using Synergos.CMS.Interfaces;

namespace Synergos.CMS.Application.Services.Impl;

/// <summary>
/// <see cref="ILlaveDeLaReserva"/> con HMAC-SHA256: <c>RSV-{id}.{hmac-hex}</c>. El mismo esquema de
/// <see cref="HmacTicketSigner"/>, con su propia llave: rotar la de las entradas no invalida los enlaces de las reservas.
/// </summary>
public sealed class HmacLlaveDeLaReserva : ILlaveDeLaReserva
{
    private const string Prefijo = "RSV-";
    private const char Separador = '.';

    private readonly byte[] _llave;

    public HmacLlaveDeLaReserva(byte[] llave)
    {
        if (llave is null || llave.Length == 0)
        {
            throw new ArgumentException(
                "La llave de firma de las reservas es obligatoria: sin ella el enlace de «Mi reserva» sería falsificable.",
                nameof(llave));
        }
        _llave = llave;
    }

    public string Firmar(string reservationId)
    {
        if (string.IsNullOrWhiteSpace(reservationId) || reservationId.Contains(Separador, StringComparison.Ordinal))
        {
            throw new ArgumentException("El id de la reserva no puede ir vacío ni llevar un punto.", nameof(reservationId));
        }
        var contenido = Prefijo + reservationId.Trim();
        return contenido + Separador + Convert.ToHexString(Calcular(contenido)).ToLowerInvariant();
    }

    public string? Abrir(string? llave)
    {
        var texto = llave?.Trim();
        if (string.IsNullOrEmpty(texto))
        {
            return null;
        }

        var separador = texto.LastIndexOf(Separador);
        if (separador <= Prefijo.Length || separador == texto.Length - 1)
        {
            // Sin firma: incluye el id suelto, que es lo que el comprobante enseña.
            return null;
        }

        var contenido = texto[..separador];
        if (!contenido.StartsWith(Prefijo, StringComparison.Ordinal))
        {
            return null;
        }

        byte[] firma;
        try
        {
            firma = Convert.FromHexString(texto[(separador + 1)..]);
        }
        catch (FormatException)
        {
            return null;
        }

        var esperada = Calcular(contenido);
        return firma.Length == esperada.Length && CryptographicOperations.FixedTimeEquals(firma, esperada)
            ? contenido[Prefijo.Length..]
            : null;
    }

    private byte[] Calcular(string contenido) => HMACSHA256.HashData(_llave, Encoding.UTF8.GetBytes(contenido));
}
