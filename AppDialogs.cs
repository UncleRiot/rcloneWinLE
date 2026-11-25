using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RcloneWinLE.Core;

namespace RcloneWinLE;

// ANCHOR THEMED_DIALOGS: all application-owned modal prompts and path selectors
// use the application-wide Fluent theme. Never invoke native MessageBox or shell
// file dialogs: they can resolve a different theme than the current app preference.
internal static class AppDialogs
{
    public static Window CreateWindow(Window? owner, string title)
    {
        bool hasOwner = owner?.IsVisible == true;
        var window = new Window
        {
            Title = title,
            WindowStartupLocation = hasOwner ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = !hasOwner,
            ResizeMode = ResizeMode.NoResize
        };
        if (hasOwner) window.Owner = owner;
        window.SetResourceReference(FrameworkElement.StyleProperty, typeof(Window));
        return window;
    }

    public static MessageBoxResult Show(string text, string title, MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage image = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None) =>
        Show(Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive), text, title, buttons, image, defaultResult);

    public static MessageBoxResult Show(Window? owner, string text, string title,
        MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        var window = CreateWindow(owner, title);
        window.Width = Math.Min(520, SystemParameters.WorkArea.Width * 0.94);
        window.SizeToContent = SizeToContent.Height;
        window.MaxHeight = SystemParameters.WorkArea.Height * 0.94;
        MessageBoxResult[] choices = buttons switch
        {
            MessageBoxButton.OKCancel => [MessageBoxResult.OK, MessageBoxResult.Cancel],
            MessageBoxButton.YesNo => [MessageBoxResult.Yes, MessageBoxResult.No],
            MessageBoxButton.YesNoCancel => [MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel],
            _ => [MessageBoxResult.OK]
        };
        // Closing or Escape must never approve a confirmation.
        MessageBoxResult result = choices[^1];
        if (!choices.Contains(defaultResult)) defaultResult = choices[0];
        var root = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        Button? defaultButton = null;
        foreach (MessageBoxResult choice in choices)
        {
            var button = new Button { Content = L.Text(choice switch
            {
                MessageBoxResult.Yes => "Yes", MessageBoxResult.No => "No", MessageBoxResult.Cancel => "Cancel", _ => "DialogOK"
            }), MinWidth = 84, IsDefault = choice == defaultResult };
            button.Click += (_, _) => { result = choice; window.DialogResult = true; };
            actions.Children.Add(button);
            if (choice == defaultResult) defaultButton = button;
        }
        var body = new DockPanel { LastChildFill = true };
        var icon = CreateSeverityIcon(image);
        if (icon is not null)
        {
            DockPanel.SetDock(icon, Dock.Left);
            body.Children.Add(icon);
        }
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(new ScrollViewer { Content = message, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = Math.Max(80, SystemParameters.WorkArea.Height * 0.70) });
        root.Children.Add(body);
        window.Content = root;
        window.Loaded += (_, _) => defaultButton?.Focus();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; window.DialogResult = false; }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                try { Clipboard.SetText(title + Environment.NewLine + text); }
                catch (System.Runtime.InteropServices.ExternalException) { }
                e.Handled = true;
            }
        };
        window.ShowDialog();
        return result;
    }

    private static FrameworkElement? CreateSeverityIcon(MessageBoxImage image)
    {
        if (image == MessageBoxImage.None) return null;
        string geometry = image switch
        {
            MessageBoxImage.Warning => "M 12,2 L 23,22 H 1 Z M 12,8 V 14 M 12,18 H 12.1",
            MessageBoxImage.Error => "M 12,1 A 11,11 0 1 0 12,23 A 11,11 0 1 0 12,1 M 7,7 L 17,17 M 17,7 L 7,17",
            MessageBoxImage.Question => "M 12,1 A 11,11 0 1 0 12,23 A 11,11 0 1 0 12,1 M 8,8 C 8,3 17,4 16,9 C 16,12 12,12 12,15 M 12,18 H 12.1",
            _ => "M 12,1 A 11,11 0 1 0 12,23 A 11,11 0 1 0 12,1 M 12,10 V 18 M 12,6 H 12.1"
        };
        var icon = new System.Windows.Shapes.Path { Data = Geometry.Parse(geometry), Width = 28, Height = 28,
            Stretch = Stretch.Uniform, StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
        icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, image switch
        {
            MessageBoxImage.Warning => "SystemFillColorCautionBrush", MessageBoxImage.Error => "SystemFillColorCriticalBrush",
            _ => "TextFillColorPrimaryBrush"
        });
        AutomationProperties.SetName(icon, L.Text(image switch
        {
            MessageBoxImage.Warning => "DialogWarning", MessageBoxImage.Error => "Error",
            MessageBoxImage.Question => "DialogQuestion", _ => "DialogInformation"
        }));
        return icon;
    }
}
