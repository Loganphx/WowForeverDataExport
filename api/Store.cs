using System.Text.Json;
using Npgsql;

interface IStore
{
    Task<T> Access<T>(Character character, bool write, Func<CharacterState, T> action);
}

sealed class MemoryStore : IStore
{
    readonly object gate = new();
    readonly Dictionary<(string Guild, string Id), CharacterState> states = new();

    public Task<T> Access<T>(Character character, bool write, Func<CharacterState, T> action)
    {
        lock (gate)
        {
            if (!states.TryGetValue((character.Guild, character.Id), out var state))
            {
                state = new();
                if (write) states.Add((character.Guild, character.Id), state);
            }
            return Task.FromResult(action(state));
        }
    }
}

sealed class PostgresStore(NpgsqlDataSource source) : IStore
{
    public async Task Initialize()
    {
        await using var command = source.CreateCommand("""
            CREATE TABLE IF NOT EXISTS forever_pool_state (
                guild text NOT NULL, character_id text NOT NULL,
                state jsonb NOT NULL, PRIMARY KEY (guild, character_id)
            )
            """);
        await command.ExecuteNonQueryAsync();
    }

    public async Task<T> Access<T>(Character character, bool write, Func<CharacterState, T> action)
    {
        await using var connection = await source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        if (write)
        {
            await using var insert = Command("""
                INSERT INTO forever_pool_state VALUES ($1, $2, '{}'::jsonb)
                ON CONFLICT DO NOTHING
                """);
            await insert.ExecuteNonQueryAsync();
        }

        await using var select = Command(
            "SELECT state::text FROM forever_pool_state WHERE guild=$1 AND character_id=$2" +
            (write ? " FOR UPDATE" : ""));
        var json = (string?)await select.ExecuteScalarAsync();
        var state = json is null ? new CharacterState() :
            JsonSerializer.Deserialize<CharacterState>(json, Contract.Json)!;
        var result = action(state);

        if (write)
        {
            await using var update = Command("""
                UPDATE forever_pool_state SET state=$3::jsonb WHERE guild=$1 AND character_id=$2
                """);
            update.Parameters.AddWithValue(JsonSerializer.Serialize(state, Contract.Json));
            await update.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
        return result;

        NpgsqlCommand Command(string sql)
        {
            var command = new NpgsqlCommand(sql, connection, transaction);
            command.Parameters.AddWithValue(character.Guild);
            command.Parameters.AddWithValue(character.Id);
            return command;
        }
    }
}

sealed class LocalFileStore(string folder) : IStore
{
    readonly object gate = new();

    public Task<T> Access<T>(Character character, bool write, Func<CharacterState, T> action)
    {
        lock (gate)
        {
            var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(character.Guild + "\0" + character.Id)));
            var path = Path.Combine(folder, key + ".json");
            var state = File.Exists(path)
                ? JsonSerializer.Deserialize<CharacterState>(File.ReadAllText(path), Contract.Json)!
                : new CharacterState();
            var result = action(state);
            if (write)
            {
                Directory.CreateDirectory(folder);
                var temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(state, Contract.Json));
                File.Move(temp, path, true);
            }
            return Task.FromResult(result);
        }
    }
}
