using System.Runtime.InteropServices;
using UnityEngine;

// The link between the web page and the Unity scene in a WebGL build.
//
//   page -> Unity : unityInstance.SendMessage("WebBridge", "ReceiveCommand", json)
//   Unity -> page : window.onUnityState(json) / window.onUnityReady()   (see WebBridge.jslib)
//
// Setup: put this on a GameObject (it renames itself to "WebBridge", which is the name the
// page's SendMessage call targets) and keep your CommandRouter in the scene. The messages use
// the same JSON as everything else: {"id":"lamp_floor","action":"toggle"}.
public class WebBridge : MonoBehaviour
{
    [SerializeField] private CommandRouter router; // optional: found automatically if empty

#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")] private static extern void WebBridge_StateChanged(string json);
    [DllImport("__Internal")] private static extern void WebBridge_Ready();
#else
    // In the editor / other platforms there is no page, so just log what would be sent.
    private static void WebBridge_StateChanged(string json) => Debug.Log($"[WebBridge] -> page: {json}");
    private static void WebBridge_Ready() => Debug.Log("[WebBridge] ready (no page attached)");
#endif

    private void Awake()
    {
        gameObject.name = "WebBridge"; // the page sends messages to this exact name
        if (router == null) router = FindAnyObjectByType<CommandRouter>();
        if (router == null) Debug.LogError("WebBridge needs a CommandRouter in the scene.", this);

#if UNITY_WEBGL && !UNITY_EDITOR
        // By default Unity swallows every key press, which would stop the page (and Esc) working.
        WebGLInput.captureAllKeyboardInput = false;
#endif
    }

    private void OnEnable() => SmartObject.StateChanged += OnStateChanged;
    private void OnDisable() => SmartObject.StateChanged -= OnStateChanged;

    // Tell the page the scene is running (the page then syncs its device states into Unity).
    private void Start() => WebBridge_Ready();

    // Called by the page: SendMessage("WebBridge", "ReceiveCommand", "{\"id\":...}")
    public void ReceiveCommand(string json)
    {
        if (router != null) router.HandleJson(json);
    }

    // Called by the page if it wants every object's current state: {"states":[...]}
    public void RequestSnapshot()
    {
        if (router != null) WebBridge_StateChanged(router.SnapshotJson());
    }

    private void OnStateChanged(SmartObject obj)
    {
        var msg = new StateMessage { id = obj.Id, state = obj.IsOn ? "on" : "off" };
        WebBridge_StateChanged(JsonUtility.ToJson(msg));
    }
}
