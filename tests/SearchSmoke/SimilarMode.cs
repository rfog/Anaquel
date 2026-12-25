using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Anaquel.Search;
using Anaquel.Search.Extraction;
using Anaquel.Search.Indexing;
using Anaquel.Search.Searching;

/// <summary>Builds a small Spanish corpus in a temp folder, indexes it and asks where some new documents should go.</summary>
static class SimilarMode
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "anaquel-similar");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        var corpus = new Dictionary<string, string>
        {
            [@"Facturas\factura-luz-enero.txt"] = "Factura de electricidad enero. Importe total a pagar 84,20 euros con IVA incluido. Cliente titular del contrato, potencia contratada y consumo en kWh.",
            [@"Facturas\factura-agua-marzo.txt"] = "Factura del suministro de agua, marzo. Importe base, IVA y total a pagar. Datos del cliente y lectura del contador.",
            [@"Facturas\recibo-internet.txt"] = "Recibo mensual de internet y telefono. Importe total con IVA, fecha de cargo en cuenta y datos del cliente.",
            [@"Recetas\tarta-de-queso.txt"] = "Tarta de queso al horno. Ingredientes: queso crema, huevos, azucar, nata. Mezclar y hornear cuarenta minutos a ciento ochenta grados.",
            [@"Recetas\lentejas.txt"] = "Lentejas estofadas con verduras. Ingredientes: lentejas, zanahoria, cebolla, pimiento. Cocer a fuego lento una hora.",
            [@"Recetas\bizcocho.txt"] = "Bizcocho de yogur. Ingredientes: yogur, harina, azucar, huevos, aceite. Hornear a ciento setenta grados.",
            [@"Viajes\itinerario-roma.txt"] = "Itinerario del viaje a Roma. Vuelo de ida, hotel cerca del Coliseo, visita al Vaticano y reserva de museos.",
            [@"Viajes\reserva-hotel-lisboa.txt"] = "Reserva de hotel en Lisboa. Check-in por la tarde, vuelo de vuelta el domingo, visita a Belem.",
            [@"Inbox\nueva-factura.txt"] = "Factura de gas natural abril. Importe total a pagar con IVA. Cliente titular, lectura del contador y consumo.",
            [@"Inbox\horno.txt"] = "Pan casero al horno. Ingredientes: harina, agua, sal, levadura. Amasar y hornear a doscientos grados.",
            [@"Inbox\vacio.txt"] = "",
            [@"Inbox\tema-raro.txt"] = "Cromatografia de gases con detector de ionizacion de llama aplicada a hidrocarburos aromaticos policiclicos.",
        };
        foreach (var kv in corpus)
        {
            var path = Path.Combine(root, kv.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, kv.Value);
        }

        var storage = Path.Combine(root, "_index");
        var indexer = new FolderIndexer(ExtractorRegistry.CreateDefault());
        var def = new IndexDefinition { Name = "Base", BaseRoot = Path.Combine(root) };
        var dir = IndexLocator.GetIndexDirectory(storage, def);
        // Index only the filed folders, as the app does (the Inbox is not a destination)
        var filed = new IndexDefinition { Name = "Base", BaseRoot = root, IncludedFolders = new List<string> { "Facturas", "Recetas", "Viajes" } };
        indexer.UpdateAsync(filed, root, dir, false, null, CancellationToken.None).GetAwaiter().GetResult();

        var service = new SimilarityService();
        var targets = new[] { new SearchTarget("Base", dir, root) };
        var extractors = ExtractorRegistry.CreateDefault();
        foreach (var name in new[] { "nueva-factura.txt", "horno.txt", "vacio.txt", "tema-raro.txt" })
        {
            var full = Path.Combine(root, "Inbox", name);
            var text = extractors.TryGet(".txt", out var ex) ? ex.ExtractFile(full) : "";
            var result = service.SuggestAsync(targets, text, name,
                new HashSet<string>(new[] { full }, StringComparer.OrdinalIgnoreCase),
                new HashSet<string>(new[] { Path.Combine(root, "Inbox") }, StringComparer.OrdinalIgnoreCase), 5).GetAwaiter().GetResult();
            Console.WriteLine(name + " ->");
            if (result.Count == 0) Console.WriteLine("    (sin sugerencias)");
            foreach (var s in result)
                Console.WriteLine("    " + Path.GetFileName(s.Folder) + "  score=" + s.Score.ToString("0.000") + "  n=" + s.Count + "  [" + string.Join(", ", s.Examples) + "]");
        }
    }
}
