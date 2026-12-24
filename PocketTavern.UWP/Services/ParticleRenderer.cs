using System;
using System.Collections.Generic;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;
using PocketTavern.UWP.Models;

namespace PocketTavern.UWP.Services
{
    /// <summary>
    /// Config-driven particle background drawn with XAML shapes on a Canvas.
    /// Port of Android's ParticleBackground composable: multiple layers, seven shapes,
    /// five directions, edge fade, per-particle glow, rotation and a per-layer background glow.
    /// </summary>
    public sealed class ParticleRenderer
    {
        /// <summary>
        /// Android sizes are raw pixels on a ~2x-density screen; XAML units are effective pixels,
        /// so sizes are halved to keep particles the same physical size.
        /// </summary>
        private const double SizeScale = 0.5;

        private sealed class Particle
        {
            public ParticleLayer Layer;
            public double XRatio, StartOffset, Size, Speed, WobbleAmp, WobbleFreq, Alpha, RotationSpeed;
            public FrameworkElement Shape;
            public CompositeTransform ShapeTransform;
            public double HalfW, HalfH;
            public Ellipse Glow;
            public TranslateTransform GlowTransform;
            public double GlowRadius;
        }

        private sealed class GlowBand
        {
            public Rectangle Rect;
            public bool Bottom;   // true = glow at the bottom edge (particles rising)
        }

        private readonly Canvas _canvas;
        private readonly DispatcherTimer _timer = new DispatcherTimer();
        private readonly List<Particle> _particles = new List<Particle>();
        private readonly List<GlowBand> _glowBands = new List<GlowBand>();
        private readonly Random _rng = new Random();

        private ParticleEffectConfig _config;
        private Color _accent;
        private DateTime _startTime;
        private bool _built;
        private bool _sizeHooked;

        public ParticleRenderer(Canvas canvas)
        {
            _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
            _timer.Interval = TimeSpan.FromMilliseconds(33);   // ~30 fps keeps phones cool
            _timer.Tick += OnTick;
        }

        /// <summary>Starts rendering the effect. A null, disabled or empty effect just clears the canvas.</summary>
        public void Start(ParticleEffectConfig config, Color accent)
        {
            Stop();
            if (config == null || !config.Enabled || config.Layers == null || config.Layers.Count == 0)
                return;

            _config = config;
            _accent = accent;
            _startTime = DateTime.UtcNow;

            if (!_sizeHooked)
            {
                _canvas.SizeChanged += OnCanvasSizeChanged;
                _sizeHooked = true;
            }
            if (_canvas.ActualWidth > 0 && _canvas.ActualHeight > 0)
                Build();
        }

        /// <summary>Stops the animation and removes every particle.</summary>
        public void Stop()
        {
            _timer.Stop();
            if (_sizeHooked)
            {
                _canvas.SizeChanged -= OnCanvasSizeChanged;
                _sizeHooked = false;
            }
            _canvas.Children.Clear();
            _particles.Clear();
            _glowBands.Clear();
            _config = null;
            _built = false;
        }

        private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_config == null || e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
            if (!_built) Build();
            else LayoutGlowBands(e.NewSize.Width, e.NewSize.Height);
        }

        // ── Construction ──────────────────────────────────────────────────────

