using System.Xml.Linq;

namespace AgentTeam.Cli.Tests.Runner;

public class RunnerDependencyTests
{
    private const string Storage = "AgentTeam.Storage.Sqlite";

    [Fact]
    public void Runner_does_not_declare_a_SQLite_storage_dependency()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AgentTeam.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var project = XDocument.Load(Path.Combine(root.FullName, "src", "AgentTeam.Runner", "AgentTeam.Runner.csproj"));

        // An unused project reference need not appear in the compiled assembly.
        var references = project.Descendants()
            .Where(e => e.Name.LocalName is "ProjectReference" or "Reference")
            .Attributes("Include");
        Assert.DoesNotContain(references, reference =>
        {
            var name = Path.GetFileName(reference.Value.Replace('\\', '/').Split(',')[0].Trim());
            return new[] { Storage, Storage + ".csproj", Storage + ".dll" }.Contains(name, StringComparer.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Compiled_runner_does_not_reference_SQLite_storage()
    {
        Assert.DoesNotContain(typeof(RunnerFiles).Assembly.GetReferencedAssemblies(),
            reference => string.Equals(reference.Name, Storage, StringComparison.OrdinalIgnoreCase));
    }
}
