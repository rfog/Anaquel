using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Anaquel.Core.Cli
{
    /// <summary>The words after the command, split into --flags (with or without a value) and plain words.</summary>
    internal sealed class Options
    {
        public Dictionary<string, List<string>> Flags { get; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        public List<string> Words { get; } = new List<string>();

        static readonly HashSet<string> Switches = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "all", "names-first", "rebuild", "no-inbox", "ocr", "full", "inbox", "lan", "downloads", "trash", "show-allowed", "remove", "unread", "newest-first", "mark-read", "full", "auto", "no-stop", "dry-run", "disabled", "clear", "notify", "accept", "no-clean", "no-transcribe", "no-summary", "trash-original", "yes", "pdf", "md", "json", "check-exists", "resync", "delete-local", "no-size", "scheduled", "quiet", "create", "no-index", "copy", "known", "keep-index", "move-content", "progress", "markdown", "extract-pages", "single", "link", "single", "help" };

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (a.StartsWith("--", StringComparison.Ordinal))
                {
                    var name = a.Substring(2);
                    var eq = name.IndexOf('=');
                    string value = null;
                    if (eq >= 0) { value = name.Substring(eq + 1); name = name.Substring(0, eq); }
                    else if (!Switches.Contains(name) && i + 1 < args.Length) value = args[++i];
                    if (!o.Flags.TryGetValue(name, out var list)) o.Flags[name] = list = new List<string>();
                    list.Add(value ?? "true");
                }
                else o.Words.Add(a);
            }
            return o;
        }

        public bool Has(string name) => Flags.ContainsKey(name);
        public string Get(string name) => Flags.TryGetValue(name, out var v) ? v.LastOrDefault() : null;
        public List<string> GetAll(string name) => Flags.TryGetValue(name, out var v) ? v : new List<string>();
        public int GetInt(string name, int fallback) => int.TryParse(Get(name), out var n) ? n : fallback;
    }

    static class Program
    {
        const string Usage =
@"anaquel-core — núcleo de Anaquel sin interfaz (prototipo para Linux; el mismo código de índices que la aplicación de Windows)

Uso:  anaquel-core <orden> [opciones]

  where                          Qué carpetas, alias y bases ve este equipo y cómo se llamaría cada índice
  index  [--all | --base RUTA…]  Crea o actualiza índices   [--names-first] [--rebuild] [--no-inbox] [--ocr [--lang spa+eng] [--ocr-max-pages N]]
  search [--base NOMBRE] [--folder RELATIVA] [--max N]  CONSULTA…     Busca (sintaxis de Lucene: AND, OR, ""frases""…)
  names  [--base NOMBRE] [--max N]  PALABRAS…                         Busca por nombre/ruta de fichero
  dups   [--base NOMBRE] [--min-kb N] [--keep oldest|newest|shortest] [--trash] [--show-allowed]
                                                                      Ficheros con el mismo contenido (hash guardado en el índice); --trash manda los que sobran a la papelera
  dups-allow --base NOMBRE [--remove] FICHERO…                        Marca copias que se quieren (el buscador de duplicados las deja en paz)
  info   [--index CARPETA_DE_UN_INDICE]                               Estado de los índices (¿vale uno copiado de Windows?)
  feeds  list | add NOMBRE URL | remove NOMBRE                        Fuentes RSS/Atom (las mismas que la aplicación de Windows)
  feeds  fetch [NOMBRE] [--unread] [--max N] [--newest-first] [--mark-read]   Entradas (* = sin leer; código de 8 caracteres)
  feeds  article NOMBRE CÓDIGO [--full] [--inbox]                     La entrada en Markdown; --full descarga la página original; --inbox la guarda
  feeds  mark NOMBRE CÓDIGO… [--unread] | mark-all NOMBRE [--unread]  Leído / no leído (estado compartido con Windows si hay carpeta compartida)
  feeds  summarize|translate NOMBRE CÓDIGO [--full] [--inbox]         Resume o traduce al español una entrada con la IA
  ai     show | set [--provider P] [--model M] [--url U] [--language L] [--temperature T] [--task T --task-model P|M]
         key lmstudio|gemini|claude [--remove] | models | test      Modelo de IA (config.json › Ai) y claves (llavero del escritorio)
  summarize FICHERO… [--inbox] [--model M]                            Resumen en Markdown de un documento (PDF, Office, EPUB, texto…)
  translate FICHERO… [--inbox] [--model M]                            Traducción al español en Markdown (no sirve para imágenes: usa antes «ocr»)
  ask    PREGUNTA… [--base N] [--folder C] [--file F…] [--inbox]      Pregunta a tus documentos: responde solo con extractos y cita las fuentes
  rules  list | add NOMBRE [--ext pdf] [--name-contains a,b] [--regex RE] [--content a,b] [--min-kb N] [--max-kb N] [--older-days N]
         [--action Move|Copy|Rename] [--dest CARPETA] [--rename PATRÓN] [--auto] [--no-stop] | remove|enable|disable NOMBRE
  rules  run [--dry-run] [--inbox] [FICHERO…] | undo                  Reglas automáticas: destino y nombre admiten {yyyy} {yy} {MM} {dd} {name} {ext} {parent} y {Alias}/…
  monitor [--folder RUTA] [--notify] | set-folder RUTA|--clear        Se queda en marcha: mueve al Inbox lo que llegue a la carpeta vigilada y aplica las reglas --auto
  verify [--base RUTA… | --all] [--accept] [--max N]                 Cambios en una base desde la última vez (nuevo, tamaño o fecha cambiados, borrado); --accept los da por vistos
  favorites list | add CARPETA | remove CARPETA                       Carpetas favoritas (las mismas que la aplicación de Windows)
  searches list | add NOMBRE CONSULTA… [--base N] [--folder C] | remove NOMBRE | run NOMBRE   Búsquedas guardadas
  audio  … [--progress]                                              Con --progress escribe líneas «@progreso FRACCIÓN|PASO» (las usa la interfaz)
  audio  [FICHERO…] [--no-clean] [--no-transcribe] [--no-summary] [--lang es] [--model ggml-X.bin] [--trash-original]
         Limpia el ruido (DeepFilterNet), transcribe (Whisper) y resume (IA); todo va al Inbox. Sin ficheros, los de la carpeta de entrada
  audio  status | install [--model ggml-X.bin] [--yes] | set [--input-folder C] [--processed-folder C] [--language es] [--model F] [--clean on|off] …
         install descarga deep-filter y el modelo a {datos}/tools; sin --yes solo muestra qué y cuánto
  pdf    FICHERO… [--profile A4|""A5 lectura""] [--css ESTILO.css] [--out F.pdf]   Cualquier documento a PDF (Chromium sin cabeza); un PDF se omite
  capture URL [--pdf] [--md]                                          Guarda una página web limpia como PDF y/o Markdown en el Inbox (por defecto, las dos)
  feeds  pdf NOMBRE CÓDIGO [--full] [--profile P] [--css C] [--out F] El artículo como PDF con cabecera (URL) y pie (fecha, n de total); lo marca leído
         (translate y feeds translate admiten --pdf en vez de Markdown; el navegador se busca como chromium, chrome o edge, o ANAQUEL_BROWSER)
  offline status | set [--remote gdrive:] [--root ~/GDriveLocal] [--interval 15] | add CARPETA… | remove CARPETA… [--delete-local]
  offline sync [CARPETA…] [--yes] [--dry-run] [--resync]              Carpetas de Drive siempre en local (rclone bisync): la primera vez pide --yes
  move   CARPETA_DESTINO FICHERO… [--create] [--no-index] [--json]    Mueve (un nombre repetido recibe «(2)»; reindexa las carpetas tocadas)
  copy   CARPETA_DESTINO FICHERO… [--create] [--no-index] [--json]    Copia, igual
  undo   [--json]                                                     Deshace lo último que se movió o copió (las copias van a la papelera); guarda 30
  folders --json [--base N]                                           Carpetas de las bases con índice, favoritas y recientes (para «ir a»)
  suggest FICHERO… --json                                             Carpetas con documentos parecidos al fichero (hasta 6)
  settings show [--json] | set CLAVE VALOR [--move-content]          Ajustes de este equipo (machine.json): inbox, shared, alias.NOMBRE, web.*, limit.*, text-extensions, names-first
  pdf-merge A.pdf B.pdf… [--out S] | pdf-arrange F --order 3,1,2 [--out S]   Une PDF o reordena (y quita) páginas; el nuevo va al Inbox («(unido)», «(reordenado)»)
  pdf-notes F [--json] [--markdown [--inbox]] [--extract-pages]       Anotaciones de un PDF: lista, Markdown («notas.md») o PDF con solo las páginas anotadas
  similar F [--max 8] [--json]  |  near-duplicates [--threshold 0.65] [--base N] [--json]   Documentos parecidos a uno; grupos de casi iguales (por texto)
  web-token [--remove]                                Crea la clave para subir al Inbox desde atajos o la extensión del navegador (se muestra una vez)
  web-password                                        Fija la contraseña de la interfaz web (solo se guarda su hash, permisos 600)
  serve  --publish NOMBRE… [--port 8787] [--lan] [--downloads]        Interfaz web para el navegador del móvil: solo lectura; por defecto solo este equipo
  trash  FICHERO…                                                     Los manda a la papelera del escritorio (se pueden restaurar)
  primary [--inbox]                                                   Texto seleccionado en pantalla (selección primaria); --inbox lo guarda como .txt en el Inbox
  screenshot [--full] [--out FICHERO.png]                             Captura con Spectacle (región, o pantalla entera con --full); por defecto al Inbox
  ocr    FICHERO [--lang spa+eng+fra] [--max-pages N] [--inbox] [--pdf [--out SALIDA.pdf]]
                                                                      Texto de un PDF escaneado o imagen con Tesseract; --inbox lo guarda como .txt; --pdf escribe «Nombre - OCR.pdf» (en el Inbox, o en --out)

Opciones comunes:  --data CARPETA   (por defecto ~/.local/share/Anaquel o ANAQUEL_DATA)
                   --store CARPETA  (carpeta de los índices; por defecto <data>/Indexes)
Ctrl+C durante «index» pausa: lo hecho queda guardado y la próxima ejecución continúa.";

        static async Task<int> Main(string[] args)
        {
            if (args.Length == 0 || args[0] == "--help" || args[0] == "-h" || args[0] == "help") { Console.WriteLine(Usage); return 0; }

            var command = args[0].ToLowerInvariant();
            var options = Options.Parse(args.Skip(1).ToArray());
            var env = new Env(options.Get("data"), options.Get("store"));
            Anaquel.Config.Dir = env.DataDir;
            Commands.ApplyLimits(env);
            Commands.UseBestTesseractModels(env);

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); Console.Error.WriteLine("\nPausando… (se guarda lo hecho)"); };

            try
            {
                switch (command)
                {
                    case "where": return options.Has("json") ? Commands.WhereJsonOutput(env) : Commands.Where(env);
                    case "extract": return Commands.Extract(env, options);
                    case "index": return await Commands.IndexAsync(env, options, cts.Token);
                    case "search": return await Commands.SearchAsync(env, options, cts.Token);
                    case "names": return Commands.Names(env, options);
                    case "dups": return await Commands.DupsAsync(env, options, cts.Token);
                    case "dups-allow": return Commands.DupsAllow(env, options);
                    case "feeds": return await Commands.FeedsAsync(env, options, cts.Token);
                    case "devonthink": return await Commands.DevonthinkAsync(env, options, cts.Token);
                    case "epub": return await Commands.EpubAsync(env, options, cts.Token);
                    case "ai": return await Commands.AiAsync(env, options, cts.Token);
                    case "summarize": return await Commands.SummarizeAsync(env, options, cts.Token);
                    case "translate": return await Commands.TranslateAsync(env, options, cts.Token);
                    case "ask": return await Commands.AskAsync(env, options, cts.Token);
                    case "rules": return await Commands.RulesAsync(env, options, cts.Token);
                    case "monitor": return await Commands.MonitorAsync(env, options, cts.Token);
                    case "verify": return await Commands.VerifyAsync(env, options, cts.Token);
                    case "audio": return await Commands.AudioAsync(env, options, cts.Token);
                    case "pdf": return await Commands.PdfAsync(env, options, cts.Token);
                    case "capture": return await Commands.CaptureAsync(env, options, cts.Token);
                    case "offline": return await Commands.OfflineAsync(env, options, cts.Token);
                    case "move": return await Commands.TransferAsync(env, options, move: true, cts.Token);
                    case "copy": return await Commands.TransferAsync(env, options, move: false, cts.Token);
                    case "undo": return await Commands.UndoAsync(env, options, cts.Token);
                    case "folders": return Commands.Folders(env, options);
                    case "suggest": return await Commands.SuggestAsync(env, options, cts.Token);
                    case "reindex": return await Commands.ReindexAsync(env, options, cts.Token);
                    case "bases": return Commands.BasesCommand(env, options);
                    case "favorites": return Commands.Favorites(env, options);
                    case "searches": return await Commands.SearchesAsync(env, options, cts.Token);
                    case "info": return Commands.Info(env, options);
                    case "ocr": return await Commands.OcrAsync(env, options, cts.Token);
                    case "trash": return await Commands.TrashAsync(env, options, cts.Token);
                    case "pdf-info": return Commands.PdfInfo(env, options);
                    case "pdf-rotate": return Commands.PdfRotate(env, options);
                    case "pdf-extract": return Commands.PdfExtract(env, options);
                    case "md-position": return Commands.MdPosition(env, options);
                    case "pdf-position": return Commands.PdfPosition(env, options);
                    case "related": return Commands.RelatedCommand(env, options);
                    case "markdown-page": return Commands.MarkdownPageCommand(env, options);
                    case "pdf-notes-scan": return Commands.PdfNotesScan(env, options, cts.Token);
                    case "pdf-merge": return Commands.PdfMerge(env, options);
                    case "pdf-arrange": return Commands.PdfArrange(env, options);
                    case "pdf-notes": return Commands.PdfNotes(env, options);
                    case "similar": return await Commands.SimilarAsync(env, options, cts.Token);
                    case "near-duplicates": return Commands.NearDuplicates(env, options, cts.Token);
                    case "primary": return await Commands.PrimaryAsync(env, options, cts.Token);
                    case "screenshot": return await Commands.ScreenshotAsync(env, options, cts.Token);
                    case "settings": return Commands.SettingsCommand(env, options);
                    case "web-token": return Commands.WebToken(env, options);
                    case "web-password": return Commands.WebPassword(env, options);
                    case "serve": return await Commands.ServeAsync(env, options, cts.Token);
                    default:
                        Console.Error.WriteLine("Orden desconocida: " + command + "\n\n" + Usage);
                        return 2;
                }
            }
            catch (OperationCanceledException) { return 130; }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }
    }
}
