using Microsoft.AspNetCore.Diagnostics;

namespace DRN.Test.Utils.Hosting;

public sealed class TestCompilationException : Exception, ICompilationException
{
    private static readonly string[] SourceFiles = ["first.cshtml", "second.cshtml"];

    public IEnumerable<CompilationFailure> CompilationFailures => SourceFiles
        .Select(file => new CompilationFailure(file, string.Join(Environment.NewLine, "before", "line 2", "line 3", "after"),
            "generated source", [new DiagnosticMessage("error", "error", file, 2, 0, 3, 1)]));
}
