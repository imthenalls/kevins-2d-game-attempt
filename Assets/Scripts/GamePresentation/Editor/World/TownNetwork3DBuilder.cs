using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Game.Core;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// <summary>
/// Builds the three-town network: the two new 3D planar-isometric town scenes (Harbor and Meadow)
/// in the same style as <see cref="Town3DSceneBuilder"/>, the shared visitor prefab, and the
/// inter-town patch for the existing Town scene (gate portals, Town Travel Director, and
/// NpcTownTravel3D on each resident).
///
/// Layouts are spec-driven so both new towns share one builder; geometry, materials, portal visuals
/// and the player rig reuse the Town builder's helpers.
///
/// Unity setup:
///   1. Use Tools &gt; Worlds &gt; Town Network &gt; Build Three-Town Network on a clean editor
///      (it saves open scenes, then creates Harbor and Meadow and patches Town).
///   2. Scenes are added to Build Settings automatically; also register them in
///      Assets/Tests/PlayMode/SceneUiCameraPlayModeTests.cs and Tools/verify-smoke.ps1.
///
/// Runtime API: none; this class runs only in the Unity Editor. A request file at
/// Temp/three-town-network.request triggers the same build for headless automation.
/// </summary>
public static class TownNetwork3DBuilder
{
    public const string TownScenePath = "Assets/Scenes/Town.unity";
    public const string HarborScenePath = "Assets/Scenes/Harbor.unity";
    public const string MeadowScenePath = "Assets/Scenes/Meadow.unity";
    public const string VisitorPrefabPath = "Assets/Prefabs/TownVisitor.prefab";

    private const string MaterialsDir = "Assets/Materials/Town3D";
    private const string SquareSpritePath =
        "Packages/com.unity.2d.sprite/Editor/ObjectMenuCreation/DefaultAssets/Textures/Square.png";
    private const string RequestPath = "Temp/three-town-network.request";
    private const string ResultPath = "Temp/three-town-network.result";
    private const float BuildingHeight = 3f;
    private const float WallHeight = 1f;

    private static Sprite square;
    private static Scene scene;

    /// <summary>Description of one generated town scene and its contents.</summary>
    private sealed class TownSpec
    {
        public string ScenePath;
        public string TownId;
        public int Width = 40;
        public int Height = 30;
        public int VerticalRoadX = 18;
        public int HorizontalRoadZ = 14;
        public Color Ground;
        public Color Street;
        public Color Plaza;
        public Color Accent;
        public List<(int x, int z, int w, int d)> AccentRects = new();
        public List<(int x, int z, int w, int d)> FieldRects = new();
        public List<(int x, int z, int w, int d)> PlazaRects = new();
        public List<(int x, int z, int w, int d)> Buildings = new();
        public List<Vector2Int> NpcSpawns = new();
        public string[] NpcNames;
        public string[] NpcDialogues;
        public Color[] NpcColors;
        public Vector2Int PlayerSpawn;
        public Vector2Int GateToTown;
        public Vector2Int GateToThird;
        public Vector2Int? Lighthouse;
    }

    private static readonly TownSpec Harbor = new TownSpec
    {
        ScenePath = HarborScenePath,
        TownId = "Harbor",
        Ground = new Color(0.78f, 0.72f, 0.52f),
        Street = new Color(0.38f, 0.32f, 0.27f),
        Plaza = new Color(0.28f, 0.58f, 0.60f),
        Accent = new Color(0.20f, 0.45f, 0.75f),
        AccentRects = { (0, 0, 40, 5), (35, 0, 5, 30) },
        PlazaRects = { (26, 17, 4, 3) },
        Buildings =
        {
            (4, 20, 4, 3), (12, 20, 4, 3), (22, 20, 4, 3),
            (4, 8, 4, 3), (12, 8, 4, 3), (22, 8, 4, 3),
        },
        NpcSpawns = { new Vector2Int(19, 26), new Vector2Int(21, 12), new Vector2Int(10, 15),
                      new Vector2Int(25, 15), new Vector2Int(8, 12), new Vector2Int(27, 26) },
        NpcNames = new[] { "Brine", "Coral", "Finn", "Maris", "Tide", "Gull" },
        NpcDialogues = new[] { "town_villager_a", "town_villager_b", "town_villager_a",
                               "town_villager_b", "town_villager_a", "town_villager_b" },
        NpcColors = new[]
        {
            new Color(0.30f, 0.75f, 0.80f), new Color(0.95f, 0.45f, 0.55f),
            new Color(0.55f, 0.80f, 0.95f), new Color(0.30f, 0.60f, 0.75f),
            new Color(0.45f, 0.85f, 0.65f), new Color(0.90f, 0.85f, 0.60f),
        },
        PlayerSpawn = new Vector2Int(19, 12),
        GateToTown = new Vector2Int(19, 24),
        GateToThird = new Vector2Int(33, 15),
        Lighthouse = new Vector2Int(33, 6),
    };

