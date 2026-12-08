using System.Collections.Concurrent;
using Npgsql;

interface ICharacterDirectory
{
    Task Add(Character character);
    Task<Character[]> List(string guild);
}

sealed class MemoryCharacterDirectory : ICharacterDirectory
{
    readonly ConcurrentDictionary<(string Guild, string Id), Character> characters = new();

    public Task Add(Character character)
    {
        characters.TryAdd((character.Guild, character.Id), character);
        return Task.CompletedTask;
    }

    public Task<Character[]> List(string guild) =>
        Task.FromResult(characters.Values.Where(c => c.Guild == guild).ToArray());
}

sealed class PostgresCharacterDirectory(NpgsqlDataSource source) : ICharacterDirectory
{
    public async Task Initialize()
    {
        await using var command = source.CreateCommand("""
            CREATE TABLE IF NOT EXISTS forever_pool_characters (
                guild text NOT NULL, id text NOT NULL, owner_id text NOT NULL,
                name text NOT NULL, realm text NOT NULL,
                PRIMARY KEY (guild, id)
            )
            """);
        await command.ExecuteNonQueryAsync();
    }

    public async Task Add(Character character)
    {
        await using var command = source.CreateCommand("""
            INSERT INTO forever_pool_characters (guild,id,owner_id,name,realm)
            VALUES ($1,$2,$3,$4,$5) ON CONFLICT (guild,id) DO NOTHING
            """);
        foreach (var value in new[] {character.Guild, character.Id, character.Owner, character.Name, character.Realm})
            command.Parameters.AddWithValue(value);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<Character[]> List(string guild)
    {
        await using var command = source.CreateCommand("""
            SELECT guild,id,owner_id,name,realm FROM forever_pool_characters WHERE guild=$1
            """);
        command.Parameters.AddWithValue(guild);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<Character>();
        while (await reader.ReadAsync())
            result.Add(new(guild, reader.GetString(2), reader.GetString(1), reader.GetString(3), reader.GetString(4)));
        return result.ToArray();
    }
}
