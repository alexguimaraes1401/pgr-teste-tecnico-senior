using Npgsql;

namespace CrDigital.Api.Data;

public static class SqlQuery
{
    public static async Task<List<Dictionary<string, object?>>> ReadAsync(
        NpgsqlDataSource dataSource,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.CommandTimeout = 30;

        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new Dictionary<string, object?>(reader.FieldCount, StringComparer.Ordinal);
            for (var index = 0; index < reader.FieldCount; index++)
            {
                row[reader.GetName(index)] = reader.IsDBNull(index) ? null : Normalize(reader.GetValue(index));
            }
            rows.Add(row);
        }

        return rows;
    }

    public static async Task<bool> IsAvailableAsync(
        NpgsqlDataSource dataSource,
        CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT 1", connection);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public static T Get<T>(this IReadOnlyDictionary<string, object?> row, string key)
    {
        var value = row[key];
        if (value is T typed)
        {
            return typed;
        }

        return (T)Convert.ChangeType(value!, typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static object? Normalize(object value)
    {
        if (value is System.Text.Json.JsonDocument document)
        {
            return document.RootElement.Clone();
        }

        if (value is string json && json.Length > 0 && json[0] is '{' or '[')
        {
            try
            {
                using var jsonDocument = System.Text.Json.JsonDocument.Parse(json);
                return jsonDocument.RootElement.Clone();
            }
            catch (System.Text.Json.JsonException)
            {
            }
        }

        return value;
    }
}