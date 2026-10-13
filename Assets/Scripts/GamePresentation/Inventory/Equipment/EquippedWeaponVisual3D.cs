using Game.Core;
using UnityEngine;

/// <summary>
/// 3D counterpart of <see cref="EquippedWeaponVisual"/> for planar-isometric scenes. Shows the
/// equipped Weapon item as a billboarded sprite that orbits the character, sweeps in a horizontal
/// arc while <see cref="CombatAttacker"/>'s hit window is open, and samples the blade with a 3D
/// sphere overlap to deliver hits through <c>CombatAttacker.TryApplyWeaponHit</c>. A camera-facing
/// TrailRenderer traces the blade tip for a visible slash arc. Because the swing is horizontal on
/// the XZ plane, a weapon hitbox collider is unnecessary.
///
/// Unity setup:
///   1. Create a pivot child of the entity (e.g. "WeaponPivot") and a sprite child under it
///      ("WeaponVisual") with a SpriteRenderer.
///   2. Add this component plus a BillboardSprite to the sprite child.
///   3. Assign Equipment Manager, Combat Attacker, Weapon Renderer and Swing Pivot from the root.
///   4. Tune the arc, reach, held size (Held Size Multiplier) and slash trail on the nested
///      Weapon Swing 3D config.
///
/// Runtime API: Refresh() redraws the equipped Weapon slot immediately.
/// </summary>
[RequireComponent(typeof(SpriteRenderer))]
[DisallowMultipleComponent]
public class EquippedWeaponVisual3D : MonoBehaviour
{
    [Header("Config (Game.Data)")]
    [SerializeField] private WeaponSwing3DConfig config = new WeaponSwing3DConfig();

    [Header("Unity References")]
    [SerializeField] private EquipmentManager equipmentManager;
    [SerializeField] private CombatAttacker combatAttacker;
    [SerializeField] private SpriteRenderer weaponRenderer;
    [Tooltip("Pivot that yaws around the character to sweep the blade. Defaults to this object's parent.")]
    [SerializeField] private Transform swingPivot;

    private EquipmentModel boundModel;
    private CombatAttacker boundAttacker;
    private PlayerControllerBase player;
    private BillboardSprite billboard;
    private float swingStartedAt;
    private float currentBladeYaw;
    private bool wasWindowOpen;
    private TrailRenderer arcTrail;
    private Transform arcTrailTransform;
    private float currentHoldDistance;
    private float currentSpriteHalfLength;

    private static readonly Collider[] HitBuffer = new Collider[16];

    // Visual scale applied to the held blade, its orbit and its swing reach. Kept >= 1 so a
    // scene authored before the multiplier existed still shows a full-size weapon.
    private float HeldScale => Mathf.Max(0.01f, config.HeldSizeMultiplier);

    private void Awake()
    {
        if (weaponRenderer == null)
            weaponRenderer = GetComponent<SpriteRenderer>();
        if (swingPivot == null)
            swingPivot = transform.parent != null ? transform.parent : transform;
        if (equipmentManager == null)
            equipmentManager = GetComponentInParent<EquipmentManager>();
        if (combatAttacker == null)
            combatAttacker = GetComponentInParent<CombatAttacker>();

        currentHoldDistance = (config.WeaponSpriteLength * HeldScale * 0.5f) + config.HoldClearance;
        transform.localPosition = new Vector3(currentHoldDistance, 0f, 0f);
        billboard = GetComponent<BillboardSprite>();
        ApplySpriteRoll();
        EnsureArcTrail();
        ResetPose();
        SetWeapon(null);
    }

    private void Start() => TryBind();

    private void Update()
    {
        if (boundModel == null || boundAttacker == null)
            TryBind();
    }

    private void LateUpdate()
    {
        if (boundAttacker == null)
            return;
        if (swingPivot == null)
            swingPivot = transform.parent != null ? transform.parent : transform;

        float baseYaw = ResolveBaseYaw();
        bool windowOpen = boundAttacker.IsWeaponHitWindowOpen;
        float sweep = 0f;

        if (windowOpen)
        {
            if (!wasWindowOpen)
            {
                swingStartedAt = Time.time;
                BeginArcTrail();
            }

            float duration = Mathf.Max(0.01f, boundAttacker.AttackDuration);
            float normalized = Mathf.Clamp01((Time.time - swingStartedAt) / duration);
            sweep = Mathf.Lerp(SweepStart(), SweepEnd(), Smooth(normalized));
        }
        else if (wasWindowOpen)
        {
            EndArcTrailEmission();
        }

        // The blade faces the direction the character faces and sweeps around it during a swing.
        // Its world yaw drives both the orbit position (the pivot) and the in-plane sprite roll, so
        // pressing "up" points the sword up rather than always the same fixed screen direction.
        currentBladeYaw = baseYaw + sweep;
        swingPivot.localRotation = Quaternion.Euler(0f, currentBladeYaw, 0f);
        ApplyBladeRoll(currentBladeYaw);
        ApplyHoldDistance(currentBladeYaw);

        if (windowOpen)
        {
            PositionArcTrailTip();
            EvaluateHits();
        }

        wasWindowOpen = windowOpen;
    }

