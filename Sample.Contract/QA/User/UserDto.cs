using DRN.Framework.SharedKernel.Domain;

namespace Sample.Contract.QA.User;

public class UserDto(SourceKnownEntity? entity = null) : Dto(entity);
