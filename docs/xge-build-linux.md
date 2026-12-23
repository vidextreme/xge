# Building xge on Linux and WSL

> Status: current implementation (2026-12). Tested on Ubuntu 26.04 in WSL2 (GCC 15.2, CMake 4.2, Ninja 1.13, .NET SDK 10.0.116, SDL3 3.4.2). See the [README](../README.md) for the Windows build and [Command line and config files](xge-command-line.md) for xge's options.

On Windows, xge builds from `xgEngine/XGE.slnx` with MSBuild. On Linux (and macOS later), CMake builds the same projects. `xgEngine/CMakeLists.txt` and `xgEngine/cmake/` mirror the vcxprojs. The CMake build makes xge, every native module as a `.so`, and the managed assemblies (through `dotnet`). It also runs the same xgReflectGen code generation.

What works on Linux today:

- xge loads the whole module tree: `editor.kernel` > `game.kernel` > `editor` (CoreCLR), plus physics (Jolt), audio (miniaudio) and the NativeAOT `GameDemoModule`.
- The **Vulkan renderer** draws the editor, the Scene and Game views and games started with Play Standalone. It needs a Vulkan 1.3 driver. A GPU isn't needed: Mesa's lavapipe does everything on the CPU, slower, with 3D at half resolution (see [Without a GPU](xge-rendergraph.md#without-a-gpu)). The splash screen and the status bar then say `Vulkan · Software`. The DX12 renderer is for Windows only.
- [Built games](xge-player.md) draw with the same renderer.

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
| `mesa-vulkan-drivers`, `libvulkan1` | Vulkan, for the renderer and the SDL GPU fallback. In WSL this is lavapipe, a CPU Vulkan driver. |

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
| `XGE_BUILD_RENDERERS` | `ON` on Windows and Linux | Build the renderer modules: DX12 and Vulkan on Windows, Vulkan on Linux. A build folder configured before Linux had one keeps `OFF`: configure it again with `-DXGE_BUILD_RENDERERS=ON`. |
| `XGE_BUILD_VERIFY` | `ON` | Build the native verify suites (`tools/verify`) into `build/verify`. |
| `XGE_AOT_RUNTIME` | empty | NativeAOT runtime version for `GameDemoModule` and built games. Empty uses the version `GameDemoModule`'s csproj pins, and the SDK's own for games. |

### Shader compiler

The repository has DXC for Windows only. Without it the build still succeeds, with the warning `XGE0001`: shaders are stored without compiled code, so the renderer can't use them. Meshes then draw in plain white, without materials, and post effects are missing.

To compile shaders, download the Linux release of [DirectXShaderCompiler](https://github.com/microsoft/DirectXShaderCompiler/releases) (`linux_dxc_<date>.x86_x64.tar.gz`), unpack it, then configure and build again:

```bash
mkdir -p ~/.local/opt/dxc
tar -xzf linux_dxc_*.tar.gz -C ~/.local/opt/dxc
cmake -S xgEngine -B build        # prints: XGE: shader compiler .../bin/dxc
cmake --build build
```

CMake also finds `dxc` on `PATH` and in the Vulkan SDK; for another place, pass `-DXGE_DXC=<path to dxc>`. It links it into `gameroot/sdk/dxc`, so xge finds it however it's started. Projects compile their shaders the next time they're opened.

## 5. Run

From the command line:

```bash
cd gameroot/bin
./xge --config linux.config                                          # the editor
./xge --config hub.config                                            # the Project Hub
./xge --config linux.config --project ../../samples/SampleGame       # open a project in the editor
```

`linux.config` is `gameconfig.json` with the Vulkan renderer. The other shipped configs ask for the DX12 renderer, which doesn't exist on Linux: xge then uses Vulkan, so the Hub and projects opened from it work too. With `"RendererModule": ""` xge draws the UI only, without 3D views, which also works with drivers older than Vulkan 1.3. All options are in [Command line and config files](xge-command-line.md).

### Shortcuts

The build writes **XGE Editor.desktop** and **XGE Hub.desktop** into the repository root. They hold absolute paths, so build again after moving the folder; they aren't committed.

Many file managers run them with a double click. If yours opens them as text instead, register them once:

```bash
xgEngine/tools/linux/shortcuts.sh install      # undo with: shortcuts.sh uninstall
```

That only affects shortcuts in an xge folder and in the folders of [built games](xge-player.md). Other `.desktop` files still open in the text editor.

![xge starting in WSL](images/linux-wsl-run.png)

In WSL, WSLg shows the window on the Windows desktop like any other app. Its taskbar entry is *xgEngine (Ubuntu-26.04)*. This picture is from before Linux had a renderer; the Scene and Game views now show the scene:

![The xge editor running in WSL through WSLg](images/linux-wsl-editor.png)

Editor settings and the remembered layout go to `~/ExtremeFocusGames/XGE/UserSettings` on Linux.

## Troubleshooting

| Symptom | Fix |
|---|---|
| `XGE: nethost not found under …/packs` | Install the .NET 10 **SDK** (not just the runtime). For a non-packaged install, set `DOTNET_ROOT` to its folder. |
| `SDL3 not installed, building release-3.4.20 from source` | The distro's SDL3 is missing or older than 3.4. Either let CMake build it (needs git and network access) or install a newer `libsdl3-dev`. |
| Configure fails while building tree-sitter | git or network access is missing. CMake clones tree-sitter `v0.25.10` and tree-sitter-cpp `v0.23.4` once into `xgEngine/tools`. Where only crates.io is reachable, run `bash xgEngine/cmake/treesitter/build-offline.sh` first. |
| `NU1102: Unable to find package Microsoft.NETCore.App.Runtime.NativeAOT…` | The package feed lacks the pinned runtime version. Configure with `-DXGE_AOT_RUNTIME=<a version it has>`. |
| No window appears in WSL | Check `wsl -l -v` shows version 2, run `wsl --update`, and check `echo $DISPLAY $WAYLAND_DISPLAY` prints values. |
| Very slow builds in WSL | The source is under `/mnt/<drive>`. Copy it into the Linux file system (section 3). |
| `xge` exits right away | Look at its output. A missing or invalid `--config` file is the usual cause. |
| `RendererVulkan: no Vulkan driver can draw into this window` or `no GPU with Vulkan 1.3` | Install a Vulkan driver. On Ubuntu, `mesa-vulkan-drivers` covers most GPUs and includes the CPU driver. |
| Double-clicking a shortcut opens it as text | The file manager doesn't run programs. Run `xgEngine/tools/linux/shortcuts.sh install` once. |

## Future design

- macOS: the SDL GPU fallback needs MSL shaders.
