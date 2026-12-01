using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
#endif

/// <summary>
/// Keyboard stand-in for the climbing structure, so the music can be tested in the Editor.
///   C          start climbing
///   Up / Down  hold to raise/lower climb height
///   F          fall off
///   L          land (hit the floor)
///   T          reach the top
///   X          step off at the bottom (stop climbing without falling)
///   R          reset everything
/// Remove or disable this component once the real climbing code calls ClimbMusic.
/// </summary>
public class ClimbMusicDebug : MonoBehaviour
{
    [SerializeField] ClimbMusic music;
    [Tooltip("How fast the fake climb height changes while holding Up/Down (per second).")]
    [SerializeField] float climbSpeed = 0.15f;
    [Tooltip("Fake impact speed sent on landing (m/s).")]
    [SerializeField] float fakeImpactSpeed = 6f;

    float height; // 0..1

    void Update()
    {
        if (music == null) music = ClimbMusic.Instance;
        if (music == null) return;

        // The rig doesn't actually move during keyboard testing, so the fall has to be
        // faked over time (drives the music speed-up and the dome darkening).
        music.SimulateFall = true;

        if (Down("c", "c")) { height = 0f; music.StartClimbing(); }
        if (Down("f", "f")) music.StartFalling();
        if (Down("l", "l")) music.Land(fakeImpactSpeed);
        if (Down("t", "t")) music.ReachSummit();
        if (Down("x", "x")) { height = 0f; music.StopClimbing(); }
        if (Down("r", "r")) { height = 0f; music.ResetMusic(); }

        if (music.CurrentState == ClimbMusic.State.Climbing)
        {
            if (Held("upArrow", "up"))     height += climbSpeed * Time.deltaTime;
            if (Held("downArrow", "down")) height -= climbSpeed * Time.deltaTime;
            height = Mathf.Clamp01(height);
            music.SetProgress(height);
        }
    }

    void OnDisable()
    {
        if (music != null) music.SimulateFall = false; // hand control back to the real rig height
    }

    void OnGUI()
    {
        if (music == null) return;
        GUI.Label(new Rect(10, 10, 600, 25),
            $"State: {music.CurrentState}   Height: {height:0.00}   Progress sent: {music.Progress:0.00}");
        GUI.Label(new Rect(10, 30, 600, 25),
            "C climb | Up/Down height | F fall | L land | T top | X step off | R reset");
    }

    // Works with both the new Input System and the legacy Input Manager.
    static bool Down(string newName, string legacyName)
    {
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        return kb != null && ((KeyControl)kb[newName]).wasPressedThisFrame;
#else
        return Input.GetKeyDown(legacyName);
#endif
    }

    static bool Held(string newName, string legacyName)
    {
#if ENABLE_INPUT_SYSTEM
        var kb = Keyboard.current;
        return kb != null && ((KeyControl)kb[newName]).isPressed;
#else
        return Input.GetKey(legacyName);
#endif
    }
}