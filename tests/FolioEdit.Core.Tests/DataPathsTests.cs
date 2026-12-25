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

    [Fact]
    public void Store_install_keeps_data_in_the_package_folder()
    {
        Assert.Equal(@"C:\L\FolioEdit", DataPaths.DefaultRoot(@"C:\L", null));
        Assert.Equal(@"C:\L\Packages\pub.FolioEdit_abc\LocalState", DataPaths.DefaultRoot(@"C:\L", "pub.FolioEdit_abc"));
    }
}
