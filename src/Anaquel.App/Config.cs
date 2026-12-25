using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Forms;

namespace Anaquel
{
    internal sealed class WindowSettings
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Maximized { get; set; }
    }

    /// <summary>A keyboard shortcut used inside the app: modifier flags plus one key, both as System.Windows.Forms.Keys names.</summary>
    internal sealed class KeyChord
    {
        public string Modifiers { get; set; } = "Control, Shift";
        public string Key { get; set; } = "";

        public KeyChord() { }

        public KeyChord(Keys modifiers, Keys key)
        {
            Modifiers = modifiers.ToString();
            Key = key.ToString();
        }

        [JsonIgnore]
        public Keys ModifierKeys => Enum.TryParse(Modifiers, true, out Keys m) ? m & (Keys.Control | Keys.Shift | Keys.Alt) : Keys.None;
        [JsonIgnore]
        public Keys KeyCode => Enum.TryParse(Key, true, out Keys k) ? k : Keys.None;
        [JsonIgnore]
        public bool IsValid => ModifierKeys != Keys.None && KeyCode != Keys.None;

        public override string ToString() => Describe(ModifierKeys, KeyCode);

        public static string Describe(Keys modifiers, Keys key)
        {
            var parts = new List<string>();
            if ((modifiers & Keys.Control) != 0) parts.Add("Ctrl");
            if ((modifiers & Keys.Alt) != 0) parts.Add("Alt");
            if ((modifiers & Keys.Shift) != 0) parts.Add("Mayús");
            if (key != Keys.None) parts.Add(key.ToString());
            return string.Join("+", parts);
        }
    }

    /// <summary>
    /// Shortcuts of move / copy / go. Another program may own a combination system-wide (Windows then never delivers it to
    /// this app), so they are configurable. Named ShortcutKeys because an earlier build stored plain letters under "Shortcuts".
    /// </summary>
    internal sealed class ShortcutKeys
    {
        public KeyChord Move { get; set; } = new KeyChord(Keys.Control | Keys.Shift, Keys.M);
        public KeyChord Copy { get; set; } = new KeyChord(Keys.Control | Keys.Shift, Keys.C);
        public KeyChord Go { get; set; } = new KeyChord(Keys.Control | Keys.Shift, Keys.G);
        public KeyChord Undo { get; set; } = new KeyChord(Keys.Control | Keys.Shift, Keys.Z);
        public KeyChord Quit { get; set; } = new KeyChord(Keys.Control, Keys.Q);
    }

    /// <summary>The language model used to summarise and translate. API keys are NOT here: they go to the encrypted secret store.</summary>
    internal sealed class AiSettings
    {
        /// <summary>LmStudio, Gemini or Claude.</summary>
        public string Provider { get; set; } = "LmStudio";
        public string LmStudioUrl { get; set; } = "http://localhost:1234/v1";
        public string LmStudioModel { get; set; } = "";
        public string GeminiModel { get; set; } = "gemini-2.5-pro";
        public string ClaudeModel { get; set; } = "claude-sonnet-5-5";
        public double Temperature { get; set; } = 0.4;

        /// <summary>Language the summaries are written in.</summary>
        public string Language { get; set; } = "español";

        /// <summary>Model for each task ("summary", "translate", "ask") as "Provider|model"; a task not listed uses the default provider and model above.</summary>
        public Dictionary<string, string> TaskModels { get; set; } = new Dictionary<string, string>();

        /// <summary>Models the user added by hand ("Provider|model"), e.g. a cheap cloud model for summaries.</summary>
        public List<string> ExtraModels { get; set; } = new List<string>();

        /// <summary>The LM Studio models seen the last time the list was fetched, so the choices are there without the server being on.</summary>
        public List<string> LocalModels { get; set; } = new List<string>();

        /// <summary>When a task's model fails, ask before sending the request to the default one (which may be a paid cloud model).</summary>
        public bool AskBeforeFallback { get; set; } = true;

        /// <summary>LM Studio's own API (/api/v1/chat) instead of the OpenAI-compatible one: it applies the reasoning setting and says when an answer was cut.</summary>
        public bool LmStudioNativeApi { get; set; } = true;

        /// <summary>Sampling and reasoning per LM Studio model (edited by hand in config.json). Null = <see cref="Anaquel.Ai.LmStudioProfile.Defaults"/>, so improvements to those arrive by themselves.</summary>
        public List<Anaquel.Ai.LmStudioProfile> LmStudioProfiles { get; set; }

        public Anaquel.Ai.LmStudioOptions LmStudioOptions(string task) => new Anaquel.Ai.LmStudioOptions
        {
            NativeApi = LmStudioNativeApi,
            Profiles = LmStudioProfiles ?? Anaquel.Ai.LmStudioProfile.Defaults(),
            Task = task,
        };
    }

    /// <summary>Extraction and highlight limits (0 = no limit); applied to Anaquel.Search.Extraction.ExtractionLimits.</summary>
    internal sealed class SearchSettings
    {
        public long TextMb { get; set; } = 500;
        public long XmlPartMb { get; set; } = 100;
        public long EpubChapterMb { get; set; } = 20;
        public long ZipEntryMb { get; set; } = 2048;
        public long ZipTotalMb { get; set; } = 10240;
        public long ZipCharsM { get; set; } = 50;
        public long HighlightCharsM { get; set; } = 2;
        public long PreviewCharsM { get; set; } = 2;

        /// <summary>Extra extensions read as plain text, separated by spaces or commas (needs a restart).</summary>
        public string ExtraTextExtensions { get; set; } = "";
    }

    /// <summary>Automatic rules (Ejecutar reglas). For now: file the selection by date under a folder of one of the bases.</summary>
    /// <summary>OCR of scanned documents with the Windows engine.</summary>
    internal sealed class OcrSettings
    {
        /// <summary>Recognise text-less PDFs while indexing (slow: seconds per page). Off: only on demand with the OCR button.</summary>
        public bool AutoOnIndex { get; set; }
        public bool Spanish { get; set; } = true;
        public bool English { get; set; } = true;
        public bool French { get; set; } = true;

        /// <summary>How many languages may be active at once: each one is another recognition of the first page of every document, and similar languages get confused.</summary>
        public const int MaxActive = 3;

        /// <summary>The languages tried on each document, as two-letter keys ("es", "de"…). Null = the three flags above (settings made before the list existed).</summary>
        public List<string> Active { get; set; }

        public List<string> ActiveKeys()
        {
            var keys = Active ?? new[] { Spanish ? "es" : null, English ? "en" : null, French ? "fr" : null }.Where(k => k != null).ToList();
            return keys.Distinct().Take(MaxActive).ToList();
        }

        /// <summary>Sets the active languages (no more than <see cref="MaxActive"/>) and keeps the three old flags in step, which the Linux reader still looks at.</summary>
        public void SetActive(IEnumerable<string> keys)
        {
            Active = keys.Distinct().Take(MaxActive).ToList();
            Spanish = Active.Contains("es");
            English = Active.Contains("en");
            French = Active.Contains("fr");
        }

        /// <summary>Pages recognised per PDF (0 = all).</summary>
        public int MaxPages { get; set; }

        /// <summary>Width in pixels the pages are drawn at before recognising (an A4 page at 2000 px is about 240 dpi).</summary>
        public int RenderWidth { get; set; } = 2000;

        /// <summary>PDF made from a folder of scanned pages: text weight, 0 thin, 1 normal, 2 bold (see MrcOptions.From).</summary>
        public int ScanThickness { get; set; } = 1;

        /// <summary>PDF made from a folder of scanned pages: background and picture quality, 0 compact, 1 normal, 2 fine.</summary>
        public int ScanBackground { get; set; } = 1;

        /// <summary>PDF made from a folder of scanned pages: drop dust and scanner noise from the ink.</summary>
        public bool ScanRemoveSpecks { get; set; } = true;
    }

    /// <summary>A stored query shown under "Búsquedas" in the tree; selecting it runs the search again, so it is always current.</summary>
    internal sealed class SavedSearch
    {
        public string Name { get; set; } = "";
        public string Query { get; set; } = "";

        /// <summary>Base the search is limited to. Empty = every index.</summary>
        public string Base { get; set; } = "";

        /// <summary>Folder (inside the base) the search is limited to, with its subfolders. Empty = the whole base.</summary>
        public string Folder { get; set; } = "";
    }

    /// <summary>
    /// Colors and defaults of the PDF annotation tools (pdf.js). Edited in the shared configuration file; empty or 0 = pdf.js' own default.
    /// Colors are #RRGGBB.
    /// </summary>
    internal sealed class PdfAnnotationSettings
    {
        /// <summary>Highlight palette, name → color. Names that pdf.js knows (yellow, green, blue, pink, red) get a translated tooltip.</summary>
        public Dictionary<string, string> HighlightColors { get; set; } = new Dictionary<string, string>
        {
            ["yellow"] = "#FFFF98", ["green"] = "#53FFBC", ["blue"] = "#80EBFF", ["pink"] = "#FFCBE6", ["red"] = "#FF4F5F",
        };

        /// <summary>Highlight color selected when a PDF opens. Empty = the first of the palette.</summary>
        public string HighlightDefault { get; set; } = "";

        public string InkColor { get; set; } = "";

        /// <summary>Pen thickness in pdf.js units (1–20). 0 = pdf.js default.</summary>
        public int InkThickness { get; set; }

        public string TextColor { get; set; } = "";

        /// <summary>Font size of text notes. 0 = pdf.js default.</summary>
        public int TextSize { get; set; }

        /// <summary>Colour of the underline and strike-out marks (the app's own tools, written as real PDF annotations on saving).</summary>
        public string UnderlineColor { get; set; } = "#1E66D0";
        public string StrikeOutColor { get; set; } = "#D92B2B";
    }

    internal sealed class RulesSettings
    {
        /// <summary>Folder (inside a base) under which files are archived. Empty = no rule.</summary>
        public string ArchiveFolder { get; set; } = "";
        public string ArchiveSubfolder { get; set; } = "scraps";

        /// <summary>The automatic rules, tried in this order. The archive-by-date rule above is applied last, to what none of them handled.</summary>
        public List<AutoRule> Items { get; set; } = new List<AutoRule>();
    }

    internal sealed class AudioSettings
    {
        /// <summary>Folder the audios to process are taken from. Results go to the Inbox. Empty = audio is off.</summary>
        public string InputFolder { get; set; } = "";
        public bool CleanNoise { get; set; } = true;
        public bool Transcribe { get; set; } = true;
        public bool Summarize { get; set; } = true;

        /// <summary>Language code Whisper listens for.</summary>
        public string Language { get; set; } = "es";
        public string WhisperModelFile { get; set; } = "ggml-large-v3-turbo.bin";

        /// <summary>Extra folder with ffmpeg.exe, deep-filter.exe and models\. Empty = Anaquel's tools, then DeskPanel's, then PATH.</summary>
        public string ToolsFolder { get; set; } = "";

        /// <summary>Custom prompt for the audio summary; null while it equals the built-in one.</summary>
        public string SummaryPrompt { get; set; }

        /// <summary>
        /// Library folder of processed audios. When set (and noise cleaning is on) an audio without a leading number gets the next one found here
        /// before it is processed, and the cleaned m4a is also copied here. Empty = no numbering, no extra copy.
        /// </summary>
        public string ProcessedFolder { get; set; } = "";

        /// <summary>Copy the cleaned audio to the cache folder too (it is the big file).</summary>
        public bool CacheCleanAudio { get; set; } = true;

        /// <summary>Audio notes recorded with the microphone button: write their transcription (needs the Whisper model), and also a summary of it.</summary>
        public bool TranscribeNotes { get; set; } = true;
        public bool SummarizeNotes { get; set; }
    }

    /// <summary>Local, per-machine settings. Nothing here is synced.</summary>
    internal sealed class Config
    {
        public List<string> Bases { get; set; } = new List<string>();

        /// <summary>Folder outside the inbox whose contents are moved into the inbox. Empty = off.</summary>
        public string WatchFolder { get; set; } = "";

        public WindowSettings Window { get; set; }
        public ShortcutKeys ShortcutKeys { get; set; } = new ShortcutKeys();

        /// <summary>Closing the window hides it in the tray instead of quitting, so the inbox watcher keeps working.</summary>
        public bool CloseToTray { get; set; } = true;

        /// <summary>System-wide shortcut that shows or hides the window from any program.</summary>
        public KeyChord GlobalHotkey { get; set; } = new KeyChord(Keys.Control | Keys.Alt, Keys.W);

        /// <summary>System-wide: saves the selected text (or the clipboard) as a note in the Inbox, or a clipboard image as a PNG.</summary>
        public KeyChord CaptureHotkey { get; set; } = new KeyChord(Keys.Control | Keys.Alt, Keys.N);

        /// <summary>System-wide: drag a screen region and save it as a PNG in the Inbox.</summary>
        public KeyChord ScreenshotHotkey { get; set; } = new KeyChord(Keys.Control | Keys.Alt, Keys.P);

        /// <summary>Mirrors the Run registry entry so the settings window can offer it; the registry is the real state.</summary>
        public bool StartWithWindows { get; set; }

        /// <summary>The "still running in the tray" balloon is shown once, not every time the window is closed.</summary>
        public bool TrayHintShown { get; set; }

        public AiSettings Ai { get; set; } = new AiSettings();

        /// <summary>DEVONthink of the Mac over the network (per computer, like the AI connection).</summary>
        public DevonthinkSettings Devonthink { get; set; } = new DevonthinkSettings();

        public AudioSettings Audio { get; set; } = new AudioSettings();

        public SearchSettings Search { get; set; } = new SearchSettings();

        public RulesSettings Rules { get; set; } = new RulesSettings();

        public OcrSettings Ocr { get; set; } = new OcrSettings();

        public PdfAnnotationSettings PdfAnnotations { get; set; } = new PdfAnnotationSettings();

        /// <summary>Where the Inbox lives. Empty = under the user profile. Changed from Configuración, which also moves what is inside.</summary>
        public string InboxFolder { get; set; } = "";


        public ThemeSettings Theme { get; set; } = new ThemeSettings();

        /// <summary>Custom summary prompt; null while it equals the built-in one, so improvements to the default reach everyone.</summary>
        public string SummaryPrompt { get; set; }

        /// <summary>Custom translation prompt; null while it equals the built-in one.</summary>
        public string TranslationPrompt { get; set; }

        /// <summary>Where feed summaries (.md) are saved. Empty = the Inbox.</summary>
        public string FeedSummaryFolder { get; set; } = "";

        /// <summary>When moving or copying, propose the folders that hold documents similar to the selected one (needs up-to-date indexes).</summary>
        public bool SuggestFolders { get; set; } = true;

        /// <summary>Show, under the preview, the documents most like the one in view (needs up-to-date indexes). Per computer.</summary>
        public bool ShowSimilar { get; set; }

        /// <summary>The bases whose PDF annotations the «Anotaciones de los PDF» window reads in its «Las bases elegidas» scope. Per computer.</summary>
        public List<string> NotesBases { get; set; } = new List<string>();

        /// <summary>Annotations first found at or before this moment (UTC ticks) are no longer «new» in the annotations window: set when they are exported or marked as seen. Per computer.</summary>
        public long NotesSeenUntil { get; set; }

        /// <summary>Queries kept under "Búsquedas" in the tree.</summary>
        public List<SavedSearch> SavedSearches { get; set; } = new List<SavedSearch>();

        /// <summary>Last destinations of move, copy and go (newest first); they come first in the folder picker.</summary>
        public List<string> RecentFolders { get; set; } = new List<string>();

        /// <summary>Folders the user pinned in the picker (Ctrl+D there); always listed first.</summary>
        public List<string> FavoriteFolders { get; set; } = new List<string>();

        /// <summary>RSS sources shown under the "Feeds" branch of the tree.</summary>
        public List<Anaquel.Feeds.FeedSource> FeedSources { get; set; } = new List<Anaquel.Feeds.FeedSource>();

        /// <summary>Feed entries from the oldest to the newest (the way feed readers show them), so reading goes forward with j.</summary>
        public bool FeedOldestFirst { get; set; } = true;

        /// <summary>Moving to the next entry with J marks the one being left as read.</summary>
        public bool FeedAutoReadOnNext { get; set; }

        /// <summary>Name of the PDF profile used to print articles.</summary>
        public string FeedProfile { get; set; } = "A4";

        /// <summary>Extra stylesheet (a file in the css folder) added after the profile's, so its rules win. Empty = none.</summary>
        public string FeedCustomCss { get; set; } = "";

        /// <summary>Where article PDFs are written. Empty = the Inbox, so they enter the same filing flow as any other document.</summary>
        public string FeedPdfFolder { get; set; } = "";

        /// <summary>Second copy of everything the app produces (feed PDFs, summaries, audio results). Empty = no copies.</summary>
        public string CacheFolder { get; set; } = "";

        /// <summary>Where the Lucene indexes live. Empty = under the local profile. Movable at any time without re-indexing.</summary>
        public string IndexFolder { get; set; } = "";

        /// <summary>Style sheet of the rendered Markdown notes; null = the built-in one (MarkdownView.DefaultCss), so its improvements arrive by themselves.</summary>
        public string MarkdownCss { get; set; }

        public double TreeWidth { get; set; } = 250;
        public double ListWidth { get; set; } = 600;

        /// <summary>Vertical layout: the list above and the preview below (for narrow screens). ListHeight is the height of the list in it.</summary>
        public bool VerticalLayout { get; set; }
        public double ListHeight { get; set; } = 320;

        /// <summary>Last list view mode and sort column, applied to every folder (global, not per folder).</summary>
        public string ViewMode { get; set; } = "";
        public string Sort { get; set; } = "";

        /// <summary>Widths of the file list columns (name, date, type, size), comma separated; empty = the defaults.</summary>
        public string ListColumnWidths { get; set; } = "";

        // ANAQUEL_DATA / ANAQUEL_INBOX redirect all state, so automated tests never touch the real settings, indexes or inbox.
        public static string Dir => Environment.GetEnvironmentVariable("ANAQUEL_DATA") is string d && d.Length > 0
            ? d
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anaquel");

        public static bool IsDefaultDir => string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANAQUEL_DATA"));

        /// <summary>Short stable id of the data folder, used in names that must be unique per data folder (mutex, Run entry).</summary>
        public static string Suffix
        {
            get
            {
                using (var sha = System.Security.Cryptography.SHA1.Create())
                {
                    var hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(Dir).TrimEnd('\\').ToUpperInvariant()));
                    return BitConverter.ToString(hash, 0, 4).Replace("-", "");
                }
            }
        }

        static string FilePath => Path.Combine(Dir, "config.json");

        /// <summary>Global inbox lives in the user profile so it is not visible among normal folders.</summary>
        /// <summary>~.anaquelInbox, or the folder of the pre-rename app (~.devonwinInbox) while it exists and the new one does not.</summary>
        public static string DefaultInboxPath
        {
            get
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var current = Path.Combine(home, ".anaquel", "Inbox");
                var legacy = Path.Combine(home, ".devonwin", "Inbox");
                return !Directory.Exists(current) && Directory.Exists(legacy) ? legacy : current;
            }
        }

        public static string InboxPath => Environment.GetEnvironmentVariable("ANAQUEL_INBOX") is string i && i.Length > 0
            ? i
            : !string.IsNullOrWhiteSpace(InboxOverride) ? InboxOverride
            : DefaultInboxPath;

        /// <summary>The configured Inbox folder, set whenever the settings are loaded or saved (the static path is read from many places).</summary>
        public static string InboxOverride { get; set; } = "";

        public static Config Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var config = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new Config();
                    InboxOverride = config.InboxFolder ?? "";
                    // An earlier build saved the default language double-encoded
                    if (config.Ai != null && config.Ai.Language != null && config.Ai.Language.Contains("Ã")) config.Ai.Language = "español";
                    SharedConfig.ApplyTo(config);
                    return config;
                }
            }
            catch (Exception ex) { App.Log("Config.Load", ex); }
            var fresh = new Config();
            SharedConfig.ApplyTo(fresh);
            return fresh;
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
            SharedConfig.Write(this);
        }
    }
}
