using Anaquel.Ai;

namespace Anaquel.Feeds;

/// <param name="Entry">The entry with its title and text in Spanish and the closing note; the images and markup are the original's.</param>
public sealed class FeedTranslation
{
    public FeedTranslation(FeedEntry entry, string language, string provider, int untranslated)
    {
        Entry = entry; Language = language; Provider = provider; Untranslated = untranslated;
    }

    public FeedEntry Entry { get; }
    /// <summary>The detected original language, in Spanish ("inglés").</summary>
    public string Language { get; }
    public string Provider { get; }
    /// <summary>Segments the model could not translate reliably; they stay in the original language.</summary>
    public int Untranslated { get; }
}

/// <param name="Result">Null when nothing was translated (then <see cref="Status"/> says why).</param>
public sealed class FeedTranslationOutcome
{
    public FeedTranslationOutcome(FeedTranslation result, string status) { Result = result; Status = status; }
    public FeedTranslation Result { get; }
    public string Status { get; }
}

/// <summary>
/// Translates a feed entry to Spanish. Only the text nodes of the HTML go to the model (as a JSON array, in order); the
/// answer is put back node by node, so images, links and layout are untouched.
/// </summary>
public static class FeedTranslator
{
    // Room left in a request for the instructions; the answer needs about as much room as the question.
    const int PromptOverheadChars = 3_000;
    const int MaxSegmentsPerRequest = 80;

    // Failed answers tolerated before giving up: each one splits the batch in two, so without a cap a model that never gets the format
    // right would be asked hundreds of times (minutes each on a local model) while the status looked frozen.
    const int MaxFailedRequests = 12;

    public static async Task<FeedTranslationOutcome> TranslateAsync(
        ILlmClient client, string model, string template, double configuredTemperature, FeedEntry entry, CancellationToken ct,
        Action<string> progress = null, Action<string> log = null)
    {
        try
        {
            var document = HtmlTextSegments.Parse(entry.ContentHtml);
            if (document.Segments.Sum(s => s.Length) < 80)
                return new FeedTranslationOutcome(null, "Hay muy poco texto para traducir. Descarga antes el artículo completo.");

            // The title travels as the first segment, so it is translated in the same context as the text.
            var all = new List<string> { entry.Title };
            all.AddRange(document.Segments);

            var run = await TranslateSegmentsAsync(client, model, template, configuredTemperature, all, ct, progress, log);
            if (run.Translated == null) return new FeedTranslationOutcome(null, run.Failure);
            var translated = run.Translated;
            var language = run.Language;
            var provider = run.Provider;
            var untranslated = run.Untranslated;

            for (var i = 1; i < all.Count; i++)
            {
                if (!string.IsNullOrEmpty(translated[i])) document.Replace(i - 1, translated[i]);
            }

            var title = !string.IsNullOrEmpty(translated[0]) ? translated[0].Replace('\n', ' ').Trim() : entry.Title;
            var result = entry.WithTitleAndContent(title, document.ToHtml() + FeedTranslationPrompt.BuildNote(language, provider));
            var status = "Traducido del " + language + " con " + provider + "."
                         + (untranslated > 0 ? " " + untranslated + " fragmento(s) se han quedado sin traducir." : "");
            return new FeedTranslationOutcome(new FeedTranslation(result, language, provider, untranslated), status);
        }
        catch (LlmException ex)
        {
            return new FeedTranslationOutcome(null, "Error de la IA: " + ex.Message);
        }
    }

    /// <summary>The outcome of translating a list of segments: one translation per segment (null or empty = left as it was), or the reason there is none.</summary>
    public sealed class SegmentsResult
    {
        public string[] Translated { get; set; }
        public string Language { get; set; }
        public string Provider { get; set; }
        public int Untranslated { get; set; }
        public string Failure { get; set; }
    }

