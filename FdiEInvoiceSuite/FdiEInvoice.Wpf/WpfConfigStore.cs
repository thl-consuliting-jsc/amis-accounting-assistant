using System;
using System.IO;
using System.Text.Json;
using FdiEInvoice.Core.Models;

namespace FdiEInvoice.Wpf
{
    public class WpfAppConfig
    {
        public string StorageMode { get; set; } = "LOCAL"; // LOCAL | POSTGRES

        public PostgresConfig Postgres { get; set; } = new()
        {
            Host = "127.0.0.1",
            Port = 5432,
            Database = "amis_einvoice_fdi",
            Username = "postgres",
            Password = ""
        };

        public PostgresConfig FdiReferencePostgres { get; set; } = new()
        {
            Host = "127.0.0.1",
            Port = 54331,
            Database = "postgres",
            Username = "postgres",
            Password = ""
        };

        public System.Collections.Generic.List<string> LastSyncSelectedTaxCodes { get; set; } = new();
        public int LastSyncParallelism { get; set; } = 5;
    }

    public static class WpfConfigStore
    {
        private static readonly string ConfigPath = Path.Combine(AppContext.BaseDirectory, "wpf_config.json");
        private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

        public static WpfAppConfig Load()
        {
            if (!File.Exists(ConfigPath))
            {
                var def = new WpfAppConfig();
                if (PortableOneFileAssets.IsPackaged)
                {
                    def.StorageMode = "POSTGRES";
                    def.Postgres.Port = 55432;
                }
                Save(def);
                return def;
            }
            try
            {
                return JsonSerializer.Deserialize<WpfAppConfig>(File.ReadAllText(ConfigPath)) ?? new WpfAppConfig();
            }
            catch
            {
                return new WpfAppConfig();
            }
        }

        public static void Save(WpfAppConfig cfg)
        {
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(cfg, Opts));
        }
    }
}
