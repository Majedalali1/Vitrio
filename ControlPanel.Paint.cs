using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Vitrio;

/// <summary>
/// The panel's colours. It has one brush for each, for as long as it's open, and everything in it is painted with those: another
/// theme changes the brushes themselves, so nothing can be left in the colours before.
/// </summary>
public partial class ControlPanel
{
    readonly Dictionary<string, Tone> _live = new();

    /// <summary>
    /// A brush whose colour can always be changed. WPF freezes a brush as soon as a style uses it, except when its colour comes
    /// from a binding: so that's where it comes from.
    /// </summary>
    sealed class Tone : INotifyPropertyChanged
    {
        static readonly PropertyChangedEventArgs Changed = new(nameof(Color));
        public event PropertyChangedEventHandler? PropertyChanged;
        public SolidColorBrush Brush { get; } = new();
        Color _color;
        public Color Color { get => _color; set { if (_color == value) return; _color = value; PropertyChanged?.Invoke(this, Changed); } }

        public Tone(Color c)
        {
            _color = c;
            BindingOperations.SetBinding(Brush, SolidColorBrush.ColorProperty, new Binding(nameof(Color)) { Source = this, Mode = BindingMode.OneWay });
        }
    }

    /// <summary>Before anything is built, then at every change of theme (App.ApplyTheme).</summary>
    public void Paint()
    {
        var c = App.Colours();
        var clear = Colors.Transparent;
        Color white = Colors.White, text = c["Text"];
        bool dark = App.IsDark;
        static Color A(Color x, double a) => Color.FromArgb((byte)Math.Round(a * 255), x.R, x.G, x.B);
        c["Solid"] = c["MenuFill"] = c["Side"];
        c["MenuRim"] = c["Stroke"];
        c["BtnRim"] = c["Bar"] = c["Edge"];
        c["BtnFill"] = c["SegBack"] = c["CardRim"] = clear;
        c["MainFill"] = c["Accent"];
        c["PickFill"] = c["Hover"];
        if (_glass)
        {
            // The faint text is a little stronger on glass: the more it stands out, the clearer the glass may be.
            c["Dim"] = GlassDim;
            c["Card"] = c["MenuFill"] = c["MenuRim"] = clear;
            c["Card2"] = dark ? A(white, .09) : A(white, .52);
            c["Hover"] = dark ? A(white, .15) : A(text, .13);
            c["Stroke"] = dark ? A(white, .15) : A(text, .16);
            c["Edge"] = c["BtnRim"] = dark ? A(white, .38) : A(text, .42);
            c["Bar"] = dark ? A(white, .26) : A(text, .24);
            c["PickFill"] = dark ? A(white, .18) : A(white, .70);
        }
        foreach (var k in new[] { "Good", "Warn", "Danger", "Info" }) c[k + "Soft"] = A(c[k], dark ? .16 : .12);
        foreach (var (key, color) in c)
        {
            if (_live.TryGetValue(key, out var b)) b.Color = color;
            else Resources[key] = (_live[key] = new Tone(color)).Brush;
        }
        if (!_live.ContainsKey("PlayFill")) { Resources["PlayFill"] = (_live["PlayFill"] = new(white)).Brush; Resources["PlayOn"] = (_live["PlayOn"] = new(App.Ink)).Brush; }
        if (!IsInitialized) return;
        PaintFrame();
        PaintBack();
        if (_pic != null) UseGlass();
    }

    /// <summary>One of the panel's brushes; it changes with the theme by itself.</summary>
    Brush Ink(string key) => _live.TryGetValue(key, out var b) ? b.Brush : OverlayWindow.B(key);
    internal Color Painted(string key) => _live[key].Brush.Color;

    /// <summary>What a colour says.</summary>
    const string Good = "Good", Careful = "Warn", Bad = "Danger", Info = "Info";

    // ---------- the game's picture ----------

    string? _artFile;
    bool _artLoading;

