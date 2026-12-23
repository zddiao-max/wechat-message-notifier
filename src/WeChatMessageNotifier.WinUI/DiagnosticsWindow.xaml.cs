using System;
using System.IO;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT.Interop;

namespace WeChatMessageNotifier.WinUI;

public sealed partial class DiagnosticsWindow : Window
{
    private readonly SettingsLaunchArguments arguments;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(5) };

    internal DiagnosticsWindow(SettingsLaunchArguments arguments)
    {
        this.arguments = arguments;
        InitializeComponent();
        SystemBackdrop = WindowBackdropFactory.CreateWallpaperMica();
        var handle = WindowNative.GetWindowHandle(this);
        var appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(handle));
        appWindow.Resize(new SizeInt32(720, 650));
        var icon = Path.Combine(AppContext.BaseDirectory, "WeChatMessageNotifier.WinUI.ico");
        if (File.Exists(icon)) appWindow.SetIcon(icon);
        timer.Tick += Refresh;
        Closed += (_, _) => { timer.Stop(); timer.Tick -= Refresh; };
        Refresh(null, null);
        timer.Start();
    }

    private void Refresh(object? sender, object? args)
    {
        try
        {
            SnapshotText.Text = File.Exists(arguments.DiagnosticsPath)
                ? File.ReadAllText(arguments.DiagnosticsPath)
                : "等待提醒器提供运行统计。";
            if (File.Exists(arguments.DiagnosticsPath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(arguments.DiagnosticsPath) > TimeSpan.FromSeconds(20))
                SnapshotText.Text = "统计已超过 20 秒未更新，请确认提醒器仍在运行。\n\n" + SnapshotText.Text;
        }
        catch (IOException) { /* The next refresh retries an in-progress write. */ }
        catch (UnauthorizedAccessException) { SnapshotText.Text = "无法读取诊断快照。"; }
    }
    private void EnableDetails_Click(object sender, RoutedEventArgs args) => Send("enable-detailed-diagnostics");
    private void DisableDetails_Click(object sender, RoutedEventArgs args) => Send("disable-detailed-diagnostics");
    private void Send(string command)
    {
        try { TrayCommandStore.Write(arguments.CommandPath, command); }
        catch (IOException) { SnapshotText.Text = "命令暂未写入，请稍后再试。"; }
        catch (UnauthorizedAccessException) { SnapshotText.Text = "无法写入诊断命令。"; }
    }
}
