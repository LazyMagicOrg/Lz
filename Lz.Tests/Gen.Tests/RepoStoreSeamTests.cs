using Lz.Gen;
using Microsoft.CodeAnalysis.CSharp;

namespace Lz.Tests.Gen.Tests;

// =====================================================================================================
//  Store seams: an opt-in set of virtual wrappers round a generated repo's store operations.
//
//  A hand-written repo method ends in the generated store call, `base.CreateAsync(...)`. A test double is a
//  subclass, and a subclass cannot replace a `base.` call, so a test can prove that method's refusals and
//  never see its write. Systems worked round it by hand, one wrapper at a time, and unevenly. With
//  DotNetRepoProject.StoreSeams on, every generated repo carries the four. What these pin:
//
//  - OFF IS THE DEFAULT, and off the generated file is exactly what it was. Systems that have not asked for
//    the seams must see no change at all when they take this generator.
//  - On, the four are written, the file still parses, and each calls the operation it is named for.
//  - A seam the repo already writes by hand is left out, by name, whatever its signature: some hand-written
//    ones carry logic, and two declarations of one name would not compile.
//  - The hand-written ones are found by reading the project's own files, never generated files or build
//    output, and are matched to the class that declares them.
// =====================================================================================================

public class RepoStoreSeamTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lz-store-seams-" + Guid.NewGuid().ToString("N"));
    private static readonly DotNetRepoProject.RepoTable Table = new("Default", "Gsi");

    public RepoStoreSeamTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* temp dir */ }
    }

    private void Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Fact]
    public void Off_IsTheDefault()
        => Assert.False(new DotNetRepoProject().StoreSeams);

    [Fact]
    public void Off_TheGeneratedFile_IsWhatItAlwaysWas()
    {
        var before = DotNetRepoProject.RepoClassSource("MatchSchemaRepo", "Lead", Table);
        var off = DotNetRepoProject.RepoClassSource("MatchSchemaRepo", "Lead", Table, storeSeams: false, handWrittenSeams: null);
        var offWithHandWritten = DotNetRepoProject.RepoClassSource(
            "MatchSchemaRepo", "Lead", Table, storeSeams: false, handWrittenSeams: new[] { "StoreCreateAsync" });

        Assert.Equal(before, off);
        Assert.Equal(before, offWithHandWritten);
        Assert.DoesNotContain("Store", before);
        // The whole text, so that a stray blank line or space is a failure and not a surprise in another system's diff.
        Assert.EndsWith("    protected override TableKind TableKind => TableKind.Gsi;\n}\n", before.Replace("\r\n", "\n"));
    }

    [Fact]
    public void On_TheFourSeamsAreWritten_EachCallingItsOperation_AndTheFileParses()
    {
        var source = DotNetRepoProject.RepoClassSource("MatchSchemaRepo", "Lead", Table, storeSeams: true, handWrittenSeams: null);

        Assert.Contains("protected virtual Task<ActionResult<Lead>> StoreCreateAsync(ICallerInfo callerInfo, Lead data) => base.CreateAsync(callerInfo, data);", source);
        Assert.Contains("protected virtual Task<ActionResult<Lead>> StoreReadAsync(ICallerInfo callerInfo, string id) => base.ReadAsync(callerInfo, id);", source);
        Assert.Contains("protected virtual Task<ActionResult<Lead>> StoreUpdateAsync(ICallerInfo callerInfo, Lead data, bool forceUpdate = false) => base.UpdateAsync(callerInfo, data, forceUpdate);", source);
        Assert.Contains("protected virtual Task<StatusCodeResult> StoreDeleteAsync(ICallerInfo callerInfo, string id) => base.DeleteAsync(callerInfo, id);", source);
        Assert.DoesNotContain("Written by hand in this repo", source);
        Assert.Empty(CSharpSyntaxTree.ParseText(source).GetDiagnostics());
        // Still the same class: the table overrides are untouched.
        Assert.Contains("protected override TableKind TableKind => TableKind.Gsi;", source);
    }

    [Fact]
    public void On_ASeamWrittenByHand_IsLeftOut_AndNamed()
    {
        var source = DotNetRepoProject.RepoClassSource(
            "MatchSchemaRepo", "Lead", Table, storeSeams: true, handWrittenSeams: new[] { "StoreUpdateAsync", "StoreCreateAsync" });

        Assert.DoesNotContain("StoreCreateAsync(ICallerInfo", source);
        Assert.DoesNotContain("StoreUpdateAsync(ICallerInfo", source);
        Assert.Contains("StoreReadAsync(ICallerInfo", source);
        Assert.Contains("StoreDeleteAsync(ICallerInfo", source);
        // Named in the fixed order, not the order they were found in, so the file does not change with the file system's.
        Assert.Contains("// Written by hand in this repo, so not generated here: StoreCreateAsync, StoreUpdateAsync.", source);
        Assert.Empty(CSharpSyntaxTree.ParseText(source).GetDiagnostics());
    }

    [Fact]
    public void On_AllFourWrittenByHand_NothingIsGenerated_ButTheFileSaysWhy()
    {
        var source = DotNetRepoProject.RepoClassSource(
            "MatchSchemaRepo", "Lead", Table, storeSeams: true, handWrittenSeams: DotNetRepoProject.StoreSeamNames);

        Assert.DoesNotContain("protected virtual", source);
        Assert.Contains("so not generated here: StoreCreateAsync, StoreReadAsync, StoreUpdateAsync, StoreDeleteAsync.", source);
        Assert.Empty(CSharpSyntaxTree.ParseText(source).GetDiagnostics());
    }

    [Fact]
    public void HandWrittenSeams_AreFoundPerClass_AcrossTheProjectsOwnFiles()
    {
        // One class split over two files, one of them not in Repos/; and a second class.
        Write("Repos/LeadRepo.cs", """
            namespace X;
            public partial class LeadRepo
            {
                protected virtual Task<ActionResult<Lead>> StoreCreateAsync(ICallerInfo callerInfo, Lead data)
                    => WriteWithSalesAsync(callerInfo, data);
                public Task Unrelated() => Task.CompletedTask;
            }
            """);
        Write("LeadRepoSales.cs", """
            namespace X;
            public partial class LeadRepo
            {
                // A different signature from the generated one: still the same name, still left out.
                protected virtual Task<StatusCodeResult> StoreDeleteAsync(ICallerInfo callerInfo, string id, bool counted)
                    => DeleteCountedAsync(callerInfo, id);
            }
            """);
        Write("Repos/MatchRepo.cs", """
            namespace X;
            public partial class MatchRepo
            {
                protected virtual Task<ActionResult<Match>> StoreReadAsync(ICallerInfo callerInfo, string id) => base.ReadAsync(callerInfo, id);
            }
            """);

        var found = DotNetRepoProject.HandWrittenStoreSeams(_root);

        Assert.Equal(new[] { "LeadRepo", "MatchRepo" }, found.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(new[] { "StoreCreateAsync", "StoreDeleteAsync" }, found["LeadRepo"].OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "StoreReadAsync" }, found["MatchRepo"]);
    }

    [Fact]
    public void GeneratedFilesAndBuildOutput_AreNotRead()
    {
        // The generator's own last output must not be read back as "hand-written": every seam would then vanish
        // on the second run.
        Write("Repos/LeadRepo.g.cs", DotNetRepoProject.RepoClassSource("X", "Lead", Table, storeSeams: true, handWrittenSeams: null));
        Write("obj/Debug/LeadRepo.cs", "public partial class LeadRepo { protected virtual void StoreCreateAsync() {} }");
        Write("bin/Debug/LeadRepo.cs", "public partial class LeadRepo { protected virtual void StoreReadAsync() {} }");

        Assert.Empty(DotNetRepoProject.HandWrittenStoreSeams(_root));
    }

    [Fact]
    public void AMethodOfAnotherName_OrAProjectThatIsNotThere_FindsNothing()
    {
        Write("Repos/LeadRepo.cs", "public partial class LeadRepo { protected virtual void StoreCreateManyAsync() {} void StoreCreate() {} }");

        Assert.Empty(DotNetRepoProject.HandWrittenStoreSeams(_root));
        Assert.Empty(DotNetRepoProject.HandWrittenStoreSeams(Path.Combine(_root, "no-such-folder")));
    }

    [Fact]
    public void GeneratingTwice_GivesTheSameFile()
    {
        // The generated file holds seams; the hand-written scan must not see them, so run two equals run one.
        Write("Repos/LeadRepo.cs", "public partial class LeadRepo { protected virtual void StoreDeleteAsync() {} }");
        string Generate()
        {
            var hand = DotNetRepoProject.HandWrittenStoreSeams(_root);
            return DotNetRepoProject.RepoClassSource("X", "Lead", Table, storeSeams: true,
                handWrittenSeams: hand.TryGetValue("LeadRepo", out var h) ? h : null);
        }

        var first = Generate();
        Write("Repos/LeadRepo.g.cs", first);
        var second = Generate();

        Assert.Equal(first, second);
        Assert.DoesNotContain("StoreDeleteAsync(ICallerInfo", first);
        Assert.Contains("StoreCreateAsync(ICallerInfo", first);
    }
}
