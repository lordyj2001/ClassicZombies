# ClassicZombies

Oxide/uMod plugin for Rust that adds classic zombies using the **NpcSpawn** API.

## Features
- Roaming zombies evenly distributed across the map
- Monthly large horde that attacks online players (with leader)
- Sound investigation (gunfire attracts zombies)
- Low-health retreat
- Tighter horde formations
- Radiation damage on hit
- 1% chance of one-shot from behind
- Automatic respawn of dead roaming zombies
- Dynamic redistribution of spawn points
- Configurable via JSON

## Requirements
- [NpcSpawn](https://codefling.com/extensions/npc-spawn) (Codefling)
- Kits plugin (for loadouts)

## Installation
1. Place `ClassicZombies.cs` in `oxide/plugins/`
2. Create a kit named `zombie` (and optionally `zombie_leader`)
3. Reload: `oxide.reload ClassicZombies`

## Commands
- `/zombie spawn [count]` - Spawn extra zombies
- `/zombie horde` - Force the monthly horde
- `/zombie clear` - Remove all zombies
- `/zombie reload` - Reload config and respawn the configured number

## Configuration
Edit `oxide/config/ClassicZombies.json` and use `/zombie reload` to apply.

Key settings include health, speed, ranges, intervals, AI options, radiation, and one-shot chance.
