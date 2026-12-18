# BinaryVibrance.Kaldra.Hosting.iOS

The iPhone and iPad host for the [Kaldra engine](https://github.com/AtomicBlom/Kaldra): a scene whose view is a `CAMetalLayer`,
the Metal backend (`BinaryVibrance.Kaldra.Backend.Metal`) drawing to it, and frames paced by the display on the main
thread. An app needs no code of its own for it: `KaldraApplication.Run(new MyGame(), args)` from `Main`
starts it, as on a desktop.

It needs iOS 15. An app built with the Kaldra SDK for `net11.0-ios` takes it on its own. The app's `Info.plist` must have a
`UIApplicationSceneManifest`, as `samples/HelloTriangle/Platforms/iOS/Info.plist` does.

## Building

The C# compiles on any machine with the `ios` workload. Making the app takes a Mac with the Xcode the workload asks for; on
Windows, `dotnet publish` says it made an `.ipa` and makes none. The `iOS` workflow does it on a GitHub-hosted Mac.

## The on-screen keyboard

It works as on Android. The keyboard comes up while an input layer asks for text (`InputContext.RequestTextInput`, which
Vysara's layer does while a `TextBox` has focus) and goes when it stops. If the user puts it away while the app still
wants text, a tap brings it back. What it types arrives as text events. Its delete key arrives as Backspace and its Done key
as Enter, each pressed and released.

The view takes the text itself, as a `UITextInput`, so Chinese and Japanese input methods work: the text they mark while a
word is being composed reaches the app as it's typed, and is rewritten in place as it changes. A tap commits it. There are
no suggestions, autocorrection, automatic capitals or smart punctuation, because they would rewrite text the app holds and
the keyboard can't see.

The keyboard covers the view, which keeps its size. How much of the bottom of the view it covers reaches the app as
`KaldraApplication.InputPaneHeight`, in pixels, for laying the page out clear of it (`vysara:InputPane.AvoidsKeyboard` in
Vysara). That counts only the part over the view: a window that reaches down to the keyboard only partly hears that part,
and an iPad keyboard floating over the middle of the screen covers nothing.

The host doesn't know where the app draws its text field, so an input method's candidate list for a hardware keyboard opens
at the top-left of the view.

## A hardware keyboard

A Magic Keyboard, Smart Keyboard or Bluetooth keyboard sends its keys as on the desktop and Android, whether or not a text
field has focus: each key goes down once when it's pressed and up when it's let go, as the `Key` for its USB usage
(`UIKey.KeyCode`), so the layout doesn't change which key it is. Modifiers are keys too: Shift, Control, Option (as Alt) and
Command (as Super). What a key types arrives as text events. A held key repeats its text but not its key down, so a held
Backspace deletes once, as on the other hosts.

Each keystroke reaches the app once. While a text field has focus the view is the first responder: it sends the key, then
passes the press on to UIKit, whose text system types what it types through the view's `UITextInput`. The Backspace, Enter
or Tab the text system makes of a key already sent is that same keystroke, so it isn't sent again. While an input method is
composing, the keys are its own, as a desktop input method's are, and only modifiers reach the app. While no text is wanted
the view controller is the first responder. It isn't a text input, so the on-screen keyboard doesn't come up, and it sends
what each key types itself, except with Command or Control held.

When the app loses the user's attention (the app switcher, a call, going to the background) every key held is let go.

With a hardware keyboard the on-screen keyboard stays away while a field has focus. An iPad may show its shortcut bar along
the bottom instead, and `InputPaneHeight` is then what that covers.

The keys come from UIKit's presses (`pressesBegan`, `pressesEnded`, `pressesCancelled`) rather than the Game Controller
framework's `GCKeyboard`. Presses reach the first responder before the text system types anything from them, so the host
knows which Backspace or Enter is a key it already sent. `GCKeyboard` reports keys on their own, in no order with the text.

## What it doesn't do yet

Pointers (a trackpad's or mouse's cursor and buttons) and game controllers.

The Metal backend draws meshes, compute and draw lists (and so Vysara UI), and takes captures (`RequestCapture`), but has
no GPU timing, and draws the layer in SDR: its HDR output is offscreen only. Touches, the Apple Pencil, the on-screen and
hardware keyboards, the safe area and the clipboard are there.
