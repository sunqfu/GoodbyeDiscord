using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace GoodbyeDiscord.Controls
{
    /// <summary>
    /// Draws what the app does: packets travel left to right towards an
    /// inspection wall. While the bypass is off they break against it; while it
    /// is on, each one splits in two, slips through and joins up again.
    /// </summary>
    public sealed class PacketField : FrameworkElement
    {
        public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
            nameof(IsActive), typeof(bool), typeof(PacketField),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty IsPausedProperty = DependencyProperty.Register(
            nameof(IsPaused), typeof(bool), typeof(PacketField),
            new FrameworkPropertyMetadata(false, (d, _) => ((PacketField)d).UpdateLoop()));

        public bool IsActive
        {
            get => (bool)GetValue(IsActiveProperty);
            set => SetValue(IsActiveProperty, value);
        }

        public bool IsPaused
        {
            get => (bool)GetValue(IsPausedProperty);
            set => SetValue(IsPausedProperty, value);
        }

        private const int LaneCount = 10;
        private const int PacketCount = 20;
        private const double PacketHeight = 6;
        private const double SplitZone = 115;
        private const int AlphaSteps = 16;

        // Pre-quantized frozen alpha brushes eliminate 21 dc.PushOpacity() layers per frame.
        private static readonly Brush[] IdleBrushes = BuildAlphaRamp("#5C6B9E");
        private static readonly Brush[] BlockedBrushes = BuildAlphaRamp("#FF5C7A");
        private static readonly Brush[] FreeBrushes = BuildAlphaRamp("#22D3EE");
        private static readonly Brush[] WallBrushes = BuildAlphaRamp("#3C4A78");

        private sealed class Packet
        {
            public double X, Speed, Length, HitAge;
            public int Lane;
            public bool Hit;
        }

        private readonly Random _random = new(7);
        private readonly List<Packet> _packets = [];
        private TimeSpan _lastFrame;
        private double _openness; // 0 = wall closed, 1 = wall open
        private bool _running;

        public PacketField()
        {
            IsHitTestVisible = false;
            IsVisibleChanged += (_, _) => UpdateLoop();
            Loaded += (_, _) => UpdateLoop();
            Unloaded += (_, _) => SetLoop(false);
        }

        // No frames are produced while the window is hidden in the tray, covered by Settings,
        // unfocused, or when the user has turned Windows animations off.
        private void UpdateLoop() => SetLoop(IsVisible && !IsPaused && SystemParameters.ClientAreaAnimation);

        private void SetLoop(bool run)
        {
            if (run == _running) return;
            _running = run;
            if (run)
            {
                _lastFrame = TimeSpan.Zero;
                CompositionTarget.Rendering += OnFrame;
            }
            else
            {
                CompositionTarget.Rendering -= OnFrame;
            }
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _lastFrame) return;
            var dt = _lastFrame == TimeSpan.Zero ? 0.016 : Math.Min((now - _lastFrame).TotalSeconds, 0.05);
            _lastFrame = now;
            Step(dt);
            InvalidateVisual();
        }

        private void Step(double dt)
        {
            if (ActualWidth <= 0) return;
            EnsurePackets();
            var wall = ActualWidth / 2;
            _openness = Math.Clamp(_openness + (IsActive ? dt : -dt) * 2.2, 0, 1);

            foreach (var p in _packets)
            {
                if (p.Hit)
                {
                    p.HitAge += dt;
                    if (p.HitAge > 0.55) Respawn(p, -p.Length - _random.NextDouble() * 120);
                    continue;
                }

                var before = p.X;
                p.X += p.Speed * (IsActive ? 1.7 : 1) * dt;
                if (!IsActive && before + p.Length <= wall && p.X + p.Length > wall)
                {
                    p.X = wall - p.Length;
                    p.Hit = true;
                    p.HitAge = 0;
                }
                if (p.X > ActualWidth + 10) Respawn(p, -p.Length - _random.NextDouble() * 80);
            }
        }

        private void EnsurePackets()
        {
            while (_packets.Count < PacketCount)
            {
                var p = new Packet();
                Respawn(p, _random.NextDouble() * ActualWidth * (IsActive ? 1 : 0.45));
                _packets.Add(p);
            }
        }

        private void Respawn(Packet p, double x)
        {
            p.Length = 16 + _random.NextDouble() * 26;
            p.X = x;
            p.Speed = 55 + _random.NextDouble() * 60;
            p.Lane = _random.Next(LaneCount);
            p.Hit = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, wall = w / 2;
            if (w <= 0 || h <= 0) return;
            if (!SystemParameters.ClientAreaAnimation) _openness = IsActive ? 1 : 0;
            EnsurePackets();

            const int bars = 13;
            var barHeight = h / bars;
            var wallBrush = Pick(WallBrushes, 1 - _openness * 0.75);
            for (var i = 0; i < bars; i++)
            {
                var length = (barHeight - 5) * (1 - _openness * 0.7);
                var y = i * barHeight + (barHeight - length) / 2;
                dc.DrawRoundedRectangle(wallBrush, null, new Rect(wall - 1.5, y, 3, length), 1.5, 1.5);
            }

            var laneHeight = h / LaneCount;
            foreach (var p in _packets)
            {
                var y = laneHeight * (p.Lane + 0.5) - PacketHeight / 2;
                if (p.Hit) DrawBroken(dc, p, y, wall);
                else DrawTravelling(dc, p, y, wall, w);
            }
        }

        private static void DrawBroken(DrawingContext dc, Packet p, double y, double wall)
        {
            var t = Math.Clamp(p.HitAge / 0.55, 0, 1);
            var brush = Pick(BlockedBrushes, 1 - t);
            var squeezed = p.Length * Math.Max(0, 1 - t * 3);
            if (squeezed > 1) dc.DrawRoundedRectangle(brush, null, new Rect(wall - squeezed - 2, y, squeezed, PacketHeight), 3, 3);
            var ease = 1 - (1 - t) * (1 - t);
            for (var i = -1; i <= 1; i++)
            {
                var size = 4 - t * 2;
                dc.DrawEllipse(brush, null, new Point(wall - 5 - ease * (26 - Math.Abs(i) * 6), y + PacketHeight / 2 + i * ease * 15), size / 2, size / 2);
            }
        }

        private void DrawTravelling(DrawingContext dc, Packet p, double y, double wall, double w)
        {
            var centre = p.X + p.Length / 2;
            var opacity = Math.Clamp(Math.Min(centre, w - centre) / 50, 0, 1) * 0.95;
            if (opacity <= 0.02) return;

            var distance = Math.Abs(centre - wall);
            var split = _openness * Math.Max(0, 1 - distance / SplitZone);
            split = split * split * (3 - 2 * split);
            var brush = Pick(IsActive ? FreeBrushes : IdleBrushes, opacity);

            if (split < 0.02)
            {
                dc.DrawRoundedRectangle(brush, null, new Rect(p.X, y, p.Length, PacketHeight), 3.5, 3.5);
            }
            else
            {
                var half = p.Length / 2;
                var gap = split * 5;
                var lift = split * 7;
                dc.DrawRoundedRectangle(brush, null, new Rect(p.X - gap, y + lift, half - 1, PacketHeight), 3, 3);
                dc.DrawRoundedRectangle(brush, null, new Rect(p.X + half + gap, y - lift, half - 1, PacketHeight), 3, 3);
            }
        }

        private static Brush Pick(Brush[] ramp, double opacity)
        {
            var idx = (int)Math.Round(Math.Clamp(opacity, 0, 1) * (ramp.Length - 1));
            return ramp[idx];
        }

        private static Brush[] BuildAlphaRamp(string hex)
        {
            var baseColor = (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            var ramp = new Brush[AlphaSteps + 1];
            for (var i = 0; i <= AlphaSteps; i++)
            {
                var a = (byte)Math.Round(255.0 * i / AlphaSteps);
                var brush = new SolidColorBrush(Color.FromArgb(a, baseColor.R, baseColor.G, baseColor.B));
                brush.Freeze();
                ramp[i] = brush;
            }
            return ramp;
        }
    }
}
