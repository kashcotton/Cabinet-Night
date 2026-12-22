<p align="center">
  <img src="assets/brand/CabinetNight-Horizontal.svg" alt="Cabinet Night" width="560">
</p>

<p align="center">
  <strong>The party layer for your HyperSpin arcade cabinet.</strong><br>
  Guests join from their phones to queue games, team up for multiplayer, vote on what's next and post high scores.<br>
  The cabinet and the TV keep everyone in the loop.
</p>

<p align="center">
  <a href="#install">Install</a> ·
  <a href="#how-a-night-works">How it works</a> ·
  <a href="#configuration">Configuration</a> ·
  <a href="#security">Security</a> ·
  <a href="#development">Development</a>
</p>

<p align="center">
  <img src="docs/images/tv-board.png" alt="The TV board: the next game with its four players, the queue, the join code and tonight's scores" width="900">
</p>

---

## Overview

A cabinet at a party usually has one person in charge and a crowd asking "what's next?". Cabinet Night turns that into a shared queue. It runs alongside HyperSpin as a HyperHQ plugin and gives every screen in the room a job:

| Screen | What it shows |
|---|---|
| **Guests' phones** | Browse your library, queue picks, join a game as P2–P4, vote and post scores. Nothing to install: scan the QR code and enter the room PIN. |
| **The cabinet** | A small card in the corner with the join code, or who's up next. It never takes focus and never appears during a game. |
| **The TV** | A full-screen board with what's playing, who's up, the queue, the join code and tonight's high scores. |
| **The host** | A console on the cabinet or your phone for calling games, setting the queue rules and running the room. |

Cabinet Night never launches games or sends input to HyperSpin. You start each game yourself, so an active run is never interrupted.

## How a night works

1. **Start HyperSpin.** Cabinet Night starts with HyperHQ, indexes your library in the background and shows a **Scan to join** card on the cabinet screen.
2. **Guests join.** They scan the code, type a name and the 4-digit room PIN, then start browsing.
3. **The queue fills up.** Each guest can have two picks in line at a time. Others vote picks up, or tap **Join as P2** to play along.
4. **You call the next game.** The pick moves to *Up next*. The cabinet card, the TV and every player's phone tell the players to head to the cabinet, and their phones buzz.
5. **You start it on the cabinet**, then tap **It's playing**. When it's over, tap **Game's done**. The next pick is called automatically.
6. **Scores go up.** Players post 3-initial scores from their phones. Leaderboards show on the phones and the TV.

### Multiplayer

Cabinet Night reads each game's player count from your HyperSpin database (`<players>`, such as `2`, `1-4` or `4 Simultaneous`).

