# Seamstress

A 3D garment creation tool with cloth simulation: draw flat pattern pieces, sew them together, and drape
them on an avatar. Written in C#, with a Qt Quick interface through
[Qt Bridge for C#](https://github.com/qt/qtbridge-csharp).

**[User guide](docs/USER_GUIDE.md)** — a walk-through with screenshots, including notes for people coming from
Marvelous Designer.

## What it does

- **2D pattern view** – draw pieces (polygon, rectangle, ellipse), move them, edit points, curve edges, and
  sew edges together with the Sew tool. Seams are colour-coded, with dots marking the ends that meet. **Cut**
  (**C**) draws a line across pieces and splits them into separate pieces, keeping curves, holes and fabric
  settings. **Symmetry** (**Y**) links a piece with a mirrored copy across a draggable vertical axis, and keeps
  point, curve and topology edits in step; **Mirror new pieces** does the same for each shape drawn with the
  Polygon, Rectangle and Ellipse tools, and linked pairs stay mirrored when arranged in 3D. **Cut Hole**
  (right-click menu) cuts one selected piece in the shape of another lying on it, for pocket openings and the
  like; the cut-out becomes a new piece, and the hole's edges can be sewn like any other. **Internal Line**
  (**L**) draws a line inside a piece that becomes part of the cloth mesh, ready to be sewn to another internal
  line or an edge for darts, tucks and gathers; lines can be selected, deleted and saved with the project. A
  faint front view of the avatar is drawn behind the pieces, so you can see where the garment will fall on the body;
  **View ▸ 2D: Show Avatar** hides it. **View ▸ References** places pictures behind the pieces and the
  body outline, for tracing a clothing reference or a pattern guide; drag, scale and rotate them in the view,
  or lock them in place and set their position, size and opacity in Properties.
- **3D view** – shows the sewn pieces on an avatar. Orbit, pan, zoom, click to select, and drag the arrows and
  rings on a selected piece to move and rotate it. **Pinch** lets you drag the cloth itself, during or after
  simulation, to tug bunched-up areas into place; the ring under the cursor shows the held area, whose size can
  be changed in Preferences or with **[** / **]**. **Collision forms** are saved, ghosted spheres, capsules and
  boxes that push the cloth; use one as a rigid mould to wrap a garment around, such as a stuffing sphere for
  a puff ball. **Inflation** pressurises a closed garment like a soft balloon. **Rip** tears a piece by dragging
  across its surface (Shift for a straight tear, and the stroke may start or end outside the garment); when the
  tear separates the cloth, the new pieces appear in the 2D view. **Pin** freezes chosen vertices so the
  rest of the cloth settles around them; **Unpin All** (Simulation menu) releases them again. **Ortho** switches to an
  orthographic camera. **View ▸ 3D: Normal Direction** colours the front and back of every face, and **Invert
  Normals** (Properties) turns a piece that faces the wrong way.
- **Measuring** – click an edge to read its length, or use the **Ruler** to measure between any two points
  in the pattern or on the cloth and avatar in 3D.
- **Keyboard** – every shortcut can be changed in Preferences, including mouse buttons and wheel gestures;
  right-clicking either view opens the Edit menu.
- **Languages** – English, Spanish, Brazilian Portuguese, French, Simplified Chinese and Japanese, chosen under
  *Preferences ▸ General* and switched without restarting.
- **Themes** – the colour scheme is chosen under *Preferences ▸ Themes*: the familiar dark *Default*, a
  *Light* one, two high-contrast schemes, or a custom theme loaded from a JSON file.
- **Simulation** – the Simulate button sews and drapes the *active* garment only. Other garments stay as
  they are unless you link them (⇄ in the layers panel) or tick **All garments**. Cloth collides with the
  avatar, with itself and with the other garments, so a shirt settles over a skirt instead of through it.
- **Undo / redo** for every edit, including a whole simulation run as one step.
- **Properties** – fabric physics per piece (weight, stretch, shear, bend, damping, friction, thickness,
  with presets such as Cotton, Silk, Denim), 3D arrangement, material, UVs.
- **Layers** – garments, nested groups and pieces, with visibility, rename, grouping.
- **Topology** – *Particle distance* sets the base face count of a garment (pieces can override it),
  *Subdivide* halves the mesh spacing for finer detail at the cost of faces and simulation time,
  and each garment can be meshed as triangles or as quads.
- **UVs and materials** – a UV layout view, texel density per piece, a checker preview in 3D, colour and
  texture per material, plus optional normal, roughness, metallic and opacity maps that preview in 3D and
  travel into the engine exports that can represent them.
- **Files** – projects are readable JSON (`*.garment.json`, see [samples](samples)).
- **Export** – OBJ, glTF 2.0 (`.glb` / `.gltf`), FBX (binary 7.4, written from scratch — no Autodesk SDK),
  engine-ready bundles for **Unity** (2020.1+), **Godot 4**, **O3DE** and, experimentally, **Unreal Engine 5**,
  and **Send to MakeHuman**.
- **Game engines** – Unity packages carry textures, double-sided cloth materials and an Editor import helper;
  Godot gets a GLB plus a scene; O3DE gets an FBX, textures and StandardPBR materials; Unreal gets an FBX,
  textures and an experimental Python import helper. Engine bundles match the 3D view, including garment thickness
  when enabled, and correct inside-out pieces automatically. Exported garments are static draped meshes: no
  skeleton, rigging or animation.
- **Rendering** – the 3D view is GPU accelerated and falls back to CPU rendering when it has to.

## Building

There is one script per platform; both take the same commands.

| | Linux (and macOS) | Windows |
| --- | --- | --- |
| Build | `./build.sh` | `.\build.ps1` |
| Build and run the tests | `./build.sh test` | `.\build.ps1 test` |
| Build and start the app | `./build.sh run` | `.\build.ps1 run` |
| Package | `./build.sh package` / `appimage` / `flatpak` | `.\build.ps1 package` |
| Package everything for one CPU | `./build.sh --all-x64` / `--all-arm64` | `.\build.ps1 -AllX64` / `-AllArm64` |
| Remove build output | `./build.sh clean` | `.\build.ps1 clean` |
| Build for 64-bit ARM | `--arch arm64` | `-Arch arm64` |

### Linux

You need the .NET SDK 8 or newer (9.0.200 or newer is recommended: the solution file is `.slnx`, which older SDKs
cannot read, so the scripts then build the projects one by one), CMake, Ninja, a C++ compiler and Qt 6 with Qt Quick 3D.
(There is no C++ in this repository; the Qt bridge compiles a small native launcher behind the scenes.) On Debian/Ubuntu:

```bash
sudo apt install dotnet-sdk-8.0 cmake ninja-build build-essential libgl1-mesa-dev libxkbcommon-dev libxcb-cursor0
./build.sh --install-qt      # first time: also downloads Qt 6.11.3 into ~/Qt (about 1.7 GB)
./build.sh run
```

`--install-qt` uses [aqtinstall](https://github.com/miurahr/aqtinstall) through `uvx`, `pipx` or a Python virtual
environment, whichever is available. If you already have Qt (for example from the Qt online installer), pass
`--qt <prefix>` or set `QtDir`; the prefix is the folder containing `lib/cmake/Qt6`. Distribution Qt packages
are usually split across folders in a way the bridge cannot use.

Packages, all written to `dist/`:

- `./build.sh package` — `Seamstress-linux-x64/` and a `.tar.gz` of it. Self-contained: Qt and the .NET runtime
  are inside. Start it with `./seamstress.sh`.
- `./build.sh appimage` — `Seamstress-x86_64.AppImage`, a single file to download and run.
- `./build.sh flatpak` — `Seamstress.flatpak`; install with `flatpak install --user dist/Seamstress.flatpak`.
  Needs `flatpak-builder` and the runtimes
  `flatpak install flathub org.freedesktop.Platform//26.08 org.freedesktop.Sdk//26.08`.
- `./build.sh --all-x64` (or `--all-arm64`, whose packages are named for the processor) — the three packages
  above for that CPU in one run, all from a single build.

An AppImage or tarball runs on distributions at least as new as the one it was built on, so build releases on an
older distribution (the CI workflow uses Ubuntu 22.04).

### Linux on ARM64 (Raspberry Pi 4/5, RK3399 and other boards)

The ARM64 build needs a 64-bit distribution with glibc 2.38 or newer, because that is what Qt 6.11 for ARM64 is
built against: Raspberry Pi OS based on Debian 13 "Trixie" (64-bit), Ubuntu 24.04 or newer, or Armbian/Debian 13
on an RK3399 board. Raspberry Pi OS "Bookworm" (Debian 12) is too old, and 32-bit systems are not supported.

There are two ways to make it:

- **On the board itself**, exactly as above: `./build.sh --install-qt` downloads Qt for ARM64 into
  `~/Qt/6.11.3/gcc_arm64`, and every command, including `test` and `run`, works there.
- **On an x86_64 Linux PC**, with podman or docker installed (`sudo apt install podman`):

  ```bash
  ./build.sh --arch arm64 appimage --install-qt
  ```

  The first run creates a build container (Ubuntu 24.04 with a cross-compiler and the ARM64 libraries, about
  1.7 GB) and downloads Qt for ARM64 next to the x86_64 Qt, whose tools the build uses. Nothing is emulated, so
  it takes about as long as a normal build. `test` and `run` need the board. `./build.sh --all-arm64 --install-qt`
  makes all three packages for the board in one run.

The packages are named for the processor: `Seamstress-linux-arm64/` and its `.tar.gz`,
`Seamstress-aarch64.AppImage` and `Seamstress-aarch64.flatpak`. Cross-building the Flatpak needs no ARM64 runtime
on the PC; on the board, `flatpak install --user Seamstress-aarch64.flatpak` fetches
`org.freedesktop.Platform//26.08` from Flathub as usual.

Seamstress draws with OpenGL, which the Pi's VideoCore GPU and the RK3399's Mali GPU (through Mesa's Panfrost
driver) provide. If the GPU renderer does not start, Seamstress switches to the CPU renderer on the next launch
by itself (see *Renderer*), and `--cpu` forces it. The cloth simulation runs on the CPU either way, so expect
draping to be noticeably slower than on a desktop PC.

### Windows

Install the [.NET SDK 9.0.200 or newer](https://dotnet.microsoft.com/download) (8.x also works, see [Linux](#linux)),
then in PowerShell:

```powershell
.\build.ps1 -InstallQt run
```

The 3D viewport is built with Qt Quick 3D, which the minimal Qt runtime in the bridge's Windows package does not
contain. `-InstallQt` downloads a full Qt 6 of the version the bridge uses into `~\Qt` (about 2.7 GB, once); if
you already have one, pass `-Qt C:\Qt\6.12.0\msvc2022_64` instead. Without either, the build stops with an
explanation -- the app would otherwise start and never show a window.

If Visual Studio's C++ tools are installed the bridge uses them; if not, the script switches to the bridge's
prebuilt launcher.
`.\build.ps1 package` produces `dist\Seamstress-<version>-win-x64.zip`; the unzipped app needs the .NET 8 runtime installed.
The zip is assembled in a scratch folder and only then moved into place, so a package folder is never left half
written; `README.txt`, `NOTICE` and `LICENSES/` travel with it.
If that runtime is missing, the launcher says so and offers the download instead of closing silently (a
`-NoCompiler` build uses the bridge's prebuilt launcher, which cannot carry that check).
The Visual C++ runtime rides along in the package, so the VC++ Redistributable does not have to be installed.
If PowerShell refuses to run the script, start it with `powershell -ExecutionPolicy Bypass -File build.ps1`.
`-AllX64` and `-AllArm64` are the build-and-package-for-one-processor shortcuts; on Windows the zip is the only
distribution format, so they amount to `package` with that processor.

Qt's DLLs need the [Microsoft Visual C++ 2015-2022 Redistributable (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe),
which is not part of Windows and not shipped with the bridge package. A machine without it (a fresh virtual
machine, for instance) fails the build with `Error deploying Qt binaries!` -- the bridge's `windeployqt` cannot
start -- and the app does not run either. Visual Studio's C++ tools install the runtime as well.

**Windows on ARM** (Snapdragon laptops, Surface Pro X and similar): the bridge does not bring Qt for ARM64, so
add `-InstallQt` to download it into `~\Qt` (or pass `-Qt <prefix>`):

```powershell
.\build.ps1 package -InstallQt                # on the ARM64 PC itself
.\build.ps1 package -Arch arm64 -InstallQt    # on an x64 PC
```

Both produce `dist\Seamstress-<version>-win-arm64.zip`, which needs the ARM64 .NET 8 runtime on the target. Cross-building
on an x64 PC uses Qt's *MSVC 2022 ARM64 (cross-compiled)* build together with the x64 MSVC 2022 Qt of the same
version for its tools, and Visual Studio's *MSVC ARM64 build tools* component if Visual Studio is installed
(without it the bridge's prebuilt ARM64 launcher is used). The x64 `Seamstress-<version>-win-x64.zip` also runs on Windows
11 on ARM, through its x64 emulation.

> The Windows path, ARM64 included, has not been run yet: it was written against the bridge's Windows packages
> without a Windows machine to try it on. `.github/workflows/build.yml` builds, tests and packages on both Windows
> and Linux, for x64 and ARM64, on every push, which is the quickest way to find out what, if anything, needs
> adjusting.

### Without the scripts

```bash
dotnet build -p:QtDir=$HOME/Qt/6.11.3/gcc_64
src/Seamstress.App/bin/Debug/net8.0/Seamstress samples/tshirt-and-skirt.garment.json
```

Qt Bridge for C# is still a beta (0.4), so expect to adjust the package version in
`src/Seamstress.App/Seamstress.App.csproj` as it evolves.

## A first garment

1. **Garment ▸ Add T-Shirt** puts four pieces in the 2D view, already sewn, and arranges them around the avatar.
2. Press **Simulate** (or Space). The pieces are drawn together along their seams, then gravity takes over.
   Press it again to stop. Ctrl+Z undoes the whole run; **Reset** returns the pieces to their flat arrangement.
3. Select a piece and change its fabric under **Fabric Physics**, drag **Particle distance** to change the
   face count, or set one **Garment Thickness** for every piece, then simulate again.

To make your own: draw pieces with **Polygon / Rectangle / Ellipse**, pick **Sew** and click two edges, place
the pieces around the body with **3D Arrangement** (position, rotation, and *Wrap* for sleeves and legs), then
simulate. If a seam twists, select it and use **Reverse Direction**.

To layer garments, simulate the inner one first (a skirt), then select and simulate the outer one (a shirt):
the finished garment stays put and the new one drapes over it.

| Key | Action | Key | Action |
| --- | --- | --- | --- |
| V | Select | Space | Start / stop simulation |
| A | Edit points | Ctrl+Z / Ctrl+Shift+Z | Undo / redo |
| S | Sew (click edges, or box-select and Enter) | Delete | Delete selection |
| P / B / O | Polygon / Rectangle / Ellipse | Ctrl+D | Duplicate |
| U | Toggle UV layout | Ctrl+G | Group selected pieces |
| F | Frame all in 2D | Esc / Enter | Cancel / finish the current tool |
| T | Transform points | Q / W / E / R | Handles: all / move / rotate / scale |
| I | Inset Band | C | Cut pieces along a drawn line |
| L | Internal Line | X | Rip cloth in 3D |
| G | Pinch cloth in 3D | | |
| M | Ruler (2D and 3D) | 5 | Orthographic 3D view on / off |
| Y | Symmetry (linked mirror) | | |
| 1 / 3 / Ctrl+1 | 3D front / side / back | Ctrl+wheel or configured drag | Dolly zoom in 3D |
| Right-click | Edit menu | | |

Every shortcut, including mouse buttons and wheel gestures, can be changed under **File ▸ Preferences ▸ Keyboard**.
Double-click a piece in the 2D view to select all of its points.

## MakeHuman

**File ▸ Preferences ▸ MakeHuman** links Seamstress to MakeHuman: its user data folder (the one containing
`data/clothes`) and its base mesh (`data/3dobjs/base.obj`). *Detect Automatically* looks in the usual places.

To make clothes for MakeHuman characters:

1. **Avatar ▸ MakeHuman Base Mesh** — garments are fitted to this body. **MakeHuman Body Shape…** changes its
   gender, age, muscle, weight, height and proportions with MakeHuman's own shape data.
2. Build and simulate the garment.
3. **File ▸ Export ▸ Send to MakeHuman** writes `<name>.mhclo`, `.obj` and `.mhmat` into
   `<user data>/data/clothes/<name>/`. Every vertex is bound to the base mesh, so the garment follows the
   character when its body shape changes. It appears in MakeHuman under *Geometries ▸ Clothes* (restart
   MakeHuman if it is running). The dialog lists every garment with a tickbox and its *z_depth* (MakeHuman's
   layering order, 50 by default, saved per garment): tick one to send it alone, or several to send them as one
   asset, which takes the highest of their z_depth values. The asset name is chosen there too; the author and
   license written into the asset are set under *Preferences ▸ MakeHuman*.

The built-in mannequin has the base mesh's proportions, so the bundled templates fit both.

## Renderer

The 3D view uses Qt Quick 3D on the GPU. It switches to CPU software rendering when no GPU driver is found,
when the GPU renderer failed to start on the previous launch, or when asked to (`--cpu`, or
*Preferences ▸ Viewport ▸ Renderer*). `--gpu` forces the GPU. The active renderer is shown in the corner of the 3D view.

## Logs

Seamstress keeps a plain-text log of every session to make startup and other problems easier to diagnose.
Each launch creates a new file named after the date and time (for example
`seamstress-2026-10-23_14-30-05.txt`) in the `logs` folder of the dedicated Seamstress folder:

- Windows: `Documents\Seamstress\logs`
- Linux: `~/.config/Seamstress/logs` (or `$XDG_CONFIG_HOME/Seamstress/logs`)
- Flatpak: `~/.var/app/io.github.mangodragonhub.Seamstress/config/Seamstress/logs`

The log records the version, operating system, renderer choice, files opened, and errors with their stack traces,
so attaching the newest one to a bug report usually shows what went wrong. Logs stay on the computer; nothing is
sent anywhere. If the application cannot start at all, the log written during that launch is the place to look
first.

## Project file format

Plain JSON, lengths in centimetres for patterns and metres for 3D placement:

```json
{
  "format": "seamstress-garment",
  "garments": [
    { "name": "Scarf",
      "particleDistance": 2,
      "subdivided": true,
      "pieces": [
        { "name": "Strip",
          "points": [ { "at": [0, 0] }, { "at": [120, 0] }, { "at": [120, 20] }, { "at": [0, 20], "curve": [-5, 10] } ] }
      ] }
  ]
}
```

`curve` is the control point that bends the edge leaving that point. A seam joins `edge` *n* of one piece
(the edge starting at point *n*, counting from 0) to an edge of another, or names an internal line with
`"line": "<id>"`. A piece's optional `holes` are written like its `points`, run clockwise, and number their
points on from the outline's. `internalLines` holds open lines drawn inside a piece, each with an `id` and
`points` in the same form. `subdivided` is an optional refinement that halves the mesh spacing. Anything left
out gets a default, and the optional `drape` block (the simulated shape) can be deleted to return a piece to
its flat placement.

## Layout

| Path | Contents |
| --- | --- |
| `src/Seamstress.Core` | Everything that is not UI: document model, meshing, cloth solver, undo history, file formats, exporters, translations. No Qt dependency. |
| `src/Seamstress.App` | The Qt Quick application: QML views and the controller that connects them to the core. |
| `tests/Seamstress.Tests` | Unit tests (`dotnet test`). |
| `samples` | Example projects. |
| `packaging` | Desktop entry, AppImage launcher and Flatpak manifest used by `build.sh`, and the container recipe and CMake toolchains for building on x64 for ARM64. |
| `build.sh`, `build.ps1` | Build, test, run and package. |

`Seamstress --smoke --screenshot <folder>/shot.png` runs an automated pass over the interface (draw, sew,
edit, change topology, move with the 3D handles, simulate, save, export, reopen) and prints the result.

## Translations

Interface texts are written in English in the source: `tr("…")` in QML and `Lang.T("…")` / `Lang.F("…", …)` in
C#. Each language has a catalogue in `src/Seamstress.Core/Localization/<code>.json` that maps every English text
to its translation; a text that has no entry is shown in English. `%1` (QML) and `{0}` (C#) placeholders must be
kept, and a text can be prefixed with a context such as `view|Front` where one English word needs two
translations. `LocalizationTests` collects every marked text from the source and fails if any catalogue is
missing one, has one the source no longer uses, or changes a placeholder. To add a language, add it to
`Lang.Languages` and add its catalogue.

## Known limits

- Cloth collision tests points against faces. That keeps layers and folds apart, but two free edges (hems)
  hanging at the same height can still slip past each other, and it roughly doubles simulation time; it can be
  switched off under *Simulation* in the properties panel.
- Quad topology is quad-dominant, not pure: a grid of quads fills each piece and triangles remain where the
  outline is curved or slanted (typically 3–6 % of the faces). glTF and MakeHuman always receive triangles.
- The 3D handles move and rotate whole pieces; points are still edited in the 2D view only.
- Internal lines are drawn and deleted whole; their individual points are not yet edited. Cut, Rip, Inset Band and
  Cut Hole remove the internal lines of pieces they change, so draw or sew them again afterwards.
- FBX export is binary only and carries geometry, UVs, normals and materials (no skinning or animation).
- Windows: see the note under *Building*. macOS is untried; `build.sh` builds there but does not package.
- The Flatpak cannot start MakeHuman for you after *Send to MakeHuman* (it is sandboxed); the files are still
  written to MakeHuman's folder.
- The translations have not yet been checked by native speakers. The file dialogs and colour picker come from Qt
  and the desktop, so they follow the system language rather than the one chosen in Preferences.

## Licensing

The Seamstress source code is released under the [MIT licence](LICENSE). A packaged Seamstress is a **GPL-3.0
work**, because the 3D viewport is built with Qt Quick 3D and Qt offers that module under the GPL-3.0 only; the
rest of Qt and Qt Bridge for C# are LGPL-3.0. Every package therefore ships the licence texts in `LICENSES/` and
the notices in [NOTICE](NOTICE), including the links to the corresponding source of Seamstress, Qt and Qt Bridge
for C#.

Charging for a ready-made package is allowed and changes nothing for the people who receive it: the GPL gives
them the source and the right to pass the package on. Distributing the program under other terms, or inside a
closed-source product, needs a [commercial Qt licence](https://www.qt.io/licensing/) or a build without Qt Quick
3D.