        private void Build()
        {
            _built = true;
            double w = _canvas.ActualWidth, h = _canvas.ActualHeight;

            // Resolve colors per layer: empty = accent plus a lighter accent
            var layerColors = new List<List<Color>>();
            foreach (var layer in _config.Layers)
            {
                if (layer.Colors == null || layer.Colors.Count == 0)
                {
                    var lighter = Color.FromArgb(255,
                        (byte)(_accent.R + (255 - _accent.R) / 2),
                        (byte)(_accent.G + (255 - _accent.G) / 2),
                        (byte)(_accent.B + (255 - _accent.B) / 2));
                    layerColors.Add(new List<Color> { Color.FromArgb(255, _accent.R, _accent.G, _accent.B), lighter });
                }
                else layerColors.Add(layer.Colors);
            }

            // Per-layer directional glow — each layer glows at the edge its particles come from
            if (_config.BackgroundGlow)
            {
                for (int i = 0; i < _config.Layers.Count; i++)
                {
                    var glowColor = layerColors[i].Count > 0 ? layerColors[i][0] : _accent;
                    var bottom = _config.Layers[i].Direction == "up";
                    var rect = new Rectangle
                    {
                        Fill = BuildGlowBrush(glowColor, _config.BackgroundGlowOpacity, bottom),
                        IsHitTestVisible = false
                    };
                    _canvas.Children.Add(rect);
                    _glowBands.Add(new GlowBand { Rect = rect, Bottom = bottom });
                }
                LayoutGlowBands(w, h);
            }

            for (int li = 0; li < _config.Layers.Count; li++)
            {
                var layer = _config.Layers[li];
                var colors = layerColors[li];
                if (colors.Count == 0) continue;

                var brushes = new List<SolidColorBrush>();
                foreach (var c in colors) brushes.Add(new SolidColorBrush(c));

                int count = Math.Max(0, Math.Min(layer.Count, 200));
                for (int i = 0; i < count; i++)
                {
                    var brush = brushes[_rng.Next(brushes.Count)];
                    var p = new Particle
                    {
                        Layer         = layer,
                        XRatio        = _rng.NextDouble(),
                        StartOffset   = _rng.NextDouble(),
                        Size          = (_rng.NextDouble() * (layer.SizeMax - layer.SizeMin) + layer.SizeMin) * SizeScale,
                        Speed         = _rng.NextDouble() * (layer.SpeedMax - layer.SpeedMin) + layer.SpeedMin,
                        WobbleAmp     = _rng.NextDouble() * layer.WobbleAmplitude * 0.8 + layer.WobbleAmplitude * 0.2,
                        WobbleFreq    = _rng.NextDouble() * layer.WobbleFrequency * 0.5 + layer.WobbleFrequency * 0.5,
                        Alpha         = _rng.NextDouble() * (layer.OpacityMax - layer.OpacityMin) + layer.OpacityMin,
                        RotationSpeed = layer.Rotation ? _rng.NextDouble() * 360.0 : 0.0
                    };
                    if (p.Size < 0.25) p.Size = 0.25;

                    if (layer.Glow && layer.GlowRadius > 0 && layer.GlowOpacity > 0)
                    {
                        p.GlowRadius = p.Size * layer.GlowRadius;
                        p.GlowTransform = new TranslateTransform();
                        p.Glow = new Ellipse
                        {
                            Width = p.GlowRadius * 2,
                            Height = p.GlowRadius * 2,
                            Fill = brush,
                            Opacity = 0,
                            IsHitTestVisible = false,
                            RenderTransform = p.GlowTransform
                        };
                        _canvas.Children.Add(p.Glow);
                    }

                    p.Shape = CreateShape(layer.Shape, p.Size, brush, out p.HalfW, out p.HalfH);
                    p.ShapeTransform = new CompositeTransform();
                    p.Shape.RenderTransformOrigin = new Point(0.5, 0.5);
                    p.Shape.RenderTransform = p.ShapeTransform;
                    p.Shape.Opacity = 0;
                    p.Shape.IsHitTestVisible = false;
                    _canvas.Children.Add(p.Shape);

                    _particles.Add(p);
                }
            }

            UpdateFrame();
            _timer.Start();
        }

        private static Brush BuildGlowBrush(Color color, float opacity, bool bottom)
        {
            byte strong = (byte)Math.Max(0, Math.Min(255, Math.Round(opacity * 255)));
            byte weak   = (byte)Math.Max(0, Math.Min(255, Math.Round(opacity * 0.3 * 255)));
            var clear = Color.FromArgb(0, color.R, color.G, color.B);
            var mid   = Color.FromArgb(weak, color.R, color.G, color.B);
            var full  = Color.FromArgb(strong, color.R, color.G, color.B);

            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            brush.GradientStops.Add(new GradientStop { Color = bottom ? clear : full, Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = mid, Offset = 0.5 });
            brush.GradientStops.Add(new GradientStop { Color = bottom ? full : clear, Offset = 1 });
            return brush;
        }

