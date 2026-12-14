using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;
using Sample.Domain.SampleIdentity.ProfilePictures;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using Sample.Infra;
using Sample.Infra.Databases.SampleIdentity;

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

        await context.ContainerContext.Postgres.Isolated.ApplyMigrationsAsync();

        var identityContext = context.GetRequiredService<SampleIdentityContext>();
        var user = new SampleUser
        {
            Id = Guid.NewGuid().ToString("N"),
            UserName = "testuser@example.com",
            Email = "testuser@example.com"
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
}
