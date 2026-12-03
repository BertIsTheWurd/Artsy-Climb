using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Drives the time of day from climbing progress. The higher the player climbs
/// (head height between the floor and the oculus), the later it gets: the sun
/// sinks, the sky changes colour, and stars fade in after dusk.
///
/// Writes these global shader values every frame (read by Skyspace/Sky, and any
/// other shader that wants them, e.g. the dome):
///   _TOD_SkyTop, _TOD_SkyHorizon  colours
///   _TOD_SunDir                   direction towards the sun (world space)
///   _TOD_SunColor                 sun disc colour (black when the sun is down)
///   _TOD_Stars                    0..1 star visibility
///
/// Also sets flat ambient light, so Lit objects (the climbing structure) follow the sky.
/// In edit mode, drag "Preview Progress" to look through the whole day.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
public class TimeOfDayController : MonoBehaviour
{
    [Header("Progress")]
    public SkyspaceGenerator skyspace;
    [Tooltip("The player's head (XR camera). Empty = Camera.main.")]
    public Transform head;
    [Tooltip("Head height above the floor when standing at the start (metres). Progress is 0 here and 1 at the oculus.")]
    public float startHeadHeight = 1.6f;
    [Tooltip("Only move forward in time: climbing down doesn't rewind the day.")]
    public bool onlyForward = true;
    [Tooltip("Seconds the clock takes to catch up with the climber. Hides jitter and makes changes feel gradual.")]
    [Min(0f)] public float smoothTime = 4f;
    [Tooltip("Edit mode only: preview the day without playing.")]
    [Range(0f, 1f)] public float previewProgress = 0f;

    [Header("Clock (hours)")]
    [Range(0f, 24f)] public float startHour = 15f;
    [Range(0f, 24f)] public float endHour = 23f;
    [Range(0f, 24f)] public float sunriseHour = 6f;
    [Range(0f, 24f)] public float sunsetHour = 20f;

    [Header("Sun & moon")]
    [Tooltip("Directional light. Empty = Lighting settings' Sun Source.")]
    public Light sun;
    [Range(5f, 90f)] public float maxSunElevation = 55f;
    [Tooltip("Y rotation of the light at noon. Rotate to aim where the sun travels.")]
    public float noonYaw = 0f;
    public float sunIntensity = 1.2f;
    [Tooltip("Sun colour by height: left = horizon, right = highest point.")]
    public Gradient sunColor = G((0f, C(1f, 0.45f, 0.2f)), (0.3f, C(1f, 0.8f, 0.6f)), (1f, C(1f, 0.97f, 0.92f)));
    [Tooltip("After dusk the same light becomes a faint moon.")]
    public float moonIntensity = 0.15f;
    public Color moonColor = C(0.6f, 0.7f, 1f);

    [Header("Sky & ambient (0 = night, 0.25 = sun on the horizon, 1 = sun at its highest)")]
    public Gradient skyTop = G((0f, C(0.01f, 0.015f, 0.05f)), (0.2f, C(0.08f, 0.1f, 0.25f)),
                               (0.3f, C(0.25f, 0.35f, 0.6f)), (1f, C(0.25f, 0.5f, 0.9f)));
    public Gradient skyHorizon = G((0f, C(0.02f, 0.03f, 0.08f)), (0.2f, C(0.5f, 0.25f, 0.3f)),
                                   (0.27f, C(1f, 0.55f, 0.25f)), (0.4f, C(0.75f, 0.8f, 0.9f)), (1f, C(0.7f, 0.85f, 1f)));
    public Gradient ambient = G((0f, C(0.02f, 0.025f, 0.05f)), (0.25f, C(0.35f, 0.25f, 0.25f)), (1f, C(0.45f, 0.5f, 0.6f)));

    /// <summary>Smoothed climbing progress, 0..1.</summary>
    public float Progress { get; private set; }
    /// <summary>Current hour, 0..24.</summary>
    public float Hour { get; private set; }
    /// <summary>Sun elevation in degrees (negative = below the horizon).</summary>
    public float SunElevation { get; private set; }
    /// <summary>0 = night, 0.25 = sun on the horizon, 1 = sun at its highest. Handy for driving the dome colour.</summary>
    public float SkyPhase { get; private set; }
    /// <summary>Fired after every update, e.g. for the dome colour changer.</summary>
    public event System.Action<TimeOfDayController> Changed;

    static readonly int SkyTopID = Shader.PropertyToID("_TOD_SkyTop");
    static readonly int SkyHorizonID = Shader.PropertyToID("_TOD_SkyHorizon");
    static readonly int SunDirID = Shader.PropertyToID("_TOD_SunDir");
    static readonly int SunColorID = Shader.PropertyToID("_TOD_SunColor");
    static readonly int StarsID = Shader.PropertyToID("_TOD_Stars");

