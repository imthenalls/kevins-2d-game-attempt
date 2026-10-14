using System;
using System.Collections.Generic;

namespace Game.Core
{
    /// <summary>
    /// Plain serializable snapshot of all persistent game state written to and read from disk.
    /// Serialized with JsonUtility — no Dictionary fields are used (uses List-of-entry types instead
    /// because JsonUtility cannot serialize Dictionaries).
    ///
    /// Contains:
    ///   - Current scene name and player world position
    ///   - Player HP
    ///   - Canonical player mana balance, capacity, and transaction history
    ///   - Legacy player MP fields retained for one-time migration of older saves
    ///   - WorldStateManager facts (serialized as a FactEntry list)
    ///   - Active quest state (node positions + objective counts)
    ///   - Occupied inventory slots (referenced by itemId, resolved via ItemDatabase on load)
    ///   - Player keyring entries stored separately from inventory slots
    ///   - Player equipment slots (referenced by itemId and EquipSlotType)
    ///   - NPC / enemy state: world position, HP / MP (enemies only), and inventory slots
    ///   - NPC Wallet snapshots and the completed market-trade ledger
    ///
    /// Unity setup: none — this is a plain C# class, not a MonoBehaviour.
    ///   Created and consumed entirely by SaveManager.Save() and SaveManager.Load().
    ///   All ItemData assets must be inside Assets/Resources/Items/ OR registered in
    ///   ItemDatabase so they can be resolved by itemId when the save is loaded.
    /// </summary>

    [Serializable]
    public class SaveData
    {
        // Version 2 unifies the former wallet balance and EntityStats MP into Wallet mana.
        // Version 3 adds persistent player equipment slots.
        // Version 4 adds the persistent slot-free player keyring.
        // Version 5 adds two-world travel state and separate world inventories.
    // Version 6 adds per-world avatar ability unlocks.
    // Version 7 adds the player's logical grid position (cell + local offset) via hasPlayerCell.
        // Version 8 separates base max HP/MP from equipment bonuses (playerBaseMaxHp/Mp).
        // Version 9 adds per-NPC remembered locked gates (NpcMemory).
        // Version 10 adds the per-NPC starting-inventory initialization flag (NpcInventoryDatabase).
        // Version 11 adds cumulative player gameplay statistics (CharacterStatisticsModel).
        // Version 12 adds inter-town villager visit state (home, current location, journey phase).
        // Missing fields deserialize as 0, so pre-unification saves are version 0.

        /// <summary>
        /// The save format version this build writes and the newest it can load. Bump it here and
        /// update the history comment above; SaveManager reads it so the two never drift apart.
        /// </summary>
        public const int CurrentVersion = 12;

        public int saveVersion;

        // ── Scene ────────────────────────────────────────────────────────────────
        public string currentScene = "";

    // ── Player transform ─────────────────────────────────────────────────────
    public float playerX;
    public float playerY;

    // Logical player position (grid cell + local offset). hasPlayerCell is false on pre-v7 saves,
    // which fall back to converting playerX/playerY through the scene Grid on load.
    public bool hasPlayerCell;
    public int playerCellX;
    public int playerCellY;
    public float playerOffsetX;
    public float playerOffsetY;

        // ── Two-world state ──────────────────────────────────────────────────────
        public string activeWorld = "WorldA";
        public List<WorldPositionSaveEntry> worldPositions = new();
        public List<WorldAbilitySaveEntry> worldAbilities = new();

        // ── Player stats ──────────────────────────────────────────────────────────
        public int playerHp;
        public int playerMp;
        public int playerMaxHp;
        public int playerMaxMp;

        // Base maximums before equipment bonuses (v8+). Restoring from these — then re-applying the
        // saved equipment's bonuses without healing — prevents bonuses from being counted twice.
        public int playerBaseMaxHp;
        public int playerBaseMaxMp;

        public WalletSaveData wallet = new();

        // Cumulative player gameplay statistics (v11), owned by GameSession.CharacterStatisticsModel.
        public CharacterStatisticsSnapshot playerStatistics = new();

        // Completed item-for-mana market exchanges retained by TradeService.
        public List<MarketTransaction> marketTransactions = new();

        // ── World facts (WorldStateManager) ────────────────────────────────────────────
        public List<FactEntry> worldFacts = new();

        // ── Active quests ─────────────────────────────────────────────────────────
        // Reuses the [Serializable] entry types already defined in QuestManager.
        public List<QuestSaveEntry> activeQuests = new();

        // ── Inventory ─────────────────────────────────────────────────────────────
        // Only occupied slots are stored. Items are referenced by their asset name
        // so they can be reloaded via Resources.Load<ItemData>("Items/<name>").
        // Place all ItemData ScriptableObjects inside Assets/Resources/Items/.
        public List<InventorySlotEntry> inventorySlots = new();
        public List<InventorySlotEntry> worldAInventorySlots = new();
        public List<InventorySlotEntry> worldBInventorySlots = new();

