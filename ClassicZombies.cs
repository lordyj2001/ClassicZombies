// Reference: Newtonsoft.Json
// Requires: NpcSpawn
// Optional: Kits (for custom loadouts)
//
// MIT License
//
// Copyright (c) 2026 thelordjeff
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;
using UnityEngine.AI;

namespace Oxide.Plugins
{
    [Info("ClassicZombies", "thelordjeff", "2.0.0")]
    [Description("Spawns classic zombies that roam the map and form a monthly horde. Supports kits, AI behaviors, and live counts. Requires NpcSpawn.")]
    class ClassicZombies : RustPlugin
    {
        // Injected by Oxide. NpcSpawn is required; Kits is optional.
        [PluginReference]
        private Plugin NpcSpawn;

        [PluginReference]
        private Plugin Kits;

        // --- Data & tracking ---
        private const string DataFileName = "ClassicZombies";
        private const int ZombieNavMeshAreaMask = 1;

        private StoredData storedData;
        private HashSet<ulong> roamingZombieIds = new HashSet<ulong>();   // Living roaming zombies
        private readonly HashSet<ulong> hordeZombieIds = new HashSet<ulong>();     // Living horde followers
        private readonly Dictionary<ulong, Vector3> roamingAnchors = new Dictionary<ulong, Vector3>();
        private readonly Dictionary<ulong, float> nextRoamTime = new Dictionary<ulong, float>();
        private int pendingRoamingSpawns;
        private ulong hordeLeaderId;                                // Current horde leader userID
        private bool hordeActive;                                   // True while monthly horde is running
        private Timer hordeUpdateTimer;
        private Timer roamingAITimer;
        // Reusable lists to reduce GC pressure in hot paths
        private readonly List<ulong> tempIdList = new List<ulong>(64);
        private readonly List<BasePlayer> tempPlayerList = new List<BasePlayer>(32);
        private readonly Dictionary<ulong, float> lastHealth = new Dictionary<ulong, float>();
        private readonly Dictionary<ulong, float> retreatUntil = new Dictionary<ulong, float>();
        private int recentPlayerDeaths;
        private float lastDeathReset;

        // Cached NpcSpawn configs (built once on load)
        private JObject normalNpcConfig;
        private JObject leaderNpcConfig;

        private class StoredData
        {
            public DateTime LastHordeDate = DateTime.MinValue;
            public List<ulong> ActiveZombieIds = new List<ulong>();
        }

        private Configuration config;

        private class Configuration
        {
            [JsonProperty("Number of roaming zombies")]
            public int RoamingCount = 20;

            [JsonProperty("Monthly horde size")]
            public int HordeSize = 50;

            [JsonProperty("Zombie kit name (create with Kits plugin)")]
            public string KitName = "zombie";

            [JsonProperty("Zombie kits (randomly chosen, leave empty to use single KitName)")]
            public List<string> ZombieKits = new List<string>();

            [JsonProperty("Leader kit name (optional)")]
            public string LeaderKitName = "zombie_leader";

            [JsonProperty("Leader kits (randomly chosen, leave empty to use single LeaderKitName)")]
            public List<string> LeaderKits = new List<string>();

            [JsonProperty("Enable call for help when attacked")]
            public bool EnableCallForHelp = true;

            [JsonProperty("Call for help range")]
            public float CallForHelpRange = 40f;

            [JsonProperty("Call for help sound (effect prefab)")]
            public string CallForHelpSound = "assets/bundled/prefabs/fx/player/howl.prefab";

            [JsonProperty("Enable kit personalities (runner/tank)")]
            public bool EnableKitPersonalities = true;

            [JsonProperty("Runner kit names (faster, weaker)")]
            public List<string> RunnerKits = new List<string> { "zombie_runner" };

            [JsonProperty("Tank kit names (slower, tougher)")]
            public List<string> TankKits = new List<string> { "zombie_tank" };

            [JsonProperty("Enable night aggression boost")]
            public bool EnableNightAggression = true;

            [JsonProperty("Night speed multiplier")]
            public float NightSpeedMultiplier = 1.25f;

            [JsonProperty("Night damage multiplier")]
            public float NightDamageMultiplier = 1.3f;

            [JsonProperty("Enable daylight hiding")]
            public bool EnableDaylightHiding = false;

            [JsonProperty("Enable pack hunting")]
            public bool EnablePackHunting = true;

            [JsonProperty("Pack hunting range")]
            public float PackHuntRange = 50f;

            [JsonProperty("Enable random ability modifiers")]
            public bool EnableAbilityModifiers = false;

            [JsonProperty("Speed modifier range (min, max)")]
            public float SpeedModMin = 0.8f;

            [JsonProperty("Speed modifier range max")]
            public float SpeedModMax = 1.3f;

            [JsonProperty("Health modifier range min")]
            public float HealthModMin = 0.7f;

            [JsonProperty("Health modifier range max")]
            public float HealthModMax = 1.5f;

            [JsonProperty("Damage modifier range min")]
            public float DamageModMin = 0.8f;

            [JsonProperty("Damage modifier range max")]
            public float DamageModMax = 1.4f;

            [JsonProperty("Roam interval (seconds)")]
            public float RoamInterval = 120f;

            [JsonProperty("Horde check interval (seconds)")]
            public float HordeCheckInterval = 3600f;

            [JsonProperty("Zombie health")]
            public float ZombieHealth = 100f;

            [JsonProperty("Leader health multiplier")]
            public float LeaderHealthMultiplier = 3f;

            [JsonProperty("Zombie speed")]
            public float ZombieSpeed = 4.5f;

            [JsonProperty("Leader speed")]
            public float LeaderSpeed = 6f;

            [JsonProperty("Roam range")]
            public float RoamRange = 40f;

            [JsonProperty("Chase range")]
            public float ChaseRange = 80f;

            [JsonProperty("Sense range")]
            public float SenseRange = 60f;

            [JsonProperty("Attack range multiplier")]
            public float AttackRangeMultiplier = 1f;

            [JsonProperty("Damage scale")]
            public float DamageScale = 1f;

            [JsonProperty("Leader damage scale")]
            public float LeaderDamageScale = 1.5f;

            [JsonProperty("Aim cone scale (higher = less accurate)")]
            public float AimConeScale = 1.5f;

            [JsonProperty("Memory duration (seconds)")]
            public float MemoryDuration = 20f;

            [JsonProperty("Vision cone (degrees)")]
            public float VisionCone = 180f;

            [JsonProperty("Check vision cone")]
            public bool CheckVisionCone = false;

            [JsonProperty("AI update interval (seconds)")]
            public float AIUpdateInterval = 5f;

            [JsonProperty("Redistribute roaming zombies every (seconds, 0 = disabled)")]
            public float RedistributeInterval = 0f;

            [JsonProperty("Respawn dead roaming zombies every (seconds, 0 = disabled)")]
            public float RespawnInterval = 300f;

