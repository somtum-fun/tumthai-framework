# tumthai-framework

The engine behind **TumThai!Next**, somtum.fun's game client. It is a fork of [osu!framework](https://github.com/ppy/osu-framework) by [ppy](https://github.com/ppy), kept in sync with it, with changes to how the game renders, times its frames and handles input and audio.

TumThai itself comes in two streams. **TumThai** is osu!lazer's own codebase with somtum.fun's add-ons and runs on stock osu!framework. **TumThai!Next** runs on this fork. The game lives at [somtum-fun/TumThai](https://github.com/somtum-fun/TumThai).

## Branches

| Branch | What it is |
|---|---|
| `tumthai-next` | **Our work.** ppy's framework plus our changes; TumThai!Next builds against it. Pull requests go here. |
| `master` | A plain mirror of [ppy/osu-framework](https://github.com/ppy/osu-framework) `master`, nothing of ours. Used to merge ppy's changes into `tumthai-next`. |

We merge ppy's `master` into `tumthai-next` regularly, so fixes from ppy reach TumThai!Next too.

## What's different from osu!framework

- **Rendering**: a frame limiter mode with no cap, skipping fully transparent buffered containers, texture bind tracing.
- **Frame rates and timing**: frame rates past 1000 fps; a chosen display refresh rate on Android (`PreferredDisplayRefreshRate`).
- **Input and audio**: input and audio polling from 500 to 8000 Hz, latency probing.
- **Renderers**: Vulkan as a desktop option.
- **.NET 11**, with float/double to decimal conversions kept as they were on .NET 10 (`LegacyDecimal`), so precision rounding and anything that depends on it don't change.
- **Compatibility**: `framework.ini` stays readable by stock osu!framework (TumThai and TumThai!Next share it), and rulesets built against stock osu!framework still load.

## Building

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download). On Linux, a system-wide ffmpeg is needed for video. Any C# IDE works ([Rider](https://www.jetbrains.com/rider/), [Visual Studio](https://visualstudio.microsoft.com/vs/), [VS Code](https://code.visualstudio.com/) with the C# Dev Kit); open one of the platform `.slnf` files.

```shell
git clone -b tumthai-next https://github.com/somtum-fun/tumthai-framework osu-framework
cd osu-framework
dotnet test osu.Framework.Tests/osu.Framework.Tests.csproj
```

To run TumThai!Next against your copy, clone the game beside it; it references `../osu-framework`:

```shell
git clone -b tumthai-next https://github.com/somtum-fun/TumThai
cd TumThai && dotnet run --project osu.Desktop
```

New components and fixes are best developed and checked in the visual tests (`osu.Framework.Tests`, run as an app); see ppy's [development and testing](https://github.com/ppy/osu-framework/wiki/Development-and-Testing) guide.

## Contributing

**Engine changes for TumThai!Next belong here**, as a pull request to `tumthai-next`: rendering, frame timing, input, audio, windowing, renderers and platform code. Game features and fixes go to [TumThai](https://github.com/somtum-fun/TumThai) instead. Please read [somtum.fun's contributing guide](https://github.com/somtum-fun/.github/blob/main/CONTRIBUTING.md) first, including its rules on AI tools.

Keep changes easy to carry across ppy merges: small, focused commits, and existing behaviour unchanged where you can.

**This is not ppy's repository.** Bugs in this fork are reported here, not to ppy/osu-framework. ppy closes contributions made with AI and isn't responsible for this fork; see [their contributing guide](https://github.com/ppy/osu-framework/blob/master/CONTRIBUTING.md).

## Credits

- [osu!framework](https://github.com/ppy/osu-framework) by [ppy](https://github.com/ppy) and the osu!framework contributors.
- [torii-framework](https://github.com/ShikkesoraSIM/torii-framework) and [mosu](https://github.com/morasooma/mosu) (Morasooma / GooGuTeam) for rendering, scene-graph and glyph-caching performance research and optimisation ideas.

## Licence

Like osu!framework, this fork is under the [MIT licence](LICENCE): do what you like, as long as you keep the copyright and licence notice ([tl;dr](https://tldrlegal.com/license/mit-license)). osu!framework is by ppy Pty Ltd and its contributors.

The BASS audio library (a dependency of this framework) is a commercial product. It is free for non-commercial use; [get a licence](http://www.un4seen.com/bass.html#license) if you distribute an application that uses it commercially.

The "osu!" and "ppy" names and branding are trademarks of ppy and aren't covered by the licence.
