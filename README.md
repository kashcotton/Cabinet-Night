<p align="center">
  <img src="assets/brand/CabinetNight-Horizontal.svg" alt="Cabinet Night" width="560">
</p>

<p align="center">
  <strong>The party layer for your HyperSpin arcade cabinet.</strong><br>
  Guests join from their phones to queue games, team up for multiplayer, vote on what's next and post high scores.<br>
  Whether HyperSpin runs on a cabinet or the living-room TV, everyone stays in the loop.
</p>

<p align="center">
  <a href="#install">Install</a> ·
  <a href="#playing-on-a-tv">On a TV</a> ·
  <a href="#how-a-night-works">How it works</a> ·
  <a href="#configuration">Configuration</a> ·
  <a href="#security">Security</a> ·
  <a href="#development">Development</a>
</p>

<p align="center">
  <img src="docs/images/cabinet-cards.png" alt="The cards Cabinet Night shows on the cabinet screen: Scan to join, and Up next with four players" width="760">
</p>

---

## Overview

A cabinet at a party usually has one person in charge and a crowd asking "what's next?". Cabinet Night turns that into a shared queue. It runs alongside HyperSpin as a HyperHQ plugin and gives every screen in the room a job:

| Screen | What it shows |
|---|---|
| **Guests' phones** | Browse your library, queue picks, join a game as P2–P4, vote and post scores. Nothing to install: scan the QR code and enter the room PIN. |
| **The cabinet or TV running HyperSpin** | A card in the corner with the join code, or who's up next. It never takes focus and never appears during a game. |
| **A second screen** (optional) | A full-screen board with what's playing, who's up, the queue and tonight's high scores. Off unless you turn it on. |
| **The host** | A console on the cabinet or your phone for calling games, setting the queue rules and running the room. |

Cabinet Night never launches games or sends input to HyperSpin. You start each game yourself, so an active run is never interrupted.

## How a night works

1. **Start HyperSpin.** Cabinet Night starts with HyperHQ, indexes your library in the background and shows a **Scan to join** card on the cabinet screen.
2. **Guests join.** They scan the code, type a name and the 4-digit room PIN, then start browsing.
3. **The queue fills up.** Each guest can have two picks in line at a time. Others vote picks up, or tap **Join as P2** to play along.
4. **You call the next game.** The pick moves to *Up next*. A card on the HyperSpin screen and every player's phone tell the players to head to the cabinet, and their phones buzz.
5. **You start it on the cabinet**, then tap **It's playing**. When it's over, tap **Game's done**. The next pick is called automatically.
6. **Scores go up.** Players post 3-initial scores from their phones and see the leaderboards there.

### Multiplayer

Cabinet Night reads each game's player count from your HyperSpin database (`<players>`, such as `2`, `1-4` or `4 Simultaneous`).

