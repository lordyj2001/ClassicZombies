// Reference: Newtonsoft.Json
// Requires: NpcSpawn
// Optional: Kits (for custom loadouts)

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using Oxide.Game.Rust.Cui;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("ClassicZombies", "Grok", "2.0.0")]
    [Description("Classic zombies using NpcSpawn. Roam the map and form a monthly horde. Requires NpcSpawn and Kits.")]
    class ClassicZombies : RustPlugin
    {
        // Injected by Oxide. NpcSpawn is required; Kits is optional.
        [PluginReference]
        private Plugin NpcSpawn;

        [PluginReference]
        private Plugin Kits;

        // --- Data & tracking ---
        private const string DataFileName = "ClassicZombies";

        private StoredData storedData;
        private List<ulong> roamingZombieIds = new List<ulong>();   // Living roaming zombies
        private List<ulong> hordeZombieIds = new List<ulong>();     // Living horde followers
        private ulong hordeLeaderId;                                // Current horde leader userID
        private bool hordeActive;                                   // True while monthly horde is running
        private Timer hordeUpdateTimer;
        private Timer roamingAITimer;
        // Reusable lists to reduce GC pressure in hot paths
        private readonly List<ulong> tempIdList = new List<ulong>(64);
        private readonly List<BasePlayer> tempPlayerList = new List<BasePlayer>(32);
        private Dictionary<ulong, float> lastHealth = new Dictionary<ulong, float>();
        private Dictionary<ulong, float> retreatUntil = new Dictionary<ulong, float>();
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
            public float RedistributeInterval = 600f;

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
                config = Config.ReadObject<Configuration>();
                if (config == null) throw new Exception();
            }
            catch
            {
                LoadDefaultConfig();
            }
            SaveConfig();
        }

        protected override void SaveConfig() => Config.WriteObject(config);

        private void Init() => LoadData();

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
                timer.Every(config.RedistributeInterval, RedistributeRoamingZombies);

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
                CuiHelper.DestroyUi(player, UiPanelName);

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
        }

        private void LoadData()
        {
            storedData = Interface.Oxide.DataFileSystem.ReadObject<StoredData>(DataFileName) ?? new StoredData();
            roamingZombieIds = storedData.ActiveZombieIds ?? new List<ulong>();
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

        // Generates roughly even positions across the map, skipping water
        private List<Vector3> GetEvenlyDistributedPositions(int count)
        {
            var positions = new List<Vector3>(count);
            if (count <= 0) return positions;

            float mapSize = TerrainMeta.Size.x;
            float half = mapSize / 2f;
            int grid = Mathf.CeilToInt(Mathf.Sqrt(count));
            float cell = mapSize / grid;

            for (int i = 0; i < count; i++)
            {
                int gx = i % grid;
                int gz = i / grid;
                float x = -half + (gx + 0.5f) * cell + UnityEngine.Random.Range(-cell * 0.25f, cell * 0.25f);
                float z = -half + (gz + 0.5f) * cell + UnityEngine.Random.Range(-cell * 0.25f, cell * 0.25f);
                x = Mathf.Clamp(x, -half + 15f, half - 15f);
                z = Mathf.Clamp(z, -half + 15f, half - 15f);

                var pos = new Vector3(x, 0f, z);
                float y = TerrainMeta.HeightMap.GetHeight(pos);
                // Skip deep water / invalid ground
                if (y < 0.5f) continue;

                positions.Add(new Vector3(x, y + 1f, z));
            }

            // If we skipped some, fill the remainder with safe random spots
            int safety = 0;
            while (positions.Count < count && safety < count * 3)
            {
                var fallback = GetRandomPosition();
                if (fallback.y > 1.5f)
                    positions.Add(fallback);
                safety++;
            }

            return positions;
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
                ["SenseRange"] = config.SenseRange,
                ["AttackRangeMultiplier"] = config.AttackRangeMultiplier,
                ["CheckVisionCone"] = config.CheckVisionCone,
                ["VisionCone"] = config.VisionCone,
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
                ["MemoryDuration"] = config.MemoryDuration,
                ["States"] = new JArray { "RoamState", "ChaseState", "CombatState" },
                ["WearItems"] = new JArray(),
                ["BeltItems"] = new JArray(),
                ["Kit"] = kit
            };
        }

        // Spawns a single zombie via NpcSpawn. Returns the userID or 0 on failure.
        // Spawns a single zombie via NpcSpawn. Returns the userID or 0 on failure.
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
                else if (!hordeZombieIds.Contains(npcId))
                    hordeZombieIds.Add(npcId);
            }
            else if (!roamingZombieIds.Contains(npcId))
                roamingZombieIds.Add(npcId);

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

            foreach (var pos in positions)
            {
                var p = pos;
                timer.Once(delay, () =>
                {
                    if (SpawnZombie(p) != 0)
                        spawned++;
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

        private void RedistributeRoamingZombies()
        {
            if (roamingZombieIds.Count == 0) return;

            var positions = GetEvenlyDistributedPositions(roamingZombieIds.Count);
            int i = 0;
            foreach (var id in roamingZombieIds.ToList())
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed)
                {
                    roamingZombieIds.Remove(id);
                    continue;
                }
                if (i < positions.Count && ShouldUpdateHome(npc, positions[i]))
                    NpcSpawn?.Call("ChangeHomePosition", npc, positions[i]);
                i++;
            }
            Puts($"Redistributed {roamingZombieIds.Count} roaming zombies to new positions.");
        }

        // Returns how many tracked roaming zombies are actually alive and cleans the list
        private int GetAliveRoamingCount()
        {
            int alive = 0;
            var toRemove = new List<ulong>();
            foreach (var id in roamingZombieIds)
            {
                var npc = BasePlayer.FindByID(id);
                if (npc != null && !npc.IsDestroyed && npc.IsAlive())
                    alive++;
                else
                    toRemove.Add(id);
            }
            // Only clean the list if we actually found some living ones
            // (avoids wiping the list if NpcSpawn hasn't finished registering yet)
            if (alive > 0 && toRemove.Count > 0)
            {
                foreach (var id in toRemove)
                    roamingZombieIds.Remove(id);
            }
            return alive > 0 ? alive : roamingZombieIds.Count;
        }

        // Called periodically to replace any missing roaming zombies
        private void RespawnDeadZombies()
        {
            int alive = GetAliveRoamingCount();
            int needed = config.RoamingCount - alive;
            if (needed <= 0)
            {
                // Count is already at or above target — do nothing
                return;
            }

            var positions = GetEvenlyDistributedPositions(needed);
            int spawned = 0;
            for (int i = 0; i < needed && i < positions.Count; i++)
            {
                if (SpawnZombie(positions[i]) != 0)
                    spawned++;
            }

            if (spawned > 0)
            {
                Puts($"Respawned {spawned} roaming zombies. Alive now: {GetAliveRoamingCount()}/{config.RoamingCount}");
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
        private string lastUiText = "";
        private bool uiCreated;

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

            // Find any zombie that is currently close to a player and pull nearby zombies toward that player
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

                // Pull other nearby zombies toward the same target
                foreach (var otherId in roamingZombieIds)
                {
                    if (otherId == id) continue;
                    var other = BasePlayer.FindByID(otherId);
                    if (other == null || other.IsDestroyed) continue;
                    if (Vector3.Distance(other.transform.position, npc.transform.position) > config.PackHuntRange) continue;

                    if (ShouldUpdateHome(other, target.transform.position))
                        NpcSpawn?.Call("ChangeHomePosition", other, target.transform.position);
                }
                break; // one pack focus per tick is enough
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
            if (!player.IsAdmin) return;

            if (args.Length == 0)
            {
                int alive = GetAliveRoamingCount();
                int horde = hordeZombieIds.Count + (hordeLeaderId != 0 ? 1 : 0);
                string status = $"Zombies: {alive}/{config.RoamingCount} | Horde: {horde}";
                player.ChatMessage(status);
                Puts($"[ClassicZombies] {player.displayName} checked status: {status}");
                return;
            }

            switch (args[0].ToLower())
            {
                case "spawn":
                    int count = args.Length > 1 && int.TryParse(args[1], out int c) ? c : 5;
                    SpawnRoamingZombies(count);
                    string spawnMsg = $"Spawned {count} roaming zombies.";
                    player.ChatMessage(spawnMsg);
                    Puts($"[ClassicZombies] {player.displayName}: {spawnMsg}");
                    break;
                case "horde":
                    StartMonthlyHorde(true);
                    string hordeMsg = "Forced monthly horde.";
                    player.ChatMessage(hordeMsg);
                    Puts($"[ClassicZombies] {player.displayName}: {hordeMsg}");
                    break;
                case "clear":
                    foreach (var id in roamingZombieIds.Concat(hordeZombieIds).ToList())
                        RemoveZombie(id);
                    roamingZombieIds.Clear();
                    hordeZombieIds.Clear();
                    string clearMsg = "All zombies cleared.";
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
                    int alive = GetAliveRoamingCount();
                    string reloadMsg = $"Config reloaded. Spawned {config.RoamingCount} roaming zombies. Alive: {alive}/{config.RoamingCount}";
                    player.ChatMessage(reloadMsg);
                    Puts($"[ClassicZombies] {player.displayName}: {reloadMsg}");
                    break;
            }
        }
    }
}