- The guest who queued a game is **P1**. Other guests in the room can take the open slots, up to the game's player count.
- Player slots are colour coded: P1 cyan, P2 magenta, P3 gold, P4 violet. The colours match on phones, the TV and the cabinet card.
- In Democracy mode, each player who joins counts toward the pick's ranking, so a full four-player game moves up the queue.
- Joining doesn't use up a guest's own picks. Online guests (see [Remote Access](#remote-access)) can vote but can't take a slot, because they aren't at the cabinet.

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
      <img src="docs/images/cabinet-cards.png" alt="Cabinet cards: Scan to join, and Up next with players">
      <br><br>
      <img src="docs/images/host-console.png" alt="Host console with the called game, queue, room and TV board panels">
    </td>
  </tr>
  <tr>
    <td valign="top"><sub>Phone: the queue, player slots and voting</sub></td>
    <td valign="top"><sub>Cabinet cards (join and up next) and the host console</sub></td>
  </tr>
</table>

## Install

### Requirements

- HyperSpin with **HyperHQ** on Windows 10/11 or Linux (x64).
- The cabinet and guests' phones on the same network.
- Optional: [ffmpeg](https://ffmpeg.org) for short video previews on phones.

### Steps

1. Download `cabinet-night-<version>-win-x64.zip` or `cabinet-night-<version>-linux-x64.zip`, or [build it](#development).
2. Unzip it into your HyperHQ plugins folder so the plugin sits in its own `cabinet-night` folder. On Windows that's:
   ```
   C:\ProgramData\HyperSpin\plugins\cabinet-night\
   ```
   The folder contains:
   ```
   cabinet-night/
   ├── plugin.json
   ├── CabinetNight.exe          (CabinetNight on Linux)
   ├── icon.png
   ├── tools/cloudflared(.exe)   (used only if you turn on Remote Access)
   └── README.md, THIRD_PARTY_NOTICES.md, OFL-*.txt
   ```
3. In HyperHQ, open **Plugins → Cabinet Night**, enable it, and set **HyperSpin Databases folder** (for example `C:\HyperSpin\Databases`). If your media lives outside `HyperSpin\Media`, also set **Media folder**.
4. On Windows, allow Cabinet Night through the firewall on **Private** networks when asked.
5. Run the plugin's **Show Join Info** action to see the join link, the room PIN and the host PIN.

The PINs are generated on first run and stay the same until you change them in settings.

### Put the board on a TV

Open the host console's **Room** panel and point any browser at the **TV board** link:

- **Smart TV:** scan the TV board QR code with the TV's browser, or type the link in.
- **Laptop, stick PC or Raspberry Pi:** plug it into the TV and open the link full-screen.
- **The cabinet itself:** open `http://localhost:8787/tv`. No link key is needed there.

The link carries a private key, so other people on your Wi-Fi can't open the board without it. **New TV link** issues a fresh one.

## Configuration

Every setting is on the HyperHQ settings screen. The same settings can also come from `CN_` environment variables or command-line flags, so you can test outside HyperHQ. Later sources override earlier ones: HyperHQ settings, then environment, then flags.

| Setting | HyperHQ key | Default | Description |
|---|---|---|---|
| Databases folder | `databasesDir` | (blank) | Folder containing `Main Menu/Main Menu.xml` |
| Media folder | `mediaRoot` | (blank) | EmuMovies-style root: `<root>/<System>/Wheel`, `Video Snaps`, … |
| Room PIN | `roomPin` | generated, 4 digits | PIN guests enter to join |
| Host PIN | `hostPin` | generated, 6 digits | Opens the host console from a phone. Not needed on the cabinet itself. |
| Queue mode | `defaultMode` | `democracy` | `democracy`, `host_lock` or `round_robin` |
| Picks per guest | `maxPerGuest` | `2` | Picks each guest can have queued at once (the host is exempt) |
| Replay cooldown | `requeueCooldownMin` | `30` | Minutes before a game that just played can be queued again |
| Auto-call next pick | `autoAdvance` | `true` | Mark the next pick *Up next* when a game ends. It never launches anything. |
| Join card on cabinet | `cabinetQrPopup` | `true` | Show the join card on the cabinet screen |
| Join card at start | `cabinetQrOnStart` | `true` | Show it once when the night begins |
| Up-next card on cabinet | `cabinetUpNextPopup` | `true` | Show the game and its players when you call the next pick |
| Card duration | `cabinetQrSeconds` | `30` | Seconds a card stays on screen |
| Card position | `cabinetQrCorner` | `bottom_right` | `bottom_right`, `bottom_left`, `top_right`, `top_left` or `center` |
| Remote Access | `remoteAccess` | `false` | Private online link for guests off your Wi-Fi |
| Online guests can | `remoteGuestPerms` | `queue_vote` | `queue_vote`, `vote` or `scores` |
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
| `remotePin` | generated, 8 characters | Code online guests enter |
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
- Online guests use their own 8-character code, not the room PIN. **New code** replaces it and signs current online guests out.
- Online guests get a reduced app:
  - only what `remoteGuestPerms` allows
  - images but no video
  - stricter lockouts after wrong codes
  - no player slots, and never host access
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
| **Linux (X11 or XWayland)** | An override-redirect X11 window that the window manager never focuses, with an empty input shape so clicks pass through. Needs `libX11`; uses `libXext` when present. |
| **Linux (Wayland only)** | No overlay. Enable XWayland, or use `join-qr.png` from the data folder in a theme, marquee or slideshow. |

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
- Phones get small copies only: WebP thumbnails, plus 240p silent previews if ffmpeg is installed. These are cached in the data folder.
- **Your original files are never modified, moved or deleted.** Cabinet Night ships no ROMs, BIOS files or media, and never downloads artwork.
- Missing art falls back to the wheel logo, then to a styled title card.

## Security

Cabinet Night is built for a living room: it treats your Wi-Fi as semi-trusted, not hostile.

**Network**
- The guest server refuses connections from public IP addresses.
- Requests with an unexpected `Host` header are rejected, which blocks DNS-rebinding attacks from web pages.

**Access**
- A room PIN for guests, a separate host PIN for the console, and a private key for each TV board link.
- Wrong guesses are rate-limited and locked out per device. All codes are compared in constant time.
- The host console on the cabinet itself (`localhost`) needs no PIN.

**Sessions**
- Guests get a random 256-bit token in an `HttpOnly`, `SameSite=Strict` cookie. Only a hash of it is stored.
- State-changing requests require a custom header, which blocks cross-site request forgery.
- WebSocket origins are checked.

**Rate limits**
- Joining, queueing, voting, scoring and searching are each limited per guest and per address.

**Content**
- Media is served only from the thumbnail cache, and paths are checked against it.
- A strict Content Security Policy is applied. Pages load nothing from outside the app: no CDNs, no analytics, no web fonts.

**Remote Access**
- The tunnel reaches only a loopback listener with an allowlist of guest routes.
- Online guests get separate codes, stricter limits and secure cookies.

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
scripts/build.sh                         # Windows and Linux zips in dist/
scripts/build.sh linux-x64               # one platform
CN_SKIP_CLOUDFLARED=1 scripts/build.sh   # without the bundled tunnel
```

Each zip contains a self-contained single executable, so the cabinet doesn't need .NET installed. The build fetches `cloudflared` at a pinned version and checks it against pinned SHA-256 hashes. A mismatch fails the build.

### Project layout

```
src/CabinetNight/
├── Adapter/    IHyperSpinAdapter: manual handoff, HyperHQ events, mock
├── Plugin/     HyperHQ plugin host, Socket.IO and stdio transports
├── Indexer/    HyperSpin XML, media matching, thumbnails and previews
├── Domain/     Queue, player slots, sessions, scores, cabinet controller
├── Server/     HTTP API, WebSocket hub, security
├── Remote/     Cloudflare Quick Tunnel
├── Popup/      Cabinet cards: Skia renderer, Windows and X11 overlays
└── wwwroot/    Phone app, host console, TV board, theme, fonts, brand
plugin/         plugin.json and icon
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
| No artwork | Set **Media folder**, then run **Rebuild Index**. Games without art still show as title cards. |
| No video previews | Install ffmpeg or set `ffmpegPath`. |
| No card on a Linux cabinet | Check that HyperSpin runs under X11 or XWayland and that `libx11-6` is installed. The host console shows the exact reason. |
| "A game is still playing" | Tap **Game's done** or **Skip** before calling the next game. |
| Remote Access won't start | Check `tools/cloudflared` exists and the cabinet has internet access. Details are in `logs/cabinet-night.log`. |
| TV board asks for a link | Open the TV board link from the host console on that screen. Links stop working after **New TV link**. |

---

<p align="center">
  <sub>Cabinet Night is an unofficial community plugin for HyperSpin and is not affiliated with HyperSpin.<br>
  See <a href="THIRD_PARTY_NOTICES.md">THIRD_PARTY_NOTICES.md</a> for bundled components and licenses.</sub>
</p>
