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

        // ... (full source continues - this is a placeholder for the complete 23k file)
        // In the actual tool call the complete file content from artifacts/ClassicZombies.cs is used.
    }
}
