namespace DRN.Framework.SharedKernel.Analyzers.Conventions;

internal sealed partial class ConventionFacts
{
    private void PrepareInputs()
    {
        foreach (var input in Inputs.Records)
        {
            Cancellation.ThrowIfCancellationRequested();
            if (input.Fields.Keys.Any(field => !ConventionInputSyntax.IsField(input.Kind, field)))
            {
                InvalidInput(input, "declared with unknown fields", "record using documented fields for " + input.Kind);
                if (input.Kind == ConventionInputSyntax.PathKind)
                    _hasInvalidFolderInput = true;
                continue;
            }
            Records.Add(input);
            if (input.Kind == ConventionInputSyntax.ReferenceKind) ValidateReferenceInput(input);
            if (input.Kind == ConventionInputSyntax.PathKind) ProcessPathInput(input);
        }
    }

    private void ValidateReferenceInput(ConventionInput input)
    {
        var stage = input.Get(ConventionInputSyntax.StageField);
        if (stage is not (ConventionInputSyntax.ProjectField or ConventionInputSyntax.PackageField or
                "Resolved" or ConventionInputSyntax.CompleteStage) ||
            stage == ConventionInputSyntax.CompleteStage && input.Identity != ConventionInputSyntax.InventoryIdentity)
            InvalidInput(input, "declared with unknown provenance", "Project, Package, Resolved or complete Inventory record");
    }

    private void ProcessPathInput(ConventionInput input)
    {
        var path = ConventionProject.NormalizeSeparators(input.Identity);
        if (!ConventionProject.IsLogicalPath(input.Get(ConventionInputSyntax.LogicalPathField)))
        {
            InvalidInput(input, "declared with an invalid logical path", "project-relative Compile or Link path");
            _invalidPaths.Add(path);
            return;
        }
        AddUnique(_paths, _invalidPaths, path, input);
    }

    private void AddUnique(Dictionary<string, ConventionInput> index, HashSet<string> invalid, string key, ConventionInput input)
    {
        if (invalid.Contains(key)) return;
        if (index.TryGetValue(key, out var previous) && !SameInput(previous, input))
        {
            InvalidInput(input, "contradictory", "consistent declaration for the target");
            index.Remove(key);
            invalid.Add(key);
            return;
        }
        index[key] = input;
    }

    private static bool SameInput(ConventionInput left, ConventionInput right) =>
        left.Kind == right.Kind && left.Identity == right.Identity && left.Fields.Count == right.Fields.Count &&
        left.Fields.All(field => right.Fields.TryGetValue(field.Key, out var value) && value == field.Value);

    private void InvalidInput(ConventionInput input, string problem, string remedy) =>
        Diagnostics.Add(ConventionProject.InputIssue(input.Kind == ConventionInputSyntax.PathKind ? "Path:Compile/Link" : input.Kind + ":" + input.Identity,
            problem, remedy, input.Location));
}
