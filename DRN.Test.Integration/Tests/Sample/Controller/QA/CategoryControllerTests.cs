using System.Net.Http.Json;
using System.Text.Json;
using DRN.Framework.SharedKernel.Domain.Pagination;
using DRN.Framework.Utils.Data.Serialization;
using DRN.Framework.Utils.Ids;
using DRN.Test.Integration.Tests.Sample.Controller.Helpers;
using DRN.Test.Integration.Tests.Sample.Pages.Helpers;
using Flurl;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Sample.Application.Services.QA;
using Sample.Contract.QA.Category;
using Sample.Domain.QA.Category;
using Sample.Domain.QA.Tag;
using Sample.Hosted.Controllers.QA;
using Sample.Infra.Databases.QA;
using Swashbuckle.AspNetCore.Swagger;

namespace DRN.Test.Integration.Tests.Sample.Controller.QA;

public class CategoryControllerTests
{
    private static readonly string[] CategoryResponseProperties = ["id", "createdAt", "modifiedAt", "name"];

    [Theory]
    [DataInline("")]
    [DataInline("/gateway")]
    public async Task Category_Should_Expose_Creation_Problem_And_Bounded_Pagination_Contracts(
        DrnTestContext context, string pathBase)
    {
        context.AddToConfiguration("DrnAppFeatures:DrnRateLimit:Disabled", "true");
        var application = context.ApplicationContext.CreateApplicationCore<SampleProgram>(
            TestContext.Current.TestOutputHelper, builder => builder.ConfigureServices(services =>
                services.AddSingleton<IStartupFilter>(new PathBaseStartupFilter(pathBase))));
        await context.ContainerContext.BindExternalDependenciesAsync();
        application.Server.PreserveExecutionContext = true;
        using var client = application.CreateClient(new() { AllowAutoRedirect = false });
        var policies = application.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = await policies.GetPolicyAsync(Get.Policy.QaApi);
        policy.Should().NotBeNull();
        policy.AuthenticationSchemes.Should().Equal(IdentityConstants.BearerScheme);

        var collectionPath = pathBase + "/" + Get.Endpoint.QA.Category.PaginateAsync.Path().TrimStart('/');
        collectionPath.Should().Be(pathBase + "/Api/QA/Category");
        var document = application.Services.GetRequiredService<ISwaggerProvider>().GetSwagger("v1");
        var parameters = document.Paths["/Api/QA/Category"].Operations![HttpMethod.Get].Parameters!;
        parameters.Select(p => p.Name).Should().Contain(["PageSize.Size", "PageCursor.LastId"]);
        parameters.Should().NotContain(p => p.Name != null && p.Name.StartsWith("Total."));
        parameters.Where(p => p.In == Microsoft.OpenApi.ParameterLocation.Query).Should().OnlyContain(p => !p.Required);
        foreach (var name in new[] { "PageCursor.FirstId", "PageCursor.LastId" })
            parameters.Single(p => p.Name == name).Description.Should().Contain("PageCursor.PageNumber exceeds 1")
                .And.Contain("PageCursor.LastId is a nonzero UUID").And.Contain("both IDs are required");

        var tagQuery = document.Paths["/Api/QA/Tag"].Operations![HttpMethod.Get];
        var tagParameters = tagQuery.Parameters!;
        tagParameters.Select(parameter => parameter.Name).Should().Contain(["PageSize.Size", "PageCursor.FirstId", "PageCursor.LastId"]);
        tagParameters.Should().NotContain(parameter => parameter.Name != null &&
            (parameter.Name.Contains("Request.Total.") || parameter.Name.EndsWith("CountSpecified") ||
             parameter.Name.EndsWith("IsFirstRequest") || parameter.Name.EndsWith("PageDifference")));
        foreach (var name in new[] { "PageSize.Size", "PageCursor.FirstId", "PageCursor.LastId" })
            tagParameters.Single(parameter => parameter.Name == name).Required.Should().BeFalse();
        var tagBody = document.Paths["/Api/QA/Tag/Paginate"].Operations![HttpMethod.Post];
        document.Paths["/Api/QA/Tag/Paginate"].Operations.Should().ContainKey(HttpMethod.Get);
        tagBody.RequestBody!.Content.Should().ContainKey("application/json");
        document.Components!.Schemas![nameof(PageCursor)].Required.Should().Contain(["pageNumber", "firstId", "lastId", "sortDirection"]);
        document.Paths["/Api/QA/Category/{id}"].Operations.Should().NotContainKey(HttpMethod.Delete);
        foreach (var controller in new[] { "Tag", "Category" })
            foreach (var action in new[] { "Lookup", "Any", "Count" })
                document.Paths.Should().NotContainKey($"/Api/QA/{controller}/{action}");
        foreach (var operation in new[] { tagQuery, tagBody })
        {
            operation.Responses!["200"].Content.Should().ContainKey("application/json");
            operation.Responses["400"].Content.Should().ContainKey("application/problem+json");
        }
        using var unauthorized = await client.GetAsync(collectionPath);
        unauthorized.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var createPath = pathBase + "/" + Get.Endpoint.QA.Category.PostAsync.Path().TrimStart('/');
        var request = new CategoryPostRequest { Name = $"Category {Guid.NewGuid():N}" };
        using var browser = application.CreateClient(new() { AllowAutoRedirect = false });
        await AuthenticationHelper.SignInWithSampleCookieAsync(browser, application.Services, pathBase);
        using var cookieRead = await browser.GetAsync(collectionPath);
        cookieRead.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var cookieWrite = await browser.PostAsJsonAsync(createPath, request);
        cookieWrite.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var scope = application.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<QAContext>();
        (await database.Categories.AnyAsync(category => category.Name == request.Name)).Should().BeFalse();

        await AuthenticationHelper<SampleProgram>.AuthenticateClientAsync(client);
        using var unknownFieldContent = new StringContent("""{"name":"Rejected category","isApproved":true}""",
            System.Text.Encoding.UTF8, "application/json");
        using var rejectedUnknown = await client.PostAsync(createPath, unknownFieldContent);
        rejectedUnknown.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var created = await client.PostAsJsonAsync(createPath, request);
        var createdRaw = await created.Content.ReadAsStringAsync();
        created.StatusCode.Should().Be(HttpStatusCode.Created, "response body: {0}", createdRaw);
        using (var createdDoc = JsonDocument.Parse(createdRaw))
        {
            createdDoc.RootElement.EnumerateObject().Select(property => property.Name)
                .Should().BeEquivalentTo(CategoryResponseProperties);
        }
        var expected = JsonSerializer.Deserialize<CategoryResponse>(createdRaw, DRN.Framework.SharedKernel.Json.JsonConventions.DefaultOptions);
        expected.Should().NotBeNull();
        expected.Id.Should().NotBeEmpty();
        created.Headers.Location.Should().BeNull();
        var location = pathBase + "/" + Get.Endpoint.QA.Category.GetAsync.Path(expected.Id).TrimStart('/');
        var actual = await client.GetFromJsonAsync<CategoryResponse>(location);
        actual.Should().BeEquivalentTo(expected);
        using var disabledDelete = await client.DeleteAsync(location);
        disabledDelete.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);

