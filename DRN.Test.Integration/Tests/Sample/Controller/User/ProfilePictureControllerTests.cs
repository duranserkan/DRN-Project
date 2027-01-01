using System.Diagnostics;
using System.Text.RegularExpressions;
using DRN.Framework.Utils.Validators;
using DRN.Test.Integration.Tests.Sample.Controller.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Hosting;
using QRCoder;
using Sample.Application.Services.SampleIdentity;
using Sample.Domain.SampleIdentity.ProfilePictures;
using SampleUser = Sample.Domain.SampleIdentity.Users.SampleUser;

namespace DRN.Test.Integration.Tests.Sample.Controller.User;

public partial class ProfilePictureControllerTests
{
    [GeneratedRegex("""<img\b[^>]*\balt="Current profile picture"[^>]*>""", RegexOptions.None, 1000)]
    private static partial Regex CurrentPicture();

    [Theory]
    [DataInline]
    public async Task Profile_Picture_Should_Return_Image_With_User_Id_And_Reject_No_User_Id_Route(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>();
        var currentUser = await AuthenticationHelper<SampleProgram>.AuthenticateClientAsync(client);
        using var scope = context.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var user = await userManager.FindByEmailAsync(currentUser.Email);
        user.Should().NotBeNull();

        var profilePicturePath = $"{Get.Endpoint.User.Profile.ProfilePicture.ControllerRoute}/{user.Id}";

        using var ownResponse = await client.GetAsync(profilePicturePath);
        AssertPrivateImage(ownResponse, "image/jpeg");

        var otherCredentials = CredentialsProvider.GenerateCredentials();
        var otherUser = new SampleUser
        {
            UserName = otherCredentials.EmailAddress,
            Email = otherCredentials.EmailAddress,
            EmailConfirmed = true
        };
        (await userManager.CreateAsync(otherUser)).Succeeded.Should().BeTrue();

        using var otherExistingResponse = await client.GetAsync($"{Get.Endpoint.User.Profile.ProfilePicture.ControllerRoute}/{otherUser.Id}");
        otherExistingResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var otherResponse = await client.GetAsync($"{Get.Endpoint.User.Profile.ProfilePicture.ControllerRoute}/other-account");
        otherResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var noUserIdResponse = await client.GetAsync(Get.Endpoint.User.Profile.ProfilePicture.ControllerRoute);
        noUserIdResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [DataInline]
    public async Task Profile_Upload_Should_Reject_Invalid_Content_And_Serve_The_Saved_Jpeg_And_Png(DrnTestContext context)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var app = await context.ApplicationContext.CreateApplicationAndBindDependenciesAsync<SampleProgram>();
        using var client = app.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = await PageTestHelper.CreateMfaUserAsync(users);
        await PageTestHelper.SignInWithRecoveryCodeAsync(client, users, account);
        var path = Get.Page.User.Profile.Picture;
        var form = RazorPageForm.ReadForm(await client.GetStringAsync(path, cancellationToken), "name=\"Input.ProfilePicture\"");
        form.Attributes.Contains("method=\"post\"", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        form.Attributes.Contains("enctype=\"multipart/form-data\"", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
        form.Attributes.Contains("hx-boost=\"false\"", StringComparison.Ordinal).Should().BeTrue();
        form.Body.Contains("accept=\"image/jpeg,image/png\"", StringComparison.Ordinal).Should().BeTrue();
        var token = RazorPageForm.ReadAntiforgeryToken(form.Body);

        var jpeg = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Data", "100.jpeg"), cancellationToken);
        // A JPEG comment survives marker checks and trimming at EOI, but must not reach storage.
        byte[] commented = [0xFF, 0xD8, 0xFF, 0xFE, 0, 9, .. "private"u8, .. jpeg.AsSpan(2)];
        var original = await SaveAndReadAsync("portrait.jpg", commented, "image/jpeg");
        original.Version.Should().Be(1);
        original.ImageData.AsSpan().IndexOf("private"u8).Should().Be(-1);
        var originalSource = $"src=\"{PictureRoute(original)}\"";

        await AssertFieldErrorAsync(null, [], "Choose a profile picture.");
        await AssertFieldErrorAsync("portrait.png", [], "Choose a non-empty file.");
        await AssertFieldErrorAsync("portrait.jpg", new byte[100 * 1024 + 1], "Choose a file no larger than 100 KiB.");
        await AssertFieldErrorAsync("portrait.gif", jpeg, "Choose a file with an allowed extension (.jpg, .jpeg, .png).");
        await AssertFieldErrorAsync("portrait.png", [0x01], "Choose a valid JPEG or PNG image.");
        var png = PngByteQRCodeHelper.GetQRCode("profile", QRCodeGenerator.ECCLevel.Q, 2, true);
        using var extra = await UploadAsync("portrait.png", png, extraSection: true);
        extra.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var retained = await ReadPictureAsync();
        retained.Version.Should().Be(original.Version);
        retained.ImageData.Should().Equal(original.ImageData);
        var replacement = await SaveAndReadAsync("portrait.png", png, "image/png");
        replacement.Version.Should().Be((byte)(original.Version + 1));

        string PictureRoute(ProfilePicture picture) =>
            $"{Get.Endpoint.User.Profile.ProfilePicture.ControllerRoute}/{account.User.Id}?v={picture.Version}";

        async Task<HttpResponseMessage> UploadAsync(string? fileName, byte[] bytes, bool extraSection = false)
        {
            using var body = new MultipartFormDataContent
            {
                { new StringContent(token), "__RequestVerificationToken" }
            };
            if (fileName != null)
                body.Add(new ByteArrayContent(bytes), "Input.ProfilePicture", fileName);
            if (extraSection)
                body.Add(new StringContent("extra"), "unexpected");
            return await client.PostAsync(path, body, cancellationToken);
        }

        async Task AssertFieldErrorAsync(string? fileName, byte[] bytes, string expected)
        {
            using var rejected = await UploadAsync(fileName, bytes);
            rejected.StatusCode.Should().Be(HttpStatusCode.OK);
            var html = await rejected.Content.ReadAsStringAsync(cancellationToken);
            CurrentPicture().Matches(html).Single().Value.Contains(originalSource, StringComparison.Ordinal).Should().BeTrue();
            var rejectedForm = RazorPageForm.ReadForm(html, "name=\"Input.ProfilePicture\"").Body;
            rejectedForm.Contains("aria-invalid=\"true\"", StringComparison.Ordinal).Should().BeTrue();
            rejectedForm.Contains("aria-describedby=\"picture-note picture-error\"", StringComparison.Ordinal).Should().BeTrue();
            rejectedForm.Contains(expected, StringComparison.Ordinal).Should().BeTrue();
        }

        async Task<ProfilePicture> ReadPictureAsync()
        {
            using var verify = app.Services.CreateScope();
            var repository = verify.ServiceProvider.GetRequiredService<IProfilePictureRepository>();
            var picture = await repository.GetProfilePictureAsync(account.User.Id);
            Assert.NotNull(picture);
            return picture;
        }

        async Task<ProfilePicture> SaveAndReadAsync(string fileName, byte[] bytes, string contentType)
        {
            using var saved = await UploadAsync(fileName, bytes);
            saved.StatusCode.Should().Be(HttpStatusCode.SeeOther);
            saved.Headers.Location!.OriginalString.Should().Be(path);

            var picture = await ReadPictureAsync();
            picture.ImageData.Should().NotEqual(bytes);
            var route = PictureRoute(picture);
            var html = await client.GetStringAsync(path, cancellationToken);
            // Saving refreshes the sign-in cookie. Use the form from the redirected page for subsequent submissions.
            token = RazorPageForm.ReadAntiforgeryToken(RazorPageForm.ReadForm(html, "name=\"Input.ProfilePicture\"").Body);
            CurrentPicture().Matches(html).Single().Value.Contains($"src=\"{route}\"", StringComparison.Ordinal).Should().BeTrue();
            using var response = await client.GetAsync(route, cancellationToken);
            AssertPrivateImage(response, contentType);
            (await response.Content.ReadAsByteArrayAsync(cancellationToken)).Should().Equal(picture.ImageData);
            return picture;
        }
    }

    [Theory]
    [DataInline]
    public async Task Picture_Post_Should_Reject_Excess_Work_Before_Reading_The_Form_And_Release_The_Permit(DrnTestContext context)
    {
        context.AddToConfiguration("DrnAppFeatures:DrnRateLimit:Disabled", "false");
        context.AddToConfiguration("ProfilePicture:MaxConcurrentUploads", "1");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<ImageUploadStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = Substitute.For<IProfilePictureService>();
        service.CreateProfilePictureAsync(Arg.Any<SampleUser>(), Arg.Any<Stream>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                entered.TrySetResult();
                return release.Task;
            });

        var app = context.ApplicationContext.CreateApplication<SampleProgram>(builder => builder.ConfigureServices(services =>
            services.Replace(ServiceDescriptor.Singleton(service))));
        await context.ContainerContext.BindExternalDependenciesAsync();
        using var client = app.CreateClient(new() { AllowAutoRedirect = false });
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
        var account = await PageTestHelper.CreateMfaUserAsync(users);
        await PageTestHelper.SignInWithRecoveryCodeAsync(client, users, account);
        var path = Get.Page.User.Profile.Picture;
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, path);
        using var body = new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" },
            { new ByteArrayContent([1]), "Input.ProfilePicture", "portrait.jpg" }
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var upload = client.PostAsync(path, body, deadline.Token);
        try
        {
            await entered.Task.WaitAsync(deadline.Token);
            // This request has no antiforgery token. A full limiter must reject it before MVC.
            using var busy = await client.PostAsync(path, null, deadline.Token);
            busy.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        }
        finally
        {
            release.TrySetResult(ImageUploadStatus.InvalidImage);
            using var completed = await upload;
            completed.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var retry = await client.PostAsync(path, null, deadline.Token);
        retry.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [DataInline]
    public async Task Paced_Upload_Should_Lose_Its_Permit_At_The_Form_Deadline_On_Kestrel(DrnTestContext context)
    {
        context.AddToConfiguration("DrnAppFeatures:DrnRateLimit:Disabled", "false");
        context.AddToConfiguration("ProfilePicture:MaxConcurrentUploads", "1");
        using var client = await CreateKestrelClientAsync(context);
        var path = Get.Page.User.Profile.Picture;
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, path);
        using var guard = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        guard.CancelAfter(TimeSpan.FromSeconds(15));
        var picture = new PacedPictureContent(guard.Token);
        using var body = new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" },
            { picture, "Input.ProfilePicture", "portrait.jpg" }
        };
        client.DefaultRequestHeaders.ExpectContinue = true;
        var elapsed = Stopwatch.StartNew();
        var upload = client.PostAsync(path, body, guard.Token);
        await picture.Started.Task.WaitAsync(guard.Token);
        using var busy = await client.PostAsync(path, null, guard.Token);
        busy.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        try
        {
            using var response = await upload;
            response.StatusCode.Should().Be(HttpStatusCode.RequestTimeout);
        }
        catch (HttpRequestException)
        {
            // Kestrel can reset the connection before an HTTP response reaches the client.
        }
        guard.IsCancellationRequested.Should().BeFalse();
        elapsed.Elapsed.Should().BeCloseTo(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2));

