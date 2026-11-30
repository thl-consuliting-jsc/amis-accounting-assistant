using System.Text.Json;
using System.Text.Json.Serialization;

namespace FdiPostgresConnector.Models;

public class ConnectorConfig
{
    [JsonPropertyName("host")]
    public string Host { get; set; } = "127.0.0.1";

    [JsonPropertyName("port")]
    public int Port { get; set; } = 54331;

    [JsonPropertyName("database")]
    public string Database { get; set; } = "postgres";

    [JsonPropertyName("username")]
    public string Username { get; set; } = "postgres";

    [JsonPropertyName("password")]
    public string Password { get; set; } = "y2NrzEWOvsGnhNxa";

    [JsonPropertyName("amisServerUrl")]
    public string AmisServerUrl { get; set; } = "http://103.107.183.86:9093";

    [JsonPropertyName("webPort")]
    public int WebPort { get; set; } = 5050;

    [JsonPropertyName("machineName")]
    public string MachineName { get; set; } = "May_A_Server";
}

public static class ConfigStore
{
    private static readonly string ConfigPath = Path.Combine(AppContext.BaseDirectory, "config.json");
    private static readonly string ProjectConfigPath = Path.Combine(Directory.GetCurrentDirectory(), "config.json");
    private static readonly object _lock = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string ResolvePath()
    {
        if (File.Exists(ProjectConfigPath)) return ProjectConfigPath;
        return ConfigPath;
    }

    public static ConnectorConfig Load()
    {
        lock (_lock)
        {
            var path = ResolvePath();
            if (!File.Exists(path))
            {
                var def = new ConnectorConfig();
                Save(def);
                return def;
            }
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<ConnectorConfig>(json) ?? new ConnectorConfig();
        }
    }

    public static void Save(ConnectorConfig cfg)
    {
        lock (_lock)
        {
            var json = JsonSerializer.Serialize(cfg, JsonOptions);
            File.WriteAllText(ResolvePath(), json);
        }
    }
}
