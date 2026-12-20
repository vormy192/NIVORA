using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using NivoraSetup.Engine;

namespace NivoraSetup
{
    public partial class MainWindow : Window
    {
        // ───────────── state ─────────────
        private readonly SetupArgs _args = App.Args;
        private readonly bool _uninstall = App.Mode == SetupMode.Uninstall;
        private FrameworkElement _currentPage;
        private bool _busy, _allowClose, _completed;
        private CancellationTokenSource _cts;
        private InstallOptions _options = new InstallOptions();
        private string _uninstallDir;

        private double _target, _display;
        private TimeSpan _lastFrame;
        private bool _progressLoop;

        private readonly DispatcherTimer _proverbTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.6) };
        private int _proverbIndex;
        private TaskCompletionSource<bool> _modalTcs;

        private readonly List<Border> _stepBars = new List<Border>();

        private static readonly IEasingFunction Out = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 };
        private static readonly IEasingFunction OutSoft = new CubicEase { EasingMode = EasingMode.EaseOut };
        private static readonly IEasingFunction InOut = new SineEase { EasingMode = EasingMode.EaseInOut };

        private static readonly string[][] Proverbs =
        {
            new[] { "一期一会", "Каждая встреча — единственная в жизни." },
            new[] { "継続は力なり", "Постоянство — это сила." },
            new[] { "花鳥風月", "Цветы, птицы, ветер и луна — красота природы." },
            new[] { "温故知新", "Изучая старое, познаёшь новое." },
            new[] { "明鏡止水", "Ясное зеркало, спокойная вода — чистый разум." },
            new[] { "石の上にも三年", "Терпение и труд всё перетрут." },
        };

        public MainWindow()
        {
            InitializeComponent();
            SourceInitialized += (s, e) => Native.ApplyModernFrame(this);
            Loaded += OnLoaded;
            Closing += OnClosing;
            Closed += (s, e) =>
            {
                if (_uninstall && _completed && _args.Preview == null) InstallEngine.ScheduleSelfDelete();
            };
            PreviewKeyDown += OnKey;
            _proverbTimer.Tick += (s, e) => NextProverb();
        }

        // ═════════════════════════════ Startup choreography ═════════════════════════════

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            BackPetals.MouseSource = Root;
            FrontPetals.MouseSource = Root;
            UpdateFrostViewbox();
            WashiPanel.SizeChanged += (s, a) => UpdateFrostViewbox();

            BuildLetters(BrandLetters, "NIVORA", 15, (FontFamily)FindResource("UiFont"), FontWeights.SemiBold, Brushes.White, 3.2);
            BuildLetters(TitleLetters, "NIVORA", 50, (FontFamily)FindResource("DisplayFont"), FontWeights.Light, (Brush)FindResource("InkBrush"), 9);
            BuildFeatures();
            BuildSteps(_uninstall ? 3 : 4);
            BrandSub.Text = "ニヴォラ  ·  v" + Product.Version;

            if (_uninstall)
            {
                BgImage.Opacity = 0;
                BgImageAlt.Opacity = 1;
            }

            // Window + camera
            Anim(Root, OpacityProperty, 1, 450, 0, OutSoft, 0);
            Anim(BgIntroScale, ScaleTransform.ScaleXProperty, 1, 2800, 0, Out, 1.22);
            Anim(BgIntroScale, ScaleTransform.ScaleYProperty, 1, 2800, 0, Out, 1.22);

            // Slow living background (Ken Burns, mist, light)
            Loop(BgKenScale, ScaleTransform.ScaleXProperty, 1, 1.085, 26);
            Loop(BgKenScale, ScaleTransform.ScaleYProperty, 1, 1.085, 26);
            Loop(BgPan, TranslateTransform.XProperty, 0, -34, 31);
            Loop(BgPan, TranslateTransform.YProperty, 0, -14, 23);
            Loop(Mist1, TranslateTransform.XProperty, -140, 170, 38);
            Loop(Mist2, TranslateTransform.XProperty, 140, -170, 47);
            Loop(DawnGlow, OpacityProperty, 0.55, 0.95, 7);
            WatermarkSpin.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(12, 372, TimeSpan.FromSeconds(240)) { RepeatBehavior = RepeatBehavior.Forever });

            // Shoji-like reveal of the washi panel
            PanelClip.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(new Rect(410, 0, 410, 600), new Rect(0, 0, 410, 600), TimeSpan.FromMilliseconds(1100))
            { BeginTime = TimeSpan.FromMilliseconds(220), EasingFunction = Out });
            Anim(PanelShadow, OpacityProperty, 1, 900, 500, OutSoft, 0);

            // Brand + hero
            Anim(Brand, OpacityProperty, 1, 700, 450, OutSoft, 0);
            RevealLetters(BrandLetters, 520, 45, 10);
            Delay(650, () =>
            {
                if (_uninstall) SetHero("また会う日まで", "MATA AU HI MADE", "До новой встречи. Спасибо, что были с нами.");
                else SetHero("桜咲く", "SAKURA SAKU", "Сакура расцветает — к удаче и новым начинаниям.");
            });
            StampHanko(2100);

            Delay(560, EnterFirstPage);

            if (_args.Snapshot != null)
                Delay(_args.Delay, () => { SaveSnapshot(_args.Snapshot); _allowClose = true; Close(); });
        }

        private void EnterFirstPage()
        {
            if (_args.Preview != null) { EnterPreview(_args.Preview); return; }

            if (_uninstall)
            {
                _uninstallDir = _args.UninstallDir;
                if (string.IsNullOrEmpty(_uninstallDir) || !Directory.Exists(_uninstallDir))
                {
                    ShowError("NIVORA не найден", "Похоже, программа уже удалена с этого компьютера. Закройте окно — делать больше ничего не нужно.", canRetry: false);
                    return;
                }
                UninstallPathBox.Text = _uninstallDir;
                ShowPage(PageUninstall, 0);
                return;
            }

            PrepareInstallUi();
            if (_args.ElevatedInstall)
            {
                _options = new InstallOptions
                {
                    InstallDir = _args.Dir ?? Product.DefaultInstallDir,
                    DesktopShortcut = _args.Desktop ?? true,
                    StartMenuShortcut = _args.StartMenu ?? true,
                    RunAsAdmin = _args.Admin ?? false,
                    LaunchAfter = _args.Launch ?? true,
                };
                StartInstall();
                return;
            }
            ShowPage(PageWelcome, 0);
            RevealLetters(TitleLetters, 160, 70, 26);
        }

        private void PrepareInstallUi()
        {
            string existing = InstallEngine.FindExistingInstallDir();
            PathBox.Text = _args.Dir ?? existing ?? Product.DefaultInstallDir;
            long size = Payload.UncompressedSize;
            string sizeText = size > 0 ? FormatSize(size) : "≈ 170 МБ";
            WelcomeInfo.Text = existing != null
                ? $"Версия {Product.Version}  ·  {sizeText}  ·  обновление установленной версии"
                : $"Версия {Product.Version}  ·  {sizeText}  ·  без прав администратора";
            UpdateSpaceInfo();
        }

        // ═════════════════════════════ Pages ═════════════════════════════

        private void ShowPage(FrameworkElement page, int step)
        {
            var old = _currentPage;
            _currentPage = page;
            if (old != null && old != page)
            {
                var tt = new TranslateTransform();
                old.RenderTransform = tt;
                old.IsHitTestVisible = false;
                Anim(tt, TranslateTransform.XProperty, -18, 260, 0, OutSoft);
                Anim(old, OpacityProperty, 0, 200, 0, OutSoft, done: () =>
                {
                    if (_currentPage != old) old.Visibility = Visibility.Collapsed;
                });
            }
            page.BeginAnimation(OpacityProperty, null);
            page.Opacity = 1;
            page.RenderTransform = Transform.Identity;
            page.IsHitTestVisible = true;
            page.Visibility = Visibility.Visible;
            Stagger(page, old != null ? 140 : 0);
            SetStep(step);
        }

        /// <summary>Children tagged "s" float up one after another.</summary>
        private void Stagger(FrameworkElement page, int baseDelay)
        {
            page.UpdateLayout();
            var items = Descendants(page).OfType<FrameworkElement>()
                .Where(el => el.Tag as string == "s" && el.IsVisible)
                .Select(el => new { el, y = SafeY(el, page) })
                .OrderBy(x => x.y).Select(x => x.el).ToList();
            int i = 0;
            foreach (var el in items)
            {
                int delay = baseDelay + 60 + i * 55;
                el.BeginAnimation(OpacityProperty, null);
                el.Opacity = 0;
                Anim(el, OpacityProperty, 1, 650, delay, OutSoft, 0);
                if (el.RenderTransform == null || el.RenderTransform == Transform.Identity || el.RenderTransform is TranslateTransform)
                {
                    var tt = new TranslateTransform(0, 18);
                    el.RenderTransform = tt;
                    Anim(tt, TranslateTransform.YProperty, 0, 800, delay, Out, 18);
                }
                i++;
            }
        }

        private static double SafeY(FrameworkElement el, FrameworkElement root)
        {
            try { return el.TranslatePoint(new Point(0, 0), root).Y; } catch { return 0; }
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                yield return child;
                foreach (var d in Descendants(child)) yield return d;
            }
        }

        private void BuildSteps(int count)
        {
            Steps.Children.Clear();
            _stepBars.Clear();
            for (int i = 0; i < count; i++)
            {
                var bar = new Border { Height = 4, Width = 8, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 6, 0), Background = new SolidColorBrush(Color.FromRgb(0xD8, 0xD2, 0xCB)) };
                _stepBars.Add(bar);
                Steps.Children.Add(bar);
            }
        }

        private void SetStep(int index)
        {
            for (int i = 0; i < _stepBars.Count; i++)
            {
                var bar = _stepBars[i];
                Color c = i == index ? Color.FromRgb(0xC2, 0x66, 0x7D) : i < index ? Color.FromRgb(0x3E, 0x3B, 0x42) : Color.FromRgb(0xD8, 0xD2, 0xCB);
                ((SolidColorBrush)bar.Background).BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(c, TimeSpan.FromMilliseconds(450)));
                Anim(bar, WidthProperty, i == index ? 28 : 8, 650, 0, Out);
            }
        }

        // ═════════════════════════════ Hero (left side) ═════════════════════════════

        private void SetHero(string kanji, string romaji, string line)
        {
            bool hadOld = HeroKanji.Children.Count > 0;
            int outMs = hadOld ? 420 : 0;
            if (hadOld)
            {
                foreach (UIElement c in HeroKanji.Children) Anim(c, OpacityProperty, 0, 380, 0, OutSoft);
                Anim(HeroRomaji, OpacityProperty, 0, 300, 0, OutSoft);
                Anim(HeroLine, OpacityProperty, 0, 300, 0, OutSoft);
            }
            Delay(outMs, () =>
            {
                HeroKanji.Children.Clear();
                double size = kanji.Length <= 3 ? 64 : 44;
                int i = 0;
                foreach (char ch in kanji)
                {
                    var tb = new TextBlock
                    {
                        Text = ch.ToString(),
                        FontFamily = (FontFamily)FindResource("JpSerif"),
                        FontWeight = FontWeights.Light,
                        FontSize = size,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 0, 0, -size * 0.12),
                        Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 0, Opacity = 0.45, Color = Color.FromRgb(0x1E, 0x1B, 0x26) },
                    };
                    var holder = new Border { Child = tb, Opacity = 0, RenderTransform = new TranslateTransform(0, -18) };
                    var blur = new BlurEffect { Radius = 14 };
                    holder.Effect = blur;
                    HeroKanji.Children.Add(holder);
                    int d = 80 + i * 170;
                    Anim(holder, OpacityProperty, 1, 1000, d, OutSoft, 0);
                    Anim((TranslateTransform)holder.RenderTransform, TranslateTransform.YProperty, 0, 1200, d, Out, -18);
                    Anim(blur, BlurEffect.RadiusProperty, 0, 1100, d, OutSoft, 14, () => holder.Effect = null);
                    i++;
                }
                HeroRomaji.Text = string.Join("  ", romaji.ToCharArray().Select(c => c.ToString()));
                HeroLine.Text = line;
                int after = 80 + kanji.Length * 170;
                Anim(HeroRomaji, OpacityProperty, 1, 800, after, OutSoft, 0);
                Anim(HeroLine, OpacityProperty, 1, 900, after + 150, OutSoft, 0);
            });
        }

        private void StampHanko(int delay)
        {
            var kf = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(delay) };
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(2.2, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
            kf.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(520)), OutSoft));
            HankoScale.BeginAnimation(ScaleTransform.ScaleXProperty, kf);
            HankoScale.BeginAnimation(ScaleTransform.ScaleYProperty, kf);
            Anim(Hanko, OpacityProperty, 0.96, 180, delay, OutSoft, 0);
            Anim(FreeText, OpacityProperty, 1, 700, delay + 380, OutSoft, 0);
        }

        // ═════════════════════════════ Text helpers ═════════════════════════════

        private static void BuildLetters(Panel host, string text, double size, FontFamily font, FontWeight weight, Brush fg, double spacing)
        {
            host.Children.Clear();
            foreach (char ch in text)
            {
                host.Children.Add(new TextBlock
                {
                    Text = ch.ToString(),
                    FontFamily = font,
                    FontWeight = weight,
                    FontSize = size,
                    Foreground = fg,
                    Margin = new Thickness(0, 0, spacing, 0),
                    Opacity = 0,
                    RenderTransform = new TranslateTransform(0, 0),
                });
            }
        }

        private void RevealLetters(Panel host, int delay, int step, double rise)
        {
            int i = 0;
            foreach (FrameworkElement l in host.Children)
            {
                int d = delay + i * step;
                l.BeginAnimation(OpacityProperty, null);
                l.Opacity = 0;
                Anim(l, OpacityProperty, 1, 700, d, OutSoft, 0);
                Anim((TranslateTransform)l.RenderTransform, TranslateTransform.YProperty, 0, 900, d, Out, rise);
                if (rise > 15)
                {
                    var blur = new BlurEffect { Radius = 10 };
                    l.Effect = blur;
                    var el = l;
                    Anim(blur, BlurEffect.RadiusProperty, 0, 800, d, OutSoft, 10, () => el.Effect = null);
                }
                i++;
            }
        }

        private void BuildFeatures()
        {
            string[] items =
            {
                "Датчики CPU, GPU, памяти, дисков и сети в реальном времени",
                "Процессы, службы и автозагрузка под полным контролем",
                "Всё работает локально — никакой телеметрии и облака",
                "Полностью бесплатно. Навсегда.",
            };
            FeatureList.Children.Clear();
            int i = 0;
            foreach (var text in items)
            {
                var g = new Grid { Tag = "s", Margin = new Thickness(0, 0, 0, 12) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var petal = new System.Windows.Shapes.Path
                {
                    Data = (Geometry)FindResource("PetalGeo"),
                    Fill = (Brush)FindResource("PetalFill"),
                    Stretch = Stretch.Uniform,
                    Width = 9, Height = 12,
                    VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(1, 4, 0, 0),
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    LayoutTransform = new RotateTransform(25 + i * 40),
                };
                var tb = new TextBlock { Text = text, Style = (Style)FindResource("Body"), FontSize = 13.2 };
                if (i == items.Length - 1) { tb.FontWeight = FontWeights.SemiBold; tb.Foreground = (Brush)FindResource("ShuRedBrush"); }
                Grid.SetColumn(tb, 1);
                g.Children.Add(petal);
                g.Children.Add(tb);
                FeatureList.Children.Add(g);
                i++;
            }
        }

        // ═════════════════════════════ Options ═════════════════════════════

        private void OnCustomize(object sender, RoutedEventArgs e) => ShowPage(PageOptions, 1);
        private void OnBack(object sender, RoutedEventArgs e) => ShowPage(PageWelcome, 0);

        private void OnBrowse(object sender, RoutedEventArgs e)
        {
            string start = Directory.Exists(PathBox.Text) ? PathBox.Text : Path.GetDirectoryName(PathBox.Text);
            string picked = FolderPicker.Pick(this, start, "Выберите папку для установки NIVORA");
            if (picked == null) return;
            if (!picked.TrimEnd('\\').EndsWith(Product.Name, StringComparison.OrdinalIgnoreCase))
                picked = Path.Combine(picked, Product.Name);
            PathBox.Text = picked;
        }

        private void OnPathChanged(object sender, TextChangedEventArgs e) => UpdateSpaceInfo();

        private void UpdateSpaceInfo()
        {
            if (SpaceInfo == null || PathBox == null) return;
            long need = Payload.UncompressedSize;
            string dir = PathBox.Text;
            bool valid = IsValidPath(dir);
            long free = valid ? InstallEngine.FreeSpace(dir) : -1;
            string needText = need > 0 ? FormatSize(need) : "≈ 170 МБ";
            if (!valid)
            {
                SpaceInfo.Text = "Укажите полный путь к папке, например C:\\Programs\\NIVORA";
                SpaceInfo.Foreground = (Brush)FindResource("ShuRedBrush");
                return;
            }
            bool enough = free < 0 || free > need + 20L * 1024 * 1024;
            SpaceInfo.Text = free >= 0 ? $"Потребуется {needText}  ·  свободно {FormatSize(free)}" : $"Потребуется {needText}";
            SpaceInfo.Foreground = enough ? (Brush)FindResource("MutedBrush") : (Brush)FindResource("ShuRedBrush");
        }

        private static bool IsValidPath(string p)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(p) || !Path.IsPathRooted(p) || p.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
                Path.GetFullPath(p);
                return Path.GetPathRoot(p).Length > 0 && p.Length > 3;
            }
            catch { return false; }
        }

        private void OnLicense(object sender, RoutedEventArgs e)
        {
            string text;
            try { text = Unwrap(Payload.LicenseText); } catch { text = "MIT License"; }
            text += "\n\nСторонние компоненты: LibreHardwareMonitorLib (MPL-2.0), .NET (MIT). Подробности — в файле THIRD-PARTY-NOTICES.";
            _ = ShowModal("許可   ·   ЛИЦЕНЗИЯ", "Лицензия MIT", text, "Понятно", null);
        }

        /// <summary>Joins hard-wrapped lines into flowing paragraphs.</summary>
        private static string Unwrap(string text)
        {
            var paragraphs = text.Replace("\r", "").Trim().Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join("\n\n", paragraphs.Select(p => string.Join(" ", p.Split('\n').Select(l => l.Trim()))));
        }

        // ═════════════════════════════ Install ═════════════════════════════

        private async void OnInstall(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            string dir = PathBox.Text.Trim();
            if (!IsValidPath(dir))
            {
                if (_currentPage != PageOptions) ShowPage(PageOptions, 1);
                Shake(PathBox);
                return;
            }
            _options = new InstallOptions
            {
                InstallDir = Path.GetFullPath(dir).TrimEnd('\\'),
                DesktopShortcut = OptDesktop.IsChecked == true,
                StartMenuShortcut = OptStart.IsChecked == true,
                RunAsAdmin = OptAdmin.IsChecked == true,
                LaunchAfter = OptLaunch.IsChecked == true,
            };

            long free = InstallEngine.FreeSpace(_options.InstallDir);
            if (free >= 0 && free < Payload.UncompressedSize + 20L * 1024 * 1024)
            {
                await ShowModal("空間   ·   МЕСТО", "Недостаточно места", $"На выбранном диске свободно {FormatSize(free)}, а NIVORA нужно {FormatSize(Payload.UncompressedSize)}. Освободите место или выберите другую папку.", "Понятно", null);
                return;
            }

            if (!InstallEngine.CanWriteTo(_options.InstallDir))
            {
                RelaunchElevated();
                return;
            }

            if (InstallEngine.RunningInstances(_options.InstallDir).Length > 0)
            {
                bool ok = await ShowModal("注意   ·   ВНИМАНИЕ", "NIVORA сейчас запущен", "Чтобы обновить файлы, программу нужно закрыть. Закрыть NIVORA и продолжить установку?", "Закрыть и продолжить", "Отмена");
                if (!ok) return;
            }
            StartInstall();
        }

        private async void StartInstall()
        {
            _busy = true;
            _cts = new CancellationTokenSource();
            ProgEyebrow.Text = "導入   ·   УСТАНОВКА";
            ProgTitle.Text = "Устанавливаем NIVORA";
            ProgKanji.Text = "導入中";
            BtnCancel.Visibility = Visibility.Visible;
            BeginProgressUi();

            var progress = new Progress<ProgressInfo>(OnProgress);
            try
            {
                var o = _options;
                var token = _cts.Token;
                await Task.Run(() => InstallEngine.Install(o, progress, token));
            }
            catch (OperationCanceledException)
            {
                _busy = false;
                EndProgressUi();
                FadeAndClose();
                return;
            }
            catch (AccessNeededException)
            {
                _busy = false;
                EndProgressUi();
                RelaunchElevated();
                return;
            }
            catch (Exception ex)
            {
                _busy = false;
                EndProgressUi();
                ShowError("Установка не завершена", "Не удалось установить NIVORA: " + ex.Message + "\n\nПроверьте, что папка доступна и антивирус не блокирует файлы, затем попробуйте снова.", canRetry: true);
                return;
            }
            _target = 1;
            await WaitForDisplay();
            _busy = false;
            _completed = true;
            EndProgressUi();
            ShowDone();
        }

        private void RelaunchElevated()
        {
            string B(bool v) => v ? "1" : "0";
            var o = _options;
            string args = $"--elevated-install --dir \"{o.InstallDir.TrimEnd('\\')}\" --desktop {B(o.DesktopShortcut)} --startmenu {B(o.StartMenuShortcut)} --admin {B(o.RunAsAdmin)} --launch {B(o.LaunchAfter)}";
            try
            {
                Process.Start(new ProcessStartInfo(Product.SelfPath, args) { UseShellExecute = true, Verb = "runas" });
                FadeAndClose();
            }
            catch (Win32Exception)
            {
                _ = ShowModal("権限   ·   ПРАВА", "Нужны права администратора",
                    "Эта папка защищена системой. Разрешите установку с правами администратора или выберите папку в своём профиле — например, предложенную по умолчанию.",
                    "Понятно", null);
            }
        }

        // ═════════════════════════════ Uninstall ═════════════════════════════

        private async void OnUninstall(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (InstallEngine.RunningInstances(_uninstallDir).Length > 0)
            {
                bool ok = await ShowModal("注意   ·   ВНИМАНИЕ", "NIVORA сейчас запущен", "Перед удалением программа будет закрыта. Продолжить?", "Закрыть и удалить", "Отмена");
                if (!ok) return;
            }
            _busy = true;
            ProgEyebrow.Text = "削除   ·   УДАЛЕНИЕ";
            ProgTitle.Text = "Удаляем NIVORA";
            ProgKanji.Text = "削除中";
            BtnCancel.Visibility = Visibility.Collapsed;
            BeginProgressUi();

            bool keep = KeepData.IsChecked == true;
            string dir = _uninstallDir;
            var progress = new Progress<ProgressInfo>(OnProgress);
            try
            {
                await Task.Run(() => InstallEngine.Uninstall(dir, keep, progress, CancellationToken.None));
            }
            catch (Exception ex)
            {
                _busy = false;
                EndProgressUi();
                ShowError("Удаление не завершено", "Часть файлов удалить не удалось: " + ex.Message + "\n\nЗакройте NIVORA, если она открыта, и попробуйте снова.", canRetry: true);
                return;
            }
            _target = 1;
            await WaitForDisplay();
            _busy = false;
            _completed = true;
            EndProgressUi();
            ShowDone();
        }

        // ═════════════════════════════ Progress visuals ═════════════════════════════

        private void BeginProgressUi()
        {
            _target = 0; _display = 0;
            Enso.Progress = _uninstall ? 1 : 0;
            PercentText.Text = "0";
            StageText.Text = "Подготовка";
            DetailText.Text = " ";
            ShowPage(PageProgress, _uninstall ? 1 : 2);
            Taskbar.ProgressState = TaskbarItemProgressState.Normal;
            Taskbar.ProgressValue = 0;
            Anim(BackPetals, Controls.SakuraField.SpeedProperty, 1.8, 1500, 0, OutSoft);
            _proverbIndex = _uninstall ? 0 : new Random().Next(Proverbs.Length);
            ProverbJp.Text = Proverbs[_proverbIndex][0];
            ProverbRu.Text = Proverbs[_proverbIndex][1];
            _proverbTimer.Start();
            if (!_progressLoop) { _progressLoop = true; _lastFrame = TimeSpan.Zero; CompositionTarget.Rendering += OnProgressFrame; }
        }

        private void EndProgressUi()
        {
            _proverbTimer.Stop();
            if (_progressLoop) { _progressLoop = false; CompositionTarget.Rendering -= OnProgressFrame; }
            Taskbar.ProgressState = TaskbarItemProgressState.None;
            Anim(BackPetals, Controls.SakuraField.SpeedProperty, 1, 2000, 0, OutSoft);
        }

        private void OnProgress(ProgressInfo p)
        {
            if (p.Fraction > _target) _target = p.Fraction;
            if (StageText.Text != p.Stage) StageText.Text = p.Stage;
            DetailText.Text = string.IsNullOrEmpty(p.Detail) ? " " : p.Detail;
        }

        private void OnProgressFrame(object sender, EventArgs e)
        {
            var t = ((RenderingEventArgs)e).RenderingTime;
            if (t == _lastFrame) return;
            double dt = _lastFrame == TimeSpan.Zero ? 0.016 : Math.Min(0.1, (t - _lastFrame).TotalSeconds);
            _lastFrame = t;
            // Ease toward the real progress, but never faster than ~55%/s so the brush stroke stays graceful.
            double step = (_target - _display) * Math.Min(1, dt * 4.5);
            step = Math.Min(step, dt * 0.55);
            if (_target - _display < 0.0015) step = _target - _display;
            _display += Math.Max(0, step);
            Enso.Progress = _uninstall ? 1 - _display : _display;
            PercentText.Text = ((int)Math.Round(_display * 100)).ToString(CultureInfo.InvariantCulture);
            Taskbar.ProgressValue = _display;
        }

        private async Task WaitForDisplay()
        {
            while (_display < 0.999) await Task.Delay(30);
            await Task.Delay(250);
        }

        private void NextProverb()
        {
            _proverbIndex = (_proverbIndex + 1) % Proverbs.Length;
            Anim(ProverbBox, OpacityProperty, 0, 350, 0, OutSoft, done: () =>
            {
                ProverbJp.Text = Proverbs[_proverbIndex][0];
                ProverbRu.Text = Proverbs[_proverbIndex][1];
                Anim(ProverbBox, OpacityProperty, 1, 600, 0, OutSoft);
            });
        }

        // ═════════════════════════════ Done / Error ═════════════════════════════

        private void ShowDone()
        {
            if (_uninstall)
            {
                DoneTitle.Text = "NIVORA удалён";
                DoneText.Text = "Спасибо, что были с нами. Сакура снова зацветёт — возвращайтесь в любое время.";
                DoneLaunch.Visibility = Visibility.Collapsed;
                BtnFinishText.Text = "Закрыть";
                SetHero("さようなら", "SAYŌNARA", "Пусть ваш путь будет лёгким, как лепесток на ветру.");
            }
            else
            {
                DoneTitle.Text = "NIVORA установлен";
                DoneText.Text = "Всё готово. Пусть ваша система работает спокойно и ровно — как река под цветущей сакурой.";
                DoneLaunch.IsChecked = _options.LaunchAfter;
                BtnFinishText.Text = "Готово";
                SetHero("開花", "KAIKA", "Цветение началось — NIVORA готов к работе.");
            }
            ShowPage(PageDone, _uninstall ? 2 : 3);

            DoneEnso.Progress = 0;
            Anim(DoneEnso, Controls.EnsoRing.ProgressProperty, 1, 1300, 250, new CubicEase { EasingMode = EasingMode.EaseInOut }, 0);
            CheckMark.StrokeDashArray = new DoubleCollection { 13, 13 };
            CheckMark.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty,
                new DoubleAnimation(13, 0, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(1350), EasingFunction = OutSoft });

            Delay(1500, () =>
            {
                try
                {
                    var center = DoneEnso.TranslatePoint(new Point(DoneEnso.ActualWidth / 2, DoneEnso.ActualHeight / 2), BackPetals);
                    BackPetals.Burst(center, 26);
                    FrontPetals.Burst(center, 6);
                }
                catch { }
            });
            if (!IsActive && _args.Preview == null) FlashTaskbar();
        }

        private void ShowError(string title, string text, bool canRetry)
        {
            ErrTitle.Text = title;
            ErrText.Text = text;
            BtnRetry.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
            ShowPage(PageError, _stepBars.Count - 1);
        }

        private void OnRetry(object sender, RoutedEventArgs e)
        {
            if (_uninstall) ShowPage(PageUninstall, 0);
            else ShowPage(PageOptions, 1);
        }

        private void OnFinish(object sender, RoutedEventArgs e)
        {
            if (!_uninstall && DoneLaunch.IsChecked == true && _args.Preview == null)
            {
                try { InstallEngine.Launch(_options.InstallDir); } catch { }
            }
            FadeAndClose();
        }

        // ═════════════════════════════ Window chrome ═════════════════════════════

        private void OnDragWindow(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed && Modal.Visibility != Visibility.Visible)
            {
                try { DragMove(); } catch { }
            }
        }

        private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private async void OnCloseClick(object sender, RoutedEventArgs e)
        {
            if (_busy)
            {
                if (_uninstall) return; // removal takes seconds; let it finish cleanly
                bool keepGoing = await ShowModal("中断   ·   ПРЕРВАТЬ?", "Прервать установку?", "Уже скопированные файлы будут удалены, а система останется в прежнем состоянии.", "Продолжить установку", "Прервать");
                if (!keepGoing && _busy) _cts?.Cancel();
                return;
            }
            FadeAndClose();
        }

        private void OnForceClose(object sender, RoutedEventArgs e) => FadeAndClose();

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (_allowClose) return;
            e.Cancel = true;
            OnCloseClick(this, null);
        }

        private void FadeAndClose()
        {
            if (_allowClose) return;
            _allowClose = true;
            Anim(Root, OpacityProperty, 0, 260, 0, OutSoft, done: Close);
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (Modal.Visibility == Visibility.Visible) CloseModal(false);
                else OnCloseClick(this, null);
            }
        }

        private void FlashTaskbar()
        {
            try { Taskbar.ProgressState = TaskbarItemProgressState.None; Activate(); } catch { }
        }

        // ═════════════════════════════ Modal ═════════════════════════════

        private Task<bool> ShowModal(string eyebrow, string title, string text, string primary, string secondary, bool mono = false)
        {
            _modalTcs?.TrySetResult(false);
            _modalTcs = new TaskCompletionSource<bool>();
            ModalEyebrow.Text = eyebrow;
            ModalTitle.Text = title;
            ModalText.Text = text;
            ModalText.FontFamily = mono ? (FontFamily)FindResource("MonoFont") : (FontFamily)FindResource("UiFont");
            ModalText.FontSize = mono ? 11.5 : 12.5;
            Dispatcher.BeginInvoke(new Action(() => ModalScroll.ScrollToTop()), DispatcherPriority.Loaded);
            ModalPrimary.Content = primary;
            ModalSecondary.Content = secondary;
            ModalSecondary.Visibility = secondary == null ? Visibility.Collapsed : Visibility.Visible;

            Modal.Visibility = Visibility.Visible;
            Anim(Modal, OpacityProperty, 1, 280, 0, OutSoft, 0);
            Anim(ModalScale, ScaleTransform.ScaleXProperty, 1, 520, 0, Out, 0.92);
            Anim(ModalScale, ScaleTransform.ScaleYProperty, 1, 520, 0, Out, 0.92);
            Anim(ModalShift, TranslateTransform.YProperty, 0, 520, 0, Out, 16);
            ModalPrimary.Focus();
            return _modalTcs.Task;
        }

        private void CloseModal(bool result)
        {
            var tcs = _modalTcs;
            _modalTcs = null;
            Anim(ModalScale, ScaleTransform.ScaleXProperty, 0.96, 200, 0, OutSoft);
            Anim(ModalScale, ScaleTransform.ScaleYProperty, 0.96, 200, 0, OutSoft);
            Anim(Modal, OpacityProperty, 0, 200, 0, OutSoft, done: () =>
            {
                if (_modalTcs == null) Modal.Visibility = Visibility.Collapsed;
            });
            tcs?.TrySetResult(result);
        }

        private void OnModalPrimary(object sender, RoutedEventArgs e) => CloseModal(true);
        private void OnModalSecondary(object sender, RoutedEventArgs e) => CloseModal(false);

        // ═════════════════════════════ Frost / misc ═════════════════════════════

        private void UpdateFrostViewbox()
        {
            try
            {
                var p = WashiPanel.TranslatePoint(new Point(-60, -60), Scene);
                FrostBrush.Viewbox = new Rect(p.X, p.Y, WashiPanel.ActualWidth + 120, WashiPanel.ActualHeight + 120);
            }
            catch { }
        }

        private void Shake(FrameworkElement el)
        {
            var tt = new TranslateTransform();
            el.RenderTransform = tt;
            var kf = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420) };
            double[] xs = { 0, -9, 8, -6, 4, -2, 0 };
            for (int i = 0; i < xs.Length; i++)
                kf.KeyFrames.Add(new EasingDoubleKeyFrame(xs[i], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(i * 60))));
            tt.BeginAnimation(TranslateTransform.XProperty, kf);
            el.Focus();
        }

        private static string FormatSize(long bytes)
        {
            var ru = CultureInfo.GetCultureInfo("ru-RU");
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.#", ru) + " ГБ";
            return Math.Max(1, bytes / (double)(1L << 20)).ToString("0", ru) + " МБ";
        }

        private static void Anim(IAnimatable target, DependencyProperty dp, double to, int ms, int delay = 0,
                                 IEasingFunction ease = null, double? from = null, Action done = null)
        {
            var a = new DoubleAnimation
            {
                To = to,
                Duration = TimeSpan.FromMilliseconds(ms),
                BeginTime = TimeSpan.FromMilliseconds(delay),
                EasingFunction = ease ?? Out,
            };
            if (from.HasValue) a.From = from.Value;
            if (done != null) a.Completed += (s, e) => done();
            target.BeginAnimation(dp, a);
        }

        private static void Loop(IAnimatable target, DependencyProperty dp, double from, double to, double seconds)
        {
            target.BeginAnimation(dp, new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = InOut,
            });
        }

        private void Delay(int ms, Action action)
        {
            if (ms <= 0) { action(); return; }
            var t = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); action(); };
            t.Start();
        }

        // ═════════════════════════════ Dev preview / snapshots ═════════════════════════════

        private void EnterPreview(string page)
        {
            _uninstallDir = Product.DefaultInstallDir;
            UninstallPathBox.Text = _uninstallDir;
            if (!_uninstall) PrepareInstallUi();
            switch (page)
            {
                case "options": ShowPage(PageOptions, 1); break;
                case "installing":
                case "uninstall-progress":
                    if (_uninstall) { ProgEyebrow.Text = "削除   ·   УДАЛЕНИЕ"; ProgTitle.Text = "Удаляем NIVORA"; ProgKanji.Text = "削除中"; BtnCancel.Visibility = Visibility.Collapsed; }
                    BeginProgressUi();
                    _target = _args.PreviewProgress;
                    StageText.Text = _uninstall ? "Удаление файлов" : "Распаковка файлов";
                    DetailText.Text = "runtimes\\win-x64\\native\\LibreHardwareMonitorLib.dll";
                    break;
                case "done":
                case "uninstall-done":
                    _completed = false;
                    ShowDone();
                    break;
                case "error": ShowError("Установка не завершена", "Не удалось установить NIVORA: доступ к файлу запрещён.\n\nПроверьте, что папка доступна и антивирус не блокирует файлы, затем попробуйте снова.", true); break;
                case "license": ShowPage(PageWelcome, 0); RevealLetters(TitleLetters, 160, 70, 26); OnLicense(null, null); break;
                case "uninstall": ShowPage(PageUninstall, 0); break;
                default: ShowPage(PageWelcome, 0); RevealLetters(TitleLetters, 160, 70, 26); break;
            }
        }

        private void SaveSnapshot(string path)
        {
            try
            {
                const double scale = 1.5;
                var rtb = new RenderTargetBitmap((int)(Root.ActualWidth * scale), (int)(Root.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                rtb.Render(Root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(path)) enc.Save(fs);
            }
            catch (Exception ex)
            {
                File.WriteAllText(path + ".error.txt", ex.ToString());
            }
        }
    }
}