- The guest who queued a game is **P1**. Other guests in the room can take the open slots, up to the game's player count.
- Player slots are colour coded: P1 cyan, P2 magenta, P3 gold, P4 violet. The colours match on phones, the cabinet card and the TV board.
- In Democracy mode, each player who joins counts toward the pick's ranking, so a full four-player game moves up the queue.
- Joining doesn't use up a guest's own picks. Online guests (see [Remote Access](#remote-access)) take slots too and are marked with a globe, so everyone can see who's playing from elsewhere.

### Queue modes

| Mode | Order |
|---|---|
| **Democracy** (default) | Most votes and players first, ties by who queued first |
| **Host lock** | You set the order by hand |
| **Round robin** | Everyone takes turns, and whoever played least recently goes next |

House rules: a game can't be queued twice. A game that just finished can be queued again after 30 minutes. Nobody can vote for their own pick.

## Screenshots

<table>
  <tr>
    <td width="34%" valign="top"><img src="docs/images/phone-queue.png" alt="Phone queue with player slots and a Join as P3 button"></td>
    <td valign="top">
      <img src="docs/images/host-console.png" alt="Host console with the called game, the queue and the room panel">
    </td>
  </tr>
  <tr>
    <td valign="top"><sub>Phone: the queue, player slots and voting</sub></td>
    <td valign="top"><sub>The host console</sub></td>
  </tr>
</table>

<p align="center">
  <img src="docs/images/tv-board.png" alt="The optional second-screen TV board: the next game with its four players, the queue, the join code and tonight's scores" width="900"><br>
  <sub>The optional second-screen board</sub>
</p>

## Install

### Requirements

- HyperSpin with **HyperHQ** on Windows 10/11 (x64) or Linux (x64 or arm64).
- The cabinet and guests' phones on the same network.
- Optional: [ffmpeg](https://ffmpeg.org) for short video previews on phones.

### Install from HyperHQ (recommended)

No downloads and nothing to unzip. HyperHQ fetches the right package for your system, checks it and can keep it updated.

1. Make sure your HyperSpin folder is set in HyperHQ under **Settings → Paths**.
2. Open **Plugins** in the sidebar and select **Plugin repositories**.
3. Paste this into **Repository URL** and select **Add repository**:
   ```
   https://github.com/kashcotton/Cabinet-Night
   ```
4. Select **Plugins** at the top, find **Cabinet Night** under **Discover**, select **Install**, then **Install Plugin**.
5. Optional: back on **Plugin repositories**, select **Automatic updates off** to switch updates on.

That's it. On Windows, allow Cabinet Night through the firewall on **Private** networks when asked.

### What happens on first run

- **A short setup runs in the host console.** Open the host console (`http://localhost:8787/host` on the cabinet, or the address from **Show Join Info** with the host PIN on your phone). It asks three things:
  1. **Where's HyperSpin?** Cabinet Night lists every HyperSpin folder it can see (the one it's installed in, `C:\HyperSpin`, `D:\HyperSpin`, `~/HyperSpin` and so on). Pick one, or browse to it.
  2. **Artwork.** It counts how many games have wheel logos, box art and video snaps in HyperSpin's `Media` folder, plus any media folders HyperHQ shares with the plugin. Add another artwork folder here if yours lives somewhere else.
  3. **The room.** Cabinet cards, the optional TV board, what online guests can do and how many can join at once.

  Your answers are saved in `setup.json` in the data folder, so Cabinet Night never has to guess again. Run it again any time with **Run setup** in the host console. A value you later type into HyperHQ's plugin settings takes over from the saved one.
- **PINs are made for you.** A 4-digit room PIN for guests and a 6-digit host PIN. They stay the same until you change them in settings.
- **A Scan to join card appears on the HyperSpin screen.** Guests scan it and they're in.

Run the plugin's **Show Join Info** action any time to see the join link and both PINs.

### Manual install

1. Download the zip for your system from the [latest release](https://github.com/kashcotton/Cabinet-Night/releases/latest):
   `cabinet-night-windows-x64.zip`, `cabinet-night-linux-x64.zip` or `cabinet-night-linux-arm64.zip`.
2. Unzip it into a folder named `cabinet-night` inside the `plugins` folder of your HyperSpin installation, for example `C:\HyperSpin\plugins\cabinet-night\`. The folder contains:
   ```
   cabinet-night/
   ├── plugin.json
   ├── CabinetNight.exe          (CabinetNight on Linux)
   ├── icon.png
   ├── tools/cloudflared(.exe)   (used only if you turn on Remote Access)
   └── README.md, LICENSE, THIRD_PARTY_NOTICES.md, OFL-*.txt
   ```
3. Restart HyperHQ, then enable **Cabinet Night** under **Plugins**.

Manual installs don't update on their own.

## Playing on a TV

If HyperSpin runs on the TV, there's nothing extra to set up. The join card and the up-next card appear on top of HyperSpin on that TV, and everyone uses their phones.

### Optional: a second-screen board

If HyperSpin is on a cabinet and there's also a TV in the room, you can put a full-screen board on the TV showing what's playing, who's up, the queue and tonight's scores. It's off by default.

1. In the host console's **Room** panel, switch on **Second-screen TV board** (or turn on `tvBoard` in the plugin settings).
2. Point a browser on the TV at the link it shows:
   - **Smart TV:** scan the QR code with the TV's browser, or type the link in.
   - **Laptop, stick PC or Raspberry Pi:** plug it into the TV and open the link full-screen.

The link carries a private key, so other people on your Wi-Fi can't open the board without it. **New TV link** issues a fresh one.

## Configuration

Every setting is on the HyperHQ settings screen. The same settings can also come from `CN_` environment variables or command-line flags, so you can test outside HyperHQ. Later sources override earlier ones: HyperHQ settings, then environment, then flags.

| Setting | HyperHQ key | Default | Description |
|---|---|---|---|
| Databases folder | `databasesDir` | chosen in setup | Folder containing `Main Menu/Main Menu.xml`. Overrides the setup choice. |
| Extra artwork folder | `mediaRoot` | (blank) | EmuMovies-style root: `<root>/<System>/Wheel`, `Video Snaps`, … HyperSpin's own `Media` folder is always used. |
| Room PIN | `roomPin` | generated, 4 digits | PIN guests enter to join |
| Host PIN | `hostPin` | generated, 6 digits | Opens the host console from a phone. Not needed on the cabinet itself. |
| Queue mode | `defaultMode` | `democracy` | `democracy`, `host_lock` or `round_robin` |
| Picks per guest | `maxPerGuest` | `2` | Picks each guest can have queued at once (the host is exempt) |
| Replay cooldown | `requeueCooldownMin` | `30` | Minutes before a game that just played can be queued again |
| Auto-call next pick | `autoAdvance` | `true` | Mark the next pick *Up next* when a game ends. It never launches anything. |
| Join card on cabinet | `cabinetQrPopup` | `true` | Show the join card on the cabinet screen |
| Join card at start | `cabinetQrOnStart` | `true` | Show it once when the night begins |
| Up-next card on cabinet | `cabinetUpNextPopup` | `true` | Show the game and its players when you call the next pick |
| Second-screen TV board | `tvBoard` | `false` | Full-screen board for another screen. Not needed when HyperSpin itself is on the TV. |
| Card duration | `cabinetQrSeconds` | `30` | Seconds a card stays on screen |
| Card position | `cabinetQrCorner` | `bottom_right` | `bottom_right`, `bottom_left`, `top_right`, `top_left` or `center` |
| Remote Access | `remoteAccess` | `false` | Private online link for guests off your Wi-Fi |
| Online guests can | `remoteGuestPerms` | `queue_vote` | `queue_vote` (play, add and vote), `vote` or `scores` |
| Most online guests | `remoteMaxGuests` | `16` | Online joins past this are turned away and you get a heads-up |
| Online auto-off | `remoteAutoOffHours` | `6` | Hours before online access switches itself off. `0` keeps it on until you stop it. |
| Launch assist | `launchAssist` | `off` | `navigate_only` adds **Send to wheel**, which moves HyperSpin's selection to the game but never launches it |
| Port | `lanPort` | `8787` | Port phones connect to |
| Video previews | `videoPreviews` | `true` | Make 8-second silent clips from your video snaps (needs ffmpeg) |
| Data folder | `dataDir` | per-user app data | Database, cache, logs and join card images |

<details>
<summary><strong>Environment variables, flags and advanced settings</strong></summary>

<br>

Each key maps to an environment variable in `CN_UPPER_SNAKE` form and a flag in `--kebab-case` form. For example, `databasesDir` becomes `CN_DATABASES_DIR` and `--databases-dir`. Boolean flags work bare (`--remote-access`) or with a value (`--remote-access=false`).

| Key | Default | Description |
|---|---|---|
| `remotePin` | new 10-character code each time online access starts | Fixed code for online guests. Leave blank to get a fresh one every time. |
| `remotePort` | LAN port + 1 | Loopback-only port the tunnel connects to |
| `lanBind` | `0.0.0.0` | Network interface to listen on |
| `cloudflaredPath` | bundled | Use a different `cloudflared` |
| `ffmpegPath` | found on `PATH` | Location of ffmpeg |
| `indexOnStart` | `true` | Re-scan the library at startup |
| `adapter` | `auto` | `auto`, `manual` or `mock` (see [HyperSpin integration](#hyperspin-integration)) |
| `mock` | `false` | Fake library and cabinet, for testing |
| `mockSessionSeconds` | `45` | How long a mock game runs |

The default data folder is `%LOCALAPPDATA%\CabinetNight` on Windows and `~/.local/share/CabinetNight` on Linux.

</details>

## Remote Access

For friends who aren't on your Wi-Fi. **Off by default.**

When you switch on **Online access** in the host console, or run the **Start Remote Access** action:

- The bundled `cloudflared` opens a free [Cloudflare Quick Tunnel](https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/do-more-with-tunnels/trycloudflare/). You don't need an account.
- You get a random `https://….trycloudflare.com` link. It's new every time and stops working when you switch Remote Access off.
- Online guests use their own 10-character code, not the room PIN. A fresh code is made every time online access starts. **New code** replaces it and signs online guests out.
- Online access switches itself off after `remoteAutoOffHours` (6 hours by default), so a forgotten link doesn't stay open overnight.
- Online guests are full party members by default. They add games, vote and take player slots alongside everyone on the Wi-Fi, and their names carry a globe so the room can see who's remote. Narrow that with `remoteGuestPerms`.
- Online guests still get a hardened app:
  - images but no video
  - stricter lockouts after wrong codes
  - a cap on how many can join (`remoteMaxGuests`)
  - never host access
- The host console and TV board aren't reachable over the tunnel.

Traffic passes through Cloudflare's network. Share the link only with people you'd invite.

## The cabinet cards

Cabinet Night draws its own small card on the cabinet screen. It shows either **Scan to join** or **Up next** with the game and its players.

When the cards appear:
- once at startup
- whenever you call the next game
- when the queue runs dry
- when you press **Show QR on cabinet**

They never appear while a game is running, and they disappear on their own.

| Platform | How it draws |
|---|---|
| **Windows** | A layered, click-through, always-on-top window that never takes keyboard or controller focus |
| **Linux (Wayland)** | A layer-shell overlay surface with no keyboard focus and an empty input region, at the output's own scale. Works on KDE Plasma, Sway, Hyprland and other wlroots compositors. Needs `libwayland-client`. |
| **Linux (X11 or XWayland)** | An override-redirect X11 window that the window manager never focuses, with an empty input shape so clicks pass through. Needs `libX11`; uses `libXext` when present. Used when there's no Wayland session, or the compositor lacks layer-shell (GNOME). |

If neither works, the host console says why, and `join-qr.png` in the data folder can go in a theme, marquee or slideshow instead.

### Why the cards aren't drawn inside HyperSpin

HyperSpin's plugin interface (HyperHQ) gives plugins a messaging channel: settings, actions, events and a few data requests such as `navigateToGame`. It doesn't give them anywhere to draw. Themes, HyperOverlay and HyperMarquee have no API a plugin can push content into.

So the cards are separate windows built to blend in:
- they match the front end's dark, neon look;
- they sit in a corner that you choose;
- they never steal input.

If HyperSpin adds a plugin display surface, the cards can move into it. Cabinet Night keeps all overlay code behind one interface so that switch stays small.

To test the card on your cabinet without starting a night, run:

```sh
CabinetNight --show-popup --seconds 10 --cabinet-qr-corner bottom_right
```

## HyperSpin integration

Every cabinet interaction goes through one interface, `IHyperSpinAdapter`, with three implementations:

| Adapter | Behaviour |
|---|---|
| **Manual handoff** (default) | Asks you to start each game and records what you confirm. It never launches anything, sends input or takes focus. |
| **HyperHQ events** | Used automatically when HyperHQ is connected. It uses only the documented plugin protocol: Socket.IO authentication, `request`/`response`, `requestData` and `hyperHqEvent`, with a stdio fallback. Event payloads aren't documented yet, so Cabinet Night doesn't act on them by itself. It turns them into one-tap hints on the host console and logs them raw for future use. |
| **Mock** | A simulated cabinet for development and demos |

The optional **Send to wheel** (`launchAssist = navigate_only`) uses HyperHQ's documented `navigateToGame` to move the wheel to the next pick. It's refused while a game is running.

### Your library and media

- Cabinet Night reads `Databases/Main Menu/Main Menu.xml` and each system's database. It reads the fields HyperSpin uses and skips games marked `enabled="No"`.
- It finds artwork in both media layouts, matching by ROM name first, then by title:
  - **HyperSpin:** `Media/<System>/Images/Wheel`, `Images/Artwork1–4`, `Video`
  - **EmuMovies:** `<Media folder>/<System>/Wheel`, `Box`, `Snaps`, `Video Snaps`, …
  - **Folders HyperHQ shares:** when running inside HyperHQ, Cabinet Night asks for its media folders and adds them automatically. If they change, the artwork refreshes on its own.
- Phones get small copies only: WebP thumbnails, plus 240p silent previews if ffmpeg is installed. These are cached in the data folder.
- **Your original files are never modified, moved or deleted.** Cabinet Night ships no ROMs, BIOS files or media, and never downloads artwork.
- Missing art falls back to the wheel logo, then to a styled title card.

## Security

Cabinet Night is built for a living room: it treats your Wi-Fi as semi-trusted and the internet as hostile.

**Network**
- The guest server refuses connections from public IP addresses.
- Requests with an unexpected `Host` header are rejected, which blocks DNS-rebinding attacks from web pages.
- Request sizes, header counts, slow senders, connections and WebSockets per guest are all capped.

**Access**
- A room PIN for guests, a separate host PIN for the console, and a private key for each TV board link.
- All codes are compared in constant time, ignoring spaces, dashes and case.
- The host console on the cabinet itself (`localhost`) needs no PIN.

**Guessing**
- Each device is locked out after a few wrong codes. Each further lockout doubles in length.
- If wrong codes pile up from many devices at once, joining pauses for everyone for a while and the host console shows an alert with **New code** and **Turn off online** buttons.
- Online join attempts take the same time whether the code is right or wrong, and are always slowed, so guessing is both slow and blind.
- IPv6 addresses are grouped by /64, so rotating through one network's addresses doesn't buy extra guesses.

**Sessions**
- Guests get a random 256-bit token in an `HttpOnly`, `SameSite=Strict` cookie. Only a hash of it is stored.
- State-changing requests require a custom header, which blocks cross-site request forgery.
- WebSocket origins are checked.

**Rate limits**
- Joining, queueing, voting, scoring and searching are each limited per guest and per address, with bounded memory however many addresses show up.

**Content**
- Media is served only from the thumbnail cache, and paths are checked against it.
- A strict Content Security Policy is applied, along with cross-origin isolation headers. Pages load nothing from outside the app: no CDNs, no analytics, no web fonts.

**Remote Access**
- The tunnel reaches only a loopback listener with an allowlist of guest routes. The host console, TV board and settings are not reachable through it.
- Online codes are 10 characters from a 32-letter alphabet, about 10<sup>15</sup> possibilities. With the lockouts above, guessing one would take far longer than any party.
- A fresh code every time online access starts, auto-off after a few hours, and shorter online sessions.
- **New code** signs every online guest out at once and disconnects them.
- **Who's Here** in the host console lists everyone connected. **Remove** signs one guest out, drops their picks, votes and player slots, and can change the online code in the same step so they can't come back with the old link.

## Development

Requires the [.NET SDK](https://dotnet.microsoft.com/download) 10 or newer.

```sh
dotnet test                                   # unit tests

cd src/CabinetNight
dotnet run -- --standalone --mock             # fake library + simulated cabinet
dotnet run -- --standalone --databases-dir "D:/HyperSpin/Databases"
dotnet run -- --render-popup card.png --card up_next
dotnet run -- --help
```

Mock mode generates a small library of made-up games, some with missing media on purpose. It prints the join link, PINs and a QR code in the terminal. Open `http://localhost:8787/host` for the host console and `http://localhost:8787/tv` for the TV board.

### Building the plugin

```sh
scripts/build.sh                         # every package in dist/release/
scripts/build.sh linux-x64               # one platform
CN_SKIP_CLOUDFLARED=1 scripts/build.sh   # without the bundled tunnel
python3 scripts/check-release.py         # validate the packages against HyperHQ's rules
```

Each zip has `plugin.json` and a self-contained single executable at its root, so the cabinet doesn't need .NET installed. The build fetches `cloudflared` at a pinned version and checks it against pinned SHA-256 hashes. A mismatch fails the build. It also writes `hyperhq-plugin.json`, the release descriptor HyperHQ reads to pick a package and verify it.

### Releasing

1. Bump `version` in `plugin/plugin.json`.
2. Commit, then tag with the same version and push the tag:
   ```sh
   git tag v0.2.0 && git push origin v0.2.0
   ```
3. The release workflow runs the tests, checks the tag matches `plugin.json`, builds every package, validates them and publishes a GitHub release with the zips and `hyperhq-plugin.json`.

Releases are published with the `RELEASE_TOKEN` repository secret when it's set, so they show the maintainer as the author instead of `github-actions`. Use a fine-grained personal access token limited to this repository with **Contents: Read and write**. Without the secret the workflow falls back to the built-in token.

A version with a suffix such as `0.2.0-beta.1` is published as a prerelease, which HyperHQ doesn't offer to normal users. HyperHQ installs and updates only from public repositories.

### Project layout

```
src/CabinetNight/
├── Adapter/    IHyperSpinAdapter: manual handoff, HyperHQ events, mock
├── Plugin/     HyperHQ plugin host, Socket.IO and stdio transports
├── Indexer/    HyperSpin XML, media matching, thumbnails and previews
├── Domain/     Queue, player slots, sessions, scores, cabinet controller
├── Server/     HTTP API, WebSocket hub, security
├── Remote/     Cloudflare Quick Tunnel
├── Popup/      Cabinet cards: Skia renderer, Windows, Wayland and X11 overlays
└── wwwroot/    Phone app, host console, TV board, theme, fonts, brand
plugin/         plugin.json and icon
scripts/        Build and release checks
tests/          xUnit tests
```

### Files and logs

Everything Cabinet Night writes lives in the data folder:

| Path | Contents |
|---|---|
| `cabinet-night.db` | Library index, queue, players and scores (SQLite) |
| `secrets.json` | Generated PINs, codes and the TV board key |
| `cache/` | Thumbnails and preview clips, safe to delete |
| `join-qr.png` | The join card, for themes and slideshows |
| `logs/cabinet-night.log` | App log |
| `logs/hyperhq-*.json*` | Raw HyperHQ protocol data |

## Troubleshooting

| Problem | Fix |
|---|---|
| Phones can't connect | Make sure phones are on the same Wi-Fi (not a guest network), Cabinet Night is allowed through the firewall on Private networks, and the link uses the cabinet's local IP address. |
| No artwork | Open **Run setup** in the host console. The Artwork step shows how many games it found art for; add your artwork folder there if it's outside `HyperSpin/Media`. Games without art still show as title cards. |
| No video previews | Install ffmpeg or set `ffmpegPath`. |
| No card on a Linux cabinet | On Wayland, install `libwayland-client0`; on GNOME, make sure XWayland is on and `libx11-6` is installed. The host console shows the exact reason. |
| "A game is still playing" | Tap **Game's done** or **Skip** before calling the next game. |
| Remote Access won't start | Check `tools/cloudflared` exists and the cabinet has internet access. Details are in `logs/cabinet-night.log`. |
| TV board asks for a link | Switch on **Second-screen TV board** in the host console, then open its link on that screen. Links stop working after **New TV link**. |
| Library shows 0 games | Open **Run setup** in the host console and pick your HyperSpin folder. |
| Online joins are paused | Someone kept entering wrong codes. Make a new code from the host console, or wait for the pause to end. |

## Support

Report bugs and ask questions in [GitHub Issues](https://github.com/kashcotton/Cabinet-Night/issues). Include your OS, how HyperSpin is set up, and `logs/cabinet-night.log` from the data folder.

## Supporting the project

Cabinet Night is free. If it made your game night better, you can support it through [GitHub Sponsors](https://github.com/sponsors/kashcotton) or [Ko-fi](https://ko-fi.com/kashcotton).

## License

Cabinet Night is released under the [MIT License](LICENSE). Bundled components keep their own licenses, listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

---

<p align="center">
  <sub>Cabinet Night is an unofficial community plugin for HyperSpin and is not affiliated with HyperSpin.<br>
  Game titles and artwork in the screenshots belong to their respective owners.<br>
  See <a href="THIRD_PARTY_NOTICES.md">THIRD_PARTY_NOTICES.md</a> for bundled components and licenses.</sub>
</p>
