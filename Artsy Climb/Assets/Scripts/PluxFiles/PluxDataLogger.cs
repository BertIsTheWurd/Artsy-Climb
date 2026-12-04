using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

// GUI-free PLUX logger.
// Scans for a PLUX device, connects, starts a real-time acquisition and writes every sample to a CSV file.
// Put it on an empty GameObject. It needs the same files as Hybrid8Test did:
// PluxDeviceManager.cs, UnityThreadHelper.cs, the UnityThreading folder and the plux_unity_interface plugin.
public class PluxDataLogger : MonoBehaviour
{
    [Header("Device")]
    [Tooltip("Search domain: BTH (classic Bluetooth), BLE (Bluetooth Low Energy) or USB.")]
    public string domain = "BTH";

    [Tooltip("MAC address (or a part of it) of the device to use. Leave empty to use the first device found.")]
    public string deviceMacAddress = "";

    [Tooltip("Scan, connect and start logging automatically in Start(). If off, call StartScan() from another script.")]
    public bool startAutomatically = true;

    [Tooltip("Seconds to wait before scanning again if no device was found or the connection failed. 0 = do not retry.")]
    public float retryDelaySeconds = 5f;

    [Header("Acquisition")]
    [Tooltip("Samples per second per channel. Time in the CSV is calculated as nSeq / samplingRate.")]
    public int samplingRate = 100;

    [Tooltip("Resolution per sample in bits (8 or 16).")]
    public int resolution = 16;

    [Tooltip("Hybrid-8 only: LED intensity of the red LED on CH1 and CH2 (percent).")]
    [Range(0, 100)] public int redLedIntensityPercent = 50;

    [Tooltip("Hybrid-8 only: LED intensity of the infrared LED on CH1 and CH2 (percent).")]
    [Range(0, 100)] public int infraredLedIntensityPercent = 50;

    [Tooltip("Hybrid-8 only: also log the 9 IMU channels (3x ACC, 3x GYR, 3x MAG).")]
    public bool logImu = true;

    [Header("Logging")]
    [Tooltip("Column separator. Use ';' if Danish Excel puts everything in one column when opening the file.")]
    public string delimiter = ",";

    [Tooltip("Sub-folder inside Application.persistentDataPath where the CSV file is saved.")]
    public string folderName = "PluxLogs";

    [Tooltip("Base name of the CSV file (a timestamp is added automatically).")]
    public string fileName = "PluxLog";

    [Tooltip("How often (seconds) the file is flushed to disk. Lower = less data lost if Unity crashes.")]
    public float flushIntervalSeconds = 1f;

    [Tooltip("Also print one row per second to the Unity console.")]
    public bool logToConsole = false;

    private const int Hybrid8PID = 517;
    private const int BiosignalspluxPID = 513;
    private const int MaxLedIntensity = 255;

    // Order of the 9 IMU derivations selected by the 0x01FF channel mask.
    private static readonly string[] ImuColumns = { "ACC_X", "ACC_Y", "ACC_Z", "GYR_X", "GYR_Y", "GYR_Z", "MAG_X", "MAG_Y", "MAG_Z" };

    private PluxDeviceManager pluxDevManager;
    private StreamWriter writer;
    private readonly StringBuilder row = new StringBuilder(256);
    private string[] columnNames;
    private bool acquiring;
    private bool shutDown;
    private int activeSamplingRate = 100;
    private int firstSeq;
    private DateTime startClock;
    private float lastFlushTime;

    /**
     * =================================================================================
     * ============================= Unity events ======================================
     * =================================================================================
     */

    private void Start()
    {
        pluxDevManager = new PluxDeviceManager(OnScanResults, OnConnectionDone, OnAcquisitionStarted, OnDataReceived, OnEventDetected, OnExceptionRaised);

        // Creates a log file from the PLUX API in the root of the project (useful for debugging).
        pluxDevManager.WelcomeFunctionUnity();

        // Show right away where the CSV file will be saved (the file itself is created when the first sample arrives).
        Debug.Log("PLUX: CSV files will be saved in: " + GetFolder());

        if (startAutomatically)
        {
            StartScan();
        }
    }

    private void Update()
    {
        // Flush now and then instead of on every row (a row can arrive 1000 times per second).
        if (writer != null && Time.unscaledTime - lastFlushTime >= flushIntervalSeconds)
        {
            writer.Flush();
            lastFlushTime = Time.unscaledTime;
        }
    }

    private void OnApplicationQuit()
    {
        Shutdown();
    }

