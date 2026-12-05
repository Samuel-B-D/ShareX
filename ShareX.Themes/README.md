# ShareX themes

ShareX's look is not in ShareX.exe. It is in native DLLs beside it, and only the one the icon pack names is mapped:

| File | What it is |
|---|---|
| `ShareX.Themes.Modern.dll` | The Modern look: palette (light and dark variants), control themes, application styles, compact mode, the Modern icons, the language flags |
| `ShareX.Themes.Legacy.dll` | The same look with the Legacy icon pack added (it still holds the Modern icons: the photo editor and the icons Legacy lacks use them) |
| `ShareX.Themes.Editors.dll` | The photo editor's styles. Not a look: the same for every icon pack, mapped when the first editor window opens |

A theme DLL has no .NET runtime, no imports and no entry point. Its code is made from the AXAML by the build, and ShareX.exe
rebuilds the objects it describes (resource dictionaries, control themes, templates, styles) through a table of functions it passes in.

## Why

The AXAML of the look compiled into the exe cost startup time and memory for the one icon pack in use and for the other one's
data. Now the exe has no theme at all, the icon pack choice picks one DLL, and the DLL is mapped on the config thread while the
settings are still being read, before the first window.

## How it is built

```
ShareX.Themes/Look/*.axaml        the look's AXAML (normal AXAML, shared by every look)
ShareX.Themes.<Name>/*.csproj     a theme project: compiles that AXAML (Avalonia's XAML compiler checks it) into an IL assembly
        |
        v  ShareX.ThemeCompiler   runs the IL in headless Avalonia, records what it makes (Mono.Cecil rewrites the compiled bindings
        |                         to record them), and writes C# that makes the same objects through ShareX's host table
        v  csc                    against a tiny core library (ShareX.ThemeCore/CoreLib.cs, /nostdlib)
        v  ILC                    ahead-of-time, as its own system module (--nativelib)
        v  MSVC link              /DLL /NOENTRY, for x64, ARM64 or x86 (ShareX.ThemeCore/Theme.targets)
        ShareX.Themes.<Name>.dll  beside ShareX.exe
```

`ShareX/ShareX.csproj` (and `ShareX.ImageEditor.App`) imports `ShareX.ThemeCore/BuildThemes.targets`: after the exe is built, every
`ShareX.Themes.*` project is built for the exe's platform against the IL of `ShareX.Avalonia` and copied to the output folder; a
publish includes them. The theme projects are not in `ShareX.sln`. `-p:ShareXSkipThemes=true` skips them for work that does not need to run the exe
(the exe cannot start without one).

Needs: MSVC's linker for the architecture (Visual Studio's C++ build tools; for ARM64 the component *MSVC v143 - VS 2022 C++ ARM64 build
tools*). The build fails and names the missing component when it is not there. ILC comes from the `runtime.win-x64.Microsoft.DotNet.ILCompiler` package of the SDK's runtime version (it compiles for every target).

## The theme surface

ShareX.exe cannot let a DLL ask for anything: a theme names objects, properties, constructors, members and enum values by number, from a
table the build generates (`ShareX.Roslyn/ThemeSurface`, a generator that runs in `ShareX.Avalonia`). The surface is what ShareX itself uses
(the C# of `ShareX.Avalonia`, the compiled views' AXAML of every ShareX assembly, and their bases and template parts) plus what
`ShareX.Avalonia/Theming/ThemeContract.cs` declares on purpose. A theme that needs more fails its build with `SXTHEME01` and lists
the entries missing; adding a type to the contract is a decision about ShareX, never a theme's. The DLL exports the hash of the surface it was
built against, and ShareX refuses a DLL built for another.

Keeping the surface to what is used keeps the exe small (the whole public surface of Avalonia would add about 5.5 MB; this is a fraction of it).

Sizes (x86, NativeAOT Release): ShareX.exe 84,059,648 bytes before the themes were moved out, 82,920,448 after, including the surface and
the loader. The DLLs: Modern 1,376,768, Legacy 1,511,936 (full Modern icons as fallbacks, Legacy icons, flags), Editors 95,232. Only the
look in use is mapped at start; the editors' DLL when the first editor window opens.

## Exports of a theme DLL

| Export | |
|---|---|
| `ShareXCreateTheme` | Builds the theme: returns its root resource dictionary |
| `ShareXThemeSurface` | The hash of the surface it was built against |
| `ShareXThemeAccent` | Optional: the accent color or variant changed, the DLL recomputes the values derived from it (`{t:Accent}` in the AXAML) |
| `ShareXThemeIcons` | Optional: the icon packs it holds (index and data, read in place by `ShareX.Icons`) |

The root dictionary has, besides the resources, `ShareX.Theme.Styles` (the application's styles) and `ShareX.CompactMode` (the compact end of the spacing).

## Switching the icon pack

Application settings, Appearance, Icon pack: the DLL of the other pack is mapped, its theme made and mounted in place of the one in use; the old DLL is
freed once nothing of it is left (`ThemeFile.FreeUnused`). Windows opened before keep working with what they got.

## Adding a theme

1. Make `ShareX.Themes.<Name>/ShareX.Themes.<Name>.csproj`, copying `ShareX.Themes.Legacy`: set `AssemblyName`, `ShareXThemeName`,
   `ShareXThemeRoot` (the class of the root dictionary), `ShareXThemeDefines` (which icon packs it holds: `ICONS_MODERN`, `ICONS_LEGACY`, `ICONS_FLAG`)
   and its `ShareXThemeSvg` items. Its AXAML can be the shared `ShareX.Themes/Look` (a variant look: link other files over it) or its own.
2. Nothing else: `BuildThemes.targets` finds every `ShareX.Themes.*` project, builds and copies it. A look is chosen by the icon pack
   name today (`ThemeFile.Named`); a new look needs a value in the settings that names it.
3. Rules of the AXAML a theme compiles (the compiler tells you when one is broken): `x:Shared="False"` is not supported; a custom converter or control must be in the
   contract; an include in a dictionary is a `MergeResourceInclude` with a source relative to the file, inside a dictionary of its own (see `Look/Controls/Controls.axaml`); `{t:Accent}` and
   `{t:AccentShadow}` (`ShareX.ThemeCore/Authoring`) are bindings to the app's accent.

## Architectures

ShareX ships only as x86, so its build makes x86 DLLs. The tooling still builds x64 and ARM64 DLLs when `ShareXThemePlatform` (which follows `PlatformTarget`) names them.
A stack-probe helper (`ShareX.ThemeCore/StackProbe.x64.asm`) is linked into the x64 DLLs: the compiled code calls it for stack frames bigger than a page.
