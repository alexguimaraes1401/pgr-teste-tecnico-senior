using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CrDigital.Api.Contracts;

public sealed record PageEnvelope<T>(IReadOnlyList<T> Items, string? NextCursor, bool HasMore);

public readonly record struct PageRequest(int PageSize, string? Cursor)
{
    public const int DefaultPageSize = 50;
    public const int MaximumPageSize = 200;

    public static bool TryCreate(int? pageSize, string? cursor, out PageRequest request)
    {
        var size = pageSize ?? DefaultPageSize;
        if (size is < 1 or > MaximumPageSize || (cursor?.Length ?? 0) > 512)
        {
            request = default;
            return false;
        }

        request = new PageRequest(size, string.IsNullOrWhiteSpace(cursor) ? null : cursor);
        return true;
    }
}

public static class CursorCodec
{
    public static string Fingerprint(params object?[] filters)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(filters);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public static string EncodeId(long id, string fingerprint) => Encode($"{id}|{fingerprint}");

    public static bool TryDecodeId(string? cursor, string fingerprint, out long id)
    {
        id = 0;
        if (!TryDecode(cursor, out var value))
        {
            return false;
        }

        var parts = value.Split('|', 2);
        return parts.Length == 2 &&
               long.TryParse(parts[0], out id) &&
               id > 0 &&
               string.Equals(parts[1], fingerprint, StringComparison.Ordinal);
    }

    public static string EncodeSnapshot(DateOnly period, long id, string fingerprint) =>
        Encode($"{period:yyyy-MM-dd}|{id}|{fingerprint}");

    public static bool TryDecodeSnapshot(string? cursor, string fingerprint, out DateOnly period, out long id)
    {
        period = default;
        id = 0;
        if (!TryDecode(cursor, out var value))
        {
            return false;
        }

        var parts = value.Split('|', 3);
        return parts.Length == 3 &&
               DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", out period) &&
               long.TryParse(parts[1], out id) &&
               id > 0 &&
               string.Equals(parts[2], fingerprint, StringComparison.Ordinal);
    }

    private static string Encode(string value) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static bool TryDecode(string? cursor, out string value)
    {
        value = string.Empty;
        if (string.IsNullOrWhiteSpace(cursor) || cursor.Length > 512)
        {
            return false;
        }

        try
        {
            var normalized = cursor.Replace('-', '+').Replace('_', '/');
            normalized = normalized.PadRight(normalized.Length + ((4 - normalized.Length % 4) % 4), '=');
            value = Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}