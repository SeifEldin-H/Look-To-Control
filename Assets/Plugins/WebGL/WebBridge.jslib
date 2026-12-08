// Put this file at Assets/Plugins/WebGL/WebBridge.jslib
// It lets C# call into the page that hosts the WebGL build.
mergeInto(LibraryManager.library, {
  // Unity -> page: a device changed state. json is {"id":"lamp_floor","state":"on"}
  WebBridge_StateChanged: function (jsonPtr) {
    var json = UTF8ToString(jsonPtr);
    if (typeof window.onUnityState === "function") window.onUnityState(json);
  },

  // Unity -> page: the scene has started and can receive commands.
  WebBridge_Ready: function () {
    if (typeof window.onUnityReady === "function") window.onUnityReady();
  }
});