    // Rolls the billboarded sprite so its tip points along the blade's projected world direction.
    private void ApplyBladeRoll(float bladeYaw)
    {
        if (billboard == null)
            billboard = GetComponent<BillboardSprite>();
        if (billboard == null)
            return;

        billboard.SetRoll(config.FaceAngleOffsetDeg - ProjectYawToScreen(bladeYaw));
    }

    // Angle (degrees, screen plane) of a world XZ direction, measured from screen-right CCW.
    private static float ProjectYawToScreen(float yawDegrees)
    {
        Camera camera = Camera.main;
        if (camera == null)
            return yawDegrees;

        float radians = yawDegrees * Mathf.Deg2Rad;
        Vector3 worldDir = new Vector3(Mathf.Cos(radians), 0f, -Mathf.Sin(radians));
        float sx = Vector3.Dot(worldDir, camera.transform.right);
        float sy = Vector3.Dot(worldDir, camera.transform.up);
        return Mathf.Atan2(sy, sx) * Mathf.Rad2Deg;
    }

    // Length (0..1) of a world XZ direction's projection onto the camera plane. The isometric
    // projection foreshortens the up/down axis, so dividing the hold distance by this keeps the
    // blade a consistent on-screen distance in front of the character whichever way it faces.
    private static float ProjectedMagnitude(float yawDegrees)
    {
        Camera camera = Camera.main;
        if (camera == null)
            return 1f;

        float radians = yawDegrees * Mathf.Deg2Rad;
        Vector3 worldDir = new Vector3(Mathf.Cos(radians), 0f, -Mathf.Sin(radians));
        float sx = Vector3.Dot(worldDir, camera.transform.right);
        float sy = Vector3.Dot(worldDir, camera.transform.up);
        return Mathf.Sqrt((sx * sx) + (sy * sy));
    }

    // Pushes the blade forward so its near end sits just outside the body, foreshortening-aware.
    private void ApplyHoldDistance(float bladeYaw)
    {
        currentSpriteHalfLength = ResolveSpriteHalfLength();
        float screenDistance = currentSpriteHalfLength + config.HoldClearance;
        float projected = Mathf.Clamp(ProjectedMagnitude(bladeYaw), 0.45f, 1f);
        currentHoldDistance = screenDistance / projected;
        transform.localPosition = new Vector3(currentHoldDistance, 0f, 0f);
    }

    // Distance from the sprite's centre to its nearest end. The grip sits at a corner of the art,
    // so this is the half-diagonal, not half the longest side — using the smaller value left the
    // hilt overlapping the character.
    private float ResolveSpriteHalfLength()
    {
        if (weaponRenderer != null && weaponRenderer.sprite != null)
        {
            float scale = Mathf.Abs(weaponRenderer.transform.lossyScale.x);
            return weaponRenderer.sprite.bounds.extents.magnitude * scale;
        }

        return config.WeaponSpriteLength * HeldScale * 0.5f;
    }

    // Player: aims where the player last moved. NPC: aims at the player. Otherwise no base yaw.
    private float ResolveBaseYaw()
    {
        PlayerController3D owner = GetComponentInParent<PlayerController3D>();
        if (owner != null)
            return owner.FacingYaw;

        if (player == null)
            player = FindAnyObjectByType<PlayerControllerBase>();
        if (player != null)
        {
            // Aim from the entity, not the weapon visual: the visual is pushed out along the swept
            // direction, so using its position would corrupt the aim mid-swing.
            Vector3 origin = swingPivot != null ? swingPivot.position : transform.root.position;
            Vector3 toPlayer = player.transform.position - origin;
            toPlayer.y = 0f;
            if (toPlayer.sqrMagnitude > 0.0001f)
                return Mathf.Atan2(-toPlayer.z, toPlayer.x) * Mathf.Rad2Deg;
        }

        return 0f;
    }

    private void OnDisable()
    {
        if (boundModel != null)
            boundModel.OnSlotChanged -= HandleSlotChanged;
        StopAndClearArcTrail();
        ResetPose();
    }

    /// <summary>Displays the item currently stored in the equipment model's Weapon slot.</summary>
    public void Refresh()
    {
        SetWeapon(boundModel?.GetEquipped(EquipSlotType.Weapon) as ItemData);
    }

