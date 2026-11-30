using System.Collections;
using UnityEngine;
using FMODUnity;
using FMOD.Studio;

/// <summary>
/// Drives the adaptive climbing music in FMOD.
///
/// The climbing/falling code (not built yet) only needs to call:
///   ClimbMusic.Instance.StartClimbing();
///   ClimbMusic.Instance.SetProgress(0..1);    // every frame while climbing (normalized height)
///   ClimbMusic.Instance.StopClimbing();       // stepped off at the bottom without falling
///   ClimbMusic.Instance.StartFalling();
///   ClimbMusic.Instance.Land(impactSpeed);    // when the player hits the floor
///   ClimbMusic.Instance.ReachSummit();
///
/// FMOD event (event:/Music/Climb) needs these local parameters:
///   Climbing  (continuous 0-1, seek speed ~0.33/s) -> drums fade/filter in
///   Progress  (continuous 0-1)                     -> vocals come in around 0.66
///   Falling   (continuous 0-1, seek speed ~0.5/s)  -> master pitch + volume up
///   Summit    (discrete 0-1)                       -> loop region condition, 1 = play outro
/// </summary>
public class ClimbMusic : MonoBehaviour
{
    public static ClimbMusic Instance { get; private set; }

    public enum State { Idle, Climbing, Falling, Landed, Summit }
    public State CurrentState { get; private set; } = State.Idle;
    public float Progress { get; private set; }
    /// <summary>0 = just let go, 1 = hitting the floor. Starts slow and accelerates like gravity. Only updated while Falling.</summary>
    public float FallProgress { get; private set; }

    [Header("FMOD events")]
    [SerializeField] EventReference musicEvent;
    [Tooltip("Optional one-shot for hitting the floor. Leave empty if not made yet.")]
    [SerializeField] EventReference impactEvent;
    [Tooltip("Name of a parameter on the impact event that takes the landing speed (m/s). Leave empty to skip.")]
    [SerializeField] string impactSpeedParameter = "ImpactSpeed";

    [Header("Timing")]
    [Tooltip("Seconds of silence after landing before the ambiance fades back in.")]
    [SerializeField] float silenceAfterLanding = 2f;

    [Header("Falling")]
    [Tooltip("The XR Origin / rig root (at the player's feet, NOT the camera). Used to measure how far through the fall the player is. Leave empty to use a simulated fall (for keyboard testing).")]
    [SerializeField] Transform player;
    [Tooltip("World Y of the floor the player lands on.")]
    [SerializeField] float groundHeight = 0f;
    [Tooltip("Only used when no player is assigned: how long the simulated fall takes.")]
    [SerializeField] float testFallDuration = 1.5f;
    [Tooltip("Maps fall progress (x: 0 = let go, 1 = hitting the floor) to the FMOD 'Falling' value (y). Progress already accelerates like real gravity; bend the curve to push the peak later or earlier.")]
    [SerializeField] AnimationCurve fallCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

    [Header("Debug")]
    [SerializeField] bool logStateChanges = true;

    const string P_CLIMBING = "Climbing";
    const string P_PROGRESS = "Progress";
    const string P_FALLING  = "Falling";
    const string P_SUMMIT   = "Summit";

    EventInstance music;
    Coroutine restartRoutine;
    float fallStartHeight;
    float fallTimer;

    void Awake()
    {
        if (Instance != null && Instance != this) { Destroy(gameObject); return; }
        Instance = this;
    }

    void Start()
    {
        music = RuntimeManager.CreateInstance(musicEvent);
        StartMusicFromScratch(); // ambiance fades in via the AHDSR on the event's master track
    }

    void OnDestroy()
    {
        if (Instance == this) Instance = null;
        if (music.isValid())
        {
            music.stop(FMOD.Studio.STOP_MODE.IMMEDIATE);
            music.release();
        }
    }

    // ---------- Public API for the climbing code ----------

    public void StartClimbing()
    {
        if (CurrentState != State.Idle) return;
        Set(P_CLIMBING, 1f);           // seek speed in FMOD turns this into a fade
        SetState(State.Climbing);
    }

    public void StopClimbing()
    {
        if (CurrentState != State.Climbing) return;
        Set(P_CLIMBING, 0f);
        Progress = 0f;
        Set(P_PROGRESS, 0f);
        SetState(State.Idle);
    }

