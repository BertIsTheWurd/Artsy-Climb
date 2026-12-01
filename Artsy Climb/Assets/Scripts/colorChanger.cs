using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

/// <summary>
/// Slowly cycles the dome through a list of color states:
/// hold on a state, drift to the next and wrap around.
///
/// Falling and landing are layered on top of that cycle:
///   1. Falling:  whatever is showing darkens towards black, in step with the fall.
///   2. Landed:   the dome switches to the "landed" state and stays there...
///   3. Climbing: ...until the player grabs on again, then fades back to the cycle.
/// The cycle keeps running underneath the whole time, so it fades back in
/// wherever it happens to be.
/// </summary>
public class ColorChanger : MonoBehaviour
{

    /// <summary>One "color moment" the dome can rest in.</summary>
    [System.Serializable]
    public struct ColorState
    {
        public string name;              // just for your own overview in the Inspector
        public Color fieldColor;
        public Color rimColor;
        public Color haloColor;
        [Range(0, 1)] public float rimAmount;
        [Range(0, 1)] public float haloAmount;
    }

    enum Phase { Holding, Transitioning }

    public enum BreathingSource { BreathLevel, BreathRate }

    // ---------- Inspector ----------

    [Tooltip("The renderer on the Dome child object created by the SkyspaceGenerator.")]
    public Renderer domeRenderer;
    public Renderer floorRenderer;

    [Tooltip("The colour states to cycle through, in order. Needs at least two.")]
    public List<ColorState> states = new List<ColorState>();

    [Tooltip("Seconds to rest on each state.")]
    [Min(0f)] public float holdDuration = 10f;

    [Tooltip("Seconds to drift from one state to the next.")]
    [Min(0.01f)] public float transitionDuration = 20f;

    [Header("Falling (darken towards black)")]
    [Tooltip("How dark the dome gets right at impact. 1 = fully black.")]
    [Range(0f, 1f)] public float maxDarkness = 1f;

    [Tooltip("Maps fall progress (x: 0 = let go, 1 = hitting the floor) to darkness (y, scaled by Max Darkness). Fall progress already accelerates like gravity.")]
    public AnimationCurve darkenCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

    [Header("Landed")]
    [Tooltip("Shown from the moment the player lands until they start climbing again. Not part of the cycle above.")]
    [FormerlySerializedAs("fallState")] public ColorState landedState;

    [Tooltip("Seconds to fade INTO the landed state on impact. 0 = hard cut, matching the music's hard stop.")]
    [FormerlySerializedAs("fallFadeIn")] [Min(0f)] public float landedFadeIn = 0f;

    [Tooltip("Seconds to fade OUT of the landed state once the player climbs again.")]
    [FormerlySerializedAs("fallFadeOut")] [Min(0f)] public float landedFadeOut = 4f;

    [Header("Breathing (PLUX PZT)")]
    [Tooltip("Scale rimAmount and haloAmount with the player's breathing rate (PluxPztReader.SmoothedRateValue).")]
    public bool useBreathing = true;

    [Tooltip("BreathLevel: follows every inhale/exhale in real time. BreathRate: follows the breathing tempo and glides slowly.")]
    public BreathingSource breathingSource = BreathingSource.BreathLevel;

    [Tooltip("Seconds to fade the breathing effect in or out when the sensor starts or stops giving a breathing rate.")]
    [Min(0f)] public float breathingFade = 3f;

    // ---------- Runtime state ----------

    Material material;      // our own copy of the dome material
    Material floorMaterial;
    int currentIndex;       // the state we're holding on, or drifting away from
    int nextIndex;          // the state we're drifting towards
    Phase phase;
    float timer;            // seconds spent in the current phase

    float darkness;         // 0 = normal, 1 = black (driven by the fall)
    bool landed;            // true from landing until climbing starts again
    float landedBlend;      // 0 = cycle (plus darkness), 1 = fully the landed state
    float breathingBlend;   // 0 = ignore breathing, 1 = fully applied


    // ---------- Shader property IDs ----------
    // Looking a property up by string every frame is slow-ish; Unity lets you
    // convert the name to an int ID once and reuse it. The strings must match
    // the shader's property names exactly (including the underscore and case).
    static readonly int FieldColorID  = Shader.PropertyToID("_FieldColor");
    static readonly int RimColorID    = Shader.PropertyToID("_GlowColorRim");
    static readonly int HaloColorID   = Shader.PropertyToID("_GlowColorHalo");
    static readonly int RimAmountID   = Shader.PropertyToID("_RimAmount");
    static readonly int HaloAmountID  = Shader.PropertyToID("_oculusAmount");

    // ---------- Unity methods ----------

    void Start()
    {
        material = domeRenderer.material;
        floorMaterial = floorRenderer.material;
        currentIndex = 0;
        nextIndex = 1;
        phase = Phase.Holding;
        timer = 0f;
        ApplyState(states[0]);
    }

