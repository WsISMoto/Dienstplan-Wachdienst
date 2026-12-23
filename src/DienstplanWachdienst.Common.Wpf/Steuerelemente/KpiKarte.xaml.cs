using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace DienstplanWachdienst.Common.Wpf.Steuerelemente;

/// <summary>Kennzahl-Karte im einheitlichen Design (Titel, großer Wert, Untertitel, farbiger Balken links).</summary>
public partial class KpiKarte : UserControl
{
    public static readonly DependencyProperty TitelProperty =
        DependencyProperty.Register(nameof(Titel), typeof(string), typeof(KpiKarte), new PropertyMetadata(""));

    public static readonly DependencyProperty WertProperty =
        DependencyProperty.Register(nameof(Wert), typeof(string), typeof(KpiKarte), new PropertyMetadata("–"));

    public static readonly DependencyProperty UntertitelProperty =
        DependencyProperty.Register(nameof(Untertitel), typeof(string), typeof(KpiKarte), new PropertyMetadata(""));

    public static readonly DependencyProperty AkzentProperty =
        DependencyProperty.Register(nameof(Akzent), typeof(Brush), typeof(KpiKarte), new PropertyMetadata(Brushes.SteelBlue));

    public KpiKarte()
    {
        InitializeComponent();
    }

    public string Titel { get => (string)GetValue(TitelProperty); set => SetValue(TitelProperty, value); }
    public string Wert { get => (string)GetValue(WertProperty); set => SetValue(WertProperty, value); }
    public string Untertitel { get => (string)GetValue(UntertitelProperty); set => SetValue(UntertitelProperty, value); }
    public Brush Akzent { get => (Brush)GetValue(AkzentProperty); set => SetValue(AkzentProperty, value); }
}
