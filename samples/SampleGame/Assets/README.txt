SampleGame: a tour of the engine's features. Open Scenes/Showcase, press Play, and select the actors named below.

Scene groups (Hierarchy)
  Parenting       Sun > Planet > Moon: child actors move with their parent. Props is a group nested in a group.
  Archetypes      Tower Ring: five actors driven by Archetypes/Tower.xco, spun by their parent (RingSpinner).
                  Blocky: a character archetype (Characters/Blocky) that also has a Bobber.
  Mesh Renderers  Built-in meshes with the default material, Materials/Red, Blue and Tinted
                  (Tinted uses the project's own shader, Shaders/surface.tinted.hlsl).
  Scripts         Spinning Cube (OnUpdate) and Bobbers (OnDataUpdate).
  Render Textures Mirror Camera draws into RenderTextures/Mirror.xrt (its Target is Render texture), and Mirror shows
                  it through Materials/Mirror.xcm, whose shader (Shaders/surface.mirror.hlsl) flips it like a mirror.
                  The camera renders only while something reads the texture: clear the Mirror's Model and nothing
                  does, so the camera is skipped.
                  Select Mirror.xrt to change its size or update mode and to see a live preview.
  Volumes         Global Look applies Profiles/Warm.xpp everywhere; Noir Zone is a box around the Mirror Camera with
                  Profiles/Noir.xpp at a higher priority, so the mirror shows the room in black and white with a
                  stronger, softer bloom. A profile
                  overrides render feature settings by name; select one to edit it. Volumes blend per camera.
  Main Camera     The Game panel and Standalone play render through it.

Render features (the Scene and Game panels, no actor to select)
  A bloom before the output transform, then a light colour adjustment and a soft vignette, added by PostEffects.cs
  when the scripts load.
  Pipelines/Showcase.xrp is the project's pipeline (Project Settings > Rendering): double-click it for the Pipeline
  Editor. The three effects from PostEffects.cs show there as "Added by Code"; select one to change its settings,
  which the pipeline stores and applies each time the scripts add the instance (right-click a setting to go back to
  the code's value). The pipeline also arranges two features of its own, turned off so they don't stack on
  PostEffects.cs: "Game Grade" runs in Game views only and turns off at the Low tier; "Soft Vignette" needs the
  Medium tier and is stronger at High. The engine runs the pipeline, so Play Standalone runs it too.

Scripts (runtime; everything under Assets except Editor folders)
  Hello.cs           [GameInit] / [GameUpdate] / [GameShutdown] static hooks.
  Spinner.cs         IComponentUpdate<T>: a per-object OnUpdate. See Spinning Cube, Sun.
  RingSpinner.cs     OnUpdate over the actor's children (ActorTree.GetChildren). See Tower Ring.
  Orbiter.cs         Orbits around the parent. [InspectorButton] methods, an [Angle] field and IDrawGizmos (draws its orbit in the Scene view). See Planet, Moon.
  Bobber.cs          ComponentDataSet + IComponentDataUpdate: ECS-style OnDataUpdate. See Bobbers, Blocky.
  AngleAttribute.cs  A PropertyAttribute; its drawer is Editor/AngleDrawer.cs.
  Wave.cs            A struct with its own drawer, Editor/WaveDrawer.cs.
  ColorAdjust.cs     A render feature with settings (RenderFeature<TSettings>, [Setting] ranges, defaults from the
                     struct's constructor). Its pass shader is Shaders/pass.coloradjust.hlsl (//@pass fullscreen).
  Vignette.cs        Another one: Vector2 and Color settings. Shader: Shaders/pass.vignette.hlsl.
  FullscreenPass.cs  The fullscreen pass both use: read the view colour, draw into a new texture, copy it back.
  PassShader.cs      Loads a pass shader asset by its GUID for a feature.
  Bloom.cs           A glow on the HDR colour from the engine's built-in filters: its own threshold pass
                     (Shaders/pass.bloom.hlsl), then builder.Downsample, Blur and Upsample over a mip chain.
  PostEffects.cs     Adds an instance of each with settings at [GameInit], and again at [GameReload].

Editor scripts (Editor folders; editor only, never in a game build): see Editor/README.txt.
