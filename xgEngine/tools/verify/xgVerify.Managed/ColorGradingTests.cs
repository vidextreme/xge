// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

internal static partial class Program
{
    private static void TestColorDecision()
    {
        ColorDecision grade = new()
        {
            Id = "Sunny & <warm>",
            Slope = [1.1f * 0.95f, 1.0f / 3.0f, 0.92f],
            Offset = [-0.0123456f, 1e-7f, 0.05f],
            Power = [0.8f, 1.0f, 1.2345678f],
            Saturation = 1.15f,
        };
        foreach (string extension in new[] { ".cdl", ".cc", ".ccc" })
        {
            List<ColorDecision> read = ColorDecision.Parse(grade.Write(extension));
            Check(read.Count == 1 && read[0].Slope.SequenceEqual(grade.Slope) && read[0].Offset.SequenceEqual(grade.Offset)
                && read[0].Power.SequenceEqual(grade.Power) && read[0].Saturation == grade.Saturation && read[0].Id == grade.Id, extension + " round trip");
        }

        const string two = """
            <ColorCorrectionCollection xmlns="urn:ASC:CDL:v1.01">
              <ColorCorrection id="a"><SOPNode><Description>x</Description><Slope>1 2 3</Slope><Offset>
                0 0.1	-0.2</Offset><Power>1 1 1</Power></SOPNode></ColorCorrection>
              <ColorCorrection id="b"><SATNode><Saturation>0.5</Saturation></SATNode></ColorCorrection>
            </ColorCorrectionCollection>
            """;
        List<ColorDecision> both = ColorDecision.Parse(two);
        Check(both.Count == 2 && both[0].Slope[2] == 3.0f && both[0].Offset[2] == -0.2f && both[0].Saturation == 1.0f, "collection, SOP only");
        Check(both[1].Id == "b" && both[1].Slope[0] == 1.0f && both[1].Saturation == 0.5f, "collection, saturation only");

        static string One(string sop) => $"<ColorCorrection><SOPNode>{sop}</SOPNode></ColorCorrection>";
        foreach (string bad in new[] { "", "hello", "<a/>", One("<Slope>1 1</Slope>"), One("<Slope>1 x 1</Slope>"), One("<Slope>-1 1 1</Slope>"),
            One("<Power>0 1 1</Power>"), One("<Offset>NaN 0 0</Offset>"), "<!DOCTYPE a [<!ENTITY b \"c\">]><a>&b;</a>" })
        {
            bool refused = false;
            try
            {
                ColorDecision.Parse(bad);
            }
            catch (InvalidDataException)
            {
                refused = true;
            }
            Check(refused, "refuses " + bad);
        }
    }
}
