# McManager

**Run a Minecraft Java server for you and your friends without knowing anything about servers.**

McManager downloads everything, keeps your server running, backs it up every night, tests mod updates
before installing them, and helps your friends join. It runs on Windows and Linux, on your own PC, on a
spare computer at home, or on a cloud machine.

![Home screen](docs/images/home.png)

## What it does

- **Set up in a few clicks.** Type your Minecraft name, name your server and press *Build my server*.
  Bring in an existing single-player world or server folder (vanilla, Fabric, Paper, Forge and more).
- **Friends can join from anywhere.** You can get a free public address through [playit.gg](https://playit.gg),
  or use port forwarding, or keep it on your home network only.
- **Only invited players get in.** Invite people by Minecraft name. Bedrock players (phones and consoles) can
  join too, through Geyser and Floodgate.
- **Safe mod updates.** McManager finds new mod versions on Modrinth, test-starts the server with them on a
  copy first, and asks you before installing. It rolls back on its own if something breaks.
- **Backups.** A backup every night, checked after it's written, and one-click restore.
- **Keep an eye on it.** Server speed, memory, players, a live map, stats, a crash viewer, an activity log and
  suggestions for fixing lag.
- **Several machines.** Pair another computer with a 6-digit code and manage all its servers from one app.

| Server overview | Performance | Mods (dark theme) |
| --- | --- | --- |
| ![Server overview](docs/images/server.png) | ![Performance](docs/images/performance.png) | ![Mods](docs/images/mods-dark.png) |

*The screenshots use made-up demo data.*

For a walk-through of using the app, see the [user guide](docs/USER-GUIDE.md).

## How it's built

| Folder | What it is |
| --- | --- |
| `McManager.UI` | The app's screens. React 19, HeroUI v3 and Tailwind CSS v4. Opened in a normal browser, it runs as a clickable demo with made-up data. |
| `McManager.Desktop` | The desktop app (Tauri 2, Rust) that wraps the screens and installs the host service. |
| `McManager.Host` | The background service (.NET 8). It creates, starts and pairs servers. It runs as a Windows service or a Linux user service. |
| `McManager.Agent` | One agent per Minecraft server (.NET 8). It handles backups, mods, updates, players, monitoring and tests. |
| `McManager.Shared` | Code shared by the host and the agents. |
| `McManager.Tests` | Unit tests (xUnit). |

## Building it yourself

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and [Node.js](https://nodejs.org) 22
or newer. The desktop app also needs [Rust](https://rustup.rs) and the
[Tauri prerequisites](https://tauri.app/start/prerequisites/).

**Try the screens with demo data:**

```sh
cd McManager.UI
npm ci
npm run dev        # then open http://127.0.0.1:5179
```

**Run the tests:**

```sh
dotnet test McManager.sln
```

**Build the Windows installer** (on Windows, in PowerShell):

```powershell
cd McManager.Desktop
./build-windows.ps1
# Output: src-tauri\target\release\bundle\nsis\McManager_*_x64-setup.exe
```

**Build the Linux package for a computer with no screen:**

```sh
tools/build-linux-host.sh
# Output: publish/linux/McManager-host-linux-x64.tar.gz
```

### Optional: Microsoft sign-in

Signing in with a Microsoft account needs your own Azure app registration. Build with the
`MCM_MS_CLIENT_ID` environment variable set to its client ID. Without it, McManager just asks for the
player's Minecraft name and checks it against Mojang's public lookup.

## Status

Version 1.0. It is tested on Linux. The Windows installer builds but has had little testing so far. It is a hobby project, so expect rough edges.
Bug reports and pull requests are welcome.

## License

[MIT](LICENSE). Fonts and other third-party parts are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

McManager is not an official Minecraft product. It is not approved by or associated with Mojang or Microsoft.
