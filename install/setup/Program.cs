using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace TrexSetup;

/// <summary>
/// T-Rex-Setup.exe: open it, and T-Rex is installed and started. It is a window around install/trex-install.ps1, which it carries inside:
/// that script downloads the newest release, checks its signature and checksum, installs it for this user and puts the previous version back
/// when a step fails. Nothing about installing is decided here. "/quiet" runs without the window, "/nolaunch" does not start T-Rex.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool Has(string name) => Array.Exists(args, arg => arg.TrimStart('/', '-').Equals(name, StringComparison.OrdinalIgnoreCase));
        using var single = new Mutex(true, "T-Rex-Setup", out var first);
        if (!first) return 0;
        var extra = new List<string>();
        if (Has("nolaunch")) extra.Add("-NoLaunch");
        if (Has("quiet")) return new Installer(extra).Run();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var window = new SetupWindow(new Installer(extra));
        Application.Run(window);
        return window.Result;
    }
}

/// <summary>Runs the installer script and reports its lines and the download percentage.</summary>
internal sealed class Installer(IReadOnlyList<string> extra)
{
    public event Action<string>? Line;
    public event Action<double>? Percent;
    public string LogPath { get; } = Path.Combine(Path.GetTempPath(), "T-Rex-Setup.log");

    public int Run()
    {
        var folder = Path.Combine(Path.GetTempPath(), "T-Rex-Setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var script = Path.Combine(folder, "trex-install.ps1");
        try
        {
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("trex-install.ps1")!)
            using (var target = File.Create(script)) source.CopyTo(target);
            using var log = new StreamWriter(LogPath, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\" " + string.Join(" ", extra))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                WorkingDirectory = folder,
            };
            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            var errors = new Thread(() => Read(process.StandardError, log, lines: false)) { IsBackground = true };
            errors.Start();
            Read(process.StandardOutput, log, lines: true);
            process.WaitForExit();
            errors.Join(2000);
            return process.ExitCode;
        }
        catch (Exception exception) { Line?.Invoke(exception.Message); return 1; }
        finally { try { Directory.Delete(folder, recursive: true); } catch (Exception) { /* A leftover in the temp folder is harmless. */ } }
    }

    /// <summary>curl redraws its progress bar with carriage returns, so text is cut at either line ending.</summary>
    private void Read(TextReader reader, TextWriter log, bool lines)
    {
        var text = new StringBuilder();
        int next;
        while ((next = reader.Read()) >= 0)
        {
            if (next is not ('\r' or '\n')) { text.Append((char)next); continue; }
            Take(text.ToString().Trim(), log, lines);
            text.Clear();
        }
        Take(text.ToString().Trim(), log, lines);
    }

    private void Take(string line, TextWriter log, bool lines)
    {
        if (line.Length == 0) return;
        if (Regex.Match(line, @"^[#=\-O\s]*(\d{1,3}(?:[.,]\d)?)%$") is { Success: true } match
            && double.TryParse(match.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var percent))
        {
            Percent?.Invoke(percent / 100);
            return;
        }
        lock (log) log.WriteLine(line);
        if (lines) Line?.Invoke(line);
    }
}

internal sealed class SetupWindow : Form
{
    private static readonly Color Back = Color.FromArgb(17, 19, 22), Text1 = Color.FromArgb(236, 238, 240), Text2 = Color.FromArgb(150, 157, 165),
        Accent = Color.FromArgb(63, 185, 120), Track = Color.FromArgb(40, 44, 50);
    private readonly Installer _installer;
    private readonly Label _title, _status;
    private readonly Bar _bar;
    private readonly Button _action, _log;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private double _shown, _target;
    private bool _running;

    public int Result { get; private set; } = 1;

    public SetupWindow(Installer installer)
    {
        _installer = installer;
        var scale = DeviceDpi / 96f;
        int S(float value) => (int)Math.Round(value * scale);
        Text = "T-Rex Setup";
        Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(S(460), S(300));
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Back;
        ForeColor = Text1;
        Font = new Font("Segoe UI", 10f);
        DoubleBuffered = true;

        var logo = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Bounds = new Rectangle(S(190), S(30), S(80), S(80)), BackColor = Back };
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png")!) logo.Image = new Bitmap(stream);
        _title = new Label { Text = "Installing T-Rex", Font = new Font("Segoe UI Semibold", 15f), TextAlign = ContentAlignment.MiddleCenter, Bounds = new Rectangle(0, S(118), S(460), S(34)) };
        _status = new Label { Text = "Getting ready…", ForeColor = Text2, TextAlign = ContentAlignment.TopCenter, Bounds = new Rectangle(S(24), S(156), S(412), S(48)) };
        _bar = new Bar(Track, Accent) { Bounds = new Rectangle(S(60), S(212), S(340), Math.Max(4, S(6))) };
        _action = Flat("Close", S(60) + S(230), S(240), S(110), S(34));
        _log = Flat("Show details", S(60), S(240), S(110), S(34));
        _action.Visible = _log.Visible = false;
        _action.Click += (_, _) => { if (Result == 0) Close(); else Begin(); };
        _log.Click += (_, _) => { try { Process.Start(new ProcessStartInfo("notepad.exe", "\"" + _installer.LogPath + "\"") { UseShellExecute = true }); } catch (Exception) { /* Notepad is optional. */ } };
        Controls.AddRange([logo, _title, _status, _bar, _action, _log]);

