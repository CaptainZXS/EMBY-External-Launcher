# Emby Remote Android App

Android WebView remote for Emby External Launcher.

## Integration

- The app sends **logical action IDs** with `{"type":"command","command":"play.toggle"}`.
  Windows looks up the user's saved key binding in **Settings → Remote Controls**
  and injects that key combination into the currently focused application.
- The Windows server pushes `{"type":"bindings","commands":{...}}` whenever bindings are
  saved, so the Android UI updates its shortcut hints without rebuilding the APK.
- The **Mouse** button opens a full-screen touchpad over the entire screen:
  - move finger = relative Windows cursor movement (batched with `requestAnimationFrame`)
  - tap = left click, double tap = double click
  - hold = press-and-hold drag (`leftDown`, move, `leftUp`)
  - two-finger vertical drag = mouse wheel scroll
  - dedicated **Right click** control and **Exit** button
- Mouse messages use the separate protocol `{"type":"mouse","action":"...", ...}`.
  Supported actions: `move` (`dx`,`dy`), `leftClick`, `rightClick`, `doubleClick`,
  `middleClick`, `leftDown`, `leftUp`, `rightDown`, `rightUp`, `wheel` (`delta`).
- Discovery uses UDP 8765 (`who is EmbyLauncherRemote?`) through a native Kotlin
  bridge, and sign-in uses the Emby account form against the in-process Windows server.

## Build

Requirements: JDK 17–21, Android SDK platform 36, build-tools 35+, Gradle 8.14+.

```powershell
$env:JAVA_HOME = 'C:\Users\DELL\Tools\jdk21\jdk-21.0.13.1+2'
$env:ANDROID_HOME = 'C:\Users\DELL\Tools\android-sdk'
$env:ANDROID_SDK_ROOT = 'C:\Users\DELL\Tools\android-sdk'
cd android
gradle --offline --no-daemon assembleDebug
```

Output:

`android/app/build/outputs/apk/debug/app-debug.apk`

The repository integration build is copied to:

`artifacts/apk/EmbyRemote-debug.apk`