    /// <param name="normalizedHeight">0 = bottom of the structure, 1 = top.</param>
    public void SetProgress(float normalizedHeight)
    {
        if (CurrentState != State.Climbing) return;
        // Use the highest point reached, so vocals don't drop out if the player dips back down a bit.
        Progress = Mathf.Max(Progress, Mathf.Clamp01(normalizedHeight));
        Set(P_PROGRESS, Progress);
    }

    public void StartFalling()
    {
        if (CurrentState != State.Climbing) return;
        fallStartHeight = player != null ? player.position.y : 0f;
        fallTimer = 0f;
        FallProgress = 0f;
        music.setParameterByName(P_FALLING, 0f, true);
        SetState(State.Falling);       // Update() now drives 'Falling' every frame until Land()
    }

    public void Land(float impactSpeed = 0f)
    {
        // Allow landing straight from Climbing too, in case a short drop never registers as a fall.
        if (CurrentState != State.Falling && CurrentState != State.Climbing) return;

        music.stop(FMOD.Studio.STOP_MODE.IMMEDIATE);   // hard cut, skips the fade-out
        PlayImpact(impactSpeed);
        SetState(State.Landed);

        if (restartRoutine != null) StopCoroutine(restartRoutine);
        restartRoutine = StartCoroutine(RestartAfterSilence());
    }

    public void ReachSummit()
    {
        if (CurrentState != State.Climbing) return;
        Set(P_SUMMIT, 1f);             // loop region condition fails -> playhead runs into the outro
        SetState(State.Summit);
    }

    /// <summary>Full reset, e.g. when restarting the experience.</summary>
    public void ResetMusic()
    {
        if (restartRoutine != null) StopCoroutine(restartRoutine);
        music.stop(FMOD.Studio.STOP_MODE.IMMEDIATE);
        StartMusicFromScratch();
    }

    // ---------- Internals ----------

    void Update()
    {
        if (CurrentState != State.Falling) return;

        float progress;
        float fallHeight = fallStartHeight - groundHeight;

        if (player != null && fallHeight > 0.05f)
        {
            // Fraction of the drop covered. Distance grows with time squared under gravity,
            // so this naturally starts slow and rushes toward 1 right at impact.
            progress = 1f - (player.position.y - groundHeight) / fallHeight;
        }
        else
        {
            // Simulated fall for testing: time squared mimics gravity.
            fallTimer += Time.deltaTime;
            float t = fallTimer / Mathf.Max(0.01f, testFallDuration);
            progress = t * t;
        }

        FallProgress = Mathf.Clamp01(progress);
        float value = fallCurve.Evaluate(FallProgress);
        music.setParameterByName(P_FALLING, value, true); // code does the ramp, so skip any seek
    }

    IEnumerator RestartAfterSilence()
    {
        yield return new WaitForSeconds(silenceAfterLanding);
        StartMusicFromScratch();
        restartRoutine = null;
    }

    void StartMusicFromScratch()
    {
        Progress = 0f;
        // ignoreSeekSpeed = true so values snap back instead of fading down.
        music.setParameterByName(P_CLIMBING, 0f, true);
        music.setParameterByName(P_PROGRESS, 0f, true);
        music.setParameterByName(P_FALLING,  0f, true);
        music.setParameterByName(P_SUMMIT,   0f, true);
        music.start();
        SetState(State.Idle);
    }

    void PlayImpact(float impactSpeed)
    {
        if (impactEvent.IsNull) return;
        var impact = RuntimeManager.CreateInstance(impactEvent);
        if (!string.IsNullOrEmpty(impactSpeedParameter))
            impact.setParameterByName(impactSpeedParameter, impactSpeed);
        impact.start();
        impact.release(); // frees itself when it finishes playing
    }

    void Set(string parameter, float value)
    {
        var result = music.setParameterByName(parameter, value);
        if (result != FMOD.RESULT.OK)
            Debug.LogWarning($"[ClimbMusic] Could not set '{parameter}': {result}. Check the parameter name in FMOD Studio and rebuild banks.");
    }

    void SetState(State next)
    {
        if (logStateChanges && next != CurrentState)
            Debug.Log($"[ClimbMusic] {CurrentState} -> {next}");
        CurrentState = next;
    }
}