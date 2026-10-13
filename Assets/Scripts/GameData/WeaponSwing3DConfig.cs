using System;

namespace Game.Core
{
    /// <summary>
    /// Tuning for the 3D melee swing visual and hit sweep. Plain C#, lives in Game.Data.
    ///
    /// Unity setup: none. Held as a [SerializeField] WeaponSwing3DConfig field by
    /// EquippedWeaponVisual3D.
    /// Runtime API: plain public fields.
    /// </summary>
    [Serializable]
    public class WeaponSwing3DConfig
    {
        /// <summary>
        /// In-plane calibration (degrees) added when the sprite roll is derived from the facing
        /// direction. Accounts for the angle the blade art is drawn at so the tip points where the
        /// character faces. Added after the rigs were authored; existing scenes use this default.
        /// </summary>
        public float FaceAngleOffsetDeg = 133f;

        /// <summary>Legacy resting yaw. Retained for serialized scenes; no longer drives the blade.</summary>
        public float RestYaw = 90f;

        /// <summary>Yaw the blade starts the sweep at, relative to rest (degrees).</summary>
        public float StartYaw = -85f;

        /// <summary>Yaw the blade ends the sweep at, relative to rest (degrees).</summary>
        public float EndYaw = 85f;

        /// <summary>
        /// Widens the sweep around its midpoint so the blade wraps further around the character
        /// (a big crescent slash). 1 = the authored Start/End span. Added after the rigs were
        /// authored, so existing scenes pick up this default without a scene edit.
        /// </summary>
        public float SweepMultiplier = 2f;

        /// <summary>Legacy orbit distance. Retained for serialized scenes; the hold is now derived.</summary>
        public float OrbitRadius = 0.5f;

        /// <summary>
        /// Screen-space gap kept between the character's body and the near end of the held blade, so
        /// the grip reads in front of the character instead of sticking into it. The hold distance is
        /// normalized by the facing direction's projection, so the gap is consistent whichever way
        /// the character faces. Added after the rigs were authored; existing scenes use this default.
        /// </summary>
        public float HoldClearance = 0.55f;

        /// <summary>Blade length past the orbit point; the hit sample sits at OrbitRadius + BladeLength.</summary>
        public float BladeLength = 0.5f;

        /// <summary>Radius of the sphere sampled at the blade point for hits.</summary>
        public float HitRadius = 0.35f;

        /// <summary>Half-angle (degrees) around the current blade direction that counts as a hit.</summary>
        public float HitConeDegrees = 75f;

        /// <summary>Longest sprite dimension of the held weapon, normalized to this many world units.</summary>
        public float WeaponSpriteLength = 0.7f;

        /// <summary>
        /// Extra scale on the held weapon. Multiplies <see cref="WeaponSpriteLength"/> and the swing
        /// orbit/reach so a bigger blade still sweeps a matching arc. Added after the original rigs
        /// were authored, so existing scenes pick up this default without a scene edit.
        /// </summary>
        public float HeldSizeMultiplier = 2f;

        /// <summary>
        /// In-plane roll (degrees) of the blade sprite in the billboard plane while resting. Tilts the
        /// blade so a down-angled held pose reads clearly; 0 keeps the sprite's authored orientation.
        /// </summary>
        public float SpriteRoll = 150f;

        /// <summary>Draws a camera-facing motion trail behind the blade tip during the sweep.</summary>
        public bool TrailEnabled = true;

        public float TrailR = 1f;
        public float TrailG = 0.9f;
        public float TrailB = 0.55f;
        public float TrailA = 1f;

        /// <summary>
        /// Seconds the completed arc lingers and fades after the sweep ends. Long enough to hold the
        /// whole wide crescent through the swing.
        /// </summary>
        public float TrailFadeTime = 0.4f;

        /// <summary>
        /// Trail width in world units: the radial thickness of the slash crescent. Independent of the
        /// weapon's own visual scale (the emitter rides a non-scaled pivot).
        /// </summary>
        public float TrailWidth = 0.55f;
    }
}