        // The transport can close just before rate limiting middleware disposes the lease.
        using var poll = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        while (await poll.WaitForNextTickAsync(guard.Token))
        {
            using var retry = await client.PostAsync(path, null, guard.Token);
            if (retry.StatusCode == HttpStatusCode.TooManyRequests) continue;
            retry.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            break;
        }
    }

    private sealed class PacedPictureContent(CancellationToken cancellationToken) : HttpContent
    {
        // Stay above Kestrel's minimum data rate but take 16 seconds to send a legal-sized file.
        private const int Length = 64 * 1024;
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override bool TryComputeLength(out long length)
        {
            length = Length;
            return true;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var chunk = new byte[1024];
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            for (var sent = 0; sent < Length; sent += chunk.Length)
            {
                await timer.WaitForNextTickAsync(cancellationToken);
                await stream.WriteAsync(chunk, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                Started.TrySetResult();
            }
        }
    }

    private static async Task<HttpClient> CreateKestrelClientAsync(DrnTestContext context)
    {
        context.AddToConfiguration("Environment", Environments.Development);
        context.AddToConfiguration("Kestrel:Endpoints:All:Url", "http://127.0.0.1:0");
        var app = context.ApplicationContext.CreateApplication<SampleProgram>();
        app.UseKestrel(0);
        await context.ContainerContext.BindExternalDependenciesAsync();
        app.StartServer();
        app.ClientOptions.BaseAddress.IsLoopback.Should().BeTrue();
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        {
            BaseAddress = app.ClientOptions.BaseAddress
        };
        try
        {
            using var scope = app.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<SampleUser>>();
            var account = await PageTestHelper.CreateMfaUserAsync(users);
            await PageTestHelper.SignInWithRecoveryCodeAsync(client, users, account);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    [Theory]
    [DataInline]
    public async Task Profile_Upload_Should_Enforce_The_Whole_Multipart_Request_Limit_On_Kestrel(DrnTestContext context)
    {
        const int limit = 110 * 1024;
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = await CreateKestrelClientAsync(context);
        var path = Get.Page.User.Profile.Picture;
        var token = await PageTestHelper.GetAntiforgeryTokenAsync(client, path);
        client.DefaultRequestHeaders.ExpectContinue = true;

        // Keep both file sections below the multipart section limit. Only the aggregate request crosses it.
        using var empty = Body(0);
        var overhead = checked((int)empty.Headers.ContentLength!.Value);
        using var exact = Body(limit - overhead);
        exact.Headers.ContentLength.Should().Be(limit);
        using var allowed = await client.PostAsync(path, exact, cancellationToken);
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await allowed.Content.ReadAsStringAsync(cancellationToken);
        html.Contains("Choose a file no larger than 100 KiB.", StringComparison.Ordinal).Should().BeTrue();

        using var over = Body(limit + 1 - overhead);
        over.Headers.ContentLength.Should().Be(limit + 1);
        using var denied = await client.PostAsync(path, over, cancellationToken);
        // Antiforgery may translate the request-body read failure into HTTP 400.
        denied.StatusCode.Should().BeOneOf(HttpStatusCode.RequestEntityTooLarge, HttpStatusCode.BadRequest);

        MultipartFormDataContent Body(int length) => new("profile-upload-boundary")
        {
            { new StringContent(token), "__RequestVerificationToken" },
            { new ByteArrayContent(new byte[length]), "Input.ProfilePicture", "portrait.jpg" }
        };
    }

    private static void AssertPrivateImage(HttpResponseMessage response, string contentType)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be(contentType);
        response.Headers.CacheControl.Should().NotBeNull();
        response.Headers.CacheControl!.Private.Should().BeTrue();
        response.Headers.CacheControl.NoCache.Should().BeFalse();
        response.Headers.CacheControl.NoStore.Should().BeFalse();
        response.Headers.CacheControl.MustRevalidate.Should().BeTrue();
        response.Headers.CacheControl.MaxAge.Should().Be(TimeSpan.FromDays(30));
        response.Content.Headers.Expires.Should().BeNull();
        response.Headers.Vary.Should().Contain(["Cookie", "Authorization"]);
    }
}