    // Samples everything within reach of the blade and offers any receiver inside the current
    // frontal cone to the attacker. Testing the whole reach each frame (not just the blade point)
    // prevents a fast swing tunnelling past a small target between frames.
    private void EvaluateHits()
    {
        Vector3 origin = swingPivot.position;
        float reach = currentHoldDistance + currentSpriteHalfLength + (config.HitRadius * HeldScale);

        int count = Physics.OverlapSphereNonAlloc(
            origin, reach, HitBuffer, ~0, QueryTriggerInteraction.Ignore);

        for (int i = 0; i < count; i++)
        {
            Collider hit = HitBuffer[i];
            if (hit == null)
                continue;

            CombatReceiver receiver = hit.GetComponentInParent<CombatReceiver>();
            if (receiver == null)
                continue;

            Vector3 target = receiver.transform.position;
            // The reach/cone selection rule lives in Game.Core.
            if (WeaponSwingPolicy.IsInSwingCone(
                    origin.x, origin.z, target.x, target.z,
                    currentBladeYaw, reach, config.HitConeDegrees))
            {
                boundAttacker.TryApplyWeaponHit(receiver);
            }
        }
    }

    private void TryBind()
    {
        if (equipmentManager == null)
            equipmentManager = GetComponentInParent<EquipmentManager>();

        EquipmentModel model = equipmentManager != null ? equipmentManager.Model : null;
        if (model != null && model != boundModel)
        {
            if (boundModel != null)
                boundModel.OnSlotChanged -= HandleSlotChanged;
            boundModel = model;
            boundModel.OnSlotChanged += HandleSlotChanged;
            Refresh();
        }

        if (combatAttacker == null)
            combatAttacker = GetComponentInParent<CombatAttacker>();
        if (combatAttacker != null)
            boundAttacker = combatAttacker;
    }

    private void HandleSlotChanged(EquipSlotType slot, IItem newItem, IItem _)
    {
        if (slot == EquipSlotType.Weapon)
            SetWeapon(newItem as ItemData);
    }

    private void SetWeapon(ItemData item)
    {
        if (weaponRenderer == null)
            return;

        weaponRenderer.sprite = item != null ? item.icon : null;
        weaponRenderer.enabled = weaponRenderer.sprite != null;
        ApplyWeaponScale();
        ApplyArcTrailSettings();
        PositionArcTrailTip();
        if (!weaponRenderer.enabled)
            StopAndClearArcTrail();
    }

    // Normalizes the icon's resolution so the held weapon is a sensible world size regardless of the
    // source texture; keeps the sprite and the swing hitbox in the same ballpark.
    private void ApplyWeaponScale()
    {
        if (weaponRenderer == null || weaponRenderer.sprite == null)
            return;

        Vector2 size = weaponRenderer.sprite.bounds.size;
        float longest = Mathf.Max(size.x, size.y);
        if (longest <= 0.0001f)
            return;

        float scale = Mathf.Max(0.01f, (config.WeaponSpriteLength * HeldScale) / longest);
        transform.localScale = new Vector3(scale, scale, 1f);
    }

    // Caches the billboard; the sprite roll is recomputed every frame from the facing direction.
    private void ApplySpriteRoll()
    {
        if (billboard == null)
            billboard = GetComponent<BillboardSprite>();
    }

    private void ResetPose()
    {
        if (swingPivot != null)
            swingPivot.localRotation = Quaternion.identity;
    }

    // Creates the camera-facing motion trail that traces the blade tip during a sweep.
    private void EnsureArcTrail()
    {
        if (arcTrail != null)
            return;

        // Parent to the unscaled swing pivot so the trail's width is a true world-unit value; the
        // emitter is repositioned onto the blade tip each swing frame instead of inheriting the
        // weapon sprite's tiny visual scale.
        var trailObject = new GameObject("Sword Swing Trail");
        arcTrailTransform = trailObject.transform;
        arcTrailTransform.SetParent(swingPivot != null ? swingPivot : transform, false);

        arcTrail = trailObject.AddComponent<TrailRenderer>();
        arcTrail.time = config.TrailFadeTime;
        arcTrail.minVertexDistance = 0.02f;
        arcTrail.emitting = false;
        arcTrail.autodestruct = false;
        arcTrail.alignment = LineAlignment.View;
        arcTrail.textureMode = LineTextureMode.Stretch;
        arcTrail.numCornerVertices = 2;
        arcTrail.numCapVertices = 0;
        // Lens shape: thin at both tips, fattest at the middle of the sweep (a crescent).
        arcTrail.widthCurve = new AnimationCurve(
            new Keyframe(0f, 0.12f),
            new Keyframe(0.5f, 1f),
            new Keyframe(1f, 0.12f));

        var trailColor = new Color(config.TrailR, config.TrailG, config.TrailB, config.TrailA);
        var gradient = new Gradient();
        gradient.SetKeys(
            new[]
            {
                new GradientColorKey(trailColor, 0f),
                new GradientColorKey(new Color(trailColor.r * 0.45f, trailColor.g * 0.45f, trailColor.b * 0.45f), 1f)
            },
            new[]
            {
                new GradientAlphaKey(trailColor.a, 0f),
                new GradientAlphaKey(0f, 1f)
            });
        arcTrail.colorGradient = gradient;

        Shader trailShader = Shader.Find("Sprites/Default");
        if (trailShader != null)
            arcTrail.material = new Material(trailShader) { name = "Runtime Sword Swing Trail" };

        if (weaponRenderer != null)
        {
            arcTrail.sortingLayerID = weaponRenderer.sortingLayerID;
            arcTrail.sortingOrder = weaponRenderer.sortingOrder - 1;
        }

        arcTrail.enabled = config.TrailEnabled;
    }

