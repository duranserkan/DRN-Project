using System.Diagnostics.CodeAnalysis;
using DRN.Framework.SharedKernel.Domain;
using DRN.Framework.SharedKernel.Domain.Repository;
using DRN.Framework.Utils.Entity;
using DRN.Test.Integration.Tests.Sample.Infra.QA.Repositories.Data;
using Microsoft.EntityFrameworkCore;
using Question = Sample.Domain.QA.Question.QuestionEntity;
using Sample.Domain.QA.Tag;
using Tag = Sample.Domain.QA.Tag.TagEntity;
using Sample.Infra;
using Sample.Infra.Databases.QA;
using Sample.Domain.QB.QBTest;

namespace DRN.Test.Integration.Tests.Sample.Infra.QA;


[SuppressMessage("ReSharper", "RedundantCast")]
public class QAContextTagTests
{
    [Theory]
    [DataInline]
    public async Task QAContext_Should_Have_Tag(DrnTestContext context)
    {
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.ApplyMigrationsAsync();
        var qaContext = context.GetRequiredService<QAContext>();
        var dateTimeUtils = context.GetRequiredService<IEntityDateTimeUtils>();
        var tagPrefix = $"{nameof(QAContext_Should_Have_Tag)}_{Guid.NewGuid():N}";
        var tagQuery = qaContext.Tags.Where(t => t.Name.StartsWith(tagPrefix));

        var (firstTag, secondTag, _) = TagGenerator.GetTags(tagPrefix);

        var beforeTagCreation = DateTimeOffset.UtcNow;
        await Task.Delay(TimeSpan.FromSeconds(1.2));

        qaContext.Tags.Add(firstTag);
        qaContext.Tags.Add(secondTag);
        await qaContext.SaveChangesAsync();

        await Task.Delay(TimeSpan.FromSeconds(1.2));
        var afterTagCreation = DateTimeOffset.UtcNow;

        firstTag.EntityIdSource.HasSameEntityType<Tag>().Should().BeTrue();
        firstTag.EntityIdSource.HasSameEntityType<Question>().Should().BeFalse();

        //generator set by DrnSaveChangesInterceptor
        var foreignId = firstTag.GetEntityId(-1, new EntityTypeId(1, TestApp.AppId));
        foreignId.EntityType.Should().Be(1);
        foreignId.EntityId.Should().NotBeEmpty();
        foreignId.Valid.Should().BeTrue();

        foreignId = firstTag.GetEntityId(-2, new EntityTypeId(255, TestApp.AppId));
        foreignId.EntityType.Should().Be(255);
        foreignId.EntityId.Should().NotBeEmpty();
        foreignId.Valid.Should().BeTrue();

        var tagFromDb = await qaContext.Tags.FindAsync(firstTag.Id);
        tagFromDb.Should().Be(firstTag);
        tagFromDb.Name.Should().Be(firstTag.Name);
        tagFromDb.Model.Should().BeEquivalentTo(firstTag.Model);

        var tagFromDb2 = await qaContext.Tags.FindAsync(secondTag.Id);
        tagFromDb2.Should().Be(secondTag);
        tagFromDb2.Name.Should().Be(secondTag.Name);
        tagFromDb2.Model.Should().BeEquivalentTo(secondTag.Model);

        var modelBool1Query = tagQuery.Where(t => t.Model.BoolValue == true);
        var modelBool2Query = tagQuery.Where(t => t.Model.BoolValue == false);
        var modelString1Query = tagQuery.Where(t => t.Model.StringValue == firstTag.Model.StringValue);
        var modelString2Query = tagQuery.Where(t => t.Model.StringValue == secondTag.Model.StringValue);

        var sqlQueries = new[] { modelBool1Query.ToQueryString(), modelBool2Query.ToQueryString(), modelString1Query.ToQueryString(), modelString2Query.ToQueryString() };
        sqlQueries.Distinct().Count().Should().Be(4);

        var tagFromBool1Query = await modelBool1Query.SingleAsync();
        tagFromBool1Query.Model.Should().BeEquivalentTo(firstTag.Model);

        var tagFromBool2Query = await modelBool2Query.SingleAsync();
        tagFromBool2Query.Model.Should().BeEquivalentTo(secondTag.Model);

        var tagFromString1Query = await modelString1Query.SingleAsync();
        tagFromString1Query.Model.Should().BeEquivalentTo(firstTag.Model);

        var tagFromString2Query = await modelString2Query.SingleAsync();
        tagFromString2Query.Model.Should().BeEquivalentTo(secondTag.Model);


        var tagFromBeforeFilter = await dateTimeUtils.CreatedBefore(tagQuery, afterTagCreation).ToArrayAsync();
        var tagFromBeforeFilter2 = await dateTimeUtils.Apply(tagQuery, EntityCreatedFilter.Before(afterTagCreation)).ToArrayAsync();
        tagFromBeforeFilter.Length.Should().Be(2);
        tagFromBeforeFilter2.Length.Should().Be(2);

        tagFromBeforeFilter = await dateTimeUtils.CreatedBefore(tagQuery, beforeTagCreation).ToArrayAsync();
        tagFromBeforeFilter2 = await dateTimeUtils.Apply(tagQuery, EntityCreatedFilter.Before(beforeTagCreation)).ToArrayAsync();
        tagFromBeforeFilter.Length.Should().Be(0);
        tagFromBeforeFilter2.Length.Should().Be(0);


        var tagFromAfterFilter = await dateTimeUtils.CreatedAfter(tagQuery, beforeTagCreation).ToArrayAsync();
        var tagFromAfterFilter2 = await dateTimeUtils.Apply(tagQuery, EntityCreatedFilter.After(beforeTagCreation)).ToArrayAsync();
        tagFromAfterFilter.Length.Should().Be(2);
        tagFromAfterFilter2.Length.Should().Be(2);

        tagFromAfterFilter = await dateTimeUtils.CreatedAfter(tagQuery, afterTagCreation).ToArrayAsync();
        tagFromAfterFilter2 = await dateTimeUtils.Apply(tagQuery, EntityCreatedFilter.After(afterTagCreation)).ToArrayAsync();
        tagFromAfterFilter.Length.Should().Be(0);
        tagFromAfterFilter2.Length.Should().Be(0);


        var tagFromBetweenFilter = await dateTimeUtils.CreatedBetween(tagQuery, beforeTagCreation, afterTagCreation).ToArrayAsync();
        var tagFromAppliedBetweenFilter = await dateTimeUtils.Apply(tagQuery, EntityCreatedFilter.Between(beforeTagCreation, afterTagCreation)).ToArrayAsync();
        tagFromBetweenFilter.Length.Should().Be(2);
        tagFromAppliedBetweenFilter.Length.Should().Be(2);

        var tagFromOutsideFilter = await dateTimeUtils.CreatedOutside(tagQuery, beforeTagCreation, afterTagCreation).ToArrayAsync();
        var tagFromAppliedOutsideFilter = await dateTimeUtils.Apply(tagQuery, EntityCreatedFilter.Outside(beforeTagCreation, afterTagCreation)).ToArrayAsync();

        tagFromOutsideFilter.Length.Should().Be(0);
        tagFromAppliedOutsideFilter.Length.Should().Be(0);

        var serviceProvider = context.GetRequiredService<IServiceProvider>();
        using var newScope = serviceProvider.CreateScope();
        var qaContext2 = newScope.ServiceProvider.GetRequiredService<QAContext>();
        var firstTagFromDb = await qaContext2.Tags.FindAsync(firstTag.Id);

        //generator set by DrnMaterializationInterceptor
        foreignId = firstTagFromDb!.GetEntityId(-3, new EntityTypeId(255, TestApp.AppId));
        foreignId.EntityType.Should().Be(255);
        foreignId.EntityId.Should().NotBeEmpty();
        foreignId.Valid.Should().BeTrue();

        foreignId = firstTagFromDb.GetEntityId<QBTestEntity>(-5);
        foreignId.EntityType.Should().Be(255);
        foreignId.EntityId.Should().NotBeEmpty();
        foreignId.Valid.Should().BeTrue();

        foreignId = firstTagFromDb.GetEntityId(foreignId.EntityId);
        foreignId.EntityType.Should().Be(255);
        foreignId.Source.Id.Should().Be(-5);
        foreignId.EntityId.Should().NotBeEmpty();
        foreignId.Valid.Should().BeTrue();

        foreignId = firstTagFromDb.GetEntityId(foreignId.EntityId, new EntityTypeId(255, TestApp.AppId));
        foreignId.EntityType.Should().Be(255);
        foreignId.Source.Id.Should().Be(-5);
        foreignId.EntityId.Should().NotBeEmpty();
        foreignId.Valid.Should().BeTrue();

        foreignId = firstTagFromDb.GetEntityId<QBTestEntity>(foreignId.EntityId);
        foreignId.EntityType.Should().Be(255);
        foreignId.Source.Id.Should().Be(-5);
        foreignId.EntityId.Should().NotBeEmpty();
        foreignId.Valid.Should().BeTrue();


        firstTagFromDb.GetEntityId((Guid?)null, new EntityTypeId(255, TestApp.AppId)).Should().BeNull();
        firstTagFromDb.GetEntityId((long?)null, new EntityTypeId(255, TestApp.AppId)).Should().BeNull();
        firstTagFromDb.GetEntityId<QBTestEntity>((Guid?)null).Should().BeNull();
        firstTagFromDb.GetEntityId<QBTestEntity>((long?)null).Should().BeNull();
        firstTagFromDb.GetEntityId(null, false).Should().BeNull();

        var originalModifiedAt = firstTagFromDb.ModifiedAt;
        firstTag.ModifiedAt.Should().Be(originalModifiedAt);
        firstTagFromDb.Model.StringValue = "Updated document";
        await qaContext2.SaveChangesAsync();

        firstTag.Model.StringValue = "Stale document";
        Func<Task> saveStale = () => qaContext.SaveChangesAsync();
        await saveStale.Should().ThrowAsync<DbUpdateConcurrencyException>();

        var updatedTag = await qaContext2.Tags.AsNoTracking().SingleAsync(tag => tag.Id == firstTag.Id);
        updatedTag.Model.Should().BeEquivalentTo(firstTagFromDb.Model);
        updatedTag.ModifiedAt.Should().BeAfter(originalModifiedAt);
    }
}
