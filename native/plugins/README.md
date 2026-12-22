# BetterRusted C++ plugins

Native plugins for BetterRusted (ABI 1.1). Build all of them with MSVC, GCC or Clang:

```bash
cmake -S native/plugins -B build/plugins
cmake --build build/plugins --config Release
```

Copy `build/plugins/out/*.dll` (or `*.so`) into `<server>/betterrusted/native/`; they load and reload while the server runs.
Every plugin writes its config to `<server>/betterrusted/config/plugins/<Name>.json` on first load. Edit it in the admin
panel (Plugins > Config) and press Reload.

| Plugin | What it does | Commands |
|---|---|---|
| BetterChat | Shows group chat prefixes in front of names. Set a group's **Chat prefix** and **Prefix color** in the panel (Groups > Edit); changes apply to the next message. Optional name color from the group and message colors per group. | `betterchat.groups <steamid>` (console) |
| BetterLoot | Server rates: `Rate` 2, 5, 100 ... for gathering, finishing bonus, pickups and stackable loot in crates and barrels, with per-item and per-category overrides. Weapons, attire and tools keep vanilla amounts by default. | `/rates`; `betterloot.setrate <n\|reset>` or `/setrate` (permission `betterloot.admin`) |
| Kits | Kits with an in-game GUI, cooldowns and use limits (stored in MySQL) and per-kit permissions. Defaults: `starter` (everyone), `pvp` (`kits.pvp`), `build` (`kits.build`). Grant the permissions to a group in the panel. `AutoKit` gives a kit on every respawn. | `/kit`, `/kit <name>`, `/kit list`; `kits.reset <steamid>` (`kits.admin`) |
| BetterMap | Removes monuments while the world loads (default: Bandit Camp; the Outpost stays) adds Airwolf heli vendors next to ranches (`stables_a`; add `stables_b` for Large Barns) and Drone Marketplaces (delivery posts) next to Ranches and Large Barns. The pad goes on the flattest dry spot 35-70 m away unless `HeliVendors.Offsets` fixes it. Removals need a server restart. | `bettermap.monuments`, `bettermap.respawn` (console) |

| BetterElectricity | Keeps the Power Plant at full power by simulating heavy fuses (`powergrid.simulatePowerPlantFuses`), so players cannot switch it off by pulling fuses; real fuses never decay and Drone Marketplace terminals (delivery) always accept orders. Unloading restores the previous values. | `betterelectricity.status` (console) |
| OutpostShop | `AddToMachines` adds orders to existing Outpost machines (default: Test Generator for 6000 scrap on the machine selling most Electrical items; a separate "Elektro" machine is placed if it already has 7 orders). Extra NPC vending machines at the Outpost with fixed prices and infinite stock. Default: a buyback machine next to the farming machine (20 fertilizer -> 10 scrap, cloth, leather, animal fat, pumpkin, corn, potato). Up to 7 orders per machine; add machines in the config. | `/outpostshop place <n>` / `reset <n>`, `outpostshop.respawn` (`outpostshop.admin`) |

| BetterStacks | Item stack sizes x2 (`Multiplier`), with per-category multipliers, exact per-item sizes and exclusions; always computed from the game's original sizes, restored on unload. | `betterstacks.info <item>` (console) |

| GroupShare | Shares tool cupboard, code lock, key lock and auto turret authorization within a team: team mates count as authorized wherever a sharing member is, including buildings built before, and lose it when they leave the team. Players switch sharing of their own authorizations with `/groupshare [on\|off]` (stored in MySQL). Messages are configurable (Czech by default). | `/groupshare` |

| BetterPVEZ | Zones: Safe (green: Ranches, Large Barns, fishing villages, Outpost), PVP (red: every other monument incl. oil rigs and underwater labs) and PVE everywhere else (blue tint). PvP only when both players stand in a PVP zone; other players' buildings and deployables can only be damaged inside PVP zones; damage through turrets, traps and fire counts as the owner's. Zones are drawn on the map, players see their zone on screen and get a chat message when it changes. Monument lists, radii, colors, custom zones and Czech messages are configurable. | `/zone`, `pvez.zones` (console) |

| BetterUpdate | Countdown banner and chat messages before a server update or restart; started by `installer/updater.ps1` over RCON. Czech messages, configurable. | `betterupdate.notify <s> [reason]`, `betterupdate.cancel`, `betterupdate.status` |

Removing Bandit Camp also removes its vanilla shops and the Airwolf vendor there; BetterMap's ranch vendors replace the latter.
