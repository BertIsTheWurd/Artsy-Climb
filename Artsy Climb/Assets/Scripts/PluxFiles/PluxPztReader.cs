using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

// GUI-free reader for ONE analog PLUX channel with a PZT (piezo respiration) sensor.
// No CSV: the values are exposed as properties so other scripts can use them while the game runs.
//
// Put this on an empty GameObject (and REMOVE PluxDataLogger / Hybrid8Test: only one PluxDeviceManager may exist).
// Needs: PluxDeviceManager.cs, UnityThreadHelper.cs, the UnityThreading folder and the plux_unity_interface plugin.
//
// Use from other scripts, for example:
//   float v = PluxPztReader.Instance.BreathLevel;       // 0.25 - 1, follows the chest in real time
//   float r = PluxPztReader.Instance.BreathRateValue;   // 0.25 - 1, slow breathing = low, fast breathing = high
public class PluxPztReader : MonoBehaviour
{
    public static PluxPztReader Instance { get; private set; }

    [Header("Device")]
    [Tooltip("Search domain: BTH (classic Bluetooth), BLE (Bluetooth Low Energy) or USB.")]
    public string domain = "BTH";

    [Tooltip("MAC address (or a part of it) of the device to use. Leave empty to use the first device found.")]
    public string deviceMacAddress = "";

    [Tooltip("Scan, connect and start reading automatically in Start().")]
    public bool startAutomatically = true;

    [Tooltip("Seconds to wait before scanning again if no device was found or the connection failed. 0 = do not retry.")]
    public float retryDelaySeconds = 5f;

    [Header("Acquisition")]
    [Tooltip("The port the PZT sensor is plugged into (1-8). In the PLUX Hybrid-8 example the analog channel is CH8.")]
    [Range(1, 8)] public int channelPort = 1;

    [Tooltip("Samples per second. Breathing is very slow, so 100 is plenty.")]
    public int samplingRate = 100;

    [Tooltip("Resolution in bits (8 or 16). 16 bit gives raw values 0-65535.")]
    public int resolution = 16;

    [Header("Output range")]
    public float outputMin = 0.30f;
    public float outputMax = 1f;

    [Header("Breath level (follows the chest in real time)")]
    [Tooltip("Turn on if the level goes DOWN when you breathe in.")]
    public bool invertSignal = false;

    [Tooltip("Smoothing of the raw signal in seconds (removes noise). Higher = smoother but slower.")]
    public float smoothingSeconds = 0.25f;

    [Tooltip("The min/max of the signal is learned over roughly this many seconds. After starting, the level settles after a few breaths.")]
    public float calibrationWindowSeconds = 15f;

    [Tooltip("If the learned min-to-max range is smaller than this fraction of full scale, the signal is treated as flat (no breathing).")]
    public float minSignalRangeFraction = 0.005f;

    [Header("Breath rate (breathing frequency)")]
    [Tooltip("Breathing frequency in Hz that gives the lowest output value. 0.1 Hz = 6 breaths per minute.")]
    public float rateAtMinOutputHz = 0.15f;

    [Tooltip("Breathing frequency in Hz that gives the highest output value. 0.5 Hz = 30 breaths per minute.")]
    public float rateAtMaxOutputHz = 0.35f;

    [Tooltip("Breaths closer together than this are ignored as noise.")]
    public float minBreathPeriodSeconds = 1f;

    [Tooltip("If there is no breath for this long, the breath rate is reset to 'not detected'.")]
    public float maxBreathPeriodSeconds = 15f;

    [Tooltip("Seconds it takes SmoothedRateValue to glide from the previous value to a new one.")]
    public float rateTransitionSeconds = 2f;

    [Header("Debug")]
    [Tooltip("Print the values to the Unity console.")]
    public bool printToConsole = false;

    [Tooltip("Seconds between each console print.")]
    public float printIntervalSeconds = 0.5f;

    // ---------------- Values for other scripts ----------------

    // Latest raw value from the sensor (0-65535 at 16 bit, 0-255 at 8 bit).
    public int RawValue { get; private set; }

    // outputMin - outputMax. Low = chest empty, high = chest full. Follows the breathing in real time.
    public float BreathLevel { get; private set; }

    // Breathing frequency in Hz (0.25 Hz = one breath every 4 seconds). 0 = not detected yet.
    public float BreathFrequencyHz { get; private set; }

    public float BreathsPerMinute { get { return BreathFrequencyHz * 60f; } }

    public bool HasBreathRate { get { return BreathFrequencyHz > 0f; } }

    // The breathing frequency translated to outputMin - outputMax. Equals outputMin while no rate is detected.
    public float BreathRateValue { get; private set; }

