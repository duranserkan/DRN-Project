namespace DRN.Framework.Utils.Settings;

[Sensitive]
public class ConnectionStringsCollection
{
    public ConnectionStringsCollection() { }
    public ConnectionStringsCollection(string key, string value) => Upsert(key, value);
    public Dictionary<string, string> ConnectionStrings { get; init; } = [with(capacity: 5)];
    public void Upsert(string key, string value) => ConnectionStrings[key] = value;
}
