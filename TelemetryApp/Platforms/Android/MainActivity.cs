using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using AndroidX.Core.View;

namespace TelemetryApp;

[Activity(
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ScreenOrientation = ScreenOrientation.Landscape,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        if (Window is not { } window)
            return;

        window.AddFlags(WindowManagerFlags.KeepScreenOn);

        // Usa também a faixa da câmera; sem isto sobra uma tarja preta em um dos lados.
        if (OperatingSystem.IsAndroidVersionAtLeast(28) && window.Attributes is { } attributes)
        {
            attributes.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
            window.Attributes = attributes;
        }

        HideSystemBars();
    }

    protected override void OnResume()
    {
        base.OnResume();
        LinkService.IsAppVisible = true;
        LinkService.Start();
    }

    protected override void OnStop()
    {
        LinkService.IsAppVisible = false;
        base.OnStop();
    }

    // O Android traz as barras de volta depois de diálogos, notificações e troca de app.
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus)
            HideSystemBars();
    }

    private void HideSystemBars()
    {
        if (Window is not { } window)
            return;

        WindowCompat.SetDecorFitsSystemWindows(window, false);
        if (WindowCompat.GetInsetsController(window, window.DecorView) is { } controller)
        {
            controller.SystemBarsBehavior = WindowInsetsControllerCompat.BehaviorShowTransientBarsBySwipe;
            controller.Hide(WindowInsetsCompat.Type.SystemBars());
        }
    }
}
