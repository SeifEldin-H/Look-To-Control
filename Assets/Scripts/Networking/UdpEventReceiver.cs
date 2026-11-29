using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

// Receives the events sent by look_to_control_ui.py over UDP and forwards them
// to the CommandRouter as ordinary commands.
//
// The Python app sends one JSON datagram per action to 127.0.0.1:<UNITY_UDP_PORT>:
//   {"event":"device_action","device_id":"lights","action":"turn_on","state":"On",
//    "source":"blink","timestamp_utc":"..."}
//
// Python device ids -> Unity Object Ids are set in the Mappings list below.
// Ids with no mapping are passed through unchanged, so you can also just name
// your SmartObjects' Object Ids exactly like the Python ones.
public class UdpEventReceiver : MonoBehaviour
{
    [Serializable]
    public class DeviceMapping
    {
        public string pythonId;
        public string unityId;
    }

    [SerializeField] private int port = 9000; // must equal UNITY_UDP_PORT used to start the Python app
    [SerializeField] private CommandRouter router; // optional: found automatically if empty

    [SerializeField]
    private List<DeviceMapping> mappings = new()
    {
        new DeviceMapping { pythonId = "lights",    unityId = "lamp_floor" },
        new DeviceMapping { pythonId = "tv",        unityId = "tv_wall" },
        new DeviceMapping { pythonId = "speaker",   unityId = "speaker" },
        new DeviceMapping { pythonId = "fan",       unityId = "fan_ceiling" },
        new DeviceMapping { pythonId = "door_lock", unityId = "door_lock" },
    };

    // Only the fields we use; JsonUtility ignores the rest of the message.
    [Serializable]
    private class DeviceEvent
    {
        public string device_id;
        public string action;
        public string source;
    }

    private readonly ConcurrentQueue<string> inbound = new();
    private UdpClient udp;
    private Thread thread;
    private volatile bool running;

    private void Awake()
    {
        if (router == null)
            router = FindAnyObjectByType<CommandRouter>();
        if (router == null)
        {
            Debug.LogError("UdpEventReceiver needs a CommandRouter in the scene.", this);
            enabled = false;
        }
    }

    private void OnEnable()
    {
        try
        {
            // Loopback only: the Python app runs on the same machine.
            udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        }
        catch (SocketException e)
        {
            Debug.LogError($"UdpEventReceiver could not bind UDP port {port}: {e.Message}", this);
            udp = null;
            return;
        }

        running = true;
        thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "UdpEventReceiver" };
        thread.Start();
        Debug.Log($"UdpEventReceiver listening on 127.0.0.1:{port}");
    }

    private void OnDisable()
    {
        running = false;
        try { udp?.Close(); } catch { }
        udp = null;
        while (inbound.TryDequeue(out _)) { }
    }

    private void ReceiveLoop()
    {
        var remote = new IPEndPoint(IPAddress.Any, 0);
        while (running)
        {
            try
            {
                byte[] data = udp.Receive(ref remote);
                inbound.Enqueue(Encoding.UTF8.GetString(data));
            }
            catch (SocketException) { if (!running) return; }   // closed, or transient error
            catch (ObjectDisposedException) { return; }          // closed
        }
    }

    // Unity APIs may only be used on the main thread, so handle messages here.
    private void Update()
    {
        while (inbound.TryDequeue(out var json))
            Dispatch(json);
    }

    private void Dispatch(string json)
    {
        DeviceEvent ev;
        try { ev = JsonUtility.FromJson<DeviceEvent>(json); }
        catch (Exception) { ev = null; }

        if (ev == null || string.IsNullOrEmpty(ev.device_id) || string.IsNullOrEmpty(ev.action))
        {
            Debug.LogWarning($"[UdpEventReceiver] Unparseable event: {json}", this);
            return;
        }

        string action = TranslateAction(ev.action);
        if (action == null)
        {
            Debug.LogWarning($"[UdpEventReceiver] '{ev.device_id}': action '{ev.action}' isn't supported yet.", this);
            return;
        }

        string unityId = MapId(ev.device_id);
        Debug.Log($"[UdpEventReceiver] {ev.device_id}/{ev.action} (from {ev.source}) -> {unityId}/{action}", this);
        router.HandleJson(JsonUtility.ToJson(new Command { id = unityId, action = action }));
    }

    private string MapId(string pythonId)
    {
        foreach (var m in mappings)
            if (m.pythonId == pythonId && !string.IsNullOrEmpty(m.unityId))
                return m.unityId;
        return pythonId; // pass through unchanged
    }

    // Python action names -> the on/off/toggle actions SmartObject understands.
    // For the door lock, "on" means locked and "off" means unlocked.
    private static string TranslateAction(string action)
    {
        switch (action)
        {
            case "turn_on":
            case "lock":
                return "on";
            case "turn_off":
            case "unlock":
                return "off";
            case "toggle":
                return "toggle";
            default:
                return null; // e.g. "set_temperature": there's no thermostat object yet
        }
    }
}
