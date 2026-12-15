# Third-party components

This repository ships a few third-party binaries and Unity package assets so that the
builder works offline and produces the same APK everywhere. Each remains under its own
licence; the MIT licence of this project does not apply to them.

## Binaries in `tools/`

| Component | Version | Licence | Used for |
| --- | --- | --- | --- |
| [Harmony](https://github.com/pardeike/Harmony) (`0Harmony.dll`) | 2.16.0 | MIT | mod metadata and patch API surface used by the converter |
| [Mono.Cecil](https://github.com/jbevain/cecil) | 0.11.6 | MIT | reading and rewriting mod assemblies |
| [MonoMod.Core](https://github.com/MonoMod/MonoMod) | 25.4.0-alpha.dev | MIT | detour/IL helpers used by the converter |
| [MonoMod.RuntimeDetour](https://github.com/MonoMod/MonoMod) | 25.4.0-alpha.dev | MIT | same |
| [MonoMod.Utils](https://github.com/MonoMod/MonoMod) | 25.0.15-alpha.dev | MIT | same |
| [MonoMod.Backports](https://github.com/MonoMod/MonoMod) | 25.4.0-alpha.dev | MIT | same |
| [MonoMod.ILHelpers](https://github.com/MonoMod/MonoMod) | 25.4.0-alpha.dev | MIT | same |
| [MonoMod.Iced](https://github.com/MonoMod/MonoMod) | 25.4.0-alpha.dev | MIT | same |
| [Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json) (`Newtonsoft.Json.dll`) | 13.0.2 | MIT | JSON used by the ported game code |

The `0Harmony` and `BepInEx` assemblies that the builder produces at build time are
**original shim code** written for this project (see `tools/modsupport/`), not copies of
the upstream projects. They implement only the small API surface the mods call.
BepInEx itself is licensed under LGPL-2.1; no BepInEx source or binary is redistributed
here.

## Unity package assets

`unity/Port/Assets/TextMesh Pro/`, `unity/Port/Assets/Settings/` and the shaders under
`unity/Port/Assets/TextMesh Pro/Shaders/` come from Unity packages and are redistributed
under the [Unity Companion License](https://unity.com/legal/licenses/unity-companion-license)
as part of a Unity project. They are not covered by this project's MIT licence.

| Asset | Source | Licence |
| --- | --- | --- |
| TextMesh Pro 3.0.7 (scripts, shaders, resources) | `com.unity.textmeshpro` | Unity Companion License |
| URP 2D scene template | `com.unity.render-pipelines.universal` 14.0.12 | Unity Companion License |
| LiberationSans font | TextMesh Pro package | SIL Open Font License 1.1 |
| EmojiOne sprite sheet | TextMesh Pro package | CC BY 4.0 |

The Unity Editor and the Unity runtime are **not** included. You install them yourself
under Unity's own terms.

## Launcher icon

`scripts/icon/` holds the cat illustration the project maintainer edited for the launcher
icon (`skin.png`, `accent.png`, `dark-accent.png`, plus `testicon.png` as the drawn
original); its source is SteamGridDB. It is not part of the game and is not covered by the
MIT licence. Replace those layers with your own images if you build for distribution.

## Game and mods

The game *Casualties: Unknown* (Orsoniks / Oro Interactive) and the mods the builder
converts are not part of this repository and are not licensed by it. See
[LEGAL.md](LEGAL.md).
