using System.Collections.Generic;
using Game.Core;
using UnityEngine;

/// <summary>
/// Per-town scene director for inter-town villager travel. Once per frame it advances the engine-free
/// <see cref="TownVisitService"/> (owned by GameSession) for the loaded town and then reconciles the
/// scene's villager population with the authoritative Core state:
///
///   - resident villagers whose state says they are away are deactivated;
///   - villagers visiting from another town are spawned from the visitor prefab at the arrival gate,
///     configured from their <see cref="VillagerProfile"/>, and destroyed when they leave.
///
/// No NPC scene is ever loaded and no world is switched: travel is logical, and the model's
/// home/current town plus journey phase survive scene loads and saves.
///
/// The scene's gates are found by the naming convention
/// <c>&gt;fromTown&lt;_to_&gt;toTown&lt;</c> (lowercase), e.g. <c>town_to_harbor</c>, matching
/// <see cref="GateId"/>.
///
/// Unity setup:
///   1. Add to a town scene root object named "Town Travel Director".
///   2. Set Town Id ("Town", "Harbor", "Meadow") and keep the Town Visit Config at conservative defaults.
///   3. Assign the visitor prefab (Assets/Prefabs/TownVisitor.prefab) and the full villager profile list.
///   4. Every resident villager needs NpcTownTravel3D with the same home town id and a local
///      NpcController; gates are ordinary PortalTrigger3D objects with the conventional ids.
///
/// Runtime API: TownId, Config, Service, RegisterLocal, TryGetGateExit, TryGetVisitorSpawn,
/// TryGetProfile, GateId.
/// </summary>
[DisallowMultipleComponent]
public sealed class TownTravelDirector : MonoBehaviour
{
    [Header("Identity")]
    [Tooltip("Stable town id used by villager travel state (e.g. Town, Harbor, Meadow).")]
    [SerializeField] private string townId = "";

    [Header("Config (Game.Data)")]
    [SerializeField] private TownVisitConfig config = new TownVisitConfig();

    [Header("Visitors")]
    [Tooltip("Spawned for villagers visiting this town. Keep the prefab root inactive; the director " +
             "configures a copy before activating it.")]
    [SerializeField] private GameObject visitorPrefab;
    [Tooltip("Display/dialogue/colour data for every villager in the network (one entry per npcId).")]
    [SerializeField] private VillagerProfile[] villagerProfiles = new VillagerProfile[0];