    // BreathRateValue, but it glides to each new value over rateTransitionSeconds instead of jumping. Use this in the game.
    public float SmoothedRateValue { get; private set; }

    // True when samples arrived within the last second.
    public bool IsReceiving { get { return samplesReceived > 0 && Time.unscaledTime - lastSampleRealtime < 1f; } }

    // ---------------- Internal state ----------------

    private const float HighThreshold = 0.6f;
    private const float LowThreshold = 0.4f;
    private const int PeriodsToAverage = 2;

    private PluxDeviceManager pluxDevManager;
    private bool acquiring;
    private bool shutDown;
    private int activeSamplingRate = 100;
    private float fullScale = 65535f;

    private int samplesReceived;
    private float acquisitionStartTime = -1f;
    private float lastSampleRealtime;
    private bool noDataWarned;
    private float nextPrintTime;

    private bool hasLastSeq;
    private int lastSeq;

    private bool filterInitialised;
    private float smoothed;
    private float envMin;
    private float envMax;
    private bool isHigh;
    private double lastBreathTime = -1.0;
    private readonly Queue<float> periods = new Queue<float>();
    private float rateTweenFrom;
    private float rateTweenTarget;
    private float rateTweenTimer;

    /**
     * =================================================================================
     * ============================= Unity events ======================================
     * =================================================================================
     */

    private void Awake()
    {
        Instance = this;
        ResetCalibration();
        SmoothedRateValue = outputMin;
        rateTweenFrom = outputMin;
        rateTweenTarget = outputMin;
    }

    private void Start()
    {
        try
        {
            pluxDevManager = new PluxDeviceManager(OnScanResults, OnConnectionDone, OnAcquisitionStarted, OnDataReceived, OnEventDetected, OnExceptionRaised);

            // Creates a log file from the PLUX API in the root of the project (useful for debugging).
            pluxDevManager.WelcomeFunctionUnity();
        }
        catch (DllNotFoundException)
        {
            Debug.LogError("PLUX: plux_unity_interface.dll was not found (or one of the DLLs it depends on is missing). Put it, and all DLLs next to it in the PLUX repo, in Assets/Plugins, enable Editor + Windows x86_64 in the Inspector, and restart Unity.");
            pluxDevManager = null;
            enabled = false;
            return;
        }
        catch (Exception exc)
        {
            Debug.LogError("PLUX: could not create the device manager: " + exc);
            pluxDevManager = null;
            enabled = false;
            return;
        }

        if (startAutomatically)
        {
            StartScan();
        }
    }

