# ClassicZombies

Oxide/uMod plugin for Rust that adds classic zombies using the **NpcSpawn** API.

## Features
- Roaming zombies evenly distributed across the map
- Monthly / end-of-month large horde (with difficulty scaling)
- Halloween special event (end of October) with multiple leaders and larger hordes
- Dynamic event triggers (player count or death count)
- Sound investigation (gunfire attracts zombies)
- Low-health retreat
- Tighter horde formations
- Radiation damage on hit
- Chance of one-shot from behind
- Per-player damage scaling
- Automatic respawn of dead roaming zombies
- Dynamic redistribution of spawn points
- **Live zombie count** (chat command + optional console reports)
- **On-screen CUI counter** (optional, optimized)
- Staggered spawning and performance checks
- Fully configurable via JSON
- Admin commands log to the server console

## Requirements
- [NpcSpawn](https://codefling.com/extensions/npc-spawn) (Codefling) — required
- Kits plugin — optional (for custom loadouts)

## Installation
1. Place `ClassicZombies.cs` in `oxide/plugins/`
2. Create a kit named `zombie` (and optionally `zombie_leader`)
3. Reload: `oxide.reload ClassicZombies`

## Commands
- `/zombie` - Show live count (roaming + horde)
- `/zombie spawn [count]` - Spawn extra roaming zombies
- `/zombie horde` - Force a horde (manual)
- `/zombie clear` - Remove all zombies
- `/zombie reload` - Reload config and fill up to the configured roaming count

All commands also write their result to the server console/logs.

## Live Count & On-Screen Display
- `/zombie` (no arguments) shows the current count in chat and the console.
- Optional console reports: set `Show live count in console every (seconds, 0 = disabled)`.
- Optional on-screen CUI panel (top-left): controlled by `Show on-screen zombie count (CUI)` and `On-screen count update interval (seconds)`. The UI only redraws when the count changes.

## Configuration Help

Edit `oxide/config/ClassicZombies.json` then use `/zombie reload` (or `oxide.reload ClassicZombies`).

### Core
| Option | Default | Description |
|--------|---------|-------------|
| Number of roaming zombies | 20 | How many normal zombies roam the map |
| Monthly horde size | 50 | Base size of the monthly/end-of-month horde |
| Zombie kit name | zombie | Kit applied to normal zombies |
| Leader kit name | zombie_leader | Kit applied to horde leaders (optional) |

### Timing & Performance
| Option | Default | Description |
|--------|---------|-------------|
| Roam interval (seconds) | 120 | Legacy interval (mostly unused now) |
| Horde check interval (seconds) | 3600 | How often the plugin checks for monthly/Halloween hordes |
| AI update interval (seconds) | 5 | How often horde formation and retreat logic runs |
| Redistribute roaming zombies every (seconds, 0 = disabled) | 600 | Moves living zombies to new even positions |
| Respawn dead roaming zombies every (seconds, 0 = disabled) | 300 | Replaces missing roaming zombies |
| Spawn delay between zombies (seconds) | 0.1 | Staggers spawns to reduce lag |
| Enable server performance check before large spawns | true | Skips spawn if frame time is high |
| Max frame time (ms) before skipping spawn | 50 | Frame time threshold |
| Show live count in console every (seconds, 0 = disabled) | 0 | Periodic console report |
| Show on-screen zombie count (CUI) | true | On-screen counter |
| On-screen count update interval (seconds) | 15 | How often the CUI is checked |

### Stats & AI
| Option | Default | Description |
|--------|---------|-------------|
| Zombie health | 100 | Base health |
| Leader health multiplier | 3 | Leader health = base × this |
| Zombie speed | 4.5 | Movement speed |
| Leader speed | 6 | Leader movement speed |
| Roam range | 40 | How far they wander from home |
| Chase range | 80 | Distance they start chasing |
| Sense range | 60 | Detection distance |
| Attack range multiplier | 1 | Scales attack distance |
| Damage scale | 1 | Base damage multiplier |
| Leader damage scale | 1.5 | Leader damage multiplier |
| Aim cone scale (higher = less accurate) | 1.5 | Accuracy |
| Memory duration (seconds) | 20 | How long they remember a target |
| Vision cone (degrees) | 180 | Field of view |
| Check vision cone | false | Restrict detection to vision cone |

### Behavior
| Option | Default | Description |
|--------|---------|-------------|
| Enable sound investigation | true | Gunfire attracts nearby zombies |
| Sound investigation range | 80 | How far sound attracts them |
| Enable low-health retreat | true | Zombies run away when low health |
| Retreat health threshold (0-1) | 0.3 | Health ratio that triggers retreat |
| Retreat duration (seconds) | 15 | How long they retreat |
| Horde formation tightness (meters) | 12 | How close followers stay to leader |
| Minimum distance before home position update (meters) | 15 | Reduces pathfinding updates |
| Apply radiation damage on zombie hit | true | Adds radiation on hit |
| Radiation amount per hit | 5 | Radiation added per hit |
| Chance of one-shot from behind (0-1) | 0.01 | 1% chance of instant kill from behind |

### Difficulty Scaling
| Option | Default | Description |
|--------|---------|-------------|
| Horde difficulty scale per online player | 0.15 | Increases horde size/health per online player |
| Horde difficulty scale per month (0 = disabled) | 0.05 | Increases difficulty by month of year |
| Maximum horde difficulty multiplier | 3 | Cap on horde scaling |
| Damage scale per online player | 0.1 | Increases damage per online player |
| Maximum damage scale | 2.5 | Cap on damage scaling |

### Dynamic Triggers
| Option | Default | Description |
|--------|---------|-------------|
| Enable dynamic event triggers | true | Master switch for dynamic hordes |
| Trigger horde when online players reach | 8 | Starts horde at this player count |
| Trigger horde after this many player deaths (0 = disabled) | 5 | Starts horde after deaths (10 min window) |
| Night-only dynamic triggers | false | Restrict dynamic triggers to night |

### Halloween (Oct 28–31)
| Option | Default | Description |
|--------|---------|-------------|
| Enable Halloween event (end of October) | true | Master switch |
| Halloween horde size multiplier | 2 | Multiplies horde size |
| Halloween extra leaders | 2 | Extra leaders spawned |
| Halloween radiation multiplier | 2 | Multiplies radiation |
| Halloween speed multiplier | 1.3 | Multiplies speed |
| Halloween one-shot chance bonus | 0.02 | Added to one-shot chance |

## Notes
- Monthly horde prefers the last day of the month (or 25th+ if none has run).
- Halloween overrides size, leaders, radiation, speed, and one-shot chance.
- Respawn and redistribute only affect roaming zombies, not the horde.
- On-screen CUI only redraws when the count changes (low performance impact).
- Staggered spawning and the frame-time check help with large zombie counts.