    /// <summary>The game of the home page changed, or its picture did.</summary>
    void UseArt(string? file)
    {
        if (!S.GameBack) file = null;
        if (_artFile == file && (file == null || Art.Art != null || _artLoading)) return;
        _artFile = file;
        if (file == null) { SetArt(null); return; }
        _artLoading = true;
        var m = Native.MonitorRect(Native.MonitorFromWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle, Native.MONITOR_DEFAULTTONEAREST));
        if (m.Width > 0) GameArt.Room = new(m.Width, m.Height);
        Art.Fades = Moves;
        Task.Run(() => GameArt.Load(file)).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            if (_artFile != file) return;
            _artLoading = false;
            SetArt(t.IsCompletedSuccessfully ? t.Result : null);
        }));
    }

    GameArt? _art;

    void SetArt(GameArt? art)
    {
        bool other = _art != art;
        _art = art;
        PaintBack();
        if (other && _glass && IsLoaded) _ = LoadGlass();
    }

    bool AtHome => PageHome.Visibility == Visibility.Visible;

    /// <summary>What's behind the page that's showing: the whole picture, a strip of it, or glass.</summary>
    void PaintBack()
    {
        if (Art == null) return;
        bool through = _glass && _pic != null;
        var how = _art == null ? GameBack.How.None : through ? (AtHome ? GameBack.How.Clear : GameBack.How.None) : AtHome ? GameBack.How.Home : GameBack.How.Strip;
        BackGlass.Visibility = through && how == GameBack.How.None ? Visibility.Visible : Visibility.Collapsed;
        Art.Show(_art, how, PageScroll.Margin.Top + PageHead.ActualHeight, App.Shade("Bg"));
        Art.Scrolled(PageScroll.VerticalOffset);
        if (through && how == GameBack.How.None && IsLoaded) TintBack(); // other words lie on it now
        KeepReadable();
    }

    /// <summary>Once everything has its place: the picture steps back under the words, and the play button takes the colour that stands out.</summary>
    void KeepReadable()
    {
        if (!IsLoaded || Art.ActualWidth < 1) return;
        Rect Of(FrameworkElement? e)
        {
            if (e is not { IsVisible: true } || e.ActualWidth < 1) return Rect.Empty;
            try { var r = e.TransformToVisual(Art).TransformBounds(new Rect(e.RenderSize)); r.Offset(0, PageScroll.VerticalOffset); return r; }
            catch (InvalidOperationException) { return Rect.Empty; }
        }
        if (AtHome) Art.KeepClear(Of(_hero), App.Shade("Text"));
        else { var words = Of(PageTitle); words.Union(Of(PageSub)); Art.KeepClear(words, App.Shade("Text")); }
        var play = Of(_heroPlay);
        if (play.IsEmpty) return;
        PlayBehind = _glass && _pic != null ? App.Mix(_pic.Average(PartOf(play)), App.Shade("Bg"), .1) : Art.Behind(play);
        bool black = App.Contrast(PlayBehind, Colors.White) < 3; // white, and black where white would be lost
        _live["PlayFill"].Color = black ? App.Ink : Colors.White;
        _live["PlayOn"].Color = black ? Colors.White : App.Ink;
    }

    // For the tests
    internal Color PlayBehind { get; private set; }
    internal GameBack.How BackNow => Art.Now;
    internal async Task<bool> TestArt(string? file)
    {
        S.GameBack = true;
        UseArt(file);
        for (int i = 0; i < 150 && _artLoading; i++) await Task.Delay(20);
        await Dispatcher.InvokeAsync(KeepReadable, System.Windows.Threading.DispatcherPriority.ContextIdle);
        return Art.Art != null;
    }
    /// <summary>How well the game's name reads on its picture, or the page's name.</summary>
    internal double WordsRead()
    {
        FrameworkElement e = AtHome ? _heroWords! : PageTitle;
        var r = e.TransformToVisual(Art).TransformBounds(new Rect(e.RenderSize));
        r.Offset(0, PageScroll.VerticalOffset);
        return Art.Reads(r, App.Shade("Text"));
    }

    /// <summary>A place in the window as a part of the picture behind the glass.</summary>
    Rect PartOf(Rect r)
    {
        var m = GlassPlace();
        var at = Art.PointToScreen(new Point(r.X, r.Y - PageScroll.VerticalOffset));
        double k = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        return new((at.X - m.X) / m.Width, (at.Y - m.Y) / m.Height, r.Width * k / m.Width, r.Height * k / m.Height);
    }
}
