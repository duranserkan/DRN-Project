using DRN.Framework.SharedKernel.Domain;
using Microsoft.EntityFrameworkCore;
using Sample.Domain;
using Category = Sample.Domain.QA.Category.CategoryEntity;
using Question = Sample.Domain.QA.Question.QuestionEntity;
using Sample.Domain.QA.User;
using User = Sample.Domain.QA.User.UserEntity;
using Sample.Infra;
using Sample.Infra.Databases.QA;
using Sample.Infra.Databases.QB;

namespace DRN.Test.Integration.Tests.Sample.Infra.QA;

public class QAContextTests
{
    [Theory]
    [DataInline]
    public async Task QAContext_Should_Add_And_Remove_Question(DrnTestContext context)
    {
        byte destinationId = 12;
        context.AddToConfiguration(new { NexusAppSettings = new NexusAppSettings { AppId = DefaultApp.AppId, AppInstanceId = destinationId } });
        context.ServiceCollection.AddSampleInfraServices();
        await context.ContainerContext.Postgres.ApplyMigrationsAsync();

        var appSettings = context.GetRequiredService<IAppSettings>();
        var qaContext = context.GetRequiredService<QAContext>();
        _ = context.GetRequiredService<QBContext>(); //to make sure multiple contexts can run side by side

        var category = new Category("dotnet");
        category.SetExtendedProperties(new CustomProperties(true));

        var beforeCategoryCreation = DateTimeOffset.UtcNow;
        await Task.Delay(TimeSpan.FromSeconds(1.2));

        qaContext.Categories.Add(category);
        await qaContext.SaveChangesAsync();

        //EntityId validations
        category.Id.Should().BeNegative();
        category.EntityId.Should().NotBe(Guid.Empty);
        category.EntityIdSource.Valid.Should().BeTrue();
        category.EntityIdSource.EntityType.Should().Be((byte)SampleEntityTypes.Category);
        category.EntityIdSource.Source.Id.Should().Be(category.Id);
        category.EntityIdSource.Source.AppId.Should().Be(DefaultApp.AppId);
        category.EntityIdSource.Source.AppInstanceId.Should().Be(appSettings.NexusAppSettings.AppInstanceId);
        category.CreatedAt.Should().BeAfter(beforeCategoryCreation);
        category.ModifiedAt.Should().BeAfter(beforeCategoryCreation);
        category.CreatedAt.Should().Be(category.ModifiedAt);

        var categoryInitialCreatedAt = category.CreatedAt;
        var categoryInitialModifiedAt = category.ModifiedAt;

        // Entity add, update, delete validations
        var address = new Address("Victory street", "Ankara", "Türkiye", "001");
        var contact = new ContactDetail("drn@framework.com");
        var user = new User("Duran Serkan", "KILIÇ", "gg", contact, address);
        qaContext.Users.Add(user);
        await qaContext.SaveChangesAsync();

        var title = "Is this magic?";
        var body = "Yes, it is.";
        var question = new Question(title, body, user, category);

        qaContext.Questions.Add(question);
        await qaContext.SaveChangesAsync();

        qaContext.Questions.Remove(question);
        await qaContext.SaveChangesAsync();

        var retrievedQuestion = await qaContext.Questions.FindAsync(question.Id);
        retrievedQuestion.Should().BeNull();

        // entity base class extended properties and modification validations
        category = await qaContext.Categories.FindAsync(category.Id);
        var custom = category!.GetExtendedProperties<CustomProperties>();
        custom.Should().NotBeNull();
        custom!.LifeIsGood.Should().BeTrue();

        category.SetExtendedProperties(new NewProperties("Good"));
        await qaContext.SaveChangesAsync();

        category = await qaContext.Categories.FindAsync(category.Id);
        category.Should().NotBeNull();
        var updatedProperties = category!.GetExtendedProperties<NewProperties>();
        updatedProperties.Should().NotBeNull();
        updatedProperties!.LifeIs.Should().Be("Good");

        category.CreatedAt.Should().Be(categoryInitialCreatedAt);
        category.ModifiedAt.Should().BeAfter(categoryInitialModifiedAt);

        var dateTimeSnapshotAfterFirstCategoryCreation = DateTimeOffset.UtcNow;
        categoryInitialModifiedAt.Should().BeBefore(dateTimeSnapshotAfterFirstCategoryCreation);

        var task = async () =>
        {
            category.ExtendedProperties = "not a json";
            await qaContext.SaveChangesAsync();
        };

        await task.Should().ThrowAsync<DbUpdateException>();

        //test primary key conflicts

        var category2 = new Category("duplicate");
        typeof(Category).GetProperty(nameof(Category.Id), BindingFlag.Instance)
            !.SetValue(category2, category.Id);

        var duplicateCategoryAction = () =>
        {
            qaContext.Categories.Add(category2);
            return qaContext.SaveChangesAsync();
        };
        await duplicateCategoryAction.Should().ThrowExactlyAsync<InvalidOperationException>();


        //test concurrency conflict on ModifiedAt

        // 1) Load the same category in two separate context instances:
        using var scope1 = context.CreateScope();
        var sp1 = scope1.ServiceProvider;

        await using var ctx1 = sp1.GetRequiredService<QAContext>();
        var cat1 = await ctx1.Categories.FindAsync(category.Id);

        using var scope2 = context.CreateScope();
        var sp2 = scope2.ServiceProvider;
        await using var ctx2 = sp2.GetRequiredService<QAContext>();
        var cat2 = await ctx2.Categories.FindAsync(category.Id);

        // 2) Make a change and save in ctx1; this updates ModifiedAt in the database:
        cat1!.SetExtendedProperties(new NewProperties("FirstUpdate"));
        await ctx1.SaveChangesAsync();

        cat1.ModifiedAt.Should().BeAfter(dateTimeSnapshotAfterFirstCategoryCreation);

        // 3) Now make a (different) change on the stale cat2 and attempt to save:
        cat2!.SetExtendedProperties(new NewProperties("SecondUpdate"));
        Func<Task> saveStale = () => ctx2.SaveChangesAsync();

        // 4) Assert that saving the stale copy throws a concurrency exception:
        await saveStale.Should().ThrowAsync<DbUpdateConcurrencyException>();
    }

    private record CustomProperties(bool LifeIsGood);

    private record NewProperties(string LifeIs);
}
