using DRN.Framework.SharedKernel.Attributes;
using DRN.Framework.Utils.DependencyInjection.Attributes;
using Microsoft.AspNetCore.Identity;
using Sample.Domain.SampleIdentity.Users;

namespace Sample.Infra.Databases.SampleIdentity.Repositories;

[Scoped<IUserProfileRepository>]
public class UserProfileRepository(UserManager<SampleUser> userManager, IUserClaimRepository userClaimRepository, SampleIdentityContext context)
    : IUserProfileRepository
{
    public async Task<UserProfileEditResult> UpdateUserProfileAsync(UserProfileModel model, SampleUser user, CancellationToken cancellationToken = default)
    {
        var normalizedPhone = string.IsNullOrEmpty(model.PhoneNumber) ? null : model.PhoneNumber;

        var phoneChanged = false;
        var result = await context.UpdateUserAsync(user, UserUpdate.Profile, async () =>
        {
            // Read the persisted phone and stamp under the same row lock, even when the user is already tracked.
            var persisted = await context.Users
                .FromSql($"SELECT * FROM sample_identity_context.users WHERE id = {user.Id} FOR NO KEY UPDATE")
                .Select(candidate => new PersistedPhoneState(candidate.PhoneNumber, candidate.ConcurrencyStamp))
                .SingleOrDefaultAsync(cancellationToken);

            if (persisted == null || persisted.ConcurrencyStamp != user.ConcurrencyStamp)
                return IdentityResult.Failed(userManager.ErrorDescriber.ConcurrencyFailure());

            phoneChanged = persisted.PhoneNumber != normalizedPhone;
            if (phoneChanged)
            {
                // SetPhoneNumberAsync clears confirmation, which would prevent the next sign-in.
                if (userManager.Options.SignIn.RequireConfirmedPhoneNumber)
                    return IdentityResult.Failed(new IdentityError
                    {
                        Code = "PhoneChangeRequiresVerification",
                        Description = "You cannot change or remove your phone number here because sign-in requires a confirmed number."
                    });

                var phone = await userManager.SetPhoneNumberAsync(user, normalizedPhone);
                if (!phone.Succeeded) return phone;
            }
            return await userClaimRepository.UpdateSlimUiClaimAsync(user, model.SlimUI);
        }, cancellationToken);
        return new UserProfileEditResult(result, user) { RequiresNewSignIn = result.Succeeded && phoneChanged };
    }

    private sealed record PersistedPhoneState([property: Personal] string? PhoneNumber, string? ConcurrencyStamp);
}
