# XGE Audio

> Status: current implementation (2026-12). Future work is listed at the end. See the [README](../README.md) for the overall status table.

`xg::AudioSystem` plays sound. It is backend-neutral and lives in `xgCore`; the mixing happens in a backend DLL that `EngineConfig` names, the same way the renderer and physics are chosen. The only backend today is `xgAudioMiniaudio` ([miniaudio](https://github.com/mackron/miniaudio) 0.11.26, vendored in `xgEngine/3rdparty/miniaudio`). The interface is made so that FMOD or Wwise can be added as another backend.

| Piece | State |
|---|---|
| Clips (`.wav`, `.ogg`, `.mp3`, `.flac`), streaming, audio events with variations | Working |
| `xg.AudioSource` and `xg.AudioListener`: distance, cones, Doppler | Working |
| Buses, priorities, voice limits, the Audio Mixer | Working |
| Walls: occlusion and transmission through physics materials | Working |
| Reverb zones and portals | Working |
| Audio panel, level meter in the status bar | Working |
| FMOD and Wwise backends, HRTF, reflections | Planned |

---

## Configuration

```json
"EngineConfig": {
    "PhysicsModule": "xgPhysicsJolt",
    "AudioModule": "xgAudioMiniaudio"
}
```

- Leave `AudioModule` empty for no sound: every call still works and does nothing (`Audio.IsAvailable` is false).
- Walls and portals cast rays against colliders, so they need a `PhysicsModule`. Without one, 3D sounds are never muffled.
- `XG_AUDIO_RENDER=<file.wav>` in the environment writes the mix to a file instead of playing it. Tests use it, and it works without a sound card.

## Playing a sound

Drop a sound file into `Assets`. It is an **audio event** at once, and its Event ID is the file's name. Select it to set its volume, pitch, loop, distances and bus, or to use it as a **variation** of an event you make in **Audio Events** (Tools > Audio > Panels). An event with variations picks one each time by weight, with a random volume and pitch from its ranges.

```csharp
public AudioEvent Step;                             // picked in the Inspector

Step.Play(Actor);                                   // 3D, follows the actor
Audio.PlayOneShot("Explosion", position);           // 3D, by Event ID, at a point
AudioPlay music = Audio.Play("MenuMusic");
music.Stop(fadeSeconds: 1.5f);
```

An event marked 2D stays 2D however it is played. `AudioPlay` is a small handle: `IsPlaying`, `Pause`, `Resume` and `Stop` are safe to call after the sound has ended.

Load Type on a clip decides how it is kept: **Decompressed** for short sounds, **Streamed** for music and long ambience (read in pieces while it plays).

## Sources and the listener

| Component | What it does |
|---|---|
| `AudioListener` | Where the scene is heard from. The highest Priority is used; without one, the main camera |
| `AudioSource` | Plays an event at its actor: Play On Start, Loop, Volume, Pitch, distances, a cone, Doppler, Priority |

Sources are silent in edit mode. The Audio Preview card under an Audio Source plays its event without entering Play.

## Mixer

Buses form a tree under **Master**. Each has a volume, mute, solo and a limit on how many sounds it plays at once. Edit them in the **Audio Mixer** panel; they are saved in `ProjectSettings/Audio.json` and go into a player build.

```csharp
AudioMixer.SetVolume("Music", 0.5f);                // an options menu
```

When more sounds play than Max Voices allows, the least important ones go silent and keep their place. They return when there is room again.

## Walls

Rays from the listener find the colliders in front of each 3D sound. What gets through depends on each collider's [physics material](xge-physics.md): its **Acoustics** card has presets such as Concrete, Wood and Glass. Several walls multiply. The sound gets quieter and duller, and changes ease in over about 0.3 s.

| Audio Source setting | Effect |
|---|---|
| Occlusion | Walls count at all |
| Transmission | Some sound comes through the wall. Off = a wall blocks everything |
| Source Radius | Checks the source's rim too, so half behind a corner is half muffled |

Project Settings > Audio has **Rays Per Frame** (how much work walls may cost; sounds take turns) and **Occlusion Layers** (leave out layers such as foliage). A listener's own body never counts as a wall.

## Reverb zones

A `ReverbZone` is a box or sphere that gives the listener an echo.

| Field | Meaning |
|---|---|
| Size | Box: full extent in metres. Sphere: x is the diameter |
| Blend Distance | How far outside the zone its echo fades to nothing |
| Decay | Seconds for the echo to die away: about 0.3 in a closet, 2 to 4 in a hall |
| Wet | How much echo |
| Priority | Where zones overlap, the highest wins |

The zone around the **listener** decides, so everything heard in the hall echoes like the hall. Walking from one zone to another blends their values. Only 3D sounds echo; music and UI in 2D stay dry.

## Portals

Sound comes around corners through openings. An `AudioPortal` marks one: a doorway, a window, the mouth of a tunnel.

1. Create one with Tools > Audio > Create > **Create Audio Portal** and move it roughly into the opening.
2. Press **Fit to Opening** in the Inspector. It measures the colliders around it and sets the size and position. Or drag the four edges in the Scene view.

A sound behind the wall is then heard from the doorway, louder and clearer than through the wall. Nothing tells a portal that its door is shut: it checks what is in the opening, so a door with a collider muffles it, and a half-open door lets part of the sound through. Strength scales what passes when the opening is clear.

- A sound uses its two best portals. A path through several portals in a row isn't searched.
- Portals change only sounds that a wall blocks. In the open they do nothing.

## Seeing what is heard

- **Audio panel** (Tools > Audio > Panels): every sound now playing with its bus, level and echo; bus meters; voices, rays and the time the audio thread takes.
- **At the Listener**, under an Audio Listener during play: each 3D sound's path (clear, through a wall or through a portal), distance, volume and low-pass.
- **Tools > Audio > Overlays** turns distances, rays, reverb zones and portals on and off in the Scene view. During play a selected source draws its rays: green clear, amber muffled, red blocked, cyan through a portal.
- **Level meter** in the status bar: the Master bus, left channel to the left and right channel to the right. The ends light up red for two seconds when the mix goes over 0 dB, which can crackle: turn something down. Click it for the Audio Mixer.

## Sample

`samples/SampleGame`, scene **AudioRooms**: press Play and listen. A walker carries the listener from a concrete hall with a long echo, through a door that opens, into a small closet where a radio plays. A generator hums outside behind a wooden wall.

## How it works

- `AudioSystemImpl.cpp` keeps sounds, plays, streams and events. `AudioMixing.cpp` keeps the listener, buses, limits, reverb and the values each voice eases towards. `AcousticSolver.cpp` casts the rays.
- The system runs at the end of the frame, after transforms are final, on the main thread. The backend mixes on its own audio thread.
- A miniaudio voice is: sound > two-pole low-pass > pan and Doppler > bus. A second output of the low-pass feeds one shared echo, an eight-line feedback delay network that ends in Master.
- `AudioBackend` and `AudioSystem` are append-only C++ interfaces. The components are native pools: `xg.AudioSource`, `xg.AudioListener`, `xg.ReverbZone` and `xg.AudioPortal`.
- Checks: `tools/verify/xgVerify` (`xgVerify audio`) renders to files and measures them.

## Future design

- An FMOD backend, and the Audio Events editor's middleware mode.
- HRTF, reflections from surfaces and paths through several portals.
