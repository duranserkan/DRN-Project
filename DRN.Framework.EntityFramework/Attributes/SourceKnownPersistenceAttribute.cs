namespace DRN.Framework.EntityFramework.Attributes;

/// <summary>Declares known entity membership for convention analysis of a context.</summary>
/// <remarks>
/// This metadata does not add or remove an entity from the EF model. Configure the model separately.
/// Cross-subdomain use still requires its own narrow, reasoned diagnostic suppression.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class SourceKnownPersistenceAttribute(Type entity) : Attribute
{
    /// <summary>The concrete, closed entity type whose membership is declared for this context.</summary>
    public Type Entity { get; } = entity;

    /// <summary>Whether the entity is declared as included in or excluded from this context. Defaults to <see cref="SourceKnownPersistenceInclusion.Include"/>.</summary>
    public SourceKnownPersistenceInclusion Inclusion { get; set; } = SourceKnownPersistenceInclusion.Include;

    /// <summary>Optional explanation for why the entity is included or excluded.</summary>
    public string? Reason { get; set; }
}

/// <summary>The declared convention-analysis membership, independent of EF model configuration.</summary>
public enum SourceKnownPersistenceInclusion
{
    /// <summary>Declares that the entity belongs to the context's persistence model.</summary>
    Include,

    /// <summary>Declares that the entity is intentionally excluded from the context's persistence model.</summary>
    Exclude
}
