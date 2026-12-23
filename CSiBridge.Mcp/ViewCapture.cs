using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using static CSiBridge.Mcp.SchemaBuilder;

namespace CSiBridge.Mcp;

/// <summary>Captures the connected application's own window. It never reads the screen, so other windows cannot appear.</summary>
internal static class ViewCapture
{
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    struct Rect { public int Left, Top, Right, Bottom; }

    static CsiError Unsupported(string message) => new(message, CsiErrorCode.API_UNSUPPORTED);

    internal record Candidate(int Pid, string Title);

    // A COM session does not always expose its PID. Accept a match only when it is unambiguous.
    internal static int Pick(IReadOnlyCollection<Candidate> windows, int? pid, string? model)
    {
        var name = string.IsNullOrWhiteSpace(model) ? null : Path.GetFileNameWithoutExtension(model);
        var matches = windows.Where(w => (pid == null || w.Pid == pid) &&
            (name == null ? pid != null || windows.Count == 1 : w.Title.Contains(name, StringComparison.OrdinalIgnoreCase))).ToArray();
        return matches is [var only] ? only.Pid : throw Unsupported(windows.Count == 0
            ? "No visible application window. Hidden sessions cannot be captured. Use render_frame_view."
            : "Cannot match one window to the connected model. Use render_frame_view.");
    }

    internal static bool Blank(Bitmap image)
    {
        var first = image.GetPixel(image.Width / 2, image.Height / 2).ToArgb();
        for (int i = 0; i < 40; i++)
            for (int j = 0; j < 40; j++)
                if (image.GetPixel(i * (image.Width - 1) / 39, j * (image.Height - 1) / 39).ToArgb() != first) return false;
        return true;
    }

    // Some builds draw model views on a surface that PrintWindow leaves empty. Then every pixel row of the
    // view area is the same, because only vertical pane borders remain.
    internal static bool EmptyViews(Bitmap image)
    {
        int left = image.Width / 4, right = image.Width * 97 / 100, top = image.Height * 15 / 100, bottom = image.Height * 93 / 100;
        for (int y = top + 1; y < bottom; y++)
            for (int x = left; x < right; x++)
                if (image.GetPixel(x, y).ToArgb() != image.GetPixel(x, top).ToArgb()) return false;
        return true;
    }

    internal static void Register(McpServer server, CsiBridgeCom com, string folder) => server.AddTool(new McpToolDef
    {
        Name = "capture_model_view", Toolset = "inspection", ReadOnly = true,
        Description = "Save a PNG of the connected application's window, including its menus and title. Requires a visible, restored window. " +
            "Does not zoom, change the selection or bring the window forward. Hidden sessions are unsupported. Set include_image=true to return an MCP image block.",
        InputSchema = SchemaBuilder.Object(new()
        {
            ["max_width"] = Int("Scale down to this width, 200 to 4000", 1600),
            ["include_image"] = Bool("Also return the PNG as an MCP image content block", false)
        }),
        Handler = a => com.Sta.RunAsync<object?>(() =>
        {
            int limit = (int?)a["max_width"] ?? 1600;
            bool includeImage = (bool?)a["include_image"] ?? false;
            if (limit is < 200 or > 4000) throw new ArgumentException("Use max_width from 200 to 4000");
            if (!com.IsConnected) throw new CsiError("Connect first", CsiErrorCode.CONNECTION_LOST);
            if (com.HiddenHere) throw Unsupported("Hidden sessions cannot be captured. Use render_frame_view.");
            var provenance = com.BuildProvenance();
            var processes = Process.GetProcessesByName(com.ProductCfg.ProcessName);
            try
            {
                var visible = processes.Where(p => p.MainWindowHandle != 0 && IsWindowVisible(p.MainWindowHandle)).ToArray();
                int pid = Pick(visible.Select(p => new Candidate(p.Id, p.MainWindowTitle)).ToArray(), provenance["pid"] as int?, provenance["model_file"] as string);
                var target = visible.Single(p => p.Id == pid);
                var window = target.MainWindowHandle;
                if (IsIconic(window)) throw Unsupported("Restore the minimized window first");
                if (!GetWindowRect(window, out var r) || r.Right - r.Left < 50 || r.Bottom - r.Top < 50) throw Unsupported("Window has no usable size");
                static Bitmap CaptureWith(IntPtr hwnd, int width, int height, uint flags)
                {
                    var bmp = new Bitmap(width, height);
                    using var g = Graphics.FromImage(bmp);
                    var hdc = g.GetHdc();
                    try { if (!PrintWindow(hwnd, hdc, flags)) { bmp.Dispose(); throw Unsupported("The window did not render"); } }
                    finally { g.ReleaseHdc(hdc); }
                    return bmp;
                }
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                string method = "PrintWindow";
                using var primary = CaptureWith(window, w, h, 2);
                Bitmap image = primary;
                Bitmap? fallback = null;
                Bitmap? wgc = null;
                try
                {
                    if (Blank(image) || EmptyViews(image))
                    {
                        fallback = CaptureWith(window, w, h, 0);
                        if (!Blank(fallback) && !EmptyViews(fallback)) { image = fallback; method = "PrintWindow-legacy"; }
                    }
                    if (Blank(image) || EmptyViews(image))
                    {
                        wgc = WgcCapture.TryCapture(window);
                        if (wgc != null && !Blank(wgc) && !EmptyViews(wgc)) { image = wgc; method = "WindowsGraphicsCapture"; }
                    }
                    if (Blank(image)) throw Unsupported("The window returned a blank image. Use render_frame_view.");
                    if (EmptyViews(image)) throw Unsupported("The model views came back empty, so no image was saved. Use render_frame_view with include_image=true.");
                    double scale = Math.Min(1, (double)limit / image.Width);
                    using var output = scale < 1 ? new Bitmap(image, limit, (int)Math.Round(image.Height * scale)) : new Bitmap(image);
                    Directory.CreateDirectory(folder);
                    string path = Path.Combine(folder, $"view_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.png");
                    output.Save(path, ImageFormat.Png);
                    var payload = new { path, width = output.Width, height = output.Height, scale, pid, title = target.MainWindowTitle,
                        capture_method = method,
                        scope = "Whole application window at its current zoom and display settings.", provenance };
                    if (!includeImage) return payload;
                    return new McpRichResult(payload, [new McpImageContent(Convert.ToBase64String(File.ReadAllBytes(path)))]);
                }
                finally { wgc?.Dispose(); fallback?.Dispose(); }
            }
            finally { foreach (var p in processes) p.Dispose(); }
        })
    });
}
