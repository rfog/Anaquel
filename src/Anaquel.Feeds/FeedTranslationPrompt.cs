using System.Net;
using System.Text.Json;

namespace Anaquel.Feeds;

/// <summary>The prompt that translates the text segments of a feed entry, and the helpers around its JSON answer.</summary>
public static class FeedTranslationPrompt
{
    /// <summary>
    /// Used while the user has not customised it. Placeholders: {idioma} (the detected original language), {n} (how many
    /// segments) and {segmentos} (the JSON array to translate). The answer must stay a JSON array of the same length:
    /// that is what lets the translation go back into the page without touching its markup.
    /// </summary>
    public const string Default = """
        Traduce al español los siguientes fragmentos de un artículo. El idioma original es {idioma}.

        Reglas:
        - Responde ÚNICAMENTE con un array JSON de cadenas con exactamente {n} elementos, en el mismo orden: ni uno más ni uno menos, y sin texto fuera del array.
        - Los fragmentos son partes de un mismo texto y varios seguidos pueden formar una sola frase; traduce con coherencia entre ellos.
        - Conserva tal cual los nombres propios, marcas, direcciones web, correos, código, cifras y emojis.
        - Mantén el tono y el registro del original. No resumas, no omitas nada, no expliques ni añadas comentarios.

        FRAGMENTOS:
        {segmentos}
        """;

    public const string SystemMessage =
        "Eres un traductor profesional al español. Eres fiel al original: no resumes, no omites y no añades nada. " +
        // Gemma 4 dropped note calls and mistranslated the titles of works
        "Conserva sin cambios las llamadas de nota, las cifras, las fechas y las referencias entre corchetes o paréntesis. " +
        "Usa el título español establecido de una obra solo si estás seguro de él; si no, deja el título original. " +
        // Markdown documents: addresses and code are swapped for numbered marks, and the formatting symbols belong to the text
        "Si un fragmento lleva marcas numeradas como ⟦1⟧, cópialas sin cambios y en su sitio; conserva también los símbolos de formato (**, _, #, [ ]) tal cual.";

    /// <summary>Fills the template. {segmentos} goes last so braces inside the article are never taken for placeholders.</summary>
    public static string Render(string template, string language, IReadOnlyList<string> segments)
    {
        var prompt = string.IsNullOrWhiteSpace(template) ? Default : template;

        // A template that forgot {segmentos} would send the instructions with nothing to translate.
        if (prompt.IndexOf("{segmentos}", StringComparison.Ordinal) < 0) prompt += "\n\nFRAGMENTOS:\n{segmentos}";

        var json = JsonSerializer.Serialize(segments, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        return prompt
            .Replace("{idioma}", language)
            .Replace("{n}", segments.Count.ToString())
            .Replace("{segmentos}", json);
    }

    /// <summary>The strings of the first JSON array in a model's answer (it may wrap it in a code fence or add a sentence), or null.</summary>
    public static string[] ParseAnswer(string answer)
    {
        // Reasoning models print their thinking first, and it may contain brackets
        answer = System.Text.RegularExpressions.Regex.Replace(answer, @"<think>.*?</think>", "",
            System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        var end = answer.LastIndexOf(']');
        // A sentence before the array can hold a "[" of its own: try each opening bracket until one parses as an array
        for (var start = answer.IndexOf('['); start >= 0 && start < end; start = answer.IndexOf('[', start + 1))
        {
            try
            {
                using (var document = JsonDocument.Parse(answer.Substring(start, end - start + 1)))
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Array) continue;
                    return document.RootElement.EnumerateArray()
                        .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : e.ToString())
                        .ToArray();
                }
            }
            catch (JsonException) { }
        }

        return null;
    }

    /// <summary>True when a detected language name means Spanish.</summary>
    public static bool IsSpanish(string language)
    {
        var name = language.Trim().ToLowerInvariant();
        return name.StartsWith("español") || name.StartsWith("espanol") || name.StartsWith("castellano") || name.StartsWith("spanish");
    }

    /// <summary>The closing paragraph of a translated document, in the page's own style hook.</summary>
    public static string BuildNote(string language, string provider) =>
        "<p class=\"dp-translation-note\"><em>Este PDF ha sido traducido del " + WebUtility.HtmlEncode(language.Trim().ToLowerInvariant()) +
        " con " + WebUtility.HtmlEncode(provider) + ".</em></p>";
}
