using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace FridayAssistant;

public enum VoiceOrbMode { Idle, Listening, Speaking }

/// <summary>A lit, vector-textured 3D sphere driven by the assistant's audio level.</summary>
public sealed class VoiceOrbControl : Grid
{
    private readonly DispatcherTimer _frames;
    private readonly AxisAngleRotation3D _spin = new(new Vector3D(0, 1, 0), 28);
    private readonly AxisAngleRotation3D _tilt = new(new Vector3D(0, 0, 1), -19);
    private readonly DirectionalLight _rim = new(Color.FromRgb(42, 74, 125), new Vector3D(1, .1, .6));
    private readonly Ellipse _halo;
    private Window? _window;
    private ScrollViewer? _scroller;
    private VoiceOrbMode _mode;
    private double _level;
    private double _smoothedLevel;
    private double _elapsed;
    private long _lastFrame;

    public VoiceOrbMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            _level = 0;
            _smoothedLevel = 0;
            UpdateLight();
            UpdateTimer();
        }
    }

    public double Level
    {
        get => _level;
        set => _level = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    }

    public VoiceOrbControl()
    {
        IsHitTestVisible = false;
        Focusable = false;
        _halo = new Ellipse
        {
            Width = 205, Height = 205, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Opacity = .58,
            Fill = Frozen(new RadialGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0, 20, 48, 87), .53),
                new(Color.FromArgb(77, 45, 110, 224), .73),
                new(Color.FromArgb(22, 35, 83, 168), .88),
                new(Color.FromArgb(0, 26, 58, 107), 1)
            }))
        };
        Children.Add(_halo);

        var viewport = new Viewport3D
        {
            Width = 202, Height = 202, ClipToBounds = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Camera = Frozen(new OrthographicCamera(new Point3D(0, 0, 4), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 2.58))
        };

        var material = new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(BuildTexture()));
        material.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromArgb(92, 185, 211, 247)), 32));
        material.Freeze();

        var surface = new GeometryModel3D(BuildSphere(), material);
        var rotation = new Transform3DGroup();
        rotation.Children.Add(new RotateTransform3D(_spin));
        rotation.Children.Add(new RotateTransform3D(_tilt));
        surface.Transform = rotation;

        var scene = new Model3DGroup();
        scene.Children.Add(Frozen(new AmbientLight(Color.FromRgb(91, 91, 115))));
        scene.Children.Add(Frozen(new DirectionalLight(Color.FromRgb(191, 203, 223), new Vector3D(.6, -.8, -1))));
        scene.Children.Add(Frozen(new DirectionalLight(Color.FromRgb(19, 45, 90), new Vector3D(-.22, .9, -.1))));
        scene.Children.Add(_rim);
        scene.Children.Add(surface);
        viewport.Children.Add(new ModelVisual3D { Content = scene });
        Children.Add(viewport);

        _frames = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(40) };
        _frames.Tick += Animate;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => UpdateTimer();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _window = Window.GetWindow(this);
        if (_window is not null) _window.StateChanged += VisibleAreaChanged;
        for (DependencyObject? parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ScrollViewer viewer) continue;
            _scroller = viewer;
            _scroller.ScrollChanged += ScrollerChanged;
            break;
        }
        SystemParameters.StaticPropertyChanged += AnimationPreferenceChanged;
        UpdateTimer();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _frames.Stop();
        SystemParameters.StaticPropertyChanged -= AnimationPreferenceChanged;
        if (_window is not null) _window.StateChanged -= VisibleAreaChanged;
        if (_scroller is not null) _scroller.ScrollChanged -= ScrollerChanged;
        _window = null;
        _scroller = null;
    }

    private void VisibleAreaChanged(object? sender, EventArgs e) => UpdateTimer();
    private void ScrollerChanged(object sender, ScrollChangedEventArgs e) => UpdateTimer();

    private void AnimationPreferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) UpdateTimer();
    }

    private void UpdateTimer()
    {
        bool animate = IsLoaded && IsVisible && _window?.WindowState != WindowState.Minimized &&
            _mode != VoiceOrbMode.Idle && SystemParameters.ClientAreaAnimation;
        if (animate && _scroller is { IsArrangeValid: true } scroller)
        {
            var bounds = TransformToAncestor(scroller).TransformBounds(new Rect(RenderSize));
            animate = bounds.IntersectsWith(new Rect(0, 0, scroller.ViewportWidth, scroller.ViewportHeight));
        }
        if (animate == _frames.IsEnabled) return;
        if (animate)
        {
            _lastFrame = Stopwatch.GetTimestamp();
            _frames.Start();
        }
        else _frames.Stop();
    }

    private void Animate(object? sender, EventArgs e)
    {
        double delta = Math.Min(.1, Stopwatch.GetElapsedTime(_lastFrame).TotalSeconds);
        _lastFrame = Stopwatch.GetTimestamp();
        _elapsed += delta;
        _smoothedLevel += (_level - _smoothedLevel) * (_level > _smoothedLevel ? .47 : .24);
        bool speaking = _mode == VoiceOrbMode.Speaking;
        _spin.Angle = (_spin.Angle + delta * ((speaking ? 20 : 10) + 70 * _smoothedLevel)) % 360;
        _tilt.Angle = -19 + 7 * Math.Sin(_elapsed * .82) + 12 * _smoothedLevel;
        UpdateLight();
    }

    private void UpdateLight()
    {
        double level = _smoothedLevel;
        _halo.Opacity = Math.Min(1, (_mode == VoiceOrbMode.Idle ? .54 : .69) + .31 * level);
        _rim.Color = _mode switch
        {
            VoiceOrbMode.Speaking => Color.FromRgb((byte)(41 + 86 * level), (byte)(103 + 110 * level), (byte)(155 + 98 * level)),
            VoiceOrbMode.Listening => Color.FromRgb((byte)(50 + 46 * level), (byte)(94 + 68 * level), (byte)(126 + 83 * level)),
            _ => Color.FromRgb(42, 74, 125)
        };
    }

    private static MeshGeometry3D BuildSphere()
    {
        const int rings = 20, sectors = 32;
        var mesh = new MeshGeometry3D();
        for (int row = 0; row <= rings; row++)
        {
            double v = (double)row / rings;
            double theta = Math.PI * v;
            for (int column = 0; column <= sectors; column++)
            {
                double u = (double)column / sectors;
                double phi = 2 * Math.PI * u;
                var direction = new Vector3D(Math.Sin(theta) * Math.Cos(phi), Math.Cos(theta), Math.Sin(theta) * Math.Sin(phi));
                mesh.Positions.Add((Point3D)direction);
                mesh.Normals.Add(direction);
                mesh.TextureCoordinates.Add(new Point(u, v));
                if (row == 0 || column == 0) continue;
                int bottomRight = row * (sectors + 1) + column;
                int bottomLeft = bottomRight - 1;
                int topRight = bottomRight - sectors - 1;
                int topLeft = topRight - 1;
                mesh.TriangleIndices.Add(topLeft);
                mesh.TriangleIndices.Add(topRight);
                mesh.TriangleIndices.Add(bottomLeft);
                mesh.TriangleIndices.Add(bottomLeft);
                mesh.TriangleIndices.Add(topRight);
                mesh.TriangleIndices.Add(bottomRight);
            }
        }
        return Frozen(mesh);
    }

    private static DrawingBrush BuildTexture()
    {
        var drawing = new DrawingGroup();
        drawing.Children.Add(new GeometryDrawing(new LinearGradientBrush(new GradientStopCollection
        {
            new(Color.FromRgb(88, 114, 222), 0),
            new(Color.FromRgb(72, 140, 211), .27),
            new(Color.FromRgb(106, 164, 211), .49),
            new(Color.FromRgb(52, 104, 190), .72),
            new(Color.FromRgb(28, 57, 125), 1)
        }, new Point(0, 0), new Point(0, 1)), null, new RectangleGeometry(new Rect(0, 0, 1, 1))));

        AddRibbon(.34, .075, .047, 0, Color.FromArgb(162, 165, 235, 247));
        AddRibbon(.43, .091, .024, .3, Color.FromArgb(108, 200, 231, 253));
        AddRibbon(.61, .088, .077, .9, Color.FromArgb(132, 97, 170, 242));
        AddRibbon(.69, .102, .018, 1.2, Color.FromArgb(135, 149, 207, 252));

        return Frozen(new DrawingBrush(drawing)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 1, 1),
            Stretch = Stretch.Fill
        });

        void AddRibbon(double center, double amplitude, double thickness, double phase, Color color)
        {
            var line = new StreamGeometry();
            using (var path = line.Open())
            {
                double Offset(double x) => center + amplitude * Math.Sin(x * 2 * Math.PI + phase) + .027 * Math.Sin(x * 4 * Math.PI - phase);
                path.BeginFigure(new Point(0, Offset(0)), false, false);
                for (int i = 1; i <= 64; i++)
                {
                    double x = i / 64d;
                    path.LineTo(new Point(x, Offset(x)), true, false);
                }
            }
            drawing.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(color), thickness), line));
        }
    }

    private static T Frozen<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}
