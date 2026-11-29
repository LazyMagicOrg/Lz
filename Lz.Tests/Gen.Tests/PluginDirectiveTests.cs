using Lz.Gen;

namespace Lz.Tests.Gen.Tests;

// =====================================================================================================
//  A directive type a plugin registers is GENERATED, not only parsed.
//
//  ILzGenPlugin lets a plugin register its own directive and artifact types. Until 2026-11-29 nothing ran
//  them: Directives.ProcessAsync named the ten built-in types and no other, so a plugin's directive was read
//  from LazyMagic.yaml, validated, and then skipped without a word. Nothing had registered one, which is why
//  nothing noticed. What these pin:
//
//  - A registered type's artifacts are generated.
//  - They are generated after every built-in type, and in name order when there are several.
//  - A default directive of a registered type is not generated, as a built-in default is not.
//  - Registering a built-in NAME does not make that type run twice.
//  - Every directive is asked to pre-flight before any generates, so one that refuses its input stops the run
//    while the tree is untouched.
//
//  GenExtensions is static, so each test clears it and the class runs in one collection.
// =====================================================================================================

[Collection("GenExtensions")]
public class PluginDirectiveTests : IDisposable
{
    private static readonly List<string> Ran = new();

    public PluginDirectiveTests()
    {
        GenExtensions.Clear();
        Ran.Clear();
        LzLogger.SetLogger(new SilentLogger());
    }

    public void Dispose() => GenExtensions.Clear();

    private sealed class SilentLogger : Lz.Gen.ILogger
    {
        public void Info(string message) { }
        public Task InfoAsync(string message) => Task.CompletedTask;
        public void Error(Exception ex, string message) { }
        public Task ErrorAsync(Exception ex, string message) => Task.CompletedTask;
    }

    private sealed class Recording : ArtifactBase
    {
        public override Task GenerateAsync(SolutionBase solution, DirectiveBase directiveArg)
        {
            Ran.Add(directiveArg.Key);
            return Task.CompletedTask;
        }
    }

    private sealed class Lifecycle : DirectiveBase { }

    private sealed class Refusing : DirectiveBase
    {
        public override Task PreflightAsync(SolutionBase solution)
        {
            Ran.Add("preflight:" + Key);
            throw new InvalidOperationException("refused");
        }
    }
    private sealed class Another : DirectiveBase { }

    private static T Directive<T>(string key, string type, bool isDefault = false) where T : DirectiveBase, new()
        => new()
        {
            Key = key,
            Type = type,
            IsDefault = isDefault,
            Artifacts = new Artifacts { ["Recording"] = new Recording() },
        };

    [Fact]
    public async Task ARegisteredDirectiveType_IsGenerated()
    {
        GenExtensions.RegisterDirective<Lifecycle>("Lifecycle");
        var directives = new Directives { ["proposal"] = Directive<Lifecycle>("proposal", "Lifecycle") };

        await directives.ProcessAsync(new SolutionBase());

        Assert.Equal(new[] { "proposal" }, Ran);
    }

    [Fact]
    public async Task RegisteredTypes_RunAfterTheBuiltInOnes_InNameOrder()
    {
        GenExtensions.RegisterDirective<Lifecycle>("Lifecycle");
        GenExtensions.RegisterDirective<Another>("Another");
        var directives = new Directives
        {
            ["z-lifecycle"] = Directive<Lifecycle>("z-lifecycle", "Lifecycle"),
            ["a-queue"] = Directive<Queue>("a-queue", "Queue"),
            ["m-another"] = Directive<Another>("m-another", "Another"),
        };

        await directives.ProcessAsync(new SolutionBase());

        Assert.Equal(new[] { "a-queue", "m-another", "z-lifecycle" }, Ran);
    }

    [Fact]
    public async Task ADefaultOfARegisteredType_IsNotGenerated()
    {
        GenExtensions.RegisterDirective<Lifecycle>("Lifecycle");
        var directives = new Directives { ["defaults"] = Directive<Lifecycle>("defaults", "Lifecycle", isDefault: true) };

        await directives.ProcessAsync(new SolutionBase());

        Assert.Empty(Ran);
    }

    [Fact]
    public async Task RegisteringABuiltInName_DoesNotRunThatTypeTwice()
    {
        GenExtensions.RegisterDirective<Queue>("Queue");
        var directives = new Directives { ["q"] = Directive<Queue>("q", "Queue") };

        await directives.ProcessAsync(new SolutionBase());

        Assert.Equal(new[] { "q" }, Ran);
    }

    [Fact]
    public async Task ADirectiveThatRefusesInPreflight_StopsTheRun_BeforeAnyDirectiveGenerates()
    {
        // The built-in Queue would generate first. It must not: a project's generated files are deleted as it starts.
        GenExtensions.RegisterDirective<Refusing>("Refusing");
        var directives = new Directives
        {
            ["a-queue"] = Directive<Queue>("a-queue", "Queue"),
            ["z-refusing"] = Directive<Refusing>("z-refusing", "Refusing"),
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => directives.ProcessAsync(new SolutionBase()));

        Assert.Equal(new[] { "preflight:z-refusing" }, Ran);
    }

    [Fact]
    public async Task ADefaultDirective_IsNotPreflighted()
    {
        GenExtensions.RegisterDirective<Refusing>("Refusing");
        var directives = new Directives { ["defaults"] = Directive<Refusing>("defaults", "Refusing", isDefault: true) };

        await directives.ProcessAsync(new SolutionBase());

        Assert.Empty(Ran);
    }

    [Fact]
    public async Task ATypeNobodyRegistered_IsStillNotGenerated()
    {
        // The parser refuses an unknown type before this point; the guard here is that the loop reads the
        // registry and nothing else.
        var directives = new Directives { ["proposal"] = Directive<Lifecycle>("proposal", "Lifecycle") };

        await directives.ProcessAsync(new SolutionBase());

        Assert.Empty(Ran);
    }
}
