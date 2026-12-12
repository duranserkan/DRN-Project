namespace DRN.Framework.SharedKernel.Domain;

public abstract class AggregateRoot(long id = 0) : SourceKnownEntity(id);

/// <summary>An aggregate root with a required JSON document.</summary>
public abstract class AggregateRoot<TModel>(long id = 0) : AggregateRoot(id), IEntityWithModel<TModel> where TModel : class
{
    /// <inheritdoc />
    public TModel Model { get; set; } = null!;
}
