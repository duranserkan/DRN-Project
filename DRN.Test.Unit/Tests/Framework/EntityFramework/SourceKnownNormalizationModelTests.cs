using DRN.Framework.EntityFramework.Context;
using DRN.Framework.EntityFramework.Context.Identity;
using DRN.Framework.SharedKernel.Domain;
using DRN.Nexus.Domain.NexusIdentity.Users;
using DRN.Nexus.Infra.Databases.NexusIdentity;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Sample.Contract.QA.Tag;
using Sample.Domain;
using Author = Sample.Domain.QA.Author.AuthorEntity;
using ProfilePicture = Sample.Domain.SampleIdentity.ProfilePictures.ProfilePicture;
using Question = Sample.Domain.QA.Question.QuestionEntity;
using Tag = Sample.Domain.QA.Tag.TagEntity;
using User = Sample.Domain.QA.User.UserEntity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using Sample.Infra.Databases.DrnDataProtection;
using Sample.Infra.Databases.SampleIdentity;
using Sample.Infra.Databases.QA;
using Sample.Infra.Databases.QB;

namespace DRN.Test.Unit.Tests.Framework.EntityFramework;

public sealed class SourceKnownNormalizationModelTests
{
    [Theory]
    [DataInlineUnit("QA")]
    [DataInlineUnit("SampleIdentity")]
    [DataInlineUnit("NexusIdentity")]
    [DataInlineUnit("DataProtection")]
    public void Existing_Snapshot_And_Current_Model_Must_Have_Equal_Relational_Identities_After_Normalization(string contextName)
    {
        using var context = CreateContext(contextName);
        var (snapshot, current) = Models(context);
        // These assertions verify post-normalization compatibility with historical snapshots.
        RelationalIdentities(current.GetRelationalModel()).Should().Equal(RelationalIdentities(snapshot.GetRelationalModel()),
            "normalization requires unchanged schemas, tables, columns, keys, indexes and foreign keys");
    }

