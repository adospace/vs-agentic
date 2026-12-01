using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using VsAgentic.Services.Services;

namespace VsAgentic.UI.Controls;

/// <summary>
/// Turns a text (the address of a remote session) into a QR code image:
/// dark modules on white with the four-module quiet zone the standard asks
/// for. Black on white in every theme: a phone camera reads a code reliably
/// only with dark modules on a light ground. Null for empty text or text too
/// long for <see cref="QrCode"/>.
///
/// A vector image, so it stays sharp at any zoom. Bind it to an Image with
/// RenderOptions.EdgeMode="Aliased", or the module edges blur.
/// </summary>
public sealed class QrCodeImageConverter : IValueConverter
{
    private const int QuietZone = 4;

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string text || text.Length == 0) return null;

        QrCode qr;
        try { qr = QrCode.Encode(text); }
        catch (ArgumentException) { return null; }

        var side = qr.Size + 2 * QuietZone;
        var dark = new StreamGeometry();
        using (var ctx = dark.Open())
        {
            for (var y = 0; y < qr.Size; y++)
            {
                for (var x = 0; x < qr.Size; x++)
                {
                    if (!qr.IsDark(x, y)) continue;
                    // One run of dark modules per figure keeps the geometry small.
                    var start = x;
                    while (x + 1 < qr.Size && qr.IsDark(x + 1, y)) x++;
                    double left = start + QuietZone, top = y + QuietZone, right = x + 1 + QuietZone, bottom = top + 1;
                    ctx.BeginFigure(new Point(left, top), isFilled: true, isClosed: true);
                    ctx.PolyLineTo(new[] { new Point(right, top), new Point(right, bottom), new Point(left, bottom) }, isStroked: false, isSmoothJoin: false);
                }
            }
        }
        dark.Freeze();

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, side, side))));
        group.Children.Add(new GeometryDrawing(Brushes.Black, null, dark));
        group.Freeze();

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
