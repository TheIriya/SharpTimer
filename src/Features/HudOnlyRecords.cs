using System.Data.Common;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;

namespace SharpTimer;

public partial class SharpTimer
{
    private readonly HashSet<string> _hudOnlyRecordRefreshPending = [];
    private readonly HashSet<string> _hudOnlyRecordRefreshComplete = [];
    private readonly Dictionary<string, DateTime> _hudOnlyRecordRetryAfter = new(StringComparer.Ordinal);
    private int _hudOnlyRecordGeneration;
    private bool _hudOnlyDatabaseProfileCaptured;
    private DatabaseType _hudOnlyDatabaseType;
    private string? _hudOnlyDatabaseConnectionString;
    private bool _hudOnlyUseDatabase;

    private readonly record struct HudOnlyDatabaseRow(string SteamId, string PlayerName, int TimerTicks);
    private readonly record struct HudOnlyRecordResult(
        IReadOnlyList<HudOnlyDatabaseRow> Rows, bool Loaded, string Error);

    private readonly record struct HudOnlyDatabaseProfile(
        DatabaseType Type, string? ConnectionString, bool UseDatabase, bool AllowJsonFallback);

    private void RefreshHudOnlyRecords(CCSPlayerController player, PlayerTimerInfo timer)
    {
        if (IsEnabled || hudMode == 0 || !player.IsValid || player.IsBot || player.IsHLTV) return;

        string map = currentMapName ?? Server.MapName;
        string steamId = player.SteamID.ToString();
        string mode = timer.Mode;
        int style = timer.currentStyle;
        int slot = player.Slot;
        int userId = player.UserId ?? -1;
        nint playerHandle = player.Handle;
        string key = $"{slot}|{steamId}|{map}|{style}|{mode}";

        if (_hudOnlyRecordRefreshComplete.Contains(key) || !_hudOnlyRecordRefreshPending.Add(key)) return;
        if (_hudOnlyRecordRetryAfter.TryGetValue(key, out DateTime retryAfter) && retryAfter > DateTime.UtcNow)
        {
            _hudOnlyRecordRefreshPending.Remove(key);
            return;
        }

        var profile = CaptureHudOnlyDatabaseProfile();
        int generation = _hudOnlyRecordGeneration;

        _ = Task.Run(async () =>
        {
            HudOnlyRecordResult result;
            try
            {
                result = await LoadHudOnlyRecordRows(profile, map, style, mode);
            }
            catch (Exception ex)
            {
                result = new HudOnlyRecordResult([], false, ex.Message);
            }

            try
            {
                Server.NextFrame(() =>
                {
                    if (generation != _hudOnlyRecordGeneration) return;
                    _hudOnlyRecordRefreshPending.Remove(key);

                    if (IsEnabled || hudMode == 0 || currentMapName != map || !playerTimers.TryGetValue(slot, out var currentTimer) ||
                        !ReferenceEquals(currentTimer, timer)) return;

                    var currentPlayer = Utilities.GetPlayers().FirstOrDefault(candidate =>
                        candidate.IsValid && candidate.Slot == slot && (candidate.UserId ?? -1) == userId &&
                        candidate.Handle == playerHandle);
                    if (currentPlayer == null) return;

                    if (!result.Loaded)
                    {
                        _hudOnlyRecordRetryAfter[key] = DateTime.UtcNow.AddSeconds(15);
                        if (!string.IsNullOrWhiteSpace(result.Error))
                            Utils.LogError($"Could not load HUD records for {map}: {result.Error}");
                        return;
                    }

                    ApplyHudOnlyRecordResult(currentTimer, result.Rows, steamId, map, style, mode);
                    _hudOnlyRecordRefreshComplete.Add(key);
                    _hudOnlyRecordRetryAfter.Remove(key);
                });
            }
            catch (Exception ex)
            {
                Utils.LogError($"Could not schedule HUD record update for {map}: {ex.Message}");
            }
        });
    }