            [JsonProperty("Spawn delay between zombies (seconds)")]
            public float SpawnDelay = 0.1f;

            [JsonProperty("Enable server performance check before large spawns")]
            public bool EnablePerformanceCheck = true;

            [JsonProperty("Max frame time (ms) before skipping spawn")]
            public float MaxFrameTimeMs = 50f;

            [JsonProperty("Show live count in console every (seconds, 0 = disabled)")]
            public float LiveCountInterval = 0f;

            [JsonProperty("Show on-screen zombie count (CUI)")]
            public bool ShowOnScreenCount = true;

            [JsonProperty("On-screen count update interval (seconds)")]
            public float OnScreenCountInterval = 15f;

            [JsonProperty("UI position (AnchorMin)")]
            public string UiAnchorMin = "0.01 0.95";

            [JsonProperty("UI position (AnchorMax)")]
            public string UiAnchorMax = "0.18 0.99";

            [JsonProperty("Offset UI if common UI plugins are loaded")]
            public bool OffsetIfInfoPanelLoaded = true;

            [JsonProperty("UI background color")]
            public string UiBackgroundColor = "0.1 0.1 0.1 0.7";

            [JsonProperty("UI text color")]
            public string UiTextColor = "1 1 1 1";

            [JsonProperty("UI text color when horde active")]
            public string UiHordeTextColor = "1 0.4 0.4 1";

            [JsonProperty("UI fade duration (seconds, 0 = disabled)")]
            public float UiFadeDuration = 0.2f;

            [JsonProperty("Horde announcement duration (seconds, 0 = disabled)")]
            public float HordeAnnouncementDuration = 8f;

            [JsonProperty("Horde announcement fade duration (seconds)")]
            public float HordeAnnouncementFadeDuration = 0.6f;

            [JsonProperty("Enable sound investigation")]
            public bool EnableSoundInvestigation = true;

            [JsonProperty("Sound investigation range")]
            public float SoundInvestigateRange = 80f;

            [JsonProperty("Enable low-health retreat")]
            public bool EnableRetreat = true;

            [JsonProperty("Retreat health threshold (0-1)")]
            public float RetreatHealthThreshold = 0.3f;

            [JsonProperty("Retreat duration (seconds)")]
            public float RetreatDuration = 15f;

            [JsonProperty("Horde formation tightness (meters)")]
            public float HordeFormationDistance = 12f;

            [JsonProperty("Minimum distance before home position update (meters)")]
            public float MinHomeUpdateDistance = 15f;

            [JsonProperty("Apply radiation damage on zombie hit")]
            public bool ApplyRadiationOnHit = true;

            [JsonProperty("Radiation amount per hit")]
            public float RadiationPerHit = 5f;

            [JsonProperty("Horde difficulty scale per online player")]
            public float HordeScalePerPlayer = 0.15f;

            [JsonProperty("Horde difficulty scale per month (0 = disabled)")]
            public float HordeScalePerMonth = 0.05f;

            [JsonProperty("Maximum horde difficulty multiplier")]
            public float MaxHordeDifficulty = 3f;

            [JsonProperty("Damage scale per online player")]
            public float DamageScalePerPlayer = 0.1f;

            [JsonProperty("Maximum damage scale")]
            public float MaxDamageScale = 2.5f;

            [JsonProperty("Chance of one-shot from behind (0-1)")]
            public float OneShotFromBehindChance = 0.01f;

            [JsonProperty("Enable dynamic event triggers")]
            public bool EnableDynamicTriggers = true;

            [JsonProperty("Trigger horde when online players reach")]
            public int TriggerHordeAtPlayers = 8;

            [JsonProperty("Trigger horde after this many player deaths (0 = disabled)")]
            public int TriggerHordeAfterDeaths = 5;

            [JsonProperty("Night-only dynamic triggers")]
            public bool NightOnlyTriggers = false;

            [JsonProperty("Enable Halloween event (end of October)")]
            public bool EnableHalloweenEvent = true;

            [JsonProperty("Halloween horde size multiplier")]
            public float HalloweenHordeMultiplier = 2f;

            [JsonProperty("Halloween extra leaders")]
            public int HalloweenExtraLeaders = 2;

            [JsonProperty("Halloween radiation multiplier")]
            public float HalloweenRadiationMultiplier = 2f;

            [JsonProperty("Halloween speed multiplier")]
            public float HalloweenSpeedMultiplier = 1.3f;

            [JsonProperty("Halloween one-shot chance bonus")]
            public float HalloweenOneShotBonus = 0.02f;
        }

        protected override void LoadDefaultConfig() => config = new Configuration();