    [Theory]
    [DataInlineUnit("QA")]
    [DataInlineUnit("SampleIdentity")]
    [DataInlineUnit("NexusIdentity")]
    [DataInlineUnit("DataProtection")]
    public void Existing_Snapshot_Should_Require_No_Migration_Operations_After_Normalization(string contextName)
    {
        using var context = CreateContext(contextName);
        var (snapshot, current) = Models(context);
        var differences = context.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshot.GetRelationalModel(), current.GetRelationalModel());
        differences.Should().BeEmpty("post-normalization model must align with historical snapshots without pending migration operations");
        context.Database.HasPendingModelChanges().Should().BeFalse();
    }

    [Theory]
    [DataInlineUnit("QA", "Sample.Infra.Databases.QA.QAContext", "Sample.Infra.Databases.QA.Migrations.QAContextModelSnapshot", "qa_context", "qa_context_history")]
    [DataInlineUnit("SampleIdentity", "Sample.Infra.Databases.SampleIdentity.SampleIdentityContext", "Sample.Infra.Databases.SampleIdentity.Migrations.SampleIdentityContextModelSnapshot", "sample_identity_context", "sample_identity_context_history")]
    [DataInlineUnit("NexusIdentity", "DRN.Nexus.Infra.Databases.NexusIdentity.NexusIdentityContext", "DRN.Nexus.Infra.Databases.NexusIdentity.Migrations.NexusIdentityContextModelSnapshot", "nexus_identity_context", "nexus_identity_context_history")]
    [DataInlineUnit("DataProtection", "Sample.Infra.Databases.DrnDataProtection.DrnDataProtectionContext", "Sample.Infra.Databases.DrnDataProtection.Migrations.DrnDataProtectionContextModelSnapshot", "__drn_data_protection_context", "drn_data_protection_context_history")]
    public void Context_Snapshot_Schema_And_History_Identities_Should_Remain_Stable(string selection, string contextName,
        string snapshotName, string schema, string historyTable)
    {
        using var context = CreateContext(selection);
        context.GetType().FullName.Should().Be(contextName);
        var assembly = context.GetService<IMigrationsAssembly>();
        assembly.Assembly.Should().BeSameAs(context.GetType().Assembly);
        assembly.Migrations.Should().NotBeEmpty();
        foreach (var migrationType in assembly.Migrations.Values)
        {
            migrationType.Namespace.Should().Be(context.GetType().Namespace + ".Migrations");
            assembly.CreateMigration(migrationType, context.Database.ProviderName!).TargetModel.Should().NotBeNull();
        }
        var snapshot = assembly.ModelSnapshot;
        snapshot.Should().NotBeNull();
        snapshot.GetType().FullName.Should().Be(snapshotName);
        snapshot.GetType().GetCustomAttribute<DbContextAttribute>()!.ContextType.Should().Be(context.GetType());
        snapshot.Model.GetDefaultSchema().Should().Be(schema);
        context.GetService<IDesignTimeModel>().Model.GetDefaultSchema().Should().Be(schema);
        var options = RelationalOptionsExtension.Extract(context.GetService<IDbContextOptions>());
        options.MigrationsHistoryTableName.Should().Be(historyTable);
        options.MigrationsHistoryTableSchema.Should().Be("__entity_migrations");
        options.Connection.Should().BeNull();
        options.ConnectionString.Should().BeNull();
    }

    [Fact]
    public void Qa_Should_Map_The_Tag_Model_As_Complex_Json_And_User_Values_As_Columns()
    {
        using var context = new QAContext(Options<QAContext>());
        var model = context.GetService<IDesignTimeModel>().Model;
        var tag = model.FindEntityType(typeof(Tag))!;
        var document = tag.FindComplexProperty(nameof(Tag.Model))!;
        document.IsNullable.Should().BeFalse();
        document.ComplexType.GetContainerColumnName().Should().Be("model");
        document.ComplexType.GetProperties().Select(property => property.GetJsonPropertyName()).Should()
            .BeEquivalentTo(["BoolValue", "Date", "Max", "Min", "Other", "StringValue", "Type"]);
        tag.FindNavigation(nameof(Tag.Model)).Should().BeNull();
        model.FindEntityType(typeof(TagValueModel)).Should().BeNull();

        var user = model.FindEntityType(typeof(User))!;
        user.FindComplexProperty(nameof(User.Contact))!.ComplexType.IsMappedToJson().Should().BeFalse();
        user.FindComplexProperty(nameof(User.Address))!.ComplexType.IsMappedToJson().Should().BeFalse();
        user.FindComplexProperty(nameof(Tag.Model)).Should().BeNull();
    }

    [Fact]
    public void Identity_Context_Should_Map_An_Inherited_Entity_Document_Once_And_Preserve_Passkeys()
    {
        using var context = new DocumentIdentityContext(Options<DocumentIdentityContext>());
        var model = context.GetService<IDesignTimeModel>().Model;
        var entity = model.FindEntityType(typeof(DocumentEntity))!;
        var derived = model.FindEntityType(typeof(DerivedDocumentEntity))!;
        var document = entity.FindComplexProperty(nameof(DocumentEntity.Model))!;
        document.IsNullable.Should().BeFalse();
        document.ComplexType.GetContainerColumnName().Should().Be("model");
        derived.FindComplexProperty(nameof(DocumentEntity.Model)).Should().BeSameAs(document);
        var table = entity.GetTableMappings().Single().Table;
        table.FindColumn("model")!.IsNullable.Should().BeFalse();
        model.FindEntityType(typeof(TagValueModel)).Should().BeNull();
        model.FindEntityType(typeof(IdentityUserPasskey<string>))!.GetTableName().Should().Be("user_passkeys");
    }

    [Fact]
    public void Json_Model_Should_Keep_The_Configured_Column_Name_And_Require_The_Document()
    {
        using var context = new DocumentConventionContext(Options<DocumentConventionContext>());
        var model = context.GetService<IDesignTimeModel>().Model;
        var entity = model.FindEntityType(typeof(DocumentEntity))!;
        var document = entity.FindComplexProperty(nameof(DocumentEntity.Model))!;
        document.ComplexType.GetContainerColumnName().Should().Be("payload");
        document.IsNullable.Should().BeFalse();
    }

    [Fact]
    public void Json_Model_Should_Map_The_First_Public_Property_When_The_Base_Implements_The_Interface_Explicitly()
    {
        using var context = new DocumentConventionContext(Options<DocumentConventionContext>());
        var model = context.GetService<IDesignTimeModel>().Model;
        var parent = model.FindEntityType(typeof(ExplicitDocumentEntity))!;
        var derived = model.FindEntityType(typeof(PublicDocumentEntity))!;
        derived.BaseType.Should().BeSameAs(parent);
        parent.FindComplexProperty(nameof(PublicDocumentEntity.Model)).Should().BeNull();
        var document = derived.FindComplexProperty(nameof(PublicDocumentEntity.Model))!;
        document.ComplexType.GetContainerColumnName().Should().Be("model");
        document.IsNullable.Should().BeFalse();

        parent.GetMappingStrategy().Should().Be("TPH");
        var table = parent.GetTableMappings().Single().Table;
        table.FindColumn("model")!.IsNullable.Should().BeTrue();
    }

    [Fact]
    public void Qa_User_And_Author_Should_Keep_Distinct_Entity_Ids_And_Authentication_Users_Should_Stay_Separate()
    {
        ((byte)SampleEntityTypes.User).Should().Be(7);
        ((byte)SampleEntityTypes.Author).Should().Be(8);
        var userId = SourceKnownEntity.GetEntityTypeId<User>();
        var authorId = SourceKnownEntity.GetEntityTypeId<Author>();
        userId.EntityType.Should().Be(7);
        authorId.EntityType.Should().Be(8);
        userId.AppId.Should().Be(0);
        authorId.AppId.Should().Be(0);
        userId.Should().NotBe(authorId);
        typeof(User).IsAssignableTo(typeof(AggregateRoot)).Should().BeTrue();
        typeof(Author).IsAssignableTo(typeof(AggregateRoot)).Should().BeTrue();
        typeof(User).IsAssignableTo(typeof(IdentityUser)).Should().BeFalse();
        typeof(SampleUser).IsAssignableTo(typeof(IdentityUser)).Should().BeTrue();
        typeof(NexusUser).IsAssignableTo(typeof(IdentityUser)).Should().BeTrue();
        typeof(SampleUser).IsAssignableTo(typeof(SourceKnownEntity)).Should().BeFalse();
        typeof(NexusUser).IsAssignableTo(typeof(SourceKnownEntity)).Should().BeFalse();
        typeof(User).GetProperty(nameof(User.Id))!.PropertyType.Should().Be<long>();
        typeof(SampleUser).GetProperty(nameof(SampleUser.Id))!.PropertyType.Should().Be<string>();
        typeof(NexusUser).GetProperty(nameof(NexusUser.Id))!.PropertyType.Should().Be<string>();
        Guid.TryParse(new SampleUser().Id, out _).Should().BeTrue();
        Guid.TryParse(new NexusUser().Id, out _).Should().BeTrue();
    }

    [Fact]
    public void Qa_Relationship_Should_Target_Domain_User_Without_Inferring_An_Authentication_Link()
    {
        using var context = new QAContext(Options<QAContext>());
        var model = context.GetService<IDesignTimeModel>().Model;
        var user = model.FindEntityType(typeof(User));
        user.Should().NotBeNull();
        user.GetTableName().Should().Be("users");
        user.GetSchema().Should().Be("qa_context");
        user.FindPrimaryKey()!.Properties.Should().ContainSingle().Which.ClrType.Should().Be<long>();
        var question = model.FindEntityType(typeof(Question))!;
        var relationship = question.GetForeignKeys().Single(key => key.Properties.Any(property => property.Name == nameof(Question.UserId)));
        relationship.PrincipalEntityType.Should().BeSameAs(user);
        relationship.PrincipalKey.Properties.Should().ContainSingle().Which.Name.Should().Be(nameof(User.Id));
        model.FindEntityType(typeof(SampleUser)).Should().BeNull();
        model.FindEntityType(typeof(NexusUser)).Should().BeNull();
        context.GetService<IMigrationsAssembly>().ModelSnapshot!.Model.FindEntityType("Sample.Domain.Users.User").Should().NotBeNull();
    }

    [Theory]
    [DataInlineUnit("SampleIdentity", typeof(SampleUser), "Sample.Domain.SampleIdentity.Users.SampleUser")]
    [DataInlineUnit("NexusIdentity", typeof(NexusUser), "DRN.Nexus.Domain.NexusIdentity.Users.NexusUser")]
    public void Authentication_Models_Should_Preserve_String_Keys_And_Identity_Tables(string selection, Type userType, string snapshotEntityName)
    {
        using var context = CreateContext(selection);
        var model = context.GetService<IDesignTimeModel>().Model;
        var user = model.FindEntityType(userType)!;
        user.GetTableName().Should().Be("users");
        user.FindPrimaryKey()!.Properties.Should().ContainSingle().Which.ClrType.Should().Be<string>();
        model.FindEntityType(typeof(User)).Should().BeNull();
        model.FindEntityType(typeof(Author)).Should().BeNull();
        model.GetRelationalModel().Tables.Select(table => table.Name).Should().Contain(
            ["users", "user_tokens", "user_logins", "user_claims", "roles", "user_roles", "role_claims", "user_passkeys"]);
        context.GetService<IMigrationsAssembly>().ModelSnapshot!.Model.FindEntityType(snapshotEntityName).Should().NotBeNull();
    }

    [Fact]
    public void Sample_Identity_Model_Should_Preserve_ProfilePicture_Mapping_And_Snapshot_Identity()
    {
        using var context = new SampleIdentityContext(Options<SampleIdentityContext>());
        var model = context.GetService<IDesignTimeModel>().Model;
        var picture = model.FindEntityType(typeof(ProfilePicture));
        picture.Should().NotBeNull();
        picture.GetTableName().Should().Be("profile_pictures");
        picture.GetSchema().Should().Be("sample_identity_context");
        picture.FindProperty(nameof(ProfilePicture.Id))!.ClrType.Should().Be<long>();
        picture.FindProperty(nameof(ProfilePicture.UserId))!.ClrType.Should().Be<string>();
        picture.FindProperty(nameof(ProfilePicture.ImageData))!.ClrType.Should().Be<byte[]>();
        picture.FindProperty(nameof(ProfilePicture.Version))!.ClrType.Should().Be<byte>();
        context.GetService<IMigrationsAssembly>().ModelSnapshot!.Model
            .FindEntityType("Sample.Domain.SampleIdentity.ProfilePictures.ProfilePicture").Should().NotBeNull();
    }

    [Fact]
    public void Qb_Context_Should_Support_An_Empty_Model_Without_Migrations()
    {
        using var context = new QBContext(Options<QBContext>());
        var model = context.GetService<IDesignTimeModel>().Model;
        model.GetEntityTypes().Should().BeEmpty();
        var migrations = context.GetService<IMigrationsAssembly>();
        migrations.Migrations.Should().BeEmpty();
        migrations.ModelSnapshot.Should().BeNull();
    }

    [Fact]
    public void DataProtection_Model_Should_Preserve_Real_Key_Context_And_Storage_Identity()
    {
        using var context = new DrnDataProtectionContext(Options<DrnDataProtectionContext>());
        context.Should().BeAssignableTo<IDataProtectionKeyContext>();
        var model = context.GetService<IDesignTimeModel>().Model;
        var key = model.FindEntityType(typeof(DataProtectionKey))!;
        key.GetSchema().Should().Be("__drn_data_protection_context");
        key.GetTableName().Should().Be("data_protection_keys");
        key.FindPrimaryKey()!.Properties.Should().ContainSingle().Which.ClrType.Should().Be<int>();
        key.FindProperty(nameof(DataProtectionKey.Xml)).Should().NotBeNull();
    }

    private sealed class DocumentIdentityContext : DrnContextIdentity<DocumentIdentityContext, IdentityUser>
    {
        public DocumentIdentityContext(DbContextOptions<DocumentIdentityContext> options) : base(options) { }
        public DocumentIdentityContext() : base(null) { }

        public DbSet<DocumentEntity> Documents => Set<DocumentEntity>();
        public DbSet<DerivedDocumentEntity> DerivedDocuments => Set<DerivedDocumentEntity>();
    }

    private class DocumentEntity : SourceKnownEntity<TagValueModel>
    {
        public override Dto ToDto() => new(this);
    }

    private sealed class DerivedDocumentEntity : DocumentEntity;

    private sealed class DocumentConventionContext : DrnContext<DocumentConventionContext>
    {
        public DocumentConventionContext(DbContextOptions<DocumentConventionContext> options) : base(options) { }
        public DocumentConventionContext() : base(null) { }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            builder.Entity<DocumentEntity>().ComplexProperty(entity => entity.Model).IsRequired(false).ToJson("payload");
            builder.Entity<ExplicitDocumentEntity>();
            builder.Entity<PublicDocumentEntity>();
            base.OnModelCreating(builder);
        }
    }

    private class ExplicitDocumentEntity : SourceKnownEntity, IEntityWithModel<TagValueModel>
    {
        TagValueModel IEntityWithModel<TagValueModel>.Model { get; set; } = null!;
        public override Dto ToDto() => new(this);
    }

    private sealed class PublicDocumentEntity : ExplicitDocumentEntity
    {
        public TagValueModel Model
        {
            get => ((IEntityWithModel<TagValueModel>)this).Model;
            set => ((IEntityWithModel<TagValueModel>)this).Model = value;
        }
    }

    private static DbContext CreateContext(string selection) => selection switch
    {
        "QA" => new QAContext(Options<QAContext>()),
        "SampleIdentity" => new SampleIdentityContext(Options<SampleIdentityContext>()),
        "NexusIdentity" => new NexusIdentityContext(Options<NexusIdentityContext>()),
        "DataProtection" => new DrnDataProtectionContext(Options<DrnDataProtectionContext>()),
        _ => throw new ArgumentOutOfRangeException(nameof(selection))
    };

    private static DbContextOptions<TContext> Options<TContext>() where TContext : DbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        // The provider is configured for metadata only, without credentials, connection or application services.
        DbContextConventions.UpdateDbContextOptionsBuilder<TContext>(builder);
        return builder.Options;
    }

    private static (IModel Snapshot, IModel Current) Models(DbContext context)
    {
        var snapshot = context.GetService<IMigrationsAssembly>().ModelSnapshot;
        snapshot.Should().NotBeNull("the existing snapshot is the required pre-move comparison baseline");
        var snapshotModel = snapshot.Model;
        if (snapshotModel is IMutableModel mutable) snapshotModel = mutable.FinalizeModel();
        var initialized = context.GetService<IModelRuntimeInitializer>().Initialize(snapshotModel, designTime: true, validationLogger: null);
        return (initialized, context.GetService<IDesignTimeModel>().Model);
    }

    private static string[] RelationalIdentities(IRelationalModel model)
    {
        var identities = new List<string>();
        foreach (var table in model.Tables)
        {
            var name = (table.Schema ?? "<default>") + "." + table.Name;
            identities.Add("table:" + name);
            foreach (var column in table.Columns)
                identities.Add($"column:{name}.{column.Name}|{column.StoreType}|nullable={column.IsNullable}");
            foreach (var key in table.UniqueConstraints)
                identities.Add($"key:{name}.{key.Name}|primary={key.GetIsPrimaryKey()}|{string.Join(",", key.Columns.Select(column => column.Name))}");
            foreach (var index in table.Indexes)
                identities.Add($"index:{name}.{index.Name}|unique={index.IsUnique}|{string.Join(",", index.Columns.Select(column => column.Name))}");
            foreach (var foreignKey in table.ForeignKeyConstraints)
                identities.Add($"fk:{name}.{foreignKey.Name}|{string.Join(",", foreignKey.Columns.Select(column => column.Name))}|" +
                    $"{foreignKey.PrincipalTable.Schema ?? "<default>"}.{foreignKey.PrincipalTable.Name}|" +
                    $"{string.Join(",", foreignKey.PrincipalColumns.Select(column => column.Name))}|{foreignKey.OnDeleteAction}");
        }
        return identities.Order(StringComparer.Ordinal).ToArray();
    }
}
