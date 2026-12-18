# BinaryVibrance.Kaldra.Hosting.iOS

The iPhone and iPad host for the [Kaldra engine](https://github.com/AtomicBlom/Kaldra): a scene whose view is a `CAMetalLayer`,
the Metal backend (`BinaryVibrance.Kaldra.Backend.Metal`) drawing to it, and frames paced by the display on the main
thread. An app needs no code of its own for it: `KaldraApplication.Run(new MyGame(), args)` from `Main`
starts it, as on a desktop.

It needs iOS 15. An app built with the Kaldra SDK for `net11.0-ios` takes it on its own. The app's `Info.plist` must have a
`UIApplicationSceneManifest`, as `samples/HelloTriangle/Platforms/iOS/Info.plist` does.

An app that asks for HDR output (`EngineSettings.HdrOutput`) gets it on iOS 16 or later, on a screen that can show more
than SDR white (`UIScreen.PotentialEdrHeadroom` above 1), as the desktop host gives it only on a monitor in HDR. The frame
is then extended linear sRGB in half floats, where 1.0 is the screen's SDR white. Elsewhere the host turns the request
off before the engine is made, with a warning in the device's log, and `IRenderContext.HdrOutput` is false.

## Building

The C# compiles on any machine with the `ios` workload. Making the app takes a Mac with the Xcode the workload asks for; on
Windows, `dotnet publish` says it made an `.ipa` and makes none. The `iOS` workflow does it on a GitHub-hosted Mac.

## What it doesn't do yet

Keyboards (the on-screen one and a real one), pointers and game controllers. The Metal backend draws meshes, compute and draw
lists (and so Vysara UI), and takes captures (`RequestCapture`), but has no GPU timing. Touches, the Apple Pencil, the safe
area and the clipboard are there.