        protected override void LoadConfig()
        {
            base.LoadConfig();
            try
            {
                config = Config.ReadObject<Configuration>() ?? throw new Exception();
            }
            catch
            {
                LoadDefaultConfig();
            }
            SaveConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(config);

        private const string PermAdmin = "classiczombies.admin";

        private void Init()
        {
            permission.RegisterPermission(PermAdmin, this);
            LoadData();
        }

        protected override void LoadDefaultMessages()
        {
            lang.RegisterMessages(new Dictionary<string, string>
            {
                ["NoPermission"] = "You do not have permission to use this command.",
                ["Usage"] = "Usage: /zombie | /zombie spawn [count] | /zombie horde | /zombie clear | /zombie reload",
                ["Status"] = "Zombies: {0}/{1} | Horde: {2}",
                ["Spawned"] = "Spawned {0} roaming zombies.",
                ["HordeForced"] = "Forced monthly horde.",
                ["HordeAnnouncement"] = "The zombie horde has spawned!",
                ["Cleared"] = "All zombies cleared.",
                ["Reloaded"] = "Config reloaded. Spawned {0} roaming zombies. Alive: {1}/{2}"
            }, this);
        }

        private string Lang(string key, string userId = null, params object[] args)
        {
            string msg = lang.GetMessage(key, this, userId);
            return args.Length > 0 ? string.Format(msg, args) : msg;
        }

        private void OnServerInitialized()
        {
            // Dependency injection check
            if (NpcSpawn == null)
            {
                PrintError("NpcSpawn plugin is required! Download it from Codefling (NpcSpawn) and load it first.");
                return;
            }

            if (Kits == null)
                PrintWarning("Kits plugin not found. Zombies will use NpcSpawn default loadouts (no custom kit).");
            else
                Puts("Kits plugin found – custom kits will be applied.");

            CacheNpcConfigs();

            timer.Every(config.HordeCheckInterval, CheckMonthlyHorde);
            roamingAITimer = timer.Every(config.AIUpdateInterval, UpdateSimpleAI);

            if (config.RedistributeInterval > 0)
                PrintWarning("Periodic grid redistribution is disabled. Roaming zombies now choose independent local waypoints; set 'Redistribute roaming zombies every (seconds, 0 = disabled)' to 0 to remove this warning.");

            if (config.RespawnInterval > 0)
                timer.Every(config.RespawnInterval, RespawnDeadZombies);

            if (config.LiveCountInterval > 0)
                timer.Every(config.LiveCountInterval, ReportLiveCount);

            if (config.ShowOnScreenCount)
                timer.Every(config.OnScreenCountInterval, UpdateOnScreenCount);

            // Only fill up to the configured count; do not wipe living zombies on every load
            int alive = GetAliveRoamingCount();
            int needed = config.RoamingCount - alive;
            if (needed > 0)
            {
                Puts($"Spawning {needed} roaming zombies (staggered)...");
                SpawnRoamingZombies(needed);
            }

            // Longer delay so staggered spawns finish and NpcSpawn fully registers them
            float wait = Mathf.Max(10f, needed * config.SpawnDelay + 5f);
            timer.Once(wait, () =>
            {
                int tracked = roamingZombieIds.Count;
                int alive = GetAliveRoamingCount();
                Puts($"ClassicZombies ready. Tracked: {tracked} | Alive: {alive}/{config.RoamingCount}");
                if (alive == 0 && tracked > 0)
                    PrintWarning("Zombies were spawned but none are currently alive/findable. Check NpcSpawn logs or kit configuration.");
            });
        }

        private void Unload()
        {
            foreach (var player in BasePlayer.activePlayerList)
            {
                CuiHelper.DestroyUi(player, UiPanelName);
                CuiHelper.DestroyUi(player, HordeAnnouncementPanelName);
            }

            SaveData();

            // Avoid Concat().ToList() allocation
            tempIdList.Clear();
            tempIdList.AddRange(roamingZombieIds);
            tempIdList.AddRange(hordeZombieIds);
            foreach (var id in tempIdList)
                RemoveZombie(id);

            lastHealth.Clear();
            retreatUntil.Clear();
            uiCreated = false;
            lastUiText = "";

            hordeUpdateTimer?.Destroy();
            roamingAITimer?.Destroy();
            hordeAnnouncementTimer?.Destroy();
            hordeAnnouncementTimer = null;
        }

        private void LoadData()
        {
            storedData = Interface.Oxide.DataFileSystem.ReadObject<StoredData>(DataFileName) ?? new StoredData();
            roamingZombieIds = storedData.ActiveZombieIds != null
                ? new HashSet<ulong>(storedData.ActiveZombieIds)
                : new HashSet<ulong>();
        }

        private void SaveData()
        {
            tempIdList.Clear();
            tempIdList.AddRange(roamingZombieIds);
            tempIdList.AddRange(hordeZombieIds);
            storedData.ActiveZombieIds = new List<ulong>(tempIdList);
            Interface.Oxide.DataFileSystem.WriteObject(DataFileName, storedData);
        }

        private Vector3 GetRandomPosition()
        {
            float mapSize = TerrainMeta.Size.x;
            float x = UnityEngine.Random.Range(-mapSize / 2f, mapSize / 2f);
            float z = UnityEngine.Random.Range(-mapSize / 2f, mapSize / 2f);
            float y = TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0, z));
            return new Vector3(x, y + 1f, z);
        }

        // Generates randomly scattered, walkable positions with relaxed minimum spacing.
        private List<Vector3> GetEvenlyDistributedPositions(int count)
        {
            var positions = new List<Vector3>(count);
            if (count <= 0) return positions;

            float mapSize = TerrainMeta.Size.x;
            float half = mapSize / 2f;
            float minSpacing = Mathf.Clamp(mapSize / Mathf.Sqrt(count) * 0.2f, 15f, 70f);
            int attemptsPerPass = Math.Max(100, count * 25);

            for (int pass = 0; pass < 5 && positions.Count < count; pass++)
            {
                float spacing = pass == 4 ? 0f : minSpacing * Mathf.Pow(0.5f, pass);
                float spacingSquared = spacing * spacing;

                for (int attempt = 0; attempt < attemptsPerPass && positions.Count < count; attempt++)
                {
                    float x = UnityEngine.Random.Range(-half + 15f, half - 15f);
                    float z = UnityEngine.Random.Range(-half + 15f, half - 15f);
                    Vector3 candidate;
                    if (!TryGetWalkablePosition(x, z, out candidate))
                        continue;

                    bool spaced = true;
                    for (int i = 0; i < positions.Count; i++)
                    {
                        float dx = positions[i].x - candidate.x;
                        float dz = positions[i].z - candidate.z;
                        if (dx * dx + dz * dz < spacingSquared)
                        {
                            spaced = false;
                            break;
                        }
                    }

                    if (spaced)
                        positions.Add(candidate);
                }
            }

            if (positions.Count < count)
                PrintWarning($"Found only {positions.Count} of {count} walkable roaming positions.");

            return positions;
        }