        var entityIds = scope.ServiceProvider.GetRequiredService<ISourceKnownEntityIdUtils>();
        var categoryId = entityIds.Parse(expected.Id);
        var wrongTypeId = entityIds.Generate<TagEntity>(categoryId.Source.Id).EntityId;
        var absentId = entityIds.Generate<CategoryEntity>().EntityId;
        foreach (var missingId in new[] { Guid.NewGuid(), absentId, wrongTypeId })
        {
            var missingPath = pathBase + "/" + Get.Endpoint.QA.Category.GetAsync.Path(missingId).TrimStart('/');
            using var missing = await client.GetAsync(missingPath);
            var expectedStatus = missingId == absentId ? HttpStatusCode.NotFound : HttpStatusCode.BadRequest;
            missing.StatusCode.Should().Be(expectedStatus);
            missing.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            using var problem = JsonDocument.Parse(await missing.Content.ReadAsStringAsync());
            problem.RootElement.GetProperty("type").GetString().Should().Be(
                Microsoft.AspNetCore.Http.TypedResults.Problem(statusCode: (int)expectedStatus).ProblemDetails.Type);
            problem.RootElement.GetProperty("status").GetInt32().Should().Be((int)expectedStatus);
            problem.RootElement.GetProperty("requestId").GetString().Should().NotBeNullOrWhiteSpace();
            problem.RootElement.TryGetProperty("stackTrace", out _).Should().BeFalse();
        }

        // Leave more than a full page after the first bounded request to exercise the cursor ceiling too.
        database.Categories.AddRange(Enumerable.Range(0, 201).Select(i => new CategoryEntity($"Pagination category {i}")));
        await database.SaveChangesAsync();

        var first = await client.GetFromJsonAsync<PaginationResultModel<CategoryResponse>>(collectionPath);
        first.Should().NotBeNull();
        first.Items.Should().HaveCount(10);
        first.Info.Request.PageSize.MaxSize.Should().Be(100);
        first.Info.Request.UpdateTotalCount.Should().BeFalse();
        first.Info.Total.Count.Should().Be(-1);