    float targetProgress, velocity;
    bool manual;

    void OnEnable()
    {
        Progress = targetProgress = Application.isPlaying ? 0f : previewProgress;
        velocity = 0f;
        manual = false;
        Apply();
    }

    /// <summary>Drive progress yourself (e.g. from holds reached) instead of head height.</summary>
    public void SetProgress(float progress01)
    {
        manual = true;
        targetProgress = Mathf.Clamp01(progress01);
    }

    /// <summary>Go back to measuring progress from head height.</summary>
    public void UseHeadHeight() => manual = false;

    void Update()
    {
        if (Application.isPlaying)
        {
            if (!manual && TryMeasure(out float measured))
                targetProgress = onlyForward ? Mathf.Max(targetProgress, measured) : measured;

            Progress = smoothTime > 0f
                ? Mathf.SmoothDamp(Progress, targetProgress, ref velocity, smoothTime)
                : targetProgress;
        }
        else
        {
            Progress = previewProgress;
        }
        Apply();
    }

    bool TryMeasure(out float progress)
    {
        progress = 0f;
        if (skyspace == null) return false;
        Transform h = head != null ? head : (Camera.main != null ? Camera.main.transform : null);
        if (h == null) return false;

        float floorY = skyspace.transform.position.y;
        float topY = skyspace.transform.TransformPoint(0f, skyspace.OculusHeight, 0f).y;
        progress = Mathf.InverseLerp(floorY + startHeadHeight, topY, h.position.y);
        return true;
    }

    void Apply()
    {
        Hour = Mathf.Lerp(startHour, endHour, Progress);

        // 0 at sunrise, 1 at sunset; the sine dips below zero at night.
        float dayT = (Hour - sunriseHour) / Mathf.Max(0.01f, sunsetHour - sunriseHour);
        SunElevation = Mathf.Sin(dayT * Mathf.PI) * maxSunElevation;
        float yaw = noonYaw + (dayT - 0.5f) * 180f;
        Quaternion sunRot = Quaternion.Euler(SunElevation, yaw, 0f);
        Vector3 toSun = -(sunRot * Vector3.forward);

        float elev01 = Mathf.Clamp01(SunElevation / maxSunElevation);
        Color sunCol = sunColor.Evaluate(elev01);

        // One light plays both sun and moon. It fades to zero at the horizon,
        // so the switch of direction is never visible.
        Light l = sun != null ? sun : RenderSettings.sun;
        if (l != null)
        {
            float day = Mathf.InverseLerp(-4f, 4f, SunElevation);
            bool isSun = day >= 0.5f;
            float fade = isSun ? (day - 0.5f) * 2f : (0.5f - day) * 2f;
            float moonElevation = Mathf.Max(-SunElevation, 15f);

            l.transform.rotation = isSun ? sunRot : Quaternion.Euler(moonElevation, yaw + 180f, 0f);
            l.color = isSun ? sunCol : moonColor;
            l.intensity = (isSun ? sunIntensity : moonIntensity) * fade;
            l.enabled = l.intensity > 0.001f;
        }

        SkyPhase = SunElevation < 0f
            ? 0.25f * Mathf.InverseLerp(-18f, 0f, SunElevation)
            : 0.25f + 0.75f * Mathf.InverseLerp(0f, maxSunElevation, SunElevation);

        Shader.SetGlobalColor(SkyTopID, skyTop.Evaluate(SkyPhase));
        Shader.SetGlobalColor(SkyHorizonID, skyHorizon.Evaluate(SkyPhase));
        Shader.SetGlobalVector(SunDirID, toSun);
        Shader.SetGlobalColor(SunColorID, sunCol * Mathf.InverseLerp(-1f, 2f, SunElevation));
        Shader.SetGlobalFloat(StarsID, 1f - Mathf.InverseLerp(-12f, -3f, SunElevation));

        Color amb = ambient.Evaluate(SkyPhase);
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = amb;
        var sh = new SphericalHarmonicsL2();
        sh.AddAmbientLight(QualitySettings.activeColorSpace == ColorSpace.Linear ? amb.linear : amb);
        RenderSettings.ambientProbe = sh;

        Changed?.Invoke(this);
    }

    static Color C(float r, float g, float b) => new Color(r, g, b, 1f);

    static Gradient G(params (float t, Color c)[] keys)
    {
        var ck = new GradientColorKey[keys.Length];
        for (int i = 0; i < keys.Length; i++) ck[i] = new GradientColorKey(keys[i].c, keys[i].t);
        var g = new Gradient();
        g.SetKeys(ck, new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
        return g;
    }
}