using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

// Streams a camera's view to the Python app so the Unity scene can be shown inside its UI.
//
// Protocol (TCP, default port 8788): for every frame send
//     [4 bytes: JPEG length, big-endian][JPEG bytes]
// The Python app connects and keeps only the newest frame. Frames are only captured
// while at least one client is connected, so it costs nothing when the app isn't running.
public class FrameStreamer : MonoBehaviour
{
    [SerializeField] private Camera sourceCamera;          // empty = Camera.main
    [SerializeField] private int width = 640;
    [SerializeField] private int height = 480;             // 4:3 matches the app's view area
    [SerializeField, Range(1, 60)] private int fps = 30;
    [SerializeField, Range(10, 100)] private int jpegQuality = 75;
    [SerializeField] private int port = 8788;
    [SerializeField] private bool localOnly = true;        // untick to allow other machines

    private RenderTexture rt;
    private Texture2D readTex;
    private Camera streamCam;

    private TcpListener listener;
    private Thread acceptThread, sendThread;
    private readonly List<TcpClient> clients = new();
    private readonly object clientsLock = new();
    private byte[] latest;
    private readonly object frameLock = new();
    private readonly AutoResetEvent frameReady = new(false);
    private volatile bool running;
    private float nextCapture;

    private bool HasClients { get { lock (clientsLock) return clients.Count > 0; } }

    private void Awake()
    {
        // Keep streaming when the Unity window isn't focused (you'll be using the Python app).
        Application.runInBackground = true;
    }

    private void OnEnable()
    {
        // WebGL builds have no raw sockets or threads: the web page talks to Unity through WebBridge instead.
        if (Application.platform == RuntimePlatform.WebGLPlayer) { enabled = false; return; }

        if (sourceCamera == null) sourceCamera = Camera.main;
        if (sourceCamera == null) sourceCamera = FindAnyObjectByType<Camera>(); // no MainCamera tag? use any camera
        if (sourceCamera == null)
        {
            Debug.LogError("FrameStreamer needs a Source Camera: assign one, or add a camera to the scene.", this);
            enabled = false;
            return;
        }

        rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
        readTex = new Texture2D(width, height, TextureFormat.RGB24, false);

        // A dedicated child camera renders into the texture, so the normal Game view is untouched.
        var go = new GameObject("StreamCamera");
        go.transform.SetParent(sourceCamera.transform, false);
        streamCam = go.AddComponent<Camera>();
        streamCam.CopyFrom(sourceCamera);
        streamCam.targetTexture = rt;
        streamCam.rect = new Rect(0, 0, 1, 1);
        streamCam.aspect = (float)width / height;
        var listenerOnStreamCam = go.GetComponent<AudioListener>();
        if (listenerOnStreamCam != null) Destroy(listenerOnStreamCam); // avoid duplicate-listener warnings

        try
        {
            listener = new TcpListener(localOnly ? IPAddress.Loopback : IPAddress.Any, port);
            listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            listener.Start();
        }
        catch (SocketException e)
        {
            Debug.LogError($"FrameStreamer could not listen on port {port}: {e.Message}", this);
            listener = null;
            enabled = false;
            return;
        }

        running = true;
        acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "FrameStreamer.Accept" };
        sendThread = new Thread(SendLoop) { IsBackground = true, Name = "FrameStreamer.Send" };
        acceptThread.Start();
        sendThread.Start();
        Debug.Log($"FrameStreamer streaming {width}x{height} @ {fps} fps on port {port}");
    }

    private void OnDisable()
    {
        running = false;
        try { listener?.Stop(); } catch { }
        listener = null;
        frameReady.Set();

        lock (clientsLock)
        {
            foreach (var c in clients) { try { c.Close(); } catch { } }
            clients.Clear();
        }

        if (streamCam != null) Destroy(streamCam.gameObject);
        if (rt != null) { rt.Release(); Destroy(rt); }
        if (readTex != null) Destroy(readTex);
    }

    private void Update()
    {
        if (Time.unscaledTime < nextCapture || !HasClients) return;
        nextCapture = Time.unscaledTime + 1f / fps;

        // streamCam renders into rt every frame; read the finished image back.
        // ReadPixels stalls the GPU briefly but is simple and always correctly oriented.
        var previous = RenderTexture.active;
        RenderTexture.active = rt;
        readTex.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
        RenderTexture.active = previous;

        byte[] jpg = readTex.EncodeToJPG(jpegQuality);
        lock (frameLock) latest = jpg; // newest frame replaces any unsent one
        frameReady.Set();
    }

    private void AcceptLoop()
    {
        while (running)
        {
            TcpClient client;
            try { client = listener.AcceptTcpClient(); }
            catch { return; } // listener stopped

            client.NoDelay = true;
            client.SendTimeout = 1000; // a stuck client must not block the others
            lock (clientsLock) clients.Add(client);
            Debug.Log($"FrameStreamer: app connected ({client.Client.RemoteEndPoint}). Frames will be sent now.");
        }
    }

    private void SendLoop()
    {
        var header = new byte[4];
        bool loggedFirst = false;
        while (running)
        {
            frameReady.WaitOne(200);
            byte[] frame;
            lock (frameLock) { frame = latest; latest = null; }
            if (frame == null) continue;

            header[0] = (byte)(frame.Length >> 24);
            header[1] = (byte)(frame.Length >> 16);
            header[2] = (byte)(frame.Length >> 8);
            header[3] = (byte)frame.Length;

            TcpClient[] snapshot;
            lock (clientsLock) snapshot = clients.ToArray();
            foreach (var c in snapshot)
            {
                try
                {
                    var ns = c.GetStream();
                    ns.Write(header, 0, 4);
                    ns.Write(frame, 0, frame.Length);
                    if (!loggedFirst)
                    {
                        loggedFirst = true;
                        Debug.Log($"FrameStreamer: first frame sent ({frame.Length} bytes).");
                    }
                }
                catch
                {
                    lock (clientsLock) clients.Remove(c);
                    try { c.Close(); } catch { }
                }
            }
        }
    }
}