    /// <summary>
    /// Translates the segments to Spanish, in order, asking the model for a JSON array per batch. The count is the contract: an answer with another
    /// number of items is asked again in halves. Shared by feed articles and by whole documents (html, text, Markdown).
    /// </summary>
    public static async Task<SegmentsResult> TranslateSegmentsAsync(
        ILlmClient client, string model, string template, double configuredTemperature, List<string> all, CancellationToken ct,
        Action<string> progress = null, Action<string> log = null)
    {
        try
        {
            progress?.Invoke("Detectando el idioma…");
            var language = await DetectLanguageAsync(client, model, all, ct);
            if (FeedTranslationPrompt.IsSpanish(language))
                return new SegmentsResult { Failure = "El texto ya está en español.", Language = language };
            log?.Invoke("Traducción: idioma detectado «" + language + "», " + all.Count + " fragmentos.");
            progress?.Invoke("Idioma detectado: " + language + ". Traduciendo…");

            var budget = Clamp((client.MaxInputChars - PromptOverheadChars - (template?.Length ?? FeedTranslationPrompt.Default.Length)) / 2, 1_500, 8_000);
            var temperature = Math.Min(configuredTemperature, 0.3);

            var translated = new string[all.Count];
            var untranslated = 0;
            var done = 0;
            var failedRequests = 0;

            async Task TranslateRangeAsync(int start, int count)
            {
                ct.ThrowIfCancellationRequested();
                var slice = all.GetRange(start, count);
                progress?.Invoke("Traduciendo del " + language + "… " + done + " de " + all.Count + " fragmentos (esperando al modelo con " + count + ")");
                var answer = await client.CompleteAsync(FeedTranslationPrompt.SystemMessage,
                    FeedTranslationPrompt.Render(template, language, slice), model, temperature, ct);

                var parsed = FeedTranslationPrompt.ParseAnswer(answer);
                if (parsed != null && parsed.Length == count)
                {
                    Array.Copy(parsed, 0, translated, start, count);
                    done += count;
                    progress?.Invoke("Traduciendo del " + language + "… " + done + " de " + all.Count + " fragmentos");
                    return;
                }

                failedRequests++;
                log?.Invoke("Traducción: respuesta inutilizable para " + count + " fragmentos (llegaron " + (parsed == null ? "ninguno" : parsed.Length.ToString()) + "). Empieza por: " + Excerpt(answer));
                if (failedRequests > MaxFailedRequests)
                    throw new LlmException("El modelo no devuelve las traducciones en el formato esperado (un JSON con un texto por fragmento) tras " + MaxFailedRequests + " intentos. Prueba con otro modelo o revisa el prompt de traducción en Configuración › Feeds.");

                if (count == 1)
                {
                    untranslated++;
                    done++;
                    return;
                }

                var half = count / 2;
                await TranslateRangeAsync(start, half);
                await TranslateRangeAsync(start + half, count - half);
            }

            foreach (var (start, count) in Pack(all, budget)) await TranslateRangeAsync(start, count);

            if (untranslated == all.Count)
                return new SegmentsResult { Failure = "El modelo no devolvió una traducción utilizable. Prueba con otro modelo o ajusta el prompt.", Language = language };

            return new SegmentsResult
            {
                Translated = translated, Language = language, Untranslated = untranslated,
                Provider = client.DisplayName + " (" + LlmModels.Used(client, model) + ")",
            };
        }
        catch (LlmException ex)
        {
            return new SegmentsResult { Failure = "Error de la IA: " + ex.Message };
        }
    }

    static string Excerpt(string text)
    {
        var flat = text.Replace((char)10, (char)32).Replace((char)13, (char)32);
        return flat.Length <= 200 ? flat : flat.Substring(0, 200) + "…";
    }

    static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;

    static async Task<string> DetectLanguageAsync(ILlmClient client, string model, List<string> segments, CancellationToken ct)
    {
        var sample = string.Join(" ", segments);

        // Counting common words beats asking: a model tuned for translation may not answer a plain question at all.
        var guessed = LanguageGuess.Detect(sample.Length > 4_000 ? sample.Substring(0, 4_000) : sample);
        if (guessed != null) return guessed;

        sample = sample.Length > 800 ? sample.Substring(0, 800) : sample;
        var answer = await client.CompleteAsync(
            "Eres un detector de idiomas. Respondes solo con el nombre del idioma.",
            "Indica en qué idioma está escrito el siguiente texto. Responde únicamente con el nombre del idioma en español y en minúsculas " +
            "(por ejemplo: inglés, francés, alemán), sin nada más.\n\nTEXTO:\n" + sample,
            model, 0, ct);

        var line = answer.Trim().Split('\n')[0].Trim().Trim('.', '"', '\'', ' ', '«', '»');
        if (line.Length == 0 || line.Length > 30)
        {
            // A chatty answer: the first word is the language more often than not.
            line = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim('.', ',', '"') ?? "idioma original";
        }

        return line.ToLowerInvariant();
    }

    /// <summary>Consecutive runs of segments that fit one request (by characters and by count).</summary>
    static IEnumerable<(int Start, int Count)> Pack(List<string> segments, int budget)
    {
        var start = 0;
        var size = 0;
        for (var i = 0; i < segments.Count; i++)
        {
            var cost = segments[i].Length + 6;
            if (i > start && (size + cost > budget || i - start >= MaxSegmentsPerRequest))
            {
                yield return (start, i - start);
                start = i;
                size = 0;
            }

            size += cost;
        }

        if (start < segments.Count) yield return (start, segments.Count - start);
    }
}
