// Build-time: compiled with the Windows inbox C# compiler, not .NET 10.
// This tiny shortcut target never downloads anything or changes system environment.
using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

internal static class Launch
{
    [STAThread] static int Main(string[] args)
    {
        try
        {
            var root = AppDomain.CurrentDomain.BaseDirectory;
            var app = Path.Combine(root, "app");
            var runtime = Path.Combine(root, "runtime");
            var p = new ProcessStartInfo(Path.Combine(app, "Canterlot.Studio.exe"));
            p.UseShellExecute = false;
            p.WorkingDirectory = app;
            if(args.Length != 0)
            {
                if(args.Length != 2 || args[0] != "--workspace" || !Directory.Exists(args[1])) throw new ArgumentException("Expected --workspace and an existing directory.");
                // GetFullPath normalizes before quoting; Windows file paths cannot contain double quotes.
                var workspace = Path.GetFullPath(args[1]);
                if(workspace.IndexOf('"') >= 0) throw new ArgumentException("Invalid workspace path.");
                var trimmed = workspace.TrimEnd('\\');
                p.Arguments = "--workspace \"" + trimmed + new String('\\',2*(workspace.Length-trimmed.Length)) + "\"";
            }
            // Do not honor a caller-supplied runtime, additional dependencies or startup hooks.
            foreach (var k in new string[] {"DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_X86", "DOTNET_ROOT(x86)", "DOTNET_STARTUP_HOOKS", "DOTNET_ADDITIONAL_DEPS", "DOTNET_SHARED_STORE"})
                p.EnvironmentVariables.Remove(k);
            if (Directory.Exists(runtime))
            {
                if (!File.Exists(Path.Combine(runtime, "dotnet.exe")) || !Directory.Exists(Path.Combine(runtime, "shared", "Microsoft.WindowsDesktop.App")))
                    throw new IOException("Private runtime incomplete; reinstall Canterlot Studio.");
                p.EnvironmentVariables["DOTNET_ROOT_X64"] = runtime;
            }
            using (var child=Process.Start(p)) { if (child == null) throw new IOException("Could not start the IDE."); }
            return 0;
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Canterlot Studio", MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
    }
}
