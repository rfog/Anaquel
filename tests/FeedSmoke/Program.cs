using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Anaquel.Ai;
using Anaquel.Feeds;

// Translation against fake models: one that answers garbage (must stop after a few tries) and one that answers properly.
class FakeClient : ILlmClient
{
    public bool Garbage;
    public int Requests;
    public string DisplayName => "Fake";
    public int MaxInputChars => 24000;
    public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });

    public Task<string> CompleteAsync(string system, string prompt, string model, double temperature, CancellationToken ct)
    {
        Requests++;
        if (Garbage) return Task.FromResult("<think>[pensando] voy a traducir</think> Aquí tienes la traducción: no sé qué hacer.");
        var start = prompt.IndexOf('[');
        var end = prompt.LastIndexOf(']');
        var segments = JsonSerializer.Deserialize<string[]>(prompt.Substring(start, end - start + 1));
        return Task.FromResult("<think>[nota]</think>\n```json\n" + JsonSerializer.Serialize(segments.Select(s => "ES:" + s).ToArray()) + "\n```");
    }
}

static class Program
{
    static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--markdown")
        {
            var page = MarkdownView.ToPage("---\ntitulo: x\n---\n# Hola\n\n- uno\n- **dos** <script>alert(1)</script>\n\n[enlace](https://a.b)", "n.md");
            Console.WriteLine(page.Substring(page.IndexOf("<body>")));
            return;
        }
        var paragraphs = string.Concat(Enumerable.Range(1, 40).Select(i =>
            "<p>The planets of the solar system are very different from each other and this is paragraph number " + i + " of the article, which is about the size of the planets.</p>"));
        var entry = new FeedEntry("id", "How many planets could fit in the solar system?", "https://example.com/a", null, null, paragraphs, "Test");

        foreach (var garbage in new[] { true, false })
        {
            var client = new FakeClient { Garbage = garbage };
            var messages = new List<string>();
            var outcome = FeedTranslator.TranslateAsync(client, "fake", null, 0.3, entry, CancellationToken.None, m => messages.Add(m), m => { }).GetAwaiter().GetResult();
            Console.WriteLine((garbage ? "GARBAGE" : "GOOD") + ": requests=" + client.Requests + " translated=" + (outcome.Result != null) + " status=" + outcome.Status);
            Console.WriteLine("  progress: " + string.Join(" | ", messages.Take(3)) + " ... " + messages.Last());
            if (outcome.Result != null) Console.WriteLine("  title: " + outcome.Result.Entry.Title);
        }
    }
}
