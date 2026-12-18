using HelloUI;

using BinaryVibrance.Kaldra.Core.Hosting;

// The entry point on the desktop and on iOS, where KaldraApplication.Run hands the process to UIKit. On Android, Android
// starts the app through MainActivity instead.
KaldraApplication.Run(new HelloUIApp(), args);
