using System.Collections.Generic;
using Game.Core;
using UnityEngine;

/// <summary>
/// Lets a villager take part in inter-town travel. It is a thin facade over the engine-free
/// <see cref="TownVisitState"/> (owned by GameSession): while the state says
/// <see cref="TownVisitPhase.WalkingToPortal"/> it walks the villager to its home town's gate and
/// reports departure; while it says <see cref="TownVisitPhase.WalkingHome"/> a visiting copy walks
/// to the destination gate and reports the return. Everything else (wandering, going home) stays
/// with the existing <see cref="NpcWander3D"/> / <see cref="NpcSchedule3D"/> components, which this
/// facade pauses only while it is walking. Route following uses <see cref="RouteFollower"/>, stall
/// handling uses <see cref="TravelRecoveryModel"/>, and neighbours are steered around with
/// <see cref="NpcLocalAvoidance"/>.
///
/// Unity setup:
///   1. Add to a resident villager root that already has Rigidbody, CapsuleCollider, NpcController,
///      NpcWander3D and NpcPathfinder3D; set Home Town to the scene's town id.
///   2. The scene must contain a TownTravelDirector with the same Town Id.
///   3. Keep Wall Layers / Neighbor Layers at the scene defaults (Walls / Npc).
///   4. The visitor prefab carries the same component with Home Town left blank; the director sets
///      it before activating the copy.
///
/// Runtime API: HomeTownId, NpcId, SetHomeTown.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
[DisallowMultipleComponent]
public sealed class NpcTownTravel3D : MonoBehaviour
{
    [Header("Travel")]
    [Tooltip("Stable home town id. Matches the TownTravelDirector of the home scene.")]
    [SerializeField] private string homeTownId = "";

    [Header("Config (Game.Data)")]
    [SerializeField] private NpcBehaviorConfig movementConfig = new NpcBehaviorConfig();
    [SerializeField] private NpcLocalAvoidanceConfig avoidanceConfig = new NpcLocalAvoidanceConfig();
    [SerializeField] private NpcTravelRecoveryConfig recoveryConfig = new NpcTravelRecoveryConfig();

    [Header("Unity References")]
    [Tooltip("Layers that block the walk to the gate (buildings, perimeter walls).")]
    [SerializeField] private LayerMask wallLayers = 0;
    [Tooltip("Layers whose members this villager steers around while walking.")]
    [SerializeField] private LayerMask neighborLayers = 0;
    [Tooltip("Log travel walk decisions. Development only.")]
    [SerializeField] private bool logDiagnostics = false;

    private const float WaypointThreshold = 0.35f;

    private static readonly RaycastHit[] HitBuffer = new RaycastHit[16];

    private TownTravelDirector director;
    private Rigidbody body;
    private CapsuleCollider bodyCollider;
    private NpcController controller;
    private NpcPathfinder3D pathfinder;
    private NpcWander3D wanderer;
    private NpcSchedule3D schedule;
    private readonly RouteFollower route = new RouteFollower();
    private TravelRecoveryModel recovery;
    private Vector3 desiredVelocity;
    private bool walking;
    private string walkGateId;
    private bool missingGateLogged;
    private bool firstEnable = true;

    public string HomeTownId => homeTownId;
    public string NpcId => controller != null ? controller.NpcId : gameObject.name;

    /// <summary>Sets the home town (the director does this for spawned visitor copies).</summary>
    public void SetHomeTown(string townId) => homeTownId = townId;

    private void Awake()
    {
        EnsureInitialized();
    }

    private void OnEnable()
    {
        if (firstEnable)
        {
            firstEnable = false;
            return;
        }

        // Reactivated after an out-of-town visit: this villager just came home. Place it at the gate
        // it would have walked through and clear any walk left over from before it was hidden.
        HandleReturnedHome();
    }

    private void EnsureInitialized()
    {
        if (body == null) body = GetComponent<Rigidbody>();
        if (bodyCollider == null) bodyCollider = GetComponent<CapsuleCollider>();
        if (controller == null) controller = GetComponent<NpcController>();
        if (pathfinder == null) pathfinder = GetComponent<NpcPathfinder3D>();
        if (wanderer == null) wanderer = GetComponent<NpcWander3D>();
        if (schedule == null) schedule = GetComponent<NpcSchedule3D>();
        if (recovery == null)
            recovery = new TravelRecoveryModel(recoveryConfig.StallTimeout, recoveryConfig.MaxRepaths);

        if (body != null)
        {
            bool enemy = controller != null && controller.NpcType == NpcType.Enemy;
            if (!enemy && !body.isKinematic)
                body.isKinematic = true;
            body.useGravity = false;
        }

        if (director == null)
            director = ResolveDirector();

        // Only villagers that actually live here are tracked as locals; spawned visitor copies are
        // owned by the director's visitor list.
        if (director != null && Same(homeTownId, director.TownId))
            director.RegisterLocal(this);
    }

