using System.ComponentModel.DataAnnotations;
using DRN.Framework.Hosting.Validation;
using DRN.Framework.Utils.Validators;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Filters;
using Sample.Application.Services.SampleIdentity;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;
using ValidationException = DRN.Framework.SharedKernel.ValidationException;

namespace Sample.Hosted.Pages.User.Profile;

[Authorize]
[RequestSizeLimit(RequestSizeLimit)]
// Limit buffering before model binding to the file and antiforgery token.
[RequestFormLimits(ValueCountLimit = 2, MultipartBodyLengthLimit = RequestSizeLimit)]
[ProfilePictureFormDeadline]
public class ProfilePictureModel(
    IProfilePictureService service,
    UserManager<SampleUser> userManager,
    SignInManager<SampleUser> signInManager) : PageModel
{
    private const long RequestSizeLimit = ProfilePicturePolicy.MaxFileSize + 10 * 1024;

    [BindProperty(Name = nameof(Input))]
    public ProfilePictureInput Input { get; set; } = new();

    public void OnGet()
    {
        // Intentionally empty: GET request initializes profile picture upload form.
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid || Input.ProfilePicture == null)
            return Page();

        var user = await userManager.GetUserAsync(User);
        if (user == null)
            ScopeContext.Problem.NotFound("User not found");

        ImageUploadStatus status;
        try
        {
            await using var stream = Input.ProfilePicture.OpenReadStream();
            status = await service.CreateProfilePictureAsync(user, stream, HttpContext.RequestAborted);
        }
        catch (ValidationException)
        {
            ModelState.AddModelError(string.Empty, "We couldn't save your profile picture. Please try again.");
            return Page();
        }

        if (status == ImageUploadStatus.ProcessingFailed)
        {
            ScopeContext.Log?.AddWarning("Profile picture processing failed.");
            ModelState.AddModelError(string.Empty, "We couldn't process your profile picture. Please try again.");
            return Page();
        }

        if (status != ImageUploadStatus.Success)
        {
            var message = status switch
            {
                ImageUploadStatus.TooLarge =>
                    $"Choose a smaller picture. The saved image must fit within {ProfilePicturePolicy.MaxFileSize / 1024} KiB.",
                ImageUploadStatus.DimensionsExceeded =>
                    $"Resize to at most {ProfilePicturePolicy.MaxDimension} pixels per side. For a large PNG, try 8 bits per channel.",
                ImageUploadStatus.UnsupportedPng => "Export a still PNG without metadata or choose a JPEG.",
                _ => "Choose a valid JPEG or PNG image."
            };
            ModelState.AddModelError($"{nameof(Input)}.{nameof(Input.ProfilePicture)}", message);
            return Page();
        }

        // Sign in the user to update the claims
        await signInManager.RefreshSignInAsync(user);

        TempData[Get.TempDataKeys.StatusMessage] = "Your profile picture has been updated";

        return RedirectToPage(Get.Page.User.Profile.Picture);
    }
}

[AttributeUsage(AttributeTargets.Class)]
internal sealed class ProfilePictureFormDeadlineAttribute : Attribute, IAsyncAuthorizationFilter, IOrderedFilter
{
    // Apply the size and form limits (900) before the first read. Antiforgery (1000) reuses the parsed form.
    public int Order => 950;

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var request = context.HttpContext.Request;
        if (!HttpMethods.IsPost(request.Method) || !request.HasFormContentType)
            return;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.HttpContext.RequestAborted);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await request.ReadFormAsync(deadline.Token);
        }
        catch (Exception exception) when (deadline.IsCancellationRequested &&
                                          exception is OperationCanceledException or IOException)
        {
            // FormFeature normally aborts the connection on cancellation.
            context.Result = new StatusCodeResult(StatusCodes.Status408RequestTimeout);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            context.Result = new BadRequestResult();
        }
    }
}

public class ProfilePictureInput
{
    [Required(ErrorMessage = "Choose a profile picture.")]
    [FileUpload(ProfilePicturePolicy.MaxFileSize, ".jpg", ".jpeg", ".png")]
    [Display(Name = "Profile Picture")]
    [DataType(DataType.Upload)]
    public IFormFile? ProfilePicture { get; init; }
}