    private void Update()
    {
        UpdateSmoothedRate();
        // Warn if the acquisition was started but no sample has arrived after a few seconds.
        if (acquiring && samplesReceived == 0 && !noDataWarned && acquisitionStartTime >= 0f && Time.unscaledTime - acquisitionStartTime > 5f)
        {
            noDataWarned = true;
            Debug.LogWarning("PLUX: no samples received 5 seconds after the acquisition started. Check that the PZT sensor is plugged into port " + channelPort + ", that the device is still on and not used by another app, and look for red errors in the Console.");
        }

        if (printToConsole && acquiring && samplesReceived > 0 && Time.unscaledTime >= nextPrintTime)
        {
            nextPrintTime = Time.unscaledTime + Mathf.Max(0.05f, printIntervalSeconds);

            string rate = HasBreathRate
                ? string.Format(CultureInfo.InvariantCulture, "{0:F1} breaths/min ({1:F3} Hz)", BreathsPerMinute, BreathFrequencyHz)
                : "not detected yet";

            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "PLUX PZT | raw {0} | level {1:F2} | breathing {2} | rate value {3:F2} (smoothed {4:F2})",
                RawValue, BreathLevel, rate, BreathRateValue, SmoothedRateValue));
        }
    }

    private void OnApplicationQuit()
    {
        Shutdown();
    }

    private void OnDestroy()
    {
        Shutdown();
        if (Instance == this) Instance = null;
    }

    /**
     * =================================================================================
     * ============================= Public methods ====================================
     * =================================================================================
     */

    private void UpdateSmoothedRate()
    {
        // New target: start a new glide from wherever the value is right now.
        if (!Mathf.Approximately(BreathRateValue, rateTweenTarget))
        {
            rateTweenFrom = SmoothedRateValue;
            rateTweenTarget = BreathRateValue;
            rateTweenTimer = 0f;
        }

        rateTweenTimer += Time.deltaTime;
        float t = rateTransitionSeconds > 0f ? Mathf.Clamp01(rateTweenTimer / rateTransitionSeconds) : 1f;
        SmoothedRateValue = Mathf.Lerp(rateTweenFrom, rateTweenTarget, Mathf.SmoothStep(0f, 1f, t));
    }

    // Starts the scan -> connect -> acquisition chain.
    public void StartScan()
    {
        if (shutDown || pluxDevManager == null) return;

        Debug.Log("PLUX: scanning for devices (" + domain + ")...");
        pluxDevManager.GetDetectableDevicesUnity(new List<string> { domain });
    }

    // Stops the acquisition. The device stays connected.
    public void StopReading()
    {
        acquiring = false;

        try
        {
            if (pluxDevManager != null && pluxDevManager.IsAcquisitionInProgress())
            {
                pluxDevManager.StopAcquisitionUnity();
            }
        }
        catch (Exception exc)
        {
            Debug.LogWarning("PLUX: error while stopping the acquisition: " + exc.Message);
        }
    }

    // Forgets the learned min/max and the detected breath rate. Call it if the sensor was moved or readjusted.
    [ContextMenu("Reset Calibration")]
    public void ResetCalibration()
    {
        filterInitialised = false;
        isHigh = false;
        lastBreathTime = -1.0;
        periods.Clear();
        BreathFrequencyHz = 0f;
        BreathLevel = Mathf.Lerp(outputMin, outputMax, 0.5f);
        BreathRateValue = outputMin;
    }

    /**
     * =================================================================================
     * ============================= PLUX callbacks ====================================
     * =================================================================================
     */

    // All callbacks below are invoked on the Unity main thread (PluxDeviceManager dispatches them).

    private void OnScanResults(List<string> devices)
    {
        if (shutDown) return;

        if (devices.Count == 0)
        {
            Debug.LogWarning("PLUX: no devices found.");
            RetryScan();
            return;
        }

        string chosen = devices[0];
        if (!string.IsNullOrEmpty(deviceMacAddress))
        {
            chosen = devices.Find(d => d.IndexOf(deviceMacAddress, StringComparison.OrdinalIgnoreCase) >= 0);
            if (chosen == null)
            {
                Debug.LogWarning("PLUX: device '" + deviceMacAddress + "' was not found. Devices found: " + string.Join(", ", devices));
                RetryScan();
                return;
            }
        }

        Debug.Log("PLUX: connecting to " + chosen);
        pluxDevManager.PluxDev(chosen);
    }

    private void OnConnectionDone(bool connected)
    {
        if (shutDown) return;

        if (!connected)
        {
            Debug.LogWarning("PLUX: it was not possible to connect to the device.");
            RetryScan();
            return;
        }

        Debug.Log("PLUX: connected.");
        BeginAcquisition();
    }

    private void OnAcquisitionStarted(bool acquisitionStatus, bool exceptionRaised = false, string exceptionMessage = "")
    {
        if (acquisitionStatus)
        {
            Debug.Log("PLUX: acquisition started on port " + channelPort + ". Waiting for the first sample...");
        }
        else
        {
            acquiring = false;
            Debug.LogError("PLUX: it was not possible to start the acquisition. " + (exceptionRaised ? exceptionMessage : "Try the scan/connect/start workflow again."));
        }
    }

    private void OnDataReceived(int nSeq, int[] data)
    {
        if (shutDown || !acquiring) return;
        if (data == null || data.Length == 0) return;

        if (samplesReceived == 0)
        {
            Debug.Log("PLUX: first sample received (nSeq " + nSeq + ", " + data.Length + " value(s) per sample, raw value " + data[0] + ").");
            if (data.Length != 1)
            {
                Debug.LogWarning("PLUX: expected 1 value per sample (one channel) but received " + data.Length + ". Only the first value is used.");
            }
        }

        samplesReceived++;
        lastSampleRealtime = Time.unscaledTime;

        // Time comes from the sample number, NOT from Time.time: samples arrive in bursts (once per frame).
        float dt = hasLastSeq ? Mathf.Max(0f, (nSeq - lastSeq) / (float)activeSamplingRate) : 0f;
        hasLastSeq = true;
        lastSeq = nSeq;

        ProcessSample(nSeq / (double)activeSamplingRate, dt, data[0]);
    }

    private void OnEventDetected(PluxDeviceManager.PluxEvent pluxEvent)
    {
        PluxDeviceManager.PluxDisconnectEvent disconnectEvent = pluxEvent as PluxDeviceManager.PluxDisconnectEvent;
        if (disconnectEvent != null)
        {
            Debug.LogError("PLUX: the connection to the device was interrupted (" + disconnectEvent.reason + ").");

            acquiring = false;
            if (pluxDevManager != null)
            {
                pluxDevManager.StopAcquisitionUnity(-1);
            }
        }
    }

    private void OnExceptionRaised(int exceptionCode, string exceptionDescription)
    {
        Debug.LogWarning("PLUX exception " + exceptionCode + ": " + exceptionDescription);
    }

    /**
     * =================================================================================
     * ============================= Signal processing =================================
     * =================================================================================
     */

    private void ProcessSample(double time, float dt, int raw)
    {
        RawValue = raw;
        float x = invertSignal ? fullScale - raw : raw;

        if (!filterInitialised)
        {
            smoothed = x;
            envMin = x;
            envMax = x;
            filterInitialised = true;
        }
        else
        {
            // Low-pass filter to remove noise.
            float a = smoothingSeconds > 0f ? 1f - Mathf.Exp(-dt / smoothingSeconds) : 1f;
            smoothed += (x - smoothed) * a;

            // Min/max follower: jumps out instantly, drifts back slowly. Lets the range adapt to the person and the sensor strap.
            float d = calibrationWindowSeconds > 0f ? 1f - Mathf.Exp(-dt / calibrationWindowSeconds) : 1f;
            envMax = smoothed > envMax ? smoothed : envMax + (smoothed - envMax) * d;
            envMin = smoothed < envMin ? smoothed : envMin + (smoothed - envMin) * d;
        }

        float range = envMax - envMin;
        bool valid = range >= fullScale * minSignalRangeFraction;
        float norm = valid ? Mathf.Clamp01((smoothed - envMin) / range) : 0.5f;

        BreathLevel = Mathf.Lerp(outputMin, outputMax, norm);

        // Breath detection: one breath each time the normalised signal rises above the high threshold
        // (with hysteresis, so noise around the threshold is not counted twice).
        if (valid)
        {
            if (!isHigh && norm > HighThreshold)
            {
                isHigh = true;
                RegisterBreath(time);
            }
            else if (isHigh && norm < LowThreshold)
            {
                isHigh = false;
            }
        }

        // No breath for a long time: the rate is no longer known.
        if (lastBreathTime >= 0.0 && time - lastBreathTime > maxBreathPeriodSeconds && BreathFrequencyHz > 0f)
        {
            periods.Clear();
            BreathFrequencyHz = 0f;
        }

        BreathRateValue = HasBreathRate
            ? Mathf.Lerp(outputMin, outputMax, Mathf.InverseLerp(rateAtMinOutputHz, rateAtMaxOutputHz, BreathFrequencyHz))
            : outputMin;
    }

    private void RegisterBreath(double time)
    {
        if (lastBreathTime < 0.0)
        {
            lastBreathTime = time;
            return;
        }

        double period = time - lastBreathTime;

        // Too close to the previous breath: noise, ignore it.
        if (period < minBreathPeriodSeconds) return;

        lastBreathTime = time;

        // Long pause: start over instead of averaging in a huge period.
        if (period > maxBreathPeriodSeconds)
        {
            periods.Clear();
            BreathFrequencyHz = 0f;
            return;
        }

        periods.Enqueue((float)period);
        while (periods.Count > PeriodsToAverage) periods.Dequeue();

        float sum = 0f;
        foreach (float p in periods) sum += p;

        // Average over the last few breaths: frequency = 1 / average period.
        BreathFrequencyHz = periods.Count / sum;
    }

    /**
     * =================================================================================
     * ============================= Helpers ===========================================
     * =================================================================================
     */

    private void RetryScan()
    {
        if (retryDelaySeconds > 0f)
        {
            Invoke(nameof(StartScan), retryDelaySeconds);
        }
    }

    private void BeginAcquisition()
    {
        activeSamplingRate = Mathf.Max(1, samplingRate);
        int bits = resolution == 8 ? 8 : 16;
        fullScale = (1 << bits) - 1;

        // One analog channel: port = channelPort, no frequency divisor, channel mask 0x01 (one channel on that port).
        PluxDeviceManager.PluxSource source = new PluxDeviceManager.PluxSource(channelPort, 1, bits, 0x01);

        try
        {
            samplesReceived = 0;
            noDataWarned = false;
            hasLastSeq = false;
            acquisitionStartTime = Time.unscaledTime;
            ResetCalibration();

            acquiring = true;
            pluxDevManager.StartAcquisitionBySourcesUnity(activeSamplingRate, new PluxDeviceManager.PluxSource[] { source });
        }
        catch (Exception exc)
        {
            acquiring = false;
            Debug.LogError("PLUX: it was not possible to start the acquisition: " + exc.Message);
        }
    }

    private void Shutdown()
    {
        if (shutDown) return;
        shutDown = true;

        CancelInvoke();
        acquiring = false;

        try
        {
            // Stops a running acquisition first and then disconnects.
            if (pluxDevManager != null)
            {
                pluxDevManager.DisconnectPluxDev();
            }
        }
        catch (Exception)
        {
            Debug.Log("PLUX: device already disconnected when the application quit.");
        }
    }
}
