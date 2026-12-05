using System.Data;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using FdiEInvoice.Core.Data;
using FdiEInvoice.Core.Models;
using Npgsql;

// One-time, all-or-nothing move of the WPF snapshot into an empty PostgreSQL database.
// Run with the path to the WPF runtime's wpf_config.json after closing the app.
bool checkOnly = args.Length == 2 && args[1] == "--check";
if ((args.Length != 1 && !checkOnly) || !File.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: FdiEInvoice.Migrate <path-to-wpf_config.json> [--check]");
    return 2;
}

if (!checkOnly && Process.GetProcessesByName("FdiEInvoiceWpf").Length > 0)
{
    Console.Error.WriteLine("Close FdiEInvoiceWpf before migrating so the JSON snapshot cannot change during import.");
    return 2;
}

string configPath = Path.GetFullPath(args[0]);
string appDirectory = Path.GetDirectoryName(configPath)!;
string sourcePath = Path.Combine(appDirectory, "Data", "fdi_local_db.json");
if (!File.Exists(sourcePath))
{
    Console.Error.WriteLine("Local JSON snapshot was not found beside the selected WPF configuration.");
    return 2;
}

string? pendingConfig = null;
try
{
    JsonObject config = JsonNode.Parse(await File.ReadAllTextAsync(configPath))?.AsObject()
        ?? throw new InvalidDataException("Invalid WPF configuration.");
    if (string.Equals(config["StorageMode"]?.GetValue<string>(), "POSTGRES", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("The WPF application already uses PostgreSQL.");

    PostgresConfig target = config["Postgres"]?.Deserialize<PostgresConfig>()
        ?? throw new InvalidDataException("PostgreSQL connection settings are missing.");
    JsonObject snapshot = JsonNode.Parse(await File.ReadAllTextAsync(sourcePath))?.AsObject()
        ?? throw new InvalidDataException("Invalid local JSON snapshot.");

    var batches = new (string JsonName, string Table, JsonArray Rows)[]
    {
        ("Companies", "CompanyAccount", ReadArray(snapshot, "Companies", required: true)),
        ("Invoices", "Invoice", ReadArray(snapshot, "Invoices", required: true)),
        ("Suppliers", "NhaCungCap", ReadArray(snapshot, "Suppliers")),
        ("SyncHistories", "SyncHistory", ReadArray(snapshot, "SyncHistories")),
        ("ToKhaiMains", "ToKhaiMain", ReadArray(snapshot, "ToKhaiMains")),
        ("GiayNopTiens", "GiayNopTien", ReadArray(snapshot, "GiayNopTiens"))
    };
    PrepareInvoiceIds(batches[1].Rows);
    if (checkOnly)
    {
        foreach (var (jsonName, _, rows) in batches)
            Console.WriteLine($"{jsonName}: {rows.Count}");
        Console.WriteLine($"Lines: {Flatten(batches[1].Rows, "Lines").Count}");
        Console.WriteLine($"ThongBao: {Flatten(batches[4].Rows, "ThongBao").Count}");
        Console.WriteLine($"ToKhaiAttachments: {Flatten(batches[4].Rows, "ToKhaiAttachments").Count}");
        Console.WriteLine("Snapshot preflight passed; no data or configuration was changed.");
        return 0;
    }

    // Prepare the config before touching PostgreSQL; publish it only after verification.
    config["StorageMode"] = "POSTGRES";
    pendingConfig = configPath + ".migration.tmp";
    await File.WriteAllTextAsync(pendingConfig, config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    await PostgresSchemaInitializer.EnsureDatabaseAndSchemaAsync(
        target.Host, target.Port, target.Database, target.Username, target.Password);
    var connectionString = new NpgsqlConnectionStringBuilder
    {
        Host = target.Host, Port = target.Port, Database = target.Database,
        Username = target.Username, Password = target.Password, Timeout = 10
    }.ConnectionString;
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var tx = await connection.BeginTransactionAsync(IsolationLevel.Serializable);

    string[] allTables =
    {
        "CompanyAccount", "RelativeInvoiceGroup", "Invoice", "HdHhdVu", "NhaCungCap",
        "SyncHistory", "ToKhaiMain", "ThongBao", "ToKhaiAttachment", "GiayNopTien"
    };
    foreach (string table in allTables)
    {
        int count = await connection.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Quote(table)};", transaction: tx);
        if (count != 0)
            throw new InvalidOperationException($"Target table {table} already contains data. Use an empty PostgreSQL database.");
    }

    string backupPath = sourcePath + ".pre-postgres-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak";
    File.Copy(sourcePath, backupPath, overwrite: false);

    var expected = new Dictionary<string, int>(StringComparer.Ordinal);
    await ImportAsync(connection, tx, batches[0].Table, batches[0].Rows);
    expected["CompanyAccount"] = batches[0].Rows.Count;

    var groupIds = batches[1].Rows
        .Select(row => row?["RelativeInvoiceGroupId"]?.GetValue<string>())
        .Where(id => !string.IsNullOrWhiteSpace(id))
        .Distinct(StringComparer.Ordinal)
        .ToList();
    foreach (string? id in groupIds)
        await connection.ExecuteAsync("INSERT INTO \"RelativeInvoiceGroup\" (\"id\") VALUES (@Id);", new { Id = id }, tx);
    expected["RelativeInvoiceGroup"] = groupIds.Count;

    await ImportAsync(connection, tx, batches[1].Table, batches[1].Rows);
    expected["Invoice"] = batches[1].Rows.Count;
    JsonArray invoiceLines = Flatten(batches[1].Rows, "Lines");
    await ImportAsync(connection, tx, "HdHhdVu", invoiceLines);
    expected["HdHhdVu"] = invoiceLines.Count;

    await ImportAsync(connection, tx, batches[2].Table, batches[2].Rows);
    expected["NhaCungCap"] = batches[2].Rows.Count;
    await ImportAsync(connection, tx, batches[3].Table, batches[3].Rows);
    expected["SyncHistory"] = batches[3].Rows.Count;
    await ImportAsync(connection, tx, batches[4].Table, batches[4].Rows);
    expected["ToKhaiMain"] = batches[4].Rows.Count;
    JsonArray notifications = Flatten(batches[4].Rows, "ThongBao");
    await ImportAsync(connection, tx, "ThongBao", notifications);
    expected["ThongBao"] = notifications.Count;
    JsonArray attachments = Flatten(batches[4].Rows, "ToKhaiAttachments");
    await ImportAsync(connection, tx, "ToKhaiAttachment", attachments);
    expected["ToKhaiAttachment"] = attachments.Count;
    await ImportAsync(connection, tx, batches[5].Table, batches[5].Rows);
    expected["GiayNopTien"] = batches[5].Rows.Count;

    foreach (var (table, sourceCount) in expected)
    {
        int imported = await connection.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {Quote(table)};", transaction: tx);
        if (imported != sourceCount)
            throw new InvalidDataException($"Verification failed for {table}: JSON={sourceCount}, PostgreSQL={imported}.");
        Console.WriteLine($"{table}: {imported}");
    }

    await tx.CommitAsync();
    File.Move(pendingConfig, configPath, overwrite: true);
    pendingConfig = null;
    Console.WriteLine($"Migration complete. JSON backup: {backupPath}");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Migration stopped: {ex.GetType().Name}: {ex.Message}");
    return 1;
}
finally
{
    if (pendingConfig != null && File.Exists(pendingConfig)) File.Delete(pendingConfig);
}

static JsonArray ReadArray(JsonObject snapshot, string name, bool required = false)
{
    if (snapshot[name] is JsonArray array) return array;
    if (required || snapshot.ContainsKey(name))
        throw new InvalidDataException($"JSON snapshot has an invalid {name} section.");
    return new JsonArray();
}

static JsonArray Flatten(JsonArray parents, string childName)
{
    var result = new JsonArray();
    foreach (JsonNode? parent in parents)
        if (parent?[childName] is JsonArray children)
            foreach (JsonNode? child in children)
                result.Add(child?.DeepClone());
    return result;
}

static void PrepareInvoiceIds(JsonArray invoices)
{
    var seen = new HashSet<string>(StringComparer.Ordinal);
    foreach (JsonNode? invoice in invoices)
    {
        if (invoice is not JsonObject obj) throw new InvalidDataException("Invalid invoice in JSON snapshot.");
        string? id = obj["Id"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
        {
            id = Guid.NewGuid().ToString();
            obj["Id"] = id;
            seen.Add(id);
        }
        if (obj["Lines"] is JsonArray lines)
            foreach (JsonNode? line in lines)
            {
                if (line is not JsonObject lineObj) throw new InvalidDataException("Invalid invoice line in JSON snapshot.");
                lineObj["InvoiceId"] = id;
            }
    }
}

static async Task ImportAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string table, JsonArray rows)
{
    if (rows.Count == 0) return;
    var columns = (await connection.QueryAsync<string>(
        "SELECT column_name FROM information_schema.columns WHERE table_schema = 'public' AND table_name = @Table;",
        new { Table = table }, tx)).ToHashSet(StringComparer.Ordinal);
    if (columns.Count == 0) throw new InvalidDataException($"PostgreSQL table {table} is missing.");

    foreach (JsonNode? row in rows)
    {
        if (row is not JsonObject obj) throw new InvalidDataException($"Invalid {table} row in JSON snapshot.");
        var dbObject = new JsonObject();
        foreach (var (name, value) in obj)
        {
            string column = char.ToLowerInvariant(name[0]) + name[1..];
            if (columns.Contains(column) && value != null)
                dbObject[column] = value.DeepClone();
        }
        if (dbObject.Count == 0) throw new InvalidDataException($"No matching columns for {table} row.");
        string columnList = string.Join(", ", dbObject.Select(p => Quote(p.Key)));
        string sql = $"INSERT INTO {Quote(table)} ({columnList}) SELECT {columnList} " +
            $"FROM jsonb_populate_record(NULL::{Quote(table)}, CAST(@Data AS jsonb));";
        await connection.ExecuteAsync(sql, new { Data = dbObject.ToJsonString() }, tx);
    }
}

static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
