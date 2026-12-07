# HuntMe

A Dalamud plugin for **Final Fantasy XIV** (API 15) providing live S-Rank respawn tracking, a spawn condition guide with local Eorzean time/moon/weather forecasting, and an interactive S-Rank zone mapping companion.

## Installation

1. In-game, open Dalamud settings with `/xlsettings`.
2. Go to the **Experimental** tab.
3. Under **Custom Plugin Repositories**, add the following URL and click **+** (then **Save and Close**):

```text
https://raw.githubusercontent.com/ssoe/HuntMe/main/repo.json
```

4. Open `/xlplugins`, search for **HuntMe**, and install it.

## Features

- **Respawn Tracker**: Live S-Rank respawn windows across one or more Data Centers with expansion, world, and status (`Capped`, `Open`, `Closed`) filters, plus an instance-aware **Current Zone** toggle.
- **Window Details**: Click any respawn bar to inspect last kill time, window open/cap timestamps, and regular vs. post-maintenance timers.
- **Spawn Guide**: S-Rank trigger conditions, tips, and local client-computed Eorzean Time, Moon Phase, and Weather forecasts.
- **S-Rank Map**:
  - High-resolution in-game zone maps with zoom, pan, and live player position arrow.
  - Automatic elimination of B-Rank, A-Rank, and previous S-Rank spawn points, highlighting the final remaining spot when mapping is complete.
  - Local manual spawn-point toggling (left-click) and in-game map flag placement (right-click).
  - Native Aetheryte icons with hover details and click-to-teleport support (via [Teleporter](https://github.com/pohky/TeleporterPlugin) IPC when installed).

## Commands

| Command | Description |
| --- | --- |
| `/huntme` or `/hm` | Toggle the main HuntMe window |
| `/hm map` | Open the S-Rank Map window |
| `/hm config` | Open Data Center selection settings |

## Building Locally

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
dotnet build HuntMe.sln -c Release
```

To point a local build at your own backend server, copy `HuntMe/BuildSecrets.props.example` to `HuntMe/BuildSecrets.props` (gitignored) and fill in `HuntMeServerUrl` and `HuntMeReadToken`.

## Contributing & Bug Reports

Bug reports, feature suggestions, and pull requests are welcome! Please use the [Issues](https://github.com/ssoe/HuntMe/issues) tab to report bugs or request features.

## Credits

- Built with [Dalamud](https://github.com/goatcorp/Dalamud) and [Dalamud.NET.Sdk](https://github.com/goatcorp/Dalamud.NET.Sdk).
- S-Rank spawn point dataset derived from [HuntHelper](https://github.com/img02/HuntHelper) (MIT License).
