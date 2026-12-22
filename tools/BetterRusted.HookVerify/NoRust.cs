// Built when RustManagedDir is not set: the tool needs Mono.Cecil from the game install.
internal static class Program
{
    private static int Main()
    {
        System.Console.Error.WriteLine("BetterRusted.HookVerify was built without RustManagedDir; rebuild with -p:RustManagedDir=<server>\\RustDedicated_Data\\Managed");
        return 2;
    }
}
