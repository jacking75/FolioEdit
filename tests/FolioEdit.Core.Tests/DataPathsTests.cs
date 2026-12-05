namespace FolioEdit.Core.Tests;

public class DataPathsTests
{
    [Fact]
    public void Environment_variable_overrides_root()
    {
        string? previous = Environment.GetEnvironmentVariable(DataPaths.OverrideVariable);
        try
        {
            Environment.SetEnvironmentVariable(DataPaths.OverrideVariable, @"C:\temp\fe-test");
            var p = DataPaths.FromEnvironment();
            Assert.Equal(@"C:\temp\fe-test", p.Root);
            Assert.Equal(@"C:\temp\fe-test\Recovery", p.Recovery);
        }
        finally
        {
            Environment.SetEnvironmentVariable(DataPaths.OverrideVariable, previous);
        }
    }
}
