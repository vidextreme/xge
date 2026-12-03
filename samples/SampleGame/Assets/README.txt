SampleGame: a tour of the engine's features. Open Scenes/Showcase, press Play, and select the actors named below.

Scene groups (Hierarchy)
  Parenting       Sun > Planet > Moon: child actors move with their parent. Props is a group nested in a group.
  Archetypes      Tower Ring: five actors driven by Archetypes/Tower.xco, spun by their parent (RingSpinner).
                  Blocky: a character archetype (Characters/Blocky) that also has a Bobber.
  Mesh Renderers  Built-in meshes with the default material, Materials/Red, Blue and Tinted
                  (Tinted uses the project's own shader, Shaders/surface.tinted.hlsl).
  Scripts         Spinning Cube (OnUpdate) and Bobbers (OnDataUpdate).
  Main Camera     The Game panel and Standalone play render through it.

Scripts (runtime; everything under Assets except Editor folders)
  Hello.cs           [GameInit] / [GameUpdate] / [GameShutdown] static hooks.
  Spinner.cs         IComponentUpdate<T>: a per-object OnUpdate. See Spinning Cube, Sun.
  RingSpinner.cs     OnUpdate over the actor's children (ActorTree.GetChildren). See Tower Ring.
  Orbiter.cs         Orbits around the parent. [InspectorButton] methods and an [Angle] field. See Planet, Moon.
  Bobber.cs          ComponentDataSet + IComponentDataUpdate: ECS-style OnDataUpdate. See Bobbers, Blocky.
  AngleAttribute.cs  A PropertyAttribute; its drawer is Editor/AngleDrawer.cs.
  Wave.cs            A struct with its own drawer, Editor/WaveDrawer.cs.

Editor scripts (Editor folders; editor only, never in a game build): see Editor/README.txt.
