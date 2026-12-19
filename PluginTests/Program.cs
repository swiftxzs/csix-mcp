using System.Runtime.Loader;
using CSiBridge1;

// Exercise the real plugin entry point and UI thread with an API-created model.
// This process stands in for the application's plugin menu.
internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var dir = args.Single();
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            name.Name == "CSiBridge1" ? context.LoadFromAssemblyPath(Path.Combine(dir, "CSiBridge1.dll")) : null;
        Run(dir);
    }

    private static void Run(string dir)
    {
        cHelper helper = new Helper();
        var app = helper.CreateObject(Path.Combine(dir, "CSiBridge.exe"));
        if (app.ApplicationStart(eUnits.kN_m_C, false, "") != 0) throw new Exception("Cannot start CSiBridge");
        try
        {
            var model = app.SapModel;
            cPluginCallback callback = new Callback();
            new CSiBridge.Plugin.cPlugin().Main(ref model, ref callback);
            var form = Application.OpenForms[0]!;
            form.Hide();
            form.BeginInvoke(new Action(() =>
            {
                Console.WriteLine("PLUGIN_READY");
                _ = Task.Run(() =>
                {
                    Console.ReadLine();
                    form.BeginInvoke(new Action(form.Close));
                });
            }));
            form.FormClosed += (_, _) => Application.ExitThread();
            Application.Run();
            if (!callback.Finished || callback.ErrorFlag != 0) throw new Exception("Plugin callback failed");
        }
        finally { app.ApplicationExit(false); }
    }

    private sealed class Callback : cPluginCallback
    {
        public int ErrorFlag { get; private set; }
        public bool Finished { get; private set; }
        public void Finish(int errorFlag) { ErrorFlag = errorFlag; Finished = true; }
    }
}