    private TownTravelDirector ResolveDirector()
    {
        TownTravelDirector[] directors = FindObjectsByType<TownTravelDirector>(FindObjectsInactive.Include);
        for (int i = 0; i < directors.Length; i++)
        {
            if (directors[i].gameObject.scene == gameObject.scene)
                return directors[i];
        }

        return directors.Length > 0 ? directors[0] : null;
    }

    private void Update()
    {
        EnsureInitialized();

        TownVisitService service = director != null ? director.Service : null;
        if (service == null || !service.TryGet(NpcId, out TownVisitState state))
            return;

        bool walkOut = state.Phase == TownVisitPhase.WalkingToPortal && state.IsInTown(homeTownId);
        bool walkBack = state.Phase == TownVisitPhase.WalkingHome && !state.IsInTown(homeTownId);

        if (walkOut || walkBack)
        {
            string from = walkOut ? homeTownId : state.CurrentTownId;
            string to = walkOut ? state.DestinationTownId : homeTownId;
            TickWalk(state, from, to, walkOut);
        }
        else if (walking)
        {
            StopWalking(restoreDrivers: true);
        }
    }

    // Walks to the gate leading from 'from' to 'to' and, on arrival, reports the outcome to Core.
    private void TickWalk(TownVisitState state, string from, string to, bool walkOut)
    {
        if (director == null || !director.TryGetGateExit(from, to, out Vector3 gate))
        {
            if (!missingGateLogged)
            {
                missingGateLogged = true;
                Debug.LogWarning(
                    $"[NpcTownTravel3D] No gate '{TownTravelDirector.GateId(from, to)}' for '{NpcId}'; " +
                    "completing the trip without the walk.", this);
            }

            // Never deadlock on a misconfigured scene: finish the logical journey immediately.
            CompleteWalk(walkOut);
            return;
        }

        string gateId = TownTravelDirector.GateId(from, to);
        if (!walking || walkGateId != gateId)
            StartWalk(gate, gateId);

        Vector3 position = transform.position;
        Vector3 toGate = gate - position;
        toGate.y = 0f;
        float enterRadius = director.Config != null ? director.Config.GateArrivalRadius : 1.4f;
        if (toGate.sqrMagnitude <= enterRadius * enterRadius)
        {
            CompleteWalk(walkOut);
            return;
        }

        if (!route.HasRoute)
        {
            if (!BuildRoute(gate))
            {
                LogDiagnostic("no route to gate; completing the trip");
                CompleteWalk(walkOut);
                return;
            }
        }

        bool atWaypoint = route.Advance(position.x, position.z, WaypointThreshold) > 0;
        if (!route.TryCurrent(out float waypointX, out float waypointZ))
        {
            CompleteWalk(walkOut);
            return;
        }

        Vector3 delta = new Vector3(waypointX, position.y, waypointZ) - position;
        delta.y = 0f;
        float distanceToWaypoint = delta.magnitude;
        Vector3 direction = distanceToWaypoint > 0.0001f ? delta / distanceToWaypoint : Vector3.zero;

        Vector3 separation = NpcLocalAvoidance.Compute(
            position, body, bodyCollider, neighborLayers, avoidanceConfig.NeighborSeparation, StableSeed());
        direction = NpcLocalAvoidance.Steer(direction, separation, avoidanceConfig.NeighborSteerStrength);

        if (HitsWall(direction, distanceToWaypoint))
            HaltBody();
        else
            Drive(direction * movementConfig.MoveSpeed);

        TravelRecoveryDecision decision =
            recovery.Evaluate(position.x, position.z, Time.deltaTime, atWaypoint);

        if (decision == TravelRecoveryDecision.Repath)
        {
            LogDiagnostic("stalled; recomputing the gate route");
            if (!BuildRoute(gate))
            {
                LogDiagnostic("repath failed; completing the trip");
                CompleteWalk(walkOut);
            }
        }
        else if (decision == TravelRecoveryDecision.Abandon)
        {
            LogDiagnostic("stalled at the gate; completing the trip");
            CompleteWalk(walkOut);
        }
    }

