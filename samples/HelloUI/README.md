# HelloUI: one Kaldra app on the desktop, Android and iOS

A Vysara XAML page (a tap counter, a slider, a text box, a checkbox, and the GPU and runtime it is on) over a backdrop drawn by the app's own Slang shader. The same `HelloUIApp` builds three ways:

| Build | Output | Host |
|---|---|---|
| `-f net11.0` | a desktop exe | `BinaryVibrance.Kaldra.Hosting.Desktop` (GLFW window) |
| `-f net11.0-android` | an APK (CoreCLR) | `BinaryVibrance.Kaldra.Hosting.Android` (`KaldraActivity`) |
| `-p:KaldraHelloUIIOS=true` | an iPhone and iPad app (`net11.0-ios`, Metal) | `BinaryVibrance.Kaldra.Hosting.iOS` |

Only the entry point differs: `Platforms/Desktop/Program.cs`, which iOS shares, or `Platforms/Android/MainActivity.cs`. The page lays out at `KaldraApplication.DisplayScale`, so it keeps one physical size on a 100% monitor, a 200% tablet and a phone.

## Desktop

```bash
dotnet run --project samples/HelloUI -f net11.0
```

## Android

Needs the `android` workload (`dotnet workload install android`) and a device with **Vulkan 1.3** (most phones from Android 13 on; the manifest declares it, so a store would keep the app off others). Turn on USB debugging on the phone, connect it, and check it is listed:

```bash
adb devices
```

**Debug build, installed and started in one step.** Debug uses fast deployment, so the assemblies are pushed beside the APK rather than inside it. Install it this way, not with `adb install`:

```bash
dotnet build samples/HelloUI -f net11.0-android -t:Run
```

**Release build** (trimmed, ReadyToRun, everything inside the APK), installed with adb:

```bash
dotnet build samples/HelloUI -f net11.0-android -c Release
```

```bash
adb install -r samples/HelloUI/bin/Release/net11.0-android/com.atomicblom.kaldra.helloui-Signed.apk
```

**Logs.** The host logs under the tag `Kaldra` (bring-up, device, size, display scale, and any failure), and the engine's own log lines arrive on the app's stdout:

```bash
adb logcat -v brief Kaldra:V DOTNET:V AndroidRuntime:E vulkan:V *:S
```

A failure is also shown on the screen in place of the frame, with its stack trace.

## iPhone and iPad

iOS is a switch rather than a third target framework, so the desktop and Android builds never need the `ios` workload. Building for iOS needs a Mac with the `ios` workload (`dotnet workload install ios`) and the Xcode that workload asks for; the `iOS` workflow pins a pair that work together. Slang's package carries `slangc` for Windows alone, so give the build a macOS one from a [Slang release](https://github.com/shader-slang/slang/releases) with `-p:SlangCompiler`, as the workflow does. It runs on iOS 15 and later.

**Simulator.** Build, then install and start it on a booted simulator; `--console` shows the app's stdout, where the host logs (`Kaldra ran its first frame`, or what failed):

```bash
dotnet build samples/HelloUI -c Release -r iossimulator-arm64 -p:KaldraHelloUIIOS=true -p:SlangCompiler=/path/to/slangc
```

```bash
xcrun simctl install booted samples/HelloUI/bin/Release/net11.0-ios/iossimulator-arm64/HelloUI.app
```

```bash
xcrun simctl launch --console booted com.atomicblom.kaldra.helloui
```

The simulator tries both keyboards: **I/O › Keyboard › Connect Hardware Keyboard** (⇧⌘K) makes the Mac's keyboard a hardware keyboard, and **Toggle Software Keyboard** (⌘K) brings the on-screen one back while it is connected.

**Device.** An app on a phone or tablet must be signed by an Apple account the device trusts, with a provisioning profile for `com.atomicblom.kaldra.helloui` (or for an app id of your own: change `ApplicationId` in `HelloUI.csproj`). The `iOS` workflow keeps an unsigned `.ipa` as its `hello-ui-ios` artifact, for signing with your own account. This makes the same one:

```bash
dotnet publish samples/HelloUI -c Release -r ios-arm64 -p:KaldraHelloUIIOS=true -p:SlangCompiler=/path/to/slangc -p:EnableCodeSigning=false
```

Leave out `-p:EnableCodeSigning=false` and give your signing identity and profile (`-p:CodesignKey`, `-p:CodesignProvision`) to have the build sign it instead. The device build is trimmed; SharpGLTF's trim warnings (IL2026), from a part of `BinaryVibrance.Kaldra.Assets` this app never calls, stay warnings there.

A failure is shown on the screen in place of the frame, with its stack trace.

## What to check on a device

- It starts and shows the card centred over the gradient, at a comfortable physical size: the card is 360 layout units wide, about 6 cm.
- Tapping **Tap me** counts. Dragging the slider moves it and updates its label. The checkbox toggles.
- Tapping the text box brings up the on-screen keyboard, the keyboard line says how much of the screen it covers, and the card scrolls so the box stays above it. What is typed goes into the box. The keyboard goes when the box loses focus.
- The device line names the GPU and the backend, and the runtime line says `.NET 11` on `Arm64`.

On Android, also:

- Rotating the phone resizes and re-centres the page. The page stays upright: the compositor rotates the frame. Pre-rotation, which would save that compositor pass, is not done yet.
- Pressing Home and coming back resumes where it was, with the counter kept. The engine let its surface go and took the new one (`IReattachableSurface`); the log shows `surface detached` and `surface attached`.

On an iPhone or iPad, also:

- Rotating resizes and re-centres the page, which keeps clear of the notch or Dynamic Island and the home indicator.
- Going to the Home Screen and coming back resumes where it was, with the counter kept, and the lifecycle line counts the suspension.
- With a hardware keyboard (a Magic Keyboard, a Bluetooth keyboard, or the Mac's in the simulator), each key reaches the readout line (`Key down`, `Typed`, `Key up`) whether or not the text box has focus, and the on-screen keyboard stays away while the box has focus; what is typed goes into the box. The on-screen keyboard's delete key reaches the readout as `Backspace`.
- A Japanese or Chinese input method shows the word being composed in the box as it is typed, and a tap commits it.
- Escape does nothing: iOS gives an app no way to leave.
