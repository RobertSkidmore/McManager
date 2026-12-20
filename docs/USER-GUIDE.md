# McManager 1.0: guide for friends

McManager runs a Minecraft Java server for you and your friends. You don't need to know anything about
servers: it downloads everything, keeps the server running, backs it up every night and helps friends join.

## Get started (Windows)

1. Run **McManager Setup.exe**. Windows may say it's from an unknown publisher: choose *More info → Run anyway*.
2. Type your Minecraft Java name. McManager checks it and shows your skin.
3. Name your server, pick an icon and how many friends will play at once.
   - **Change** lets you pick an older Minecraft version, a world seed, creative mode, a difficulty or hardcore.
   - **Already have a world or server? Bring it in** copies a single-player world (it finds the ones in the
     Minecraft Launcher, Modrinth, CurseForge, Prism and MultiMC) or a server folder. Your character and inventory
     come along. The original folder is not changed.
4. Click **Build my server**. Windows asks once for permission: that installs the small background part that
   keeps your servers running, even when the app is closed.
5. **Opening it to friends**: McManager can get a free address from playit.gg so friends anywhere can join.
   Approve it once in your browser (free account). Or choose *Only my Wi-Fi for now* and do it later in the
   server's Settings → Connection.

## Let friends in

Only people on the server's list can join.

- Click **Invite people**, type their Minecraft Java name and send them the message it shows (it has the address).
- In Minecraft they go to *Multiplayer → Add Server* and paste the address.

## Run it on another computer

A PC that stays on (a spare desktop or a home server) is better than your gaming PC.

1. On that computer, install McManager and choose **Show a pairing code** on the first screen.
   On Linux without a screen: download `McManager-host-linux-x64.tar.gz` (or `-arm64`) from the newest GitHub release, unpack it, run `./install.sh`, then
   `./mcmanager-host pair`.
2. On your PC: **New server → Where should it run? → Another computer**, or the **+** next to *Machines*,
   then type the 6-digit code.
3. Same home network: it finds the other computer by itself. Elsewhere: type its address too (its Tailscale
   address works from anywhere).

**Linux computer you can SSH into?** Choose **Install over SSH** instead, type its address, your user name
there and your password (used once, never saved; leave it empty if your PC has an SSH key for it), and
press **Install**. McManager logs in, downloads the Linux version from GitHub there, installs it and links
it to your PC. If it says the service only runs while you're logged in, run the `sudo loginctl enable-linger`
command it shows once on that computer.

## Mods and data packs

**Mods tab → Add mods** searches Modrinth for mods that work on your server's version; restart to load them.
**Data packs** adds packs from Modrinth or Vanilla Tweaks to the world; turn them on or off while the server runs.
**Resource packs** takes a .zip; McManager combines your packs and sends them to players when they join
(restart to apply). It serves the file from this PC (port 47803), and through playit when the server is public.

## Bedrock players (phones, consoles, Windows Bedrock)

**Settings → Connection → Let Bedrock players join.** McManager adds Geyser and Floodgate and restarts the server.
In Bedrock: *Play → Servers → Add server* with the address and port shown. Add players by Xbox gamertag; if it
isn't found, have them try joining once, then add them again. Appears only once Geyser supports your Minecraft version.

## Play on a friend's server

**Servers → Add a friend's server**, paste their address. McManager shows when it's up and who's playing.

## What it does by itself

- Backs up twice a day and keeps the last 10 (change it in Settings → Schedule). Restore from the Backups tab.
- Starts the server again if it crashes, and tells you why in plain words.
- Checks for mod updates, tests them on a copy, and asks you before using them.

## Handy extras

- **Files tab**: open and edit any text file in the server folder. Deleted or changed files are kept for 7 days
  (*Open the trash* at the bottom of the list) and can be put back.
- **Settings → Schedule → Timed commands**: run a console command every day, like `say Good morning` at 8:00.
- **Backups**: give a backup a label before a big change. *⋯ → Check this backup* reads an old one back to be sure.
- **World → Check for damage** and **Settings → Connection → Check connection** run the matching test and say what to fix.
- **Keyboard**: Ctrl+K searches everything, Ctrl+1 to 9 opens a server tab, F5 gets the latest numbers.
- If something goes wrong, *Settings → About* shows where the log files are.

## Uninstall

Windows *Settings → Apps → McManager → Uninstall*. Servers stop. Worlds and backups stay in
`C:\ProgramData\McManager` until you delete that folder.

## Optional: Microsoft sign-in

Sign-in with a Microsoft account appears when the app has an Azure app ID (a free registration; put the ID in
`%APPDATA%\com.bobathy.mcmanager\ms-client-id.txt` or build with `MCM_MS_CLIENT_ID`). Without it,
you just type your Minecraft name, which is all McManager needs.