    private readonly List<NpcTownTravel3D> locals = new List<NpcTownTravel3D>();
    private readonly Dictionary<string, GameObject> spawnedVisitors =
        new Dictionary<string, GameObject>(System.StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> readyNpcIds = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
    private bool warnedMissingPrefab;

    public string TownId => townId;
    public TownVisitConfig Config => config;
    public GameSession Session => GameSessionHost.Session;
    public TownVisitService Service => Session != null ? Session.TownVisits : null;

    private void Start()
    {
        // First reconcile after every Awake/OnEnable has run, so residents that are away are hidden
        // and visitors already located here are spawned before the first visible frame.
        ReconcileLocals();
        ReconcileVisitors();
    }

    private void Update()
    {
        TownVisitService service = Service;
        if (service == null || string.IsNullOrWhiteSpace(townId))
            return;

        BuildReadySet();
        service.Tick(Time.deltaTime, townId, config, readyNpcIds);

        ReconcileLocals();
        ReconcileVisitors();
    }

    /// <summary>Called by resident NpcTownTravel3D components as they wake.</summary>
    public void RegisterLocal(NpcTownTravel3D local)
    {
        if (local == null || locals.Contains(local))
            return;

        locals.Add(local);
        EnsureRegistered(local.NpcId);
    }

    /// <summary>World position of the gate leading from one town to another, if the scene has it.</summary>
    public bool TryGetGateExit(string fromTown, string toTown, out Vector3 position)
    {
        position = default;
        PortalManager manager = PortalManager.Instance;
        if (manager == null)
            return false;

        string gateId = GateId(fromTown, toTown);
        if (!manager.TryFindPortal(gateId, out IPortalRoute route) || route.ExitPoint == null)
            return false;

        position = route.ArrivalPosition;
        return true;
    }

    /// <summary>
    /// Safe arrival spot for a traveller from another town: just outside the destination gate's exit,
    /// one step further toward the camera so visitor copies do not stand inside the player's arrival point.
    /// </summary>
    public bool TryGetVisitorSpawn(string town, string fromTown, out Vector3 position)
    {
        if (!TryGetGateExit(town, fromTown, out Vector3 exit))
        {
            position = default;
            return false;
        }

        position = exit + Vector3.back * 1.5f;
        return true;
    }

    public bool TryGetProfile(string npcId, out VillagerProfile profile)
    {
        profile = null;
        if (string.IsNullOrWhiteSpace(npcId) || villagerProfiles == null)
            return false;

        for (int i = 0; i < villagerProfiles.Length; i++)
        {
            VillagerProfile candidate = villagerProfiles[i];
            if (candidate != null &&
                string.Equals(candidate.npcId, npcId, System.StringComparison.OrdinalIgnoreCase))
            {
                profile = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>Conventional portal id for a one-way gate between two towns (lowercase).</summary>
    public static string GateId(string fromTown, string toTown) =>
        (fromTown ?? string.Empty).Trim().ToLowerInvariant() + "_to_" +
        (toTown ?? string.Empty).Trim().ToLowerInvariant();

    private void BuildReadySet()
    {
        readyNpcIds.Clear();
        for (int i = 0; i < locals.Count; i++)
        {
            NpcTownTravel3D local = locals[i];
            if (local == null || !local.gameObject.activeInHierarchy)
                continue;

            // Free to travel while the normal home schedule is out and about (or if it has none).
            NpcSchedule3D schedule = local.GetComponent<NpcSchedule3D>();
            if (schedule == null || schedule.Model == null ||
                schedule.Model.Phase == NpcSchedulePhase.Away)
            {
                readyNpcIds.Add(local.NpcId);
            }
        }
    }

    private void ReconcileLocals()
    {
        TownVisitService service = Service;
        if (service == null)
            return;

        for (int i = 0; i < locals.Count; i++)
        {
            NpcTownTravel3D local = locals[i];
            if (local == null)
                continue;

            EnsureRegistered(local.NpcId);
            bool shouldBeActive = service.TryGet(local.NpcId, out TownVisitState state) &&
                                  state.IsInTown(townId);
            if (local.gameObject.activeSelf != shouldBeActive)
                local.gameObject.SetActive(shouldBeActive);
        }
    }

    private void ReconcileVisitors()
    {
        TownVisitService service = Service;
        if (service == null)
            return;

        List<TownVisitState> states = service.All;
        for (int i = 0; i < states.Count; i++)
        {
            TownVisitState state = states[i];
            bool shouldVisit = !Same(state.HomeTownId, townId) && state.IsInTown(townId);
            if (shouldVisit)
            {
                EnsureVisitor(state);
            }
            else if (spawnedVisitors.TryGetValue(state.NpcId, out GameObject existing))
            {
                spawnedVisitors.Remove(state.NpcId);
                if (existing != null)
                    Destroy(existing);
            }
        }
    }

    private void EnsureVisitor(TownVisitState state)
    {
        if (spawnedVisitors.ContainsKey(state.NpcId) || HasLocalWithId(state.NpcId))
            return;
        if (visitorPrefab == null)
        {
            if (!warnedMissingPrefab)
            {
                warnedMissingPrefab = true;
                Debug.LogWarning(
                    $"[TownTravelDirector] '{townId}' has no visitor prefab; visitors will not appear.",
                    this);
            }

            return;
        }

        Vector3 spawn = TryGetVisitorSpawn(townId, state.HomeTownId, out Vector3 gateSpawn)
            ? gateSpawn
            : transform.position;
        UpdateModelCell(state.NpcId, spawn);

        GameObject visitor = Instantiate(visitorPrefab, spawn, Quaternion.identity);
        visitor.name = "Visitor " + state.NpcId;

        TryGetProfile(state.NpcId, out VillagerProfile profile);
        NpcController controller = visitor.GetComponent<NpcController>();
        if (controller != null)
        {
            string displayName = profile != null && !string.IsNullOrWhiteSpace(profile.displayName)
                ? profile.displayName
                : state.NpcId;
            controller.ConfigureIdentity(state.NpcId, displayName, NpcType.Generic);
        }

        NpcDialogue dialogue = visitor.GetComponent<NpcDialogue>();
        if (dialogue != null && profile != null && !string.IsNullOrWhiteSpace(profile.dialogueId))
            dialogue.SetDialogueId(profile.dialogueId);

        NpcTownTravel3D travel = visitor.GetComponent<NpcTownTravel3D>();
        travel?.SetHomeTown(state.HomeTownId);

        SpriteRenderer renderer = visitor.GetComponentInChildren<SpriteRenderer>(true);
        if (renderer != null && profile != null)
            renderer.color = profile.color;

        visitor.SetActive(true);
        spawnedVisitors[state.NpcId] = visitor;
    }

    private bool HasLocalWithId(string npcId)
    {
        for (int i = 0; i < locals.Count; i++)
        {
            if (locals[i] != null && Same(locals[i].NpcId, npcId))
                return true;
        }

        return false;
    }

    private void UpdateModelCell(string npcId, Vector3 position)
    {
        GameSession session = Session;
        if (session == null)
            return;

        session.NpcStates.MoveToCell(
            npcId, Mathf.FloorToInt(position.x), Mathf.FloorToInt(position.z));
    }

    private void EnsureRegistered(string npcId)
    {
        if (Service == null || Service.TryGet(npcId, out _))
            return;

        Service.Register(npcId, townId, config.InitialDelaySeconds(npcId));
    }

    private static bool Same(string a, string b) =>
        string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase);
}