        private void LayoutGlowBands(double w, double h)
        {
            foreach (var band in _glowBands)
            {
                band.Rect.Width = w;
                band.Rect.Height = h * 0.35;
                Canvas.SetLeft(band.Rect, 0);
                Canvas.SetTop(band.Rect, band.Bottom ? h * 0.65 : 0);
            }
        }

        /// <summary>
        /// Builds one particle visual centered in a box of (2*halfW) x (2*halfH).
        /// <paramref name="r"/> is the particle "size" (a radius, as on Android).
        /// </summary>
        private static FrameworkElement CreateShape(string shape, double r, Brush brush, out double halfW, out double halfH)
        {
            halfW = r;
            halfH = r;
            switch (shape)
            {
                case "square":
                case "diamond":   // the 45° turn is applied through the transform
                    return new Rectangle { Width = r * 2, Height = r * 2, Fill = brush };

                case "star":
                {
                    var poly = new Polygon { Width = r * 2, Height = r * 2, Fill = brush };
                    const int points = 5;
                    double inner = r * 0.4;
                    for (int i = 0; i < points * 2; i++)
                    {
                        double rad = i % 2 == 0 ? r : inner;
                        double angle = Math.PI / points * i - Math.PI / 2;
                        poly.Points.Add(new Point(r + rad * Math.Cos(angle), r + rad * Math.Sin(angle)));
                    }
                    return poly;
                }

                case "snowflake":
                {
                    var group = new GeometryGroup();
                    var center = new Point(r, r);
                    for (int i = 0; i < 6; i++)
                    {
                        double angle = Math.PI / 3 * i;
                        group.Children.Add(new LineGeometry
                        {
                            StartPoint = center,
                            EndPoint = new Point(r + r * Math.Cos(angle), r + r * Math.Sin(angle))
                        });
                        // Small branches at 60% out
                        var b = new Point(r + r * 0.6 * Math.Cos(angle), r + r * 0.6 * Math.Sin(angle));
                        double branchLen = r * 0.3;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            double ba = angle + side * Math.PI / 4;
                            group.Children.Add(new LineGeometry
                            {
                                StartPoint = b,
                                EndPoint = new Point(b.X + branchLen * Math.Cos(ba), b.Y + branchLen * Math.Sin(ba))
                            });
                        }
                    }
                    return new Path
                    {
                        Width = r * 2,
                        Height = r * 2,
                        Data = group,
                        Stroke = brush,
                        StrokeThickness = Math.Max(r * 0.25, 0.8 * SizeScale)
                    };
                }

                case "raindrop":
                {
                    double thickness = Math.Max(r * 0.6, 0.5);
                    halfW = thickness / 2;
                    halfH = r * 2;
                    return new Line
                    {
                        X1 = halfW, Y1 = 0, X2 = halfW, Y2 = r * 4,
                        Width = thickness,
                        Height = r * 4,
                        Stroke = brush,
                        StrokeThickness = thickness,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round
                    };
                }

                case "cloud":
                {
                    // Cumulus shape: flat base with three lobes. Box is 3r wide and 1.4r tall,
                    // with the particle center at (1.5r, 1.1r) — the same proportions as Android's path.
                    halfW = r * 1.5;
                    halfH = r * 0.7;
                    double cx = r * 1.5, cy = r * 1.1;
                    double baseY = cy + r * 0.3, baseTop = cy - r * 0.1;
                    var group = new GeometryGroup { FillRule = FillRule.Nonzero };
                    // Base slab joining the lobes
                    group.Children.Add(new RectangleGeometry
                    {
                        Rect = new Rect(cx - r * 0.85, baseTop - r * 0.15, r * 1.7, baseY - (baseTop - r * 0.15))
                    });
                    // Right lobe
                    group.Children.Add(EllipseFromRect(cx + r * 0.2, baseTop - r * 0.6, cx + r * 1.5, baseY));
                    // Center lobe — tallest bump
                    group.Children.Add(EllipseFromRect(cx - r * 0.6, baseTop - r * 1.0, cx + r * 0.6, baseTop + r * 0.2));
                    // Left lobe
                    group.Children.Add(EllipseFromRect(cx - r * 1.5, baseTop - r * 0.5, cx - r * 0.2, baseY));
                    return new Path { Width = r * 3, Height = r * 1.4, Data = group, Fill = brush };
                }

                default:   // circle
                    return new Ellipse { Width = r * 2, Height = r * 2, Fill = brush };
            }
        }

        private static EllipseGeometry EllipseFromRect(double left, double top, double right, double bottom)
        {
            return new EllipseGeometry
            {
                Center = new Point((left + right) / 2, (top + bottom) / 2),
                RadiusX = Math.Abs(right - left) / 2,
                RadiusY = Math.Abs(bottom - top) / 2
            };
        }

        // ── Animation ─────────────────────────────────────────────────────────

        private void OnTick(object sender, object e)
        {
            try { UpdateFrame(); }
            catch { _timer.Stop(); }
        }

        private void UpdateFrame()
        {
            var cfg = _config;
            if (cfg == null) return;
            double w = _canvas.ActualWidth, h = _canvas.ActualHeight;
            if (w <= 0 || h <= 0) return;

            double duration = Math.Max(500, cfg.AnimationDuration);
            double progress = (DateTime.UtcNow - _startTime).TotalMilliseconds / duration;
            double fadeEdge = cfg.FadeEdgePercent;

            foreach (var p in _particles)
            {
                double cycle = progress * p.Speed + p.StartOffset;
                cycle -= Math.Floor(cycle);

                double wobble = Math.Sin(cycle * p.WobbleFreq * 6.28) * p.WobbleAmp;
                double wobbleX = wobble * w * 0.07;
                double wobbleY = wobble * h * 0.07;

                double x, y;
                switch (p.Layer.Direction)
                {
                    case "down":
                        x = p.XRatio * w + wobbleX; y = h * cycle; break;
                    case "left":
                        x = w * (1 - cycle); y = p.XRatio * h + wobbleY; break;
                    case "right":
                        x = w * cycle; y = p.XRatio * h + wobbleY; break;
                    case "random":
                    {
                        double angle = p.StartOffset * 6.28;
                        x = p.XRatio * w + Math.Cos(angle) * cycle * w * 0.3 + wobbleX;
                        y = 0.5 * h + Math.Sin(angle) * cycle * h * 0.3 + wobbleY;
                        break;
                    }
                    default:   // up
                        x = p.XRatio * w + wobbleX; y = h * (1 - cycle); break;
                }

                double fade = 1;
                if (fadeEdge > 0)
                    fade = Math.Min(Math.Min(cycle / fadeEdge, (1 - cycle) / fadeEdge), 1);
                double a = p.Alpha * fade;
                if (a < 0) a = 0;
                if (a > 1) a = 1;

                p.Shape.Opacity = a;
                p.ShapeTransform.TranslateX = x - p.HalfW;
                p.ShapeTransform.TranslateY = y - p.HalfH;
                double rot = p.RotationSpeed * cycle;
                if (p.Layer.Shape == "diamond") rot += 45;
                if (p.Layer.Shape != "circle" && p.Layer.Shape != "raindrop" && p.Layer.Shape != "cloud")
                    p.ShapeTransform.Rotation = rot;

                if (p.Glow != null)
                {
                    p.Glow.Opacity = Math.Min(1, a * p.Layer.GlowOpacity);
                    p.GlowTransform.X = x - p.GlowRadius;
                    p.GlowTransform.Y = y - p.GlowRadius;
                }
            }
        }
    }
}
