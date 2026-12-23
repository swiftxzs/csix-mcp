using System.Drawing;
using System.Windows.Forms;

namespace CSiBridge.Mcp;

/// <summary>
/// rvt-mcp-style live Activity Toast HUD window.
/// Pops up cleanly in the bottom-right corner whenever the connector executes a tool,
/// never steals keyboard/mouse focus (WS_EX_NOACTIVATE), and auto-hides after idling.
/// </summary>
public sealed class ActivityToast : IDisposable
{
    private readonly bool _enabled;
    private Thread? _uiThread;
    private ToastForm? _form;
    private readonly ManualResetEventSlim _ready = new(false);

    public ActivityToast(bool enabled, string productName = "CSiBridge")
    {
        _enabled = enabled && OperatingSystem.IsWindows();
        if (!_enabled) return;

        _uiThread = new Thread(() =>
        {
            try
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                _form = new ToastForm(productName);
                // Force handle creation while keeping hidden
                _ = _form.Handle;
                _ready.Set();
                Application.Run();
            }
            catch
            {
                _ready.Set();
            }
        })
        {
            Name = "csibridge-mcp-toast-ui",
            IsBackground = true
        };
        _uiThread.SetApartmentState(ApartmentState.STA);
        _uiThread.Start();
        _ready.Wait(TimeSpan.FromSeconds(2));
    }

    private long _lastProgressTick;

    public void NotifyStart(string toolName, string? detail = null)
    {
        if (!_enabled || _form is null || _form.IsDisposed) return;
        Interlocked.Exchange(ref _lastProgressTick, 0);
        try
        {
            _form.BeginInvoke(() => _form.ShowActivity(toolName, detail ?? "Executing...", ToastState.Running));
        }
        catch { }
    }

    public void NotifyProgress(string toolName, string detail)
    {
        if (!_enabled || _form is null || _form.IsDisposed || string.IsNullOrWhiteSpace(detail)) return;
        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastProgressTick);
        if (now - prev < 150) return;
        Interlocked.Exchange(ref _lastProgressTick, now);
        try
        {
            _form.BeginInvoke(() => _form.ShowActivity(toolName, detail, ToastState.Running));
        }
        catch { }
    }

    public void NotifyComplete(string toolName, bool ok, long elapsedMs, string? detail = null)
    {
        if (!_enabled || _form is null || _form.IsDisposed) return;
        try
        {
            var msg = detail ?? (ok ? $"Completed in {elapsedMs} ms" : $"Failed ({elapsedMs} ms)");
            _form.BeginInvoke(() => _form.ShowActivity(toolName, msg, ok ? ToastState.Success : ToastState.Error));
        }
        catch { }
    }

    public void Dispose()
    {
        if (_form is not null && !_form.IsDisposed)
        {
            try
            {
                _form.BeginInvoke(() =>
                {
                    _form.Close();
                    Application.ExitThread();
                });
            }
            catch { }
        }
        _ready.Dispose();
    }

    private enum ToastState { Running, Success, Error }

    private sealed class ToastForm : Form
    {
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private readonly string _productName;
        private readonly Panel _accentBar;
        private readonly Label _headerLabel;
        private readonly Label _toolLabel;
        private readonly Label _statusLabel;
        private readonly System.Windows.Forms.Timer _hideTimer;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        public ToastForm(string productName)
        {
            _productName = productName;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            ShowInTaskbar = false;
            Width = 360;
            Height = 92;
            BackColor = Color.FromArgb(15, 23, 42); // Slate-900 dark theme
            Padding = new Padding(1);

            _accentBar = new Panel
            {
                Dock = DockStyle.Left,
                Width = 6,
                BackColor = Color.FromArgb(56, 189, 248) // Sky-400
            };

            _headerLabel = new Label
            {
                Location = new Point(18, 10),
                Size = new Size(328, 18),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(148, 163, 184),
                Text = $"{productName} MCP"
            };

            _toolLabel = new Label
            {
                Location = new Point(18, 30),
                Size = new Size(328, 24),
                Font = new Font("Consolas", 10.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(241, 245, 249),
                AutoEllipsis = true,
                Text = "Ready"
            };

            _statusLabel = new Label
            {
                Location = new Point(18, 56),
                Size = new Size(328, 22),
                Font = new Font("Segoe UI", 9f, FontStyle.Regular),
                ForeColor = Color.FromArgb(203, 213, 225),
                AutoEllipsis = true,
                Text = ""
            };

            Controls.Add(_statusLabel);
            Controls.Add(_toolLabel);
            Controls.Add(_headerLabel);
            Controls.Add(_accentBar);

            _hideTimer = new System.Windows.Forms.Timer { Interval = 3500 };
            _hideTimer.Tick += (_, _) =>
            {
                _hideTimer.Stop();
                Hide();
            };

            Paint += (_, e) =>
            {
                using var pen = new Pen(Color.FromArgb(51, 65, 85), 1);
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            };
        }

        private void PositionBottomRight()
        {
            var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            Location = new Point(area.Right - Width - 18, area.Bottom - Height - 18);
        }

        public void ShowActivity(string toolName, string statusText, ToastState state)
        {
            _hideTimer.Stop();
            PositionBottomRight();

            (_accentBar.BackColor, _headerLabel.Text) = state switch
            {
                ToastState.Running => (Color.FromArgb(56, 189, 248), $"{_productName} MCP  •  RUNNING"),
                ToastState.Success => (Color.FromArgb(74, 222, 128), $"{_productName} MCP  •  DONE"),
                ToastState.Error => (Color.FromArgb(248, 113, 113), $"{_productName} MCP  •  ERROR"),
                _ => (Color.FromArgb(56, 189, 248), $"{_productName} MCP")
            };

            _toolLabel.Text = toolName;
            _statusLabel.Text = statusText;

            if (!Visible)
                Show();

            if (state != ToastState.Running)
                _hideTimer.Start();
        }
    }
}
