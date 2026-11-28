using DRN.Framework.EntityFramework.Context.Identity;
using Sample.Domain.SampleIdentity.ProfilePictures;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace Sample.Infra.Databases.SampleIdentity;

[SampleIdentityContextNpgsqlDbContextOptions]
public class SampleIdentityContext : DrnContextIdentity<SampleIdentityContext, SampleUser>
{
    public SampleIdentityContext(DbContextOptions<SampleIdentityContext> options) : base(options)
    {
    }

    public SampleIdentityContext() : base(null)
    {
    }

    public DbSet<ProfilePicture> ProfilePictures { get; set; }
}
