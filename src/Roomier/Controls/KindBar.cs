using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using Roomier.ViewModels;

namespace Roomier.Controls;

/// <summary>A drive as one bar, with a colored part for each type of file. What's left over is free space.</summary>
public sealed class KindBar : FrameworkElement
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.Register(nameof(Parts), typeof(IEnumerable<KindTotal>), typeof(KindBar),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) =>
        {
            var bar = (KindBar)d;
            if (e.OldValue is INotifyCollectionChanged old) old.CollectionChanged -= bar.OnPartsChanged;
            if (e.NewValue is INotifyCollectionChanged now) now.CollectionChanged += bar.OnPartsChanged;
        }));
    public static readonly DependencyProperty TotalProperty = DependencyProperty.Register(nameof(Total), typeof(long), typeof(KindBar),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<KindTotal>? Parts { get => (IEnumerable<KindTotal>?)GetValue(PartsProperty); set => SetValue(PartsProperty, value); }
    public long Total { get => (long)GetValue(TotalProperty); set => SetValue(TotalProperty, value); }

    void OnPartsChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, x = 0;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), h / 2, h / 2));
        dc.DrawRectangle(Res.Brush("Surface2Brush"), null, new Rect(0, 0, w, h));
        double scale = w / Math.Max(1, Math.Max(Total, Parts?.Sum(p => p.Size) ?? 0));
        foreach (var p in Parts ?? [])
        {
            double part = p.Size * scale;
            // A 2-pixel gap keeps neighbors apart for people who can't tell their colors.
            if (part > 2.5) dc.DrawRectangle(p.Color, null, new Rect(x, 0, part - 2, h));
            x += part;
        }
        dc.Pop();
    }
}
