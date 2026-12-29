# XGE Audio

> Status: current implementation (2026-12). Future work is listed at the end. See the [README](../README.md) for the overall status table.

`xg::AudioSystem` plays sound. It is backend-neutral and lives in `xgCore`; the mixing happens in a backend DLL that `EngineConfig` names, the same way the renderer and physics are chosen. The only backend today is `xgAudioMiniaudio` ([miniaudio](https://github.com/mackron/miniaudio) 0.11.26, vendored in `xgEngine/3rdparty/miniaudio`). The interface is made so that FMOD or Wwise can be added as another backend.

| Piece | State |
|---|---|
| Clips (`.wav`, `.ogg`, `.mp3`, `.flac`), streaming, audio events with variations | Working |
| `xg.AudioSource` and `xg.AudioListener`: distance, cones, Doppler | Working |
| Buses, priorities, voice limits, the Audio Mixer | Working |
| Walls: occlusion and transmission through physics materials | Working |
| Reverb and portals | Working |
| Audio panel, level meter in the status bar | Working |
| FMOD and Wwise backends, HRTF, reflections | Planned |

![The AudioRooms sample in play mode: rays from the radio to the listener, and the Audio panel](images/audio-rooms.png)

**Contents:** [Quick start](#quick-start) · [Configuration](#configuration) · [Clips and events](#clips-and-events) · [Sources and the listener](#sources-and-the-listener) · [Mixer](#mixer) · [Walls](#walls) · [Reverb](#reverb) · [Portals](#portals) · [Code samples](#code-samples) · [Seeing what is heard](#seeing-what-is-heard) · [How it works](#how-it-works)

---

## Quick start

1. Drop `Explosion.wav` into `Assets`. It can be played at once as the event `Explosion`.
2. Add an **Audio Listener** to the camera or the player. Without one, the main camera listens.
3. For a sound that belongs to an actor, such as a radio, use Tools > Audio > Create > **Create Audio Source** and pick the event. It plays when you press Play.
4. For a sound that code starts, one line is enough:

```csharp
Audio.PlayOneShot("Explosion", position);
```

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

## Clips and events

![A clip in the Inspector: preview, its audio event and import settings](images/audio-clip.png)

Drop a sound file into `Assets`. It is an **audio event** at once, and its Event ID is the file's name. Select it to set its volume, pitch, loop, distances and bus, or to use it as a **variation** of an event you make in **Audio Events** (Tools > Audio > Panels). An event with variations picks one each time by weight, with a random volume and pitch from its ranges.

```csharp
public AudioEvent Step;                             // picked in the Inspector

Step.Play(Actor);                                   // 3D, follows the actor
Audio.PlayOneShot("Explosion", position);           // 3D, by Event ID, at a point
AudioPlay music = Audio.Play("MenuMusic");
music.Stop(fadeSeconds: 1.5f);
```

![Audio Events: an event with three variations, their share and waveforms](images/audio-events.png)

An event marked 2D stays 2D however it is played. `AudioPlay` is a small handle: `IsPlaying`, `Pause`, `Resume` and `Stop` are safe to call after the sound has ended.

Load Type on a clip decides how it is kept: **Decompressed** for short sounds, **Streamed** for music and long ambience (read in pieces while it plays).

## Sources and the listener

| Component | What it does |
|---|---|
| `AudioListener` | Where the scene is heard from. The highest Priority is used; without one, the main camera |
| `AudioSource` | Plays an event at its actor: Play On Start, Loop, Volume, Pitch, distances, a cone, Doppler, Priority |

Sources are silent in edit mode. The Audio Preview card under an Audio Source plays its event without entering Play.

## Mixer

![The Audio Mixer: buses, faders and level meters](images/audio-mixer.png)

Buses form a tree under **Master**. Each has a volume, mute, solo and a limit on how many sounds it plays at once. Edit them in the **Audio Mixer** panel; they are saved in `ProjectSettings/Audio.json` and go into a player build.

```csharp
AudioMixer.SetVolume("Music", 0.5f);                // an options menu
```

When more sounds play than Max Voices allows, the least important ones go silent and keep their place. They return when there is room again.

## Walls

Rays from the listener find the colliders in front of each 3D sound. What gets through depends on each collider's [physics material](xge-physics.md): its **Acoustics** card has presets such as Concrete, Wood and Glass. Several walls multiply. The sound gets quieter and duller, and changes ease in over about 0.3 s.

![The Acoustics card of a physics material](images/audio-acoustics.png)

**Listen Through** plays a sound as it would be heard behind that material, without entering Play.

| Audio Source setting | Effect |
|---|---|
| Occlusion | Walls count at all |
| Transmission | Some sound comes through the wall. Off = a wall blocks everything |
| Source Radius | Checks the source's rim too, so half behind a corner is half muffled |

Project Settings > Audio has **Rays Per Frame** (how much work walls may cost; sounds take turns) and **Occlusion Layers** (leave out layers such as foliage). A listener's own body never counts as a wall.

## Reverb

The echo of a place is part of its [mood](xge-rendergraph.md#moods-and-mood-zones). Select a mood, a Mood Zone or a scene, open the **Audio** tab and set Reverb to **Override**:

| Value | Meaning |
|---|---|
| Wet | How much echo. 0 is dry |
| Decay | Seconds for the echo to die away: about 0.3 in a closet, 2 to 4 in a hall |

Set to **None**, the mood leaves the echo to what is below it. A mood can hold only an echo, only a look, or both.

Tools > Audio > Create > **Create Mood Zone** adds a box to put around a room. Its Size, Blend Distance and Priority say where the mood applies. The zone around the **listener** decides, so everything heard in the hall echoes like the hall, and walking into another zone blends the two. (The zone's look goes by the camera instead.) Only 3D sounds echo; music and UI in 2D stay dry.

The Audio panel shows what the listener gets now, and the [Mood Map](xge-rendergraph.md#mood-map) where it comes from.

## Portals

Sound comes around corners through openings. An `AudioPortal` marks one: a doorway, a window, the mouth of a tunnel.

![An Audio Portal in a doorway with its edge handles, and Tools > Audio](images/audio-portal.png)

1. Create one with Tools > Audio > Create > **Create Audio Portal** and move it roughly into the opening.
2. Press **Fit to Opening** in the Inspector. It measures the colliders around it and sets the size and position. Or drag the four edges in the Scene view.

A sound behind the wall is then heard from the doorway, louder and clearer than through the wall. Nothing tells a portal that its door is shut: it checks what is in the opening, so a door with a collider muffles it, and a half-open door lets part of the sound through. Strength scales what passes when the opening is clear.

- A sound uses its two best portals. A path through several portals in a row isn't searched.
- Portals change only sounds that a wall blocks. In the open they do nothing.

## Code samples

All of these are ordinary project scripts (`using xg;`, plus `using xg.math;` for vectors).

### A weapon: play events at an actor

Pick the events in the Inspector. Give Shot a few variations in Audio Events and every shot sounds a little different, with no more code.

```csharp
[RequireComponent(typeof(Transform))]
public sealed class Blaster : Component
{
    [Tooltip("Played at the muzzle on every shot")]
    public AudioEvent Shot;

    public AudioEvent Empty;

    public int Ammo = 12;

    public void Fire()
    {
        if (Ammo == 0)
        {
            Empty.Play(Actor);
            return;
        }
        Ammo--;
        Shot.Play(Actor);
    }
}
```

### An engine: change a sound while it plays

Give the Audio Source a looping event and Play On Start. Volume and Pitch follow the component as it changes.

```csharp
[RequireComponent(typeof(AudioSource))]
public sealed class EngineSound : Component, IComponentUpdate<EngineSound>
{
    public float Speed;
    public float TopSpeed = 40.0f;

    public static void OnUpdate(EngineSound engine, float deltaTime)
    {
        if (engine.GetComponent<AudioSource>() is not { } source)
            return;
        float share = Math.Clamp(engine.Speed / engine.TopSpeed, 0.0f, 1.0f);
        source.Pitch = 0.8f + 1.2f * share;
        source.Volume = 0.4f + 0.6f * share;
    }
}
```

### Music: fade from one track to the next

Set the track's Load Type to Streamed. `Stop` on an empty or ended `AudioPlay` does nothing, so the first call needs no check.

```csharp
public static class Music
{
    private static AudioPlay _current;

    public static void ChangeTo(string eventId, float seconds = 2.0f)
    {
        _current.Stop(seconds);
        _current = Audio.Play(eventId, AudioPlayOptions.Default with { Loop = true, Bus = "Music", FadeInSeconds = seconds });
    }
}
```

### An options menu: bus volumes

0 is silent and 1 is the volume set in the Audio Mixer.

```csharp
public static class SoundOptions
{
    public static void SetMusic(float volume) => AudioMixer.SetVolume("Music", volume);

    public static void SetEffects(float volume) => AudioMixer.SetVolume("Effects", volume);
}
```

`Audio.SetPaused(true)` freezes all sound, including the menu's own clicks, and `Audio.SetPaused(false)` carries on from the same place. To freeze only some sounds, use `Pause` and `Resume` on their `AudioPlay`.

### A room made in code: echo and a doorway

For levels built at runtime. The walls also need colliders, or there is nothing to muffle the sound.

```csharp
public static class RoomBuilder
{
    // mood: a .xpp with its Audio part on.
    public static void AddRoomSound(AssetReference mood, Vector3 centre, Vector3 size, Vector3 doorway)
    {
        Actor room = Actor.Create("Room Reverb");
        room.AddTransform().LocalPosition = centre;
        MoodZone zone = room.AddComponent<MoodZone>();
        zone.Mood = mood;
        zone.Shape = MoodZoneShape.Box;
        zone.Size = size;

        Actor opening = Actor.Create("Doorway");
        opening.AddTransform().LocalPosition = doorway;
        opening.AddComponent<AudioPortal>().Size = new Vector2(1.2f, 2.1f);
    }
}
```

### Is this sound muffled?

What the walls do to a sound can be read back, for example to show a subtitle only when a line can be heard clearly.

```csharp
if (Audio.TryGetAcoustics(source.Current, out AudioAcoustics acoustics))
{
    bool muffled = acoustics.DirectGain < 0.5f;     // 1 = clear, 0 = blocked
    bool throughDoorway = acoustics.PortalShare > 0.5f;
}
```

### More options

`AudioPlayOptions` sets everything about one play: `Volume`, `Pitch`, `Loop`, `FadeInSeconds`, `Bus`, `Priority`, `MinDistance`, `MaxDistance`, `SourceRadius`, `NoOcclusion` and others.

```csharp
AudioPlay alarm = Audio.Play("Alarm", AudioPlayOptions.At(position) with { Loop = true, MaxDistance = 80.0f, Priority = 0 });
```

## Seeing what is heard

![The Audio panel](images/audio-panel.png)

- **Audio panel** (Tools > Audio > Panels): every sound now playing with its bus, level and echo; bus meters; voices, rays and the time the audio thread takes.
- **At the Listener**, under an Audio Listener during play: each 3D sound's path (clear, through a wall or through a portal), distance, volume and low-pass.
- **Tools > Audio > Overlays** turns distances, rays and portals on and off in the Scene view. During play a selected source draws its rays: green clear, amber muffled, red blocked, cyan through a portal.
- **Level meter** in the status bar: the Master bus, left channel to the left and right channel to the right. The ends light up red for two seconds when the mix goes over 0 dB, which can crackle: turn something down. Click it for the Audio Mixer.

![The level meter in the status bar](images/audio-level-meter.png)

## Sample

`samples/SampleGame`, scene **AudioRooms**: press Play and listen. A walker carries the listener from a concrete hall with a long echo, through a door that opens, into a small closet where a radio plays. A generator hums outside behind a wooden wall.

## How it works

- `AudioSystemImpl.cpp` keeps sounds, plays, streams and events. `AudioMixing.cpp` keeps the listener, buses, limits, reverb and the values each voice eases towards. `AcousticSolver.cpp` casts the rays.
- The system runs at the end of the frame, after transforms are final, on the main thread. The backend mixes on its own audio thread.
- A miniaudio voice is: sound > two-pole low-pass > pan and Doppler > bus. A second output of the low-pass feeds one shared echo, an eight-line feedback delay network that ends in Master.
- `AudioBackend` and `AudioSystem` are append-only C++ interfaces. The components are native pools: `xg.AudioSource`, `xg.AudioListener` and `xg.AudioPortal`. The reverb comes from the mood stack (`xgCore/MoodReverb.h`), resolved at the listener, also without a renderer.
- Checks: `tools/verify/xgVerify` (`xgVerify audio`) renders to files and measures them.

## Future design

- An FMOD backend, and the Audio Events editor's middleware mode.
- HRTF, reflections from surfaces and paths through several portals.
