// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace xg.editor
{
    // An ASC CDL (color decision list): out = (in * Slope + Offset) ^ Power per channel, then Saturation. Read from and written to
    // .cdl, .cc and .ccc files. The files don't say which color space the numbers are for.
    public sealed class ColorDecision
    {
        public const string Extensions = "cdl;cc;ccc";
        private const string Namespace = "urn:ASC:CDL:v1.2";

        public float[] Slope { get; init; } = [1.0f, 1.0f, 1.0f];
        public float[] Offset { get; init; } = [0.0f, 0.0f, 0.0f];
        public float[] Power { get; init; } = [1.0f, 1.0f, 1.0f];
        public float Saturation { get; init; } = 1.0f;
        public string Id { get; init; } = string.Empty;

        // Every correction in the file, in its order. Throws InvalidDataException with what is wrong.
        public static List<ColorDecision> Parse(string text)
        {
            XDocument document;
            try
            {
                using XmlReader reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                document = XDocument.Load(reader);
            }
            catch (XmlException e)
            {
                throw new InvalidDataException("not a CDL file: " + e.Message);
            }
            List<ColorDecision> decisions = Named(document, "ColorCorrection").Select(Read).ToList();
            return decisions.Count > 0 ? decisions : throw new InvalidDataException("the file has no ColorCorrection");
        }

        // The file for the extension: .cc one correction, .ccc a collection, anything else a decision list.
        public string Write(string extension)
        {
            XNamespace ns = Namespace;
            XElement correction = new(ns + "ColorCorrection",
                Id.Length > 0 ? new XAttribute("id", Id) : null,
                new XElement(ns + "SOPNode",
                    new XElement(ns + "Slope", Text(Slope)),
                    new XElement(ns + "Offset", Text(Offset)),
                    new XElement(ns + "Power", Text(Power))),
                new XElement(ns + "SatNode", new XElement(ns + "Saturation", Text(Saturation))));
            XElement root = extension.TrimStart('.').ToLowerInvariant() switch
            {
                "cc" => correction,
                "ccc" => new XElement(ns + "ColorCorrectionCollection", correction),
                _ => new XElement(ns + "ColorDecisionList", new XElement(ns + "ColorDecision", correction)),
            };
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + root.ToString().ReplaceLineEndings("\n") + "\n";
        }

        private static ColorDecision Read(XElement correction)
        {
            XElement? sop = Named(correction, "SOPNode").FirstOrDefault();
            XElement? sat = Named(correction, "SatNode").FirstOrDefault();
            ColorDecision decision = new()
            {
                Id = (string?)correction.Attribute("id") ?? string.Empty,
                Slope = Numbers(sop, "Slope", 3) ?? [1.0f, 1.0f, 1.0f],
                Offset = Numbers(sop, "Offset", 3) ?? [0.0f, 0.0f, 0.0f],
                Power = Numbers(sop, "Power", 3) ?? [1.0f, 1.0f, 1.0f],
                Saturation = Numbers(sat, "Saturation", 1)?[0] ?? 1.0f,
            };
            if (decision.Slope.Any(v => v < 0.0f))
                throw new InvalidDataException("Slope is below 0");
            if (decision.Power.Any(v => v <= 0.0f))
                throw new InvalidDataException("Power has to be above 0");
            if (decision.Saturation < 0.0f)
                throw new InvalidDataException("Saturation is below 0");
            return decision;
        }

        private static IEnumerable<XElement> Named(XContainer parent, string name) =>
            parent.Descendants().Where(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));

        private static float[]? Numbers(XElement? parent, string name, int count)
        {
            if (parent is null || Named(parent, name).FirstOrDefault() is not { } element)
                return null;
            string[] parts = element.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            float[] values = new float[count];
            bool valid = parts.Length == count;
            for (int i = 0; valid && i < count; i++)
                valid = float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) && float.IsFinite(values[i]);
            return valid ? values : throw new InvalidDataException($"{name} should be {count} number(s), not \"{element.Value.Trim()}\"");
        }

        private static string Text(params float[] values) =>
            string.Join(' ', values.Select(v => v.ToString(CultureInfo.InvariantCulture)));
    }
}
