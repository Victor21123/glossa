using System.Runtime.CompilerServices;

namespace Glossa.App;

/// <summary>
/// Glossa.exe's entry. «--resume-guard &lt;pid&gt;» starts only the small process that keeps a paused game safe
/// (Games.ResumeGuardHost), «--apply-update &lt;job&gt;» a new version that installs itself (Setup.UpdateApply), both without
/// WPF or any window; everything else starts the app.
/// </summary>
public static class Program
{
#if DEBUG
    /// <summary>GLOSSA_COPY names a copy that is checked beside the everyday one: it has a single instance of its own. Not in a release build.</summary>
    internal static readonly string Copy = Environment.GetEnvironmentVariable("GLOSSA_COPY") is { Length: > 0 } name ? "." + name : "";
#else
    internal const string Copy = "";
#endif

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--resume-guard" && int.TryParse(args[1], out var owner))
            return Games.ResumeGuardHost.Run(owner);
        if (args.Length is 2 or 3 && args[0] == Glossa.Core.Updates.UpdateJob.Apply)
            return Setup.UpdateApply.Run(args[1], args.Length == 3 && int.TryParse(args[2], out var starter) ? starter : 0);
        return RunApp();
    }

    // Kept apart so the guard never loads WPF: the JIT resolves App only when this method is compiled.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunApp()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
