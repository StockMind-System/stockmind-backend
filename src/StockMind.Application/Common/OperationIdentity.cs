using System.Security.Cryptography;
using System.Text;

namespace StockMind.Application.Common;

public static class OperationIdentity
{
    public static string Create(string scope, string actor, string? key)
    {
        if (string.IsNullOrWhiteSpace(actor))
            throw new UnauthorizedAccessException("El token no identifica al usuario.");
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || key.Any(char.IsControl))
            throw new ArgumentException("Debe enviar Idempotency-Key de 1 a 128 caracteres sin caracteres de control.");
        return Hash(System.Text.Json.JsonSerializer.Serialize(new[] { scope, actor, key }));
    }

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
