using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Shell;
using DesktopWidgets.App.Effects;
using DesktopWidgets.App.Services;
using DesktopWidgets.Core.Config;
using DesktopWidgets.Core.Layout;
using DesktopWidgets.Core.Localization;
using DesktopWidgets.Core.Search;
using DesktopWidgets.Win32.Input;
using DesktopWidgets.Win32.Windowing;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfCursors = System.Windows.Input.Cursors;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;

namespace DesktopWidgets.App.Views;

/// <summary>
/// Standalone Topmost two-phase Apple HIG Liquid Glass Spotlight overlay.
/// Phase 1: Non-activating rubber-band pull pill.
/// Phase 2: Focused single input pill with progressive disclosure de-boxed results well.
/// Adaptive glass: uses GPU HLSL refraction via DesktopBackdropService when triggered on desktop
/// in CrystalLiquid mode, and native Win11 Acrylic/SoftBlur when triggered globally over regular apps.
/// </summary>
public partial class SpotlightOverlayWindow : Window, IBackdropTarget
{
    private const double DefaultOverlayWidth = 560.0;
    private const double PullStartOffsetAboveAnchor = 44.0;
    private const int WmActivate = 0x0006;

    private readonly DesktopBackdropService _backdropService;
    private readonly List<Border> _rowContainers = [];
    private readonly List<TextBlock> _rowEnterHints = [];

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private LiquidGlassLensEffect? _lensEffect;
    private ImageBrush? _lensBackdropBrush;

    private GeneralConfig _general = new();
    private AppLanguage _language = AppLanguage.ZhCN;

    private bool _isOpen;
    private bool _isPullPreview;
    private bool _triggeredOnDesktop = true;
    private bool _dismissOnDeactivate;
    private long _activationGraceUntilMs;
    private bool _suppressQueryEvent;
    private bool _isArmedGlow;
    private int _transitionGen;
    private double _marginNormX = 0.05;
    private double _marginNormY = 0.20;
    private double _currentAnchorTopDip = 180.0;
    private double _currentLeftDip = 400.0;
    private int _currentLeftPx = 400;
    private int _currentAnchorTopPx = 180;
    private double _currentDpiScale = 1.0;

    private IReadOnlyList<SearchResultItem> _currentItems = [];
    private int _selectedIndex;

    public bool IsOverlayOpen => _isOpen;
    public bool IsPullPreviewActive => _isPullPreview;
    internal IntPtr WindowHandle => _hwnd;
    internal long ActivationGraceUntilMs => _activationGraceUntilMs;
    public bool NeedsBackdrop =>
        _isOpen &&
        IsVisible &&
        _triggeredOnDesktop &&
        _general.BackdropMode == GlassBackdropMode.CrystalLiquid &&
        _lensEffect is not null;

    public bool IsBackdropMoving => _isPullPreview;

    public event Action<string>? QueryChanged;
    public event Action<SearchResultItem>? ResultExecuted;
    public event Action? Dismissed;
    public event Action? BackdropDemandChanged;

