using System.Net;
using System.Text;
using System.Text.Json;

// A stand-in for LM Studio / any OpenAI-compatible server, for testing summaries, translation and «ask» without a real model.
// Usage: MockLlm [port] ; MOCK_BREAK_FIRST=1 makes the first translation answer one item short, to exercise the retry by halves.
var port = args.Length > 0 ? args[0] : "8803";
var breakFirst = Environment.GetEnvironmentVariable("MOCK_BREAK_FIRST") == "1";
var translations = 0;
var listener = new HttpListener();
listener.Prefixes.Add($"http://127.0.0.1:{port}/");
listener.Start();
Console.Error.WriteLine($"MockLlm en http://127.0.0.1:{port}/v1");

while (true)
{
    var context = await listener.GetContextAsync();
    var path = context.Request.Url.AbsolutePath;
    string json;
    if (path.EndsWith("/models")) json = JsonSerializer.Serialize(new { data = new[] { new { id = "mock-model" }, new { id = "text-embedding-mock" } } });
    else
    {
        using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
        using var body = JsonDocument.Parse(await reader.ReadToEndAsync());
        var messages = body.RootElement.GetProperty("messages").EnumerateArray().ToList();
        var system = string.Join("\n", messages.Where(m => m.GetProperty("role").GetString() == "system").Select(m => m.GetProperty("content").GetString()));
        var user = string.Join("\n", messages.Where(m => m.GetProperty("role").GetString() == "user").Select(m => m.GetProperty("content").GetString()));

        string answer;
        if (user.Contains("FRAGMENTOS:"))
        {
            var from = user.IndexOf("FRAGMENTOS:", StringComparison.Ordinal) + "FRAGMENTOS:".Length;
            var items = JsonSerializer.Deserialize<List<string>>(user.Substring(from).Trim());
            var translated = items.Select(s => "ES: " + s).ToList();
            if (breakFirst && ++translations == 1 && translated.Count > 1) translated.RemoveAt(translated.Count - 1);
            answer = JsonSerializer.Serialize(translated, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            Console.Error.WriteLine($"traducción: {items.Count} fragmentos -> {translated.Count}");
        }
        else if (user.Contains("grupos")) { answer = "{\"grupos\":[[\"fianza\",\"deposito\",\"garantia\"],[\"alquiler\",\"arrendamiento\"]]}"; Console.Error.WriteLine("términos de búsqueda"); }
        else if (system.Contains("resume artículos")) { answer = "# Resumen simulado\n\nUna frase que resume el texto.\n\n## Resumen detallado\n\n- Punto uno\n- Punto dos"; Console.Error.WriteLine("resumen"); }
        else if (system.Contains("responde preguntas")) { answer = "La fianza es de dos meses de renta [1]."; Console.Error.WriteLine("respuesta a una pregunta (extractos: " + user.Split("---").Length + ")"); }
        else { answer = "hola"; Console.Error.WriteLine("otra petición"); }

        json = JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content = answer } } } });
    }
    var bytes = Encoding.UTF8.GetBytes(json);
    context.Response.ContentType = "application/json";
    context.Response.OutputStream.Write(bytes);
    context.Response.Close();
}