    private void ResetHudOnlyRecordRefresh()
    {
        _hudOnlyRecordGeneration++;
        _hudOnlyRecordRefreshPending.Clear();
        _hudOnlyRecordRefreshComplete.Clear();
        _hudOnlyRecordRetryAfter.Clear();
    }

    private HudOnlyDatabaseProfile CaptureHudOnlyDatabaseProfile()
    {
        if (_hudOnlyDatabaseProfileCaptured)
            return new HudOnlyDatabaseProfile(_hudOnlyDatabaseType, _hudOnlyDatabaseConnectionString,
                _hudOnlyUseDatabase, !ignoreJSON);

        DatabaseType previousType = dbType;
        string? previousPath = dbPath;
        try
        {
            _hudOnlyDatabaseType = useMySQL
                ? DatabaseType.MySQL
                : usePostgres ? DatabaseType.PostgreSQL : DatabaseType.SQLite;

            string configPath;
            if (_hudOnlyDatabaseType == DatabaseType.MySQL)
                configPath = Path.Join(gameDir, "csgo", "cfg", "SharpTimer", "mysqlConfig.json");
            else if (_hudOnlyDatabaseType == DatabaseType.PostgreSQL)
                configPath = Path.Join(gameDir, "csgo", "cfg", "SharpTimer", "postgresConfig.json");
            else
                configPath = Path.Join(gameDir, "csgo", "cfg", "SharpTimer", "database.db");

            dbType = _hudOnlyDatabaseType;
            dbPath = configPath;
            bool databaseExists = File.Exists(configPath);
            _hudOnlyUseDatabase = databaseExists || ignoreJSON;
            if (_hudOnlyUseDatabase)
                _hudOnlyDatabaseConnectionString = GetConnectionStringOnMainThread();
        }
        catch (Exception ex)
        {
            Utils.LogError($"Could not prepare read-only HUD database access: {ex.Message}");
            _hudOnlyUseDatabase = false;
        }
        finally
        {
            dbType = previousType;
            dbPath = previousPath;
        }

        _hudOnlyDatabaseProfileCaptured = true;
        return new HudOnlyDatabaseProfile(_hudOnlyDatabaseType, _hudOnlyDatabaseConnectionString,
            _hudOnlyUseDatabase, !ignoreJSON);
    }

    private async Task<HudOnlyRecordResult> LoadHudOnlyRecordRows(
        HudOnlyDatabaseProfile profile, string map, int style, string mode)
    {
        if (profile.UseDatabase && !string.IsNullOrWhiteSpace(profile.ConnectionString))
        {
            try
            {
                var rows = await ReadHudOnlyRowsFromDatabase(profile, map, style, mode);
                if (rows.Count > 0 || !profile.AllowJsonFallback)
                    return new HudOnlyRecordResult(rows, true, "");
            }
            catch (Exception ex)
            {
                if (!profile.AllowJsonFallback) return new HudOnlyRecordResult([], false, ex.Message);
            }
        }

        if (!profile.AllowJsonFallback)
            return new HudOnlyRecordResult([], false, "No configured HUD record source is available.");

        try
        {
            var rows = await ReadHudOnlyRowsFromJson(map, style, mode);
            return new HudOnlyRecordResult(rows, true, "");
        }
        catch (Exception ex)
        {
            return new HudOnlyRecordResult([], false, ex.Message);
        }
    }

