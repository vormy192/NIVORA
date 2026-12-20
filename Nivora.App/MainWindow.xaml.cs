using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Nivora.App.Services;
using Nivora.App.ViewModels;

namespace Nivora.App;

/// <summary>Window chrome and visual transitions only; all logic lives in the view models.</summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly AppServices _svc;

    public MainWindow(MainViewModel vm, AppServices svc)
    {
        InitializeComponent();
        _vm = vm;
        _svc = svc;
        DataContext = vm;
        vm.PropertyChanged += OnVmChanged;
        Loaded += (_, _) =>
        {
            ApplyAppearance();
            Dispatcher.BeginInvoke(MoveNavIndicator, System.Windows.Threading.DispatcherPriority.Loaded);
            StartAmbient();
        };
        StateChanged += (_, _) =>
        {
            Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            MaxIcon.Data = Geometry.Parse(WindowState == WindowState.Maximized ? "M2,0 H10 V8 M0,2 H8 V10 H0 Z" : "M0,0 H10 V10 H0 Z");
            UpdatePetals();
        };
        Activated += (_, _) => UpdatePetals();
        Deactivated += (_, _) => UpdatePetals();
        IsVisibleChanged += (_, _) => UpdatePetals();
        Motion.Changed += () => Dispatcher.BeginInvoke(StartAmbient);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        }
        catch { /* Windows 10: square corners */ }
    }

    public void ApplyAppearance()
    {
        var s = _svc.Settings;
        string? uri = s.BackgroundId switch
        {
            "kyoto_zen_mist" => "pack://application:,,,/Assets/Backgrounds/kyoto_zen_mist.jpg",
            "none" => null,
            _ => "pack://application:,,,/Assets/Backgrounds/sakura_kyoto_river.jpg",
        };
        if (uri is null) BgImage.Source = null;
        else
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(uri);
            bmp.DecodePixelWidth = 1920;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            BgImage.Source = bmp;
        }
        BgImage.Opacity = Math.Clamp(s.BackgroundOpacity, 0, 1);
        UpdatePetals();
    }

    private void UpdatePetals() =>
        Petals.IsActive = _svc.Settings.PetalsEnabled && IsVisible && IsActive && WindowState != WindowState.Minimized;

    private void StartAmbient()
    {
        if (Motion.Enabled)
        {
            var pulse = new DoubleAnimation(1, 2.2, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever };
            LivePulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
            LivePulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
            LivePulse.BeginAnimation(OpacityProperty, new DoubleAnimation(0.45, 0, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever });
            var ken = new DoubleAnimation(1.04, 1.10, TimeSpan.FromSeconds(40)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            BgScale.BeginAnimation(ScaleTransform.ScaleXProperty, ken);
            BgScale.BeginAnimation(ScaleTransform.ScaleYProperty, ken);
        }
        else
        {
            LivePulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            LivePulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            LivePulse.BeginAnimation(OpacityProperty, null);
            BgScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            BgScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        }
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.CurrentPage))
        {
            MoveNavIndicator();
            PlayPageTransition();
        }
        else if (e.PropertyName == nameof(MainViewModel.Dialog) && _vm.Dialog is not null)
        {
            DialogCard.RenderTransformOrigin = new Point(0.5, 0.5);
            var scale = new ScaleTransform(0.96, 0.96);
            DialogCard.RenderTransform = scale;
            Motion.To(scale, ScaleTransform.ScaleXProperty, 1, 200);
            Motion.To(scale, ScaleTransform.ScaleYProperty, 1, 200);
            Motion.To(DialogHost, OpacityProperty, 1, 160, 0);
        }
        else if (e.PropertyName == nameof(MainViewModel.Toast) && _vm.Toast is not null)
        {
            var t = new TranslateTransform(0, 14);
            ToastHost.RenderTransform = t;
            Motion.To(t, TranslateTransform.YProperty, 0, 220);
            Motion.To(ToastHost, OpacityProperty, 1, 200, 0);
        }
    }

    private void PlayPageTransition()
    {
        Motion.To(PageHost, OpacityProperty, 1, 220, 0);
        Motion.To(PageShift, TranslateTransform.YProperty, 0, 240);
        if (Motion.Enabled) PageShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = Motion.EaseOut });
        Motion.To(Header, OpacityProperty, 1, 200, 0.2);
    }

    private void MoveNavIndicator()
    {
        var selected = _vm.NavItems.FirstOrDefault(n => n.IsSelected);
        if (selected is null) return;
        if (NavList.ItemContainerGenerator.ContainerFromItem(selected) is not FrameworkElement container) return;
        var radio = FindChild<RadioButton>(container);
        if (radio is null) return;
        var pos = radio.TransformToAncestor(NavHost).Transform(new Point(0, 0));
        double y = pos.Y + 1;
        bool first = NavHighlight.Opacity == 0;
        if (first || !Motion.Enabled)
        {
            NavHighlightY.BeginAnimation(TranslateTransform.YProperty, null);
            NavIndicatorY.BeginAnimation(TranslateTransform.YProperty, null);
            NavHighlightY.Y = y;
            NavIndicatorY.Y = y + 9;
            NavHighlight.Opacity = 1;
            NavIndicator.Opacity = 1;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        NavHighlightY.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, TimeSpan.FromMilliseconds(230)) { EasingFunction = ease });
        NavIndicatorY.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y + 9, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) return t;
            if (FindChild<T>(child) is T found) return found;
        }
        return null;
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
