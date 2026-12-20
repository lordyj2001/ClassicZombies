// Reference: Newtonsoft.Json
// Requires: NpcSpawn
// Requires: Kits

using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Plugins
{
    [Info("ClassicZombies", "Grok", "2.0.0")]
    [Description("Classic zombies using NpcSpawn. Roam the map and form a monthly horde. Requires NpcSpawn and Kits.")]
    class ClassicZombies : RustPlugin
    {
        [PluginReference] private Plugin NpcSpawn;
        [PluginReference] private Plugin Kits;

        private const string DataFileName = "ClassicZombies";

        private StoredData storedData;
        private List<ulong> roamingZombieIds = new List<ulong>();
        private List<ulong> hordeZombieIds = new List<ulong>();
        private ulong hordeLeaderId;
        private bool hordeActive;
        private Timer hordeUpdateTimer;
        private Timer roamingAITimer;
        private Dictionary<ulong, float> lastHealth = new Dictionary<ulong, float>();
        private Dictionary<ulong, float> retreatUntil = new Dictionary<ulong, float>();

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

            [JsonProperty("Leader kit name (optional)")]
            public string LeaderKitName = "zombie_leader";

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

            [JsonProperty("Chance of one-shot from behind (0-1)")]
            public float OneShotFromBehindChance = 0.01f;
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
            if (NpcSpawn == null)
            {
                PrintError("NpcSpawn plugin is required! Download it from Codefling and load it first.");
                return;
            }

            if (Kits == null)
                PrintWarning("Kits plugin not found. Zombies will use NpcSpawn default loadouts.");

            CacheNpcConfigs();

            timer.Every(config.HordeCheckInterval, CheckMonthlyHorde);
            roamingAITimer = timer.Every(config.AIUpdateInterval, UpdateSimpleAI);

            if (config.RedistributeInterval > 0)
                timer.Every(config.RedistributeInterval, RedistributeRoamingZombies);

            if (config.RespawnInterval > 0)
                timer.Every(config.RespawnInterval, RespawnDeadZombies);

            // Only fill up to the configured count; do not wipe living zombies on every load
            int alive = 0;
            foreach (var id in roamingZombieIds.ToList())
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed)
                    roamingZombieIds.Remove(id);
                else
                    alive++;
            }
            int needed = config.RoamingCount - alive;
            if (needed > 0)
            {
                var positions = GetEvenlyDistributedPositions(needed);
                foreach (var pos in positions)
                    SpawnZombie(pos);
            }

            Puts($"ClassicZombies loaded (NpcSpawn). {roamingZombieIds.Count} roaming zombies.");
        }

        private void Unload()
        {
            SaveData();
            foreach (var id in roamingZombieIds.Concat(hordeZombieIds).ToList())
                RemoveZombie(id);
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
            storedData.ActiveZombieIds = roamingZombieIds.Concat(hordeZombieIds).ToList();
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

        private List<Vector3> GetEvenlyDistributedPositions(int count)
        {
            var positions = new List<Vector3>();
            if (count <= 0) return positions;

            float mapSize = TerrainMeta.Size.x;
            float half = mapSize / 2f;
            int grid = Mathf.CeilToInt(Mathf.Sqrt(count));
            float cell = mapSize / grid;

            for (int i = 0; i < count; i++)
            {
                int gx = i % grid;
                int gz = i / grid;
                float x = -half + (gx + 0.5f) * cell + UnityEngine.Random.Range(-cell * 0.3f, cell * 0.3f);
                float z = -half + (gz + 0.5f) * cell + UnityEngine.Random.Range(-cell * 0.3f, cell * 0.3f);
                x = Mathf.Clamp(x, -half + 10f, half - 10f);
                z = Mathf.Clamp(z, -half + 10f, half - 10f);
                float y = TerrainMeta.HeightMap.GetHeight(new Vector3(x, 0, z));
                positions.Add(new Vector3(x, y + 1f, z));
            }
            return positions;
        }

        private JObject normalNpcConfig;
        private JObject leaderNpcConfig;

        private void CacheNpcConfigs()
        {
            normalNpcConfig = BuildNpcConfig(false);
            leaderNpcConfig = BuildNpcConfig(true);
        }

        private JObject BuildNpcConfig(bool isLeader)
        {
            string name = isLeader ? "Zombie Leader" : "Zombie";
            float health = isLeader ? config.ZombieHealth * config.LeaderHealthMultiplier : config.ZombieHealth;
            float speed = isLeader ? config.LeaderSpeed : config.ZombieSpeed;
            float damage = isLeader ? config.LeaderDamageScale : config.DamageScale;
            string kit = isLeader && !string.IsNullOrEmpty(config.LeaderKitName) ? config.LeaderKitName : config.KitName;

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

        private ulong SpawnZombie(Vector3 position, bool isHorde = false, bool isLeader = false)
        {
            if (NpcSpawn == null) return 0;

            var configJson = isLeader ? leaderNpcConfig : normalNpcConfig;
            if (configJson == null)
            {
                CacheNpcConfigs();
                configJson = isLeader ? leaderNpcConfig : normalNpcConfig;
            }

            object result = NpcSpawn.Call("SpawnNpc", position, configJson);
            if (result == null)
            {
                PrintWarning("NpcSpawn.SpawnNpc returned null at " + position);
                return 0;
            }

            var npc = result as BasePlayer;
            if (npc == null || npc.IsDestroyed)
            {
                PrintWarning("SpawnNpc did not return a valid BasePlayer.");
                return 0;
            }

            ulong npcId = npc.userID;
            if (isHorde)
            {
                if (isLeader)
                    hordeLeaderId = npcId;
                else
                    hordeZombieIds.Add(npcId);
            }
            else
                roamingZombieIds.Add(npcId);

            return npcId;
        }

        private void SpawnRoamingZombies(int count)
        {
            if (count <= 0) return;
            var positions = GetEvenlyDistributedPositions(count);
            int spawned = 0;
            foreach (var pos in positions)
            {
                if (SpawnZombie(pos) != 0)
                    spawned++;
            }
            if (spawned > 0)
                SaveData();
            Puts($"Spawned {spawned}/{count} roaming zombies.");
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

        private void RespawnDeadZombies()
        {
            // OnEntityDeath already removes dead zombies, so the list only contains living ones
            // (plus any that died without the hook firing). Quick cleanup of any stragglers.
            if (roamingZombieIds.Count > 0)
            {
                var toRemove = new List<ulong>();
                foreach (var id in roamingZombieIds)
                {
                    var npc = BasePlayer.FindByID(id);
                    if (npc == null || npc.IsDestroyed)
                        toRemove.Add(id);
                }
                if (toRemove.Count > 0)
                {
                    foreach (var id in toRemove)
                        roamingZombieIds.Remove(id);
                }
            }

            int needed = config.RoamingCount - roamingZombieIds.Count;
            if (needed <= 0) return;

            var positions = GetEvenlyDistributedPositions(needed);
            for (int i = 0; i < needed && i < positions.Count; i++)
                SpawnZombie(positions[i]);

            Puts($"Respawned {needed} roaming zombies. Total: {roamingZombieIds.Count}");
            SaveData();
        }

        private void OnEntityDeath(BaseCombatEntity entity, HitInfo info)
        {
            var npc = entity as BasePlayer;
            if (npc == null || !npc.IsNpc) return;

            if (roamingZombieIds.Contains(npc.userID))
            {
                roamingZombieIds.Remove(npc.userID);
                Puts($"Roaming zombie {npc.userID} died. Will respawn on next interval.");
            }
            else if (hordeZombieIds.Contains(npc.userID))
            {
                hordeZombieIds.Remove(npc.userID);
            }
            else if (npc.userID == hordeLeaderId)
            {
                hordeLeaderId = 0;
            }
        }

        private bool ShouldUpdateHome(BasePlayer npc, Vector3 newHome)
        {
            if (npc == null || npc.IsDestroyed) return false;
            return Vector3.Distance(npc.transform.position, newHome) >= config.MinHomeUpdateDistance;
        }

        private void UpdateSimpleAI()
        {
            // Horde AI + retreat checks
            if (hordeActive && hordeLeaderId != 0)
                UpdateHordeAI();

            if (config.EnableRetreat)
                CheckRetreats();
        }

        private void UpdateHordeAI()
        {
            var leader = BasePlayer.FindByID(hordeLeaderId);
            if (leader == null || leader.IsDestroyed) return;

            var online = BasePlayer.activePlayerList.Where(p => p.IsConnected && !p.IsSleeping()).ToList();
            if (online.Count == 0) return;

            var nearest = online.OrderBy(p => Vector3.Distance(p.transform.position, leader.transform.position)).FirstOrDefault();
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
            foreach (var id in roamingZombieIds.Concat(hordeZombieIds).ToList())
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed) continue;

                float healthRatio = npc.health / npc.MaxHealth();
                if (!lastHealth.ContainsKey(id)) lastHealth[id] = npc.health;

                if (healthRatio < config.RetreatHealthThreshold && !retreatUntil.ContainsKey(id))
                {
                    // Retreat away from nearest player
                    var nearest = BasePlayer.activePlayerList
                        .Where(p => p.IsConnected && !p.IsSleeping())
                        .OrderBy(p => Vector3.Distance(p.transform.position, npc.transform.position))
                        .FirstOrDefault();

                    if (nearest != null)
                    {
                        var away = npc.transform.position + (npc.transform.position - nearest.transform.position).normalized * 40f;
                        away.y = TerrainMeta.HeightMap.GetHeight(away) + 1f;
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

            // Gunfire or loud attacks attract nearby zombies
            var soundPos = info.HitPositionWorld != Vector3.zero ? info.HitPositionWorld : attacker.transform.position;

            foreach (var id in roamingZombieIds.Concat(hordeZombieIds).ToList())
            {
                var npc = BasePlayer.FindByID(id);
                if (npc == null || npc.IsDestroyed) continue;

                if (Vector3.Distance(npc.transform.position, soundPos) <= config.SoundInvestigateRange
                    && ShouldUpdateHome(npc, soundPos))
                    NpcSpawn?.Call("ChangeHomePosition", npc, soundPos);
            }
        }

        private void CheckMonthlyHorde()
        {
            if (hordeActive) return;
            var now = DateTime.UtcNow;
            if (storedData.LastHordeDate.Year == now.Year && storedData.LastHordeDate.Month == now.Month)
                return;

            StartMonthlyHorde();
        }

        private void StartMonthlyHorde()
        {
            if (hordeActive) return;
            hordeActive = true;
            storedData.LastHordeDate = DateTime.UtcNow;
            SaveData();

            PrintToChat("<color=#ff4444>A massive zombie horde has emerged!</color>");
            Puts("Monthly horde started.");

            // Spawn leader
            var leaderPos = GetRandomPosition();
            SpawnZombie(leaderPos, true, true);

            // Spawn followers
            for (int i = 0; i < config.HordeSize - 1; i++)
            {
                var pos = leaderPos + UnityEngine.Random.insideUnitSphere * 15f;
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

        private void OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info)
        {
            if (entity == null || info == null || info.Initiator == null) return;

            var victim = entity as BasePlayer;
            if (victim == null || victim.IsNpc) return;

            var attacker = info.Initiator as BasePlayer;
            if (attacker == null || !attacker.IsNpc) return;

            // Only process damage from our zombies
            if (!roamingZombieIds.Contains(attacker.userID) && !hordeZombieIds.Contains(attacker.userID) && attacker.userID != hordeLeaderId)
                return;

            // Radiation on hit
            if (config.ApplyRadiationOnHit && config.RadiationPerHit > 0)
            {
                victim.metabolism.radiation_poison.value += config.RadiationPerHit;
            }

            // 1% chance one-shot from behind
            if (config.OneShotFromBehindChance > 0 && UnityEngine.Random.Range(0f, 1f) < config.OneShotFromBehindChance)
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

        [ChatCommand("zombie")]
        private void CmdZombie(BasePlayer player, string command, string[] args)
        {
            if (!player.IsAdmin) return;

            if (args.Length == 0)
            {
                player.ChatMessage("Usage: /zombie spawn [count] | /zombie horde | /zombie clear | /zombie reload");
                return;
            }

            switch (args[0].ToLower())
            {
                case "spawn":
                    int count = args.Length > 1 && int.TryParse(args[1], out int c) ? c : 5;
                    SpawnRoamingZombies(count);
                    player.ChatMessage($"Spawned {count} roaming zombies.");
                    break;
                case "horde":
                    StartMonthlyHorde();
                    player.ChatMessage("Forced monthly horde.");
                    break;
                case "clear":
                    foreach (var id in roamingZombieIds.Concat(hordeZombieIds).ToList())
                        RemoveZombie(id);
                    roamingZombieIds.Clear();
                    hordeZombieIds.Clear();
                    player.ChatMessage("All zombies cleared.");
                    break;
                case "reload":
                    LoadConfig();
                    foreach (var id in roamingZombieIds.ToList())
                        RemoveZombie(id);
                    roamingZombieIds.Clear();
                    SpawnRoamingZombies(config.RoamingCount);
                    player.ChatMessage($"Config reloaded. Spawned {config.RoamingCount} roaming zombies.");
                    break;
            }
        }
    }
}
