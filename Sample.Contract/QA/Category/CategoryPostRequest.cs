using System.Text.Json.Serialization;

namespace Sample.Contract.QA.Category;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public class CategoryPostRequest
{
    public string Name { get; init; } = string.Empty;
}
