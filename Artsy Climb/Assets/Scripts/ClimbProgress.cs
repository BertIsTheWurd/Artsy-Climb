using UnityEngine;

/// <summary>
/// The one place that measures how far up the player is, and feeds both the music
/// and the time of day:
///
///   Current (0..1): height right now          -> ClimbMusic (which resets itself after a fall)
///   Record  (0..1): highest point ever reached -> TimeOfDayController
///
/// Because the time of day follows the record, a fall freezes the evening where the
/// player got to. It only moves on once they climb past that point again.
///
/// Also starts/stops the music's climbing state when the player leaves or returns to
/// the floor, and triggers the summit. Falls and landings still come from the
/// climbing code (ClimbMusic.StartFalling / Land); this script just notes the height.
/// </summary>
[DisallowMultipleComponent]
public class ClimbProgress : MonoBehaviour
{
    [Header("References")]
    [Tooltip("XR Origin / rig root (at the feet). Moves up as the player climbs.")]
    public Transform rig;
    public SkyspaceGenerator skyspace;
    public TimeOfDayController timeOfDay;
    [Tooltip("Empty = ClimbMusic.Instance.")]
    public ClimbMusic music;

    [Header("Range")]
    [Tooltip("Eye height above the rig root. Progress is 1 when the eyes reach the oculus.")]
    public float eyeHeight = 1.6f;
    [Tooltip("Rig height above the floor (metres) that counts as having started climbing.")]
    [Min(0.01f)] public float startClimbHeight = 0.3f;
    [Tooltip("Progress at which the summit is reached.")]
    [Range(0.5f, 1f)] public float summitAt = 0.98f;

    [Header("Debug")]
    public bool logFalls = true;

    /// <summary>Height right now, 0 = floor, 1 = eyes at the oculus.</summary>
    public float Current { get; private set; }
    /// <summary>Highest point ever reached. Drives the time of day.</summary>
    public float Record { get; private set; }
    /// <summary>Highest point of the last attempt that ended in a fall.</summary>
    public float LastFallFrom { get; private set; }
    /// <summary>Highest point of the current attempt.</summary>
    public float AttemptPeak { get; private set; }

    ClimbMusic.State lastMusicState = ClimbMusic.State.Idle;

    void Update()
    {
        if (rig == null || skyspace == null) return;

        float floorY = skyspace.transform.position.y;
        float topY = skyspace.transform.TransformPoint(0f, skyspace.OculusHeight, 0f).y - eyeHeight;
        float heightAboveFloor = rig.position.y - floorY;

        Current = Mathf.InverseLerp(floorY, topY, rig.position.y);
        Record = Mathf.Max(Record, Current);

        if (timeOfDay != null) timeOfDay.SetProgress(Record);

        var m = music != null ? music : ClimbMusic.Instance;
        if (m != null) DriveMusic(m, heightAboveFloor);
    }

    void DriveMusic(ClimbMusic m, float heightAboveFloor)
    {
        var state = m.CurrentState;

        if (state == ClimbMusic.State.Idle && heightAboveFloor > startClimbHeight)
        {
            AttemptPeak = Current;
            m.StartClimbing();
        }
        else if (state == ClimbMusic.State.Climbing)
        {
            AttemptPeak = Mathf.Max(AttemptPeak, Current);
            m.SetProgress(Current);

            if (Current >= summitAt)
                m.ReachSummit();
            else if (heightAboveFloor < startClimbHeight * 0.5f) // climbed back down and stepped off
                m.StopClimbing();
        }

        // A fall ended this attempt (either a proper fall, or a short drop that landed straight away).
        bool fellNow = (state == ClimbMusic.State.Falling && lastMusicState != ClimbMusic.State.Falling)
                    || (state == ClimbMusic.State.Landed && lastMusicState == ClimbMusic.State.Climbing);
        if (fellNow)
        {
            LastFallFrom = AttemptPeak;
            if (logFalls)
                Debug.Log($"[ClimbProgress] Fell after reaching {AttemptPeak:P0} (record {Record:P0}). " +
                          $"Time of day holds until they climb past {Record:P0}.");
        }

        lastMusicState = m.CurrentState;
    }

    /// <summary>Start the experience over: the time of day eases back to the afternoon.</summary>
    public void ResetRecord()
    {
        Record = 0f;
        AttemptPeak = 0f;
        LastFallFrom = 0f;
    }
}