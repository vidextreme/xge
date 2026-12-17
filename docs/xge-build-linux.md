# Building xge on Linux and WSL

> Status: current implementation (2026-12). Tested on Ubuntu 26.04 in WSL2 (GCC 15.2, CMake 4.2, Ninja 1.13, .NET SDK 10.0.116, SDL3 3.4.2). See the [README](../README.md) for the Windows build and [Command line and config files](xge-command-line.md) for xge's options.

On Windows, xge builds from `xgEngine/XGE.slnx` with MSBuild. On Linux (and macOS later), CMake builds the same projects. `xgEngine/CMakeLists.txt` and `xgEngine/cmake/` mirror the vcxprojs. The CMake build makes xge, every native module as a `.so`, and the managed assemblies (through `dotnet`). It also runs the same xgReflectGen code generation.

What works on Linux today:

- xge loads the whole module tree: `editor.kernel` > `game.kernel` > `editor` (CoreCLR), plus physics (Jolt) and the NativeAOT `GameDemoModule`.
- The full editor UI draws through the **SDL GPU fallback** (Vulkan). In WSL this runs on Mesa's software Vulkan driver (lavapipe).
- The DX12 and Vulkan **renderer modules are Windows-only** for now (both create Win32 surfaces). So the Scene and Game views show *No 3D renderer* on Linux.

---

## 1. Set up WSL (Windows only)

Skip this section on a native Linux machine.

1. Install WSL2 and an Ubuntu 26.04 distro from an admin PowerShell:

   ```powershell
   wsl --install -d Ubuntu-26.04
   ```

   A distro takes several GB. If `C:` is short on space, put it on another drive with `wsl --install -d Ubuntu-26.04 --location D:\WSL\Ubuntu-26.04`, or move an existing one with `wsl --manage Ubuntu-26.04 --move D:\WSL\Ubuntu-26.04`.

2. Check that it runs as WSL **version 2**. WSLg, which shows Linux windows on the Windows desktop, needs WSL2:

   ```powershell
   wsl -l -v
   ```

3. Open a shell in the distro: run `wsl -d Ubuntu-26.04`, or use its entry in Windows Terminal. The rest of this guide runs inside that shell.

## 2. Install the build tools

```bash
sudo apt update
sudo apt install -y build-essential cmake ninja-build git pkg-config \
    libsdl3-dev dotnet-sdk-10.0 mesa-vulkan-drivers libvulkan1
```

| Package | Why |
|---|---|
| `build-essential` | GCC/G++ (C++20; tested with GCC 15). |
| `cmake`, `ninja-build` | The build system and generator. |
| `git` | CMake fetches the pinned tree-sitter sources for xgReflectGen with git, and SDL3 too when it isn't installed. |
| `pkg-config` | Lets CMake find the installed SDL3. |
| `libsdl3-dev` | SDL3 **3.4 or newer**. If it's missing or older, CMake builds SDL `release-3.4.20` from source instead, which needs network access and SDL's own build dependencies. |
| `dotnet-sdk-10.0` | Builds the managed projects. xgScriptCoreCLR finds the installed .NET runtime through `nethost`, which comes from this SDK's apphost pack. |
| `mesa-vulkan-drivers`, `libvulkan1` | Vulkan for the SDL GPU fallback. In WSL this is lavapipe, a CPU Vulkan driver. |

On other distros, install the same things under their local names. If your distro has no .NET 10 package, use Microsoft's `dotnet-install.sh` and set `DOTNET_ROOT`. CMake then looks for `nethost` under `$DOTNET_ROOT/packs`.

Check the versions:

```bash
gcc --version | head -1; cmake --version | head -1; ninja --version; dotnet --version; pkg-config --modversion sdl3
```

## 3. Get the source

On native Linux, clone the repository as usual.

In WSL, **build inside the Linux file system** (for example `~/xge`), not under `/mnt/c` or `/mnt/d`. Building on the Windows drive through `/mnt` is very slow, and file permissions and case behave differently there. Either clone again inside WSL, or copy a Windows working copy over (this also copies uncommitted changes):

