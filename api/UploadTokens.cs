using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

sealed record UploadToken(string Guild, string Id, string CharacterName, string Realm);

interface IUploadTokens
{
    Task Add(UploadToken owner, string hash);
    Task<UploadToken?> Find(string hash);
    Task<string[]> Owners(string guild);
}

sealed class MemoryUploadTokens : IUploadTokens
{
    readonly ConcurrentDictionary<string, UploadToken> tokens = new();

    public Task Add(UploadToken owner, string hash)
    {
        if (!tokens.TryAdd(hash, owner)) throw new InvalidOperationException("Duplicate token.");
        return Task.CompletedTask;
    }

    public Task<UploadToken?> Find(string hash) => Task.FromResult(tokens.GetValueOrDefault(hash));
    public Task<string[]> Owners(string guild) => Task.FromResult(tokens.Values.Where(token => token.Guild == guild)
        .Select(token => token.Id).ToArray());
}

sealed class PostgresUploadTokens(NpgsqlDataSource source) : IUploadTokens
{
    public async Task Initialize()
    {
        await using var command = source.CreateCommand("""
            CREATE TABLE IF NOT EXISTS forever_pool_upload_tokens (
                token_hash text PRIMARY KEY, guild text NOT NULL, owner_id text NOT NULL,
                character_name text NOT NULL, realm text NOT NULL,
                created_at timestamptz NOT NULL DEFAULT now(), UNIQUE (guild, owner_id)
            )
            """);
        await command.ExecuteNonQueryAsync();
    }

    public async Task Add(UploadToken owner, string hash)
    {
        await using var command = source.CreateCommand("""
            INSERT INTO forever_pool_upload_tokens (token_hash,guild,owner_id,character_name,realm)
            VALUES ($1,$2,$3,$4,$5)
            """);
        foreach (var value in new[] { hash, owner.Guild, owner.Id, owner.CharacterName, owner.Realm })
            command.Parameters.AddWithValue(value);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<UploadToken?> Find(string hash)
    {
        await using var command = source.CreateCommand("""
            SELECT guild,owner_id,character_name,realm FROM forever_pool_upload_tokens WHERE token_hash=$1
            """);
        command.Parameters.AddWithValue(hash);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)) : null;
    }

    public async Task<string[]> Owners(string guild)
    {
        await using var command = source.CreateCommand("SELECT owner_id FROM forever_pool_upload_tokens WHERE guild=$1");
        command.Parameters.AddWithValue(guild);
        await using var reader = await command.ExecuteReaderAsync();
        var ids = new List<string>();
        while (await reader.ReadAsync()) ids.Add(reader.GetString(0));
        return ids.ToArray();
    }
}

static class UploadTokenHash
{
    public static string Compute(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
