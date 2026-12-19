using System.Linq;
using NetArchTest.Rules;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Architecture law, mechanical since day one (arch doc §4 step 1, owner decision):
/// Core/Data/App never reference AwAUI.*; Microsoft.Data.Sqlite lives only in Data;
/// Core does zero IO. These tests fail in milliseconds on a violation — the
/// compiler-plus-test barrier does not bend under context pressure.
/// </summary>
public class ArchitectureTests
{
    private static readonly System.Reflection.Assembly Core = typeof(Core.BookCatalog).Assembly;
    private static readonly System.Reflection.Assembly Data = typeof(Data.DataBoundary).Assembly;
    private static readonly System.Reflection.Assembly App = typeof(App.AppBoundary).Assembly;

    private static NetArchTest.Rules.Types TypesIn(System.Reflection.Assembly asm) =>
        Types.InAssembly(asm);

    [Fact]
    public void Core_data_app_have_no_awaui_dependency()
    {
        foreach (var asm in new[] { Core, Data, App })
        {
            var result = TypesIn(asm)
                .ShouldNot()
                .HaveDependencyOnAny("AwAUI")
                .GetResult();
            Assert.True(result.IsSuccessful,
                $"{asm.GetName().Name} depends on AwAUI: {string.Join(", ", result.FailingTypeNames ?? new string[0])}");
        }
    }

    [Fact]
    public void Sqlite_only_in_data()
    {
        foreach (var asm in new[] { Core, App })
        {
            var result = TypesIn(asm)
                .ShouldNot()
                .HaveDependencyOnAny("Microsoft.Data.Sqlite")
                .GetResult();
            Assert.True(result.IsSuccessful,
                $"{asm.GetName().Name} references Microsoft.Data.Sqlite outside Data");
        }
    }

    [Fact]
    public void Core_has_zero_io()
    {
        var result = TypesIn(Core)
            .ShouldNot()
            .HaveDependencyOnAny("System.IO.File", "System.IO.Directory", "System.IO.FileStream",
                "System.IO.Path", "System.Net", "System.Data.SqlClient", "Microsoft.Data.Sqlite",
                "System.Threading.Thread")
            .GetResult();
        Assert.True(result.IsSuccessful,
            $"Core does IO or threading: {string.Join(", ", result.FailingTypeNames ?? new string[0])}");
    }

    [Fact]
    public void Core_does_not_reference_data_or_app_assemblies()
    {
        var names = Core.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.DoesNotContain("StudyBible.Data", names);
        Assert.DoesNotContain("StudyBible.App", names);
        Assert.DoesNotContain("StudyBible.UI.AwAUI", names);
    }

    [Fact]
    public void Ui_direction_is_one_way()
    {
        var coreNames = Core.GetReferencedAssemblies().Select(a => a.Name).ToList();
        var dataNames = Data.GetReferencedAssemblies().Select(a => a.Name).ToList();
        var appNames = App.GetReferencedAssemblies().Select(a => a.Name).ToList();
        Assert.DoesNotContain("StudyBible.UI.AwAUI", coreNames);
        Assert.DoesNotContain("StudyBible.UI.AwAUI", dataNames);
        Assert.DoesNotContain("StudyBible.UI.AwAUI", appNames);
    }
}
