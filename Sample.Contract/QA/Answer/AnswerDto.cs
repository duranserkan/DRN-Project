using DRN.Framework.SharedKernel.Domain;

namespace Sample.Contract.QA.Answer;

public class AnswerDto(SourceKnownEntity? entity = null) : Dto(entity)
{
    public required string Body { get; init; } = string.Empty;
    public required bool IsAccepted { get; init; }
}
