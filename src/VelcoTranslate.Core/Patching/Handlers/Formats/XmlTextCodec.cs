using System.Xml;
using System.Xml.Linq;
using VelcoTranslate.Core.Patching.Models;

namespace VelcoTranslate.Core.Patching.Handlers.Formats;

internal static class XmlTextCodec
{
    private static readonly XmlReaderSettings SafeReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null
    };

    public static void Extract(string content, string relPath, List<PatchEntry> entries)
    {
        XDocument doc = LoadSafe(content);
        if (doc.Root is null)
        {
            return;
        }

        TraverseForExtract(doc.Root, $"/{doc.Root.Name.LocalName}[0]", relPath, entries);
    }

    public static (int Updated, string? Content) Inject(
        DetectedFileText detected,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        XDocument doc = LoadSafe(detected.Content);
        if (doc.Root is null)
        {
            return (0, null);
        }

        int updated = TraverseForInject(doc.Root, $"/{doc.Root.Name.LocalName}[0]", relPath, translations);
        if (updated == 0)
        {
            return (0, null);
        }

        string body = doc.ToString(SaveOptions.DisableFormatting);
        string serialized = doc.Declaration is not null
            ? doc.Declaration.ToString() + detected.NewLine + body
            : body;

        serialized = PatchFileSystem.NormalizeNewLines(serialized, detected.NewLine);
        if (detected.Content.EndsWith('\n') && !serialized.EndsWith('\n'))
        {
            serialized += detected.NewLine;
        }

        return (updated, serialized);
    }

    private static XDocument LoadSafe(string content)
    {
        using var stringReader = new StringReader(content);
        using var xmlReader = XmlReader.Create(stringReader, SafeReaderSettings);
        return XDocument.Load(xmlReader, LoadOptions.PreserveWhitespace);
    }

    private static void TraverseForExtract(XElement element, string path, string relPath, List<PatchEntry> entries)
    {
        if (!element.HasElements)
        {
            if (!string.IsNullOrWhiteSpace(element.Value))
            {
                entries.Add(new PatchEntry($"{relPath}::xml:{path}", element.Value, relPath));
            }

            return;
        }

        int childIndex = 0;
        foreach (XElement child in element.Elements())
        {
            TraverseForExtract(child, $"{path}/{child.Name.LocalName}[{childIndex}]", relPath, entries);
            childIndex++;
        }
    }

    private static int TraverseForInject(
        XElement element,
        string path,
        string relPath,
        IReadOnlyDictionary<string, string> translations)
    {
        if (!element.HasElements)
        {
            string key = $"{relPath}::xml:{path}";
            if (!string.IsNullOrWhiteSpace(element.Value) && translations.TryGetValue(key, out string? translated))
            {
                if (element.Nodes().OfType<XCData>().Any())
                {
                    element.ReplaceNodes(new XCData(translated));
                }
                else
                {
                    element.Value = translated;
                }

                return 1;
            }

            return 0;
        }

        int updated = 0;
        int childIndex = 0;
        foreach (XElement child in element.Elements())
        {
            updated += TraverseForInject(child, $"{path}/{child.Name.LocalName}[{childIndex}]", relPath, translations);
            childIndex++;
        }

        return updated;
    }
}
