# HuntMe

A Dalamud plugin for **Final Fantasy XIV** providing live S-Rank respawn tracking, a spawn condition guide with Eorzean time/moon/weather forecasting, and an interactive S-Rank mapping companion.

Backend powered by HoneyHunts.

Join the Honeyhunts community [discord here](https://discord.gg/6sBwsQ3kyN)

## Screenshots
<img width="1270" height="896" alt="Respawn tracker" src="https://github.com/user-attachments/assets/006b49fe-6ab7-490a-9250-437a1a62fa1a" />
<img width="1476" height="581" alt="Spawn guide" src="https://github.com/user-attachments/assets/9c1df93b-9600-4ebc-94b5-41b4e1d67478" />
<img width="1276" height="883" alt="mapping" src="https://github.com/user-attachments/assets/2222cec0-1dc2-4940-a724-a2e9c92b96b0" />
<img width="579" height="299" alt="settings" src="https://github.com/user-attachments/assets/ce59ae99-5b5a-49f3-bbcc-58ed333acb17" />
<img width="756" height="735" alt="image" src="https://github.com/user-attachments/assets/cd61bdc9-3663-4f86-85ee-ff08c6ebd7b0" />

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
- **Spawn Guide**: S-Rank trigger conditions, tips, Eorzean Time, Moon Phase, and Weather forecasts, plus a built-in **Kill Counter** for kill-based S-Ranks (embedded in Spawn Guide or popped out as a standalone window via `/hcount`).
- **S-Rank Map**:
  - High-resolution in-game zone maps with zoom, pan, and live player position arrow.
  - Automatic elimination of B-Rank, A-Rank, and previous S-Rank spawn points, highlighting the final remaining spot when mapping is complete.
  - Local manual spawn-point toggling (left-click) and in-game map flag placement (right-click).
  - Native Aetheryte icons with hover details and one-click built-in Teleport support.

## Commands

| Command               | Description                           |
| --------------------- | ------------------------------------- |
| `/huntme` or `/hm`    | Toggle the main HuntMe window         |
| `/hmap`               | Toggle the S-Rank Map window          |
| `/hcount`             | Toggle the S-Rank Kill Counter window |
| `/hmc` or `/hmconfig` | Toggle Data Center selection settings |

## Architecture & Server → Client Communication

HuntMe is **strictly read-only** from the game client's perspective. The plugin never reports gameplay data back to the server — it only receives aggregated hunt state over HTTPS.

### What the Client Sends

The plugin only performs HTTP `GET` requests containing:

- The Data Center ID(s) you chose to track (`?dcIds=...`, auto-detected from your current world or selected in `/hmc`).
- Standard caching/resume headers (`If-None-Match` ETag and `Last-Event-ID`).
- A read-only bearer token embedded at release build time.

**Nothing else is ever uploaded** — no character names, account IDs, player positions, chat logs, manual map marks, or in-game mob sightings.

### What the Server Sends

On startup (or when you change Data Centers), the client syncs in three steps:

1. **Static Reference Bundle** (`GET /api/v1/static/bundle`, ETag-cached)
   - Data Centers, worlds, zones, S-Rank metadata (regular/post-maintenance timers, spawn conditions, tips), and S-Rank spawn point coordinates.
2. **Initial State Snapshot** (`GET /api/v1/snapshot?dcIds=...`)
   - Current S-Rank respawn/alive states, currently eliminated mapping nodes, latest maintenance timestamps, and active multi-instance zone counts for your selected Data Center(s).
3. **Live Push Stream** (`GET /api/v1/stream?dcIds=...` via Server-Sent Events)
   - Lightweight real-time events pushed only when something changes on your tracked Data Center(s):
     - `mob_update` — S-Rank spawns, HP/player updates, and kills.
     - `mapping_update` — Individual spawn points eliminated by B-Rank, A-Rank, or S-Rank activity.
     - `cycle_reset` — Resets zone mapping after an S-Rank kill.
     - `maintenance_update` — Server maintenance reset timestamps.
     - `zone_instances_update` — Updates active zone instance counts across patches.

If the connection drops, the client automatically reconnects with exponential backoff (`2s`–`60s`) and resumes via `Last-Event-ID`.

## Building Locally

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
dotnet build HuntMe.sln -c Release
```

To point a local build at your own backend server, copy `HuntMe/BuildSecrets.props.example` to `HuntMe/BuildSecrets.props` (gitignored) and fill in `HuntMeServerUrl` and `HuntMeReadToken`. Contact if absolutely needed for local build.

## Contributing & Bug Reports

Bug reports, feature suggestions, and pull requests are welcome! Please use the [Issues](https://github.com/ssoe/HuntMe/issues) tab to report bugs or request features.

## Credits

- Built with [Dalamud](https://github.com/goatcorp/Dalamud) and [Dalamud.NET.Sdk](https://github.com/goatcorp/Dalamud.NET.Sdk).
- S-Rank spawn point dataset derived from [HuntHelper](https://github.com/img02/HuntHelper) (MIT License).
- S-Rank spawn conditions and tips derived from [Faloop](https://faloop.app)
