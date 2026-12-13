using System.Runtime.CompilerServices;

namespace PearUI;

internal static class Program
{
    /// <summary>The app, except when Windows asks for a folder: that is passed on before anything of the app is loaded, to keep it quick.</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0].Equals(Finder.FolderDefault.Argument, StringComparison.OrdinalIgnoreCase)) return Finder.FolderCommand.Run(args[1]);
        return RunApp();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunApp()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
