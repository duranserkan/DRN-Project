using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;

namespace DRN.Test.Integration.Tests.Browser;

public class BrowserInventoryTests
{
    [Theory]
    [DataInline(null, "SystemAdmin", null, "roles:SystemAdmin")]
    [DataInline("Review", null, null, "Review")]
    [DataInline("Review", "SystemAdmin", null, "Review|roles:SystemAdmin")]
    [DataInline("Review", "SystemAdmin", "Identity.Application", "Review|roles:SystemAdmin|schemes:Identity.Application")]
    [DataInline("Review", "SystemAdmin", "Identity.Bearer", "Review|roles:SystemAdmin|schemes:Identity.Bearer")]
    [DataInline(null, null, "Identity.Bearer", "default|schemes:Identity.Bearer")]
    public void Access_Should_Keep_Each_Authorization_Field(string? policy, string? roles, string? schemes, string expected)
    {
        var attribute = new AuthorizeAttribute { Policy = policy, Roles = roles, AuthenticationSchemes = schemes };
        var metadata = new EndpointMetadataCollection(attribute);
        BrowserInventory.Access(metadata, new AuthorizationOptions()).Should().Be(expected);
    }

    [Fact]
    public void Access_Should_Distinguish_Policy_Names_From_Labels_And_Separate_Attributes()
    {
        var metadata = new EndpointMetadataCollection(new AuthorizeAttribute("anonymous"),
            new AuthorizeAttribute("Review+Audit"), new AuthorizeAttribute { Roles = "SystemAdmin" });
        BrowserInventory.Access(metadata, new AuthorizationOptions()).Should().Be("policy:anonymous+Review%2BAudit+roles:SystemAdmin");
    }
}