        private bool TryGetWalkablePosition(float x, float z, out Vector3 position)
        {
            position = Vector3.zero;
            float half = TerrainMeta.Size.x / 2f;
            x = Mathf.Clamp(x, -half + 15f, half - 15f);
            z = Mathf.Clamp(z, -half + 15f, half - 15f);

            float groundHeight = TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0f, z));
            if (groundHeight < 0.5f)
                return false;

            NavMeshHit hit;
            var sample = new Vector3(x, groundHeight + 1f, z);
            if (!NavMesh.SamplePosition(sample, out hit, 8f, ZombieNavMeshAreaMask))
                return false;

            position = hit.position;
            return true;
        }

        private void CacheNpcConfigs()
        {
            normalNpcConfig = BuildNpcConfig(false);
            leaderNpcConfig = BuildNpcConfig(true);
        }

        private string GetRandomKit(bool isLeader)
        {
            var list = isLeader ? config.LeaderKits : config.ZombieKits;
            if (list != null && list.Count > 0)
            {
                var valid = new List<string>();
                foreach (var k in list)
                    if (!string.IsNullOrEmpty(k))
                        valid.Add(k);
                if (valid.Count > 0)
                    return valid[UnityEngine.Random.Range(0, valid.Count)];
            }
            return isLeader && !string.IsNullOrEmpty(config.LeaderKitName) ? config.LeaderKitName : config.KitName;
        }

        private JObject BuildNpcConfig(bool isLeader)
        {
            string name = isLeader ? "Zombie Leader" : "Zombie";
            float health = isLeader ? config.ZombieHealth * config.LeaderHealthMultiplier : config.ZombieHealth;
            float speed = isLeader ? config.LeaderSpeed : config.ZombieSpeed;
            float damage = isLeader ? config.LeaderDamageScale : config.DamageScale;
            string kit = GetRandomKit(isLeader);

            // Kit personalities
            if (config.EnableKitPersonalities && !isLeader)
            {
                if (config.RunnerKits != null && config.RunnerKits.Contains(kit))
                {
                    speed *= 1.4f;
                    health *= 0.6f;
                    damage *= 0.7f;
                }
                else if (config.TankKits != null && config.TankKits.Contains(kit))
                {
                    speed *= 0.7f;
                    health *= 1.8f;
                    damage *= 1.2f;
                }
            }

            // Night aggression
            if (config.EnableNightAggression && IsNight())
            {
                speed *= config.NightSpeedMultiplier;
                damage *= config.NightDamageMultiplier;
            }

            // Optional random ability modifiers
            if (config.EnableAbilityModifiers && !isLeader)
            {
                speed *= UnityEngine.Random.Range(config.SpeedModMin, config.SpeedModMax);
                health *= UnityEngine.Random.Range(config.HealthModMin, config.HealthModMax);
                damage *= UnityEngine.Random.Range(config.DamageModMin, config.DamageModMax);
            }

            return new JObject
            {
                ["Name"] = name,
                ["Health"] = health,
                ["RoamRange"] = config.RoamRange,
                ["ChaseRange"] = config.ChaseRange,
                ["Speed"] = speed,
                ["DamageScale"] = damage,
                ["AimConeScale"] = config.AimConeScale,
                ["DisableRadio"] = true,
                ["Stationary"] = false,
                ["CanUseWeaponMounted"] = true,
                ["CanRunAwayWater"] = true,
                ["AreaMask"] = 1,
                ["AgentTypeID"] = -1372625422,
                ["HomePosition"] = "",
                ["Sensory"] = new JObject
                {
                    ["AttackRangeMultiplier"] = config.AttackRangeMultiplier,
                    ["SenseRange"] = config.SenseRange,
                    ["MemoryDuration"] = config.MemoryDuration,
                    ["CheckVisionCone"] = config.CheckVisionCone,
                    ["VisionCone"] = config.VisionCone
                },
                ["States"] = new JArray { "RoamState", "ChaseState", "CombatState" },
                ["WearItems"] = new JArray(),
                ["BeltItems"] = new JArray(),
                ["Kit"] = kit
            };
        }

        /// <summary>
        /// Spawns a single zombie via NpcSpawn at the specified position.
        /// </summary>
        /// <param name="position">The world position to spawn the zombie.</param>
        /// <param name="isHorde">If true, the zombie is part of the horde.</param>
        /// <param name="isLeader">If true, the zombie is a horde leader.</param>
        /// <returns>The userID of the spawned zombie, or 0 on failure.</returns>
        private ulong SpawnZombie(Vector3 position, bool isHorde = false, bool isLeader = false)
        {
            if (NpcSpawn == null) return 0;
            if (position.y < 1f) return 0; // reject bad positions early

            // Build a fresh config so the kit can be randomized per zombie
            var configJson = BuildNpcConfig(isLeader);

            object result = NpcSpawn.Call("SpawnNpc", position, configJson);
            if (result == null) return 0;

            var npc = result as BasePlayer;
            if (npc == null || npc.IsDestroyed || !npc.IsAlive()) return 0;

            ulong npcId = npc.userID;
            if (isHorde)
            {
                if (isLeader)
                    hordeLeaderId = npcId;
                else
                    hordeZombieIds.Add(npcId);
            }
            else
            {
                roamingZombieIds.Add(npcId);
                roamingAnchors[npcId] = npc.transform.position;
                ScheduleNextRoam(npcId);
            }

            // Immediately update storedData.ActiveZombieIds for consistency
            if (storedData != null)
            {
                tempIdList.Clear();
                tempIdList.AddRange(roamingZombieIds);
                tempIdList.AddRange(hordeZombieIds);
                storedData.ActiveZombieIds = new List<ulong>(tempIdList);
            }

            return npcId;
        }

        private bool IsServerPerformanceOk()
        {
            if (!config.EnablePerformanceCheck) return true;
            // Unity frame time in ms
            float frameMs = Time.deltaTime * 1000f;
            return frameMs < config.MaxFrameTimeMs;
        }

        private void SpawnRoamingZombies(int count)
        {
            if (count <= 0) return;
            if (!IsServerPerformanceOk())
            {
                PrintWarning($"Skipping spawn of {count} zombies – server frame time too high.");
                return;
            }

            var positions = GetEvenlyDistributedPositions(count);
            int spawned = 0;
            float delay = 0f;
            pendingRoamingSpawns += positions.Count;

            foreach (var pos in positions)
            {
                var p = pos;
                timer.Once(delay, () =>
                {
                    try
                    {
                        if (SpawnZombie(p) != 0)
                            spawned++;
                    }
                    finally
                    {
                        pendingRoamingSpawns--;
                    }
                });
                delay += config.SpawnDelay;
            }

            timer.Once(delay + 0.5f, () =>
            {
                if (spawned > 0)
                    SaveData();
                Puts($"Spawned {spawned}/{count} roaming zombies (staggered).");
            });
        }

        private void ScheduleNextRoam(ulong npcId)
        {
            if (config.RoamInterval <= 0f)
            {
                nextRoamTime.Remove(npcId);
                return;
            }

            float interval = Mathf.Max(5f, config.RoamInterval);
            nextRoamTime[npcId] = Time.realtimeSinceStartup + interval * UnityEngine.Random.Range(0.65f, 1.35f);
        }

        private void UpdateRoamingWaypoints()
        {
            if (config.RoamInterval <= 0f) return;

            float now = Time.realtimeSinceStartup;
            foreach (var id in roamingZombieIds)
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed || !npc.IsAlive())
                    continue;

                if (!roamingAnchors.ContainsKey(id))
                    roamingAnchors[id] = npc.transform.position;

                float nextTime;
                if (!nextRoamTime.TryGetValue(id, out nextTime))
                {
                    ScheduleNextRoam(id);
                    continue;
                }

                if (now < nextTime)
                    continue;

                if (!HasPlayerInSenseRange(npc.transform.position))
                {
                    Vector3 destination;
                    float radius = Mathf.Max(config.RoamRange, config.MinHomeUpdateDistance * 2f);
                    if (TryGetRandomRoamingWaypoint(id, npc, radius, out destination) && ShouldUpdateHome(npc, destination))
                        NpcSpawn?.Call("ChangeHomePosition", npc, destination);
                }

                ScheduleNextRoam(id);
            }
        }

        private bool HasPlayerInSenseRange(Vector3 position)
        {
            float rangeSquared = config.SenseRange * config.SenseRange;
            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player == null || !player.IsConnected || player.IsSleeping())
                    continue;

                if ((player.transform.position - position).sqrMagnitude <= rangeSquared)
                    return true;
            }

            return false;
        }

        private bool TryGetRandomRoamingWaypoint(ulong npcId, BasePlayer npc, float radius, out Vector3 destination)
        {
            destination = Vector3.zero;
            Vector3 anchor;
            if (!roamingAnchors.TryGetValue(npcId, out anchor))
            {
                anchor = npc.transform.position;
                roamingAnchors[npcId] = anchor;
            }

            float minDistance = Mathf.Max(1f, config.MinHomeUpdateDistance);
            float minDistanceSquared = minDistance * minDistance;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                Vector2 offset = UnityEngine.Random.insideUnitCircle * radius;
                Vector3 candidate;
                if (!TryGetWalkablePosition(anchor.x + offset.x, anchor.z + offset.y, out candidate))
                    continue;

                Vector3 delta = candidate - npc.transform.position;
                delta.y = 0f;
                if (delta.sqrMagnitude < minDistanceSquared)
                    continue;

                var path = new NavMeshPath();
                if (!NavMesh.CalculatePath(npc.transform.position, candidate, ZombieNavMeshAreaMask, path) ||
                    path.status != NavMeshPathStatus.PathComplete)
                    continue;

                destination = candidate;
                return true;
            }

            return false;
        }

        // Unresolved IDs are retained because NpcSpawn may not have registered them yet.
        private int GetAliveRoamingCount()
        {
            int alive = 0;
            var toRemove = new List<ulong>();
            foreach (var id in roamingZombieIds)
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || (!npc.IsDestroyed && npc.IsAlive()))
                    alive++;
                else
                    toRemove.Add(id);
            }
            foreach (var id in toRemove)
            {
                roamingZombieIds.Remove(id);
                roamingAnchors.Remove(id);
                nextRoamTime.Remove(id);
            }

            return alive;
        }

        // Called periodically to replace any missing roaming zombies
        private void RespawnDeadZombies()
        {
            int aliveOrPending = GetAliveRoamingCount() + pendingRoamingSpawns;
            int needed = config.RoamingCount - aliveOrPending;
            if (needed <= 0) return;

            var positions = GetEvenlyDistributedPositions(needed);
            int spawned = 0;
            for (int i = 0; i < needed && i < positions.Count; i++)
            {
                if (SpawnZombie(positions[i]) != 0)
                    spawned++;
            }

            if (spawned > 0)
            {
                Puts($"Filled {spawned} missing roaming zombies. Alive now: {GetAliveRoamingCount()}/{config.RoamingCount}");
                SaveData();
            }
        }

        private void ReportLiveCount()
        {
            int alive = GetAliveRoamingCount();
            int horde = hordeZombieIds.Count + (hordeLeaderId != 0 ? 1 : 0);
            Puts($"Live count — Roaming: {alive}/{config.RoamingCount} | Horde: {horde}");
        }

        private const string UiPanelName = "ClassicZombiesCountUI";
        private const string UiLabelName = "ClassicZombiesCountLabel";
        private const string HordeAnnouncementPanelName = "ClassicZombiesHordeAnnouncement";
        private const string HordeAnnouncementLabelName = "ClassicZombiesHordeAnnouncementLabel";
        private string lastUiText = "";
        private bool uiCreated;
        private Timer hordeAnnouncementTimer;

        private void ShowHordeAnnouncement()
        {
            float duration = config.HordeAnnouncementDuration;
            if (duration <= 0f) return;

            float fadeDuration = Mathf.Max(0f, config.HordeAnnouncementFadeDuration);
            hordeAnnouncementTimer?.Destroy();

            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player == null || !player.IsConnected) continue;

                CuiHelper.DestroyUi(player, HordeAnnouncementPanelName);

                var container = new CuiElementContainer();
                container.Add(new CuiPanel
                {
                    Image = { Color = config.UiBackgroundColor, FadeIn = fadeDuration },
                    RectTransform = { AnchorMin = "0.2 0.42", AnchorMax = "0.8 0.58" },
                    FadeOut = fadeDuration
                }, "Overlay", HordeAnnouncementPanelName);

                container.Add(new CuiLabel
                {
                    Text =
                    {
                        Text = Lang("HordeAnnouncement", player.UserIDString),
                        FontSize = 26,
                        Align = TextAnchor.MiddleCenter,
                        Color = config.UiHordeTextColor,
                        FadeIn = fadeDuration
                    },
                    RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" },
                    FadeOut = fadeDuration
                }, HordeAnnouncementPanelName, HordeAnnouncementLabelName);

                CuiHelper.AddUi(player, container);
            }

            hordeAnnouncementTimer = timer.Once(duration, () =>
            {
                foreach (var player in BasePlayer.activePlayerList)
                    CuiHelper.DestroyUi(player, HordeAnnouncementPanelName);
                hordeAnnouncementTimer = null;
            });
        }

        private string GetUiAnchorMin()
        {
            if (!config.OffsetIfInfoPanelLoaded) return config.UiAnchorMin;

            // Common UI plugins that often use the top or bottom edges
            if (plugins.Exists("InfoPanel") || plugins.Exists("GUIAnnouncements") || plugins.Exists("Notify") || plugins.Exists("ToastNotifications"))
                return "0.01 0.90";
            return config.UiAnchorMin;
        }

        private string GetUiAnchorMax()
        {
            if (!config.OffsetIfInfoPanelLoaded) return config.UiAnchorMax;

            if (plugins.Exists("InfoPanel") || plugins.Exists("GUIAnnouncements") || plugins.Exists("Notify") || plugins.Exists("ToastNotifications"))
                return "0.18 0.94";
            return config.UiAnchorMax;
        }

        private void UpdateOnScreenCount()
        {
            if (!config.ShowOnScreenCount) return;

            int alive = GetAliveRoamingCount();
            int horde = hordeZombieIds.Count + (hordeLeaderId != 0 ? 1 : 0);
            string text = $"Zombies: {alive}/{config.RoamingCount}";
            if (horde > 0)
                text += $" | Horde: {horde}";

            string color = horde > 0 ? config.UiHordeTextColor : config.UiTextColor;

            if (text == lastUiText && uiCreated) return;
            lastUiText = text;

            foreach (var player in BasePlayer.activePlayerList)
            {
                if (player == null || !player.IsConnected) continue;
                if (!uiCreated)
                    CreateCountUI(player);
                UpdateCountLabel(player, text, color);
            }
            uiCreated = true;
        }

        private void CreateCountUI(BasePlayer player)
        {
            CuiHelper.DestroyUi(player, UiPanelName);

            var container = new CuiElementContainer();
            container.Add(new CuiPanel
            {
                Image = { Color = config.UiBackgroundColor, FadeIn = config.UiFadeDuration },
                RectTransform = { AnchorMin = GetUiAnchorMin(), AnchorMax = GetUiAnchorMax() },
                FadeOut = config.UiFadeDuration
            }, "Overlay", UiPanelName);

            container.Add(new CuiLabel
            {
                Text = { Text = "Zombies: ...", FontSize = 12, Align = TextAnchor.MiddleCenter, Color = config.UiTextColor, FadeIn = config.UiFadeDuration },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, UiPanelName, UiLabelName);

            CuiHelper.AddUi(player, container);
        }

        private void UpdateCountLabel(BasePlayer player, string text, string color)
        {
            // No fade on updates — only the text/color changes
            CuiHelper.DestroyUi(player, UiLabelName);

            var container = new CuiElementContainer();
            container.Add(new CuiLabel
            {
                Text = { Text = text, FontSize = 12, Align = TextAnchor.MiddleCenter, Color = color },
                RectTransform = { AnchorMin = "0 0", AnchorMax = "1 1" }
            }, UiPanelName, UiLabelName);

            CuiHelper.AddUi(player, container);
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            if (config.ShowOnScreenCount)
                timer.Once(2f, () => UpdateOnScreenCount());
        }

        private void OnPlayerDisconnected(BasePlayer player)
        {
            CuiHelper.DestroyUi(player, UiPanelName);
            CuiHelper.DestroyUi(player, HordeAnnouncementPanelName);
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            var npc = entity as BasePlayer;
            if (npc == null || !npc.IsNpc) return;

            ulong id = npc.userID;
            if (roamingZombieIds.Contains(id))
            {
                roamingZombieIds.Remove(id);
            }
            else if (hordeZombieIds.Contains(id))
            {
                hordeZombieIds.Remove(id);
            }
            else if (id == hordeLeaderId)
            {
                hordeLeaderId = 0;
            }

            roamingAnchors.Remove(id);
            nextRoamTime.Remove(id);

            // Clean tracking dictionaries to prevent growth
            lastHealth.Remove(id);
            retreatUntil.Remove(id);
        }

        private void OnPlayerDeath(BasePlayer player, HitInfo info)
        {
            if (!config.EnableDynamicTriggers || player == null || player.IsNpc) return;

            recentPlayerDeaths++;
            if (Time.realtimeSinceStartup - lastDeathReset > 600f)
            {
                recentPlayerDeaths = 1;
                lastDeathReset = Time.realtimeSinceStartup;
            }

            CheckDynamicTriggers();
        }

        private void CheckDynamicTriggers()
        {
            if (!config.EnableDynamicTriggers || hordeActive) return;

            if (config.NightOnlyTriggers && !IsNight()) return;

            int online = 0;
            foreach (var p in BasePlayer.activePlayerList)
                if (p.IsConnected && !p.IsSleeping()) online++;

            bool playerCountTrigger = config.TriggerHordeAtPlayers > 0 && online >= config.TriggerHordeAtPlayers;
            bool deathTrigger = config.TriggerHordeAfterDeaths > 0 && recentPlayerDeaths >= config.TriggerHordeAfterDeaths;

            if (playerCountTrigger || deathTrigger)
            {
                recentPlayerDeaths = 0;
                PrintToChat("<color=#ff8800>Dynamic event: A zombie horde is forming!</color>");
                StartMonthlyHorde(false);
            }
        }

        private bool IsNight()
        {
            float hour = TOD_Sky.Instance.Cycle.Hour;
            return hour < 6f || hour > 20f;
        }

        // Only updates home position if the zombie is far enough away (reduces pathfinding cost)
        private bool ShouldUpdateHome(BasePlayer npc, Vector3 newHome)
        {
            if (npc == null || npc.IsDestroyed) return false;
            return Vector3.Distance(npc.transform.position, newHome) >= config.MinHomeUpdateDistance;
        }

        private void CallNearbyZombies(BasePlayer hurtZombie, Vector3 threatPos)
        {
            if (hurtZombie == null) return;

            // Play call sound
            if (!string.IsNullOrEmpty(config.CallForHelpSound))
                Effect.server.Run(config.CallForHelpSound, hurtZombie.transform.position);

            foreach (var id in roamingZombieIds)
            {
                if (id == hurtZombie.userID) continue;
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed) continue;

                if (Vector3.Distance(npc.transform.position, hurtZombie.transform.position) <= config.CallForHelpRange)
                {
                    if (ShouldUpdateHome(npc, threatPos))
                        NpcSpawn?.Call("ChangeHomePosition", npc, threatPos);
                }
            }
        }

        private void UpdateSimpleAI()
        {
            UpdateRoamingWaypoints();

            if (hordeActive && hordeLeaderId != 0)
                UpdateHordeAI();

            if (config.EnableRetreat)
                CheckRetreats();

            if (config.EnablePackHunting && !hordeActive)
                UpdatePackHunting();

            if (config.EnableDaylightHiding && !IsNight())
                UpdateDaylightHiding();
        }

        private void UpdatePackHunting()
        {
            if (!config.EnablePackHunting || hordeActive) return;

            foreach (var id in roamingZombieIds)
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed) continue;

                BasePlayer target = null;
                float best = config.PackHuntRange;
                foreach (var p in BasePlayer.activePlayerList)
                {
                    if (!p.IsConnected || p.IsSleeping()) continue;
                    float d = Vector3.Distance(npc.transform.position, p.transform.position);
                    if (d < best) { best = d; target = p; }
                }

                if (target == null) continue;

                foreach (var otherId in roamingZombieIds)
                {
                    if (otherId == id) continue;
                    var other = BasePlayer.FindByID(otherId);
                    if (other == null || other.IsDestroyed) continue;
                    if (Vector3.Distance(other.transform.position, npc.transform.position) > config.PackHuntRange) continue;

                    if (ShouldUpdateHome(other, target.transform.position))
                        NpcSpawn?.Call("ChangeHomePosition", other, target.transform.position);
                }
                break;
            }
        }

        private void UpdateDaylightHiding()
        {
            // Simple version: move zombies toward lower terrain or away from open areas during day
            // Full cave/building detection would require more complex raycasts; this is a light approximation
            foreach (var id in roamingZombieIds)
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed) continue;

                // Prefer moving toward slightly lower ground (rough proxy for cover)
                var pos = npc.transform.position;
                var hidePos = pos + UnityEngine.Random.insideUnitSphere * 20f;
                hidePos.y = TerrainMeta.HeightMap.GetHeight(hidePos);
                if (hidePos.y < pos.y - 2f && ShouldUpdateHome(npc, hidePos))
                    NpcSpawn?.Call("ChangeHomePosition", npc, hidePos);
            }
        }

        private void UpdateHordeAI()
        {
            var leader = BasePlayer.FindByID(hordeLeaderId);
            if (leader == null || leader.IsDestroyed) return;

            tempPlayerList.Clear();
            foreach (var p in BasePlayer.activePlayerList)
                if (p.IsConnected && !p.IsSleeping())
                    tempPlayerList.Add(p);

            if (tempPlayerList.Count == 0) return;

            BasePlayer nearest = null;
            float bestDist = float.MaxValue;
            foreach (var p in tempPlayerList)
            {
                float d = Vector3.Distance(p.transform.position, leader.transform.position);
                if (d < bestDist) { bestDist = d; nearest = p; }
            }
            if (nearest == null) return;

            // Move leader toward nearest player
            var moveTo = Vector3.MoveTowards(leader.transform.position, nearest.transform.position, 20f);
            moveTo.y = TerrainMeta.HeightMap.GetHeight(moveTo) + 1f;
            NpcSpawn?.Call("ChangeHomePosition", leader, moveTo);

            // Tighter formation around leader
            int index = 0;
            foreach (var id in hordeZombieIds.ToList())
            {
                var follower = BasePlayer.FindByID(id);
                if (follower == null || follower.IsDestroyed)
                {
                    hordeZombieIds.Remove(id);
                    continue;
                }

                float angle = (index * 360f / Mathf.Max(1, hordeZombieIds.Count)) * Mathf.Deg2Rad;
                var offset = new Vector3(Mathf.Cos(angle) * config.HordeFormationDistance, 0, Mathf.Sin(angle) * config.HordeFormationDistance);
                var followPos = leader.transform.position + offset;
                followPos.y = TerrainMeta.HeightMap.GetHeight(followPos) + 1f;

                float dist = Vector3.Distance(follower.transform.position, leader.transform.position);
                if (dist > config.HordeFormationDistance + 5f && ShouldUpdateHome(follower, followPos))
                    NpcSpawn?.Call("ChangeHomePosition", follower, followPos);

                index++;
            }
        }

        private void CheckRetreats()
        {
            tempIdList.Clear();
            tempIdList.AddRange(roamingZombieIds);
            tempIdList.AddRange(hordeZombieIds);

            foreach (var id in tempIdList)
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed || !npc.IsAlive()) continue;

                float healthRatio = npc.health / npc.MaxHealth();
                if (!lastHealth.ContainsKey(id)) lastHealth[id] = npc.health;

                if (healthRatio < config.RetreatHealthThreshold && !retreatUntil.ContainsKey(id))
                {
                    tempPlayerList.Clear();
                    foreach (var p in BasePlayer.activePlayerList)
                        if (p.IsConnected && !p.IsSleeping())
                            tempPlayerList.Add(p);

                    BasePlayer nearest = null;
                    float best = float.MaxValue;
                    foreach (var p in tempPlayerList)
                    {
                        float d = Vector3.Distance(p.transform.position, npc.transform.position);
                        if (d < best) { best = d; nearest = p; }
                    }

                    if (nearest != null)
                    {
                        var away = npc.transform.position + (npc.transform.position - nearest.transform.position).normalized * 40f;
                        away.y = TerrainMeta.HeightMap.GetHeight(away) + 1f;
                        if (ShouldUpdateHome(npc, away))
                            NpcSpawn?.Call("ChangeHomePosition", npc, away);
                        retreatUntil[id] = Time.realtimeSinceStartup + config.RetreatDuration;
                    }
                }

                if (retreatUntil.ContainsKey(id) && Time.realtimeSinceStartup > retreatUntil[id])
                    retreatUntil.Remove(id);

                lastHealth[id] = npc.health;
            }
        }

        private void OnPlayerAttack(BasePlayer attacker, HitInfo info)
        {
            if (!config.EnableSoundInvestigation || attacker == null || info == null) return;

            var soundPos = info.HitPositionWorld != Vector3.zero ? info.HitPositionWorld : attacker.transform.position;
            float range = config.SoundInvestigateRange;

            // Check only zombies that are roughly in range first
            foreach (var id in roamingZombieIds)
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed) continue;
                if (Vector3.Distance(npc.transform.position, soundPos) <= range && ShouldUpdateHome(npc, soundPos))
                    NpcSpawn?.Call("ChangeHomePosition", npc, soundPos);
            }
            foreach (var id in hordeZombieIds)
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed) continue;
                if (Vector3.Distance(npc.transform.position, soundPos) <= range && ShouldUpdateHome(npc, soundPos))
                    NpcSpawn?.Call("ChangeHomePosition", npc, soundPos);
            }
        }

        private void CheckMonthlyHorde()
        {
            if (hordeActive) return;
            var now = DateTime.UtcNow;

            int lastDay = DateTime.DaysInMonth(now.Year, now.Month);
            bool isEndOfMonth = now.Day == lastDay;
            bool halloweenWindow = IsHalloween();
            bool lateMonth = now.Day >= 25 && (storedData.LastHordeDate.Year != now.Year || storedData.LastHordeDate.Month != now.Month);

            if (isEndOfMonth || lateMonth || halloweenWindow)
                StartMonthlyHorde(false);
        }

        private float GetHordeDifficulty()
        {
            int online = 0;
            foreach (var p in BasePlayer.activePlayerList)
                if (p.IsConnected && !p.IsSleeping()) online++;

            float fromPlayers = 1f + (online * config.HordeScalePerPlayer);
            float fromMonth = 1f + (DateTime.UtcNow.Month * config.HordeScalePerMonth);
            return Mathf.Clamp(fromPlayers * fromMonth, 1f, config.MaxHordeDifficulty);
        }

        private bool IsHalloween()
        {
            var now = DateTime.UtcNow;
            return config.EnableHalloweenEvent && now.Month == 10 && now.Day >= 28;
        }

        private void StartMonthlyHorde(bool manual = false)
        {
            if (hordeActive) return;
            hordeActive = true;
            storedData.LastHordeDate = DateTime.UtcNow;
            SaveData();

            float difficulty = GetHordeDifficulty();
            bool halloween = IsHalloween();

            int baseSize = config.HordeSize;
            if (halloween)
                baseSize = Mathf.RoundToInt(baseSize * config.HalloweenHordeMultiplier);

            int scaledSize = Mathf.RoundToInt(baseSize * difficulty);
            float scaledHealth = config.ZombieHealth * config.LeaderHealthMultiplier * difficulty;
            if (halloween)
                scaledHealth *= 1.5f;

            int leaderCount = 1 + (halloween ? config.HalloweenExtraLeaders : 0);

            string eventName = halloween ? "Halloween" : (manual ? "Admin" : "Monthly");
            string msg = $"<color=#ff4444>A massive {eventName} zombie horde has emerged! (Difficulty x{difficulty:0.0}, Leaders: {leaderCount})</color>";

            PrintToChat(msg);
            ShowHordeAnnouncement();
            Puts($"{eventName} horde started. Difficulty x{difficulty:0.00}, size {scaledSize}, leaders {leaderCount}.");

            if (leaderNpcConfig != null)
            {
                leaderNpcConfig["Health"] = scaledHealth;
                if (halloween)
                {
                    leaderNpcConfig["Speed"] = config.LeaderSpeed * config.HalloweenSpeedMultiplier;
                    leaderNpcConfig["DamageScale"] = config.LeaderDamageScale * 1.5f;
                }
            }

            // Temporarily boost normal zombies too during Halloween
            if (halloween && normalNpcConfig != null)
            {
                normalNpcConfig["Speed"] = config.ZombieSpeed * config.HalloweenSpeedMultiplier;
                normalNpcConfig["DamageScale"] = config.DamageScale * 1.25f;
            }

            // Spawn leaders
            Vector3 center = GetRandomPosition();
            for (int l = 0; l < leaderCount; l++)
            {
                var leaderPos = center + UnityEngine.Random.insideUnitSphere * 20f;
                leaderPos.y = TerrainMeta.HeightMap.GetHeight(leaderPos) + 1f;
                SpawnZombie(leaderPos, true, true);
            }

            // Spawn followers
            for (int i = 0; i < scaledSize - leaderCount; i++)
            {
                var pos = center + UnityEngine.Random.insideUnitSphere * 25f;
                pos.y = TerrainMeta.HeightMap.GetHeight(pos) + 1f;
                SpawnZombie(pos, true, false);
            }

            hordeUpdateTimer = timer.Every(5f, UpdateSimpleAI);
        }

        private void EndHorde()
        {
            hordeActive = false;
            hordeUpdateTimer?.Destroy();
            hordeUpdateTimer = null;

            if (hordeLeaderId != 0)
                RemoveZombie(hordeLeaderId);
            hordeLeaderId = 0;

            foreach (var id in hordeZombieIds.ToList())
                RemoveZombie(id);
            hordeZombieIds.Clear();

            PrintToChat("The zombie horde has been repelled... for now.");
            Puts("Monthly horde ended.");
        }

        private void RemoveZombie(ulong npcId)
        {
            var npc = BasePlayer.FindByID(npcId);
            if (npc != null && !npc.IsDestroyed)
                npc.Kill();

            roamingZombieIds.Remove(npcId);
            hordeZombieIds.Remove(npcId);
            roamingAnchors.Remove(npcId);
            nextRoamTime.Remove(npcId);
        }

        // Radiation on hit + rare one-shot from behind
        // Radiation on hit + rare one-shot from behind + per-player damage scaling
        private void OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (entity == null || info == null || info.Initiator == null) return;

            var victim = entity as BasePlayer;
            if (victim == null) return;

            // Zombie taking damage → call for help
            if (victim.IsNpc && (roamingZombieIds.Contains(victim.userID) || hordeZombieIds.Contains(victim.userID)))
            {
                if (config.EnableCallForHelp)
                    CallNearbyZombies(victim, info.Initiator.transform.position);
                return;
            }

            if (victim.IsNpc) return;

            var attacker = info.Initiator as BasePlayer;
            if (attacker == null || !attacker.IsNpc) return;

            // Only process damage from our zombies
            if (!roamingZombieIds.Contains(attacker.userID) && !hordeZombieIds.Contains(attacker.userID) && attacker.userID != hordeLeaderId)
                return;

            // Per-player damage scaling
            int online = 0;
            foreach (var p in BasePlayer.activePlayerList)
                if (p.IsConnected && !p.IsSleeping()) online++;

            float playerScale = 1f + (online * config.DamageScalePerPlayer);
            playerScale = Mathf.Clamp(playerScale, 1f, config.MaxDamageScale);

            if (playerScale > 1f)
            {
                info.damageTypes.ScaleAll(playerScale);
            }

            // Radiation on hit
            float radAmount = config.RadiationPerHit;
            if (IsHalloween())
                radAmount *= config.HalloweenRadiationMultiplier;

            if (config.ApplyRadiationOnHit && radAmount > 0)
            {
                victim.metabolism.radiation_poison.value += radAmount;
            }

            // One-shot from behind (higher chance during Halloween)
            float oneShotChance = config.OneShotFromBehindChance;
            if (IsHalloween())
                oneShotChance += config.HalloweenOneShotBonus;

            if (oneShotChance > 0 && UnityEngine.Random.Range(0f, 1f) < oneShotChance)
            {
                Vector3 toAttacker = (attacker.transform.position - victim.transform.position).normalized;
                float dot = Vector3.Dot(victim.eyes.BodyForward(), toAttacker);
                // Behind if the attacker is roughly behind the player's facing direction
                if (dot < -0.3f)
                {
                    info.damageTypes.Set(Rust.DamageType.Generic, victim.health + 10f);
                    Puts($"One-shot from behind on {victim.displayName}");
                }
            }
        }

        // Admin chat commands
        [ChatCommand("zombie")]
        private void CmdZombie(BasePlayer player, string command, string[] args)
        {
            if (!permission.UserHasPermission(player.UserIDString, PermAdmin) && !player.IsAdmin)
            {
                player.ChatMessage(Lang("NoPermission", player.UserIDString));
                return;
            }

            if (args.Length == 0)
            {
                int alive = GetAliveRoamingCount();
                int horde = hordeZombieIds.Count + (hordeLeaderId != 0 ? 1 : 0);
                string status = Lang("Status", player.UserIDString, alive, config.RoamingCount, horde);
                player.ChatMessage(status);
                Puts($"[ClassicZombies] {player.displayName} checked status: {status}");
                return;
            }

            switch (args[0].ToLower())
            {
                case "spawn":
                    int count = args.Length > 1 && int.TryParse(args[1], out int c) ? c : 5;
                    SpawnRoamingZombies(count);
                    string spawnMsg = Lang("Spawned", player.UserIDString, count);
                    player.ChatMessage(spawnMsg);
                    Puts($"[ClassicZombies] {player.displayName}: {spawnMsg}");
                    break;
                case "horde":
                    StartMonthlyHorde(true);
                    string hordeMsg = Lang("HordeForced", player.UserIDString);
                    player.ChatMessage(hordeMsg);
                    Puts($"[ClassicZombies] {player.displayName}: {hordeMsg}");
                    break;
                case "clear":
                    tempIdList.Clear();
                    tempIdList.AddRange(roamingZombieIds);
                    tempIdList.AddRange(hordeZombieIds);
                    foreach (var id in tempIdList)
                        RemoveZombie(id);
                    roamingZombieIds.Clear();
                    hordeZombieIds.Clear();
                    string clearMsg = Lang("Cleared", player.UserIDString);
                    player.ChatMessage(clearMsg);
                    Puts($"[ClassicZombies] {player.displayName}: {clearMsg}");
                    break;
                case "reload":
                    LoadConfig();
                    CacheNpcConfigs();
                    foreach (var id in roamingZombieIds.ToList())
                        RemoveZombie(id);
                    roamingZombieIds.Clear();
                    SpawnRoamingZombies(config.RoamingCount);
                    int aliveNow = GetAliveRoamingCount();
                    string reloadMsg = Lang("Reloaded", player.UserIDString, config.RoamingCount, aliveNow, config.RoamingCount);
                    player.ChatMessage(reloadMsg);
                    Puts($"[ClassicZombies] {player.displayName}: {reloadMsg}");
                    break;
                default:
                    player.ChatMessage(Lang("Usage", player.UserIDString));
                    break;
            }
        }
    }
}