    void Update()
    {
        ColorState shown = UpdateCycle();
        shown = ApplyBreathing(shown);
        UpdateFallAndLanding();

        // Layer 1: darken the cycle towards black while falling.
        if (darkness > 0f) shown = Darken(shown, darkness);

        // Layer 2: the landed state on top of everything.
        float target = landed ? 1f : 0f;
        float duration = landed ? landedFadeIn : landedFadeOut;
        landedBlend = duration <= 0f ? target
                    : Mathf.MoveTowards(landedBlend, target, Time.deltaTime / duration);

        float w = Mathf.SmoothStep(0f, 1f, landedBlend);
        if (w > 0f) shown = BlendStates(shown, landedState, w);

        ApplyState(shown);
    }

    // ---------- Helpers ----------

    /// <summary>Advance the normal hold/drift cycle and return where it is right now.</summary>
    ColorState UpdateCycle()
    {
        timer += Time.deltaTime;

        if (phase == Phase.Holding)
        {
            if (timer >= holdDuration)
            {
                phase = Phase.Transitioning;
                timer = 0f;
            }
            return states[currentIndex];
        }

        // Transitioning
        float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(timer / transitionDuration));
        ColorState blended = BlendStates(states[currentIndex], states[nextIndex], t);

        if (t >= 1f)
        {
            currentIndex = nextIndex;
            nextIndex = (nextIndex + 1) % states.Count;
            phase = Phase.Holding;
            timer = 0f;
        }
        return blended;

        /// <summary>Scale rim and halo amounts with the breathing rate (0.25..1 from the PZT sensor).</summary>
        
    }

    /// <summary>Scale rim and halo amounts with the breathing (0.25..1 from the PZT sensor).</summary>
    ColorState ApplyBreathing(ColorState s)
    {
        var reader = PluxPztReader.Instance;

        // The rate method needs a detected breathing rate; the level method works as soon as samples arrive.
        bool active = useBreathing && reader != null && reader.IsReceiving
                      && (breathingSource == BreathingSource.BreathLevel || reader.HasBreathRate);

        float target = active ? 1f : 0f;
        breathingBlend = breathingFade <= 0f
            ? target
            : Mathf.MoveTowards(breathingBlend, target, Time.deltaTime / breathingFade);

        if (breathingBlend > 0f && reader != null)
        {
            float value = breathingSource == BreathingSource.BreathLevel
                ? reader.BreathLevel
                : reader.SmoothedRateValue;

            float scale = Mathf.Lerp(1f, value, breathingBlend);
            s.rimAmount *= scale;
            s.haloAmount *= scale;
        }
        return s;
    }

    /// <summary>
    /// Falling:  darkness follows the fall progress.
    /// Landed:   switch to the landed state. Darkness is frozen (not reset) so a
    ///           non-zero landedFadeIn fades from the dark colour, not a bright flash.
    /// Climbing: leave the landed state and clear the darkness.
    /// Idle/Summit leave everything as it is, so the landed state survives the
    /// music restarting and only goes away when the player grabs on again.
    /// </summary>
    void UpdateFallAndLanding()
    {
        var music = ClimbMusic.Instance;
        if (music == null) return;

        switch (music.CurrentState)
        {
            case ClimbMusic.State.Falling:
                darkness = maxDarkness * Mathf.Clamp01(darkenCurve.Evaluate(music.FallProgress));
                break;
            case ClimbMusic.State.Landed:
                landed = true;
                break;
            case ClimbMusic.State.Climbing:
                landed = false;
                darkness = 0f;
                break;
        }
    }

    /// <summary>Pull every colour in a state towards black by amount (0..1).</summary>
    static ColorState Darken(ColorState s, float amount)
    {
        float k = 1f - amount;
        s.fieldColor = Scale(s.fieldColor, k);
        s.rimColor   = Scale(s.rimColor, k);
        s.haloColor  = Scale(s.haloColor, k);
        return s;
    }

    static Color Scale(Color c, float k) => new Color(c.r * k, c.g * k, c.b * k, c.a);

    /// <summary>Send every value in a state to the material.</summary>
    void ApplyState(ColorState state)
    {
        SetMaterial(material, state);
        SetMaterial(floorMaterial, state);
    }

    static void SetMaterial(Material m, ColorState state)
    {
        m.SetColor(FieldColorID, state.fieldColor);
        m.SetColor(RimColorID, state.rimColor);
        m.SetColor(HaloColorID, state.haloColor);
        m.SetFloat(HaloAmountID, state.haloAmount);
        m.SetFloat(RimAmountID, state.rimAmount);
    }

    /// <summary>Return a new state that is t of the way from a to b (t = 0..1).</summary>
    ColorState BlendStates(ColorState a, ColorState b, float t)
    {
        ColorState result = new ColorState();
        result.name = b.name;
        result.fieldColor = Color.Lerp(a.fieldColor, b.fieldColor, t);
        result.rimColor = Color.Lerp(a.rimColor, b.rimColor, t);
        result.rimAmount = Mathf.Lerp(a.rimAmount, b.rimAmount, t);
        result.haloColor = Color.Lerp(a.haloColor, b.haloColor, t);
        result.haloAmount = Mathf.Lerp(a.haloAmount, b.haloAmount, t);
        return result;
    }
}