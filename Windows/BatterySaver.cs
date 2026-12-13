using System.Windows;

namespace Plume;

/// <summary>
/// Économiseur de batterie (« Battery Saver » d'Opera GX) : sur batterie, les onglets cachés s'endorment plus
/// vite, les fonds d'écran animés et la musique d'ambiance s'arrêtent.
/// </summary>
public static class BatterySaver
{
    public static bool Active { get; private set; }
    public static event Action? Changed;

    public static bool OnBattery => SystemParameters.PowerLineStatus == PowerLineStatus.Offline;

    public static void Update()
    {
        bool active = App.Settings.BatterySaverMode switch
        {
            "on" => true,
            "off" => false,
            _ => OnBattery,
        };
        if (active == Active) return;
        Active = active;
        Changed?.Invoke();
    }
}
