# Astra for Lethal Company

A game integration for Astra on the [Astra Unity foundation](https://github.com/mihailinl/astra-bepinex): it makes Astra better in Lethal Company.

## Install with Astra

Paste this repository's address into Astra's **Games** tab:

```
https://github.com/mihailinl/astra-lethal
```

Astra fetches the latest release's `astra-gi.zip`, installs it into a profile of its own and
launches Lethal Company with it when you press Play. Integrations are not reviewed by Astra and
are always shown as **Experimental**.

## What she does

She comes along on the job: beside your employee, in the camera you look through, in and out of the
facility. With **Astra Link** (Astra starts the game with it, and grants only what you switch on for
the game) her AI also:

- reads the round for you: the moon, its weather and clock, the hours until the ship leaves, the
  quota and its deadline, the scrap near you or on the whole moon, the creatures near you, and what to
  sell at the Company to meet the quota with the least wasted (`get_status`, `scrap_report`,
  `threats_nearby`, `quota_plan`);
- waits, comes or follows when asked (`move`);
- warns you of a dangerous creature within 10 m of her that nothing hides from her: where it is, in a few
  ready words over her head (no AI, no voice), once per creature, at most one warning in 20 seconds; she
  keeps by you until it is gone, then goes on with what she did;
- leads you out of the facility, to its main entrance or a fire exit, or back to the ship, walking
  ahead and waiting when you fall behind (`guide`);
- carries scrap into the ship for you, where it counts toward the quota: what you hold, the nearest
  piece, or every piece near you, one at a time; when a creature comes near she sets it down and goes
  back for it after, and she drops it when the ship begins to leave (`carry_to_ship`);
- brings you a piece of the crew's equipment from the ship, wherever you are (`bring`);
- at the Company, carries the ship's scrap onto its counter for you: what meets the quota with the
  least wasted, or all of it (`sell`);
- when you ask, in a game you host alone, presses the ship's buttons for you — the hangar door and the
  teleporter — and works the facility's secure doors, turrets, mines and spike traps with their
  terminal codes (`ship_door`, `teleport_me`, `facility`), and orders equipment from the
  terminal's store with the crew's credits (`buy`).

What the AI may do and what it is told is declared in `astra-gi.toml` (`[integration.link]`), with its
schemas and her skill in `astra/`; `LethalLink.cs` answers it.

## Build

No game folder needed: every game type (`StartOfRound`, `GameNetworkManager`,
`PlayerControllerB`…) is reached by NAME at run time through the Astra SDK's
`Astra.Sdk.GameType` (and `Lethal.cs` for the few methods it calls), never compiled against — this
builds from public packages alone (the Astra SDK, `BepInEx.Core`, `UnityEngine.Modules`).

```bash
tools/fetch.sh            # once, and after a foundation bump: the pinned SDK and foundation
dotnet build -c Release
```

Before a commit that touches Link or a game name:

```bash
python tools/check-link.py <an AstraPlugins checkout on master>   # the spec's own schemas and rules
dotnet run --project ../astra-bepinex/tools/check-game-members -- check "<Lethal Company>/Lethal Company_Data/Managed" members.tsv
```

A tagged push (`v*`) builds `astra-gi.zip` into a DRAFT GitHub release through
`.github/workflows/release.yml`; publish it by hand once the catalogue has pinned its digest. To build the same zip locally (no CI, for testing the layout):

```bash
# once: unpack the pinned BepInEx release beside this repo's own Release build
curl -LO https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.5/BepInEx_win_x64_5.4.23.5.zip
unzip BepInEx_win_x64_5.4.23.5.zip -d bepinex-dist
# build the Astra foundation once (astra-bepinex/tools/pack.sh), then:
tools/make-astra-gi.sh
```

`tools/fetch.sh` unpacks the foundation into `foundation/unpacked`: `FOUNDATION_DIR=foundation/unpacked
tools/make-astra-gi.sh` packs against it. To build against a local, unreleased Astra SDK, put its
package into `nuget-local/` (the `astra-local` source in `nuget.config`).

## Try Link in the game before a release

Astra gives Link only to an integration of its signed catalogue, and a Play without Link removes a
link file an earlier Play left. To try an unreleased build, `tools/MockLink` (a copy of astra-repo's,
the same in every game) stands in for Astra's Link socket and is never softer than it:

1. In Astra, press Play for Lethal Company once (it writes the bridge's port and token into the
   game's profile), then close the game.
2. `dotnet run --project tools/MockLink -- --profile <the game's Astra profile>` and leave it running.
3. Start the game from Steam with the profile's BepInEx:
   `steam.exe -applaunch 1966720 --doorstop-enabled true --doorstop-target-assembly "<profile>/BepInEx/core/BepInEx.Preloader.dll"`.
4. In MockLink: `call get_status`, `call carry_to_ship what=from_me`, `turn`, `call stop_work`…

## Install (by hand, until the Astra marketplace installs it)

Copy `bin/Release/*/AstraLethal.dll` and `astra-item.json` into
`<game>/BepInEx/plugins/AstraLethal/`. The game also needs BepInEx and the Astra foundation in
`BepInEx/plugins/Astra/`. **Never ship the foundation's DLLs with this plugin**: it is installed once
per game and updates by itself.

## Rules of the road

- Send raw facts (`climbing = true`), never animation names for movement: her animation set decides
  what a fact looks like, and a pack author can change it without touching code.
- Never touch rendering, the socket or the frame ring. The foundation owns them; if you need
  something from them, open an issue on the foundation.
- Single-player and co-op games without anti-cheat only.

License: MIT.