        // A dark title bar, where Windows has one.
        HandleCreated += (_, _) => { var on = 1; _ = DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)); };
        _installer.Line += line => On(() => Step(line));
        // The download is most of the wait: it fills the bar from 5% to 80%.
        _installer.Percent += value => On(() => { _target = Math.Max(_target, 0.05 + value * 0.75); _status.Text = $"Downloading T-Rex… {value * 100:0}%"; });
        _timer.Tick += (_, _) => { _shown += (_target - _shown) * 0.12; _bar.Value = _shown; };
        Shown += (_, _) => Begin();
        FormClosing += (_, e) =>
        {
            if (!_running) return;
            // Closing in the middle could leave half an install; it takes a minute, so it is finished first.
            e.Cancel = true;
            _status.Text = "Almost there. This window closes by itself when T-Rex is ready.";
        };
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private Button Flat(string text, int x, int y, int width, int height)
    {
        var button = new Button { Text = text, Bounds = new Rectangle(x, y, width, height), FlatStyle = FlatStyle.Flat, BackColor = Track, ForeColor = Text1, UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }

    private void On(Action action) { if (IsHandleCreated && !IsDisposed) BeginInvoke(action); }

    private void Begin()
    {
        _running = true; Result = 1; _shown = 0; _target = 0.03;
        _action.Visible = _log.Visible = false; _bar.Visible = true;
        _title.Text = "Installing T-Rex"; _status.Text = "Getting ready…";
        _timer.Start();
        new Thread(() => { var code = _installer.Run(); On(() => Finish(code)); }) { IsBackground = true }.Start();
    }

    /// <summary>The script's own lines say what is going on; each also moves the bar.</summary>
    private void Step(string line)
    {
        (string Starts, double At, string Says)[] steps =
        [
            ("Downloading T-Rex", 0.05, "Downloading T-Rex…"), ("Release signature verified", 0.82, "Checking the download…"),
            ("Checksum verified", 0.85, "Installing…"), ("Installed T-Rex", 0.92, "Finishing…"), ("Start Menu shortcut", 0.96, "Starting T-Rex…"),
        ];
        foreach (var step in steps)
            if (line.StartsWith(step.Starts, StringComparison.Ordinal)) { _target = Math.Max(_target, step.At); _status.Text = step.Says; return; }
        if (line.StartsWith("T-Rex: ", StringComparison.Ordinal)) _status.Text = Regex.Replace(line.Substring(7), @" \(step: [a-z-]+\)$", "");
    }

    private void Finish(int code)
    {
        _running = false; Result = code;
        if (code == 0)
        {
            _target = 1; _title.Text = "T-Rex is ready"; _status.Text = "It is opening now. You can find it in the Start menu and on the desktop.";
            var close = new System.Windows.Forms.Timer { Interval = 3500 };
            close.Tick += (_, _) => { close.Stop(); Close(); };
            close.Start();
            return;
        }
        _timer.Stop(); _bar.Visible = false;
        _title.Text = "T-Rex was not installed";
        _action.Text = "Try again"; _action.Visible = _log.Visible = true;
    }

    /// <summary>A thin rounded progress bar in T-Rex's colours; the system one cannot be coloured.</summary>
    private sealed class Bar(Color track, Color fill) : Control
    {
        private double _value;
        public double Value { get => _value; set { if (Math.Abs(value - _value) < 0.0005) return; _value = value; Invalidate(); } }
        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e)
        {
            using var buffer = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
            using (var graphics = Graphics.FromImage(buffer))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.Clear(Back);
                Pill(graphics, track, Width);
                Pill(graphics, fill, (int)(Width * Math.Min(1, _value)));
            }
            e.Graphics.DrawImageUnscaled(buffer, 0, 0);
        }

        private void Pill(Graphics graphics, Color color, int width)
        {
            if (width < Height) return;
            using var path = new GraphicsPath();
            path.AddArc(0, 0, Height - 1, Height - 1, 90, 180);
            path.AddArc(width - Height, 0, Height - 1, Height - 1, 270, 180);
            path.CloseFigure();
            using var brush = new SolidBrush(color);
            graphics.FillPath(brush, path);
        }
    }
}