        var minimumUrl = collectionPath.AppendQueryParam("request.PageSize.Size", value: "0");
        minimumUrl.Query.Should().Be("request.PageSize.Size=0");
        using var minimumResponse = await client.GetAsync(minimumUrl);
        var minimumBody = await minimumResponse.Content.ReadAsStringAsync();
        minimumResponse.StatusCode.Should().Be(HttpStatusCode.OK, "response body: {0}", minimumBody);
        var minimum = await minimumResponse.Content.ReadFromJsonAsync<PaginationResultModel<CategoryResponse>>();
        minimum.Should().NotBeNull();
        minimum.Items.Should().HaveCount(1);
        minimum.Info.Request.PageSize.Size.Should().Be(1);

        var nextRequest = first.Info.Request.GetNextPage(first.Info.FirstId, first.Info.LastId);
        var nextUrl = collectionPath.AppendQueryParam(nextRequest.Serialize(SerializationMethod.QueryString));
        var second = await client.GetFromJsonAsync<PaginationResultModel<CategoryResponse>>(nextUrl);
        second.Should().NotBeNull();
        second.Items.Should().HaveCount(10);
        second.Info.Request.PageNumber.Should().Be(2);
        second.Items.Select(item => item.Id).Intersect(first.Items.Select(item => item.Id)).Should().BeEmpty();

        var oversized = new PaginationRequest(1, new PageSize(1000, 1000), updateTotalCount: true);
        var oversizedUrl = collectionPath.AppendQueryParam(oversized.Serialize(SerializationMethod.QueryString));
        var bounded = await client.GetFromJsonAsync<PaginationResultModel<CategoryResponse>>(oversizedUrl);
        bounded.Should().NotBeNull();
        bounded.Items.Should().HaveCount(100);
        bounded.Info.Request.PageSize.Size.Should().Be(100);
        bounded.Info.Request.PageSize.MaxSize.Should().Be(100);
        bounded.Info.Total.Count.Should().BeGreaterThanOrEqualTo(202);

        var nextOversized = bounded.Info.Request.GetNextPage(bounded.Info.FirstId, bounded.Info.LastId);
        nextOversized = new PaginationRequest(nextOversized.PageNumber, new PageSize(1000, 1000), nextOversized.PageCursor);
        var cursorUrl = collectionPath.AppendQueryParam(nextOversized.Serialize(SerializationMethod.QueryString));
        var cursorPage = await client.GetFromJsonAsync<PaginationResultModel<CategoryResponse>>(cursorUrl);
        cursorPage.Should().NotBeNull();
        cursorPage.Items.Should().HaveCount(100);
        cursorPage.Info.Request.PageSize.MaxSize.Should().Be(100);
        cursorPage.Items.Select(item => item.Id).Intersect(bounded.Items.Select(item => item.Id)).Should().BeEmpty();

        var optionsPath = pathBase + "/" + Get.Endpoint.QA.Category.PaginateWithOptionsAsync.Path().TrimStart('/');
        var optionsPage = await client.GetFromJsonAsync<PaginationResultModel<CategoryResponse>>(
            optionsPath.AppendQueryParam("pageSize", 1000).AppendQueryParam("maxSize", 1000));
        optionsPage.Should().NotBeNull();
        optionsPage.Items.Should().HaveCount(100);
        var bodyPath = pathBase + "/" + Get.Endpoint.QA.Category.PaginateWithBodyAsync.Path().TrimStart('/');
        using var refreshResponse = await client.PostAsJsonAsync(bodyPath, first.Info.RequestRefresh());
        refreshResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var refreshed = await refreshResponse.Content.ReadFromJsonAsync<PaginationResultModel<CategoryResponse>>();
        refreshed.Should().NotBeNull();
        refreshed.Items.Select(item => item.Id).Should().Equal(first.Items.Select(item => item.Id));
        refreshed.Info.HasNext.Should().BeTrue();
    }

    [Theory]
    [DataInline]
    public async Task Category_Should_Propagate_Cancellation_To_Database_Operations(DrnTestContext context)
    {
        using var client = await context.ApplicationContext.CreateClientAsync<SampleProgram>();
        using var scope = context.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ICategoryService>();
        var controller = new CategoryController(service);
        var cancelled = new CancellationToken(true);

        Func<Task> list = () => controller.PaginateAsync(cancellationToken: cancelled);
        Func<Task> lookup = () => controller.GetAsync(Guid.NewGuid(), cancelled);
        Func<Task> create = () => controller.PostAsync(new CategoryPostRequest { Name = "Cancelled" }, cancelled);
        await list.Should().ThrowAsync<OperationCanceledException>();
        await lookup.Should().ThrowAsync<OperationCanceledException>();
        await create.Should().ThrowAsync<OperationCanceledException>();
    }
}