        // KeyItem ownership is stored outside the slot grid.
        public List<KeyringSaveEntry> playerKeys = new();

        // Equipped items are owned outside the inventory grid and saved separately.
        public List<EquipmentSaveEntry> playerEquipment = new();

        // Quest rewards that could not be delivered (inventory full) and remain claimable.
        public List<PendingRewardEntry> pendingRewards = new();

        // ── NPC / Enemy state ─────────────────────────────────────────────────────
        // One entry per NPC in the current scene. Keyed by NpcController.NpcId.
        public List<NpcSaveEntry> npcStates = new();

        // ── Inter-town villager travel (v12) ──────────────────────────────────────
        // One entry per registered villager, including those currently in another town (which have
        // no scene object in the loaded scene and therefore no npcStates entry).
        public List<TownVisitSaveEntry> townVisits = new();

        // ── Hotbar ────────────────────────────────────────────────────────────────
        // Assigned item per slot index (only non-empty slots stored).
        public List<HotbarEntry> hotbarSlots = new();
    }

    // ---------------------------------------------------------------------------
    // Supporting entry types
    // ---------------------------------------------------------------------------

    [Serializable]
    public class FactEntry
    {
        public string key;
        public string value; // always stored as a string
        public string type;  // "bool" | "int" | "float" | "string"
    }

    [Serializable]
    public class InventorySlotEntry
    {
        public int    slotIndex;
        public string itemId;    // matches ItemData.itemId (registered in ItemDatabase)
        public int    quantity;
    }

    [Serializable]
public class WorldPositionSaveEntry
{
    public string world;
    public string scene;

    // v7: grid-anchored position (cell + local offset). hasCell false = legacy save, convert x/y/z.
    public bool hasCell;
    public int cellX;
    public int cellY;
    public float offsetX;
    public float offsetY;

    // Legacy world floats, kept for older saves and as a no-Grid fallback.
    public float x;
    public float y;
    public float z;
}

    /// <summary>
    /// Serializable pairing of one world layer and one unlocked avatar ability ID.
    /// Unity setup: none; WorldTravelState creates and consumes these entries for save data.
    /// </summary>
    [Serializable]
    public class WorldAbilitySaveEntry
    {
        public string world;
        public string abilityId;
    }

    [Serializable]
    public class EquipmentSaveEntry
    {
        public string slot;
        public string itemId;
    }

    [Serializable]
    public class KeyringSaveEntry
    {
        public string itemId;
        public int quantity;
    }

    [Serializable]
    public class NpcSaveEntry
    {
        public string npcId;

        // World position
        public float x;
        public float y;

        // Stats (populated only when the NPC has an EntityStats component, e.g. enemies)
        public bool hasStats;
        public int  hp;
        public int  mp;
        public int  maxHp;
        public int  maxMp;
        public WalletSaveData wallet;

        // Pure-model NPCs (NpcStateView) persist the logical grid cell here; hp/maxHp above carry the
        // model's health. Stable npcId + ordinary values only, no scene references.
        public bool hasModelState;
        public int  cellX;
        public int  cellY;

        // Home-schedule state (NpcSchedule3D): phase + seconds remaining, so "who is home" survives.
        public bool  hasSchedule;
        public int   schedulePhase;
        public float scheduleSeconds;

        // Remembered locked gates (NpcMemory): stable gateId + required key id. The skip/forget
        // rules live in Game.Core.NpcMemoryModel; this is only the persisted form.
        public List<NpcGateMemory> lockedGates = new();

        // Starting-inventory initialization (NpcInventoryDatabase). The seed-once rule lives in
        // Game.Core.NpcInventoryInitializationService; this is only the persisted flag so an emptied
        // NPC inventory is not reseeded after a load.
        public bool inventoryInitialized;

        // Inventory (populated only when the NPC has an InventoryModel)
        public List<InventorySlotEntry> inventorySlots = new();
    }

    [Serializable]
    public class HotbarEntry
    {
        public int    slotIndex;
        public string itemId;
    }

    /// <summary>
    /// Persisted inter-town travel state for one villager (Game.Core.TownVisitState). Carries the
    /// home town, current location, and any active journey so loading a town puts villagers in the
    /// right place without duplicates.
    /// Unity setup: none; SaveManager captures and restores these entries.
    /// </summary>
    [Serializable]
    public class TownVisitSaveEntry
    {
        public string npcId;
        public string homeTown;
        public string currentTown;
        public int    phase;
        public string destinationTown;
        public string lastDestinationTown;
        public int    decisionCounter;
        public float  secondsRemaining;
    }
}
