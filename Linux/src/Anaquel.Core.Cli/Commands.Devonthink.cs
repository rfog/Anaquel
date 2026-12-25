using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Anaquel.Core.Cli
{
    // DEVONthink of a Mac through its MCP server (the client is the Windows app's Devonthink.cs, linked unchanged). Per computer: the settings live
    // in config.json (never the shared file) under «Devonthink», like the Windows app, and the token in the secret store.
    internal static partial class Commands
    {
        static string MachineConfigFile(Env env) => Path.Combine(env.DataDir, "config.json");

        static JsonObject LoadMachineConfig(Env env)
        {
            try { if (File.Exists(MachineConfigFile(env))) return JsonNode.Parse(File.ReadAllText(MachineConfigFile(env))) as JsonObject ?? new JsonObject(); }
            catch (JsonException) { }
            return new JsonObject();
        }

        static DevonthinkSettings LoadDevonthink(Env env) =>
            LoadMachineConfig(env)["Devonthink"] is JsonNode node ? node.Deserialize<DevonthinkSettings>() ?? new DevonthinkSettings() : new DevonthinkSettings();

        static void SaveDevonthink(Env env, DevonthinkSettings settings)
        {
            var root = LoadMachineConfig(env);
            root["Devonthink"] = JsonSerializer.SerializeToNode(settings);
            var file = MachineConfigFile(env);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var staging = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(staging, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(staging, file, overwrite: true);
        }

        static object DevonthinkItemJson(DevonthinkItem item) => new
        {
            uuid = item.Uuid, name = item.Name, isGroup = item.IsGroup, kind = item.Kind, type = item.Type, details = item.Details, url = item.ItemUrl,
            modified = item.Modified == DateTime.MinValue ? "" : item.Modified.ToString("o"), database = item.DatabaseName, databaseUuid = item.DatabaseUuid, location = item.Location,
        };

        public static async Task<int> DevonthinkAsync(Env env, Options o, CancellationToken ct)
        {
            var sub = o.Words.Count > 0 ? o.Words[0].ToLowerInvariant() : "settings";
            var args = o.Words.Skip(1).ToList();
            var settings = LoadDevonthink(env);
            var secrets = new SecretStore(env);
            const string TokenName = DevonthinkService.TokenSecret;

            if (sub == "settings")
                return PrintJson(new
                {
                    enabled = settings.Enabled, host = settings.Host, port = settings.Port, maxResults = settings.MaxResults,
                    hasToken = !string.IsNullOrEmpty(await secrets.GetAsync(TokenName, ct)),
                    databases = settings.Databases.Select(d => new { name = d.Name, uuid = d.Uuid, rootUuid = d.RootUuid, show = d.Show }).ToArray(),
                });

            if (sub == "set")
            {
                if (args.Count < 2) { Console.Error.WriteLine("Uso: devonthink set enabled|host|port|max VALOR"); return 2; }
                var value = args[1];
                switch (args[0].ToLowerInvariant())
                {
                    case "enabled": settings.Enabled = value == "on" || value == "true" || value == "1"; break;
                    case "host": settings.Host = value.Trim(); break;
                    case "port":
                        if (!int.TryParse(value, out var port) || port < 1 || port > 65535) { Console.Error.WriteLine("Puerto: un número de 1 a 65535."); return 2; }
                        settings.Port = port; break;
                    case "max":
                        if (!int.TryParse(value, out var max) || max < 1) { Console.Error.WriteLine("Máximo: un número ≥ 1."); return 2; }
                        settings.MaxResults = Math.Min(max, 1000); break;
                    default: Console.Error.WriteLine("Clave desconocida."); return 2;
                }
                SaveDevonthink(env, settings);
                Console.WriteLine("Guardado.");
                return 0;
            }

            if (sub == "token")
            {
                // The token comes on the standard input so it never appears in the process list; empty = remove
                var token = (await Console.In.ReadLineAsync())?.Trim() ?? "";
                var where = await secrets.SetAsync(TokenName, token, ct);
                Console.WriteLine(token.Length == 0 ? "Token quitado." : "Token guardado en " + where + ".");
                return 0;
            }

            if (sub == "show")
            {
                if (args.Count < 2) { Console.Error.WriteLine("Uso: devonthink show UUID on|off"); return 2; }
                var db = settings.Databases.FirstOrDefault(d => d.Uuid == args[0]);
                if (db == null) { Console.Error.WriteLine("No conozco esa base (usa «probe»)."); return 2; }
                db.Show = args[1] == "on" || args[1] == "true" || args[1] == "1";
                SaveDevonthink(env, settings);
                Console.WriteLine("Guardado.");
                return 0;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(sub == "probe" ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(1));
            var token2 = await secrets.GetAsync(TokenName, ct);
            try
            {
                switch (sub)
                {
                    case "probe":
                    {
                        var found = await DevonthinkService.ReadDatabasesAsync(settings, token2, timeout.Token);
                        // Keep which ones were hidden
                        foreach (var d in found) d.Show = settings.Databases.FirstOrDefault(old => old.Uuid == d.Uuid)?.Show ?? true;
                        settings.Databases = found;
                        SaveDevonthink(env, settings);
                        return PrintJson(new { databases = found.Select(d => new { name = d.Name, uuid = d.Uuid, rootUuid = d.RootUuid, show = d.Show }).ToArray() });
                    }
                    case "databases":
                    {
                        // The saved list; read it the first time
                        if (settings.Databases.Count == 0)
                        {
                            settings.Databases = await DevonthinkService.ReadDatabasesAsync(settings, token2, timeout.Token);
                            SaveDevonthink(env, settings);
                        }
                        return PrintJson(new { databases = settings.Databases.Where(d => d.Show).Select(d => new { name = d.Name, uuid = d.Uuid, rootUuid = d.RootUuid }).ToArray() });
                    }
                    case "children":
                    {
                        if (args.Count < 1) { Console.Error.WriteLine("Uso: devonthink children UUID_GRUPO"); return 2; }
                        var items = await DevonthinkService.ChildrenAsync(settings, token2, args[0], timeout.Token);
                        return PrintJson(new { items = items.Select(DevonthinkItemJson).ToArray() });
                    }
                    case "search":
                    {
                        if (args.Count < 1) { Console.Error.WriteLine("Uso: devonthink search CONSULTA [--db UUID] [--group UUID]"); return 2; }
                        var result = await DevonthinkService.SearchAsync(settings, token2, string.Join(" ", args), o.Get("db"), o.Get("group"), timeout.Token);
                        return PrintJson(new { total = result.Total, items = result.Items.Select(DevonthinkItemJson).ToArray() });
                    }
                    case "text":
                    {
                        if (args.Count < 1) { Console.Error.WriteLine("Uso: devonthink text UUID"); return 2; }
                        var text = await DevonthinkService.TextAsync(settings, token2, args[0], timeout.Token);
                        if (text == null) { Console.Error.WriteLine("Este registro no tiene texto que mostrar."); return 3; }
                        Console.Out.Write(text);
                        return 0;
                    }
                    default: Console.Error.WriteLine("Subórdenes de «devonthink»: settings, set, token, show, probe, databases, children, search, text."); return 2;
                }
            }
            catch (McpException ex) { Console.Error.WriteLine(ex.Message); return 1; }
            catch (OperationCanceledException) { Console.Error.WriteLine("DEVONthink no respondió a tiempo."); return 1; }
        }
    }
}
