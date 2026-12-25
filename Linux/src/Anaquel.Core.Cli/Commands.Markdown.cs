using System;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Anaquel.Feeds;

namespace Anaquel.Core.Cli
{
    internal static partial class Commands
    {
        /// <summary>The user's own style for Markdown pages (config, shared like the Windows app's <c>MarkdownCss</c>); empty = the built-in one.</summary>
        static string MarkdownCssOf(Env env) => LoadConfigNode(env)["MarkdownCss"] is JsonValue v && v.TryGetValue<string>(out var css) && !string.IsNullOrWhiteSpace(css) ? css : null;

        /// <summary>«markdown-page FICHERO»: the note as a page (Markdig, sanitised, with its style and a contents list), printed as HTML for the preview.</summary>
        public static int MarkdownPageCommand(Env env, Options o)
        {
            if (o.Words.Count == 0) { Console.Error.WriteLine("Uso: markdown-page FICHERO.md"); return 2; }
            var path = Path.GetFullPath(o.Words[0]);
            if (!File.Exists(path)) { Console.Error.WriteLine("No existe " + path); return 2; }
            var text = File.ReadAllText(path, new UTF8Encoding(false));
            Console.Write(MarkdownView.ToPage(text, Path.GetFileNameWithoutExtension(path), MarkdownCssOf(env), contents: true, reading: o.Get("reading")));
            return 0;
        }
    }
}