    private void OnDestroy()
    {
        Shutdown();
    }

    /**
     * =================================================================================
     * ============================= Public methods ====================================
     * =================================================================================
     */

    // Starts the scan -> connect -> acquisition chain.
    // The scan always runs first, because PluxDeviceManager.PluxDev() needs a finished scan before it can connect.
    public void StartScan()
    {
        if (shutDown || pluxDevManager == null) return;

        Debug.Log("PLUX: scanning for devices (" + domain + ")...");
        pluxDevManager.GetDetectableDevicesUnity(new List<string> { domain });
    }

    // Stops the acquisition and closes the CSV file. The device stays connected.
    public void StopLogging()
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

        CloseFile();
    }

    /**
     * =================================================================================
     * ============================= PLUX callbacks ====================================
     * =================================================================================
     */

    // All callbacks below are invoked on the Unity main thread (PluxDeviceManager dispatches them),
    // so the StreamWriter can be used without locks.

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
            Debug.Log("PLUX: acquisition started. Waiting for the first sample...");
        }
        else
        {
            acquiring = false;
            Debug.LogError("PLUX: it was not possible to start the acquisition. " + (exceptionRaised ? exceptionMessage : "Try the scan/connect/start workflow again."));
        }
    }

    private void OnDataReceived(int nSeq, int[] data)
    {
        // Samples can still arrive in the queue after the acquisition was stopped.
        if (!acquiring) return;

        // The file is created when the first sample arrives, so a failed start never leaves an empty file.
        if (writer == null)
        {
            OpenFile(nSeq, data.Length);
            if (writer == null)
            {
                StopLogging();
                return;
            }
        }

        // Time comes from the sample number, NOT from Time.time: samples arrive in bursts (once per frame),
        // so the arrival time is not the measurement time.
        double seconds = (nSeq - firstSeq) / (double)activeSamplingRate;

        row.Clear();
        row.Append(nSeq).Append(delimiter)
           .Append(seconds.ToString("F4", CultureInfo.InvariantCulture)).Append(delimiter)
           .Append(startClock.AddSeconds(seconds).ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture));

        for (int i = 0; i < data.Length; i++)
        {
            row.Append(delimiter).Append(data[i].ToString(CultureInfo.InvariantCulture));
        }

        writer.WriteLine(row.ToString());

        if (logToConsole && nSeq % activeSamplingRate == 0)
        {
            Debug.Log("PLUX " + row);
        }
    }

    private void OnEventDetected(PluxDeviceManager.PluxEvent pluxEvent)
    {
        PluxDeviceManager.PluxDisconnectEvent disconnectEvent = pluxEvent as PluxDeviceManager.PluxDisconnectEvent;
        if (disconnectEvent != null)
        {
            Debug.LogError("PLUX: the connection to the device was interrupted (" + disconnectEvent.reason + "). The CSV file is saved with the data collected so far.");

            acquiring = false;
            pluxDevManager.StopAcquisitionUnity(-1);
            CloseFile();
        }
    }

    private void OnExceptionRaised(int exceptionCode, string exceptionDescription)
    {
        Debug.LogWarning("PLUX exception " + exceptionCode + ": " + exceptionDescription);

        if (writer != null)
        {
            writer.Flush();
        }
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
        int productId = pluxDevManager.GetProductIdUnity();
        PluxDeviceManager.PluxSource[] sources = BuildSources(productId);

        if (sources == null)
        {
            Debug.LogError("PLUX: product id " + productId + " is not supported by this script. Add its sources in BuildSources() (copy them from StartButtonFunction in Hybrid8Test).");
            return;
        }

        columnNames = BuildColumnNames(productId, sources);
        activeSamplingRate = Mathf.Max(1, samplingRate);

        if (productId == Hybrid8PID)
        {
            SetLedIntensities();
        }

        try
        {
            acquiring = true;
            pluxDevManager.StartAcquisitionBySourcesUnity(activeSamplingRate, sources);
        }
        catch (Exception exc)
        {
            acquiring = false;
            Debug.LogError("PLUX: it was not possible to start the acquisition: " + exc.Message);
        }
    }

    // Same sources as in Hybrid8Test.StartButtonFunction(). The ORDER matters: it is the order of the values in each data row.
    private PluxDeviceManager.PluxSource[] BuildSources(int productId)
    {
        List<PluxDeviceManager.PluxSource> sources = new List<PluxDeviceManager.PluxSource>();

        if (productId == Hybrid8PID)
        {
            // CH1 and CH2: digital SpO2/fNIRS sensors (2 values each: RED, INFRARED).
            sources.Add(new PluxDeviceManager.PluxSource(1, 1, resolution, 0x03));
            sources.Add(new PluxDeviceManager.PluxSource(2, 1, resolution, 0x03));

            // CH8: analog sensor.
            sources.Add(new PluxDeviceManager.PluxSource(8, 1, resolution, 0x01));

            // CH11: internal IMU (9 derivations: 3xACC | 3xGYRO | 3xMAG).
            if (logImu)
            {
                sources.Add(new PluxDeviceManager.PluxSource(11, 1, resolution, 0x01FF));
            }
        }
        else if (productId == BiosignalspluxPID)
        {
            // CH1 and CH2: analog sensors.
            sources.Add(new PluxDeviceManager.PluxSource(1, 1, resolution, 0x01));
            sources.Add(new PluxDeviceManager.PluxSource(2, 1, resolution, 0x01));
        }
        else
        {
            return null;
        }

        return sources.ToArray();
    }

    private void SetLedIntensities()
    {
        // 8-bit values (0-255), defined as {RED, INFRARED}.
        int red = (int)(redLedIntensityPercent * (MaxLedIntensity / 100f));
        int infrared = (int)(infraredLedIntensityPercent * (MaxLedIntensity / 100f));
        int[] ledIntensities = { red, infrared };

        pluxDevManager.SetParameter(1, 0x03, ledIntensities);
        pluxDevManager.SetParameter(2, 0x03, ledIntensities);
    }

    // One column name per value in a data row, in the same order as the sources (and the bits in each channel mask).
    private static string[] BuildColumnNames(int productId, PluxDeviceManager.PluxSource[] sources)
    {
        List<string> names = new List<string>();

        foreach (PluxDeviceManager.PluxSource source in sources)
        {
            int activeBits = 0;
            for (int bit = 0; bit < 16; bit++)
            {
                if ((source.chMask & (1 << bit)) != 0) activeBits++;
            }

            for (int bit = 0; bit < 16; bit++)
            {
                if ((source.chMask & (1 << bit)) == 0) continue;

                if (productId == Hybrid8PID && source.port == 11 && bit < ImuColumns.Length)
                    names.Add(ImuColumns[bit]);
                else if (productId == Hybrid8PID && (source.port == 1 || source.port == 2))
                    names.Add("CH" + source.port + (bit == 0 ? "_RED" : "_INFRARED"));
                else if (activeBits == 1)
                    names.Add("CH" + source.port);
                else
                    names.Add("CH" + source.port + "_" + bit);
            }
        }

        return names.ToArray();
    }

    private void OpenFile(int firstSequenceNumber, int valuesPerSample)
    {
        firstSeq = firstSequenceNumber;
        startClock = DateTime.Now;

        // If the number of values does not match the expected columns, fall back to generic names instead of writing a wrong header.
        string[] names = columnNames;
        if (names == null || names.Length != valuesPerSample)
        {
            Debug.LogWarning("PLUX: expected " + (names == null ? 0 : names.Length) + " values per sample but received " + valuesPerSample + ". Using generic column names (V0, V1, ...).");
            names = new string[valuesPerSample];
            for (int i = 0; i < names.Length; i++) names[i] = "V" + i;
        }

        try
        {
            string folder = GetFolder();
            Directory.CreateDirectory(folder);

            string stamp = startClock.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
            string path = Path.Combine(folder, fileName + "_" + stamp + ".csv");

            writer = new StreamWriter(path, false, new UTF8Encoding(true)) { AutoFlush = false };
            writer.WriteLine("nSeq" + delimiter + "Time" + delimiter + "WallClock" + delimiter + string.Join(delimiter, names));
            lastFlushTime = Time.unscaledTime;

            Debug.Log("PLUX: logging data to: " + path);
        }
        catch (Exception exc)
        {
            writer = null;
            Debug.LogError("PLUX: could not create the CSV file: " + exc.Message);
        }
    }

    private void CloseFile()
    {
        if (writer == null) return;

        writer.Flush();
        writer.Close();
        writer = null;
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

        CloseFile();
    }

    // Same location in the Editor and in a build, like DataTracker.
    private string GetFolder()
    {
        return Path.Combine(Application.persistentDataPath, folderName);
    }

    // Right-click the component header in the Inspector -> "Open Log Folder"
    [ContextMenu("Open Log Folder")]
    private void OpenLogFolder()
    {
        string folder = GetFolder();
        Directory.CreateDirectory(folder);
        Application.OpenURL("file://" + folder);
    }
}