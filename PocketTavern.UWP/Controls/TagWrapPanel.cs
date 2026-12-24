using System;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace PocketTavern.UWP.Controls
{
    /// <summary>
    /// Lays children out left to right and wraps to a new row when the width runs out
    /// (the tag chips in the character editor; Android uses FlowRow).
    /// </summary>
    public sealed class TagWrapPanel : Panel
    {
        public static readonly DependencyProperty HorizontalSpacingProperty =
            DependencyProperty.Register(nameof(HorizontalSpacing), typeof(double), typeof(TagWrapPanel),
                new PropertyMetadata(6.0, OnLayoutPropertyChanged));

        public static readonly DependencyProperty VerticalSpacingProperty =
            DependencyProperty.Register(nameof(VerticalSpacing), typeof(double), typeof(TagWrapPanel),
                new PropertyMetadata(6.0, OnLayoutPropertyChanged));

        public double HorizontalSpacing
        {
            get => (double)GetValue(HorizontalSpacingProperty);
            set => SetValue(HorizontalSpacingProperty, value);
        }

        public double VerticalSpacing
        {
            get => (double)GetValue(VerticalSpacingProperty);
            set => SetValue(VerticalSpacingProperty, value);
        }

        private static void OnLayoutPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            (d as TagWrapPanel)?.InvalidateMeasure();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            double maxWidth = availableSize.Width;
            double x = 0, y = 0, rowHeight = 0, usedWidth = 0;
            foreach (var child in Children)
            {
                child.Measure(new Size(maxWidth, double.PositiveInfinity));
                var size = child.DesiredSize;
                if (x > 0 && x + size.Width > maxWidth)
                {
                    y += rowHeight + VerticalSpacing;
                    x = 0;
                    rowHeight = 0;
                }
                x += size.Width;
                usedWidth = Math.Max(usedWidth, x);
                x += HorizontalSpacing;
                rowHeight = Math.Max(rowHeight, size.Height);
            }
            double width = double.IsInfinity(maxWidth) ? usedWidth : Math.Min(usedWidth, maxWidth);
            return new Size(width, y + rowHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double x = 0, y = 0, rowHeight = 0;
            foreach (var child in Children)
            {
                var size = child.DesiredSize;
                if (x > 0 && x + size.Width > finalSize.Width)
                {
                    y += rowHeight + VerticalSpacing;
                    x = 0;
                    rowHeight = 0;
                }
                child.Arrange(new Rect(x, y, Math.Min(size.Width, finalSize.Width), size.Height));
                x += size.Width + HorizontalSpacing;
                rowHeight = Math.Max(rowHeight, size.Height);
            }
            return finalSize;
        }
    }
}
