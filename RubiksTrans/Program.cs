namespace RubiksTrans;

static class Program
{
    /// <summary>
    ///  The main entry point for the application.
    /// </summary>
    [STAThread]
    static void Main()
    {
        // To customize application configuration such as set high DPI settings or default font,
        // see https://aka.ms/applicationconfiguration.
        ApplicationConfiguration.Initialize();
        Theme.EnableDarkMode();
        UseIdlePriority();
        Application.Run(new Form1());
    }

    /// <summary>
    /// Runs the whole process, including the parallel solver workers, at idle priority so long
    /// searches only use CPU time other programs leave free. The UI thread is raised within that
    /// class so the window itself stays responsive.
    /// </summary>
    private static void UseIdlePriority()
    {
        try
        {
            System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.Idle;
            Thread.CurrentThread.Priority = ThreadPriority.Highest;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
        }
    }
}