using Npgsql;

static class ManagedDatabase
{
    public static string? ConnectionString(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("postgresql" or "postgres") || string.IsNullOrWhiteSpace(uri.Host) ||
            uri.AbsolutePath.Length <= 1 || !uri.UserInfo.Contains(':'))
            throw new InvalidOperationException("DATABASE_URL must be a PostgreSQL connection URL.");

        var parts = uri.UserInfo.Split(':', 2);
        return new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Username = Uri.UnescapeDataString(parts[0]),
            Password = Uri.UnescapeDataString(parts[1]),
            Database = Uri.UnescapeDataString(uri.AbsolutePath[1..]),
            SslMode = SslMode.Require,
            MaxPoolSize = 20
        }.ConnectionString;
    }
}
