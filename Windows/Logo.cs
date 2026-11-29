using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Plume;

/// <summary>
/// Le logo de Plume dessiné en vectoriel (même tracé que logo/plume-logo.svg),
/// aux couleurs de n'importe quel thème.
/// </summary>
public static class Logo
{
    const string Vane = "M262,36 C302,72 326,130 322,198 C318,262 294,316 264,362 L250,372 C204,330 170,268 170,196 C170,124 214,70 262,36 Z";
    const string Splits = "M166,206 L172,232 L240,274 Z M196,292 L210,312 L246,334 Z M322,140 L322,162 L274,196 Z M318,232 L310,254 L268,284 Z";
    const string Shaft = "M261,60 C258,170 256,280 256,376";
    const string Quill = "M256,374 C256,410 256,440 255,476";

    /// <summary>
    /// Logo de la taille demandée. withBackground : avec le carré arrondi et le halo (icône) ;
    /// sinon la plume seule, agrandie (barre latérale).
    /// </summary>
    public static FrameworkElement Create(Theme theme, Color accent, double size, bool withBackground)
    {
        var canvas = new Canvas { Width = 512, Height = 512 };

        if (withBackground)
        {
            var deep = Theme.Parse(theme.BgDeep);
            var top = theme.IsLight ? Theme.Parse(theme.BgPanel) : Theme.Mix(deep, Colors.White, 0.06);
            canvas.Children.Add(new Rectangle
            {
                Width = 512, Height = 512, RadiusX = 112, RadiusY = 112,
                Fill = new LinearGradientBrush(top, deep, 90),
            });
            var glow = new RadialGradientBrush();
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x52, accent.R, accent.G, accent.B), 0));
            glow.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1));
            var halo = new Ellipse { Width = 400, Height = 400, Fill = glow };
            Canvas.SetLeft(halo, 56);
            Canvas.SetTop(halo, 56);
            canvas.Children.Add(halo);
        }

        var feather = new Canvas { Width = 512, Height = 512 };

        var vane = new CombinedGeometry(GeometryCombineMode.Exclude, Geometry.Parse(Vane), Geometry.Parse(Splits));
        var fill = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(256, 380),
            EndPoint = new Point(256, 40),
        };
        fill.GradientStops.Add(new GradientStop(Theme.Mix(accent, Colors.Black, 0.13), 0));
        fill.GradientStops.Add(new GradientStop(accent, 0.5));
        fill.GradientStops.Add(new GradientStop(Theme.Mix(accent, Colors.White, 0.45), 1));
        feather.Children.Add(new Path { Data = vane, Fill = fill });

        feather.Children.Add(new Path
        {
            Data = Geometry.Parse(Shaft), Stroke = new SolidColorBrush(Color.FromArgb(0x80, 0x0E, 0x0C, 0x15)),
            StrokeThickness = 7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        });
        feather.Children.Add(new Path
        {
            Data = Geometry.Parse(Quill), Stroke = new SolidColorBrush(Theme.Mix(accent, Colors.White, 0.8)),
            StrokeThickness = 10, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
        });

        // Inclinée comme une plume d'écriture, puis agrandie autour du centre
        double scale = withBackground ? 1.16 : 1.38;
        var transform = new TransformGroup();
        transform.Children.Add(new TranslateTransform(-256, -256));
        transform.Children.Add(new ScaleTransform(scale, scale));
        transform.Children.Add(new RotateTransform(42));
        transform.Children.Add(new TranslateTransform(256, 256));
        feather.RenderTransform = transform;
        canvas.Children.Add(feather);

        return new Viewbox { Width = size, Height = size, Child = canvas };
    }

    /// <summary>Icône de fenêtre (barre des tâches) aux couleurs du thème.</summary>
    public static BitmapSource RenderIcon(Theme theme, Color accent, int pixels = 64)
    {
        var logo = Create(theme, accent, pixels, withBackground: true);
        logo.Measure(new Size(pixels, pixels));
        logo.Arrange(new Rect(0, 0, pixels, pixels));
        logo.UpdateLayout();
        var bitmap = new RenderTargetBitmap(pixels, pixels, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(logo);
        var frame = BitmapFrame.Create(bitmap);
        frame.Freeze();
        return frame;
    }
}