    private static readonly TownSpec Meadow = new TownSpec
    {
        ScenePath = MeadowScenePath,
        TownId = "Meadow",
        Ground = new Color(0.42f, 0.70f, 0.32f),
        Street = new Color(0.58f, 0.46f, 0.28f),
        Plaza = new Color(0.66f, 0.56f, 0.30f),
        Accent = new Color(0.85f, 0.76f, 0.36f),
        AccentRects = { },
        FieldRects = { (4, 25, 5, 4), (30, 25, 5, 4), (4, 5, 5, 4) },
        PlazaRects = { (26, 17, 4, 3) },
        Buildings =
        {
            (9, 8, 8, 5), (4, 22, 4, 3), (12, 22, 4, 3),
            (22, 22, 4, 3), (4, 10, 4, 3), (24, 10, 4, 3),
        },
        NpcSpawns = { new Vector2Int(19, 26), new Vector2Int(10, 15), new Vector2Int(25, 15),
                      new Vector2Int(6, 15), new Vector2Int(31, 15), new Vector2Int(19, 8) },
        NpcNames = new[] { "Clover", "Barley", "Fern", "Hazel", "Wheat", "Poppy" },
        NpcDialogues = new[] { "town_villager_a", "town_villager_b", "town_villager_a",
                               "town_villager_b", "town_villager_a", "town_villager_b" },
        NpcColors = new[]
        {
            new Color(0.55f, 0.85f, 0.40f), new Color(0.90f, 0.78f, 0.35f),
            new Color(0.35f, 0.65f, 0.30f), new Color(0.80f, 0.55f, 0.30f),
            new Color(0.95f, 0.85f, 0.45f), new Color(0.90f, 0.40f, 0.35f),
        },
        PlayerSpawn = new Vector2Int(19, 12),
        GateToTown = new Vector2Int(19, 24),
        GateToThird = new Vector2Int(19, 5),
    };

    // ── Automation entry points ───────────────────────────────────────────────

    [InitializeOnLoadMethod]
    private static void Initialize() => EditorApplication.update += ProcessRequest;