    // Applies the configured trail lifetime and world-unit width (parent pivot has no scaling).
    private void ApplyArcTrailSettings()
    {
        if (arcTrail == null)
            return;

        arcTrail.time = config.TrailFadeTime;
        arcTrail.enabled = config.TrailEnabled;
        arcTrail.widthMultiplier = Mathf.Max(0.01f, config.TrailWidth);
    }

    // The blade tip is the sprite corner farthest from the swing pivot, which works for any icon
    // orientation without hand-tuned pivot data. Returns the emitter origin when unavailable.
    private Vector3 BladeTipWorld()
    {
        if (weaponRenderer == null || weaponRenderer.sprite == null)
            return swingPivot != null ? swingPivot.position : transform.position;

        Transform weaponTf = weaponRenderer.transform;
        Vector3 origin = swingPivot != null ? swingPivot.position : weaponTf.position;
        Bounds bounds = weaponRenderer.sprite.bounds;

        Vector3 best = weaponTf.position;
        float bestSqr = -1f;
        for (int corner = 0; corner < 4; corner++)
        {
            float x = (corner & 1) == 0 ? bounds.min.x : bounds.max.x;
            float y = (corner & 2) == 0 ? bounds.min.y : bounds.max.y;
            Vector3 world = weaponTf.TransformPoint(new Vector3(x, y, 0f));
            float sqr = (world - origin).sqrMagnitude;
            if (sqr > bestSqr)
            {
                bestSqr = sqr;
                best = world;
            }
        }

        return best;
    }

    // Moves the emitter onto the blade tip for this frame; the trail records the sweep path. The
    // height is pinned to the swing pivot so the crescent stays a flat arc and never dips into the
    // ground as the billboarded tip rolls through its circle.
    private void PositionArcTrailTip()
    {
        if (arcTrail == null || arcTrailTransform == null)
            return;

        Vector3 tip = BladeTipWorld();
        if (swingPivot != null)
            tip.y = swingPivot.position.y;
        arcTrailTransform.position = tip;
    }

    // Clears an older trail and begins recording the current forward sweep.
    private void BeginArcTrail()
    {
        ApplyArcTrailSettings();
        if (arcTrail == null)
            return;

        arcTrail.Clear();
        PositionArcTrailTip();
        arcTrail.emitting = config.TrailEnabled;
    }

    // Stops adding trail points while allowing the completed arc to fade away.
    private void EndArcTrailEmission()
    {
        if (arcTrail != null)
            arcTrail.emitting = false;
    }

    // Immediately removes the trail when the weapon visual is hidden or disabled.
    private void StopAndClearArcTrail()
    {
        if (arcTrail == null)
            return;

        arcTrail.emitting = false;
        arcTrail.Clear();
    }

    // Sweep endpoints, widened around their midpoint by SweepMultiplier so the blade wraps further
    // around the character for a big crescent slash.
    private float SweepStart()
    {
        float mid = (config.StartYaw + config.EndYaw) * 0.5f;
        float halfSpan = (config.EndYaw - config.StartYaw) * 0.5f * Mathf.Max(0f, config.SweepMultiplier);
        return mid - halfSpan;
    }

    private float SweepEnd()
    {
        float mid = (config.StartYaw + config.EndYaw) * 0.5f;
        float halfSpan = (config.EndYaw - config.StartYaw) * 0.5f * Mathf.Max(0f, config.SweepMultiplier);
        return mid + halfSpan;
    }

    private static float Smooth(float value)
    {
        value = Mathf.Clamp01(value);
        return value * value * (3f - (2f * value));
    }
}
