using System;
using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using MADTOM.Console;
using MADTOM.PluginContracts;

namespace MADTOM.Studio.Android;

[Application]
public class MainApplication : AvaloniaAndroidApplication<App>
{
    public MainApplication(IntPtr handle, JniHandleOwnership transfer)
        : base(handle, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        return base.CustomizeAppBuilder(builder)
            .WithInterFont()
            .WithUnicodeFontFallbacks();
    }
}