    public SpotlightOverlayWindow(DesktopBackdropService backdropService)
    {
        _backdropService = backdropService;
        InitializeComponent();

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            CornerRadius = new CornerRadius(0),
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false
        });

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        SizeChanged += (_, _) =>
        {
            SyncShaderUniforms();
            UpdateLensBackdropViewbox();
        };
        LocationChanged += (_, _) => UpdateLensBackdropViewbox();
        Activated += OnWindowActivated;
        Deactivated += OnWindowDeactivated;
        Closed += OnWindowClosed;

        _backdropService.BackdropUpdated += OnBackdropUpdated;
        EnsureLensInitialized();
        Visibility = Visibility.Hidden;
    }

    public void ApplyPresentation(GeneralConfig general, AppLanguage language)
    {
        _general = general;
        _language = language;
        var s = AppStrings.For(language);
        PlaceholderText.Text = s.SearchPlaceholder;
        CopiedToastText.Text = s.SearchCopiedToast;
        if (_isPullPreview)
        {
            PullStatusText.Text = _isArmedGlow ? s.SearchReleaseHint : s.SearchPullHint;
        }

        if (_isOpen)
        {
            ApplySurfaceMaterial(isDragging: _isPullPreview);
            SyncShaderUniforms();
            UpdateLensBackdropViewbox();
        }
    }

    public void UpdatePullPreview(PullGestureDispatchState state)
    {
        var wasDemanding = NeedsBackdrop;
        _transitionGen++;
        BeginAnimation(OpacityProperty, null);

        var firstFrame = !_isOpen || !_isPullPreview;
        _isOpen = true;
        _isPullPreview = true;
        _dismissOnDeactivate = false;
        _triggeredOnDesktop = state.TriggeredOnDesktop;
        _isArmedGlow = state.IsArmed;
        _currentDpiScale = state.MonitorDpiScale > 0.1 ? state.MonitorDpiScale : 1.0;

        ComputeAnchorPosition(state.MonitorWorkDip, _currentDpiScale);
        var pullOffsetPx = (int)Math.Round((-PullStartOffsetAboveAnchor + state.VisualOffsetDp) * _currentDpiScale);
        var pullTopPx = Math.Max(state.MonitorWorkDip.WorkTopPx + (int)Math.Round(8.0 * _currentDpiScale), _currentAnchorTopPx + pullOffsetPx);
        var pullTopDip = Math.Max(
            state.MonitorWorkDip.Top + 8.0,
            _currentAnchorTopDip - PullStartOffsetAboveAnchor + state.VisualOffsetDp);

        var s = AppStrings.For(_language);
        PullStatusText.Text = state.IsArmed ? s.SearchReleaseHint : s.SearchPullHint;
        PullStatusText.SetResourceReference(
            TextBlock.ForegroundProperty,
            state.IsArmed ? "AccentBrush" : "SecondaryTextBrush");
        SearchIconPath.SetResourceReference(
            Shape.StrokeProperty,
            state.IsArmed ? "AccentBrush" : "SecondaryTextBrush");

        PullStatusText.Visibility = Visibility.Visible;
        ActiveInputGrid.Visibility = Visibility.Collapsed;
        ClearButton.Visibility = Visibility.Collapsed;
        CopiedToastBadge.Visibility = Visibility.Collapsed;
        EngineBadgeBorder.Visibility = Visibility.Collapsed;
        PullProgressTrack.Visibility = Visibility.Visible;
        PullProgressFill.Width = Math.Clamp(state.Progress, 0.0, 1.0) * 38.0;
        ResultsWellBorder.Visibility = Visibility.Collapsed;

        Opacity = Math.Clamp(0.28 + 0.72 * Math.Min(1.0, state.Progress * 1.15), 0.28, 1.0);

        if (firstFrame)
        {
            Left = _currentLeftDip;
            Top = pullTopDip;
            ShowActivated = false;
            if (!IsVisible)
            {
                Show();
            }
            if (_hwnd != IntPtr.Zero)
            {
                DesktopWindowHost.SetOverlayNoActivate(_hwnd, noActivate: true);
            }
            ApplySurfaceMaterial(isDragging: true);
        }

        MoveWindowAtomic(_currentLeftDip, pullTopDip, _currentLeftPx, pullTopPx, noActivate: true);
        SyncShaderUniforms();
        UpdateLensBackdropViewbox();

        if (wasDemanding != NeedsBackdrop)
        {
            BackdropDemandChanged?.Invoke();
        }
    }

    public void ActivateAndFocus(
        bool triggeredOnDesktop,
        MonitorBoundsDip monitorWorkDip,
        double dpiScale,
        string defaultEngineBadge)
    {
        var wasDemanding = NeedsBackdrop;
        var cameFromPull = _isPullPreview && IsVisible;
        var gen = ++_transitionGen;
        BeginAnimation(OpacityProperty, null);

        _isOpen = true;
        _isPullPreview = false;
        _dismissOnDeactivate = false;
        _triggeredOnDesktop = triggeredOnDesktop;
        _isArmedGlow = false;
        _currentDpiScale = dpiScale > 0.1 ? dpiScale : 1.0;

        ComputeAnchorPosition(monitorWorkDip, _currentDpiScale);

        var s = AppStrings.For(_language);
        PlaceholderText.Text = s.SearchPlaceholder;
        PlaceholderText.Visibility = Visibility.Visible;
        PullStatusText.Visibility = Visibility.Collapsed;
        PullProgressTrack.Visibility = Visibility.Collapsed;
        CopiedToastBadge.Visibility = Visibility.Collapsed;
        ActiveInputGrid.Visibility = Visibility.Visible;
        EngineBadgeText.Text = defaultEngineBadge;
        EngineBadgeBorder.Visibility = Visibility.Visible;
        ClearButton.Visibility = Visibility.Collapsed;
        SearchIconPath.SetResourceReference(Shape.StrokeProperty, "AccentBrush");

        _suppressQueryEvent = true;
        QueryTextBox.Text = string.Empty;
        _suppressQueryEvent = false;
        _currentItems = [];
        _selectedIndex = 0;
        ResultsItemsPanel.Children.Clear();
        _rowContainers.Clear();
        _rowEnterHints.Clear();
        ResultsWellBorder.Visibility = Visibility.Collapsed;

        Left = _currentLeftDip;
        Top = _currentAnchorTopDip;

        ShowActivated = true;
        if (!IsVisible)
        {
            Opacity = cameFromPull ? Opacity : 0.0;
            Show();
        }

        if (_hwnd != IntPtr.Zero)
        {
            DesktopWindowHost.SetOverlayNoActivate(_hwnd, noActivate: false);
            MoveWindowAtomic(_currentLeftDip, _currentAnchorTopDip, _currentLeftPx, _currentAnchorTopPx, noActivate: false);
            DesktopWindowHost.ActivateOverlay(_hwnd);
        }

        ApplySurfaceMaterial(isDragging: false);
        SyncShaderUniforms();
        UpdateLensBackdropViewbox();

        Activate();
        QueryTextBox.Focus();
        Keyboard.Focus(QueryTextBox);

        var fromOpacity = cameFromPull ? Math.Max(0.75, Opacity) : 0.0;
        Opacity = 1.0;
        var fadeIn = new DoubleAnimation(fromOpacity, 1.0, TimeSpan.FromMilliseconds(170))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        BeginAnimation(OpacityProperty, fadeIn);

        // Arm Deactivated / WM_ACTIVATE dismissal after a brief handoff grace window.
        // Never re-steal focus if the user already switched to another app.
        _activationGraceUntilMs = Environment.TickCount64 + 180;
        var armTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        armTimer.Tick += (_, _) =>
        {
            armTimer.Stop();
            if (_transitionGen == gen && _isOpen && !_isPullPreview)
            {
                var fg = DesktopWindowHost.GetForegroundWindowHandle();
                if (fg != IntPtr.Zero &&
                    fg != _hwnd &&
                    !MouseChordGestureHook.IsDesktopBlankAreaWindow(fg, (uint)Environment.ProcessId))
                {
                    Dismiss(animate: true);
                    return;
                }

                _dismissOnDeactivate = true;
                if (IsActive)
                {
                    QueryTextBox.Focus();
                    Keyboard.Focus(QueryTextBox);
                }
            }
        };
        armTimer.Start();

        if (wasDemanding != NeedsBackdrop)
        {
            BackdropDemandChanged?.Invoke();
        }
    }

    public void CancelPullPreview()
    {
        if (!_isOpen || !_isPullPreview) return;
        Dismiss(animate: true);
    }

    public void Dismiss(bool animate = true)
    {
        if (!_isOpen && !IsVisible) return;

        var wasDemanding = NeedsBackdrop;
        var gen = ++_transitionGen;
        _dismissOnDeactivate = false;
        _isPullPreview = false;
        _isArmedGlow = false;

        if (!animate || !IsLoaded || !IsVisible)
        {
            FinalizeHidden(wasDemanding);
            return;
        }

        var fade = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(135))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop
        };
        fade.Completed += (_, _) =>
        {
            if (_transitionGen != gen) return;
            FinalizeHidden(wasDemanding);
        };
        Opacity = 0.0;
        BeginAnimation(OpacityProperty, fade);
    }

    public void ShowCopiedFeedbackAndDismiss()
    {
        if (!_isOpen) return;
        var gen = ++_transitionGen;
        _dismissOnDeactivate = false;
        CopiedToastBadge.Visibility = Visibility.Visible;

        var timer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(420)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_transitionGen == gen && _isOpen)
            {
                Dismiss(animate: true);
            }
        };
        timer.Start();
    }

    public void RenderResults(SearchQueryOutput output, Func<AppIndexEntry, ImageSource?> iconResolver)
    {
        if (!_isOpen || _isPullPreview) return;

        EngineBadgeText.Text = output.ActiveEngineBadge;
        _currentItems = output.Items;
        _selectedIndex = 0;

        ResultsItemsPanel.Children.Clear();
        _rowContainers.Clear();
        _rowEnterHints.Clear();

        if (string.IsNullOrEmpty(output.NormalizedQuery) || output.Items.Count == 0)
        {
            ResultsWellBorder.Visibility = Visibility.Collapsed;
            UpdateLayout();
            SyncShaderUniforms();
            UpdateLensBackdropViewbox();
            return;
        }

        var wasCollapsed = ResultsWellBorder.Visibility != Visibility.Visible;

        for (var i = 0; i < output.Items.Count; i++)
        {
            if (i > 0)
            {
                var divider = new Border
                {
                    Margin = new Thickness(12, 1, 12, 1)
                };
                divider.SetResourceReference(StyleProperty, "GlassHairlineDividerStyle");
                ResultsItemsPanel.Children.Add(divider);
            }

            var item = output.Items[i];
            var (row, enterHint) = BuildResultRow(item, i, iconResolver);
            _rowContainers.Add(row);
            _rowEnterHints.Add(enterHint);
            ResultsItemsPanel.Children.Add(row);
        }

        UpdateSelectionVisuals();
        ResultsWellBorder.Visibility = Visibility.Visible;
        ResultsScrollViewer.ScrollToTop();

        if (wasCollapsed)
        {
            AnimateResultsDisclosure();
        }

        UpdateLayout();
        SyncShaderUniforms();
        UpdateLensBackdropViewbox();
    }

    public BackdropSample? GetBackdropSample()
    {
        if (!_isOpen || !IsVisible || _backdropService is not { HasValidBackdrop: true } source ||
            ActualWidth < 8 || ActualHeight < 8 || !double.IsFinite(Left) || !double.IsFinite(Top))
        {
            return null;
        }

        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        var origin = m.Transform(new System.Windows.Point(Left, Top));
        return BackdropRegionPlanner.Sample(
            origin.X,
            origin.Y,
            ActualWidth * m.M11,
            ActualHeight * m.M22,
            source.OriginX,
            source.OriginY,
            source.PixelWidth,
            source.PixelHeight);
    }

    private void FinalizeHidden(bool wasDemanding)
    {
        _isOpen = false;
        _isPullPreview = false;
        _dismissOnDeactivate = false;
        BeginAnimation(OpacityProperty, null);
        Opacity = 1.0;
        Visibility = Visibility.Hidden;

        if (_lensBackdropBrush is not null)
        {
            _lensBackdropBrush.ImageSource = null;
        }
        LensBackdropRect.Visibility = Visibility.Collapsed;

        if (wasDemanding)
        {
            BackdropDemandChanged?.Invoke();
        }
        Dismissed?.Invoke();
    }

    private void ComputeAnchorPosition(MonitorBoundsDip workDip, double dpiScale)
    {
        var desiredWidth = Math.Min(DefaultOverlayWidth, Math.Max(360.0, workDip.Width - 40.0));
        Width = Math.Round(desiredWidth);
        var widthPx = (int)Math.Round(Width * dpiScale);
        _currentLeftPx = workDip.WorkLeftPx + Math.Max(0, (workDip.WorkWidthPx - widthPx) / 2);
        var anchorOffsetPx = (int)Math.Round(Math.Clamp(workDip.WorkHeightPx * 0.20, 68.0 * dpiScale, 220.0 * dpiScale));
        _currentAnchorTopPx = workDip.WorkTopPx + anchorOffsetPx;
        _currentLeftDip = Math.Round(workDip.Left + (workDip.Width - Width) * 0.5);
        _currentAnchorTopDip = Math.Round(workDip.Top + Math.Clamp(workDip.Height * 0.20, 68.0, 220.0));
    }

    private void MoveWindowAtomic(double leftDip, double topDip, int xPx, int yPx, bool noActivate)
    {
        Left = leftDip;
        Top = topDip;
        if (_hwnd == IntPtr.Zero) return;

        DesktopWindowHost.MoveOverlayTopmost(_hwnd, xPx, yPx, noActivate);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProcHook);
        DesktopWindowHost.ApplyOverlayStyle(
            _hwnd,
            noActivate: true,
            useDarkMode: _general.Theme != WidgetTheme.LightFrost,
            backdropMode: EffectiveBackdropMode());
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmActivate &&
            (wParam.ToInt64() & 0xFFFF) == 0 &&
            _dismissOnDeactivate &&
            _isOpen &&
            !_isPullPreview &&
            Environment.TickCount64 >= _activationGraceUntilMs)
        {
            Dismiss(animate: true);
        }
        return IntPtr.Zero;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        EnsureLensInitialized();
        if (_isOpen)
        {
            ApplySurfaceMaterial(isDragging: _isPullPreview);
            SyncShaderUniforms();
            UpdateLensBackdropViewbox();
        }
    }

    private void EnsureLensInitialized()
    {
        if (LiquidGlassLensEffect.IsSupported && _lensEffect is null)
        {
            _lensEffect = new LiquidGlassLensEffect();
            _lensBackdropBrush = new ImageBrush
            {
                Stretch = Stretch.Fill,
                ViewboxUnits = BrushMappingMode.RelativeToBoundingBox
            };
            RenderOptions.SetBitmapScalingMode(_lensBackdropBrush, BitmapScalingMode.Linear);
            LensBackdropRect.Fill = _lensBackdropBrush;
            LensBackdropRect.Effect = _lensEffect;
        }
    }

    private GlassBackdropMode EffectiveBackdropMode()
    {
        if (_triggeredOnDesktop && _general.BackdropMode == GlassBackdropMode.CrystalLiquid)
        {
            return GlassBackdropMode.CrystalLiquid;
        }

        return _general.BackdropMode == GlassBackdropMode.SoftBlur
            ? GlassBackdropMode.SoftBlur
            : GlassBackdropMode.HeavyAcrylic;
    }

    private void ApplySurfaceMaterial(bool isDragging)
    {
        var effectiveMode = EffectiveBackdropMode();
        var useGpuLens = effectiveMode == GlassBackdropMode.CrystalLiquid &&
                         _lensEffect is not null &&
                         _lensBackdropBrush is not null &&
                         _backdropService.HasValidBackdrop;

        if (_hwnd != IntPtr.Zero)
        {
            DesktopWindowHost.ApplyCornerAndThemeAttributes(
                _hwnd,
                _general.Theme != WidgetTheme.LightFrost,
                effectiveMode);
            var (alpha, r, g, b) = ThemeManager.GetBackdropTint(_general);
            var acrylicAlpha = effectiveMode == GlassBackdropMode.HeavyAcrylic
                ? Math.Max(alpha, (byte)165)
                : alpha;
            DesktopWindowHost.ApplyBackdrop(_hwnd, effectiveMode, acrylicAlpha, r, g, b, isDragging);
        }

        if (useGpuLens)
        {
            LensBackdropRect.Visibility = Visibility.Visible;
            CardRootBorder.Background = WpfBrushes.Transparent;
            CardRootBorder.BorderThickness = new Thickness(0);
            UpdateLensBackdropViewbox();
        }
        else
        {
            LensBackdropRect.Visibility = Visibility.Collapsed;
            if (_lensBackdropBrush is not null)
            {
                _lensBackdropBrush.ImageSource = null;
            }
            CardRootBorder.SetResourceReference(Border.BackgroundProperty, "CardSurfaceBrush");
            CardRootBorder.BorderThickness = new Thickness(1.25);
        }
    }

    private void OnBackdropUpdated()
    {
        if (!NeedsBackdrop) return;
        ApplySurfaceMaterial(isDragging: _isPullPreview);
        UpdateLensBackdropViewbox();
    }

    private void UpdateLensBackdropViewbox()
    {
        if (!NeedsBackdrop || _lensBackdropBrush is null || GetBackdropSample() is not { } sample)
        {
            return;
        }

        _backdropService.Bind(_lensBackdropBrush, sample);
        var m = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
        const double pad = BackdropRegionPlanner.Padding;
        _marginNormX = Math.Clamp(pad / (ActualWidth * m.M11 + 2 * pad), 0.02, 0.25);
        _marginNormY = Math.Clamp(pad / (ActualHeight * m.M22 + 2 * pad), 0.02, 0.25);
        SyncShaderUniforms();
    }

    private void SyncShaderUniforms()
    {
        if (_lensEffect is null || ActualWidth < 8 || ActualHeight < 8) return;

        _lensEffect.CardGeom = new Point4D(ActualWidth, ActualHeight, 24.0, 24.0);
        _lensEffect.PointerState = new Point4D(0.5, 0.0, 0.0, 0.0);

        var isLight = _general.Theme == WidgetTheme.LightFrost ? 1.0 : 0.0;
        var tintOpacity = _general.Theme == WidgetTheme.LiquidGlass
            ? Math.Clamp(_general.Opacity + 0.08, 0.14, 0.72)
            : Math.Clamp(_general.Opacity + 0.16, 0.14, 0.85);
        _lensEffect.OpticalParams = new Point4D(16.0, 0.20, tintOpacity, isLight);

        // Soft top-center accent glow when armed during pull preview.
        double r = 0, g = 0, b = 0, strength = 0;
        if (_isArmedGlow && TryResolveAccentColor(out var accent))
        {
            r = accent.R / 255.0;
            g = accent.G / 255.0;
            b = accent.B / 255.0;
            strength = 0.75;
        }

        _lensEffect.MarginAndGlowA = new Point4D(_marginNormX, _marginNormY, r, g);
        _lensEffect.GlowAndState = new Point4D(b, strength, 0.0, 0.0);
        _lensEffect.GlowLayout = new Point4D(0.50, 0.18, 1.25, 0.85);
    }

    private bool TryResolveAccentColor(out Color color)
    {
        if (TryFindResource("AccentBrush") is SolidColorBrush brush)
        {
            color = brush.Color;
            return true;
        }
        color = Color.FromRgb(0x7D, 0xD3, 0xFC);
        return true;
    }

    private (Border Row, TextBlock EnterHint) BuildResultRow(
        SearchResultItem item,
        int index,
        Func<AppIndexEntry, ImageSource?> iconResolver)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = WpfBrushes.Transparent,
            Background = WpfBrushes.Transparent,
            Padding = new Thickness(8, 6, 10, 6),
            MinHeight = 46,
            Cursor = WpfCursors.Hand,
            Tag = index
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Left 28x28 concentric icon well
        var iconWell = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF)),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        iconWell.Child = BuildRowIconElement(item, iconResolver);
        Grid.SetColumn(iconWell, 0);
        grid.Children.Add(iconWell);

        // Center title + muted subtitle (zero DropShadowEffect on <=12px text)
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        var titleBlock = new TextBlock
        {
            Text = item.Title,
            FontSize = item.Kind == SearchResultKind.Calculator ? 15.0 : 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
        if (item.Kind == SearchResultKind.Calculator)
        {
            Typography.SetNumeralAlignment(titleBlock, FontNumeralAlignment.Tabular);
        }

        var subBlock = new TextBlock
        {
            Text = item.Subtitle,
            FontSize = 11.0,
            Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        subBlock.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");

        textStack.Children.Add(titleBlock);
        textStack.Children.Add(subBlock);
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(textStack);

        // Right micro-badge + enter cue
        var rightStack = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        var badgeBorder = new Border
        {
            Padding = new Thickness(6, 2, 6, 2),
            BorderThickness = new Thickness(0.8)
        };
        badgeBorder.SetResourceReference(Border.CornerRadiusProperty, "MicroBadgeCornerRadius");
        badgeBorder.SetResourceReference(Border.BackgroundProperty, "GlassButtonBrush");
        badgeBorder.SetResourceReference(Border.BorderBrushProperty, "InnerPillBorderBrush");
        var badgeText = new TextBlock
        {
            Text = item.BadgeText,
            FontSize = 10.0,
            FontWeight = FontWeights.Medium
        };
        badgeText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        badgeBorder.Child = badgeText;
        rightStack.Children.Add(badgeBorder);

        var enterHint = new TextBlock
        {
            Text = "↵",
            FontSize = 12.0,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        enterHint.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        rightStack.Children.Add(enterHint);

        Grid.SetColumn(rightStack, 2);
        grid.Children.Add(rightStack);

        row.Child = grid;

        row.MouseEnter += (_, _) =>
        {
            if (_selectedIndex != index)
            {
                _selectedIndex = index;
                UpdateSelectionVisuals();
            }
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _selectedIndex = index;
            ExecuteSelected();
        };

        return (row, enterHint);
    }

    private static UIElement BuildRowIconElement(SearchResultItem item, Func<AppIndexEntry, ImageSource?> iconResolver)
    {
        if (item.Kind == SearchResultKind.App && item.AppEntry is not null)
        {
            var imgSrc = iconResolver(item.AppEntry);
            if (imgSrc is not null)
            {
                var img = new System.Windows.Controls.Image
                {
                    Source = imgSrc,
                    Width = 20,
                    Height = 20,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = WpfHorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                return img;
            }
        }

        var path = new Path
        {
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.65,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            HorizontalAlignment = WpfHorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        switch (item.Kind)
        {
            case SearchResultKind.Calculator:
                path.Data = Geometry.Parse("M 1,4 L 11,4 M 1,8.5 L 11,8.5");
                path.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
                break;
            case SearchResultKind.Url:
                path.Data = Geometry.Parse("M 2,10 L 10,2 M 4.5,2 L 10,2 L 10,7.5");
                path.SetResourceReference(Shape.StrokeProperty, "SuccessBrush");
                break;
            case SearchResultKind.WebSearch:
                path.Data = Geometry.Parse("M 5.5,1 A 4.5,4.5 0 1 1 5.49,1 Z M 9,9 L 12,12");
                path.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
                break;
            default:
                path.Data = Geometry.Parse("M 1.5,1.5 H 5.5 V 5.5 H 1.5 Z M 7.5,1.5 H 11.5 V 5.5 H 7.5 Z M 1.5,7.5 H 5.5 V 11.5 H 1.5 Z M 7.5,7.5 H 11.5 V 11.5 H 7.5 Z");
                path.SetResourceReference(Shape.StrokeProperty, "SecondaryTextBrush");
                break;
        }

        return path;
    }

    private void UpdateSelectionVisuals()
    {
        for (var i = 0; i < _rowContainers.Count; i++)
        {
            var selected = i == _selectedIndex;
            var row = _rowContainers[i];
            if (selected)
            {
                row.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
                row.SetResourceReference(Border.BorderBrushProperty, "InnerPillBorderBrush");
                _rowEnterHints[i].Visibility = Visibility.Visible;
                row.BringIntoView();
            }
            else
            {
                row.Background = WpfBrushes.Transparent;
                row.BorderBrush = WpfBrushes.Transparent;
                _rowEnterHints[i].Visibility = Visibility.Collapsed;
            }
        }
    }

    private void AnimateResultsDisclosure()
    {
        ResultsWellBorder.Opacity = 1.0;
        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(210))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        ResultsWellBorder.BeginAnimation(OpacityProperty, fade);

        ResultsSlideTransform.Y = 0.0;
        var slide = new DoubleAnimation(-6.0, 0.0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        ResultsSlideTransform.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void ExecuteSelected()
    {
        if (_selectedIndex < 0 || _selectedIndex >= _currentItems.Count) return;
        _dismissOnDeactivate = false;
        ResultExecuted?.Invoke(_currentItems[_selectedIndex]);
    }

    private void OnQueryTextChanged(object sender, TextChangedEventArgs e)
    {
        var text = QueryTextBox.Text;
        PlaceholderText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Visible : Visibility.Collapsed;
        ClearButton.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        if (_suppressQueryEvent) return;
        QueryChanged?.Invoke(text);
    }

    private void OnQueryPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                Dismiss(animate: true);
                break;

            case Key.Down:
                if (_currentItems.Count > 0)
                {
                    e.Handled = true;
                    _selectedIndex = (_selectedIndex + 1) % _currentItems.Count;
                    UpdateSelectionVisuals();
                }
                break;

            case Key.Up:
                if (_currentItems.Count > 0)
                {
                    e.Handled = true;
                    _selectedIndex = (_selectedIndex - 1 + _currentItems.Count) % _currentItems.Count;
                    UpdateSelectionVisuals();
                }
                break;

            case Key.Enter:
                if (_currentItems.Count > 0)
                {
                    e.Handled = true;
                    ExecuteSelected();
                }
                break;

            case Key.L when (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control:
                e.Handled = true;
                QueryTextBox.Clear();
                QueryTextBox.Focus();
                break;
        }
    }

    private void OnClearClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        QueryTextBox.Clear();
        QueryTextBox.Focus();
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (_isOpen && !_isPullPreview)
        {
            QueryTextBox.Focus();
            Keyboard.Focus(QueryTextBox);
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_dismissOnDeactivate && _isOpen && !_isPullPreview && Environment.TickCount64 >= _activationGraceUntilMs)
        {
            Dismiss(animate: true);
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _backdropService.BackdropUpdated -= OnBackdropUpdated;
        _hwndSource?.RemoveHook(WndProcHook);
        _hwndSource?.Dispose();
        _hwndSource = null;
    }
}
