using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Slowly cycles the dome through a list of color states:
/// hold on a state, drift to the next and wrap around.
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

    // ---------- Runtime state ----------

    Material material;      // our own copy of the dome material
    Material floorMaterial;
    int currentIndex;       // the state we're holding on, or drifting away from
    int nextIndex;          // the state we're drifting towards
    Phase phase;
    float timer;            // seconds spent in the current phase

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
        Debug.Log("Stat ran");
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
        timer += Time.deltaTime;

        if (phase == Phase.Holding)
        {
            if (timer >= holdDuration)
            {
                phase = Phase.Transitioning;
                timer = 0f;
            }
        }
        else // Transitioning
        {
            float t = timer / transitionDuration;
            t = Mathf.Clamp01(t);
            t = Mathf.SmoothStep(0f, 1f, t);
            ApplyState(BlendStates(states[currentIndex], states[nextIndex], t));

            if (t >= 1f)
            {
                currentIndex = nextIndex;
                nextIndex = (nextIndex + 1) % states.Count;
                phase = Phase.Holding;
                timer = 0f;
            }
        }
    }

    // ---------- Helpers ----------

    /// <summary>Send every value in a state to the material.</summary>
    void ApplyState(ColorState state)
    {
        material.SetColor(FieldColorID, state.fieldColor);
        material.SetColor(RimColorID, state.rimColor);
        material.SetColor(HaloColorID, state.haloColor);
        material.SetFloat(HaloAmountID, state.haloAmount);
        material.SetFloat(RimAmountID, state.rimAmount);
        floorMaterial.SetColor(FieldColorID, state.fieldColor);
        floorMaterial.SetColor(RimColorID, state.rimColor);
        floorMaterial.SetColor(HaloColorID, state.haloColor);
        floorMaterial.SetFloat(HaloAmountID, state.haloAmount);
        floorMaterial.SetFloat(RimAmountID, state.rimAmount);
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