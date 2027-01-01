using System.Net.Mime;
using DRN.Framework.Utils.Validators;
using Sample.Domain.SampleIdentity.ProfilePictures;

namespace Sample.Hosted.Controllers.User.Profile;

[ApiController]
[Route(Helpers.Get.Route.User)]
[Authorize]
public class ProfilePictureController(IProfilePictureRepository ppRepository, IWebHostEnvironment hostingEnvironment) : ControllerBase
{
    [HttpGet("{userId:required}")]
    [Produces(MediaTypeNames.Image.Jpeg, MediaTypeNames.Image.Png)]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(string userId)
    {
        if (ScopeContext.UserId is not { Length: > 0 } accountId || userId != accountId)
            return NotFound();

        var picture = await ppRepository.GetProfilePictureAsync(userId);
        FileResult image;
        if (picture == null)
        {
            var path = Path.Combine(hostingEnvironment.WebRootPath, "images", "mountain.jpg");
            image = File(System.IO.File.OpenRead(path), MediaTypeNames.Image.Jpeg);
        }
        else
        {
            var contentType = ImageUploadProcessor.GetContentType(picture.ImageData);
            if (contentType == null)
                return NotFound();

            image = File(picture.ImageData, contentType);
        }

        Response.Headers.CacheControl = "private, max-age=2592000, must-revalidate";
        Response.Headers.AppendCommaSeparatedValues("Vary", "Cookie", "Authorization");

        return image;
    }
}
