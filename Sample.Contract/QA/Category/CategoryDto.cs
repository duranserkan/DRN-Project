using DRN.Framework.SharedKernel.Domain;

namespace Sample.Contract.QA.Category;

public class CategoryDto(SourceKnownEntity? entity = null) : Dto(entity)
{
    public required string Name { get; init; } = string.Empty;
}
