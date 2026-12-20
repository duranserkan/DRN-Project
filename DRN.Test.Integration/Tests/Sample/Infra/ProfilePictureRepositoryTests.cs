using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Domain.SampleIdentity.ProfilePictures;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using Sample.Infra;
using Sample.Infra.Databases.SampleIdentity;
using Sample.Infra.Databases.SampleIdentity.Repositories;

namespace DRN.Test.Integration.Tests.Sample.Infra;

public class ProfilePictureRepositoryTests
{
    [Theory]
    [DataInline(false)]
    [DataInline(true)]
    public async Task UpdateProfilePictureAsync_Should_Roll_Back_And_Detach_The_Picture_When_Claim_Update_Fails(
        DrnTestContext context, bool replacing)
    {
        context.ServiceCollection.AddSampleInfraServices();
        var mockClaimRepo = Substitute.For<IUserClaimRepository>();
        mockClaimRepo.UpdateProfilePictureVersionClaimAsync(Arg.Any<SampleUser>(), Arg.Any<byte>())
            .Returns(IdentityResult.Failed(new IdentityError
            {
                Code = "ClaimUpdateError",
                Description = "Custom claim update failed"
            }));
        context.ServiceCollection.AddScoped(_ => mockClaimRepo);

        await context.ContainerContext.Postgres.Shared.ApplyMigrationsAsync(nameof(SampleIdentityContext));

        var identityContext = context.GetRequiredService<SampleIdentityContext>();
        var email = CredentialsProvider.GenerateCredentials().EmailAddress;
        var user = new SampleUser
        {
            Id = Guid.NewGuid().ToString("N"),
            UserName = email,
            Email = email
        };
        identityContext.Users.Add(user);
        if (replacing) identityContext.ProfilePictures.Add(new ProfilePicture(user, [1, 2, 3]));
        await identityContext.SaveChangesAsync();

        var repository = context.GetRequiredService<IProfilePictureRepository>();
        var picture = new ProfilePicture(user, [0xFF, 0xD8, 0xFF, 0xD9]);

        var act = async () => await repository.UpdateProfilePictureAsync(picture, user);

        var ex = await act.Should().ThrowAsync<ValidationException>();
        ex.WithMessage("*Custom claim update failed*");

        identityContext.ChangeTracker.Entries<ProfilePicture>().Should().BeEmpty();
        var savedPicture = await repository.GetProfilePictureAsync(user.Id);
        if (replacing)
        {
            savedPicture.Should().NotBeNull();
            savedPicture!.ImageData.Should().Equal(1, 2, 3);
            savedPicture.Version.Should().Be(1);
        }
        else savedPicture.Should().BeNull();
    }

    [Fact]
    public async Task UpdateProfilePictureAsync_Should_Reject_Mismatched_Or_Invalid_User_Before_Touching_Store()
    {
        await using var identityContext = new SampleIdentityContext();
        var claimRepository = Substitute.For<IUserClaimRepository>();
        var repository = new ProfilePictureRepository(identityContext, claimRepository);
        var owner = new SampleUser { Id = Guid.NewGuid().ToString("N") };
        var other = new SampleUser { Id = Guid.NewGuid().ToString("N") };
        var emptyUser = new SampleUser { Id = string.Empty };
        var picture = new ProfilePicture(owner, [0xFF, 0xD8, 0xFF, 0xD9]);
        var emptyPicture = new ProfilePicture(emptyUser, [0xFF, 0xD8, 0xFF, 0xD9]);

        var mismatch = async () => await repository.UpdateProfilePictureAsync(picture, other);
        var blankId = async () => await repository.UpdateProfilePictureAsync(emptyPicture, emptyUser);

        await mismatch.Should().ThrowAsync<ArgumentException>().WithParameterName("picture");
        await blankId.Should().ThrowAsync<ArgumentException>().WithParameterName("user");
        await claimRepository.DidNotReceiveWithAnyArgs().UpdateProfilePictureVersionClaimAsync(default!, default);
    }
}
