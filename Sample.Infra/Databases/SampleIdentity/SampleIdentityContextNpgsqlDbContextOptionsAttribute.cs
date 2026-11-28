using DRN.Framework.EntityFramework.Attributes;

namespace Sample.Infra.Databases.SampleIdentity;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class SampleIdentityContextNpgsqlDbContextOptionsAttribute : NpgsqlDbContextOptionsAttribute;
