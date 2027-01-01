using System.Net;

namespace DRN.Test.Unit.Tests.Framework.Testing.Providers;

public class RazorPageFormTests
{
    [Fact]
    public void Selection_Should_Scope_The_Token_To_One_Form_And_Decode_Its_Value()
    {
        const string html = """
            <!-- <form><button>Save</button></form> -->
            <form><input name="__RequestVerificationToken" type="hidden" value="other" /></form>
            <form method="post" data-label="x > y">
                <button>Save</button>
                <!-- <input type="hidden" name="__RequestVerificationToken" value="stale"> -->
                <!-- </form> -->
                <input data-name="__RequestVerificationToken" type="hidden" value="ignore">
                <INPUT VALUE='one&amp;two' name = '__RequestVerificationToken' TYPE='hidden'>
            </form>
            """;
        var form = RazorPageForm.ReadForm(html, "Save");
        form.Attributes.Contains("method=\"post\"", StringComparison.Ordinal).Should().BeTrue();
        form.ToString().Should().Be(nameof(RazorPageForm));
        RazorPageForm.ReadAntiforgeryToken(form.Body).Should().Be("one&two");
        var ambiguous = () => RazorPageForm.ReadForm(html, "__RequestVerificationToken");
        ambiguous.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Quoted_Markup_Should_Not_Hide_Tokens_Or_Merge_Forms()
    {
        const string html = """
            <form>
                <span title="Use a <textarea>"></span>
                <input type="hidden" name="__RequestVerificationToken" value="first">
            </form>
            <form id="edit">
                <button>Save</button>
                <span data-example='<input type="hidden" name="__RequestVerificationToken" value="example">'></span>
                <textarea name="Notes"></textarea>
                <input type="hidden" name="__RequestVerificationToken" value="second">
            </form>
            """;
        RazorPageForm.ReadAntiforgeryToken(html).Should().Be("first");
        var form = RazorPageForm.ReadForm(html, "Save");
        form.Attributes.Should().Contain("id=\"edit\"");
        RazorPageForm.ReadAntiforgeryToken(form.Body).Should().Be("second");
    }

    [Fact]
    public void Textarea_Content_Should_Not_Merge_Forms_Or_Supply_A_Token()
    {
        const string html = """
            <form>
                <input type="hidden" name="__RequestVerificationToken" value="first">
                <textarea name="Notes"><!-- literal text</textarea>
            </form>
            <!-- between forms -->
            <form>
                <button>Save</button>
                <textarea><input type="hidden" name="__RequestVerificationToken" value="example"></textarea>
                <input type="hidden" name="__RequestVerificationToken" value="second">
            </form>
            """;
        var form = RazorPageForm.ReadForm(html, "Save");
        RazorPageForm.ReadAntiforgeryToken(form.Body).Should().Be("second");
    }

    [Theory]
    [DataInlineUnit("""<input name="__RequestVerificationToken" type="hidden"><input value="unrelated">""")]
    [DataInlineUnit("""<input name="__RequestVerificationToken" type="hidden" value="&#32;">""")]
    [DataInlineUnit("""<input name="__RequestVerificationToken" type="text" value="unrelated">""")]
    public void Missing_Token_Should_Never_Read_Another_Field(string html)
    {
        var read = () => RazorPageForm.ReadAntiforgeryToken(html);
        read.Should().Throw<InvalidOperationException>().WithMessage("Expected a hidden antiforgery input with a nonempty value.");
    }

    [Fact]
    public async Task Post_Should_Use_The_Same_Client_And_Keep_The_Provided_Fields_Intact()
    {
        var handler = new PageHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://localhost/base/") };
        var fields = new Dictionary<string, string> { ["Input.Name"] = "A & B", ["__RequestVerificationToken"] = "stale" };
        var cancellation = TestContext.Current.CancellationToken;

        using var response = await RazorPageForm.PostAsync(client, "Edit?handler=Save", fields, cancellationToken: cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.SeeOther);
        handler.Gets.Should().Be(1);
        handler.Posted.Should().Be("Input.Name=A+%26+B&__RequestVerificationToken=a%2Bb");
        fields["__RequestVerificationToken"].Should().Be("stale");

        using var replay = await RazorPageForm.PostAsync(client, "Edit?handler=Save", [], "invalid", cancellation);
        handler.Gets.Should().Be(1);
        handler.Posted.Should().Be("__RequestVerificationToken=invalid");
    }

    [Fact]
    public async Task Failure_Should_Omit_Url_And_Content_And_Reject_Other_Origins_Before_Sending()
    {
        var handler = new PageHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://localhost/") };
        var cancellation = TestContext.Current.CancellationToken;
        Func<Task> external = () => RazorPageForm.PostAsync(client, "//other.test/Edit", [], "token", cancellation);
        await external.Should().ThrowAsync<ArgumentException>();
        handler.Posted.Should().BeNull();
        Func<Task> rejected = () => RazorPageForm.GetAntiforgeryTokenAsync(client, "/Edit?ticket=private",
            headers => headers.Add("X-Test", "reject"), cancellation);
        await rejected.Should().ThrowAsync<InvalidOperationException>().WithMessage("Antiforgery GET returned HTTP 400.");
        handler.Gets.Should().Be(1);
    }

    private sealed class PageHandler : HttpMessageHandler
    {
        public int Gets { get; private set; }
        public string? Posted { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                Gets++;
                if (request.Headers.Contains("X-Test"))
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("private") };
                request.RequestUri!.PathAndQuery.Should().Be("/base/Edit?handler=Save");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""<input name="__RequestVerificationToken" type="hidden" value="a+b" />""")
                };
            }

            request.Method.Should().Be(HttpMethod.Post);
            request.RequestUri!.PathAndQuery.Should().Be("/base/Edit?handler=Save");
            request.Content!.Headers.ContentType!.MediaType.Should().Be("application/x-www-form-urlencoded");
            Posted = await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.SeeOther);
        }
    }
}