    private static void ProcessRequest()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode || !File.Exists(RequestPath))
        {
            return;
        }

        File.Delete(RequestPath);
        try
        {
            BuildAll();
            File.WriteAllText(ResultPath, "PASS: Harbor + Meadow built and Town patched.");
        }
        catch (Exception exception)
        {
            File.WriteAllText(ResultPath, exception.ToString());
            Debug.LogException(exception);
        }
    }

    [MenuItem("Tools/Worlds/Town Network/Build Three-Town Network", priority = 30)]
    public static void BuildAll()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Exit Play Mode first.");

        square = AssetDatabase.LoadAssetAtPath<Sprite>(SquareSpritePath);
        if (square == null)
            throw new InvalidOperationException("Square sprite not found: " + SquareSpritePath);

        Directory.CreateDirectory(MaterialsDir);
        EditorSceneManager.SaveOpenScenes();

        List<VillagerProfile> profiles = CollectTownProfiles();
        profiles.AddRange(ProfilesFor(Harbor));
        profiles.AddRange(ProfilesFor(Meadow));

        BuildVisitorPrefab();
        AssetDatabase.SaveAssets();

        BuildTownScene(Harbor, profiles);
        BuildTownScene(Meadow, profiles);
        PatchTownScene(profiles);

        AssetDatabase.SaveAssets();

        var report = new StringBuilder();
        report.AppendLine("Three-town network built.");
        report.AppendLine("scenes: " + HarborScenePath + ", " + MeadowScenePath + " (+ Town patched)");
        report.AppendLine("villager profiles: " + profiles.Count);
        report.AppendLine("visitor prefab: " + VisitorPrefabPath);
        File.WriteAllText("Temp/three-town-network-build.txt", report.ToString());
        Debug.Log("[TownNetwork] " + report);

        EditorApplication.delayCall += Isometric3DSceneView.Focus;
    }

    [MenuItem("Tools/Worlds/Town Network/Patch Existing Town", priority = 31)]
    public static void PatchTownOnly()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Exit Play Mode first.");

        square = AssetDatabase.LoadAssetAtPath<Sprite>(SquareSpritePath);
        if (square == null)
            throw new InvalidOperationException("Square sprite not found: " + SquareSpritePath);

        List<VillagerProfile> profiles = CollectTownProfiles();
        profiles.AddRange(ProfilesFor(Harbor));
        profiles.AddRange(ProfilesFor(Meadow));
        PatchTownScene(profiles);
        AssetDatabase.SaveAssets();
        Debug.Log("[TownNetwork] Town scene patched for inter-town travel.");
    }

    [MenuItem("Tools/Worlds/Town Network/Rebuild Visitor Prefab", priority = 32)]
    public static void RebuildVisitorPrefabOnly()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Exit Play Mode first.");

        square = AssetDatabase.LoadAssetAtPath<Sprite>(SquareSpritePath);
        if (square == null)
            throw new InvalidOperationException("Square sprite not found: " + SquareSpritePath);

        BuildVisitorPrefab();
        AssetDatabase.SaveAssets();
        Debug.Log("[TownNetwork] Visitor prefab rebuilt: " + VisitorPrefabPath);
    }

    // ── Scene building ────────────────────────────────────────────────────────

    private static void BuildTownScene(TownSpec spec, List<VillagerProfile> profiles)
    {
        scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        Town3DSceneBuilder.ConfigurePlaceholderLighting();

        var identity = new GameObject(spec.TownId + " Scene Identity");
        identity.AddComponent<WorldSceneIdentity>();
        Town3DSceneBuilder.SetEnumField(
            identity.GetComponent<WorldSceneIdentity>(), "world", (int)WorldLayer.WorldA);
        identity.AddComponent<Isometric3DScene>();

        BuildGround(spec);
        BuildRoads(spec);
        BuildDecor(spec);
        BuildInteriorGround(spec);
        Dictionary<int, Transform> approaches = BuildBuildingsAndRooms(spec);
        BuildPerimeterWalls(spec);
        BuildVillagers(spec, approaches);
        BuildGates(spec);
        BuildCamera(spec);
        BuildSun();

        var spawn = new GameObject("Player Spawn");
        spawn.AddComponent<PlayerSpawnPoint>();
        spawn.transform.position = CellToWorld(spec.PlayerSpawn.x, spec.PlayerSpawn.y);
        BuildPlayer(spawn.transform.position);

        var director = new GameObject("Town Travel Director");
        var travel = director.AddComponent<TownTravelDirector>();
        Town3DSceneBuilder.SetStringField(travel, "townId", spec.TownId);
        Town3DSceneBuilder.SetObjectField(
            travel, "visitorPrefab", AssetDatabase.LoadAssetAtPath<GameObject>(VisitorPrefabPath));
        SetProfilesField(travel, "villagerProfiles", profiles);

        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene, spec.ScenePath);
        Town3DSceneBuilder.AddToBuildSettings(spec.ScenePath);
        Debug.Log("[TownNetwork] Built " + spec.ScenePath);
    }

    private static void BuildGround(TownSpec spec)
    {
        var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.name = "Ground";
        ground.transform.position = new Vector3(spec.Width * 0.5f, 0f, spec.Height * 0.5f);
        ground.transform.localScale = new Vector3(spec.Width / 10f, 1f, spec.Height / 10f);
        ground.GetComponent<MeshRenderer>().sharedMaterial =
            Town3DSceneBuilder.EnsureMaterial(
                spec.TownId + "Ground", spec.Ground, unlit: true);
    }

    private static void BuildRoads(TownSpec spec)
    {
        var cells = new HashSet<Vector2Int>();
        for (int cx = spec.VerticalRoadX; cx <= spec.VerticalRoadX + 2; cx++)
            for (int cz = 0; cz < spec.Height; cz++) cells.Add(new Vector2Int(cx, cz));
        for (int cz = spec.HorizontalRoadZ; cz <= spec.HorizontalRoadZ + 2; cz++)
            for (int cx = 0; cx < spec.Width; cx++) cells.Add(new Vector2Int(cx, cz));

        Town3DSceneBuilder.CreateCellMesh(
            spec.TownId + "Roads", cells, 0.03f,
            Town3DSceneBuilder.EnsureMaterial(spec.TownId + "Street", spec.Street, unlit: true));
    }

    private static void BuildDecor(TownSpec spec)
    {
        if (spec.AccentRects.Count > 0)
        {
            Town3DSceneBuilder.CreateCellMesh(
                spec.TownId + "Accent", CellsFrom(spec.AccentRects), 0.015f,
                Town3DSceneBuilder.EnsureMaterial(spec.TownId + "Accent", spec.Accent, unlit: true));
        }

        if (spec.FieldRects.Count > 0)
        {
            Town3DSceneBuilder.CreateCellMesh(
                spec.TownId + "Fields", CellsFrom(spec.FieldRects), 0.02f,
                Town3DSceneBuilder.EnsureMaterial(spec.TownId + "Field", spec.Accent, unlit: true));
        }

        if (spec.PlazaRects.Count > 0)
        {
            Town3DSceneBuilder.CreateCellMesh(
                spec.TownId + "Plaza", CellsFrom(spec.PlazaRects), 0.04f,
                Town3DSceneBuilder.EnsureMaterial(spec.TownId + "Plaza", spec.Plaza, unlit: true));
        }

        if (spec.Lighthouse.HasValue)
        {
            int wallsLayer = Mathf.Max(0, LayerMask.NameToLayer("Walls"));
            var lighthouse = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            lighthouse.name = "Lighthouse";
            lighthouse.layer = wallsLayer;
            Vector3 center = CellToWorld(spec.Lighthouse.Value.x, spec.Lighthouse.Value.y);
            lighthouse.transform.position = new Vector3(center.x, 4.5f, center.z);
            lighthouse.transform.localScale = new Vector3(4.2f, 4.5f, 4.2f);
            lighthouse.GetComponent<MeshRenderer>().sharedMaterial =
                Town3DSceneBuilder.EnsureMaterial(
                    spec.TownId + "Lighthouse", new Color(0.92f, 0.92f, 0.90f), unlit: false);
        }
    }

    private static void BuildInteriorGround(TownSpec spec)
    {
        var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.name = "Interior Ground";
        ground.transform.position = new Vector3(spec.Width * 0.5f, -0.02f, -20f);
        ground.transform.localScale = new Vector3(spec.Width / 10f, 1f, 5f);
        ground.GetComponent<MeshRenderer>().sharedMaterial =
            Town3DSceneBuilder.EnsureMaterial(
                spec.TownId + "InteriorGround", new Color(0.20f, 0.24f, 0.20f), unlit: true);
    }

    // One solid building per spec entry, each with a front (-Z) door leading to a room south of town.
    private static Dictionary<int, Transform> BuildBuildingsAndRooms(TownSpec spec)
    {
        int wallsLayer = Mathf.Max(0, LayerMask.NameToLayer("Walls"));
        Material body = Town3DSceneBuilder.EnsureMaterial(
            spec.TownId + "Building", new Color(0.69f, 0.75f, 0.77f), unlit: false);
        Material floor = Town3DSceneBuilder.EnsureMaterial(
            spec.TownId + "RoomFloor", new Color(0.58f, 0.52f, 0.42f), unlit: true);
        Material wall = Town3DSceneBuilder.EnsureMaterial(
            "Wall", new Color(0.35f, 0.29f, 0.24f), unlit: false);

        var root = new GameObject("Buildings");
        var roomRoot = new GameObject("Interiors");
        var approaches = new Dictionary<int, Transform>();

        for (int i = 0; i < spec.Buildings.Count; i++)
        {
            var b = spec.Buildings[i];
            float centerX = b.x + b.w * 0.5f;
            float centerZ = b.z + b.d * 0.5f;
            string prefix = spec.TownId.ToLowerInvariant();

            var building = new GameObject(spec.TownId + " Building_" + b.x + "_" + b.z);
            building.transform.SetParent(root.transform, false);
            building.transform.position = new Vector3(centerX, 0f, centerZ);

            GameObject solid = GameObject.CreatePrimitive(PrimitiveType.Cube);
            solid.name = "Body";
            solid.layer = wallsLayer;
            solid.transform.SetParent(building.transform, false);
            solid.transform.localPosition = new Vector3(0f, BuildingHeight * 0.5f, 0f);
            solid.transform.localScale = new Vector3(b.w, BuildingHeight, b.d);
            solid.GetComponent<MeshRenderer>().sharedMaterial = body;

            int doorCellX = b.x + b.w / 2;
            float doorX = doorCellX + 0.5f;
            float doorZ = b.z - 0.25f;

            var door = new GameObject("Door");
            door.transform.SetParent(building.transform, false);
            door.transform.localPosition = new Vector3(doorX - centerX, 0f, doorZ - centerZ);

            var doorCollider = door.AddComponent<BoxCollider>();
            doorCollider.isTrigger = true;
            doorCollider.size = new Vector3(1.4f, 1.8f, 1.3f);
            doorCollider.center = new Vector3(0f, 0.9f, 0f);

            var portal = door.AddComponent<PortalTrigger3D>();
            Town3DSceneBuilder.SetStringField(portal, "portalId", prefix + "_door_" + b.x + "_" + b.z);
            Town3DSceneBuilder.SetStringField(
                portal, "destinationPortalId", prefix + "_int_" + b.x + "_" + b.z);

            var approach = new GameObject("Approach");
            approach.transform.SetParent(door.transform, false);
            approach.transform.localPosition = new Vector3(0f, 0f, -1f);
            Town3DSceneBuilder.SetObjectField(portal, "exitPoint", approach.transform);
            approaches[i] = approach.transform;

            var doorVisual = new GameObject("DoorVisual");
            doorVisual.transform.SetParent(door.transform, false);
            doorVisual.transform.localPosition = new Vector3(0f, 0.65f, 0.23f);
            doorVisual.transform.localRotation = Quaternion.identity;
            doorVisual.transform.localScale = new Vector3(0.7f, 1.3f, 1f);
            var doorRenderer = doorVisual.AddComponent<SpriteRenderer>();
            doorRenderer.sprite = square;
            doorRenderer.color = new Color(1.00f, 0.41f, 0.71f);
            doorRenderer.sortingOrder = 60;

            BuildRoom(spec, roomRoot.transform, wallsLayer, floor, wall, b, i);
        }

        return approaches;
    }

    // Rooms are laid out in a 3x2 grid south of town so they never overlap.
    private static readonly (int w, int d)[] RoomSizes =
    {
        (8, 6), (6, 5), (7, 5), (6, 4), (9, 6), (5, 5),
    };

    private static void BuildRoom(
        TownSpec spec,
        Transform parent,
        int wallsLayer,
        Material floor,
        Material wall,
        (int x, int z, int w, int d) building,
        int index)
    {
        (int w, int d) size = RoomSizes[index % RoomSizes.Length];
        int col = index % 3;
        int row = index / 3;
        int roomX = 1 + col * 13;
        int roomZ = -8 - row * 8;
        string prefix = spec.TownId.ToLowerInvariant();

        var cells = new HashSet<Vector2Int>();
        for (int x = roomX; x < roomX + size.w; x++)
            for (int z = roomZ; z < roomZ + size.d; z++)
                cells.Add(new Vector2Int(x, z));

        string roomName = spec.TownId + " Room_" + building.x + "_" + building.z;
        var room = new GameObject(roomName);
        room.transform.SetParent(parent, false);

        Town3DSceneBuilder.CreateCellMesh(spec.TownId + "RoomFloor" + index, cells, 0.03f, floor, room.transform);
        Town3DSceneBuilder.BuildRoomWalls(room.transform, cells, wallsLayer, wall);

        // Room door on the north wall, matching Town's room-door convention.
        float centerX = roomX + size.w * 0.5f;
        float northWallZ = roomZ + size.d;
        var door = new GameObject("Room Door");
        door.transform.SetParent(room.transform, false);
        door.transform.position = new Vector3(centerX, 0f, northWallZ - 0.6f);

        var collider = door.AddComponent<BoxCollider>();
        collider.isTrigger = true;
        collider.size = new Vector3(1.4f, 1.8f, 1.2f);
        collider.center = new Vector3(0f, 0.8f, 0f);

        var portal = door.AddComponent<PortalTrigger3D>();
        Town3DSceneBuilder.SetStringField(portal, "portalId", prefix + "_int_" + building.x + "_" + building.z);
        Town3DSceneBuilder.SetStringField(
            portal, "destinationPortalId", prefix + "_door_" + building.x + "_" + building.z);

        var exit = new GameObject("ExitPoint");
        exit.transform.SetParent(door.transform, false);
        exit.transform.position = new Vector3(centerX, 0f, northWallZ - 2.6f);
        Town3DSceneBuilder.SetObjectField(portal, "exitPoint", exit.transform);
    }

    private static void BuildPerimeterWalls(TownSpec spec)
    {
        var root = new GameObject("Perimeter Walls");
        int wallsLayer = Mathf.Max(0, LayerMask.NameToLayer("Walls"));
        Material wall = Town3DSceneBuilder.EnsureMaterial("Wall", new Color(0.35f, 0.29f, 0.24f), unlit: false);

        Town3DSceneBuilder.AddWall(root.transform, wallsLayer, wall,
            new Vector3(-0.5f, WallHeight * 0.5f, spec.Height * 0.5f),
            new Vector3(1f, WallHeight, spec.Height + 2f));
        Town3DSceneBuilder.AddWall(root.transform, wallsLayer, wall,
            new Vector3(spec.Width + 0.5f, WallHeight * 0.5f, spec.Height * 0.5f),
            new Vector3(1f, WallHeight, spec.Height + 2f));
        Town3DSceneBuilder.AddWall(root.transform, wallsLayer, wall,
            new Vector3(spec.Width * 0.5f, WallHeight * 0.5f, -0.5f),
            new Vector3(spec.Width + 2f, WallHeight, 1f));
        Town3DSceneBuilder.AddWall(root.transform, wallsLayer, wall,
            new Vector3(spec.Width * 0.5f, WallHeight * 0.5f, spec.Height + 0.5f),
            new Vector3(spec.Width + 2f, WallHeight, 1f));
    }

    private static void BuildVillagers(TownSpec spec, Dictionary<int, Transform> approaches)
    {
        int npcLayer = Mathf.Max(0, LayerMask.NameToLayer("Npc"));
        int wallMask = 1 << Mathf.Max(0, LayerMask.NameToLayer("Walls"));
        string prefix = spec.TownId.ToLowerInvariant();

        var root = new GameObject(spec.TownId + " NPCs");

        for (int i = 0; i < spec.NpcNames.Length; i++)
        {
            var npc = new GameObject(spec.TownId + " NPC " + (i + 1));
            npc.layer = npcLayer;
            npc.transform.SetParent(root.transform, false);
            npc.transform.position = CellToWorld(spec.NpcSpawns[i].x, spec.NpcSpawns[i].y);

            npc.AddComponent<Rigidbody>();
            var collider = npc.AddComponent<CapsuleCollider>();
            collider.height = 1.4f;
            collider.radius = 0.35f;
            collider.center = new Vector3(0f, 0.7f, 0f);

            var controller = npc.AddComponent<NpcController>();
            Town3DSceneBuilder.SetStringField(controller, "npcId", prefix + "_npc_" + (i + 1));
            Town3DSceneBuilder.SetStringField(controller, "displayName", spec.NpcNames[i]);
            Town3DSceneBuilder.SetNestedFloat(controller, "config", "InteractionRange", 2.5f);

            var dialogue = npc.AddComponent<NpcDialogue>();
            Town3DSceneBuilder.SetStringField(dialogue, "dialogueId", spec.NpcDialogues[i]);
            npc.AddComponent<NpcStateView>();

            var wanderer = npc.AddComponent<NpcWander3D>();
            Town3DSceneBuilder.SetLayerMaskField(wanderer, "wallLayers", wallMask);
            Town3DSceneBuilder.SetLayerMaskField(wanderer, "neighborLayers", 1 << npcLayer);
            Town3DSceneBuilder.SetNestedFloat(wanderer, "wanderConfig", "WanderRadius", 8f);
            Town3DSceneBuilder.SetNestedFloat(wanderer, "behaviorConfig", "MoveSpeed", 1.6f);

            var pathfinder = npc.AddComponent<NpcPathfinder3D>();
            Town3DSceneBuilder.SetLayerMaskField(pathfinder, "obstacleLayers", wallMask);
            Town3DSceneBuilder.SetBoolField(pathfinder, "requireWalkableGoal", true);

            var b = spec.Buildings[i % spec.Buildings.Count];
            var schedule = npc.AddComponent<NpcSchedule3D>();
            Town3DSceneBuilder.SetStringField(schedule, "homeDoorPortalId", prefix + "_door_" + b.x + "_" + b.z);
            Town3DSceneBuilder.SetStringField(schedule, "homeInteriorPortalId", prefix + "_int_" + b.x + "_" + b.z);
            // New-town homes are unlocked: the empty key id keeps the door open for everyone.
            Town3DSceneBuilder.SetStringField(schedule, "homeKeyId", string.Empty);
            Town3DSceneBuilder.SetNestedFloat(schedule, "movementConfig", "MoveSpeed", 1.8f);
            Town3DSceneBuilder.SetLayerMaskField(schedule, "neighborLayers", 1 << npcLayer);
            if (approaches.TryGetValue(i % spec.Buildings.Count, out Transform approach))
                Town3DSceneBuilder.SetObjectField(schedule, "homeEntrance", approach);

            var travel = npc.AddComponent<NpcTownTravel3D>();
            Town3DSceneBuilder.SetStringField(travel, "homeTownId", spec.TownId);
            Town3DSceneBuilder.SetLayerMaskField(travel, "wallLayers", wallMask);
            Town3DSceneBuilder.SetLayerMaskField(travel, "neighborLayers", 1 << npcLayer);

            var visual = new GameObject("NpcVisual");
            visual.transform.SetParent(npc.transform, false);
            visual.transform.localPosition = new Vector3(0f, 0.7f, 0f);
            visual.transform.localScale = Vector3.one * 0.8f;
            var renderer = visual.AddComponent<SpriteRenderer>();
            renderer.sprite = square;
            renderer.color = spec.NpcColors[i % spec.NpcColors.Length];
            renderer.sortingOrder = 50;
            visual.AddComponent<BillboardSprite>();
        }
    }

    private static void BuildGates(TownSpec spec)
    {
        var root = new GameObject("Travel Gates");
        BuildGate(
            root.transform, spec, "Town", TownScenePath, spec.GateToTown,
            new Color(0.45f, 1f, 0.55f));
        string third = spec.TownId == "Harbor" ? "Meadow" : "Harbor";
        BuildGate(
            root.transform, spec, third, spec.TownId == "Harbor" ? MeadowScenePath : HarborScenePath, spec.GateToThird,
            new Color(0.35f, 0.65f, 1f));
    }

    private static void BuildGate(Transform root, TownSpec spec, string otherTown, string otherScenePath, Vector2Int cell, Color color)
    {
        var portalObject = new GameObject("Gate to " + otherTown);
        portalObject.transform.SetParent(root, false);
        portalObject.transform.position = CellToWorld(cell.x, cell.y);

        var collider = portalObject.AddComponent<BoxCollider>();
        collider.isTrigger = true;
        collider.size = new Vector3(1.6f, 2f, 1.6f);
        collider.center = new Vector3(0f, 1f, 0f);

        var visual = new GameObject("PortalVisual");
        visual.transform.SetParent(portalObject.transform, false);
        visual.transform.localPosition = new Vector3(0f, 1f, 0f);
        visual.transform.localScale = new Vector3(1.1f, 1.1f, 1f);
        var renderer = visual.AddComponent<SpriteRenderer>();
        renderer.sprite = square;
        renderer.color = color;
        renderer.sortingOrder = 50;
        visual.AddComponent<BillboardSprite>();

        var exitPoint = new GameObject("ExitPoint").transform;
        exitPoint.SetParent(portalObject.transform, false);
        exitPoint.localPosition = new Vector3(0f, 0f, -1f);

        var portal = portalObject.AddComponent<PortalTrigger3D>();
        Town3DSceneBuilder.SetStringField(portal, "portalId", TownTravelDirector.GateId(spec.TownId, otherTown));
        Town3DSceneBuilder.SetStringField(portal, "destinationScene", SceneNameOf(otherScenePath));
        Town3DSceneBuilder.SetStringField(
            portal, "destinationPortalId", TownTravelDirector.GateId(otherTown, spec.TownId));
        Town3DSceneBuilder.SetObjectField(portal, "exitPoint", exitPoint);

        // Distinct but stable pad material per town, so the visuals never share one colour.
        Town3DSceneBuilder.BuildPortalFloorPad(
            portalObject.transform, spec.TownId + "GatePad" + otherTown, color);
    }

    private static void BuildCamera(TownSpec spec)
    {
        var go = new GameObject(spec.TownId + " Camera", typeof(Camera));
        go.tag = "MainCamera";
        Camera camera = go.GetComponent<Camera>();
        camera.orthographic = true;
        camera.orthographicSize = 9f;
        camera.backgroundColor = new Color(0.02f, 0.03f, 0.05f);
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.transform.position = new Vector3(-10f, 24f, -10f);
        camera.transform.rotation = Quaternion.Euler(30f, 45f, 0f);

        UniversalRendererData data = Isometric3DRendererSetup.Ensure();
        int index = Isometric3DRendererSetup.IndexOf(data);
        if (index >= 0)
        {
            UniversalAdditionalCameraData cameraData = go.GetComponent<UniversalAdditionalCameraData>();
            if (cameraData == null)
                cameraData = go.AddComponent<UniversalAdditionalCameraData>();
            cameraData.SetRenderer(index);
        }
    }

    private static void BuildSun()
    {
        var go = new GameObject("Sun", typeof(Light));
        Light light = go.GetComponent<Light>();
        light.type = LightType.Directional;
        light.intensity = 1.1f;
        go.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
    }

    // The same rig Town uses; the two new towns must play identically.
    private static void BuildPlayer(Vector3 spawn)
    {
        var player = new GameObject("Player");
        player.tag = "Player";
        player.transform.position = spawn;

        player.AddComponent<Rigidbody>();
        var capsule = player.AddComponent<CapsuleCollider>();
        capsule.height = 1.6f;
        capsule.radius = 0.35f;
        capsule.center = new Vector3(0f, 0.8f, 0f);

        player.AddComponent<EntityStats>();
        var controller = player.AddComponent<PlayerController3D>();

        var visual = new GameObject("PlayerVisual");
        visual.transform.SetParent(player.transform, false);
        visual.transform.localPosition = new Vector3(0f, 0.8f, 0f);
        var renderer = visual.AddComponent<SpriteRenderer>();
        renderer.sprite = square;
        renderer.color = new Color(0.20f, 0.60f, 1f);
        renderer.sortingOrder = 100;
        visual.AddComponent<BillboardSprite>();

        Town3DSceneBuilder.SetObjectField(controller, "visualTransform", visual.transform);
        Town3DSceneBuilder.SetStringField(player.AddComponent<CharacterStatistics>(), "characterId", "player");

        var interaction = player.AddComponent<PlayerInteractionController>();
        int npcMask = 1 << Mathf.Max(0, LayerMask.NameToLayer("Npc"));
        int interactableLayer = LayerMask.NameToLayer("Interactable");
        int interactableMask = npcMask | (interactableLayer >= 0 ? 1 << interactableLayer : 0);
        Town3DSceneBuilder.SetLayerMaskField(interaction, "npcLayers", npcMask);
        Town3DSceneBuilder.SetLayerMaskField(interaction, "interactableLayers", interactableMask);
        Town3DSceneBuilder.SetNestedFloat(interaction, "config", "InteractionSearchRadius", 2.5f);

        player.AddComponent<CombatReceiver>();
        var flash = player.AddComponent<DamageFlash>();
        Town3DSceneBuilder.SetObjectField(flash, "bodyRenderer", renderer);
        Town3DSceneBuilder.SetColorField(flash, "flashColor", new Color(1f, 0.25f, 0.25f, 1f));
        Town3DSceneBuilder.AddWeaponRig(player, usePlayerInput: true, damage: 12, range: 1.7f, duration: 0.3f, cooldown: 0.45f);
    }

    // ── Visitor prefab ────────────────────────────────────────────────────────

    private static void BuildVisitorPrefab()
    {
        int npcLayer = Mathf.Max(0, LayerMask.NameToLayer("Npc"));
        int wallMask = 1 << Mathf.Max(0, LayerMask.NameToLayer("Walls"));

        var root = new GameObject("Town Visitor");
        root.layer = npcLayer;

        var body = root.AddComponent<Rigidbody>();
        body.useGravity = false;
        body.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionY;

        var collider = root.AddComponent<CapsuleCollider>();
        collider.height = 1.4f;
        collider.radius = 0.35f;
        collider.center = new Vector3(0f, 0.7f, 0f);

        var controller = root.AddComponent<NpcController>();
        Town3DSceneBuilder.SetStringField(controller, "npcId", "visitor");
        Town3DSceneBuilder.SetStringField(controller, "displayName", "Visitor");

        var dialogue = root.AddComponent<NpcDialogue>();
        Town3DSceneBuilder.SetStringField(dialogue, "dialogueId", "town_villager_a");
        root.AddComponent<NpcStateView>();

        var wanderer = root.AddComponent<NpcWander3D>();
        Town3DSceneBuilder.SetLayerMaskField(wanderer, "wallLayers", wallMask);
        Town3DSceneBuilder.SetLayerMaskField(wanderer, "neighborLayers", 1 << npcLayer);
        Town3DSceneBuilder.SetNestedFloat(wanderer, "wanderConfig", "WanderRadius", 6f);
        Town3DSceneBuilder.SetNestedFloat(wanderer, "behaviorConfig", "MoveSpeed", 1.6f);

        var pathfinder = root.AddComponent<NpcPathfinder3D>();
        Town3DSceneBuilder.SetLayerMaskField(pathfinder, "obstacleLayers", wallMask);
        Town3DSceneBuilder.SetBoolField(pathfinder, "requireWalkableGoal", true);

        var travel = root.AddComponent<NpcTownTravel3D>();
        Town3DSceneBuilder.SetLayerMaskField(travel, "wallLayers", wallMask);
        Town3DSceneBuilder.SetLayerMaskField(travel, "neighborLayers", 1 << npcLayer);

        var visual = new GameObject("NpcVisual");
        visual.transform.SetParent(root.transform, false);
        visual.transform.localPosition = new Vector3(0f, 0.7f, 0f);
        visual.transform.localScale = Vector3.one * 0.8f;
        var renderer = visual.AddComponent<SpriteRenderer>();
        renderer.sprite = square;
        renderer.color = new Color(0.95f, 0.62f, 0.20f);
        renderer.sortingOrder = 50;
        visual.AddComponent<BillboardSprite>();

        // The prefab root is saved inactive: the director configures a copy before activating it, so
        // NpcStateView/NpcController never bind a placeholder identity.
        root.SetActive(false);
        Directory.CreateDirectory("Assets/Prefabs");
        PrefabUtility.SaveAsPrefabAsset(root, VisitorPrefabPath);
        UnityEngine.Object.DestroyImmediate(root);
    }

    // ── Town patch ────────────────────────────────────────────────────────────

    private static void PatchTownScene(List<VillagerProfile> profiles)
    {
        Scene town = EditorSceneManager.OpenScene(TownScenePath, OpenSceneMode.Single);
        int npcLayer = Mathf.Max(0, LayerMask.NameToLayer("Npc"));
        int wallMask = 1 << Mathf.Max(0, LayerMask.NameToLayer("Walls"));

        foreach (string gateName in new[] { "Gate to Harbor", "Gate to Meadow" })
        {
            GameObject existing = GameObject.Find(gateName);
            if (existing != null)
                UnityEngine.Object.DestroyImmediate(existing);
        }

        // The gate cells are open ground west of town near the spawn point.
        BuildGateForTown("Harbor", HarborScenePath, new Vector2Int(6, 8), new Color(0.45f, 1f, 0.55f));
        BuildGateForTown("Meadow", MeadowScenePath, new Vector2Int(14, 8), new Color(0.35f, 0.65f, 1f));

        var directorObject = GameObject.Find("Town Travel Director");
        if (directorObject == null)
            directorObject = new GameObject("Town Travel Director");

        var director = directorObject.GetComponent<TownTravelDirector>();
        if (director == null)
            director = directorObject.AddComponent<TownTravelDirector>();
        Town3DSceneBuilder.SetStringField(director, "townId", "Town");
        Town3DSceneBuilder.SetObjectField(
            director, "visitorPrefab", AssetDatabase.LoadAssetAtPath<GameObject>(VisitorPrefabPath));
        SetProfilesField(director, "villagerProfiles", profiles);

        var npcRoot = GameObject.Find("Town NPCs");
        if (npcRoot == null)
            throw new InvalidOperationException("Town scene has no 'Town NPCs' root.");

        foreach (NpcController npc in npcRoot.GetComponentsInChildren<NpcController>(true))
        {
            if (!npc.name.StartsWith("Town NPC", StringComparison.Ordinal))
                continue;

            var travel = npc.GetComponent<NpcTownTravel3D>();
            if (travel == null)
                travel = npc.gameObject.AddComponent<NpcTownTravel3D>();
            Town3DSceneBuilder.SetStringField(travel, "homeTownId", "Town");
            Town3DSceneBuilder.SetLayerMaskField(travel, "wallLayers", wallMask);
            Town3DSceneBuilder.SetLayerMaskField(travel, "neighborLayers", 1 << npcLayer);
        }

        EditorSceneManager.MarkSceneDirty(town);
        EditorSceneManager.SaveScene(town);
    }

    private static void BuildGateForTown(string otherTown, string otherScenePath, Vector2Int cell, Color color)
    {
        var root = GameObject.Find("Travel Gates");
        if (root == null)
            root = new GameObject("Travel Gates");

        var portalObject = new GameObject("Gate to " + otherTown);
        portalObject.transform.SetParent(root.transform, false);
        portalObject.transform.position = CellToWorld(cell.x, cell.y);

        var collider = portalObject.AddComponent<BoxCollider>();
        collider.isTrigger = true;
        collider.size = new Vector3(1.6f, 2f, 1.6f);
        collider.center = new Vector3(0f, 1f, 0f);

        var visual = new GameObject("PortalVisual");
        visual.transform.SetParent(portalObject.transform, false);
        visual.transform.localPosition = new Vector3(0f, 1f, 0f);
        visual.transform.localScale = new Vector3(1.1f, 1.1f, 1f);
        var renderer = visual.AddComponent<SpriteRenderer>();
        renderer.sprite = square;
        renderer.color = color;
        renderer.sortingOrder = 50;
        visual.AddComponent<BillboardSprite>();

        var exitPoint = new GameObject("ExitPoint").transform;
        exitPoint.SetParent(portalObject.transform, false);
        exitPoint.localPosition = new Vector3(0f, 0f, -1f);

        var portal = portalObject.AddComponent<PortalTrigger3D>();
        Town3DSceneBuilder.SetStringField(portal, "portalId", TownTravelDirector.GateId("Town", otherTown));
        Town3DSceneBuilder.SetStringField(portal, "destinationScene", SceneNameOf(otherScenePath));
        Town3DSceneBuilder.SetStringField(
            portal, "destinationPortalId", TownTravelDirector.GateId(otherTown, "Town"));
        Town3DSceneBuilder.SetObjectField(portal, "exitPoint", exitPoint);

        Town3DSceneBuilder.BuildPortalFloorPad(portalObject.transform, "TownGatePad" + otherTown, color);
    }

    // ── Profiles ──────────────────────────────────────────────────────────────

    private static List<VillagerProfile> ProfilesFor(TownSpec spec)
    {
        var profiles = new List<VillagerProfile>();
        string prefix = spec.TownId.ToLowerInvariant();
        for (int i = 0; i < spec.NpcNames.Length; i++)
        {
            profiles.Add(new VillagerProfile
            {
                npcId = prefix + "_npc_" + (i + 1),
                displayName = spec.NpcNames[i],
                dialogueId = spec.NpcDialogues[i],
                homeTownId = spec.TownId,
                color = spec.NpcColors[i],
            });
        }

        return profiles;
    }

    private static List<VillagerProfile> CollectTownProfiles()
    {
        var profiles = new List<VillagerProfile>();
        Scene town = EditorSceneManager.GetSceneByPath(TownScenePath);
        bool opened = !town.IsValid() || !town.isLoaded;
        if (opened)
            town = EditorSceneManager.OpenScene(TownScenePath, OpenSceneMode.Additive);

        try
        {
            foreach (NpcController npc in
                UnityEngine.Object.FindObjectsByType<NpcController>(FindObjectsInactive.Include))
            {
                if (npc.gameObject.scene != town || !npc.name.StartsWith("Town NPC", StringComparison.Ordinal))
                    continue;

                var dialogue = npc.GetComponent<NpcDialogue>();
                var renderer = npc.GetComponentInChildren<SpriteRenderer>(true);
                profiles.Add(new VillagerProfile
                {
                    npcId = npc.NpcId,
                    displayName = npc.DisplayName,
                    dialogueId = dialogue != null && !string.IsNullOrWhiteSpace(dialogue.DialogueId)
                        ? dialogue.DialogueId
                        : "town_villager_a",
                    homeTownId = "Town",
                    color = renderer != null ? renderer.color : Color.white,
                });
            }
        }
        finally
        {
            if (opened && town.IsValid() && town.isLoaded)
                EditorSceneManager.CloseScene(town, true);
        }

        if (profiles.Count == 0)
            throw new InvalidOperationException("No 'Town NPC' villagers found in " + TownScenePath + ".");

        return profiles;
    }

    private static void SetProfilesField(UnityEngine.Object target, string field, List<VillagerProfile> profiles)
    {
        var serialized = new SerializedObject(target);
        SerializedProperty array = serialized.FindProperty(field);
        if (array == null)
            return;

        array.arraySize = profiles.Count;
        for (int i = 0; i < profiles.Count; i++)
        {
            SerializedProperty element = array.GetArrayElementAtIndex(i);
            element.FindPropertyRelative("npcId").stringValue = profiles[i].npcId;
            element.FindPropertyRelative("displayName").stringValue = profiles[i].displayName;
            element.FindPropertyRelative("dialogueId").stringValue = profiles[i].dialogueId;
            element.FindPropertyRelative("homeTownId").stringValue = profiles[i].homeTownId;
            element.FindPropertyRelative("color").colorValue = profiles[i].color;
        }

        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static HashSet<Vector2Int> CellsFrom(List<(int x, int z, int w, int d)> rects)
    {
        var cells = new HashSet<Vector2Int>();
        foreach ((int x, int z, int w, int d) r in rects)
        {
            for (int cx = r.x; cx < r.x + r.w; cx++)
                for (int cz = r.z; cz < r.z + r.d; cz++)
                    cells.Add(new Vector2Int(cx, cz));
        }

        return cells;
    }

    private static Vector3 CellToWorld(int cx, int cy) =>
        new Vector3((cx + 0.5f), 0f, (cy + 0.5f));

    private static string SceneNameOf(string scenePath) =>
        Path.GetFileNameWithoutExtension(scenePath);
}
