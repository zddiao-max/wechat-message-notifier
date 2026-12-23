using System;
using System.IO;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;

namespace WeChatMessageNotifier.WinUI;

public sealed partial class SettingsWindow : Window
{
    private readonly SettingsLaunchArguments launchArguments;
    private readonly SettingsDocument settings;
    private readonly AppWindow appWindow;
    private ResponsiveLayoutMode? cardsLayoutMode;
    private bool? compactHeader;

    internal SettingsWindow(SettingsLaunchArguments launchArguments)
    {
        this.launchArguments = launchArguments;
        settings = new SettingsDocument(launchArguments.SettingsPath);
        InitializeComponent();

        var hwnd = WindowNative.GetWindowHandle(this);
        appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(hwnd));
        appWindow.Resize(new SizeInt32(920, 760));

        var iconPath = Path.Combine(AppContext.BaseDirectory, "WeChatMessageNotifier.WinUI.ico");
        if (File.Exists(iconPath))
        {
            appWindow.SetIcon(iconPath);
        }

        // A standard Windows caption area keeps minimize/maximize/close out
        // of the responsive header. Extending content into the caption area
        // caused the status InfoBar to overlap those system buttons.
        ExtendsContentIntoTitleBar = false;
        // Mica follows the desktop wallpaper while avoiding the continuous
        // behind-window sampling that Desktop Acrylic uses.
        SystemBackdrop = WindowBackdropFactory.CreateWallpaperMica();

        RootGrid.SizeChanged += RootGrid_SizeChanged;
        LoadSettings();
        ApplyResponsiveCardsLayout(RootGrid.ActualWidth);
        ApplyResponsiveHeaderLayout(RootGrid.ActualWidth);
    }

    private void LoadSettings()
    {
        try
        {
            settings.Load();
            ServiceKeywordsTextBox.Text = string.Join(Environment.NewLine, settings.ServiceAccountAllowKeywords);
            OfficialKeywordsTextBox.Text = string.Join(Environment.NewLine, settings.OfficialAccountAllowKeywords);
            GroupKeywordsTextBox.Text = string.Join(Environment.NewLine, settings.GroupChatBlockKeywords);
            PrivacyModeToggle.IsOn = settings.PrivacyMode;
            ApplyMonitoringState();
        }
        catch (Exception exception)
        {
            StateInfoBar.Severity = InfoBarSeverity.Error;
            StateInfoBar.Title = string.Empty;
            StateInfoBar.Message = "无法读取本地设置：" + exception.Message;
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            settings.SetValues(
                ServiceKeywordsTextBox.Text,
                OfficialKeywordsTextBox.Text,
                GroupKeywordsTextBox.Text,
                PrivacyModeToggle.IsOn);
            settings.SaveAtomically();
            SaveHintText.Text = "已保存。提醒器会在下一次轮询中读取新规则。";
            ApplyMonitoringState();
        }
        catch (Exception exception)
        {
            StateInfoBar.Severity = InfoBarSeverity.Error;
            StateInfoBar.Title = string.Empty;
            StateInfoBar.Message = "保存失败：" + exception.Message;
        }
    }

    private void ApplyMonitoringState()
    {
        var monitoringState = string.IsNullOrWhiteSpace(launchArguments.MonitoringState)
            ? "状态：未检测到微信"
            : launchArguments.MonitoringState;
        var connected = monitoringState.IndexOf("已连接微信", StringComparison.Ordinal) >= 0;

        StateInfoBar.Title = string.Empty;
        StateInfoBar.Message = monitoringState;
        // WinUI's Error template is a pale red surface in the light theme;
        // Success remains the existing pale green connected-state surface.
        StateInfoBar.Severity = connected
            ? InfoBarSeverity.Success
            : InfoBarSeverity.Error;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveCardsLayout(e.NewSize.Width);
        ApplyResponsiveHeaderLayout(e.NewSize.Width);
    }

    // At narrow widths, put the live status below the title instead of
    // compressing the Chinese window title into one character per line.
    // Existing XAML controls are moved between Grid cells; none are created
    // or added during resize.
    private void ApplyResponsiveHeaderLayout(double availableWidth)
    {
        var targetCompact = UiLayoutPolicy.UseCompactSettingsHeader(availableWidth);
        if (compactHeader == targetCompact)
        {
            return;
        }

        compactHeader = targetCompact;
        HeaderGrid.ColumnDefinitions.Clear();
        HeaderGrid.RowDefinitions.Clear();

        if (targetCompact)
        {
            HeaderGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
            HeaderGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            HeaderGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            PlaceHeaderElement(HeaderTextPanel, 0, 0);
            PlaceHeaderElement(StateInfoBar, 1, 0);
            StateInfoBar.HorizontalAlignment = HorizontalAlignment.Stretch;
            StateInfoBar.Margin = new Thickness(0, 12, 0, 0);
            return;
        }

        HeaderGrid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = new GridLength(1, GridUnitType.Star)
        });
        HeaderGrid.ColumnDefinitions.Add(new ColumnDefinition
        {
            Width = GridLength.Auto
        });
        HeaderGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        PlaceHeaderElement(HeaderTextPanel, 0, 0);
        PlaceHeaderElement(StateInfoBar, 0, 1);
        StateInfoBar.HorizontalAlignment = HorizontalAlignment.Right;
        StateInfoBar.Margin = new Thickness(0);
    }

    private static void PlaceHeaderElement(FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, 1);
    }

    // WinUI measures in device-independent pixels, so these breakpoints remain
    // readable on 100% through 200% monitors. Existing controls move between
    // Grid cells; no card or editor is recreated while the user resizes.
    private void ApplyResponsiveCardsLayout(double availableWidth)
    {
        var targetMode = UiLayoutPolicy.SelectSettingsMode(availableWidth);
        if (cardsLayoutMode == targetMode)
        {
            return;
        }

        cardsLayoutMode = targetMode;
        CardsGrid.ColumnDefinitions.Clear();
        CardsGrid.RowDefinitions.Clear();

        switch (targetMode)
        {
            case ResponsiveLayoutMode.ThreeColumns:
                AddColumns(3);
                AddRows(1);
                PlaceCard(ServiceKeywordsCard, 0, 0, 1);
                PlaceCard(OfficialKeywordsCard, 0, 1, 1);
                PlaceCard(GroupKeywordsCard, 0, 2, 1);
                break;

            case ResponsiveLayoutMode.TwoColumns:
                AddColumns(2);
                AddRows(2);
                PlaceCard(ServiceKeywordsCard, 0, 0, 1);
                PlaceCard(OfficialKeywordsCard, 0, 1, 1);
                PlaceCard(GroupKeywordsCard, 1, 0, 2);
                break;

            default:
                AddColumns(1);
                AddRows(3);
                PlaceCard(ServiceKeywordsCard, 0, 0, 1);
                PlaceCard(OfficialKeywordsCard, 1, 0, 1);
                PlaceCard(GroupKeywordsCard, 2, 0, 1);
                break;
        }
    }

    private void AddColumns(int count)
    {
        for (var index = 0; index < count; index++)
        {
            CardsGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
        }
    }

    private void AddRows(int count)
    {
        for (var index = 0; index < count; index++)
        {
            CardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
    }

    private static void PlaceCard(FrameworkElement card, int row, int column, int columnSpan)
    {
        Grid.SetRow(card, row);
        Grid.SetColumn(card, column);
        Grid.SetColumnSpan(card, columnSpan);
    }
}
