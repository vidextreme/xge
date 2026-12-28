// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // The Info Cards of the editor's settings, one per option and in the order of their lists.
    internal static class InfoCards
    {
        private static readonly InfoCard[] _collision =
        [
            new("None") { Body = "The model gets no collision mesh." },
            new("Convex Hull")
            {
                Body = "One closed shape stretched around the mesh, like shrink wrap. Hollows and holes are filled.",
                Facts = [new("Good for", "Everything that moves; any body can use it"), new("Weak at", "Rooms, arches and other hollow shapes")],
            },
            new("Convex Hull and Triangle Mesh")
            {
                Body = "The hull, and the exact triangles as well. Static and kinematic bodies can use the triangles; dynamic ones use the hull.",
                Facts = [new("Good for", "Floors, buildings and terrain"), new("Weak at", "More memory, slower to build")],
            },
        ];

        private static readonly InfoCard[] _whilePlaying =
        [
            new("Ignore") { Body = "The running play goes on; the new Play does nothing.", Facts = [new("Good for", "Flows that must finish once started")] },
            new("Restart") { Body = "The running play stops and starts over from the beginning.", Facts = [new("Good for", "Effects that follow the latest event")] },
            new("Play Again") { Body = "Another play starts beside the running one. Both run to their own end.", Facts = [new("Good for", "Short flows that may overlap")] },
        ];

        private static readonly InfoCard[] _letters =
        [
            new("Automatic")
            {
                Body = "Picks per text:\n- Distance fields in the scene, with an outline or a shadow, and when letters grow\n- Pictures otherwise",
                Facts = [new("Good for", "Most fonts")],
            },
            new("Bitmap")
            {
                Body = "Each letter is a picture, drawn at the size it is shown.",
                Facts = [new("Good for", "Small text, where it is the sharpest"), new("Weak at", "Text that grows or turns")],
            },
            new("Distance field")
            {
                Body = "Each letter stores how far every point is from its edge, so one picture serves every size.",
                Facts = [new("Good for", "Text in the scene, outlines, letters that grow"), new("Weak at", "Fine details of small letters")],
            },
        ];

        private static readonly InfoCard _forward = new("Forward")
        {
            Body = "Lights each surface as it draws it.",
            Facts = [new("Good for", "Simple scenes, transparent surfaces"), new("Weak at", "Hidden surfaces are lit too")],
        };

        private static readonly InfoCard _deferred = new("Deferred")
        {
            Body = "1. Writes colour, normal and roughness of the nearest surfaces into textures, the G-buffer.\n2. Lights each pixel once.",
            Facts = [new("Good for", "Many lights, many overlapping surfaces"), new("Weak at", "More memory; transparent surfaces are still drawn forward")],
        };

        public static void Register()
        {
            InfoCard.LinkOpener = FileManager.OpenLink;
            EnumCards.Set(new Dictionary<ShadowProjection, InfoCard>
            {
                [ShadowProjection.CubeMap] = new("Cube Map")
                {
                    Body = "Six flat shadow maps, one along each world axis, like the sides of a box around the light.",
                    Facts =
                    [
                        new("Shadow maps", "6"),
                        new("Good for", "Every scene; shadows are exact"),
                        new("Weak at", "Objects near several sides are drawn several times"),
                    ],
                },
                [ShadowProjection.DualParaboloid] = new("Dual Paraboloid")
                {
                    Body = "Two curved shadow maps, one looking up and one down, each covering half of everything around the light. Only the corners of triangles are bent, not their edges.",
                    Facts =
                    [
                        new("Shadow maps", "2, each twice as wide"),
                        new("Good for", "Many objects with finely split meshes"),
                        new("Weak at", "Large floors and walls of a few triangles get wrong shadows or none"),
                    ],
                },
            });
        }

        public static InfoCard? Collision(int index) => At(_collision, index);

        public static InfoCard? WhilePlaying(int index) => At(_whilePlaying, index);

        public static InfoCard? Letters(int index) => At(_letters, index);

        public static InfoCard? Pipeline(string name) => name switch
        {
            "Forward" => _forward,
            "Deferred" => _deferred,
            _ => null,
        };

        private static InfoCard? At(InfoCard[] cards, int index) => index >= 0 && index < cards.Length ? cards[index] : null;
    }
}
