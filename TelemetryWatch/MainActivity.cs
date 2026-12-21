using Android.Content.PM;
using Android.Views;

namespace TelemetryWatch;

[Activity(MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTop)]
public sealed class MainActivity : Activity
{
    private DeckView? _deck;
    private PhoneLink? _link;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        var deck = new DeckView(this);
        var link = new PhoneLink(this);
        link.SnapshotReceived += deck.Show;
        link.StateChanged += state =>
        {
            deck.Show(state);

            // A tela só fica acesa enquanto há dados chegando; sem eles, apaga sozinha e poupa a bateria.
            if (state == LinkState.Live)
                Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
            else
                Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        };
        deck.CommandRequested += command => _ = link.SendAsync(command);

        _deck = deck;
        _link = link;
        SetContentView(deck);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _link?.Start();
    }

    protected override void OnPause()
    {
        _link?.Stop();
        base.OnPause();
    }
}
