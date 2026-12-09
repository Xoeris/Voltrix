using Microsoft.Extensions.DependencyInjection;

// The linked HIDE and Medialux sources expect two things from their own apps. Filewave supplies just those here.

namespace Medialux
{
    internal static class App
    {
        private static IServiceProvider? _services;

        public static IServiceProvider Services => _services ??= new ServiceCollection()
            .AddSingleton(_ => Core.AppSettings.Load())
            .AddSingleton<Core.MediaGalleryService>()
            .BuildServiceProvider();
    }
}

namespace HIDE.Services
{
    /// <summary>Only <see cref="Theme.Initialize"/> reads this; the in-app editor stays on HIDE's dark colours.</summary>
    internal static class SettingsService
    {
        public static string GetString(string key, string fallback) => fallback;
    }
}
