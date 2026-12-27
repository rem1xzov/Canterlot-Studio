namespace Canterlot.Update;

internal static class InstallTransaction
{
    // Keep the previous installation until the new app confirms ready. A power loss between moves
    // leaves a recoverable, unmodified "previous" beside the install. On Windows the separate
    // helper can explicitly recover it ("--recover" or double-click the staged helper).
    internal static async Task Swap(string root,string work,string previous,string next,
        Func<string,Task> activate,Func<string,Task> restartPrevious)
    {
        PackageTree.Validate(root,previous);
        string backup=Path.Combine(work,"previous"), stage=Path.Combine(work,"new");
        PackageTree.Validate(stage,next);
        Directory.Move(root,backup);
        try
        {
            Directory.Move(stage,root);
            await activate(root);
        }
        catch
        {
            // Never replace a folder that appeared during the first rename. Roll back only our
            // confirmed staged tree; leave manual recovery available when a path is occupied.
            if(!Directory.Exists(stage) && Directory.Exists(root))
            {
                PackageTree.Validate(root,next);
                Directory.Move(root,Path.Combine(work,"failed"));
            }
            if(!Directory.Exists(root))
            {
                Directory.Move(backup,root);
                await restartPrevious(root);
            }
            throw;
        }
    }
}
