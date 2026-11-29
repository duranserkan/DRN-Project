using DRN.Framework.SharedKernel.Domain;

namespace Sample.Contract.QA.Author;

public class AuthorDto(SourceKnownEntity? entity = null) : Dto(entity);
