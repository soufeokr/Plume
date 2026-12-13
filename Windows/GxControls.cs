using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Plume;

/// <summary>Éléments dessinés à la manière d'Opera GX : jauge circulaire, réglette, cadre octogonal.</summary>
public static class Gx
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static Brush Res(FrameworkElement owner, string key) =>
        owner.TryFindResource(key) as Brush ?? Brushes.Gray;

    public static Typeface Head(FrameworkElement owner, FontWeight weight) =>
        new(owner.TryFindResource("HeadFont") as FontFamily ?? new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal);

    public static FormattedText Text(FrameworkElement owner, string text, double size, Brush brush, FontWeight? weight = null) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Head(owner, weight ?? FontWeights.SemiBold),
            size, brush, VisualTreeHelper.GetDpi(owner).PixelsPerDip);

    /// <summary>En-tête de carte : icône colorée, TITRE, ⓘ (info-bulle) et, à droite, un interrupteur facultatif.</summary>
    public static Grid Header(string title, string iconKey, string info, CheckBox? toggle = null)
    {
        var icon = Ui.Icon(iconKey, "IcoSm");
        icon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Accent");
        icon.Margin = new Thickness(0, 0, 10, 0);
        var name = Ui.Text(title.ToUpperInvariant(), 15, "TextMain", head: true, weight: FontWeights.Bold);
        var help = Ui.Text("ⓘ", 13, "TextDim");
        help.Margin = new Thickness(8, 0, 0, 0);
        help.ToolTip = info;
        help.Cursor = System.Windows.Input.Cursors.Help;

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(icon);
        left.Children.Add(name);
        left.Children.Add(help);

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(left);
        if (toggle != null)
        {
            Grid.SetColumn(toggle, 1);
            head.Children.Add(toggle);
        }
        return head;
    }

    public static CheckBox Toggle(bool on, Action<bool> changed, string tooltip = "")
    {
        var box = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
        if (tooltip != "") box.ToolTip = tooltip;
        box.SetResourceReference(FrameworkElement.StyleProperty, "GxToggle");
        box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    public static Border Card(params UIElement[] children)
    {
        var stack = new StackPanel();
        foreach (var c in children) stack.Children.Add(c);
        var card = new Border { Child = stack };
        card.SetResourceReference(FrameworkElement.StyleProperty, "GxCard");
        return card;
    }

    public static TextBlock Label(string text, double size = 13.5, string brush = "TextMain", bool bold = true)
    {
        var t = Ui.Text(text, size, brush, head: true, weight: bold ? FontWeights.SemiBold : FontWeights.Normal);
        t.TextTrimming = TextTrimming.None;
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    /// <summary>
    /// Réglette d'Opera GX : la valeur dans une petite étiquette au-dessus du curseur, puis « MIN ||||| MAX ».
    /// </summary>
    public static (UIElement View, Slider Slider) ValueSlider(double min, double max, double step, double value,
        Func<double, string> format, Action<double> changed, Action released)
    {
        var slider = new Slider
        {
            Minimum = min, Maximum = max, TickFrequency = step, IsSnapToTickEnabled = true,
            Value = Math.Clamp(value, min, max), IsMoveToPointEnabled = true,
        };
        var badgeText = Ui.Text(format(slider.Value), 12, "TextMain", head: true);
        var badge = new Border
        {
            BorderThickness = new Thickness(1), Padding = new Thickness(6, 1, 6, 1), CornerRadius = new CornerRadius(2),
            Child = badgeText,
        };
        badge.SetResourceReference(Border.BorderBrushProperty, "Accent");
        badge.SetResourceReference(Border.BackgroundProperty, "BgDeep");

        var canvas = new Canvas { Height = 22, ClipToBounds = false };
        canvas.Children.Add(badge);
        void Place()
        {
            double range = slider.Maximum - slider.Minimum;
            double fraction = range > 0 ? (slider.Value - slider.Minimum) / range : 0;
            badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double usable = Math.Max(0, canvas.ActualWidth - 16);
            double x = 8 + fraction * usable - badge.DesiredSize.Width / 2;
            Canvas.SetLeft(badge, Math.Clamp(x, 0, Math.Max(0, canvas.ActualWidth - badge.DesiredSize.Width)));
        }
        canvas.SizeChanged += (_, _) => Place();
        slider.ValueChanged += (_, e) =>
        {
            badgeText.Text = format(e.NewValue);
            Place();
            changed(e.NewValue);
        };
        slider.PreviewMouseLeftButtonUp += (_, _) => released();
        slider.LostMouseCapture += (_, _) => released();

        var scale = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        scale.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        scale.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        scale.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var minText = Ui.Text("MIN", 11, "TextMain", head: true, weight: FontWeights.SemiBold);
        var maxText = Ui.Text("MAX", 11, "TextMain", head: true, weight: FontWeights.SemiBold);
        var strip = new TickStrip { Margin = new Thickness(8, 0, 8, 0), Height = 10 };
        Grid.SetColumn(strip, 1);
        Grid.SetColumn(maxText, 2);
        scale.Children.Add(minText);
        scale.Children.Add(strip);
        scale.Children.Add(maxText);

        var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(canvas);
        panel.Children.Add(slider);
        panel.Children.Add(scale);
        return (panel, slider);
    }
}

/// <summary>Bande de petits traits verticaux entre MIN et MAX.</summary>
public sealed class TickStrip : FrameworkElement
{
    protected override void OnRender(DrawingContext dc)
    {
        var pen = new Pen(Gx.Res(this, "Border"), 1);
        pen.Freeze();
        for (double x = 0.5; x < ActualWidth; x += 4)
            dc.DrawLine(pen, new Point(x, 1), new Point(x, ActualHeight - 1));
    }
}

/// <summary>Jauge circulaire du limiteur de RAM (valeur au centre, graduations, repère de la limite).</summary>
public sealed class GxGauge : FrameworkElement
{
    public double Value { get; set; }      // Go utilisés
    public double Max { get; set; } = 16;  // Go de la graduation
    public double Limit { get; set; } = -1; // Go, ou -1
    public bool Active { get; set; }
    public string Unit { get; set; } = "GB";

    const double Start = 135, Sweep = 270;

    static Point On(Point c, double r, double degrees)
    {
        double a = degrees * Math.PI / 180;
        return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
    }

    static Geometry Arc(Point c, double r, double from, double sweep)
    {
        sweep = Math.Clamp(sweep, 0.01, 359.99);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(On(c, r, from), false, false);
            ctx.ArcTo(On(c, r, from + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }

    public void Refresh() => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 40) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double R = size / 2 - 2;

        var dim = Gx.Res(this, "TextDim");
        var line = Gx.Res(this, "Border");
        var accent = Gx.Res(this, "Accent");
        var main = Gx.Res(this, "TextMain");
        var deep = Gx.Res(this, "BgDeep");

        // Anneau extérieur fin
        dc.DrawGeometry(null, new Pen(line, 1), Arc(c, R, Start, Sweep));
        // Disque intérieur
        dc.DrawEllipse(deep, new Pen(line, 1), c, R * 0.62, R * 0.62);
        dc.DrawEllipse(null, new Pen(line, 1), c, R * 0.70, R * 0.70);

        // Graduations : une par unité, plus longues à 0, au milieu et au maximum
        double max = Math.Max(1, Max);
        int steps = (int)Math.Round(max);
        var tickPen = new Pen(dim, 2) { StartLineCap = PenLineCap.Flat };
        for (int i = 0; i <= steps; i++)
        {
            double deg = Start + Sweep * i / steps;
            bool major = i == 0 || i == steps || i * 2 == steps;
            double inner = major ? R * 0.80 : R * 0.84;
            dc.DrawLine(tickPen, On(c, inner, deg), On(c, R * 0.90, deg));
        }

        // Arc de la valeur (couleur du thème quand le limiteur est actif)
        double fraction = Math.Clamp(Value / max, 0, 1);
        var valuePen = new Pen(Active ? accent : dim, R * 0.07) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        dc.DrawGeometry(null, new Pen(line, R * 0.07), Arc(c, R * 0.76, Start, Sweep));
        if (fraction > 0) dc.DrawGeometry(null, valuePen, Arc(c, R * 0.76, Start, Sweep * Math.Max(fraction, 0.004)));

        // Repère de la limite
        if (Limit > 0)
        {
            double deg = Start + Sweep * Math.Clamp(Limit / max, 0, 1);
            dc.DrawLine(new Pen(Active ? accent : dim, 3), On(c, R * 0.70, deg), On(c, R * 0.95, deg));
        }

        // Étiquettes 0, milieu, maximum
        void Label(string text, double deg, double radius)
        {
            var t = Gx.Text(this, text, Math.Max(11, R * 0.11), main, FontWeights.Bold);
            var p = On(c, radius, deg);
            dc.DrawText(t, new Point(p.X - t.Width / 2, p.Y - t.Height / 2));
        }
        Label("0", Start, R * 1.02 - 4);
        Label(((int)Math.Round(max / 2)).ToString(), Start + Sweep / 2, R * 1.02 - 4);
        Label(((int)Math.Round(max)).ToString(), Start + Sweep, R * 1.02 - 4);

        // Valeur au centre
        var value = Gx.Text(this, Value.ToString(Value >= 10 ? "0" : "0.0", CultureInfo.InvariantCulture), R * 0.36, main, FontWeights.Bold);
        var unit = Gx.Text(this, Unit, R * 0.12, dim, FontWeights.Bold);
        double top = c.Y - (value.Height + unit.Height) / 2;
        dc.DrawText(value, new Point(c.X - value.Width / 2, top));
        dc.DrawText(unit, new Point(c.X - unit.Width / 2, top + value.Height - R * 0.04));
    }
}

/// <summary>Cadre octogonal de GX Cleaner, avec les coins soulignés dans la couleur du thème.</summary>
public sealed class GxOctagon : Decorator
{
    static Point[] Octagon(Rect r, double cut) => new[]
    {
        new Point(r.Left + cut, r.Top), new Point(r.Right - cut, r.Top), new Point(r.Right, r.Top + cut),
        new Point(r.Right, r.Bottom - cut), new Point(r.Right - cut, r.Bottom), new Point(r.Left + cut, r.Bottom),
        new Point(r.Left, r.Bottom - cut), new Point(r.Left, r.Top + cut),
    };

    static Geometry Poly(Point[] pts)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(pts[0], true, true);
            ctx.PolyLineTo(pts.Skip(1).ToList(), true, false);
        }
        g.Freeze();
        return g;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var line = Gx.Res(this, "Border");
        var accent = Gx.Res(this, "Accent");
        var deep = Gx.Res(this, "BgDeep");
        var r = new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2));
        if (r.Width < 40 || r.Height < 40) return;
        double cut = Math.Min(r.Width, r.Height) * 0.16;

        // Octogone extérieur, octogone intérieur
        dc.DrawGeometry(null, new Pen(line, 1), Poly(Octagon(r, cut)));
        var inner = r;
        inner.Inflate(-r.Width * 0.12, -r.Height * 0.12);
        dc.DrawGeometry(deep, new Pen(line, 1), Poly(Octagon(inner, cut * 0.75)));

        // Coins épais en couleur
        var pen = new Pen(accent, 4) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        var o = Octagon(r, cut);
        double seg = Math.Min(r.Width, r.Height) * 0.12;
        Point Toward(Point a, Point b, double length)
        {
            var v = b - a;
            if (v.Length < 1) return a;
            v.Normalize();
            return a + v * length;
        }
        // chaque coupe en biais, prolongée un peu sur les bords voisins
        for (int i = 1; i < 8; i += 2)
        {
            var a = o[i]; var b = o[(i + 1) % 8];
            var before = o[i - 1];
            var after = o[(i + 2) % 8];
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(Toward(a, before, seg), false, false);
                ctx.LineTo(a, true, true);
                ctx.LineTo(b, true, true);
                ctx.LineTo(Toward(b, after, seg), true, true);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
        // Petits traits au milieu du haut et du bas
        dc.DrawLine(pen, new Point(r.Left + r.Width * 0.44, r.Top), new Point(r.Left + r.Width * 0.56, r.Top));
        dc.DrawLine(pen, new Point(r.Left + r.Width * 0.44, r.Bottom), new Point(r.Left + r.Width * 0.56, r.Bottom));
        // Points sur les côtés
        for (int k = -1; k <= 1; k++)
        {
            dc.DrawEllipse(line, null, new Point(r.Left + r.Width * 0.075, r.Top + r.Height / 2 + k * 9), 1.6, 1.6);
            dc.DrawEllipse(line, null, new Point(r.Right - r.Width * 0.075, r.Top + r.Height / 2 + k * 9), 1.6, 1.6);
        }
    }
}
