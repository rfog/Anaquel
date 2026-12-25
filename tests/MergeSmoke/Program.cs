using System;
using System.Text.Json.Nodes;
using Anaquel;

/// <summary>The shared-settings merge: a computer publishes only what it changed; the rest follows the file.</summary>
static class Program
{
    static int failures;

    static void Check(string what, JsonNode actual, string expectedJson)
    {
        var ok = JsonNode.DeepEquals(actual, JsonNode.Parse(expectedJson));
        Console.WriteLine((ok ? "OK    " : "FALLO ") + what + (ok ? "" : "\n      obtenido  " + actual?.ToJsonString() + "\n      esperado  " + JsonNode.Parse(expectedJson).ToJsonString()));
        if (!ok) failures++;
    }

    static JsonNode J(string json) => JsonNode.Parse(json);

    static int Main()
    {
        // The reported case: computer B loaded the file before A set the folder, and later saves something unrelated.
        Check("otro equipo puso la carpeta, este solo cambio las bases → se conserva la carpeta",
            SharedMerge.Merge(
                J(@"{""Audio"":{""Input"":""A"",""Processed"":""""},""Bases"":[""x""]}"),            // what B last knew
                J(@"{""Audio"":{""Input"":""A"",""Processed"":""""},""Bases"":[""x"",""y""]}"),       // B now: added a base
                J(@"{""Audio"":{""Input"":""A"",""Processed"":""P""},""Bases"":[""x""]}")),            // disk: A set Processed
            @"{""Audio"":{""Input"":""A"",""Processed"":""P""},""Bases"":[""x"",""y""]}");

        Check("nada cambiado aqui → queda lo del disco",
            SharedMerge.Merge(J(@"{""a"":1,""b"":{""c"":2}}"), J(@"{""a"":1,""b"":{""c"":2}}"), J(@"{""a"":5,""b"":{""c"":7}}")),
            @"{""a"":5,""b"":{""c"":7}}");

        Check("cambiado aqui y en el disco → gana lo de este equipo",
            SharedMerge.Merge(J(@"{""a"":1}"), J(@"{""a"":2}"), J(@"{""a"":3}")),
            @"{""a"":2}");

        Check("cada equipo cambia un campo distinto del mismo bloque → se conservan los dos",
            SharedMerge.Merge(
                J(@"{""Audio"":{""Input"":""A"",""Processed"":""""}}"),
                J(@"{""Audio"":{""Input"":""B"",""Processed"":""""}}"),     // here: Input changed
                J(@"{""Audio"":{""Input"":""A"",""Processed"":""P""}}")),   // other computer: Processed
            @"{""Audio"":{""Input"":""B"",""Processed"":""P""}}");

        Check("una propiedad nueva solo en el disco (otra version) se conserva",
            SharedMerge.Merge(J(@"{""a"":1}"), J(@"{""a"":1}"), J(@"{""a"":1,""nueva"":true}")),
            @"{""a"":1,""nueva"":true}");

        Check("una propiedad nueva solo aqui se publica",
            SharedMerge.Merge(J(@"{""a"":1}"), J(@"{""a"":1,""mia"":""x""}"), J(@"{""a"":1}")),
            @"{""a"":1,""mia"":""x""}");

        Check("una lista cambiada aqui va entera (la de este equipo)",
            SharedMerge.Merge(J(@"{""l"":[1]}"), J(@"{""l"":[1,2]}"), J(@"{""l"":[1,9]}")),
            @"{""l"":[1,2]}");

        Check("una lista no tocada aqui sigue la del disco",
            SharedMerge.Merge(J(@"{""l"":[1]}"), J(@"{""l"":[1]}"), J(@"{""l"":[1,9]}")),
            @"{""l"":[1,9]}");

        Check("vaciar un valor a proposito aqui tambien se publica",
            SharedMerge.Merge(J(@"{""a"":""P""}"), J(@"{""a"":""""}"), J(@"{""a"":""P""}")),
            @"{""a"":""""}");

        Check("sin fichero en el disco → lo de este equipo",
            SharedMerge.Merge(J(@"{""a"":1}"), J(@"{""a"":2}"), null),
            @"{""a"":2}");

        // Keys written by the Mac port that SharedSettings does not have (anotado el 27/10/2026)
        Check("claves del Mac en la raiz y anidadas sobreviven a un cambio de este equipo",
            SharedMerge.Merge(
                J(@"{""Bases"":[""x""],""Audio"":{""Input"":""A""}}"),
                J(@"{""Bases"":[""x"",""y""],""Audio"":{""Input"":""B""}}"),
                J(@"{""Bases"":[""x""],""Audio"":{""Input"":""A"",""MacOnly"":1},""CloudManagedBases"":[""{Nube}/D""],""MacOcrEnabled"":true}")),
            @"{""Bases"":[""x"",""y""],""Audio"":{""Input"":""B"",""MacOnly"":1},""CloudManagedBases"":[""{Nube}/D""],""MacOcrEnabled"":true}");

        Check("sin baseline (Overlay): gana este equipo y se conservan las claves del Mac",
            SharedMerge.Overlay(
                J(@"{""a"":1,""Ocr"":{""Active"":[""es""],""MacEngine"":""vision""},""MacInboxRules"":[{""n"":1}]}"),
                J(@"{""a"":2,""Ocr"":{""Active"":[""en""]}}")),
            @"{""a"":2,""Ocr"":{""Active"":[""en""],""MacEngine"":""vision""},""MacInboxRules"":[{""n"":1}]}");

        Check("lista de feeds cambiada aqui: los feeds iguales conservan sus campos del Mac",
            SharedMerge.Merge(
                J(@"{""FeedSources"":[{""Name"":""A"",""Url"":""u1""}]}"),
                J(@"{""FeedSources"":[{""Name"":""A"",""Url"":""u1""},{""Name"":""B"",""Url"":""u2""}]}"),
                J(@"{""FeedSources"":[{""Name"":""A"",""Url"":""u1"",""MacFolder"":""f""}]}")),
            @"{""FeedSources"":[{""Name"":""A"",""Url"":""u1"",""MacFolder"":""f""},{""Name"":""B"",""Url"":""u2""}]}");

        Check("regla editada aqui (misma identidad): toma lo de aqui y conserva sus campos del Mac",
            SharedMerge.Merge(
                J(@"{""Rules"":{""Items"":[{""Name"":""R"",""Enabled"":true}]}}"),
                J(@"{""Rules"":{""Items"":[{""Name"":""R"",""Enabled"":false}]}}"),
                J(@"{""Rules"":{""Items"":[{""Name"":""R"",""Enabled"":true,""MacTag"":""t""}]}}")),
            @"{""Rules"":{""Items"":[{""Name"":""R"",""Enabled"":false,""MacTag"":""t""}]}}");

        Check("elemento quitado aqui desaparece aunque tuviera campos del Mac",
            SharedMerge.Merge(
                J(@"{""l"":[{""Name"":""A""},{""Name"":""B""}]}"),
                J(@"{""l"":[{""Name"":""B""}]}"),
                J(@"{""l"":[{""Name"":""A"",""m"":1},{""Name"":""B"",""m"":2}]}")),
            @"{""l"":[{""Name"":""B"",""m"":2}]}");

        Console.WriteLine(failures == 0 ? "TODO OK" : failures + " FALLO(S)");
        return failures == 0 ? 0 : 1;
    }
}
