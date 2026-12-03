// CutefishOS Setup - WPF user interface. The layout/theme lives in MainWindow.xaml (embedded resource).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace CutefishSetup
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            app.DispatcherUnhandledException += (s, e) =>
            {
                MessageBox.Show(e.Exception.ToString(), "CutefishOS Setup", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };
            var ui = new SetupUi();
            app.Run(ui.Window);
        }
    }

    class SetupUi
    {
        public readonly Window Window;

        static readonly Color Accent = C("#2F6BFF");
        static readonly string[] StepNames = { "Choose image", "Choose location", "Create account", "Review", "Install" };
        static readonly string[] Titles = { "Choose the CutefishOS image", "Where should CutefishOS go?", "Create your account", "Ready to install", "" };
        static readonly string[] Subs = {
            "Pick the .iso you downloaded. Setup copies it to your disk, so you don't need a USB stick.",
            "Choose a partition for CutefishOS. Windows keeps working and you pick the system each time the PC starts.",
            "This is the account you will use to log in to CutefishOS.",
            "Check the details below. Nothing has been changed yet.",
            "" };

        int page;
        bool busy, rerun, userEdited, settingUser, isoOk, finished, lastOk;
        List<PartInfo> parts = new List<PartInfo>();
        IsoInfo iso;
        string isoPath;
        long shrinkMin = -1;
        Storyboard spin;

        // named elements
        StackPanel Steps, Summary;
        TextBlock StepCaption, PageTitle, PageSub, SysInfo, DropTitle, DropSub, DropIcon, IsoStatusIcon, IsoStatusText,
                  SizeValue, SizeHint, EraseWarnText, PassHint, ConfirmText, RunTitle, RunStage, RunNote, RunIcon, LogText, FooterError, NoParts;
        Border IsoStatus, RerunCard, EraseWarn, LogCard, RunIconBg;
        FrameworkElement[] pages;
        Grid DropZone, MapBefore, MapAfter;
        WrapPanel Legend;
        ListBox PartList;
        RadioButton EraseRadio, ShrinkRadio;
        StackPanel ShrinkPanel;
        Slider SizeSlider;
        TextBox FullNameBox, UserBox, HostBox;
        PasswordBox PassBox, Pass2Box;
        ComboBox TzBox, LocaleBox, KeymapBox, SwapBox;
        CheckBox ConfirmCheck, DryRunCheck;
        ProgressBar RunBar;
        Image LogoImage;
        Grid DialogLayer;
        Border DialogCard, DialogIconBg;
        TextBlock DialogTitle, DialogText, DialogIcon;
        Button DialogOk, DialogCancel;
        ScrollViewer LogScroll;
        Button BackBtn, NextBtn, AltBtn, RerunBtn, DetailsBtn, MinBtn, CloseBtn;

        public SetupUi()
        {
            string xaml;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
            using (var r = new StreamReader(s)) xaml = r.ReadToEnd();
            Window = (Window)XamlReader.Parse(xaml);
            Bind();
            using (var ico = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
            {
                var frames = new IconBitmapDecoder(ico, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames;
                Window.Icon = frames.First(f => f.PixelWidth == 32);
                LogoImage.Source = frames.First(f => f.PixelWidth == 128);
            }

            var chrome = new WindowChrome();
            chrome.CaptionHeight = 36;
            chrome.ResizeBorderThickness = new Thickness(6);
            chrome.GlassFrameThickness = new Thickness(0, 0, 0, 1);
            chrome.CornerRadius = new CornerRadius(0);
            chrome.UseAeroCaptionButtons = false;
            WindowChrome.SetWindowChrome(Window, chrome);
            WindowChrome.SetIsHitTestVisibleInChrome(MinBtn, true);
            WindowChrome.SetIsHitTestVisibleInChrome(CloseBtn, true);
            MinBtn.Click += delegate { Window.WindowState = WindowState.Minimized; };
            CloseBtn.Click += delegate { Window.Close(); };
            Window.Closing += OnClosing;

            BuildSteps();
            SysInfo.Text = "Firmware: " + (Shell.IsUefi() ? "UEFI ✓" : "Legacy BIOS ✗ (not supported)") +
                           "\nSecure Boot: " + Shell.SecureBoot() + "\nWindows: drive " + PartInfo.SystemLetter + ":";

            // page 0
            DropZone.MouseLeftButtonUp += delegate { if (!busy) BrowseIso(); };
            DropZone.DragOver += (s, e) => { e.Effects = IsoFromDrop(e) != null ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            DropZone.Drop += (s, e) => { string f = IsoFromDrop(e); if (f != null) LoadIso(f); };
            RerunBtn.Click += delegate { rerun = true; Go(2); };

            // page 1
            PartList.SelectionChanged += delegate { shrinkMin = -1; UpdateLocation(true); };
            EraseRadio.Checked += delegate { UpdateLocation(true); };
            ShrinkRadio.Checked += delegate { UpdateLocation(true); };
            SizeSlider.ValueChanged += delegate { UpdateLocation(false); };

            // page 2
            var zones = TimeZones.Common.ToList();
            string winTz = TimeZones.FromWindows(TimeZoneInfo.Local.Id);
            if (!zones.Contains(winTz)) zones.Insert(1, winTz);
            TzBox.ItemsSource = zones;
            TzBox.SelectedItem = winTz;

            DialogCancel.Click += delegate { CloseDialog(); };
            DialogOk.Click += delegate { var a = dialogYes; CloseDialog(); if (a != null) a(); };
            DialogLayer.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == DialogLayer) CloseDialog(); };
            Window.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && DialogLayer.Visibility == Visibility.Visible) { CloseDialog(); e.Handled = true; }
            };
            var langs = Regional.Languages();
            LocaleBox.ItemsSource = langs;
            string winLang = System.Globalization.CultureInfo.CurrentUICulture.Name.Replace('-', '_') + ".UTF-8";
            LocaleBox.SelectedItem = langs.FirstOrDefault(c => c.Code == winLang) ?? langs[0];
            KeymapBox.ItemsSource = Regional.Keyboards;
            string winKb = Regional.KeyboardFor(InputLanguageManager.Current.CurrentInputLanguage);
            KeymapBox.SelectedItem = Regional.Keyboards.FirstOrDefault(c => c.Code == winKb) ?? Regional.Keyboards[0];
            SwapBox.ItemsSource = new[] { "None", "2 GB", "4 GB", "8 GB", "16 GB" };
            SwapBox.SelectedIndex = 2;
            FullNameBox.TextChanged += delegate
            {
                if (userEdited) return;
                string first = (FullNameBox.Text.Trim().Split(' ').FirstOrDefault() ?? "").ToLowerInvariant();
                settingUser = true;
                UserBox.Text = Regex.Replace(first, "[^a-z0-9_-]", "");
                settingUser = false;
            };
            UserBox.TextChanged += delegate { if (!settingUser) userEdited = UserBox.Text.Length > 0; };
            PassBox.PasswordChanged += delegate { UpdatePassHint(); };
            Pass2Box.PasswordChanged += delegate { UpdatePassHint(); };

            // page 3
            ConfirmCheck.Checked += delegate { UpdateNav(); };
            ConfirmCheck.Unchecked += delegate { UpdateNav(); };
            DryRunCheck.Checked += delegate { UpdateNav(); };
            DryRunCheck.Unchecked += delegate { UpdateNav(); };

            // page 4
            DetailsBtn.Click += delegate
            {
                bool show = LogCard.Visibility != Visibility.Visible;
                LogCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                DetailsBtn.Content = show ? "Hide details" : "Show details";
            };

            BackBtn.Click += delegate { Back(); };
            NextBtn.Click += delegate { Next(); };
            AltBtn.Click += delegate { Window.Close(); };

            var anim = new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(1.1)));
            anim.RepeatBehavior = RepeatBehavior.Forever;
            spin = new Storyboard();
            spin.Children.Add(anim);
            Storyboard.SetTarget(anim, RunIcon);
            Storyboard.SetTargetProperty(anim, new PropertyPath("RenderTransform.Angle"));

            Window.Loaded += delegate { Go(0); LoadPartitions(); };
        }

        void Bind()
        {
            foreach (FieldInfo f in GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (!typeof(DependencyObject).IsAssignableFrom(f.FieldType)) continue;
                object o = Window.FindName(f.Name);
                if (o != null) f.SetValue(this, o);
            }
            pages = new[] { "Page0", "Page1", "Page2", "Page3", "Page4" }.Select(n => (FrameworkElement)Window.FindName(n)).ToArray();
        }

        static Color C(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
        static SolidColorBrush B(string hex) { return new SolidColorBrush(C(hex)); }

        // ---------------------------------------------------------------- navigation

        void BuildSteps()
        {
            // Each step is a fixed-height row stacked with no gaps. The connector is drawn inside the rows
            // (half above the circle, half below), so consecutive rows join into one continuous line.
            const double RowH = 56, Dot = 30, LineW = 2;
            double stub = (RowH - Dot) / 2;
            Steps.Children.Clear();
            int last = StepNames.Length - 1;
            for (int i = 0; i <= last; i++)
            {
                bool skipped = rerun && i == 1;
                bool done = i < page && !skipped;
                bool active = i == page;

                var row = new Grid { Height = RowH };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Dot) });
                row.ColumnDefinitions.Add(new ColumnDefinition());

                var rail = new Grid();
                if (i > 0)
                    rail.Children.Add(new Border { Width = LineW, Height = stub, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Background = B(i <= page ? "#99FFFFFF" : "#40FFFFFF") });
                if (i < last)
                    rail.Children.Add(new Border { Width = LineW, Height = stub, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Background = B(i < page ? "#99FFFFFF" : "#40FFFFFF") });

                var dot = new Border { Width = Dot, Height = Dot, CornerRadius = new CornerRadius(Dot / 2), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                var dotText = new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 13
                };
                if (active) { dot.Background = Brushes.White; dotText.Foreground = new SolidColorBrush(Accent); dotText.Text = (i + 1).ToString(); }
                else if (done) { dot.Background = B("#33FFFFFF"); dot.BorderBrush = B("#99FFFFFF"); dot.BorderThickness = new Thickness(LineW); dotText.Foreground = Brushes.White; dotText.FontFamily = new FontFamily("Segoe MDL2 Assets"); dotText.FontSize = 12; dotText.Text = ""; }
                else { dot.BorderBrush = B("#40FFFFFF"); dot.BorderThickness = new Thickness(LineW); dotText.Foreground = B("#B3FFFFFF"); dotText.Text = skipped ? "-" : (i + 1).ToString(); }
                dot.Child = dotText;
                rail.Children.Add(dot);
                row.Children.Add(rail);

                var label = new TextBlock { Text = StepNames[i], Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 14.5 };
                label.Foreground = active ? Brushes.White : B(done ? "#E6EEFF" : "#A9C0FF");
                if (active) label.FontWeight = FontWeights.SemiBold;
                Grid.SetColumn(label, 1);
                row.Children.Add(label);

                var holder = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 0, 10, 0), Child = row };
                if (active) holder.Background = B("#1FFFFFFF");
                Steps.Children.Add(holder);
            }
        }

        void Go(int p)
        {
            page = p;
            for (int i = 0; i < pages.Length; i++) pages[i].Visibility = i == p ? Visibility.Visible : Visibility.Collapsed;
            FooterError.Text = "";
            StepCaption.Text = p < 4 ? "STEP " + (p + 1) + " OF 4" : (rerun ? "RE-RUN" : "INSTALL");
            PageTitle.Text = Titles[p];
            PageSub.Text = Subs[p];
            if (p == 2 && rerun) PageSub.Text = "Re-running the installer on the partitions made earlier. Enter the account details again.";
            if (p == 3) BuildSummary();
            if (p == 1) UpdateLocation(true);
            BuildSteps();
            UpdateNav();
            var fe = pages[p];
            fe.Opacity = 0;
            var tt = new TranslateTransform(0, 12);
            fe.RenderTransform = tt;
            fe.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, new Duration(TimeSpan.FromMilliseconds(220))));
            var slide = new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(260)));
            slide.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            tt.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        void UpdateNav()
        {
            AltBtn.Visibility = Visibility.Collapsed;
            BackBtn.Visibility = page == 0 || (page == 4 && (busy || lastOk)) ? Visibility.Hidden : Visibility.Visible;
            BackBtn.IsEnabled = !busy;
            NextBtn.Visibility = Visibility.Visible;
            NextBtn.IsEnabled = !busy;
            NextBtn.Background = new SolidColorBrush(Accent);
            switch (page)
            {
                case 0: NextBtn.Content = "Continue"; NextBtn.IsEnabled = isoOk && !busy; break;
                case 1: NextBtn.Content = "Continue"; NextBtn.IsEnabled = PartList.SelectedItem != null; break;
                case 2: NextBtn.Content = "Continue"; break;
                case 3:
                    bool dry = DryRunCheck.IsChecked == true;
                    ConfirmCheck.Visibility = rerun ? Visibility.Collapsed : Visibility.Visible;
                    if (dry) NextBtn.Content = "Run dry run";
                    else if (rerun) NextBtn.Content = "Prepare re-run";
                    else if (EraseRadio.IsChecked == true) { NextBtn.Content = "Erase & install"; NextBtn.Background = B("#E5484D"); }
                    else NextBtn.Content = "Install";
                    NextBtn.IsEnabled = dry || rerun || ConfirmCheck.IsChecked == true;
                    break;
                case 4:
                    if (busy) NextBtn.Visibility = Visibility.Hidden;
                    else if (lastOk && !DryRunCheckValue) { NextBtn.Content = "Restart now"; AltBtn.Content = "Restart later"; AltBtn.Visibility = Visibility.Visible; }
                    else if (lastOk) { NextBtn.Content = "Close"; }
                    else { NextBtn.Content = "Close"; }
                    break;
            }
        }

        bool DryRunCheckValue { get { return DryRunCheck.IsChecked == true; } }

        void Back()
        {
            if (busy) return;
            if (page == 4) { finished = false; Go(3); return; }
            if (page == 2 && rerun) { rerun = false; Go(0); return; }
            if (page > 0) Go(page - 1);
        }

        void Next()
        {
            FooterError.Text = "";
            switch (page)
            {
                case 0: if (isoOk) Go(1); break;
                case 1:
                    string e1 = CheckLocation();
                    if (e1 != null) { FooterError.Text = e1; return; }
                    Go(2);
                    break;
                case 2:
                    var o = Collect();
                    string e2 = Installer.ValidateAccount(o);
                    if (e2 == null && PassBox.Password != Pass2Box.Password) e2 = "The passwords don't match.";
                    if (e2 != null) { FooterError.Text = e2; return; }
                    Go(3);
                    break;
                case 3: StartRun(); break;
                case 4:
                    if (lastOk && !DryRunCheckValue)
                    {
                        string x; Shell.Exe("shutdown.exe", "/r /t 3", out x);
                    }
                    Window.Close();
                    break;
            }
        }

        // ---------------------------------------------------------------- page 0: ISO

        static string IsoFromDrop(DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length != 1) return null;
            return files[0].EndsWith(".iso", StringComparison.OrdinalIgnoreCase) ? files[0] : null;
        }

        void BrowseIso()
        {
            var d = new Microsoft.Win32.OpenFileDialog();
            d.Filter = "ISO images (*.iso)|*.iso";
            d.Title = "Choose the CutefishOS ISO";
            string dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(dl)) d.InitialDirectory = dl;
            if (d.ShowDialog(Window) == true) LoadIso(d.FileName);
        }

        void LoadIso(string path)
        {
            isoPath = path;
            isoOk = false;
            busy = true;
            DropTitle.Text = Path.GetFileName(path);
            DropSub.Text = Shell.Gb(new FileInfo(path).Length) + " · click to choose another";
            DropIcon.Text = "";
            ShowIsoStatus("#1A2747", "#2F6BFF", "", "Checking the image...");
            UpdateNav();
            Task.Factory.StartNew(() => Installer.ProbeIso(path)).ContinueWith(t =>
            {
                busy = false;
                if (t.IsFaulted)
                {
                    ShowIsoStatus("#2A1719", "#E5484D", "", t.Exception.InnerException.Message);
                }
                else
                {
                    iso = t.Result;
                    isoOk = true;
                    ShowIsoStatus("#10281B", "#3CCB7F", "", "Looks good: " + iso.Description);
                }
                UpdateNav();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void ShowIsoStatus(string bg, string fg, string icon, string text)
        {
            IsoStatus.Visibility = Visibility.Visible;
            IsoStatus.Background = B(bg);
            IsoStatusIcon.Text = icon;
            IsoStatusIcon.Foreground = B(fg);
            IsoStatusText.Text = text;
        }

        // ---------------------------------------------------------------- page 1: location

        void LoadPartitions()
        {
            Task.Factory.StartNew(() => PartInfo.Query()).ContinueWith(t =>
            {
                if (t.IsFaulted) { FooterError.Text = "Could not read the disks: " + t.Exception.InnerException.Message; return; }
                parts = t.Result;
                var eligible = parts.Where(p => p.Eligible).ToList();
                PartList.ItemsSource = eligible;
                NoParts.Visibility = eligible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (eligible.Count > 0) PartList.SelectedIndex = 0;
                RerunCard.Visibility = parts.Any(p => p.Label == Installer.SetupLabel) ? Visibility.Visible : Visibility.Collapsed;
                UpdateNav();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        long SetupBytes { get { return Installer.SetupSizeFor(iso != null ? iso.Bytes : 1600L * Installer.MB); } }

        void UpdateLocation(bool modeChanged)
        {
            var t = PartList.SelectedItem as PartInfo;
            bool shrink = ShrinkRadio.IsChecked == true;
            ShrinkPanel.Visibility = shrink ? Visibility.Visible : Visibility.Collapsed;
            EraseWarn.Visibility = !shrink && t != null ? Visibility.Visible : Visibility.Collapsed;
            if (t == null) { MapBefore.Children.Clear(); MapAfter.Children.Clear(); UpdateNav(); return; }

            if (!shrink)
            {
                EraseWarnText.Text = "Everything on " + t.Name + (t.Used > 0 ? " (" + Shell.Gb(t.Used) + " of files)" : "") +
                                     " will be permanently deleted. Copy anything you want to keep to another drive first.";
            }
            else
            {
                if (shrinkMin < 0 && modeChanged)
                {
                    SizeHint.Text = "Checking how far " + t.Name + " can shrink...";
                    var target = t;
                    Task.Factory.StartNew(() => PartInfo.ShrinkMin(target)).ContinueWith(task =>
                    {
                        if (PartList.SelectedItem != target) return;
                        shrinkMin = task.IsFaulted ? target.Size - Math.Max(0, target.Free) : task.Result;
                        UpdateLocation(false);
                    }, TaskScheduler.FromCurrentSynchronizationContext());
                }
                if (shrinkMin >= 0)
                {
                    double max = Math.Floor((t.Size - shrinkMin - Installer.GB) / (double)Installer.GB);
                    SizeSlider.Maximum = Math.Max(SizeSlider.Minimum, max);
                    if (max < SizeSlider.Minimum)
                        SizeHint.Text = t.Name + " doesn't have enough free space to shrink (needs " + SizeSlider.Minimum + " GB).";
                    else
                        SizeHint.Text = "Up to " + max + " GB can be taken from " + t.Name + ". About 2 GB of it holds the installer.";
                }
                SizeValue.Text = (int)SizeSlider.Value + " GB";
            }
            DrawMaps(t, shrink);
            UpdateNav();
        }

        string CheckLocation()
        {
            var t = PartList.SelectedItem as PartInfo;
            if (t == null) return "Choose a partition.";
            if (isoPath != null && !ShrinkRadio.IsChecked.Value && t.Letter.Length > 0 &&
                Path.GetPathRoot(Path.GetFullPath(isoPath)).StartsWith(t.Letter, StringComparison.OrdinalIgnoreCase))
                return "The ISO is stored on " + t.Name + ", which would be erased. Move the ISO to another drive first.";
            long need = Installer.MinRoot + SetupBytes;
            if (ShrinkRadio.IsChecked == true)
            {
                if (shrinkMin < 0) return "Still checking how far the partition can shrink...";
                if (SizeSlider.Maximum < SizeSlider.Minimum + 0.5 && (t.Size - shrinkMin - Installer.GB) < (long)SizeSlider.Value * Installer.GB)
                    return t.Name + " doesn't have enough free space to shrink.";
            }
            else if (t.Size < need) return t.Name + " is too small. CutefishOS needs at least " + Shell.Gb(need) + ".";
            return null;
        }

        void DrawMaps(PartInfo t, bool shrink)
        {
            var disk = parts.Where(p => p.Disk == t.Disk).OrderBy(p => p.Offset).ToList();
            long total = disk.Sum(p => p.Size);
            var before = new List<Seg>();
            var after = new List<Seg>();
            foreach (var p in disk)
            {
                Seg s = SegFor(p);
                before.Add(p == t ? new Seg(p.Size, p.Name, shrink ? "#5F6B84" : "#E5484D", (shrink ? "" : "Erased: ") + p.Name + " " + Shell.Gb(p.Size)) : s);
                if (p != t) { after.Add(s); continue; }
                long setup = SetupBytes;
                if (shrink)
                {
                    long linux = (long)SizeSlider.Value * Installer.GB;
                    after.Add(new Seg(p.Size - linux, p.Name, "#5F6B84", p.Name + " " + Shell.Gb(p.Size - linux)));
                    after.Add(new Seg(linux - setup, "CutefishOS", "#2F6BFF", "CutefishOS " + Shell.Gb(linux - setup)));
                }
                else after.Add(new Seg(p.Size - setup, "CutefishOS", "#2F6BFF", "CutefishOS " + Shell.Gb(p.Size - setup)));
                after.Add(new Seg(setup, "", "#7C9EF5", "Installer files " + Shell.Gb(setup)));
            }
            Fill(MapBefore, before, total);
            Fill(MapAfter, after, total);

            Legend.Children.Clear();
            AddLegend("#4A5A7E", "Windows");
            AddLegend("#394253", "System");
            if (!shrink) AddLegend("#E5484D", "Erased");
            AddLegend("#2F6BFF", "CutefishOS");
            AddLegend("#7C9EF5", "Installer files");
        }

        class Seg
        {
            public long Size; public string Text, Color, Tip;
            public Seg(long size, string text, string color, string tip) { Size = size; Text = text; Color = color; Tip = tip; }
        }

        static Seg SegFor(PartInfo p)
        {
            if (p.Letter == PartInfo.SystemLetter) return new Seg(p.Size, p.Name + " Windows", "#4A5A7E", "Windows " + p.Name + " " + Shell.Gb(p.Size));
            if (p.GptType == PartInfo.BasicData) return new Seg(p.Size, p.Name, "#5F6B84", p.Name + " " + p.Label + " " + Shell.Gb(p.Size));
            string kind = p.GptType == PartInfo.EspType ? "EFI system" : p.GptType == PartInfo.RecoveryType ? "Recovery" : p.GptType == PartInfo.MsrType ? "Reserved" : "Other";
            return new Seg(p.Size, "", "#394253", kind + " " + Shell.Gb(p.Size));
        }

        static void Fill(Grid g, List<Seg> segs, long total)
        {
            g.Children.Clear();
            g.ColumnDefinitions.Clear();
            for (int i = 0; i < segs.Count; i++)
            {
                double w = Math.Max(segs[i].Size, total * 0.025);
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
                var cell = new Border
                {
                    Background = B(segs[i].Color),
                    CornerRadius = new CornerRadius(i == 0 ? 10 : 3, i == segs.Count - 1 ? 10 : 3, i == segs.Count - 1 ? 10 : 3, i == 0 ? 10 : 3),
                    Margin = new Thickness(i == 0 ? 0 : 1.5, 0, i == segs.Count - 1 ? 0 : 1.5, 0),
                    ToolTip = segs[i].Tip
                };
                if (segs[i].Text.Length > 0)
                    cell.Child = new TextBlock
                    {
                        Text = segs[i].Text, Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0), TextTrimming = TextTrimming.CharacterEllipsis
                    };
                Grid.SetColumn(cell, i);
                g.Children.Add(cell);
            }
        }

        void AddLegend(string color, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 16, 4) };
            sp.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = B(color), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = B("#8F99AC"), Margin = new Thickness(6, 0, 0, 0) });
            Legend.Children.Add(sp);
        }

        // ---------------------------------------------------------------- page 2: account

        void UpdatePassHint()
        {
            if (Pass2Box.Password.Length == 0) { PassHint.Text = ""; return; }
            bool same = PassBox.Password == Pass2Box.Password;
            PassHint.Text = same ? "✓ Passwords match" : "Passwords don't match yet";
            PassHint.Foreground = B(same ? "#3CCB7F" : "#8F99AC");
        }

        Options Collect()
        {
            var o = new Options();
            o.Iso = isoPath;
            o.Target = PartList.SelectedItem as PartInfo;
            o.Shrink = ShrinkRadio.IsChecked == true;
            o.LinuxBytes = (long)SizeSlider.Value * Installer.GB;
            o.User = UserBox.Text.Trim();
            o.FullName = FullNameBox.Text.Trim();
            o.Password = PassBox.Password;
            o.Host = HostBox.Text.Trim().ToLowerInvariant();
            o.TimeZone = (string)TzBox.SelectedItem ?? "UTC";
            o.Locale = ((Choice)LocaleBox.SelectedItem).Code;
            o.Keymap = ((Choice)KeymapBox.SelectedItem).Code;
            o.SwapMb = new[] { 0, 2, 4, 8, 16 }[Math.Max(0, SwapBox.SelectedIndex)] * 1024;
            o.DryRun = DryRunCheck.IsChecked == true;
            o.Rerun = rerun;
            return o;
        }

        // ---------------------------------------------------------------- page 3: review

        void BuildSummary()
        {
            var o = Collect();
            Summary.Children.Clear();
            if (rerun)
            {
                AddSummary("", "Mode", "Re-run the installer on the partitions made earlier");
            }
            else
            {
                AddSummary("", "Image", Path.GetFileName(o.Iso) + "  ·  " + Shell.Gb(new FileInfo(o.Iso).Length));
                string where = o.Shrink
                    ? "Shrink " + o.Target.Name + " by " + (o.LinuxBytes / Installer.GB) + " GB and keep its files"
                    : "Erase " + o.Target.Name + " (" + Shell.Gb(o.Target.Size) + ") and use all of it";
                AddSummary("", "Location", where);
            }
            AddSummary("", "Account", (o.FullName.Length > 0 ? o.FullName + "  ·  " : "") + o.User);
            AddSummary("", "Computer", o.Host);
            AddSummary("", "Region", o.TimeZone + "  ·  " + LocaleBox.SelectedItem + "  ·  " + KeymapBox.SelectedItem + " keyboard");
            AddSummary("", "Boot", "A menu lets you pick CutefishOS or Windows at startup", true);

            if (!rerun)
                ConfirmText.Text = o.Shrink
                    ? "I have a backup of " + o.Target.Name + ". Shrinking keeps files, but disks can fail."
                    : "I understand that everything on " + o.Target.Name + (o.Target.Used > 0 ? " (" + Shell.Gb(o.Target.Used) + " of files)" : "") + " will be permanently erased.";
            ConfirmCheck.IsChecked = false;
        }

        void AddSummary(string icon, string label, string value, bool last = false)
        {
            var g = new Grid { Margin = new Thickness(14, 12, 14, 12) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var ib = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(10), Background = B("#1A2747"), HorizontalAlignment = HorizontalAlignment.Left };
            ib.Child = new TextBlock { Text = icon, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14, Foreground = new SolidColorBrush(Accent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(ib);
            var l = new TextBlock { Text = label, Foreground = B("#8F99AC"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            Grid.SetColumn(l, 1); g.Children.Add(l);
            var v = new TextBlock { Text = value, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(v, 2); g.Children.Add(v);
            Summary.Children.Add(g);
            if (!last) Summary.Children.Add(new Border { Height = 1, Background = B("#232A36"), Margin = new Thickness(14, 0, 14, 0) });
        }

        // ---------------------------------------------------------------- page 4: run

        void StartRun()
        {
            var o = Collect();
            if (o.DryRun || rerun) { RunNow(o); return; }
            var t = o.Target;
            if (!o.Shrink)
                Confirm("Erase " + t.Name + " and install CutefishOS?",
                        "Everything on " + t.Name + " (" + Shell.Gb(t.Size) + (t.Used > 0 ? ", " + Shell.Gb(t.Used) + " of files" : "") +
                        ") will be permanently deleted. This can't be undone.",
                        "Erase & install", true, () => RunNow(o));
            else
                Confirm("Shrink " + t.Name + " and install CutefishOS?",
                        (o.LinuxBytes / Installer.GB) + " GB will be taken from " + t.Name + ". Its files are kept, but make sure you have a backup.",
                        "Shrink & install", false, () => RunNow(o));
        }

        void RunNow(Options o)
        {
            busy = true; lastOk = false; finished = false;
            LogText.Text = "";
            RunBar.Value = 0;
            RunNote.Visibility = Visibility.Collapsed;
            RunTitle.Text = o.DryRun ? "Running a dry run..." : "Preparing your PC...";
            RunStage.Text = "Starting";
            RunIcon.Text = "";
            RunIcon.Foreground = new SolidColorBrush(Accent);
            RunIconBg.Background = B("#1A2747");
            Titles[4] = o.DryRun ? "Dry run" : "Setting things up";
            Subs[4] = o.DryRun ? "Checking everything without changing your disk." : "Please keep this window open. This takes a minute or two.";
            Go(4);
            spin.Begin();

            var disp = Window.Dispatcher;
            Action<string> log = s => disp.BeginInvoke(new Action(() =>
            {
                LogText.Text += s + "\n";
                LogScroll.ScrollToEnd();
            }));
            Action<double, string> stage = (f, s) => disp.BeginInvoke(new Action(() =>
            {
                RunBar.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(f, new Duration(TimeSpan.FromMilliseconds(350))));
                RunStage.Text = s;
            }));

            Task.Factory.StartNew(() => new Installer(log, stage).Run(o)).ContinueWith(t =>
            {
                busy = false; finished = true;
                spin.Stop();
                RunIcon.RenderTransform = new RotateTransform(0);
                PassBox.Clear(); Pass2Box.Clear();
                if (t.IsFaulted)
                {
                    string msg = t.Exception.InnerException.Message;
                    LogText.Text += "\nERROR: " + msg + "\n";
                    RunTitle.Text = "Something went wrong";
                    RunStage.Text = msg;
                    RunIcon.Text = ""; RunIcon.Foreground = B("#E5484D"); RunIconBg.Background = B("#2A1719");
                    RunNote.Text = "Go back to check your choices, or open the details for the full log. Re-enter your password before trying again.";
                    RunNote.Visibility = Visibility.Visible;
                    LoadPartitions();
                }
                else
                {
                    lastOk = true;
                    RunIcon.Text = ""; RunIcon.Foreground = B("#3CCB7F"); RunIconBg.Background = B("#10281B");
                    RunBar.BeginAnimation(RangeBase.ValueProperty, null);
                    RunBar.Value = 1;
                    if (o.DryRun)
                    {
                        RunTitle.Text = "Dry run passed";
                        RunStage.Text = "Everything checks out. Nothing on your disk was changed.";
                        LogCard.Visibility = Visibility.Visible; DetailsBtn.Content = "Hide details";
                    }
                    else
                    {
                        RunTitle.Text = "Ready. Restart to install CutefishOS";
                        RunStage.Text = "Your PC will start the CutefishOS installer once. It installs by itself in 5-15 minutes, then restarts into a menu where you pick CutefishOS or Windows.";
                        RunNote.Text = "Don't turn the PC off during the installation. If anything fails, it simply starts Windows again.";
                        RunNote.Visibility = Visibility.Visible;
                    }
                }
                UpdateNav();
                if (!lastOk || o.DryRun) BackBtn.Visibility = Visibility.Visible;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        bool forceClose;

        void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!busy || forceClose) return;
            e.Cancel = true;
            Confirm("Setup is still working",
                    "Closing now can leave your disk half-done. Wait until it finishes unless something is stuck.",
                    "Close anyway", true, () => { forceClose = true; Window.Close(); });
        }

        // ---------------------------------------------------------------- in-window confirmation dialog

        Action dialogYes;

        void Confirm(string title, string text, string okText, bool danger, Action yes)
        {
            DialogTitle.Text = title;
            DialogText.Text = text;
            DialogOk.Content = okText;
            DialogOk.Background = B(danger ? "#E5484D" : "#2F6BFF");
            DialogIconBg.Background = B(danger ? "#2A1719" : "#1A2747");
            DialogIcon.Foreground = B(danger ? "#E5484D" : "#2F6BFF");
            DialogIcon.Text = danger ? "" : "";
            dialogYes = yes;
            DialogLayer.Visibility = Visibility.Visible;
            DialogLayer.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(160))));
            var grow = new DoubleAnimation(0.96, 1, new Duration(TimeSpan.FromMilliseconds(200)));
            grow.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            var st = new ScaleTransform(1, 1);
            DialogCard.RenderTransformOrigin = new Point(0.5, 0.5);
            DialogCard.RenderTransform = st;
            st.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            DialogCancel.Focus();
        }

        void CloseDialog()
        {
            DialogLayer.Visibility = Visibility.Collapsed;
            dialogYes = null;
        }
    }
}