    private async Task<IReadOnlyList<HudOnlyDatabaseRow>> ReadHudOnlyRowsFromDatabase(
        HudOnlyDatabaseProfile profile, string map, int style, string mode)
    {
        DbConnection connection;
        if (profile.Type == DatabaseType.MySQL)
            connection = new MySqlConnection(profile.ConnectionString);
        else if (profile.Type == DatabaseType.PostgreSQL)
            connection = new NpgsqlConnection(profile.ConnectionString);
        else
        {
            var sqlite = new SqliteConnectionStringBuilder(profile.ConnectionString)
            {
                Mode = SqliteOpenMode.ReadOnly
            };
            connection = new SqliteConnection(sqlite.ToString());
        }

        await using (connection)
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = profile.Type == DatabaseType.PostgreSQL
                ? "SELECT \"SteamID\", \"PlayerName\", \"TimerTicks\" FROM \"PlayerRecords\" WHERE \"MapName\" = @MapName AND \"Style\" = @Style AND \"Mode\" = @Mode ORDER BY \"TimerTicks\" ASC"
                : "SELECT SteamID, PlayerName, TimerTicks FROM PlayerRecords WHERE MapName = @MapName AND Style = @Style AND Mode = @Mode ORDER BY TimerTicks ASC";
            AddHudOnlyParameter(command, "@MapName", map);
            AddHudOnlyParameter(command, "@Style", style);
            AddHudOnlyParameter(command, "@Mode", mode);

            var rows = new List<HudOnlyDatabaseRow>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                string id = reader.IsDBNull(0) ? "" : Convert.ToString(reader.GetValue(0)) ?? "";
                string name = reader.IsDBNull(1) ? "Unknown" : Convert.ToString(reader.GetValue(1)) ?? "Unknown";
                int ticks = reader.IsDBNull(2) ? 0 : Convert.ToInt32(reader.GetValue(2));
                if (ticks > 0) rows.Add(new HudOnlyDatabaseRow(id, name, ticks));
            }

            return rows;
        }
    }

    private static void AddHudOnlyParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private async Task<IReadOnlyList<HudOnlyDatabaseRow>> ReadHudOnlyRowsFromJson(
        string map, int style, string mode)
    {
        if (style != 0 || !string.Equals(mode, GetModeName(Mode.Standard), StringComparison.OrdinalIgnoreCase))
            return [];

        string path = Path.Join(gameDir, "csgo", "cfg", "SharpTimer", "PlayerRecords", $"{map}.json");
        if (!File.Exists(path)) return [];

        await using var stream = File.OpenRead(path);
        using var document = await JsonDocument.ParseAsync(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return [];

        var rows = new List<HudOnlyDatabaseRow>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object ||
                !TryGetPropertyIgnoreCase(property.Value, "TimerTicks", out var ticksValue) ||
                !ticksValue.TryGetInt32(out int ticks) || ticks <= 0) continue;

            string name = TryGetPropertyIgnoreCase(property.Value, "PlayerName", out var nameValue)
                ? nameValue.GetString() ?? "Unknown"
                : "Unknown";
            rows.Add(new HudOnlyDatabaseRow(property.Name, name, ticks));
        }

        return rows.OrderBy(row => row.TimerTicks).ToArray();
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }

        value = default;
        return false;
    }

    private void ApplyHudOnlyRecordResult(PlayerTimerInfo timer, IReadOnlyList<HudOnlyDatabaseRow> rows,
        string steamId, string map, int style, string mode)
    {
        var ordered = rows.OrderBy(row => row.TimerTicks).ToArray();
        var serverRecord = ordered.FirstOrDefault();
        var personalBest = ordered.FirstOrDefault(row =>
            string.Equals(row.SteamId, steamId, StringComparison.OrdinalIgnoreCase));

        timer.CachedPBTicks = personalBest.TimerTicks;
        timer.CachedPB = personalBest.TimerTicks > 0 ? $" {Utils.FormatTime(personalBest.TimerTicks)}" : "";
        timer.CachedMapPlacement = personalBest.TimerTicks > 0
            ? $"{ordered.Count(row => row.TimerTicks < personalBest.TimerTicks) + 1}/{ordered.Length}"
            : UnrankedTitle;

        string serverRecordTime = serverRecord.TimerTicks > 0 ? Utils.FormatTime(serverRecord.TimerTicks) : "";
        _hudServerRecordCache[$"{map}|0|{style}|{mode}"] = (
            serverRecord.TimerTicks > 0 ? serverRecord.PlayerName : "",
            serverRecordTime,
            ordered.Length,
            serverRecord.TimerTicks);
    }
}
