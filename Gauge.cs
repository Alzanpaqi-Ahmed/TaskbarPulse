using System;
using System.Windows;
using System.Windows.Media;

namespace TaskbarPulse;
public sealed class Gauge : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(Gauge), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FullCircleProperty = DependencyProperty.Register(nameof(FullCircle), typeof(bool), typeof(Gauge), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsAlertProperty = DependencyProperty.Register(nameof(IsAlert),typeof(bool),typeof(Gauge),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
    internal static readonly SolidColorBrush Green = MakeBrush(Color.FromRgb(0x22,0xC5,0x5E));
    internal static readonly SolidColorBrush Red = MakeBrush(Color.FromRgb(0xEF,0x44,0x44));
    public static readonly DependencyProperty ProgressBrushProperty=DependencyProperty.Register(nameof(ProgressBrush),typeof(Brush),typeof(Gauge),new FrameworkPropertyMetadata(Green,FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty TrackBrushProperty=DependencyProperty.Register(nameof(TrackBrush),typeof(Brush),typeof(Gauge),new FrameworkPropertyMetadata(MakeBrush(Color.FromArgb(0x33,255,255,255)),FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeThicknessProperty=DependencyProperty.Register(nameof(StrokeThickness),typeof(double),typeof(Gauge),new FrameworkPropertyMetadata(2d,FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush ProgressBrush { get => (Brush)GetValue(ProgressBrushProperty); set => SetValue(ProgressBrushProperty,value); }
    public Brush TrackBrush { get => (Brush)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty,value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty,value); }
    public bool IsAlert { get => (bool)GetValue(IsAlertProperty); set => SetValue(IsAlertProperty,value); }
    public static readonly DependencyProperty IsChargingProperty=DependencyProperty.Register(nameof(IsCharging),typeof(bool),typeof(Gauge),new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.AffectsRender));
    public bool IsCharging { get => (bool)GetValue(IsChargingProperty); set => SetValue(IsChargingProperty,value); }
    internal bool UsesAlertColor => !IsCharging && (IsAlert || (!FullCircle && Value>0 && Value<=0.20));
    private static SolidColorBrush MakeBrush(Color color) { var brush=new SolidColorBrush(color); brush.Freeze(); return brush; }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty,value); }
    public bool FullCircle { get => (bool)GetValue(FullCircleProperty); set => SetValue(FullCircleProperty,value); }
    private static Pen MakePen(Brush brush,double thickness) { var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; pen.Freeze(); return pen; }
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double radius = Math.Max(0, Math.Min(ActualWidth,ActualHeight)/2 - Math.Max(2,StrokeThickness/2+0.5));
        Point center = new(ActualWidth/2, ActualHeight/2);
        double start = FullCircle ? -90 : 150, sweep = FullCircle ? 359.99 : 240;
        dc.DrawGeometry(null, MakePen(TrackBrush,StrokeThickness), Arc(center,radius,start,sweep));
        if (Value > 0) dc.DrawGeometry(null, MakePen(UsesAlertColor ? Red : ProgressBrush,StrokeThickness), Arc(center,radius,start,sweep*Math.Clamp(Value,0,1)));
    }
    private static Geometry Arc(Point center,double radius,double start,double sweep)
    {
        Point At(double a) => new(center.X+radius*Math.Cos(a*Math.PI/180),center.Y+radius*Math.Sin(a*Math.PI/180));
        var geometry = new StreamGeometry();
        using (var context = geometry.Open()) { context.BeginFigure(At(start),false,false); context.ArcTo(At(start+sweep),new Size(radius,radius),0,sweep>180,SweepDirection.Clockwise,true,false); }
        geometry.Freeze(); return geometry;
    }
}
