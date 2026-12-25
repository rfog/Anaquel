using Anaquel.Ai;

namespace Anaquel.Feeds;

/// <param name="Markdown">The finished document, or null when it could not be made (then <see cref="Status"/> says why).</param>
public sealed class FeedSummaryOutcome
{
    public FeedSummaryOutcome(string markdown, string status) { Markdown = markdown; Status = status; }
    public string Markdown { get; }
    public string Status { get; }
}

/// <summary>Summarises a feed entry with the model given. The client, model and prompt come from the app's AI settings.</summary>
public static class FeedSummarizer
{
    // Room left in a request for the instructions and the model's answer.
    const int PromptOverheadChars = 3_000;

    public static async Task<FeedSummaryOutcome> GenerateAsync(
        ILlmClient client, string model, string template, double temperature, string languageName, FeedEntry entry,
        CancellationToken ct, Action<string> progress = null)
    {
        try
        {
            var text = FeedSummaryPrompt.ToPlainText(entry.ContentHtml);
            if (text.Length < 200)
                return new FeedSummaryOutcome(null, "Hay muy poco texto para resumir. Descarga antes el artículo completo.");

            var budget = Math.Max(4_000, client.MaxInputChars - PromptOverheadChars - (template?.Length ?? FeedSummaryPrompt.Default.Length));
            var note = "";
            if (text.Length > budget)
            {
                text = text.Substring(0, budget);
                note = " El artículo es muy largo: se ha resumido solo su principio (" + budget.ToString("N0") + " caracteres).";
            }

            progress?.Invoke("Generando el resumen con " + client.DisplayName + " (" + model + ")…");
            var system = "Eres un redactor experto que resume artículos en " + languageName + ". " +
                         "Eres fiel al texto: no inventas datos, nombres ni cifras que no estén en él.";
            var answer = await client.CompleteAsync(system, FeedSummaryPrompt.Render(template, entry, text, languageName), model, temperature, ct);
            return new FeedSummaryOutcome(FeedSummaryPrompt.BuildDocument(answer, entry, client.DisplayName, LlmModels.Used(client, model)), "Resumen listo." + note);
        }
        catch (LlmException ex)
        {
            return new FeedSummaryOutcome(null, "Error de la IA: " + ex.Message);
        }
    }
}