```bash
git config --global --add safe.directory /mnt/d/XFG/XFGames/XGE
mkdir -p ~/xge
cd /mnt/d/XFG/XFGames/XGE
git ls-files -co --exclude-standard \
  | grep -v -E '(^|/)(\.vs|x64|obj)/' \
  | tar -cf - -T - | tar -xf - -C ~/xge
```

Change `/mnt/d/XFG/XFGames/XGE` to your own checkout. The `safe.directory` line is needed once, because git in WSL rejects a repository whose files a Windows user owns ("detected dubious ownership"). The `grep` drops Visual Studio caches and MSBuild intermediates, which are large and useless on Linux. Run the same copy again later to pick up new Windows edits, then rebuild.

## 4. Configure and build

From the repository root (the folder that contains `xgEngine/` and `gameroot/`):

```bash
cmake -S xgEngine -B build -G Ninja -DCMAKE_BUILD_TYPE=Debug
cmake --build build
```

The first configure builds tree-sitter and xgReflectGen, then generates the reflection files (`*/Generated/*.generated.*`). It lists which SDL3 and `nethost` it found:

![Toolchain versions and CMake configure in WSL](images/linux-wsl-configure.png)

A clean build takes about three minutes on a desktop CPU. Later builds only recompile what changed, run xgReflectGen again, and rebuild the managed projects:

![Incremental cmake --build in WSL](images/linux-wsl-build.png)

Everything goes to `gameroot/bin`: the `xge` executable, the native modules (`xgCore.so`, `xgEditorKernel.so`, …, with no `lib` prefix) and the managed `.dll` assemblies.

### CMake options

| Option | Default | Effect |
|---|---|---|
| `CMAKE_BUILD_TYPE` | — | `Debug` or `Release`. |
| `XGE_OUTPUT_DIR` | `gameroot/bin` | Folder that receives xge, the modules and the managed assemblies. |
| `XGE_BUILD_MANAGED` | `ON` | Build the managed projects with `dotnet` along with the native targets. |
| `XGE_BUILD_RENDERERS` | `ON` on Windows only | Build the DX12/Vulkan renderer modules. Leave it off on Linux. |
| `XGE_BUILD_VERIFY` | `ON` | Build the native verify suites (`tools/verify`) into `build/verify`. |

## 5. Run

The tracked `gameroot/bin/gameconfig.json` asks for the DX12 renderer, which doesn't exist on Linux. Make a Linux copy with an empty `RendererModule`, and keep the tracked file unchanged:

```bash
cd gameroot/bin
sed 's/"RendererModule": "xgRendererDX12"/"RendererModule": ""/' gameconfig.json > linux.config
./xge --config linux.config
```

![xge starting in WSL](images/linux-wsl-run.png)

In WSL, WSLg shows the window on the Windows desktop like any other app. Its taskbar entry is *xgEngine (Ubuntu-26.04)*. The editor draws with the SDL GPU fallback. The Scene and Game views say *No 3D renderer* because no renderer module is loaded:

![The xge editor running in WSL through WSLg](images/linux-wsl-editor.png)

Editor settings and the remembered layout go to `~/ExtremeFocusGames/XGE/UserSettings` on Linux.

## Troubleshooting

| Symptom | Fix |
|---|---|
| `XGE: nethost not found under …/packs` | Install the .NET 10 **SDK** (not just the runtime). For a non-packaged install, set `DOTNET_ROOT` to its folder. |
| `SDL3 not installed, building release-3.4.20 from source` | The distro's SDL3 is missing or older than 3.4. Either let CMake build it (needs git and network access) or install a newer `libsdl3-dev`. |
| Configure fails while building tree-sitter | git or network access is missing. CMake clones tree-sitter `v0.25.10` and tree-sitter-cpp `v0.23.4` once into `xgEngine/tools`. |
| No window appears in WSL | Check `wsl -l -v` shows version 2, run `wsl --update`, and check `echo $DISPLAY $WAYLAND_DISPLAY` prints values. |
| Very slow builds in WSL | The source is under `/mnt/<drive>`. Copy it into the Linux file system (section 3). |
| `xge` exits right away | Look at its output. The usual cause is the DX12 `RendererModule` from the tracked config. Run with `--config linux.config`. |

## Future design

- Linux renderer modules (Vulkan with a non-Win32 surface), so the Scene and Game views work outside Windows.
- macOS: the SDL GPU fallback needs MSL shaders.