    private void StartWalk(Vector3 gate, string gateId)
    {
        walking = true;
        walkGateId = gateId;
        route.Clear();
        HaltBody();
        SyncDrivers(active: false);
        recovery.Reset(transform.position.x, transform.position.z);
        BuildRoute(gate);
    }

    // Hands the arrival over to Core and stops driving. Outbound villagers are hidden by the
    // director on its next reconcile; returning visitors are destroyed by it.
    private void CompleteWalk(bool walkOut)
    {
        TownVisitService service = director != null ? director.Service : null;
        if (service != null && director.Config != null)
        {
            if (walkOut)
                service.ReportDeparted(NpcId, director.Config);
            else
                service.ReportArrivedHome(NpcId, director.Config);
        }

        StopWalking(restoreDrivers: !walkOut);
    }

    private void StopWalking(bool restoreDrivers)
    {
        walking = false;
        walkGateId = null;
        route.Clear();
        HaltBody();
        if (restoreDrivers)
            SyncDrivers(active: true);
    }

    private void SyncDrivers(bool active)
    {
        if (wanderer != null)
            wanderer.enabled = active;
        if (schedule != null)
            schedule.enabled = active;

        if (!active)
            HaltBody();
    }

    private void HandleReturnedHome()
    {
        walking = false;
        walkGateId = null;
        route.Clear();

        if (director == null)
            director = ResolveDirector();

        TownVisitService service = director != null ? director.Service : null;
        if (director != null && service != null && service.TryGet(NpcId, out TownVisitState state) &&
            state.IsInTown(homeTownId) && !string.IsNullOrWhiteSpace(state.LastDestinationTownId) &&
            director.TryGetVisitorSpawn(homeTownId, state.LastDestinationTownId, out Vector3 arrival))
        {
            TeleportTo(arrival);
        }

        SyncDrivers(active: true);
    }

    private void TeleportTo(Vector3 position)
    {
        transform.position = position;
        if (body != null)
        {
            body.position = position;
            body.linearVelocity = Vector3.zero;
        }

        desiredVelocity = Vector3.zero;

        GameSession session = GameSessionHost.Session;
        session?.NpcStates.MoveToCell(
            NpcId, Mathf.FloorToInt(position.x), Mathf.FloorToInt(position.z));
    }

    private bool BuildRoute(Vector3 gate)
    {
        if (pathfinder == null)
        {
            route.SetRoute(new List<PathPoint> { new PathPoint(gate.x, gate.z) });
            return true;
        }

        List<Vector3> found = pathfinder.FindPath(transform.position, gate);
        if (found == null || found.Count == 0)
        {
            route.Clear();
            return false;
        }

        route.SetRoute(NpcRoute.FromXZ(found));
        return true;
    }

    // Mirrors NpcWander3D/NpcSchedule3D: kinematic villagers are swept in FixedUpdate.
    private void Drive(Vector3 velocity)
    {
        if (body == null)
            return;

        if (body.isKinematic)
            desiredVelocity = velocity;
        else
            body.linearVelocity = velocity;
    }

    private void HaltBody()
    {
        if (body == null)
            return;

        if (body.isKinematic)
            desiredVelocity = Vector3.zero;
        else
            body.linearVelocity = Vector3.zero;
    }

    private void FixedUpdate()
    {
        if (body != null && body.isKinematic)
            body.MovePosition(body.position + desiredVelocity * Time.fixedDeltaTime);
    }

    private bool HitsWall(Vector3 direction, float distance)
    {
        if (pathfinder == null || distance <= 0f)
            return false;

        float radius = bodyCollider != null ? bodyCollider.radius : 0.3f;
        float centerY = bodyCollider != null ? bodyCollider.center.y : 0.7f;
        Vector3 origin = body.position + Vector3.up * centerY + direction * 0.05f;

        int count = Physics.SphereCastNonAlloc(
            origin, radius, direction, HitBuffer, distance,
            pathfinder.ObstacleMask, QueryTriggerInteraction.Ignore);

        for (int i = 0; i < count; i++)
        {
            Collider hit = HitBuffer[i].collider;
            if (hit != null && hit != bodyCollider && !hit.isTrigger)
                return true;
        }

        return false;
    }

    private int StableSeed() => gameObject.name.GetHashCode();

    private void LogDiagnostic(string message)
    {
        if (!logDiagnostics)
            return;

        Debug.Log($"[NpcTownTravel3D] '{name}' {message}. walking={walking} pos={transform.position}", this);
    }

    private static bool Same(string a, string b) =>
        string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase);
}
