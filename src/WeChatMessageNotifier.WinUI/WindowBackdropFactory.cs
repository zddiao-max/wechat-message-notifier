using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml.Media;

namespace WeChatMessageNotifier.WinUI;

// Keeps both notifier surfaces on the lightweight wallpaper-driven Mica path.
// Mica reuses a wallpaper capture instead of continuously sampling and
// blurring whatever window happens to be behind the surface. The fallback is
// used only where Mica is unavailable, and still needs no app-side render loop.
internal static class WindowBackdropFactory
{
    internal static SystemBackdrop CreateWallpaperMica()
    {
        // Base is deliberately used instead of BaseAlt. Microsoft documents
        // BaseAlt as the stronger desktop-wallpaper tint variant; Base keeps
        // the same low-cost Mica path with a calmer, Edge-like title bar.
        return MicaController.IsSupported()
            ? new MicaBackdrop { Kind = MicaKind.Base }
            : new DesktopAcrylicBackdrop();
    }
}
